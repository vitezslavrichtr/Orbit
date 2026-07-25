using Microsoft.EntityFrameworkCore;
using Orbit.Core;

namespace Orbit.Data;

public sealed class ActivityLogRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task LogAsync(ActivityEventType eventType, string message, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        db.ActivityLog.Add(new ActivityLogEntity
        {
            TimestampUtc = DateTime.UtcNow,
            EventType = eventType,
            Message = message,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<ActivityLogEntity>> GetRecentAsync(int count, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.ActivityLog
            .AsNoTracking()
            .OrderByDescending(a => a.TimestampUtc)
            .Take(count)
            .ToListAsync(ct);
    }

    /// <summary>Deletes log entries older than the retention window to keep the local DB small.</summary>
    public async Task PruneOlderThanAsync(TimeSpan retention, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var cutoff = DateTime.UtcNow - retention;
        await db.ActivityLog.Where(a => a.TimestampUtc < cutoff).ExecuteDeleteAsync(ct);
    }
}
