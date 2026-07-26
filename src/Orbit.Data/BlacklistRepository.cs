using Microsoft.EntityFrameworkCore;

namespace Orbit.Data;

public sealed class BlacklistRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task AddAsync(string skinNameOrAssetId, string? reason, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        db.Blacklist.Add(new BlacklistEntity
        {
            SkinNameOrAssetId = skinNameOrAssetId,
            Reason = reason,
            AddedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(int id, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var entity = await db.Blacklist.FindAsync([id], ct);
        if (entity is null) return;
        db.Blacklist.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<BlacklistEntity>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Blacklist.AsNoTracking().OrderByDescending(b => b.AddedAtUtc).ToListAsync(ct);
    }

    public async Task<bool> IsBlacklistedAsync(string skinName, string assetId, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Blacklist.AnyAsync(b => b.SkinNameOrAssetId == skinName || b.SkinNameOrAssetId == assetId, ct);
    }
}
