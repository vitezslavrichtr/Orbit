using Orbit.Core;
using Orbit.Data;

namespace Orbit.Engine;

public enum StatsPeriod { Today, Week, Month, Lifetime }

/// <summary>A labelled row in a breakdown (marketplace, top skins), with a count and a value.</summary>
public sealed record BreakdownItem(string Label, int Count, decimal Value);

public sealed record StatisticsSummary(
    StatsPeriod Period,
    int TotalScans,
    long ListingsScanned,
    int OpportunitiesFound,
    double AverageScanMs,
    int Purchases,
    int Attempts,
    decimal SuccessRatePercent,
    decimal AverageOpportunityProfit,
    decimal AverageOpportunityProfitPercent,
    decimal BestTradeProfit,
    string? BestTradeLabel,
    // True when BestTrade is an actual realized SALE. False means it's the best opportunity SEEN
    // (a hypothetical), which must not be presented as a completed trade.
    bool BestTradeIsRealized,
    IReadOnlyList<BreakdownItem> MarketplaceBreakdown,
    IReadOnlyList<BreakdownItem> TopSkins);

/// <summary>
/// Aggregates scan/purchase telemetry into per-period statistics (today / last 7d / last 30d /
/// lifetime). Read-only reporting over ScanRuns, ScanSnapshots and Purchases.
/// </summary>
public sealed class StatisticsService(
    ScanRunRepository scanRuns, ScanSnapshotRepository snapshots, PurchaseRepository purchases)
{
    public async Task<StatisticsSummary> BuildAsync(StatsPeriod period, CancellationToken ct = default)
    {
        var since = CutoffFor(period);

        var runs = await scanRuns.GetSinceAsync(since, ct);
        var snaps = await snapshots.GetSinceAsync(since, ct);
        var buys = await purchases.GetCreatedSinceAsync(since, ct);

        var totalScans = runs.Count;
        var listingsScanned = runs.Sum(r => (long)r.ListingsScanned);
        var avgScanMs = runs.Count == 0 ? 0d : runs.Average(r => r.DurationMs);

        // Acquisitions (things that became or are becoming owned).
        var acquired = buys.Count(p => p.Status is PurchaseStatus.Filled or PurchaseStatus.SimulatedFilled
            or PurchaseStatus.Sold or PurchaseStatus.Executing);

        // Live success rate: decided attempts = filled+sold (success) vs failed.
        var successes = buys.Count(p => p.TradeMode == TradeMode.Live && p.Status is PurchaseStatus.Filled or PurchaseStatus.Sold);
        var failures = buys.Count(p => p.TradeMode == TradeMode.Live && p.Status == PurchaseStatus.Failed);
        var attempts = successes + failures;
        var successRate = attempts == 0 ? 0m : Math.Round((decimal)successes / attempts * 100m, 1, MidpointRounding.AwayFromZero);

        var avgProfit = snaps.Count == 0 ? 0m : Math.Round(snaps.Average(s => s.Profit), 2, MidpointRounding.AwayFromZero);
        var avgProfitPct = snaps.Count == 0 ? 0m : Math.Round(snaps.Average(s => s.ProfitPercent), 2, MidpointRounding.AwayFromZero);

        // Best trade: prefer a realized sale in the period; fall back to the best opportunity seen.
        decimal bestProfit = 0m;
        string? bestLabel = null;
        var sold = buys.Where(p => p.Status == PurchaseStatus.Sold).ToList();
        var bestIsRealized = sold.Count > 0;
        if (sold.Count > 0)
        {
            var best = sold
                .Select(p => (p.SkinName, Profit: TradeMetrics.Realized(
                    p.PurchasePrice, p.SalePrice ?? 0m, p.SaleFeeRate ?? 0m,
                    p.CompletedAtUtc ?? p.CreatedAtUtc, p.SoldAtUtc ?? p.CreatedAtUtc).RealizedProfit))
                .OrderByDescending(x => x.Profit).First();
            bestProfit = best.Profit;
            bestLabel = best.SkinName;
        }
        else if (snaps.Count > 0)
        {
            var best = snaps.OrderByDescending(s => s.Profit).First();
            bestProfit = best.Profit;
            bestLabel = best.SkinName;
        }

        var marketplaceBreakdown = snaps
            .GroupBy(s => s.Marketplace)
            .Select(g => new BreakdownItem(g.Key.ToString(), g.Count(), Math.Round(g.Sum(s => s.Profit), 2, MidpointRounding.AwayFromZero)))
            .OrderByDescending(b => b.Count)
            .ToList();

        var topSkins = snaps
            .GroupBy(s => s.SkinName)
            .Select(g => new BreakdownItem(g.Key, g.Count(), Math.Round(g.Sum(s => s.Profit), 2, MidpointRounding.AwayFromZero)))
            .OrderByDescending(b => b.Count)
            .Take(6)
            .ToList();

        return new StatisticsSummary(
            period, totalScans, listingsScanned, snaps.Count, avgScanMs,
            acquired, attempts, successRate, avgProfit, avgProfitPct,
            bestProfit, bestLabel, bestIsRealized, marketplaceBreakdown, topSkins);
    }

    // "Today/Week/Month" are the user's LOCAL calendar windows, so the boundary is local
    // midnight expressed as the equivalent UTC instant (stored timestamps are UTC). Using
    // DateTime.UtcNow.Date instead made the windows reset at UTC midnight — up to a couple of
    // hours off the user's actual midnight — so activity near midnight landed in the wrong bucket.
    private static DateTime? CutoffFor(StatsPeriod period) => period switch
    {
        StatsPeriod.Today => DateTime.Today.ToUniversalTime(),
        StatsPeriod.Week => DateTime.Today.AddDays(-6).ToUniversalTime(),
        StatsPeriod.Month => DateTime.Today.AddDays(-29).ToUniversalTime(),
        _ => null,
    };
}
