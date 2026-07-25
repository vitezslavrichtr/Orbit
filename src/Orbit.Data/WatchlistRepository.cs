using Microsoft.EntityFrameworkCore;

namespace Orbit.Data;

public sealed class WatchlistRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task<List<WatchlistEntity>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Watchlist.AsNoTracking().OrderByDescending(w => w.CreatedAtUtc).ToListAsync(ct);
    }

    public async Task<List<WatchlistEntity>> GetEnabledAsync(CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Watchlist.AsNoTracking().Where(w => w.Enabled).ToListAsync(ct);
    }

    public async Task<int> AddAsync(WatchlistEntity entry, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        db.Watchlist.Add(entry);
        await db.SaveChangesAsync(ct);
        return entry.Id;
    }

    public async Task SetEnabledAsync(int id, bool enabled, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await db.Watchlist.Where(w => w.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Enabled, enabled), ct);
    }

    public async Task MarkAlertedAsync(int id, DateTime whenUtc, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await db.Watchlist.Where(w => w.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastAlertedAtUtc, whenUtc), ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        await db.Watchlist.Where(w => w.Id == id).ExecuteDeleteAsync(ct);
    }
}
