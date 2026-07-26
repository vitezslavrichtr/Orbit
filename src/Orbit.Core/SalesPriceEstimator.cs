namespace Orbit.Core;

/// <summary>
/// Turns a raw sales-history feed into a single price estimate for one specific listing. Pure
/// math, no I/O, fully unit-tested — mirrors <see cref="ProfitCalculator"/>.
///
/// Sales are first restricted to a rolling window (recent sales matter more than old ones).
/// Within that window, sales are matched to the listing by float: an exact (rounded to 3
/// decimals) float match is preferred, but when none exists the float tolerance widens in 0.001
/// steps (capped at ±0.03 — wear bands are already ~0.07+ wide beyond that, so floats stop being
/// comparable) until at least <see cref="MinComparableSamples"/> matches are found or the cap is
/// hit. The matched sales are then averaged, weighted by how close their float is to the target
/// and how recent the sale is.
/// </summary>
public static class SalesPriceEstimator
{
    private const double InitialTolerance = 0.0005; // rounds to the same 3rd decimal
    private const double ToleranceStep = 0.001;
    private const double MaxTolerance = 0.03;
    private const int MinComparableSamples = 3;

    public static SalesEstimate Estimate(
        double? targetFloat, IReadOnlyList<RecentSale> recentSales, DateTimeOffset now, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(recentSales);
        if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));

        var windowStart = now - window;
        var withinWindow = recentSales.Where(s => s.SoldAt >= windowStart).ToList();
        if (withinWindow.Count == 0)
        {
            return new SalesEstimate { Price = null, SampleSize = 0, ToleranceUsed = null };
        }

        if (targetFloat is not { } target || withinWindow.All(s => s.Float is null))
        {
            // No float to compare against (or no sale carries one) — recency-weighted average
            // over everything in the window is the best we can do.
            var weighted = WeightedAverage(withinWindow, s => 1.0, RecencyWeight(now, window));
            return new SalesEstimate { Price = weighted, SampleSize = withinWindow.Count, ToleranceUsed = null };
        }

        var withFloat = withinWindow.Where(s => s.Float is not null).ToList();

        var tolerance = InitialTolerance;
        var matched = withFloat.Where(s => Math.Abs(s.Float!.Value - target) <= tolerance).ToList();
        while (matched.Count < MinComparableSamples && tolerance < MaxTolerance)
        {
            tolerance = Math.Min(tolerance + ToleranceStep, MaxTolerance);
            matched = withFloat.Where(s => Math.Abs(s.Float!.Value - target) <= tolerance).ToList();
        }

        if (matched.Count == 0)
        {
            // No float-carrying sale landed within the widened tolerance. Rather than throw away
            // an otherwise-usable body of sales history and return no estimate at all, fall back
            // to the same whole-window recency-weighted average used when no float is available.
            // Without this, adding a single float-carrying outlier sale to a window of float-less
            // sales flips a perfectly good estimate to null — a non-monotonic result that strands
            // the listing's primary (recent-sales) pricing signal.
            var fallback = WeightedAverage(withinWindow, s => 1.0, RecencyWeight(now, window));
            return new SalesEstimate { Price = fallback, SampleSize = withinWindow.Count, ToleranceUsed = null };
        }

        var floatWeight = FloatWeight(target, tolerance);
        var price = WeightedAverage(matched, floatWeight, RecencyWeight(now, window));
        return new SalesEstimate { Price = price, SampleSize = matched.Count, ToleranceUsed = tolerance };
    }

    private static Func<RecentSale, double> FloatWeight(double target, double tolerance) => sale =>
    {
        var distance = Math.Abs(sale.Float!.Value - target);
        // 1.0 at an exact match, decaying to a 0.1 floor at the tolerance edge — never zero, so a
        // round of matches that are all near the tolerance boundary doesn't collapse to a 0/0 average.
        return 1.0 - 0.9 * Math.Clamp(distance / tolerance, 0.0, 1.0);
    };

    private static Func<RecentSale, double> RecencyWeight(DateTimeOffset now, TimeSpan window) => sale =>
    {
        var age = now - sale.SoldAt;
        var ageFraction = Math.Clamp(age / window, 0.0, 1.0);
        // 1.0 for a sale just now, decaying to 0.3 for one at the edge of the window — old sales
        // still count, just less.
        return 1.0 - 0.7 * ageFraction;
    };

    private static decimal WeightedAverage(
        IReadOnlyList<RecentSale> sales, Func<RecentSale, double> floatWeight, Func<RecentSale, double> recencyWeight)
    {
        double weightedSum = 0, totalWeight = 0;
        foreach (var sale in sales)
        {
            var weight = floatWeight(sale) * recencyWeight(sale);
            weightedSum += (double)sale.Price * weight;
            totalWeight += weight;
        }

        // totalWeight can't be zero: every per-sale weight is bounded strictly above zero.
        return Math.Round((decimal)(weightedSum / totalWeight), 2, MidpointRounding.AwayFromZero);
    }
}
