using Orbit.Core;

namespace Orbit.Tests;

public class SalesPriceEstimatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromDays(30);

    private static RecentSale Sale(decimal price, double? floatValue, DateTimeOffset soldAt) =>
        new() { Price = price, Float = floatValue, SoldAt = soldAt };

    [Fact]
    public void Estimate_NoSalesInWindow_ReturnsNullPrice()
    {
        var result = SalesPriceEstimator.Estimate(0.10, [], Now, Window);

        Assert.Null(result.Price);
        Assert.Equal(0, result.SampleSize);
        Assert.Null(result.ToleranceUsed);
    }

    [Fact]
    public void Estimate_SalesOutsideWindow_AreExcluded()
    {
        var sales = new[]
        {
            Sale(100m, 0.10, Now.AddDays(-1)),
            Sale(999m, 0.10, Now.AddDays(-45)), // outside the 30-day window
        };

        var result = SalesPriceEstimator.Estimate(0.10, sales, Now, Window);

        Assert.Equal(1, result.SampleSize);
        Assert.Equal(100m, result.Price);
    }

    [Fact]
    public void Estimate_EnoughExactFloatMatches_NeverWidensTolerance()
    {
        var sales = new[]
        {
            Sale(100m, 0.10, Now.AddDays(-1)),
            Sale(100m, 0.10, Now.AddDays(-1)),
            Sale(100m, 0.10, Now.AddDays(-1)),
            // Far away floats that would drag the price up if they were ever included.
            Sale(1000m, 0.50, Now.AddDays(-1)),
            Sale(1000m, 0.50, Now.AddDays(-1)),
        };

        var result = SalesPriceEstimator.Estimate(0.10, sales, Now, Window);

        Assert.Equal(100m, result.Price);
        Assert.Equal(3, result.SampleSize);
        Assert.True(result.ToleranceUsed <= 0.0005 + 1e-9);
    }

    [Fact]
    public void Estimate_NoExactMatch_WidensAndPrefersNearestFloat()
    {
        // Target 0.012: no sale at exactly 0.012, but 0.013 (diff 0.001) is much closer than
        // 0.025 (diff 0.013) — even though there are more far-away sales, the estimate should
        // land much closer to the near-float price than the far-float one.
        var sales = new List<RecentSale>
        {
            Sale(100m, 0.013, Now.AddDays(-1)),
            Sale(100m, 0.013, Now.AddDays(-1)),
        };
        for (var i = 0; i < 5; i++) sales.Add(Sale(1000m, 0.025, Now.AddDays(-1)));

        var result = SalesPriceEstimator.Estimate(0.012, sales, Now, Window);

        Assert.Equal(7, result.SampleSize);
        Assert.NotNull(result.ToleranceUsed);
        Assert.True(result.ToleranceUsed > 0.001, "should have widened past the near-float group alone");
        Assert.True(result.Price < 400m, $"expected price near the 0.013 group, got {result.Price}");
    }

    [Fact]
    public void Estimate_ToleranceCap_StopsWideningEvenBelowMinimumSamples()
    {
        // Only one comparable sale exists anywhere near the target, and nothing else in range —
        // the estimator should still return that single sale rather than loop forever.
        var sales = new[] { Sale(50m, 0.10, Now.AddDays(-1)) };

        var result = SalesPriceEstimator.Estimate(0.10, sales, Now, Window);

        Assert.Equal(50m, result.Price);
        Assert.Equal(1, result.SampleSize);
    }

    [Fact]
    public void Estimate_NoTargetFloat_FallsBackToRecencyWeightedAverageOfAllSales()
    {
        var sales = new[]
        {
            Sale(100m, 0.10, Now.AddDays(-1)),
            Sale(200m, 0.90, Now.AddDays(-1)),
        };

        var result = SalesPriceEstimator.Estimate(null, sales, Now, Window);

        Assert.Equal(2, result.SampleSize);
        Assert.Null(result.ToleranceUsed);
        Assert.Equal(150m, result.Price); // same age -> plain average
    }

    [Fact]
    public void Estimate_TargetFloatButNoSaleHasFloat_FallsBackToRecencyWeightedAverage()
    {
        var sales = new[]
        {
            Sale(100m, null, Now.AddDays(-1)),
            Sale(200m, null, Now.AddDays(-1)),
        };

        var result = SalesPriceEstimator.Estimate(0.10, sales, Now, Window);

        Assert.Equal(2, result.SampleSize);
        Assert.Null(result.ToleranceUsed);
        Assert.Equal(150m, result.Price);
    }

    [Fact]
    public void Estimate_MostSalesFloatless_OneFarFloatOutlier_StillReturnsWholeWindowAverage()
    {
        // Regression: previously, the presence of even ONE float-carrying sale flipped the
        // estimator onto the float-matching path, and if no float landed within tolerance it
        // returned Price=null — throwing away an otherwise-usable body of float-less sales.
        // Adding data must never make a good estimate worse (non-monotonic). Target 0.20; 4
        // float-less sales at $100 plus one far outlier at float 0.65 (well past the ±0.03 cap).
        var sales = new List<RecentSale>
        {
            Sale(100m, null, Now.AddDays(-1)),
            Sale(100m, null, Now.AddDays(-1)),
            Sale(100m, null, Now.AddDays(-1)),
            Sale(100m, null, Now.AddDays(-1)),
            Sale(9999m, 0.65, Now.AddDays(-1)),
        };

        var result = SalesPriceEstimator.Estimate(0.20, sales, Now, Window);

        Assert.NotNull(result.Price);
        Assert.Equal(5, result.SampleSize); // whole window, not the (empty) float-matched set
        Assert.Null(result.ToleranceUsed); // signals the whole-window fallback, matching the no-float path
        // Recency-weighted average of the full window; dominated by the four $100 sales.
        Assert.True(result.Price is > 100m and < 3000m, $"expected a whole-window average, got {result.Price}");
    }

    [Fact]
    public void Estimate_AddingAFloatOutlierNeverDegradesTheEstimateToNull()
    {
        // Explicit non-monotonicity guard: the same float-less window must still price with an
        // outlier added.
        var baseSales = new List<RecentSale>
        {
            Sale(100m, null, Now.AddDays(-1)),
            Sale(100m, null, Now.AddDays(-1)),
        };
        var withOutlier = new List<RecentSale>(baseSales) { Sale(500m, 0.90, Now.AddDays(-1)) };

        var before = SalesPriceEstimator.Estimate(0.20, baseSales, Now, Window);
        var after = SalesPriceEstimator.Estimate(0.20, withOutlier, Now, Window);

        Assert.NotNull(before.Price);
        Assert.NotNull(after.Price); // must not become null just because more data arrived
    }

    [Fact]
    public void Estimate_RecentSaleOutweighsOldSaleAtTheSameFloat()
    {
        var sales = new[]
        {
            Sale(100m, 0.10, Now), // just sold
            Sale(200m, 0.10, Now - Window), // right at the edge of the window
        };

        var result = SalesPriceEstimator.Estimate(0.10, sales, Now, Window);

        Assert.Equal(2, result.SampleSize);
        Assert.True(result.Price < 150m, $"expected the recent sale to dominate, got {result.Price}");
    }
}
