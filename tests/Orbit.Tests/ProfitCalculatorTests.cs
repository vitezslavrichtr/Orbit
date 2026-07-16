using Orbit.Core;

namespace Orbit.Tests;

public class ProfitCalculatorTests
{
    [Fact]
    public void Calculate_ComputesFeesAndNetProceeds()
    {
        var result = ProfitCalculator.Calculate(purchasePrice: 100m, estimatedSellPrice: 250m, sellFeeRate: 0.02m);

        Assert.Equal(5.00m, result.SellingFees);
        Assert.Equal(245.00m, result.NetProceeds);
        Assert.Equal(145.00m, result.Profit);
        Assert.Equal(145.00m, result.ProfitPercent);
    }

    [Fact]
    public void Calculate_ZeroPurchasePrice_ProfitPercentIsZeroNotDivByZero()
    {
        var result = ProfitCalculator.Calculate(purchasePrice: 0m, estimatedSellPrice: 50m, sellFeeRate: 0.02m);

        Assert.Equal(0m, result.ProfitPercent);
    }

    [Fact]
    public void Calculate_LossMakingTrade_NegativeProfit()
    {
        var result = ProfitCalculator.Calculate(purchasePrice: 100m, estimatedSellPrice: 90m, sellFeeRate: 0.10m);

        // sell 90, fee 9, net 81, profit = 81 - 100 = -19
        Assert.Equal(-19.00m, result.Profit);
        Assert.True(result.ProfitPercent < 0);
    }

    [Theory]
    [InlineData(-1, 100, 0.02)]
    [InlineData(100, -1, 0.02)]
    [InlineData(100, 100, -0.01)]
    [InlineData(100, 100, 1.01)]
    public void Calculate_InvalidInputs_Throws(decimal purchasePrice, decimal sellPrice, decimal feeRate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProfitCalculator.Calculate(purchasePrice, sellPrice, feeRate));
    }

    [Fact]
    public void Calculate_FromListingAndReference_UsesRecentSaleOverMedianAndCorrectMarketplaceFee()
    {
        var listing = new Listing
        {
            Id = "l1",
            Marketplace = Marketplace.CSFloat,
            AssetId = "a1",
            SkinName = "AK-47 | Redline",
            Wear = SkinWear.FieldTested,
            ListedPrice = 20m,
            Currency = "USD",
            SeenAt = DateTimeOffset.UtcNow,
        };
        var reference = new MarketReference
        {
            SkinName = "AK-47 | Redline",
            Wear = SkinWear.FieldTested,
            MedianPrice = 45m,
            RecentSalePrice = 50m,
            SampleSize = 30,
            Sources = ["buff163"],
            LastUpdated = DateTimeOffset.UtcNow,
        };
        var feeSchedule = new FeeSchedule();

        var result = ProfitCalculator.Calculate(listing, reference, feeSchedule);

        Assert.Equal(50m, result.EstimatedSellPrice);
        Assert.Equal(0.02m, result.SellFeeRate);
    }
}
