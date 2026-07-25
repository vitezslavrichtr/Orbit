using Microsoft.EntityFrameworkCore;
using Orbit.Core;
using Orbit.Data;

namespace Orbit.Tests;

/// <summary>
/// Pins ScanSnapshotRepository.QueryAsync's numeric filtering. SQLite has no decimal type — EF Core
/// stores decimal as TEXT — so the natural worry is that `WHERE ListedPrice >= @p` compares TEXT
/// lexicographically ("100.00" &lt; "20.00") and drops the wrong rows. Verified it does NOT: EF Core's
/// SQLite provider routes decimal comparisons through its `ef_compare` UDF, so the comparison is
/// numeric. These tests lock that in so a future query change (or a provider regression) that pushed
/// the money filters back to raw TEXT comparison would be caught instead of silently returning wrong
/// listings.
/// </summary>
public sealed class ScanSnapshotRepositoryTests : IDisposable
{
    private sealed class TempDbFactory : IDbContextFactory<OrbitDbContext>, IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-snap-{Guid.NewGuid():N}.db");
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
    private readonly ScanSnapshotRepository _repo;

    public ScanSnapshotRepositoryTests()
    {
        _repo = new ScanSnapshotRepository(_dbFactory);
    }

    public void Dispose() => _dbFactory.Dispose();

    private async Task SeedAsync(params decimal[] listedPrices)
    {
        var t = DateTime.UtcNow;
        var rows = listedPrices.Select((p, i) => new ScanSnapshotEntity
        {
            Marketplace = Marketplace.CSFloat,
            AssetId = $"a{i}",
            SkinName = "AK-47 | Redline",
            Wear = SkinWear.FieldTested,
            ListedPrice = p,
            Currency = "USD",
            EstimatedSellPrice = p * 2,
            Profit = p,               // mirror the price so the profit filter is exercised too
            ProfitPercent = 100m,
            ScanTimeUtc = t.AddSeconds(i),
        });
        await _repo.AddRangeAsync(rows);
    }

    [Fact]
    public async Task QueryAsync_MinPrice_ComparesNumericallyNotLexicographically()
    {
        // The classic trap: "100.00" sorts BEFORE "20.00" as text, so a lexicographic >= 20 would
        // wrongly exclude the $100 item.
        await SeedAsync(9m, 10m, 20m, 100m);

        var result = await _repo.QueryAsync(minPrice: 20m, maxPrice: null, minProfit: null, minProfitPercent: null, skinNameContains: null);

        var prices = result.Select(r => r.ListedPrice).OrderBy(p => p).ToList();
        Assert.Equal(new[] { 20m, 100m }, prices);
    }

    [Fact]
    public async Task QueryAsync_MaxPrice_ComparesNumerically()
    {
        await SeedAsync(9m, 10m, 20m, 100m);

        var result = await _repo.QueryAsync(minPrice: null, maxPrice: 20m, minProfit: null, minProfitPercent: null, skinNameContains: null);

        var prices = result.Select(r => r.ListedPrice).OrderBy(p => p).ToList();
        Assert.Equal(new[] { 9m, 10m, 20m }, prices);
    }

    [Fact]
    public async Task QueryAsync_MinMaxRange_KeepsOnlyThePriceBand()
    {
        await SeedAsync(5m, 9m, 10m, 20m, 100m, 250m);

        var result = await _repo.QueryAsync(minPrice: 10m, maxPrice: 100m, minProfit: null, minProfitPercent: null, skinNameContains: null);

        var prices = result.Select(r => r.ListedPrice).OrderBy(p => p).ToList();
        Assert.Equal(new[] { 10m, 20m, 100m }, prices);
    }

    [Fact]
    public async Task QueryAsync_MinProfit_ComparesNumerically()
    {
        await SeedAsync(9m, 20m, 100m); // Profit mirrors ListedPrice

        var result = await _repo.QueryAsync(minPrice: null, maxPrice: null, minProfit: 20m, minProfitPercent: null, skinNameContains: null);

        var profits = result.Select(r => r.Profit).OrderBy(p => p).ToList();
        Assert.Equal(new[] { 20m, 100m }, profits);
    }

    [Fact]
    public async Task QueryAsync_SkinNameFilterStillWorks()
    {
        await _dbFactory.CreateDbContext().Database.EnsureCreatedAsync();
        await _repo.AddRangeAsync([
            new ScanSnapshotEntity { Marketplace = Marketplace.CSFloat, AssetId = "x", SkinName = "AK-47 | Redline", Wear = SkinWear.FieldTested, ListedPrice = 50m, Currency = "USD", ScanTimeUtc = DateTime.UtcNow },
            new ScanSnapshotEntity { Marketplace = Marketplace.CSFloat, AssetId = "y", SkinName = "AWP | Asiimov", Wear = SkinWear.FieldTested, ListedPrice = 50m, Currency = "USD", ScanTimeUtc = DateTime.UtcNow },
        ]);

        var result = await _repo.QueryAsync(minPrice: null, maxPrice: null, minProfit: null, minProfitPercent: null, skinNameContains: "AWP");

        Assert.Single(result);
        Assert.Equal("AWP | Asiimov", result[0].SkinName);
    }
}
