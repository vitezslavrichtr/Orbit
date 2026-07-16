using Microsoft.EntityFrameworkCore;
using Orbit.Core;

namespace Orbit.Data;

public sealed class PurchaseRepository(IDbContextFactory<OrbitDbContext> contextFactory)
{
    public async Task<int> AddAsync(PurchaseEntity purchase, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        db.Purchases.Add(purchase);
        await db.SaveChangesAsync(ct);
        return purchase.Id;
    }

    public async Task UpdateStatusAsync(int purchaseId, PurchaseStatus status, DateTimeOffset? completedAt,
        CancellationToken ct = default, TradeMode? tradeMode = null)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var purchase = await db.Purchases.FindAsync([purchaseId], ct);
        if (purchase is null) return;
        purchase.Status = status;
        purchase.CompletedAtUtc = completedAt?.UtcDateTime;
        if (tradeMode is { } mode) purchase.TradeMode = mode;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlySet<string>> GetPurchasedOrPendingAssetIdsAsync(CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var ids = await db.Purchases
            .Where(p => p.Status == PurchaseStatus.Filled
                        || p.Status == PurchaseStatus.SimulatedFilled
                        || p.Status == PurchaseStatus.PendingConfirmation)
            .Select(p => p.AssetId)
            .ToListAsync(ct);
        return ids.ToHashSet();
    }

    public async Task<decimal> GetSpentTodayAsync(TradeMode tradeMode, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var todayStartUtc = DateTime.UtcNow.Date;
        // SQLite's EF Core provider can't translate SUM() over decimal server-side —
        // pull today's (small) rowset into memory and sum client-side instead.
        var prices = await db.Purchases
            .Where(p => p.TradeMode == tradeMode
                        && (p.Status == PurchaseStatus.Filled || p.Status == PurchaseStatus.SimulatedFilled)
                        && p.CreatedAtUtc >= todayStartUtc)
            .Select(p => p.PurchasePrice)
            .ToListAsync(ct);
        return prices.Sum();
    }

    public async Task<int> GetPurchaseCountTodayAsync(TradeMode tradeMode, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var todayStartUtc = DateTime.UtcNow.Date;
        return await db.Purchases
            .Where(p => p.TradeMode == tradeMode
                        && (p.Status == PurchaseStatus.Filled
                            || p.Status == PurchaseStatus.SimulatedFilled
                            || p.Status == PurchaseStatus.PendingConfirmation)
                        && p.CreatedAtUtc >= todayStartUtc)
            .CountAsync(ct);
    }

    public async Task<List<PurchaseEntity>> GetRecentAsync(int count, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Purchases
            .OrderByDescending(p => p.CreatedAtUtc)
            .Take(count)
            .ToListAsync(ct);
    }

    public async Task<PurchaseEntity?> GetByIdAsync(int purchaseId, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Purchases.FindAsync([purchaseId], ct);
    }

    public async Task<List<PurchaseEntity>> GetPendingConfirmationAsync(CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Purchases
            .Where(p => p.Status == PurchaseStatus.PendingConfirmation)
            .OrderByDescending(p => p.CreatedAtUtc)
            .ToListAsync(ct);
    }
}
