using Microsoft.EntityFrameworkCore;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.Tests;

public sealed class StatisticsServiceTests : IDisposable
{
    private sealed class TempDbFactory : IDbContextFactory<OrbitDbContext>, IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-stats-{Guid.NewGuid():N}.db");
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

    private readonly TempDbFactory _dbFactory = new();
    private readonly ScanRunRepository _runs;
    private readonly ScanSnapshotRepository _snaps;
    private readonly PurchaseRepository _purchases;
    private readonly StatisticsService _stats;

    public StatisticsServiceTests()
    {
        _runs = new ScanRunRepository(_dbFactory);
        _snaps = new ScanSnapshotRepository(_dbFactory);
        _purchases = new PurchaseRepository(_dbFactory);
        _stats = new StatisticsService(_runs, _snaps, _purchases);
    }

    public void Dispose() => _dbFactory.Dispose();

    [Fact]
    public async Task Build_LifetimeScanTelemetry_SumsAndAverages()
    {
        await _runs.AddAsync(new ScanRunEntity { ScanTimeUtc = DateTime.UtcNow.AddMinutes(-10), ListingsScanned = 50, Matched = 3, Purchased = 1, DurationMs = 200 });
        await _runs.AddAsync(new ScanRunEntity { ScanTimeUtc = DateTime.UtcNow.AddMinutes(-5), ListingsScanned = 50, Matched = 1, Purchased = 0, DurationMs = 400 });

        var s = await _stats.BuildAsync(StatsPeriod.Lifetime);

        Assert.Equal(2, s.TotalScans);
        Assert.Equal(100, s.ListingsScanned);
        Assert.Equal(300d, s.AverageScanMs);
    }

    [Fact]
    public async Task Build_OpportunitiesAndBreakdowns_FromSnapshots()
    {
        await AddSnapshotAsync("AK-47 | Redline", Marketplace.CSFloat, profit: 5m, pct: 10m);
        await AddSnapshotAsync("AK-47 | Redline", Marketplace.CSFloat, profit: 7m, pct: 12m);
        await AddSnapshotAsync("AWP | Asiimov", Marketplace.CSFloat, profit: 20m, pct: 15m);

        var s = await _stats.BuildAsync(StatsPeriod.Lifetime);

        Assert.Equal(3, s.OpportunitiesFound);
        Assert.Equal("CSFloat", Assert.Single(s.MarketplaceBreakdown).Label);
        Assert.Equal(3, s.MarketplaceBreakdown[0].Count);
        Assert.Equal("AK-47 | Redline", s.TopSkins[0].Label); // most opportunities
        Assert.Equal(2, s.TopSkins[0].Count);
    }

    [Fact]
    public async Task Build_SuccessRate_CountsLiveFilledVsFailed()
    {
        await AddPurchaseAsync(PurchaseStatus.Filled, TradeMode.Live);
        await AddPurchaseAsync(PurchaseStatus.Sold, TradeMode.Live);
        await AddPurchaseAsync(PurchaseStatus.Failed, TradeMode.Live);
        await AddPurchaseAsync(PurchaseStatus.SimulatedFilled, TradeMode.Simulation); // ignored for success rate

        var s = await _stats.BuildAsync(StatsPeriod.Lifetime);

        Assert.Equal(3, s.Attempts);                        // filled + sold + failed
        Assert.Equal(66.7m, s.SuccessRatePercent);          // 2/3
        Assert.Equal(3, s.Purchases);                       // filled + sold + simulated (failed is not an acquisition)
    }

    [Fact]
    public async Task Build_BestTrade_PrefersRealizedSaleOverOpportunity()
    {
        await AddSnapshotAsync("AWP | Asiimov", Marketplace.CSFloat, profit: 99m, pct: 20m);
        await AddPurchaseAsync(PurchaseStatus.Sold, TradeMode.Live, purchase: 100m, sale: 150m, feeRate: 0m,
            skin: "Karambit | Fade");

        var s = await _stats.BuildAsync(StatsPeriod.Lifetime);

        Assert.Equal("Karambit | Fade", s.BestTradeLabel);  // realized wins over the 99 opportunity
        Assert.Equal(50m, s.BestTradeProfit);
    }

    [Fact]
    public async Task Build_TodayPeriod_ExcludesOlderRows()
    {
        await _runs.AddAsync(new ScanRunEntity { ScanTimeUtc = DateTime.UtcNow.AddDays(-2), ListingsScanned = 50, DurationMs = 100 });
        await _runs.AddAsync(new ScanRunEntity { ScanTimeUtc = DateTime.UtcNow, ListingsScanned = 50, DurationMs = 100 });

        var today = await _stats.BuildAsync(StatsPeriod.Today);
        var lifetime = await _stats.BuildAsync(StatsPeriod.Lifetime);

        Assert.Equal(1, today.TotalScans);
        Assert.Equal(2, lifetime.TotalScans);
    }

    private Task AddSnapshotAsync(string skin, Marketplace marketplace, decimal profit, decimal pct) =>
        _snaps.AddRangeAsync([new ScanSnapshotEntity
        {
            Marketplace = marketplace, AssetId = Guid.NewGuid().ToString("N"), SkinName = skin,
            Wear = SkinWear.FieldTested, ListedPrice = 10m, Currency = "USD",
            EstimatedSellPrice = 10m + profit, Profit = profit, ProfitPercent = pct,
            ScanTimeUtc = DateTime.UtcNow.AddMinutes(-1),
        }]);

    private Task AddPurchaseAsync(PurchaseStatus status, TradeMode mode, decimal purchase = 10m,
        decimal? sale = null, decimal? feeRate = null, string skin = "AK-47 | Redline") =>
        _purchases.AddAsync(new PurchaseEntity
        {
            AssetId = Guid.NewGuid().ToString("N"), ListingId = "l", Marketplace = Marketplace.CSFloat,
            SkinName = skin, PurchasePrice = purchase, TradeMode = mode, Status = status,
            CreatedAtUtc = DateTime.UtcNow.AddMinutes(-1), CompletedAtUtc = DateTime.UtcNow.AddMinutes(-1),
            SalePrice = sale, SaleFeeRate = feeRate, SoldAtUtc = sale is null ? null : DateTime.UtcNow,
        });
}
