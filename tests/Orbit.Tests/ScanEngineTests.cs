using Microsoft.EntityFrameworkCore;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;
using Orbit.Marketplaces;

namespace Orbit.Tests;

/// <summary>
/// Drives ScanEngine's orchestration directly via TriggerScanOnceAsync (internal +
/// InternalsVisibleTo, the same pattern CSFloatClient uses for its parsers) rather than the real
/// interval loop — purchase caps, dedup, blacklist, emergency stop, and the price-source fallback
/// chain had zero coverage before this. Uses a real temp SQLite database and fakes for the
/// marketplace/sales-history/price sources, same harness style as PurchaseExecutorTests.
/// </summary>
public sealed class ScanEngineTests : IDisposable
{
    private sealed class TempDbFactory : IDbContextFactory<OrbitDbContext>, IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-scan-{Guid.NewGuid():N}.db");
        private readonly DbContextOptions<OrbitDbContext> _options;

        public TempDbFactory()
        {
            _options = new DbContextOptionsBuilder<OrbitDbContext>().UseSqlite($"Data Source={_path}").Options;
            using var db = new OrbitDbContext(_options);
            db.Database.EnsureCreated();
        }

        public OrbitDbContext CreateDbContext() => new(_options);

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(_path); } catch (IOException) { /* temp */ }
        }
    }

    private sealed class FakeMarketplaceClient : IMarketplaceClient
    {
        public List<Listing> Listings { get; } = [];
        public int BuyNowCalls { get; private set; }
        public Marketplace Marketplace => Marketplace.CSFloat;

        public Task<MarketplaceResult<IReadOnlyList<Listing>>> GetActiveListingsAsync(FilterCriteria? filter = null, CancellationToken ct = default) =>
            Task.FromResult<MarketplaceResult<IReadOnlyList<Listing>>>(
                new MarketplaceResult<IReadOnlyList<Listing>>.Success(Listings));

        public Task<MarketplaceResult<AccountStatus>> GetAccountStatusAsync(string? credentialOverride = null, CancellationToken ct = default) =>
            Task.FromResult<MarketplaceResult<AccountStatus>>(
                new MarketplaceResult<AccountStatus>.Success(new AccountStatus { Connected = true }));

        public Task<MarketplaceResult<PurchaseResult>> BuyNowAsync(string listingId, decimal expectedTotalPrice, CancellationToken ct = default)
        {
            BuyNowCalls++;
            return Task.FromResult<MarketplaceResult<PurchaseResult>>(new MarketplaceResult<PurchaseResult>.Success(
                new PurchaseResult { Success = true, MarketplaceOrderId = "order", ActualPrice = expectedTotalPrice }));
        }
    }

    /// <summary>Always reports no sales history, so pricing falls through to the market-median /
    /// embedded-reference path — isolates these tests from SalesPriceEstimator's own behavior.</summary>
    private sealed class EmptySalesHistorySource : ISalesHistorySource
    {
        public Marketplace Marketplace => Marketplace.CSFloat;

        public Task<MarketplaceResult<IReadOnlyList<RecentSale>>> GetRecentSalesAsync(string marketHashName, CancellationToken ct = default) =>
            Task.FromResult<MarketplaceResult<IReadOnlyList<RecentSale>>>(
                new MarketplaceResult<IReadOnlyList<RecentSale>>.Success([]));
    }

    private readonly TempDbFactory _dbFactory = new();
    private readonly FakeMarketplaceClient _client = new();
    private readonly PurchaseRepository _purchases;
    private readonly ActivityLogRepository _activityLog;
    private readonly ScanSnapshotRepository _snapshots;
    private readonly ScanRunRepository _scanRuns;
    private readonly BlacklistRepository _blacklist;
    private readonly WatchlistRepository _watchlist;
    private readonly AppSettingsService _settings;
    private readonly ScanEngine _engine;

    public ScanEngineTests()
    {
        _purchases = new PurchaseRepository(_dbFactory);
        _activityLog = new ActivityLogRepository(_dbFactory);
        _snapshots = new ScanSnapshotRepository(_dbFactory);
        _scanRuns = new ScanRunRepository(_dbFactory);
        _blacklist = new BlacklistRepository(_dbFactory);
        _watchlist = new WatchlistRepository(_dbFactory);
        _settings = new AppSettingsService(new SettingsRepository(_dbFactory), _activityLog);
        var gate = new PurchaseGate();
        var executor = new PurchaseExecutor(_client, _purchases, _activityLog, _settings, gate);

        _engine = new ScanEngine(
            _client, new EmptySalesHistorySource(), Array.Empty<IPriceSource>(), _settings,
            _snapshots, _scanRuns, _purchases, _activityLog, _blacklist, _watchlist, executor, gate);
    }

    public void Dispose() => _dbFactory.Dispose();

    /// <summary>Listed at 10 against an embedded reference median of 20 — comfortably clears the
    /// default 5%/10% profit thresholds (net ~96% after CSFloat's 2% fee) without needing to
    /// override FilterCriteria/SafetySettings for the common case.</summary>
    private static Listing BuildProfitableListing(string assetId, decimal price = 10m, string skinName = "AK-47 | Redline") => new()
    {
        Id = $"listing-{assetId}",
        Marketplace = Marketplace.CSFloat,
        AssetId = assetId,
        SkinName = skinName,
        Wear = SkinWear.FieldTested,
        Float = 0.20,
        ListedPrice = price,
        Currency = "USD",
        SeenAt = DateTimeOffset.UtcNow,
        EmbeddedReference = new MarketReference
        {
            SkinName = skinName,
            Wear = SkinWear.FieldTested,
            MedianPrice = 20m,
            SampleSize = 5,
            Sources = ["CSFloat"],
            LastUpdated = DateTimeOffset.UtcNow,
        },
    };

    [Fact]
    public async Task TriggerScanOnce_ProfitableListing_IsPricedFromEmbeddedReferenceAndPurchasedInSimulation()
    {
        _client.Listings.Add(BuildProfitableListing("a1"));

        await _engine.TriggerScanOnceAsync();

        var purchases = await _purchases.GetRecentAsync(10);
        var purchase = Assert.Single(purchases);
        Assert.Equal(PurchaseStatus.SimulatedFilled, purchase.Status);
        Assert.Equal(0, _client.BuyNowCalls); // Simulation never touches the real buy endpoint
    }

    [Fact]
    public async Task TriggerScanOnce_MaxPurchasesPerScan_StopsBuyingAfterTheCap()
    {
        // Default MaxPurchasesPerScan is 1.
        _client.Listings.Add(BuildProfitableListing("a1"));
        _client.Listings.Add(BuildProfitableListing("a2"));

        await _engine.TriggerScanOnceAsync();

        var purchases = await _purchases.GetRecentAsync(10);
        Assert.Single(purchases.Where(p => p.Status == PurchaseStatus.SimulatedFilled));
    }

    [Fact]
    public async Task TriggerScanOnce_MaxPurchasesPerDay_CountsPurchasesFromEarlierScansToday()
    {
        await _settings.SaveScanSettingsAsync(new ScanSettings { MaxPurchasesPerScan = 5, MaxPurchasesPerDay = 2 });

        _client.Listings.Add(BuildProfitableListing("a1"));
        await _engine.TriggerScanOnceAsync(); // 1 purchased today

        _client.Listings.Clear();
        _client.Listings.Add(BuildProfitableListing("a2"));
        await _engine.TriggerScanOnceAsync(); // 2 purchased today — at the cap

        _client.Listings.Clear();
        _client.Listings.Add(BuildProfitableListing("a3"));
        await _engine.TriggerScanOnceAsync(); // cap already reached — must not buy a 3rd

        var purchases = await _purchases.GetRecentAsync(10);
        Assert.Equal(2, purchases.Count(p => p.Status == PurchaseStatus.SimulatedFilled));
        Assert.DoesNotContain(purchases, p => p.AssetId == "a3");
    }

    [Fact]
    public async Task TriggerScanOnce_AssetAlreadyPending_IsNotPurchasedAgain()
    {
        await _purchases.AddAsync(new PurchaseEntity
        {
            AssetId = "dup-1",
            ListingId = "existing-listing",
            Marketplace = Marketplace.CSFloat,
            SkinName = "AK-47 | Redline",
            PurchasePrice = 10m,
            TradeMode = TradeMode.Simulation,
            Status = PurchaseStatus.PendingConfirmation,
            CreatedAtUtc = DateTime.UtcNow,
        });
        _client.Listings.Add(BuildProfitableListing("dup-1"));

        await _engine.TriggerScanOnceAsync();

        var purchases = await _purchases.GetRecentAsync(10);
        Assert.Single(purchases); // still just the pre-seeded pending row — no second purchase
        Assert.DoesNotContain(purchases, p => p.Status == PurchaseStatus.SimulatedFilled);
    }

    [Fact]
    public async Task TriggerScanOnce_Blacklisted_NeverPricedOrEvaluated()
    {
        await _blacklist.AddAsync("AK-47 | Redline", reason: null);
        _client.Listings.Add(BuildProfitableListing("a1"));

        var evaluatedCount = 0;
        _engine.ListingEvaluated += (_, _) => evaluatedCount++;

        await _engine.TriggerScanOnceAsync();

        Assert.Equal(0, evaluatedCount);
        Assert.Empty(await _purchases.GetRecentAsync(10));
    }

    [Fact]
    public async Task TriggerScanOnce_EmergencyStopActive_StillEvaluatesButNeverPurchases()
    {
        await _settings.SaveSafetySettingsAsync(new SafetySettings { EmergencyStop = true });
        _client.Listings.Add(BuildProfitableListing("a1"));

        ListingEvaluatedEventArgs? seen = null;
        _engine.ListingEvaluated += (_, e) => seen = e;

        await _engine.TriggerScanOnceAsync();

        Assert.NotNull(seen);
        Assert.True(seen!.MatchedFilter); // filters don't know about emergency stop — it's a safety-gate concern
        Assert.Empty(await _purchases.GetRecentAsync(10));
    }

    [Fact]
    public async Task TriggerScanOnce_NoEmbeddedReferenceAndNoPriceSources_ListingIsSkippedNotCrashed()
    {
        _client.Listings.Add(new Listing
        {
            Id = "listing-a1",
            Marketplace = Marketplace.CSFloat,
            AssetId = "a1",
            SkinName = "AK-47 | Redline",
            Wear = SkinWear.FieldTested,
            Float = 0.20,
            ListedPrice = 10m,
            Currency = "USD",
            SeenAt = DateTimeOffset.UtcNow,
        }); // no EmbeddedReference and no IPriceSource configured

        var evaluatedCount = 0;
        _engine.ListingEvaluated += (_, _) => evaluatedCount++;

        await _engine.TriggerScanOnceAsync();

        Assert.Equal(0, evaluatedCount); // GetReferencePriceAsync returned null -> listing skipped
        Assert.Empty(await _purchases.GetRecentAsync(10));
    }

    [Fact]
    public async Task TriggerScanOnce_RecordsOneScanRunWithTelemetry()
    {
        _client.Listings.Add(BuildProfitableListing("a1"));
        _client.Listings.Add(BuildProfitableListing("a2")); // won't be bought (per-scan cap 1) but is still scanned+matched

        await _engine.TriggerScanOnceAsync();

        var runs = await _scanRuns.GetSinceAsync(null);
        var run = Assert.Single(runs);
        Assert.Equal(2, run.ListingsScanned);
        Assert.Equal(2, run.Matched);
        Assert.Equal(1, run.Purchased);
    }

    [Fact]
    public async Task Loop_HaltedByEmergencyStop_ResetsIsRunningAndRaisesRunningStateChanged()
    {
        // Regression: the loop's inline emergency-stop exit used to set IsRunning=false and return
        // WITHOUT raising RunningStateChanged, leaving the Dashboard button stuck on "running" and a
        // later Stop click a silent no-op. It must funnel through the shared teardown instead.
        await _settings.SaveSafetySettingsAsync(new SafetySettings { EmergencyStop = true });

        var events = new List<ScanRunningStateChangedEventArgs>();
        _engine.RunningStateChanged += (_, e) => { lock (events) events.Add(e); };

        await _engine.StartAsync();

        // The loop halts itself on its first iteration. Poll for the STOPPED event (not just the
        // IsRunning flag): the flag flips a beat before the event fires — there's an await between
        // them — so waiting on the event avoids sampling the list mid-teardown.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        ScanRunningStateChangedEventArgs? stopEvent = null;
        while (DateTime.UtcNow < deadline)
        {
            lock (events) stopEvent = events.LastOrDefault(e => !e.IsRunning);
            if (stopEvent is not null) break;
            await Task.Delay(20);
        }

        Assert.False(_engine.IsRunning);
        Assert.NotNull(stopEvent);
        Assert.Equal("EmergencyStop", stopEvent!.Source);

        // And a subsequent StopAsync is a clean no-op (IsRunning already false) — no throw.
        await _engine.StopAsync();
    }
}
