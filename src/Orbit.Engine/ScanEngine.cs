using System.Collections.Concurrent;
using Orbit.Core;
using Orbit.Data;
using Orbit.Marketplaces;

namespace Orbit.Engine;

/// <summary>
/// The background scan loop: fetch CSFloat listings, price them against recent float-matched
/// sales plus the current median across every connected market, compute profit, filter, run
/// every safety guardrail, then route to PurchaseExecutor. Never calls a real purchase endpoint
/// itself — that only happens inside PurchaseExecutor under TradeMode.Live.
/// </summary>
public sealed class ScanEngine(
    IMarketplaceClient csFloatClient,
    ISalesHistorySource salesHistorySource,
    IReadOnlyList<IPriceSource> priceSources,
    AppSettingsService settingsService,
    ScanSnapshotRepository snapshotRepository,
    ScanRunRepository scanRunRepository,
    PurchaseRepository purchaseRepository,
    ActivityLogRepository activityLog,
    BlacklistRepository blacklistRepository,
    WatchlistRepository watchlistRepository,
    PurchaseExecutor purchaseExecutor,
    PurchaseGate purchaseGate) : IAsyncDisposable
{
    // Raw per-sale sales history, keyed by market_hash_name — the same regardless of which
    // listing/float is being priced, so it's shared across every listing of that skin.
    private readonly ConcurrentDictionary<string, (IReadOnlyList<RecentSale> Sales, DateTimeOffset ExpiresAt)> _salesHistoryCache = new();

    // Aggregated current-market median across every configured IPriceSource, keyed by
    // skin+wear+stattrak (float doesn't factor into a broad "current asking price" signal).
    private readonly ConcurrentDictionary<string, (decimal MedianPrice, int SampleSize, IReadOnlyList<string> Sources, DateTimeOffset ExpiresAt)> _marketMedianCache = new();

    // Skins no configured price source could price, with the time to retry — so a skin that's thin
    // or absent on every market isn't re-fanned-out (up to 3 real HTTP calls, each behind a 500ms
    // rate-limit gate) for every listing of that skin on every scan. Mirrors the failure-caching
    // GetSalesEstimateAsync already does for sales history.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _unpriceableSkinRetryAt = new();

    private static readonly TimeSpan SalesHistoryCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MarketMedianCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PriceSourceRetryDelay = TimeSpan.FromMinutes(5);

    private bool _fallbackNoticeLoggedThisScan;

    // "listingId:price" pairs already snapshotted this session; a listing is only re-saved when its
    // price changes. Bounded (not just cleared on Stop) so a multi-day unattended run can't grow it
    // without limit — the same cap NotificationCoordinator applies to its twin dedup set.
    private const int MaxSnapshottedListingKeys = 20_000;
    private readonly ConcurrentDictionary<string, byte> _snapshottedListings = new();

    // Serializes every lifecycle transition (Start/Stop and the loop's own emergency-stop
    // teardown) so the IsRunning check-and-set plus the _loopCts/_loopTask swap is atomic across
    // the two threads that can drive it: the WPF UI thread (dashboard Start/Stop) and Discord.Net
    // gateway threads (/pause, /resume, /emergencystop). Without it a double Start could spawn two
    // loops and orphan one, and a Stop racing the loop's own teardown could Cancel() a disposed CTS.
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private volatile bool _isRunning;

    public bool IsRunning => _isRunning;

    public event EventHandler<ListingEvaluatedEventArgs>? ListingEvaluated;
    public event EventHandler<ScanCompletedEventArgs>? ScanCompleted;
    public event EventHandler<ScanErrorEventArgs>? ScanError;
    public event EventHandler<WatchlistAlertEventArgs>? WatchlistAlertRaised;
    public event EventHandler<ScanRunningStateChangedEventArgs>? RunningStateChanged;

    // Per-entry cooldown so a watched skin that keeps matching every scan alerts at most once
    // per window instead of firing a notification every 30 seconds.
    private static readonly TimeSpan WatchlistAlertCooldown = TimeSpan.FromMinutes(15);

    public event EventHandler<PurchaseEventArgs>? PurchaseOccurred
    {
        add => purchaseExecutor.PurchaseOccurred += value;
        remove => purchaseExecutor.PurchaseOccurred -= value;
    }

    /// <param name="source">Who's starting the scanner — "Dashboard" for the Start/Stop button,
    /// "Discord" for a /resume command. Purely descriptive: forwarded verbatim on
    /// RunningStateChanged so a listener (the Dashboard) can react differently depending on
    /// whether IT was the one that made this call or something else did.</param>
    public async Task StartAsync(ScanTrigger source = ScanTrigger.Dashboard)
    {
        await _stateGate.WaitAsync().ConfigureAwait(false);
        var started = false;
        try
        {
            if (_isRunning) return;

            // Dispose any CancellationTokenSource left over from a previous run before replacing it,
            // so repeated start/stop cycles don't leak one CTS per start.
            _loopCts?.Dispose();
            var cts = new CancellationTokenSource();
            _loopCts = cts;
            _isRunning = true;

            // Run the loop on the thread pool, NOT inline on the caller's context. Started from the
            // dashboard the caller is the WPF UI thread; without this the loop would capture the
            // dispatcher SynchronizationContext and every continuation (including its parked
            // Task.Delay) would resume on the UI thread — so at exit, when OnExit blocks the UI
            // thread awaiting DisposeAsync, the loop's cancellation continuation could never run and
            // the process would hang forever. On the pool the loop always completes on Cancel().
            _loopTask = Task.Run(() => RunLoopAsync(cts.Token));

            // The loop body is fully guarded, but if it ever faults OUTSIDE that region (e.g. the
            // opening ScanStarted log throws on a momentarily-locked DB) the task would fault with
            // IsRunning stuck true and the Dashboard wedged on "Scanning…". Self-heal instead.
            _ = _loopTask.ContinueWith(
                t => OnLoopFaulted(t.Exception),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

            started = true;
        }
        finally
        {
            _stateGate.Release();
        }

        // Raise outside the gate: a handler must never be able to re-enter a lifecycle method and
        // deadlock on the semaphore.
        if (started)
            RunningStateChanged?.Invoke(this, new ScanRunningStateChangedEventArgs(true, source));
    }

    public async Task StopAsync(ScanTrigger source = ScanTrigger.Dashboard)
    {
        CancellationTokenSource? cts;
        Task? loopTask;

        await _stateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_isRunning) return;
            // Snapshot the loop handles under the gate, then release BEFORE awaiting the loop:
            // holding the gate across `await loopTask` would deadlock against the loop's own
            // emergency-stop teardown, which needs the same gate.
            cts = _loopCts;
            loopTask = _loopTask;
        }
        finally
        {
            _stateGate.Release();
        }

        // The loop may have disposed this CTS already via its own emergency-stop teardown; Cancel()
        // on a disposed CTS throws, and that's a benign "already stopping" signal, not an error.
        try { cts?.Cancel(); } catch (ObjectDisposedException) { /* loop already tore down */ }

        if (loopTask is not null)
        {
            // Swallow everything: cancellation is expected, and a loop that faulted for any other
            // reason has already stopped — StopAsync only needs to guarantee it's done, and must
            // never rethrow a stored fault (that would make the Stop button itself throw).
            try { await loopTask.ConfigureAwait(false); } catch { /* loop is terminal either way */ }
        }

        await ApplyStoppedStateAsync(source).ConfigureAwait(false);
    }

    /// <summary>
    /// The single owner of "the scanner is now stopped" teardown: flips IsRunning, clears the
    /// per-session snapshot dedup set, disposes the loop CTS, logs, and — crucially — raises
    /// RunningStateChanged so every listener (Dashboard button, Discord) resyncs. Both the manual
    /// StopAsync path AND the loop's own emergency-stop exit funnel through here so neither can
    /// leave the UI believing the scanner is still running (or leak the CTS). Idempotent: the
    /// IsRunning guard makes a second call (e.g. StopAsync resuming after the loop already tore
    /// itself down on emergency stop) a no-op.
    /// </summary>
    private async Task ApplyStoppedStateAsync(ScanTrigger source)
    {
        var raise = false;
        await _stateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_isRunning) return;
            _isRunning = false;
            _snapshottedListings.Clear();
            _loopCts?.Dispose();
            _loopCts = null;
            raise = true;
        }
        finally
        {
            _stateGate.Release();
        }

        if (!raise) return;

        // Teardown must never throw — it runs from the loop's own fault path too, and a failure to
        // write the "stopped" line can't be allowed to leave IsRunning cleared but the resync event
        // unraised. RunLoopAsync logs "Scanning started." on entry; this is the other half of that
        // pair, so a manual Stop (or the app exiting mid-scan) still leaves a trace.
        try
        {
            await activityLog.LogAsync(ActivityEventType.ScanStopped, "Scanning stopped.").ConfigureAwait(false);
        }
        catch { /* logging is best-effort during teardown */ }

        RunningStateChanged?.Invoke(this, new ScanRunningStateChangedEventArgs(false, source));
    }

    /// <summary>
    /// Backstop for a loop task that faulted outside its own guarded region (it shouldn't, but a
    /// rooted faulted task would otherwise sit with IsRunning stuck true and never resurface).
    /// Fire-and-forget on a thread-pool thread.
    /// </summary>
    private void OnLoopFaulted(AggregateException? error) => _ = ResetAfterFaultAsync(error);

    private async Task ResetAfterFaultAsync(AggregateException? error)
    {
        try
        {
            var baseError = error?.GetBaseException();
            if (baseError is not null and not OperationCanceledException)
                ScanError?.Invoke(this, new ScanErrorEventArgs($"Scan loop stopped unexpectedly: {baseError.Message}", baseError));
            await ApplyStoppedStateAsync(ScanTrigger.LoopFault).ConfigureAwait(false);
        }
        catch { /* fault recovery must never itself throw */ }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            await activityLog.LogAsync(ActivityEventType.ScanStarted, "Scanning started.", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await ApplyStoppedStateAsync(ScanTrigger.Cancelled).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            // The first thing the loop does is a DB write; if the DB is momentarily locked the
            // instant the user hits Start, don't fault the whole task (that would wedge
            // IsRunning=true). Surface it and tear down cleanly so Start can simply be retried.
            ScanError?.Invoke(this, new ScanErrorEventArgs($"Could not start scanning: {ex.Message}", ex));
            await ApplyStoppedStateAsync(ScanTrigger.StartupFault).ConfigureAwait(false);
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            if (settingsService.SafetySettings.EmergencyStop)
            {
                await activityLog.LogAsync(ActivityEventType.EmergencyStopTriggered, "Scan loop halted: emergency stop is active.", ct);
                // Funnel through the same teardown as a manual stop so the UI/Discord resync and
                // the CTS is disposed — previously this set IsRunning=false inline and returned,
                // leaving the Dashboard button stuck on "running" and a later Stop click a no-op.
                await ApplyStoppedStateAsync(ScanTrigger.EmergencyStop);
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

    /// <summary>Runs exactly one scan cycle and returns once it's done — the loop-free entry
    /// point ScanEngineTests drives directly (internal + InternalsVisibleTo, same pattern
    /// CSFloatClient uses for its parsers) instead of starting/stopping the real interval loop.</summary>
    internal Task TriggerScanOnceAsync(CancellationToken ct = default) => RunSingleScanAsync(ct);

    private async Task RunSingleScanAsync(CancellationToken ct)
    {
        _fallbackNoticeLoggedThisScan = false;
        // Reclaim expired price-cache entries once per scan so a multi-day run's resident set tracks
        // recently-active skins, not every skin ever seen (an expired entry is re-fetched on access
        // anyway, so dropping it costs nothing).
        PruneExpiredPriceCaches();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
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

        var watchEntries = await watchlistRepository.GetEnabledAsync(ct);

        // Load the blacklist once per scan into an in-memory set (mirroring watchEntries above)
        // instead of opening a fresh DbContext + querying per listing — at hundreds of listings a
        // scan that was hundreds of context creations + connection opens collapses to one.
        var blacklist = await blacklistRepository.GetAllAsync(ct);
        var blacklistKeys = new HashSet<string>(blacklist.Select(b => b.SkinNameOrAssetId), StringComparer.Ordinal);

        int matched = 0, purchased = 0;
        var snapshots = new List<ScanSnapshotEntity>();
        var scanTime = DateTimeOffset.UtcNow;
        var purchasesThisScan = 0;

        foreach (var listing in listings)
        {
            ct.ThrowIfCancellationRequested();

            if (blacklistKeys.Contains(listing.SkinName) || blacklistKeys.Contains(listing.AssetId)) continue;

            var reference = await GetReferencePriceAsync(listing, ct);
            if (reference is null) continue;

            var profit = ProfitCalculator.Calculate(listing, reference, settingsService.FeeSchedule);
            var matchesFilter = FilterEngine.Matches(listing, reference, profit, settingsService.FilterCriteria);

            ListingEvaluated?.Invoke(this, new ListingEvaluatedEventArgs(listing, reference, profit, matchesFilter));

            await CheckWatchlistAsync(watchEntries, listing, profit, ct);

            if (!matchesFilter) continue;
            matched++;

            var snapshotKey = $"{listing.Id}:{listing.ListedPrice}";
            if (_snapshottedListings.TryAdd(snapshotKey, 0))
            {
                // Hard-cap the dedup set so a days/weeks-long run can't grow it without bound.
                // Wholesale clear (vs LRU) matches NotificationCoordinator's twin set — the only
                // cost is a listing seen long ago being re-snapshotted once, which is harmless.
                if (_snapshottedListings.Count > MaxSnapshottedListingKeys) _snapshottedListings.Clear();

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

            var candidateResult = await TryPurchaseCandidateAsync(listing, ct);
            if (candidateResult.Entity is null) continue;

            purchasesThisScan++;
            purchased++;
        }

        if (snapshots.Count > 0)
        {
            await snapshotRepository.AddRangeAsync(snapshots, ct);
        }

        stopwatch.Stop();
        await scanRunRepository.AddAsync(new ScanRunEntity
        {
            ScanTimeUtc = scanTime.UtcDateTime,
            ListingsScanned = listings.Count,
            Matched = matched,
            Purchased = purchased,
            DurationMs = (int)stopwatch.ElapsedMilliseconds,
        }, ct);

        await activityLog.LogAsync(ActivityEventType.ScanCompleted,
            $"Scan completed: {listings.Count} listings, {matched} matched filters, {purchased} purchases.", ct);
        ScanCompleted?.Invoke(this, new ScanCompletedEventArgs(listings.Count, matched, purchased, scanTime));
    }

    /// <summary>
    /// Runs a single candidate through every safety guardrail the scan loop itself applies —
    /// blacklist, the daily purchase cap, dedup against already-purchased/pending assets, and
    /// every check in <see cref="SafetyGuard"/> — then hands it to PurchaseExecutor if it passes.
    /// This is the exact same pipeline RunSingleScanAsync uses for a freshly matched listing,
    /// exposed publicly so a manual trigger (the Discord "Buy Now" button) can request a purchase
    /// without re-implementing, and therefore risking drifting from, any of those checks.
    ///
    /// Takes only the Listing — never a caller-supplied profit/reference — and always recomputes
    /// pricing fresh right here. A Discord "Buy Now" click can arrive minutes after the alert was
    /// sent; trusting the profit/liquidity numbers from when the alert was built would let
    /// SafetyGuard pass a candidate that no longer clears the user's own thresholds. Every other
    /// piece of safety state (spend, purchase count, already-purchased assets) is likewise re-read
    /// fresh on every call.
    ///
    /// The whole check-then-act sequence is serialized by the shared <see cref="PurchaseGate"/>:
    /// before this method existed, HandleApprovedCandidateAsync was only ever reached from the scan
    /// loop's own single sequential task, so two purchase attempts for the same asset interleaving
    /// before either committed was structurally impossible. Exposing this method to a second,
    /// independent caller (a Discord button click) reintroduces that race unless calls are
    /// serialized. The gate is shared with PurchaseExecutor.ConfirmPendingAsync so an auto-buy and
    /// a manual approval can't both pass the daily-spend guard against the same stale read either.
    /// </summary>
    public Task<CandidatePurchaseResult> TryPurchaseCandidateAsync(Listing listing, CancellationToken ct = default) =>
        purchaseGate.RunExclusiveAsync(async () =>
        {
            if (await blacklistRepository.IsBlacklistedAsync(listing.SkinName, listing.AssetId, ct))
                return CandidatePurchaseResult.Blocked("This item is blacklisted.");

            var reference = await GetReferencePriceAsync(listing, ct);
            if (reference is null)
                return CandidatePurchaseResult.Blocked("Could not refresh pricing for this listing — try again shortly.");

            var profit = ProfitCalculator.Calculate(listing, reference, settingsService.FeeSchedule);
            var safety = settingsService.SafetySettings;

            var purchasesToday = await purchaseRepository.GetPurchaseCountTodayAsync(safety.TradeMode, ct);
            if (purchasesToday >= settingsService.ScanSettings.MaxPurchasesPerDay)
                return CandidatePurchaseResult.Blocked("The daily purchase limit has already been reached.");

            var purchasedOrPending = await purchaseRepository.GetPurchasedOrPendingAssetIdsAsync(ct);
            var spentToday = await purchaseRepository.GetSpentTodayAsync(safety.TradeMode, ct);

            var safetyResult = SafetyGuard.Evaluate(safety, listing, profit, reference, purchasedOrPending, spentToday);
            if (!safetyResult.Passed)
                return CandidatePurchaseResult.Blocked(string.Join("; ", safetyResult.FailureReasons));

            var entity = await purchaseExecutor.HandleApprovedCandidateAsync(listing, profit, safety, ct);
            return CandidatePurchaseResult.Ok(entity);
        }, ct);

    /// <summary>
    /// Resolves the reference price for a listing: a float-matched recent-sales estimate
    /// (primary — see <see cref="SalesPriceEstimator"/>) combined with the current median across
    /// every connected market (secondary/floor signal). <see cref="ProfitCalculator"/> already
    /// prefers RecentSalePrice over MedianPrice, so populating both here is enough to make recent
    /// sales the primary driver without touching the profit math.
    /// </summary>
    private async Task<MarketReference?> GetReferencePriceAsync(Listing listing, CancellationToken ct)
    {
        var marketHashName = MarketHashName.Build(listing.SkinName, listing.Wear, listing.StatTrak, listing.Souvenir);

        var salesEstimate = await GetSalesEstimateAsync(marketHashName, listing.Float, ct);
        var median = await GetMarketMedianAsync(listing, ct);

        if (median is null && salesEstimate.Price is null) return null;

        var sources = new List<string>();
        if (salesEstimate.Price is not null)
        {
            sources.Add(salesEstimate.ToleranceUsed is { } tolerance
                ? $"CSFloat recent sales (±{tolerance:0.###} float)"
                : "CSFloat recent sales");
        }
        if (median is { } m) sources.AddRange(m.Sources);

        return new MarketReference
        {
            SkinName = listing.SkinName,
            Wear = listing.Wear,
            MedianPrice = median?.MedianPrice ?? salesEstimate.Price!.Value,
            RecentSalePrice = salesEstimate.Price,
            SampleSize = salesEstimate.Price is not null ? salesEstimate.SampleSize : median?.SampleSize ?? 0,
            Sources = sources,
            LastUpdated = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// Float-matched recent-sales estimate for one skin, per <see cref="SalesPriceEstimator"/>.
    /// The raw sales list is cached per market_hash_name (shared across every float/listing of
    /// that skin); a failure to fetch it is cached too (as an empty list, for a shorter TTL) so a
    /// scan with many listings of the same unpriceable skin doesn't re-hit CSFloat per listing.
    /// </summary>
    private async Task<SalesEstimate> GetSalesEstimateAsync(string marketHashName, double? targetFloat, CancellationToken ct)
    {
        if (!_salesHistoryCache.TryGetValue(marketHashName, out var cached) || cached.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            var result = await salesHistorySource.GetRecentSalesAsync(marketHashName, ct);

            switch (result)
            {
                case MarketplaceResult<IReadOnlyList<RecentSale>>.Success success:
                    cached = (success.Value, DateTimeOffset.UtcNow + SalesHistoryCacheTtl);
                    break;

                case MarketplaceResult<IReadOnlyList<RecentSale>>.LimitationResult limitation:
                    await LogFallbackNoticeOnceAsync(
                        $"CSFloat sales history unavailable ({limitation.Limitation.Reason})", ct);
                    cached = ([], DateTimeOffset.UtcNow + PriceSourceRetryDelay);
                    break;

                case MarketplaceResult<IReadOnlyList<RecentSale>>.Error error:
                    await LogFallbackNoticeOnceAsync($"CSFloat sales history unavailable ({error.Message})", ct);
                    cached = ([], DateTimeOffset.UtcNow + PriceSourceRetryDelay);
                    break;

                default:
                    throw new InvalidOperationException("Unhandled MarketplaceResult case.");
            }

            _salesHistoryCache[marketHashName] = cached;
        }

        var window = TimeSpan.FromDays(settingsService.ScanSettings.SalesHistoryWindowDays);
        return SalesPriceEstimator.Estimate(targetFloat, cached.Sales, DateTimeOffset.UtcNow, window);
    }

    /// <summary>
    /// Averages the MedianPrice of every configured IPriceSource that succeeds (an unconfigured
    /// source just returns a LimitationResult with no HTTP call, so it costs nothing). Falls back
    /// to the marketplace's own embedded reference price only when literally none succeed.
    /// </summary>
    private async Task<(decimal MedianPrice, int SampleSize, IReadOnlyList<string> Sources)?> GetMarketMedianAsync(
        Listing listing, CancellationToken ct)
    {
        // Souvenir is part of the key: a Souvenir item and its ordinary variant share the same
        // skin+wear+stattrak but trade at wildly different prices, so they must not collide on one
        // cache entry or be asked the same (souvenir-blind) question.
        var cacheKey = $"{listing.SkinName}|{listing.Wear}|{listing.StatTrak}|{listing.Souvenir}";
        var now = DateTimeOffset.UtcNow;
        if (_marketMedianCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > now)
        {
            return (cached.MedianPrice, cached.SampleSize, cached.Sources);
        }
        // A skin nothing could price stays unpriceable for a short retry window — don't re-fan-out
        // the (up to 3 rate-limited HTTP) sources for every listing of it, every scan, until then.
        if (_unpriceableSkinRetryAt.TryGetValue(cacheKey, out var retryAt) && retryAt > now)
        {
            return null;
        }

        var results = await Task.WhenAll(priceSources.Select(source =>
            source.GetReferencePriceAsync(listing.SkinName, listing.Wear, listing.StatTrak, listing.Souvenir, ct: ct)));

        var successes = results.OfType<MarketplaceResult<MarketReference>.Success>().Select(s => s.Value).ToList();

        if (successes.Count == 0)
        {
            await LogFallbackNoticeOnceAsync(
                "no configured market price source returned data — using the marketplace's own reference price for now", ct);

            if (listing.EmbeddedReference is { } embedded)
            {
                // Cache the embedded fallback (short retry TTL) so the next listing of this skin is a
                // cache hit instead of another full source fan-out.
                _marketMedianCache[cacheKey] = (embedded.MedianPrice, embedded.SampleSize, embedded.Sources, now + PriceSourceRetryDelay);
                return (embedded.MedianPrice, embedded.SampleSize, embedded.Sources);
            }
            // Nothing to serve at all — remember that for the retry window so we stop re-fanning-out.
            _unpriceableSkinRetryAt[cacheKey] = now + PriceSourceRetryDelay;
            return null;
        }

        var medianPrice = Math.Round(successes.Average(r => r.MedianPrice), 2, MidpointRounding.AwayFromZero);
        var sampleSize = successes.Sum(r => r.SampleSize);
        var marketSources = successes.SelectMany(r => r.Sources).Distinct().ToList();

        _marketMedianCache[cacheKey] = (medianPrice, sampleSize, marketSources, now + MarketMedianCacheTtl);
        return (medianPrice, sampleSize, marketSources);
    }

    /// <summary>Drops price-cache entries whose TTL has already lapsed. Called once per scan so the
    /// resident set tracks the recently-active skin working set rather than every skin ever seen
    /// over a multi-day run. Removing an expired entry is behaviourally free — the next access would
    /// re-fetch it either way.</summary>
    private void PruneExpiredPriceCaches()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (key, value) in _salesHistoryCache)
            if (value.ExpiresAt <= now) _salesHistoryCache.TryRemove(key, out _);
        foreach (var (key, value) in _marketMedianCache)
            if (value.ExpiresAt <= now) _marketMedianCache.TryRemove(key, out _);
        foreach (var (key, value) in _unpriceableSkinRetryAt)
            if (value <= now) _unpriceableSkinRetryAt.TryRemove(key, out _);
    }

    /// <summary>
    /// Fires a watchlist alert for any enabled entry this listing matches, respecting a per-entry
    /// cooldown. The in-memory entry's LastAlertedAtUtc is bumped too, so a skin matching several
    /// listings in one scan alerts once, not once per listing.
    /// </summary>
    private async Task CheckWatchlistAsync(
        List<Orbit.Data.WatchlistEntity> entries, Listing listing, ProfitBreakdown profit, CancellationToken ct)
    {
        if (entries.Count == 0) return;
        var now = DateTime.UtcNow;

        foreach (var entry in entries)
        {
            if (entry.LastAlertedAtUtc is { } last && now - last < WatchlistAlertCooldown) continue;

            var criteria = new WatchAlertCriteria(entry.SkinName, entry.MaxPrice, entry.MaxFloat, entry.MinProfitPercent);
            if (!WatchlistMatcher.Matches(criteria, listing.SkinName, listing.ListedPrice, listing.Float, profit.ProfitPercent))
                continue;

            entry.LastAlertedAtUtc = now;
            await watchlistRepository.MarkAlertedAsync(entry.Id, now, ct);
            await activityLog.LogAsync(ActivityEventType.WatchlistAlert,
                $"Watchlist: {listing.SkinName} at {listing.ListedPrice:0.00} ({profit.ProfitPercent:0.#}% profit) matched \"{entry.SkinName}\".", ct);
            WatchlistAlertRaised?.Invoke(this, new WatchlistAlertEventArgs(entry.SkinName, listing, profit));
        }
    }

    private async Task LogFallbackNoticeOnceAsync(string reason, CancellationToken ct)
    {
        if (_fallbackNoticeLoggedThisScan) return;
        _fallbackNoticeLoggedThisScan = true;
        await activityLog.LogAsync(ActivityEventType.MarketplaceLimitationEncountered, reason, ct);
    }

    public async ValueTask DisposeAsync()
    {
        // ConfigureAwait(false) throughout the teardown chain so that when OnExit blocks the UI
        // thread on this DisposeAsync, none of its continuations need the (blocked) UI thread.
        await StopAsync().ConfigureAwait(false);
        _loopCts?.Dispose();
        _stateGate.Dispose();
        // PurchaseGate is a DI-owned singleton shared with PurchaseExecutor — not ours to dispose.
    }
}
