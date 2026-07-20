using Orbit.Core;

namespace Orbit.Tests;

public class TradeMetricsTests
{
    private static readonly DateTime Bought = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Sold = new(2026, 7, 6, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Realized_ProfitableSale_NetsFeeAndComputesRoiAndHold()
    {
        // Bought 100, sold 150 gross, 10% sell fee -> net 135 -> profit 35 -> ROI 35%.
        var r = TradeMetrics.Realized(purchasePrice: 100m, salePrice: 150m, saleFeeRate: 0.10m, Bought, Sold);

        Assert.Equal(135m, r.NetProceeds);
        Assert.Equal(35m, r.RealizedProfit);
        Assert.Equal(35m, r.RoiPercent);
        Assert.Equal(TimeSpan.FromDays(5), r.HoldTime);
    }

    [Fact]
    public void Realized_LossMakingSale_ReturnsNegativeProfitAndRoi()
    {
        // Bought 100, sold 90 gross, 10% fee -> net 81 -> profit -19 -> ROI -19%.
        var r = TradeMetrics.Realized(100m, 90m, 0.10m, Bought, Sold);

        Assert.Equal(81m, r.NetProceeds);
        Assert.Equal(-19m, r.RealizedProfit);
        Assert.Equal(-19m, r.RoiPercent);
    }

    [Fact]
    public void Realized_ZeroFee_NetEqualsGross()
    {
        var r = TradeMetrics.Realized(100m, 120m, 0m, Bought, Sold);
        Assert.Equal(120m, r.NetProceeds);
        Assert.Equal(20m, r.RealizedProfit);
    }

    [Fact]
    public void Realized_ClockSkew_SaleBeforeBuy_ClampsHoldToZero()
    {
        var r = TradeMetrics.Realized(100m, 150m, 0.10m, boughtAtUtc: Sold, soldAtUtc: Bought);
        Assert.Equal(TimeSpan.Zero, r.HoldTime);
    }

    [Fact]
    public void Realized_ZeroPurchasePrice_RoiIsZeroNotDivideByZero()
    {
        var r = TradeMetrics.Realized(0m, 50m, 0m, Bought, Sold);
        Assert.Equal(0m, r.RoiPercent);
        Assert.Equal(50m, r.RealizedProfit);
    }

    [Theory]
    [InlineData(-1, 10, 0.1)]
    [InlineData(10, -1, 0.1)]
    [InlineData(10, 10, 1.5)]
    public void Realized_RejectsInvalidInputs(double purchase, double sale, double feeRate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TradeMetrics.Realized((decimal)purchase, (decimal)sale, (decimal)feeRate, Bought, Sold));
    }

    [Fact]
    public void Unrealized_UpAndDown_NetsFeeAgainstCostBasis()
    {
        Assert.Equal(35m, TradeMetrics.Unrealized(purchasePrice: 100m, currentValue: 150m, saleFeeRate: 0.10m));
        Assert.Equal(-19m, TradeMetrics.Unrealized(100m, 90m, 0.10m));
    }
}
