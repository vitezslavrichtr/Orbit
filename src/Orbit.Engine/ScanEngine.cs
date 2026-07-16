using System.Collections.Concurrent;
using Orbit.Core;
using Orbit.Data;
using Orbit.Marketplaces;

namespace Orbit.Engine;

/// <summary>
/// The background scan loop: fetch CSFloat listings, price them against PriceEmpire,
/// compute profit, filter, run every safety guardrail, then route to PurchaseExecutor.
/// Never calls a real purchase endpoint itself — that only happens inside PurchaseExecutor
/// under TradeMode.Live.
/// </summary>
public sealed class ScanEngine(
    IMarketplaceClient csFloatClient,
    IPriceSource priceEmpireClient,
    AppSettingsService settingsService,
    ScanSnapshotRepository snapshotRepository,
    PurchaseRepository purchaseRepository,
    ActivityLogRepository activityLog,
    BlacklistRepository blacklistRepository,
    PurchaseExecutor purchaseExecutor) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, (MarketReference Reference, DateTimeOffset ExpiresAt)> _priceCache = new();
    private static readonly TimeSpan PriceCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PriceSourceRetryDelay = TimeSpan.FromMinutes(5);

    // When the dedicated price source (PriceEmpire) is unconfigured/unreachable we skip it
    // until this time instead of re-failing once per listing per scan.
    private DateTimeOffset _priceSourceSkipUntil = DateTimeOffset.MinValue;
    private bool _fallbackNoticeLoggedThisScan;

    // "listingId:price" pairs already snapshotted this session; a listing is only re-saved
    // when its price changes. Cleared on Stop.
    private readonly ConcurrentDictionary<string, byte> _snapshottedListings = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;

    public bool IsRunning { get; private set; }

    public event EventHandler<ListingEvaluatedEventArgs>? ListingEvaluated;
    public event EventHandler<ScanCompletedEventArgs>? ScanCompleted;
    public event EventHandler<ScanErrorEventArgs>? ScanError;

    public event EventHandler<PurchaseEventArgs>? PurchaseOccurred
    {
        add => purchaseExecutor.PurchaseOccurred += value;
        remove => purchaseExecutor.PurchaseOccurred -= value;
    }

    public Task StartAsync()
    {
        if (IsRunning) return Task.CompletedTask;

        _loopCts = new CancellationTokenSource();
        IsRunning = true;
        _loopTask = RunLoopAsync(_loopCts.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        _loopCts?.Cancel();
        if (_loopTask is not null)
        {
            try { await _loopTask; } catch (OperationCanceledException) { /* expected on stop */ }
        }
        IsRunning = false;
        _snapshottedListings.Clear();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        await activityLog.LogAsync(ActivityEventType.ScanStarted, "Scanning started.", ct);

        while (!ct.IsCancellationRequested)
        {
            if (settingsService.SafetySettings.EmergencyStop)
            {
                await activityLog.LogAsync(ActivityEventType.EmergencyStopTriggered, "Scan loop halted: emergency stop is active.", ct);
                IsRunning = false;
                return;
            }

            try
            {
                await RunSingleScanAsync(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                await activityLog.LogAsync(ActivityEventType.ScanError, $"Scan error: {ex.Message}", ct);
                ScanError?.Invoke(this, new ScanErrorEventArgs(ex.Message, ex));
            }

            try
            {
                await Task.Delay(settingsService.ScanSettings.ScanInterval, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunSingleScanAsync(CancellationToken ct)
    {
        _fallbackNoticeLoggedThisScan = false;
        var listingsResult = await csFloatClient.GetActiveListingsAsync(settingsService.FilterCriteria, ct);

        if (listingsResult is MarketplaceResult<IReadOnlyList<Listing>>.LimitationResult limitation)
        {
            await activityLog.LogAsync(ActivityEventType.MarketplaceLimitationEncountered, limitation.Limitation.Reason, ct);
            ScanError?.Invoke(this, new ScanErrorEventArgs(limitation.Limitation.Reason, null));
            return;
        }
        if (listingsResult is MarketplaceResult<IReadOnlyList<Listing>>.Error error)
        {
            await activityLog.LogAsync(ActivityEventType.ScanError, error.Message, ct);
            ScanError?.Invoke(this, new ScanErrorEventArgs(error.Message, error.Exception));
            return;
        }

        var listings = ((MarketplaceResult<IReadOnlyList<Listing>>.Success)listingsResult).Value;

        var purchasedOrPending = await purchaseRepository.GetPurchasedOrPendingAssetIdsAsync(ct);
        var spentToday = await purchaseRepository.GetSpentTodayAsync(settingsService.SafetySettings.TradeMode, ct);
        var purchasesToday = await purchaseRepository.GetPurchaseCountTodayAsync(settingsService.SafetySettings.TradeMode, ct);

        int matched = 0, purchased = 0;
        var snapshots = new List<ScanSnapshotEntity>();
        var scanTime = DateTimeOffset.UtcNow;
        var purchasesThisScan = 0;

        foreach (var listing in listings)
        {
            ct.ThrowIfCancellationRequested();

            if (await blacklistRepository.IsBlacklistedAsync(listing.SkinName, listing.AssetId, ct)) continue;

            var reference = await GetReferencePriceAsync(listing, ct);
            if (reference is null) continue;

            var profit = ProfitCalculator.Calculate(listing, reference, settingsService.FeeSchedule);
            var matchesFilter = FilterEngine.Matches(listing, reference, profit, settingsService.FilterCriteria);

            ListingEvaluated?.Invoke(this, new ListingEvaluatedEventArgs(listing, reference, profit, matchesFilter));

            if (!matchesFilter) continue;
            matched++;

            var snapshotKey = $"{listing.Id}:{listing.ListedPrice}";
            if (_snapshottedListings.TryAdd(snapshotKey, 0))
            {
                snapshots.Add(new ScanSnapshotEntity
                {
                    Marketplace = listing.Marketplace,
                    AssetId = listing.AssetId,
                    SkinName = listing.SkinName,
                    Wear = listing.Wear,
                    Float = listing.Float,
                    StatTrak = listing.StatTrak,
                    Souvenir = listing.Souvenir,
                    ListedPrice = listing.ListedPrice,
                    Currency = listing.Currency,
                    EstimatedSellPrice = profit.EstimatedSellPrice,
                    SellingFees = profit.SellingFees,
                    Profit = profit.Profit,
                    ProfitPercent = profit.ProfitPercent,
                    LiquiditySampleSize = reference.SampleSize,
                    ScanTimeUtc = scanTime.UtcDateTime,
                });
            }

            if (purchasesThisScan >= settingsService.ScanSettings.MaxPurchasesPerScan) continue;
            if (purchasesToday + purchasesThisScan >= settingsService.ScanSettings.MaxPurchasesPerDay) continue;

            var safetyResult = SafetyGuard.Evaluate(
                settingsService.SafetySettings, listing, profit, reference, purchasedOrPending, spentToday);

            if (!safetyResult.Passed) continue;

            if (await purchaseRepository.GetPurchasedOrPendingAssetIdsAsync(ct) is var refreshedIds
                && refreshedIds.Contains(listing.AssetId)) continue;

            await purchaseExecutor.HandleApprovedCandidateAsync(listing, profit, settingsService.SafetySettings, ct);
            purchasesThisScan++;
            purchased++;
            spentToday += listing.ListedPrice;
            purchasedOrPending = await purchaseRepository.GetPurchasedOrPendingAssetIdsAsync(ct);
        }

        if (snapshots.Count > 0)
        {
            await snapshotRepository.AddRangeAsync(snapshots, ct);
        }

        await activityLog.LogAsync(ActivityEventType.ScanCompleted,
            $"Scan completed: {listings.Count} listings, {matched} matched filters, {purchased} purchases.", ct);
        ScanCompleted?.Invoke(this, new ScanCompletedEventArgs(listings.Count, matched, purchased, scanTime));
    }

    /// <summary>
    /// Resolves the reference price for a listing: cache → PriceEmpire → the reference
    /// pricing the marketplace embedded in the listing itself. When PriceEmpire is
    /// unconfigured/unreachable it is skipped for a few minutes rather than re-failing
    /// once per listing, and the fallback is noted in the Activity Log once per scan.
    /// </summary>
    private async Task<MarketReference?> GetReferencePriceAsync(Listing listing, CancellationToken ct)
    {
        var cacheKey = $"{listing.SkinName}|{listing.Wear}|{listing.StatTrak}";
        if (_priceCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Reference;
        }

        if (DateTimeOffset.UtcNow >= _priceSourceSkipUntil)
        {
            var result = await priceEmpireClient.GetReferencePriceAsync(listing.SkinName, listing.Wear, listing.StatTrak, ct: ct);

            switch (result)
            {
                case MarketplaceResult<MarketReference>.Success success:
                    _priceCache[cacheKey] = (success.Value, DateTimeOffset.UtcNow + PriceCacheTtl);
                    return success.Value;

                case MarketplaceResult<MarketReference>.LimitationResult limitation:
                    _priceSourceSkipUntil = DateTimeOffset.UtcNow + PriceSourceRetryDelay;
                    await LogFallbackNoticeOnceAsync(limitation.Limitation.Reason, ct);
                    break;

                case MarketplaceResult<MarketReference>.Error error:
                    _priceSourceSkipUntil = DateTimeOffset.UtcNow + PriceSourceRetryDelay;
                    await LogFallbackNoticeOnceAsync(error.Message, ct);
                    break;
            }
        }

        // Fallback: the marketplace's own embedded reference price (e.g. CSFloat's
        // predicted/base price). Cached under the normal TTL like any other reference.
        if (listing.EmbeddedReference is { } embedded)
        {
            _priceCache[cacheKey] = (embedded, DateTimeOffset.UtcNow + PriceCacheTtl);
            return embedded;
        }

        return null;
    }

    private async Task LogFallbackNoticeOnceAsync(string reason, CancellationToken ct)
    {
        if (_fallbackNoticeLoggedThisScan) return;
        _fallbackNoticeLoggedThisScan = true;
        await activityLog.LogAsync(ActivityEventType.MarketplaceLimitationEncountered,
            $"PriceEmpire unavailable ({reason}) — using the marketplace's own reference prices for now.", ct);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _loopCts?.Dispose();
    }
}
