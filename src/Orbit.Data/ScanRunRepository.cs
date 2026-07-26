using Microsoft.EntityFrameworkCore;

namespace Orbit.Data;

/// <summary>Structured per-scan telemetry backing the Statistics page.</summary>
public sealed class ScanRunRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task AddAsync(ScanRunEntity run, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        db.ScanRuns.Add(run);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Scan runs on or after <paramref name="sinceUtc"/> (null = all time).</summary>
    public async Task<List<ScanRunEntity>> GetSinceAsync(DateTime? sinceUtc, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.ScanRuns.AsNoTracking();
        if (sinceUtc is { } since) query = query.Where(r => r.ScanTimeUtc >= since);
        return await query.OrderByDescending(r => r.ScanTimeUtc).ToListAsync(ct);
    }

    /// <summary>Deletes runs older than the retention window to keep the local DB small.</summary>
    public async Task PruneOlderThanAsync(TimeSpan retention, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var cutoff = DateTime.UtcNow - retention;
        await db.ScanRuns.Where(r => r.ScanTimeUtc < cutoff).ExecuteDeleteAsync(ct);
    }
}
