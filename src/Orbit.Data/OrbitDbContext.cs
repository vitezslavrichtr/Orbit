using Microsoft.EntityFrameworkCore;

namespace Orbit.Data;

public sealed class OrbitDbContext(DbContextOptions<OrbitDbContext> options) : DbContext(options)
{
    public DbSet<ScanSnapshotEntity> ScanSnapshots => Set<ScanSnapshotEntity>();
    public DbSet<ScanRunEntity> ScanRuns => Set<ScanRunEntity>();
    public DbSet<PriceHistoryEntity> PriceHistory => Set<PriceHistoryEntity>();
    public DbSet<PurchaseEntity> Purchases => Set<PurchaseEntity>();
    public DbSet<ActivityLogEntity> ActivityLog => Set<ActivityLogEntity>();
    public DbSet<BlacklistEntity> Blacklist => Set<BlacklistEntity>();
    public DbSet<SettingEntity> Settings => Set<SettingEntity>();
    public DbSet<WatchlistEntity> Watchlist => Set<WatchlistEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SettingEntity>().HasKey(s => s.Key);

        modelBuilder.Entity<PurchaseEntity>()
            .HasIndex(p => p.AssetId);

        // Purchases is the money ledger — it's never pruned, so it only grows. Every hot-path query
        // filters by Status (the per-candidate spend/count/dedup checks in the scan loop, plus the
        // holdings/sold/pending reads), and the daily spend/count queries add a CreatedAtUtc range.
        // Without an index these were all full-table scans that got slower for the life of the
        // account; a composite (Status, CreatedAtUtc) serves both the Status-only and the
        // Status+date filters (SQLite can use the leading column alone).
        modelBuilder.Entity<PurchaseEntity>()
            .HasIndex(p => new { p.Status, p.CreatedAtUtc });

        modelBuilder.Entity<ScanSnapshotEntity>()
            .HasIndex(s => s.ScanTimeUtc);

        modelBuilder.Entity<ScanRunEntity>()
            .HasIndex(s => s.ScanTimeUtc);

        modelBuilder.Entity<PriceHistoryEntity>()
            .HasIndex(p => new { p.SkinName, p.Wear });

        modelBuilder.Entity<ActivityLogEntity>()
            .HasIndex(a => a.TimestampUtc);
    }

    /// <summary>Default DB location: %LOCALAPPDATA%\Orbit\orbit.db</summary>
    public static string GetDefaultDbPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orbit");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "orbit.db");
    }
}
