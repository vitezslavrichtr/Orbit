using Orbit.Core;

namespace Orbit.Tests;

/// <summary>
/// Pins the selling-fee schedule. These rates feed ProfitCalculator and TradeMetrics directly — a
/// wrong fee understates cost and can turn a losing flip into an apparent profit — so the defaults,
/// the "no fee for a data-only source", the unknown-marketplace fallback, and the override path are
/// all locked in.
/// </summary>
public sealed class FeeScheduleTests
{
    [Theory]
    [InlineData(Marketplace.CSFloat, 0.02)]
    [InlineData(Marketplace.Waxpeer, 0.05)]
    [InlineData(Marketplace.Skinport, 0.12)]
    public void Defaults_MatchTheDocumentedSellFeeRates(Marketplace marketplace, double expected)
    {
        Assert.Equal((decimal)expected, new FeeSchedule().GetSellFeeRate(marketplace));
    }

    [Fact]
    public void CsMarketApi_HasNoSellFee_ItIsADataAggregatorNotAMarketplace()
    {
        Assert.Equal(0m, new FeeSchedule().GetSellFeeRate(Marketplace.CsMarketApi));
    }

    [Fact]
    public void UnknownMarketplace_ReturnsZeroRatherThanThrowing()
    {
        // PriceEmpire is a price source, never sold through — it isn't in the table, so it must
        // resolve to 0, not blow up the profit math.
        Assert.Equal(0m, new FeeSchedule().GetSellFeeRate(Marketplace.PriceEmpire));
    }

    [Fact]
    public void Overrides_ReplaceOnlyTheGivenRates()
    {
        var schedule = new FeeSchedule(new Dictionary<Marketplace, decimal> { [Marketplace.CSFloat] = 0.03m });

        Assert.Equal(0.03m, schedule.GetSellFeeRate(Marketplace.CSFloat));   // overridden
        Assert.Equal(0.12m, schedule.GetSellFeeRate(Marketplace.Skinport));  // untouched default
    }

    [Fact]
    public void Overrides_CanIntroduceAFeeForASourceThatHadNone()
    {
        var schedule = new FeeSchedule(new Dictionary<Marketplace, decimal> { [Marketplace.CsMarketApi] = 0.01m });
        Assert.Equal(0.01m, schedule.GetSellFeeRate(Marketplace.CsMarketApi));
    }

    [Fact]
    public void SetSellFeeRate_UpdatesTheRate()
    {
        var schedule = new FeeSchedule();
        schedule.SetSellFeeRate(Marketplace.Waxpeer, 0.07m);
        Assert.Equal(0.07m, schedule.GetSellFeeRate(Marketplace.Waxpeer));
    }
}
