using Orbit.Core;

namespace Orbit.Tests;

public class FilterEngineTests
{
    private static Listing MakeListing(decimal price = 20m, Marketplace marketplace = Marketplace.CSFloat,
        string name = "AK-47 | Redline", SkinWear wear = SkinWear.FieldTested, double? floatValue = 0.20) => new()
    {
        Id = "l1",
        Marketplace = marketplace,
        AssetId = "a1",
        SkinName = name,
        Wear = wear,
        Float = floatValue,
        ListedPrice = price,
        Currency = "USD",
        SeenAt = DateTimeOffset.UtcNow,
    };

    private static MarketReference MakeReference(int sampleSize = 10) => new()
    {
        SkinName = "AK-47 | Redline",
        Wear = SkinWear.FieldTested,
        MedianPrice = 50m,
        SampleSize = sampleSize,
        Sources = ["buff163"],
        LastUpdated = DateTimeOffset.UtcNow,
    };

    private static ProfitBreakdown MakeProfit(decimal profit = 30m, decimal profitPercent = 150m) => new()
    {
        PurchasePrice = 20m,
        EstimatedSellPrice = 50m,
        SellFeeRate = 0.02m,
        SellingFees = 1m,
        NetProceeds = 49m,
        Profit = profit,
        ProfitPercent = profitPercent,
    };

    private static readonly FilterCriteria NoFilter = new()
    {
        MinPrice = null, MaxPrice = null, MinProfitPercent = null, Marketplaces = null,
    };

    [Fact]
    public void Matches_NoFilter_AlwaysTrue()
    {
        Assert.True(FilterEngine.Matches(MakeListing(), MakeReference(), MakeProfit(), NoFilter));
    }

    [Fact]
    public void Matches_DefaultCriteria_AppliesRecommendedBoundsWithoutSaving()
    {
        // FilterCriteria's own defaults ($1-$100, >=5% profit, CSFloat) are real — the feed is
        // filtered from app start, not just once the user visits Settings and presses Save.
        var defaultFilter = new FilterCriteria();

        Assert.True(FilterEngine.Matches(MakeListing(price: 20m), MakeReference(), MakeProfit(profitPercent: 10m), defaultFilter));
        Assert.False(FilterEngine.Matches(MakeListing(price: 150m), MakeReference(), MakeProfit(profitPercent: 10m), defaultFilter));
        Assert.False(FilterEngine.Matches(MakeListing(price: 20m), MakeReference(), MakeProfit(profitPercent: -2m), defaultFilter));
    }

    [Fact]
    public void Matches_PriceOutsideRange_ReturnsFalse()
    {
        var filter = new FilterCriteria { MinPrice = 25m };
        Assert.False(FilterEngine.Matches(MakeListing(price: 20m), MakeReference(), MakeProfit(), filter));
    }

    [Fact]
    public void Matches_ProfitPercentBelowMinimum_ReturnsFalse()
    {
        var filter = new FilterCriteria { MinProfitPercent = 200m };
        Assert.False(FilterEngine.Matches(MakeListing(), MakeReference(), MakeProfit(profitPercent: 150m), filter));
    }

    [Fact]
    public void Matches_MarketplaceNotInList_ReturnsFalse()
    {
        var filter = new FilterCriteria { Marketplaces = [Marketplace.Skinport] };
        Assert.False(FilterEngine.Matches(MakeListing(marketplace: Marketplace.CSFloat), MakeReference(), MakeProfit(), filter));
    }

    [Fact]
    public void Matches_SkinNameSubstring_CaseInsensitive()
    {
        var filter = new FilterCriteria { SkinNameContains = "redline" };
        Assert.True(FilterEngine.Matches(MakeListing(name: "AK-47 | Redline"), MakeReference(), MakeProfit(), filter));
    }

    [Fact]
    public void Matches_FloatOutsideRange_ReturnsFalse()
    {
        var filter = new FilterCriteria { MaxFloat = 0.10 };
        Assert.False(FilterEngine.Matches(MakeListing(floatValue: 0.20), MakeReference(), MakeProfit(), filter));
    }

    [Fact]
    public void Matches_LiquidityBelowMinimum_ReturnsFalse()
    {
        var filter = new FilterCriteria { MinLiquidity = 20 };
        Assert.False(FilterEngine.Matches(MakeListing(), MakeReference(sampleSize: 5), MakeProfit(), filter));
    }
}
