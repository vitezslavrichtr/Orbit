using Orbit.Core;

namespace Orbit.Tests;

public class SafetyGuardTests
{
    private static Listing MakeListing(decimal price = 20m, string assetId = "a1") => new()
    {
        Id = "l1",
        Marketplace = Marketplace.CSFloat,
        AssetId = assetId,
        SkinName = "AK-47 | Redline",
        Wear = SkinWear.FieldTested,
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

    private static ProfitBreakdown MakeProfit(decimal profitPercent = 150m) => new()
    {
        PurchasePrice = 20m,
        EstimatedSellPrice = 50m,
        SellFeeRate = 0.02m,
        SellingFees = 1m,
        NetProceeds = 49m,
        Profit = 30m,
        ProfitPercent = profitPercent,
    };

    private static readonly IReadOnlySet<string> NoExisting = new HashSet<string>();

    [Fact]
    public void Evaluate_AllRulesSatisfied_Passes()
    {
        var settings = new SafetySettings { MinProfitPercent = 100m, MinLiquidity = 1, MinHistoricalSales = 1 };
        var result = SafetyGuard.Evaluate(settings, MakeListing(), MakeProfit(profitPercent: 150m), MakeReference(), NoExisting, spentToday: 0m);

        Assert.True(result.Passed);
        Assert.Empty(result.FailureReasons);
    }

    [Fact]
    public void Evaluate_EmergencyStop_FailsImmediatelyRegardlessOfOtherRules()
    {
        var settings = new SafetySettings { EmergencyStop = true, MinProfitPercent = 0m };
        var result = SafetyGuard.Evaluate(settings, MakeListing(), MakeProfit(profitPercent: 1000m), MakeReference(), NoExisting, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("Emergency stop"));
    }

    [Fact]
    public void Evaluate_DefaultMinProfitPercentIs10_RejectsLowerProfit()
    {
        var settings = new SafetySettings(); // defaults: 10% minimum
        var result = SafetyGuard.Evaluate(settings, MakeListing(), MakeProfit(profitPercent: 9.9m), MakeReference(), NoExisting, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("Profit"));
    }

    [Fact]
    public void Evaluate_DefaultCaps_LimitPriceAndDailySpend()
    {
        // Defaults: max $50/item, max $200/day — both should reject out of the box.
        var settings = new SafetySettings();

        var tooExpensive = SafetyGuard.Evaluate(settings, MakeListing(price: 60m), MakeProfit(profitPercent: 50m), MakeReference(), NoExisting, spentToday: 0m);
        Assert.False(tooExpensive.Passed);
        Assert.Contains(tooExpensive.FailureReasons, r => r.Contains("max purchase price"));

        var overDailyBudget = SafetyGuard.Evaluate(settings, MakeListing(price: 20m), MakeProfit(profitPercent: 50m), MakeReference(), NoExisting, spentToday: 190m);
        Assert.False(overDailyBudget.Passed);
        Assert.Contains(overDailyBudget.FailureReasons, r => r.Contains("daily spend"));
    }

    [Fact]
    public void Evaluate_ExactlyAtMinProfitPercent_Passes()
    {
        var settings = new SafetySettings { MinProfitPercent = 100m };
        var result = SafetyGuard.Evaluate(settings, MakeListing(), MakeProfit(profitPercent: 100m), MakeReference(), NoExisting, spentToday: 0m);

        Assert.True(result.Passed);
    }

    [Fact]
    public void Evaluate_DuplicateAssetId_Fails()
    {
        var settings = new SafetySettings { MinProfitPercent = 0m };
        var existing = new HashSet<string> { "a1" };
        var result = SafetyGuard.Evaluate(settings, MakeListing(assetId: "a1"), MakeProfit(), MakeReference(), existing, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("Duplicate"));
    }

    [Fact]
    public void Evaluate_PriceAboveMaxPurchasePrice_Fails()
    {
        var settings = new SafetySettings { MinProfitPercent = 0m, MaxPurchasePrice = 15m };
        var result = SafetyGuard.Evaluate(settings, MakeListing(price: 20m), MakeProfit(), MakeReference(), NoExisting, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("max purchase price"));
    }

    [Fact]
    public void Evaluate_WouldExceedMaxDailySpend_Fails()
    {
        var settings = new SafetySettings { MinProfitPercent = 0m, MaxDailySpend = 100m };
        var result = SafetyGuard.Evaluate(settings, MakeListing(price: 20m), MakeProfit(), MakeReference(), NoExisting, spentToday: 90m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("daily spend"));
    }

    [Fact]
    public void Evaluate_LiquidityBelowMinimum_Fails()
    {
        var settings = new SafetySettings { MinProfitPercent = 0m, MinLiquidity = 20 };
        var result = SafetyGuard.Evaluate(settings, MakeListing(), MakeProfit(), MakeReference(sampleSize: 5), NoExisting, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("Liquidity"));
    }

    [Fact]
    public void Evaluate_HistoricalSalesBelowMinimum_Fails()
    {
        var settings = new SafetySettings { MinProfitPercent = 0m, MinLiquidity = 0, MinHistoricalSales = 20 };
        var result = SafetyGuard.Evaluate(settings, MakeListing(), MakeProfit(), MakeReference(sampleSize: 5), NoExisting, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("Historical sales"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Evaluate_NonPositiveListedPrice_Fails(decimal price)
    {
        // Defense in depth: a $0 (or negative) "listing" from a malformed marketplace response
        // must never clear the buy path, even with every other guard wide open.
        var settings = new SafetySettings { MinProfitPercent = 0m, MinLiquidity = 0, MinHistoricalSales = 0 };
        var result = SafetyGuard.Evaluate(settings, MakeListing(price: price), MakeProfit(profitPercent: 1000m), MakeReference(), NoExisting, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.Contains(result.FailureReasons, r => r.Contains("not a valid, positive price"));
    }

    [Fact]
    public void Evaluate_MultipleFailures_ReportsAllReasons()
    {
        var settings = new SafetySettings { MinProfitPercent = 500m, MaxPurchasePrice = 1m };
        var result = SafetyGuard.Evaluate(settings, MakeListing(price: 20m), MakeProfit(profitPercent: 150m), MakeReference(), NoExisting, spentToday: 0m);

        Assert.False(result.Passed);
        Assert.True(result.FailureReasons.Count >= 2);
    }
}
