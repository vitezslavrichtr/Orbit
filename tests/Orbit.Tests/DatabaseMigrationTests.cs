using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Orbit.Core;
using Orbit.Data;

namespace Orbit.Tests;

/// <summary>
/// Exercises the PRODUCTION schema path — App.OnStartup calls MigrateAsync, but every other test
/// builds the schema with EnsureCreated (which bypasses migrations entirely). So a broken or
/// non-applying migration would slip past the rest of the suite; these run the real migration chain
/// on a fresh file and assert it lands, round-trips, and carries the hot-path index.
/// </summary>
public sealed class DatabaseMigrationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-migrate-{Guid.NewGuid():N}.db");

    private DbContextOptions<OrbitDbContext> Options() =>
        new DbContextOptionsBuilder<OrbitDbContext>().UseSqlite($"Data Source={_path}").Options;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(_path + suffix); } catch (IOException) { /* temp */ }
    }

    [Fact]
    public async Task MigrateAsync_OnAFreshDatabase_AppliesTheWholeChainWithNoPendingMigrations()
    {
        await using var db = new OrbitDbContext(Options());
        await db.Database.MigrateAsync();

        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();

        Assert.NotEmpty(applied);
        Assert.Empty(pending);
    }

    [Fact]
    public async Task MigratedSchema_HasTheHotPathPurchaseStatusIndex()
    {
        await using var db = new OrbitDbContext(Options());
        await db.Database.MigrateAsync();

        var connection = (SqliteConnection)db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'Purchases';";
        var indexes = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync()) indexes.Add(reader.GetString(0));

        Assert.Contains("IX_Purchases_Status_CreatedAtUtc", indexes);
    }

    [Fact]
    public async Task MigratedSchema_RoundTripsAPurchaseRow()
    {
        await using (var db = new OrbitDbContext(Options()))
            await db.Database.MigrateAsync();

        var repo = new PurchaseRepository(new SingleOptionsFactory(Options()));
        var id = await repo.AddAsync(new PurchaseEntity
        {
            AssetId = "asset-1",
            ListingId = "listing-1",
            Marketplace = Marketplace.CSFloat,
            SkinName = "AK-47 | Redline",
            Wear = SkinWear.FieldTested,
            PurchasePrice = 12.34m,
            TradeMode = TradeMode.Simulation,
            Status = PurchaseStatus.SimulatedFilled,
            CreatedAtUtc = DateTime.UtcNow,
        });

        var loaded = await repo.GetByIdAsync(id);
        Assert.NotNull(loaded);
        Assert.Equal(12.34m, loaded!.PurchasePrice); // decimal precision survives the TEXT round-trip
        Assert.Equal(PurchaseStatus.SimulatedFilled, loaded.Status);
    }

    /// <summary>Minimal IDbContextFactory over a fixed options instance (the DB file already exists
    /// and is migrated), so the repository-under-test opens against the same migrated file.</summary>
    private sealed class SingleOptionsFactory(DbContextOptions<OrbitDbContext> options) : IDbContextFactory<OrbitDbContext>
    {
        public OrbitDbContext CreateDbContext() => new(options);
    }
}
