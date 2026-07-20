using Microsoft.EntityFrameworkCore;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;
using Orbit.Marketplaces;

namespace Orbit.Tests;

public sealed class PortfolioServiceTests : IDisposable
{
    private sealed class TempDbFactory : IDbContextFactory<OrbitDbContext>, IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-pf-{Guid.NewGuid():N}.db");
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

    /// <summary>Returns a fixed set of recent sales for any item, so valuations are deterministic.</summary>
    private sealed class FakeSalesHistory(decimal? pricePerSale) : ISalesHistorySource
    {
        public Marketplace Marketplace => Marketplace.CSFloat;

        public Task<MarketplaceResult<IReadOnlyList<RecentSale>>> GetRecentSalesAsync(string marketHashName, CancellationToken ct = default)
        {
            IReadOnlyList<RecentSale> sales = pricePerSale is { } p
                ?
                [
                    new RecentSale { Price = p, Float = 0.10, SoldAt = DateTimeOffset.UtcNow.AddDays(-1) },
                    new RecentSale { Price = p, Float = 0.10, SoldAt = DateTimeOffset.UtcNow.AddDays(-2) },
                    new RecentSale { Price = p, Float = 0.10, SoldAt = DateTimeOffset.UtcNow.AddDays(-3) },
                ]
                : [];
            return Task.FromResult<MarketplaceResult<IReadOnlyList<RecentSale>>>(
                new MarketplaceResult<IReadOnlyList<RecentSale>>.Success(sales));
        }
    }

    private readonly TempDbFactory _dbFactory = new();
    private readonly PurchaseRepository _purchases;
    private readonly AppSettingsService _settings;

    public PortfolioServiceTests()
    {
        _purchases = new PurchaseRepository(_dbFactory);
        var activity = new ActivityLogRepository(_dbFactory);
        _settings = new AppSettingsService(new SettingsRepository(_dbFactory), activity);
    }

    public void Dispose() => _dbFactory.Dispose();

    private async Task AddAsync(string assetId, decimal purchase, PurchaseStatus status,
        decimal? salePrice = null, decimal? saleFeeRate = null, DateTime? soldAt = null,
        DateTime? completedAt = null, double? floatValue = 0.10)
    {
        await _purchases.AddAsync(new PurchaseEntity
        {
            AssetId = assetId,
            ListingId = $"l-{assetId}",
            Marketplace = Marketplace.CSFloat,
            SkinName = "AK-47 | Redline",
            Wear = SkinWear.FieldTested,
            Float = floatValue,
            PurchasePrice = purchase,
            TradeMode = TradeMode.Live,
            Status = status,
            CreatedAtUtc = completedAt ?? DateTime.UtcNow.AddDays(-5),
            CompletedAtUtc = completedAt ?? DateTime.UtcNow.AddDays(-5),
            SalePrice = salePrice,
            SaleFeeRate = saleFeeRate,
            SoldAtUtc = soldAt,
        });
    }

    [Fact]
    public async Task Build_RealizedMetrics_SumWinsLossesRoiAndReturns()
    {
        // Winner: bought 100, sold 150 @0% fee -> +50. Loser: bought 100, sold 80 -> -20.
        await AddAsync("w", 100m, PurchaseStatus.Sold, salePrice: 150m, saleFeeRate: 0m,
            soldAt: DateTime.UtcNow.AddDays(-1), completedAt: DateTime.UtcNow.AddDays(-3));
        await AddAsync("l", 100m, PurchaseStatus.Sold, salePrice: 80m, saleFeeRate: 0m,
            soldAt: DateTime.UtcNow.AddDays(-1), completedAt: DateTime.UtcNow.AddDays(-2));

        var view = await new PortfolioService(_purchases, new FakeSalesHistory(null), _settings).BuildAsync(TradeMode.Live);

        Assert.Equal(2, view.Summary.SoldCount);
        Assert.Equal(200m, view.Summary.TotalInvested);
        Assert.Equal(230m, view.Summary.TotalReturned);
        Assert.Equal(30m, view.Summary.RealizedProfit);
        Assert.Equal(1, view.Summary.Wins);
        Assert.Equal(1, view.Summary.Losses);
        Assert.Equal(50m, view.Summary.WinRatePercent);
        Assert.NotNull(view.Summary.AverageHoldTime);
    }

    [Fact]
    public async Task Build_UnrealizedMetrics_ValuesHoldingsAgainstRecentSales()
    {
        // Two holdings bought at 100 each; current sale price 150, CSFloat 2% fee -> net 147 -> +47 each.
        await AddAsync("h1", 100m, PurchaseStatus.Filled);
        await AddAsync("h2", 100m, PurchaseStatus.Filled);

        var view = await new PortfolioService(_purchases, new FakeSalesHistory(150m), _settings).BuildAsync(TradeMode.Live);

        Assert.Equal(2, view.Summary.HoldingsCount);
        Assert.Equal(2, view.Summary.PricedHoldings);
        Assert.Equal(200m, view.Summary.CapitalDeployed);
        Assert.Equal(294m, view.Summary.CurrentInventoryValue); // 147 * 2
        Assert.Equal(94m, view.Summary.UnrealizedProfit);       // 47 * 2
        Assert.All(view.Holdings, h => Assert.Equal(150m, h.CurrentValue));
    }

    [Fact]
    public async Task Build_UnpriceableHolding_IsCountedButNotValued()
    {
        await AddAsync("h1", 100m, PurchaseStatus.Filled);
        // No sales available -> can't price it.
        var view = await new PortfolioService(_purchases, new FakeSalesHistory(null), _settings).BuildAsync(TradeMode.Live);

        Assert.Equal(1, view.Summary.HoldingsCount);
        Assert.Equal(0, view.Summary.PricedHoldings);
        Assert.Equal(100m, view.Summary.CapitalDeployed);
        Assert.Equal(0m, view.Summary.UnrealizedProfit);
        Assert.Null(Assert.Single(view.Holdings).CurrentValue);
    }

    [Fact]
    public async Task Build_TotalProfit_IsRealizedPlusUnrealized()
    {
        await AddAsync("sold", 100m, PurchaseStatus.Sold, salePrice: 150m, saleFeeRate: 0m,
            soldAt: DateTime.UtcNow.AddDays(-1));            // +50 realized
        await AddAsync("held", 100m, PurchaseStatus.Filled); // +47 unrealized (150 @2%)

        var view = await new PortfolioService(_purchases, new FakeSalesHistory(150m), _settings).BuildAsync(TradeMode.Live);

        Assert.Equal(50m, view.Summary.RealizedProfit);
        Assert.Equal(47m, view.Summary.UnrealizedProfit);
        Assert.Equal(97m, view.Summary.TotalProfit);
    }
}
