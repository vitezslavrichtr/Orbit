using System.Collections.Concurrent;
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

    /// <summary>An IPriceSource that can never price anything (returns a LimitationResult) and
    /// counts how many times it is actually asked — used to prove the "unpriceable skin" negative
    /// cache stops re-fanning-out the source for every listing/every scan.</summary>
    private sealed class CountingUnpriceableSource : IPriceSource
    {
        public int Calls;
        public Marketplace Marketplace => Marketplace.Waxpeer;

        public Task<MarketplaceResult<MarketReference>> GetReferencePriceAsync(
            string skinName, SkinWear wear, bool statTrak, bool souvenir = false, string? credentialOverride = null, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<MarketplaceResult<MarketReference>>(
                new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Waxpeer,
                    Capability = "GetReferencePrice",
                    Reason = "no key (test)",
                }));
        }
    }

    /// <summary>A factory whose contexts always throw on creation — simulates a locked/unavailable
    /// DB so the scan loop's opening ScanStarted log fails.</summary>
    private sealed class ThrowingDbFactory : IDbContextFactory<OrbitDbContext>
    {
        public OrbitDbContext CreateDbContext() =>
            throw new InvalidOperationException("DB unavailable (simulated lock).");
    }

    /// <summary>A single-threaded, non-pumping SynchronizationContext used to model the WPF UI
    /// thread. Posted continuations only run while the thread is idle in its pump loop; while it is
    /// busy inside <see cref="RunOnThreadBlocking"/> (our stand-in for OnExit's blocking wait) the
    /// queue is NOT drained — exactly the condition under which the old code deadlocked.</summary>
    private sealed class SingleThreadSyncContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        public SingleThreadSyncContext()
        {
            _thread = new Thread(Pump) { IsBackground = true, Name = "test-ui-thread" };
            _thread.Start();
        }

        private void Pump()
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        /// <summary>Runs <paramref name="action"/> ON the single thread and blocks the caller until
        /// it returns. The thread does not pump its queue while the action runs.</summary>
        public void RunOnThreadBlocking(Action action)
        {
            using var done = new ManualResetEventSlim();
            Exception? error = null;
            _queue.Add((_ =>
            {
                try { action(); }
                catch (Exception ex) { error = ex; }
                finally { done.Set(); }
            }, null));
            done.Wait();
            if (error is not null) throw error;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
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
        Assert.Equal(ScanTrigger.EmergencyStop, stopEvent!.Source);

        // And a subsequent StopAsync is a clean no-op (IsRunning already false) — no throw.
        await _engine.StopAsync();
    }

    [Fact]
    public void DisposeAsync_WhileScanning_DoesNotDeadlockWhenStartedUnderABlockingUiContext()
    {
        // Regression for the exit-deadlock: the scan loop used to run inline on the caller's
        // SynchronizationContext (the WPF UI thread when started from the dashboard). At exit
        // OnExit blocks that same thread on DisposeAsync, so the loop's cancellation continuation —
        // pinned to the now-blocked context — could never run and the process hung forever. The
        // loop is now detached via Task.Run, so it completes on the thread pool regardless.
        _client.Listings.Add(BuildProfitableListing("a1"));
        using var uiContext = new SingleThreadSyncContext();

        var disposed = false;
        uiContext.RunOnThreadBlocking(() =>
        {
            // Start under the (single-threaded) UI context, then block that same thread on
            // DisposeAsync — the exact shape of App.OnExit. The blocking calls here are the whole
            // point of the repro (sync-over-async on the UI thread), so xUnit1031 is expected.
#pragma warning disable xUnit1031
            _engine.StartAsync().GetAwaiter().GetResult();
            disposed = _engine.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
#pragma warning restore xUnit1031
        });

        Assert.True(disposed, "DisposeAsync deadlocked — the scan loop's continuation was pinned to the blocked UI context.");
        Assert.False(_engine.IsRunning);
    }

    [Theory]
    [InlineData(ScanTrigger.Dashboard)]
    [InlineData(ScanTrigger.Discord)]
    [InlineData(ScanTrigger.DiscordEmergencyStop)]
    public async Task RunningStateChanged_ReportsTheTriggerTheCallerPassed(ScanTrigger trigger)
    {
        // The Dashboard decides which status text (and whether to latch the emergency-stop
        // indicator) to show by matching this value, so the trigger must survive the round trip
        // from caller to event unchanged. It used to be a free-form string compared with ==.
        var events = new List<ScanRunningStateChangedEventArgs>();
        _engine.RunningStateChanged += (_, e) => { lock (events) events.Add(e); };

        // Wait until the loop has finished a cycle before stopping. Cancelling while it's still in
        // its opening activity-log write makes the loop tear ITSELF down as ScanTrigger.Cancelled —
        // correct behaviour (it really was cancelled mid-startup), but then StopAsync's own teardown
        // is a no-op and never reports the caller's trigger. Synchronising here tests the normal
        // path rather than that startup race.
        var firstScan = new TaskCompletionSource();
        _engine.ScanCompleted += (_, _) => firstScan.TrySetResult();
        _client.Listings.Add(BuildProfitableListing("trigger-1"));

        await _engine.StartAsync(trigger);
        await firstScan.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await _engine.StopAsync(trigger);

        ScanRunningStateChangedEventArgs[] seen;
        lock (events) seen = [.. events];
        Assert.Contains(seen, e => e.IsRunning && e.Source == trigger);
        Assert.Contains(seen, e => !e.IsRunning && e.Source == trigger);
    }

    [Fact]
    public async Task ConcurrentStartStop_FromManyThreads_NeverThrowsAndSettlesStopped()
    {
        // Start/Stop/teardown are reachable from both the UI thread and Discord gateway threads.
        // Hammering them concurrently must not throw (e.g. ObjectDisposedException from Cancel()ing
        // a CTS the loop's own teardown just disposed) nor leave an orphaned loop running.
        _client.Listings.Add(BuildProfitableListing("a1"));

        var tasks = new List<Task>();
        for (var i = 0; i < 40; i++)
        {
            tasks.Add(Task.Run(() => _engine.StartAsync(ScanTrigger.Dashboard)));
            tasks.Add(Task.Run(() => _engine.StopAsync(ScanTrigger.Discord)));
        }

        await Task.WhenAll(tasks); // rethrows if any lifecycle call threw

        await _engine.StopAsync(); // final settle
        Assert.False(_engine.IsRunning);
    }

    [Fact]
    public async Task GetMarketMedian_UnpriceableSkin_IsNotReFannedOutPerListingPerScan()
    {
        // Regression: GetMarketMedianAsync used to cache only successes, so a skin no price source
        // could price re-ran the full source fan-out for every listing of it on every scan. It now
        // caches the negative outcome for a retry window.
        var source = new CountingUnpriceableSource();
        var settings = new AppSettingsService(new SettingsRepository(_dbFactory), _activityLog);
        var gate = new PurchaseGate();
        var executor = new PurchaseExecutor(_client, _purchases, _activityLog, settings, gate);
        await using var engine = new ScanEngine(
            _client, new EmptySalesHistorySource(), new IPriceSource[] { source }, settings,
            _snapshots, _scanRuns, _purchases, _activityLog, _blacklist, _watchlist, executor, gate);

        // Two listings of the SAME skin, neither with an embedded reference: nothing can price them.
        _client.Listings.Add(BuildUnpriceableListing("u1"));
        _client.Listings.Add(BuildUnpriceableListing("u2"));

        await engine.TriggerScanOnceAsync(); // fans out once for the skin, then remembers "unpriceable"
        await engine.TriggerScanOnceAsync(); // within the retry window -> no re-fan-out

        Assert.Equal(1, source.Calls); // one fan-out total across both listings and both scans
    }

    /// <summary>Same skin as its siblings, distinct asset id, and NO embedded reference — so with a
    /// source that can't price it, GetReferencePriceAsync returns null and the listing is skipped.</summary>
    private static Listing BuildUnpriceableListing(string assetId) => new()
    {
        Id = $"listing-{assetId}",
        Marketplace = Marketplace.CSFloat,
        AssetId = assetId,
        SkinName = "AWP | Asiimov",
        Wear = SkinWear.FieldTested,
        Float = 0.20,
        ListedPrice = 10m,
        Currency = "USD",
        SeenAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task StartAsync_OpeningLogThrows_SurfacesErrorAndResetsIsRunning()
    {
        // Regression: RunLoopAsync's opening ScanStarted log runs before the per-cycle try/catch.
        // If it threw (a momentarily-locked DB the instant the user hits Start) the loop task
        // faulted with IsRunning stuck true — the Dashboard wedged on "Scanning…" with no recovery
        // short of a restart. It must now surface the error and tear down to a stopped state.
        var badActivityLog = new ActivityLogRepository(new ThrowingDbFactory());
        var settings = new AppSettingsService(new SettingsRepository(_dbFactory), badActivityLog);
        var gate = new PurchaseGate();
        var executor = new PurchaseExecutor(_client, _purchases, badActivityLog, settings, gate);
        await using var engine = new ScanEngine(
            _client, new EmptySalesHistorySource(), Array.Empty<IPriceSource>(), settings,
            _snapshots, _scanRuns, _purchases, badActivityLog, _blacklist, _watchlist, executor, gate);

        ScanErrorEventArgs? error = null;
        engine.ScanError += (_, e) => error = e;

        await engine.StartAsync();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (engine.IsRunning && DateTime.UtcNow < deadline) await Task.Delay(20);

        Assert.False(engine.IsRunning);
        Assert.NotNull(error);
    }
}
