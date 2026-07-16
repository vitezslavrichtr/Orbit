using Microsoft.EntityFrameworkCore;

namespace Orbit.Data;

public sealed class PriceHistoryRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task UpsertAsync(PriceHistoryEntity reference, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var existing = await db.PriceHistory
            .FirstOrDefaultAsync(p => p.SkinName == reference.SkinName && p.Wear == reference.Wear, ct);

        if (existing is null)
        {
            db.PriceHistory.Add(reference);
        }
        else
        {
            existing.MedianPrice = reference.MedianPrice;
            existing.RecentSalePrice = reference.RecentSalePrice;
            existing.SampleSize = reference.SampleSize;
            existing.SourcesCsv = reference.SourcesCsv;
            existing.LastUpdatedUtc = reference.LastUpdatedUtc;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<PriceHistoryEntity?> GetAsync(string skinName, Core.SkinWear wear, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.PriceHistory.FirstOrDefaultAsync(p => p.SkinName == skinName && p.Wear == wear, ct);
    }
}
