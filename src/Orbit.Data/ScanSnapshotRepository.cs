using Microsoft.EntityFrameworkCore;

namespace Orbit.Data;

public sealed class ScanSnapshotRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task AddRangeAsync(IEnumerable<ScanSnapshotEntity> snapshots, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        db.ScanSnapshots.AddRange(snapshots);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<ScanSnapshotEntity>> GetRecentAsync(int count, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.ScanSnapshots
            .AsNoTracking()
            .OrderByDescending(s => s.ScanTimeUtc)
            .Take(count)
            .ToListAsync(ct);
    }

    public async Task<List<ScanSnapshotEntity>> QueryAsync(
        decimal? minPrice, decimal? maxPrice, decimal? minProfit, decimal? minProfitPercent,
        string? skinNameContains, int take = 200, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.ScanSnapshots.AsNoTracking();

        if (minPrice is { } minP) query = query.Where(s => s.ListedPrice >= minP);
        if (maxPrice is { } maxP) query = query.Where(s => s.ListedPrice <= maxP);
        if (minProfit is { } minPr) query = query.Where(s => s.Profit >= minPr);
        if (minProfitPercent is { } minPp) query = query.Where(s => s.ProfitPercent >= minPp);
        if (!string.IsNullOrWhiteSpace(skinNameContains)) query = query.Where(s => s.SkinName.Contains(skinNameContains));

        return await query.OrderByDescending(s => s.ScanTimeUtc).Take(take).ToListAsync(ct);
    }

    /// <summary>Snapshots on or after <paramref name="sinceUtc"/> (null = all time), for statistics.</summary>
    public async Task<List<ScanSnapshotEntity>> GetSinceAsync(DateTime? sinceUtc, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.ScanSnapshots.AsNoTracking();
        if (sinceUtc is { } since) query = query.Where(s => s.ScanTimeUtc >= since);
        return await query.ToListAsync(ct);
    }

    /// <summary>Deletes snapshots older than the retention window to keep the local DB small.</summary>
    public async Task PruneOlderThanAsync(TimeSpan retention, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var cutoff = DateTime.UtcNow - retention;
        await db.ScanSnapshots.Where(s => s.ScanTimeUtc < cutoff).ExecuteDeleteAsync(ct);
    }
}
