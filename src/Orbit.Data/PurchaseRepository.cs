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

    /// <summary>
    /// Atomically flips a purchase from <paramref name="expected"/> to <paramref name="next"/>,
    /// returning true only for the caller that actually made the change. Implemented as a single
    /// UPDATE ... WHERE Status = expected so two concurrent approvals (or a re-approval of a row
    /// already claimed) can't both pass a check-then-act guard and both reach the buy endpoint.
    /// </summary>
    public async Task<bool> TryTransitionStatusAsync(
        int purchaseId, PurchaseStatus expected, PurchaseStatus next, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var rows = await db.Purchases
            .Where(p => p.Id == purchaseId && p.Status == expected)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, next), ct);
        return rows == 1;
    }

    /// <summary>Purchases left mid-flight by a crash (claimed for a buy, outcome unknown).</summary>
    public async Task<List<PurchaseEntity>> GetExecutingAsync(CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Purchases.AsNoTracking().Where(p => p.Status == PurchaseStatus.Executing).ToListAsync(ct);
    }

    public async Task<IReadOnlySet<string>> GetPurchasedOrPendingAssetIdsAsync(CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var ids = await db.Purchases
            .Where(p => p.Status == PurchaseStatus.Filled
                        || p.Status == PurchaseStatus.SimulatedFilled
                        || p.Status == PurchaseStatus.PendingConfirmation
                        || p.Status == PurchaseStatus.Executing)
            .Select(p => p.AssetId)
            .ToListAsync(ct);
        return ids.ToHashSet();
    }

    public async Task<decimal> GetSpentTodayAsync(TradeMode tradeMode, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        // "Today" is the user's LOCAL calendar day, expressed as the equivalent UTC instant so it
        // compares against the UTC-stored CreatedAtUtc. DateTime.UtcNow.Date reset the daily cap at
        // UTC midnight — a couple of hours off the user's local midnight.
        var todayStartUtc = DateTime.Today.ToUniversalTime();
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
        // Local calendar day as a UTC instant — see GetSpentTodayAsync.
        var todayStartUtc = DateTime.Today.ToUniversalTime();
        return await db.Purchases
            .Where(p => p.TradeMode == tradeMode
                        && (p.Status == PurchaseStatus.Filled
                            || p.Status == PurchaseStatus.SimulatedFilled
                            || p.Status == PurchaseStatus.PendingConfirmation
                            || p.Status == PurchaseStatus.Executing)
                        && p.CreatedAtUtc >= todayStartUtc)
            .CountAsync(ct);
    }

    public async Task<List<PurchaseEntity>> GetRecentAsync(int count, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        return await db.Purchases
            .AsNoTracking()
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
            .AsNoTracking()
            .Where(p => p.Status == PurchaseStatus.PendingConfirmation)
            .OrderByDescending(p => p.CreatedAtUtc)
            .ToListAsync(ct);
    }

    /// <summary>All purchases created on or after <paramref name="sinceUtc"/> (null = all time), for statistics.</summary>
    public async Task<List<PurchaseEntity>> GetCreatedSinceAsync(DateTime? sinceUtc, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.Purchases.AsNoTracking();
        if (sinceUtc is { } since) query = query.Where(p => p.CreatedAtUtc >= since);
        return await query.ToListAsync(ct);
    }

    /// <summary>
    /// Current inventory: filled purchases (real or simulated, per <paramref name="tradeMode"/>)
    /// that haven't been recorded as sold yet.
    /// </summary>
    public async Task<List<PurchaseEntity>> GetHoldingsAsync(TradeMode? tradeMode = null, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.Purchases.AsNoTracking().Where(p =>
            p.Status == PurchaseStatus.Filled || p.Status == PurchaseStatus.SimulatedFilled);
        if (tradeMode is { } mode) query = query.Where(p => p.TradeMode == mode);
        return await query.OrderByDescending(p => p.CompletedAtUtc ?? p.CreatedAtUtc).ToListAsync(ct);
    }

    /// <summary>Completed round trips (recorded as sold), newest first.</summary>
    public async Task<List<PurchaseEntity>> GetSoldAsync(TradeMode? tradeMode = null, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        var query = db.Purchases.AsNoTracking().Where(p => p.Status == PurchaseStatus.Sold);
        if (tradeMode is { } mode) query = query.Where(p => p.TradeMode == mode);
        return await query.OrderByDescending(p => p.SoldAtUtc).ToListAsync(ct);
    }

    /// <summary>
    /// Records a filled holding as sold. Only a Filled/SimulatedFilled row can be sold, so a
    /// double-submit or selling an already-sold/pending item is a no-op that returns false.
    /// </summary>
    public async Task<bool> MarkSoldAsync(
        int purchaseId, decimal salePrice, decimal saleFeeRate, DateTime soldAtUtc, CancellationToken ct = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct);
        // A single atomic UPDATE ... WHERE Status IN (Filled, SimulatedFilled), matching the
        // TryTransitionStatusAsync pattern, instead of load-check-modify-save. This closes the
        // check-then-act window on the money ledger: a rapid double-submit of "Confirm sale" (or
        // selling an already-sold item) can't have two callers both read Filled and both write —
        // exactly one UPDATE affects the row, and only that caller gets true.
        var rows = await db.Purchases
            .Where(p => p.Id == purchaseId
                        && (p.Status == PurchaseStatus.Filled || p.Status == PurchaseStatus.SimulatedFilled))
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, PurchaseStatus.Sold)
                .SetProperty(p => p.SalePrice, (decimal?)salePrice)
                .SetProperty(p => p.SaleFeeRate, (decimal?)saleFeeRate)
                .SetProperty(p => p.SoldAtUtc, (DateTime?)soldAtUtc), ct);
        return rows == 1;
    }
}
