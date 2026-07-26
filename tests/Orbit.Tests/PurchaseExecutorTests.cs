using Microsoft.EntityFrameworkCore;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;
using Orbit.Marketplaces;

namespace Orbit.Tests;

/// <summary>
/// Safety-net tests for the manual-approval path (Live + Confirmation mode). These exist because
/// approving a pending purchase spends real money: the executor must re-read safety state at
/// approval time instead of trusting the state captured when the purchase was queued.
/// Uses a real SQLite database (temp file) and a fake marketplace client that records whether
/// the real buy endpoint was ever hit.
/// </summary>
public sealed class PurchaseExecutorTests : IDisposable
{
    private sealed class TempDbFactory : IDbContextFactory<OrbitDbContext>, IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-test-{Guid.NewGuid():N}.db");
        private readonly DbContextOptions<OrbitDbContext> _options;

        public TempDbFactory()
        {
            _options = new DbContextOptionsBuilder<OrbitDbContext>()
                .UseSqlite($"Data Source={_path}")
                .Options;
            using var db = new OrbitDbContext(_options);
            db.Database.EnsureCreated();
        }

        public OrbitDbContext CreateDbContext() => new(_options);

        public void Dispose()
        {
            SqliteConnectionDisposer.ClearPools();
            try { File.Delete(_path); } catch (IOException) { /* best effort — temp dir */ }
        }
    }

    private static class SqliteConnectionDisposer
    {
        public static void ClearPools() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private sealed class FakeMarketplaceClient : IMarketplaceClient
    {
        public int BuyNowCalls { get; private set; }
        public Marketplace Marketplace => Marketplace.CSFloat;

        public Task<MarketplaceResult<IReadOnlyList<Listing>>> GetActiveListingsAsync(FilterCriteria? filter = null, CancellationToken ct = default) =>
            Task.FromResult<MarketplaceResult<IReadOnlyList<Listing>>>(
                new MarketplaceResult<IReadOnlyList<Listing>>.Success([]));

        public Task<MarketplaceResult<AccountStatus>> GetAccountStatusAsync(string? credentialOverride = null, CancellationToken ct = default) =>
            Task.FromResult<MarketplaceResult<AccountStatus>>(
                new MarketplaceResult<AccountStatus>.Success(new AccountStatus { Connected = true }));

        public Task<MarketplaceResult<PurchaseResult>> BuyNowAsync(string listingId, decimal expectedTotalPrice, CancellationToken ct = default)
        {
            BuyNowCalls++;
            return Task.FromResult<MarketplaceResult<PurchaseResult>>(
                new MarketplaceResult<PurchaseResult>.Success(new PurchaseResult
                {
                    Success = true,
                    MarketplaceOrderId = "order-1",
                    ActualPrice = expectedTotalPrice,
                }));
        }
    }

    private readonly TempDbFactory _dbFactory = new();
    private readonly FakeMarketplaceClient _client = new();
    private readonly PurchaseRepository _purchases;
    private readonly ActivityLogRepository _activityLog;
    private readonly AppSettingsService _settings;
    private readonly PurchaseExecutor _executor;

    public PurchaseExecutorTests()
    {
        _purchases = new PurchaseRepository(_dbFactory);
        _activityLog = new ActivityLogRepository(_dbFactory);
        _settings = new AppSettingsService(new SettingsRepository(_dbFactory), _activityLog);
        _executor = new PurchaseExecutor(_client, _purchases, _activityLog, _settings, new PurchaseGate());
    }

    public void Dispose() => _dbFactory.Dispose();

    private async Task<PurchaseEntity> SeedPendingLivePurchaseAsync(decimal price = 20m, string assetId = "a1")
    {
        var entity = new PurchaseEntity
        {
            AssetId = assetId,
            ListingId = "listing-1",
            Marketplace = Marketplace.CSFloat,
            SkinName = "AK-47 | Redline",
            PurchasePrice = price,
            EstimatedSellPrice = price * 2,
            ExpectedProfit = price,
            ExpectedProfitPercent = 100m,
            TradeMode = TradeMode.Live,
            Status = PurchaseStatus.PendingConfirmation,
            CreatedAtUtc = DateTime.UtcNow,
        };
        await _purchases.AddAsync(entity);
        return entity;
    }

    private Task SetSafetyAsync(bool emergencyStop = false, TradeMode tradeMode = TradeMode.Live,
        decimal? maxPurchasePrice = null, decimal? maxDailySpend = null) =>
        _settings.SaveSafetySettingsAsync(new SafetySettings
        {
            TradeMode = tradeMode,
            PurchaseMode = PurchaseMode.Confirmation,
            EmergencyStop = emergencyStop,
            MinProfitPercent = 0m,
            MaxPurchasePrice = maxPurchasePrice,
            MaxDailySpend = maxDailySpend,
        });

    [Fact]
    public async Task Confirm_EmergencyStopActive_DoesNotBuyAndStaysPending()
    {
        var entity = await SeedPendingLivePurchaseAsync();
        await SetSafetyAsync(emergencyStop: true);

        await _executor.ConfirmPendingAsync(entity.Id);

        Assert.Equal(0, _client.BuyNowCalls);
        var reloaded = await _purchases.GetByIdAsync(entity.Id);
        Assert.Equal(PurchaseStatus.PendingConfirmation, reloaded!.Status);
    }

    [Fact]
    public async Task Confirm_TradeModeSwitchedToSimulation_RecordsPaperTradeNotRealBuy()
    {
        var entity = await SeedPendingLivePurchaseAsync();
        await SetSafetyAsync(tradeMode: TradeMode.Simulation);

        await _executor.ConfirmPendingAsync(entity.Id);

        Assert.Equal(0, _client.BuyNowCalls);
        var reloaded = await _purchases.GetByIdAsync(entity.Id);
        Assert.Equal(PurchaseStatus.SimulatedFilled, reloaded!.Status);
        Assert.Equal(TradeMode.Simulation, reloaded.TradeMode);
    }

    [Fact]
    public async Task Confirm_ExceedsMaxPurchasePrice_DoesNotBuyAndStaysPending()
    {
        var entity = await SeedPendingLivePurchaseAsync(price: 100m);
        await SetSafetyAsync(maxPurchasePrice: 50m);

        await _executor.ConfirmPendingAsync(entity.Id);

        Assert.Equal(0, _client.BuyNowCalls);
        var reloaded = await _purchases.GetByIdAsync(entity.Id);
        Assert.Equal(PurchaseStatus.PendingConfirmation, reloaded!.Status);
    }

    [Fact]
    public async Task Confirm_WouldExceedMaxDailySpend_DoesNotBuyAndStaysPending()
    {
        // An already-filled live purchase today consumes most of the budget.
        await _purchases.AddAsync(new PurchaseEntity
        {
            AssetId = "a0",
            ListingId = "listing-0",
            Marketplace = Marketplace.CSFloat,
            SkinName = "Glock-18 | Fade",
            PurchasePrice = 90m,
            TradeMode = TradeMode.Live,
            Status = PurchaseStatus.Filled,
            CreatedAtUtc = DateTime.UtcNow,
            CompletedAtUtc = DateTime.UtcNow,
        });
        var entity = await SeedPendingLivePurchaseAsync(price: 20m);
        await SetSafetyAsync(maxDailySpend: 100m);

        await _executor.ConfirmPendingAsync(entity.Id);

        Assert.Equal(0, _client.BuyNowCalls);
        var reloaded = await _purchases.GetByIdAsync(entity.Id);
        Assert.Equal(PurchaseStatus.PendingConfirmation, reloaded!.Status);
    }

    [Fact]
    public async Task Confirm_LiveModeWithinLimits_ExecutesRealBuyOnce()
    {
        var entity = await SeedPendingLivePurchaseAsync(price: 20m);
        await SetSafetyAsync(maxPurchasePrice: 50m, maxDailySpend: 100m);

        await _executor.ConfirmPendingAsync(entity.Id);

        Assert.Equal(1, _client.BuyNowCalls);
        var reloaded = await _purchases.GetByIdAsync(entity.Id);
        Assert.Equal(PurchaseStatus.Filled, reloaded!.Status);
    }

    [Fact]
    public async Task Confirm_TwoConcurrentApprovalsOfDifferentRows_CannotBothExceedMaxDailySpend()
    {
        // Regression for the concurrent-approval daily-spend race: two DIFFERENT pending purchases
        // approved at the same instant (e.g. desktop UI + Discord) used to each read the same stale
        // spentToday, both pass the MaxDailySpend guard, and both buy — silently overrunning the
        // cap. The shared PurchaseGate must serialize them so the second sees the first's spend.
        var a = await SeedPendingLivePurchaseAsync(price: 60m, assetId: "a1");
        var b = await SeedPendingLivePurchaseAsync(price: 60m, assetId: "a2");
        await SetSafetyAsync(maxDailySpend: 100m); // one $60 fits; two ($120) must not

        await Task.WhenAll(
            Task.Run(() => _executor.ConfirmPendingAsync(a.Id)),
            Task.Run(() => _executor.ConfirmPendingAsync(b.Id)));

        var reloadedA = await _purchases.GetByIdAsync(a.Id);
        var reloadedB = await _purchases.GetByIdAsync(b.Id);
        var filled = new[] { reloadedA!, reloadedB! }.Count(p => p.Status == PurchaseStatus.Filled);
        var pending = new[] { reloadedA!, reloadedB! }.Count(p => p.Status == PurchaseStatus.PendingConfirmation);

        Assert.Equal(1, filled);   // exactly one bought
        Assert.Equal(1, pending);  // the other blocked by the cap, left retriable
        var settledSpend = await _purchases.GetSpentTodayAsync(TradeMode.Live);
        Assert.True(settledSpend <= 100m, $"daily spend cap overrun: settled {settledSpend}");
    }

    [Fact]
    public async Task Confirm_AlreadyFilled_DoesNothing()
    {
        var entity = await SeedPendingLivePurchaseAsync();
        await SetSafetyAsync();
        await _executor.ConfirmPendingAsync(entity.Id);
        Assert.Equal(1, _client.BuyNowCalls);

        // Second approval (e.g. double-click) must not buy again.
        await _executor.ConfirmPendingAsync(entity.Id);
        Assert.Equal(1, _client.BuyNowCalls);
    }

    [Fact]
    public async Task TryTransition_OnlyTheFirstCallSucceeds()
    {
        var entity = await SeedPendingLivePurchaseAsync();

        var first = await _purchases.TryTransitionStatusAsync(
            entity.Id, PurchaseStatus.PendingConfirmation, PurchaseStatus.Executing);
        var second = await _purchases.TryTransitionStatusAsync(
            entity.Id, PurchaseStatus.PendingConfirmation, PurchaseStatus.Executing);

        Assert.True(first);
        Assert.False(second); // the compare-and-swap only fires once — the double-spend guard
        var reloaded = await _purchases.GetByIdAsync(entity.Id);
        Assert.Equal(PurchaseStatus.Executing, reloaded!.Status);
    }

    [Fact]
    public async Task Confirm_RowLeftExecutingByCrash_IsNotReapprovedIntoASecondBuy()
    {
        // Simulate a purchase the process claimed but crashed before recording the outcome.
        var entity = await SeedPendingLivePurchaseAsync();
        await _purchases.TryTransitionStatusAsync(
            entity.Id, PurchaseStatus.PendingConfirmation, PurchaseStatus.Executing);
        await SetSafetyAsync(maxPurchasePrice: 50m, maxDailySpend: 100m);

        await _executor.ConfirmPendingAsync(entity.Id);

        Assert.Equal(0, _client.BuyNowCalls); // an in-flight/crashed row must never be re-bought
        Assert.Contains(await _purchases.GetExecutingAsync(), p => p.Id == entity.Id);
    }

    [Fact]
    public async Task ExecutingPurchases_CountAsInFlight_ForDedupAndDailyCount()
    {
        var entity = await SeedPendingLivePurchaseAsync(assetId: "a-exec");
        await _purchases.TryTransitionStatusAsync(
            entity.Id, PurchaseStatus.PendingConfirmation, PurchaseStatus.Executing);

        // An Executing asset must still count as "already taken" so a scan doesn't buy it again.
        Assert.Contains("a-exec", await _purchases.GetPurchasedOrPendingAssetIdsAsync());
        Assert.Equal(1, await _purchases.GetPurchaseCountTodayAsync(TradeMode.Live));
    }

    private async Task<PurchaseEntity> SeedFilledAsync(decimal price, string assetId, TradeMode mode = TradeMode.Live)
    {
        var entity = new PurchaseEntity
        {
            AssetId = assetId,
            ListingId = $"listing-{assetId}",
            Marketplace = Marketplace.CSFloat,
            SkinName = "AK-47 | Redline",
            PurchasePrice = price,
            TradeMode = mode,
            Status = PurchaseStatus.Filled,
            CreatedAtUtc = DateTime.UtcNow.AddDays(-3),
            CompletedAtUtc = DateTime.UtcNow.AddDays(-3),
        };
        await _purchases.AddAsync(entity);
        return entity;
    }

    [Fact]
    public async Task MarkSold_OnFilledHolding_RecordsSaleAndMovesOutOfHoldings()
    {
        var h = await SeedFilledAsync(100m, "sell-1");
        Assert.Contains(await _purchases.GetHoldingsAsync(TradeMode.Live), p => p.Id == h.Id);

        var ok = await _purchases.MarkSoldAsync(h.Id, salePrice: 150m, saleFeeRate: 0.10m, soldAtUtc: DateTime.UtcNow);

        Assert.True(ok);
        Assert.DoesNotContain(await _purchases.GetHoldingsAsync(TradeMode.Live), p => p.Id == h.Id);
        var sold = Assert.Single(await _purchases.GetSoldAsync(TradeMode.Live));
        Assert.Equal(150m, sold.SalePrice);
        Assert.Equal(0.10m, sold.SaleFeeRate);
        Assert.Equal(PurchaseStatus.Sold, sold.Status);
        Assert.NotNull(sold.SoldAtUtc);
    }

    [Fact]
    public async Task MarkSold_OnAlreadySoldOrPending_IsRejected()
    {
        var h = await SeedFilledAsync(100m, "sell-2");
        Assert.True(await _purchases.MarkSoldAsync(h.Id, 150m, 0m, DateTime.UtcNow));
        // A second sale of the same item must be refused.
        Assert.False(await _purchases.MarkSoldAsync(h.Id, 200m, 0m, DateTime.UtcNow));

        var pending = await SeedPendingLivePurchaseAsync(assetId: "sell-3");
        Assert.False(await _purchases.MarkSoldAsync(pending.Id, 150m, 0m, DateTime.UtcNow));
    }

    [Fact]
    public async Task MarkSold_ConcurrentDoubleSubmit_ExactlyOneSucceeds()
    {
        // The atomic UPDATE...WHERE Status IN (Filled, SimulatedFilled) must let only ONE of two
        // racing submits flip the row, so a double-clicked "Confirm sale" can't double-record.
        var h = await SeedFilledAsync(100m, "sell-race");

        var a = _purchases.MarkSoldAsync(h.Id, 150m, 0m, DateTime.UtcNow);
        var b = _purchases.MarkSoldAsync(h.Id, 200m, 0m, DateTime.UtcNow);
        var results = await Task.WhenAll(a, b);

        Assert.Single(results, r => r); // exactly one true
        Assert.Single(await _purchases.GetSoldAsync(TradeMode.Live)); // one sold row, not two writes
    }

    [Fact]
    public async Task Holdings_And_Sold_RespectTradeModeFilter()
    {
        await SeedFilledAsync(100m, "live-h", TradeMode.Live);
        await SeedFilledAsync(50m, "sim-h", TradeMode.Simulation);

        Assert.Single(await _purchases.GetHoldingsAsync(TradeMode.Live));
        Assert.Single(await _purchases.GetHoldingsAsync(TradeMode.Simulation));
        Assert.Equal(2, (await _purchases.GetHoldingsAsync()).Count);
    }
}
