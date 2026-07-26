using Orbit.Core;

namespace Orbit.Tests;

public class WatchlistMatcherTests
{
    private static WatchAlertCriteria Criteria(string name = "AK-47 | Redline",
        decimal? maxPrice = null, double? maxFloat = null, decimal? minProfit = null) =>
        new(name, maxPrice, maxFloat, minProfit);

    [Fact]
    public void Matches_Name_IsExactAndCaseInsensitive()
    {
        // The watched name comes from the skin catalog and is compared to Listing.SkinName, which is
        // the same "Weapon | Pattern" form — so an exact (case-folded) match is the whole test.
        Assert.True(WatchlistMatcher.Matches(Criteria("AK-47 | Redline"), "AK-47 | Redline", 50m, 0.2, 5m));
        Assert.True(WatchlistMatcher.Matches(Criteria("ak-47 | redline"), "AK-47 | Redline", 50m, 0.2, 5m));
        Assert.False(WatchlistMatcher.Matches(Criteria("AWP | Asiimov"), "AK-47 | Redline", 50m, 0.2, 5m));
    }

    [Fact]
    public void Matches_PartialName_NoLongerFires()
    {
        // This is the ambiguity the catalog-backed picker removes: "AK-47" used to alert on EVERY
        // AK-47 skin in the game, and "Redline" on every Redline variant.
        Assert.False(WatchlistMatcher.Matches(Criteria("AK-47"), "AK-47 | Redline", 50m, 0.2, 5m));
        Assert.False(WatchlistMatcher.Matches(Criteria("Redline"), "AK-47 | Redline", 50m, 0.2, 5m));
    }

    [Fact]
    public void Matches_WatchedNameIsNeverAMarketHashName()
    {
        // Guards the format contract: a market_hash_name carries a wear suffix, so storing one would
        // never equal a listing's SkinName and the watch could never fire. The picker must save the
        // catalog's base name instead.
        Assert.False(WatchlistMatcher.Matches(
            Criteria("AK-47 | Redline (Field-Tested)"), "AK-47 | Redline", 50m, 0.2, 5m));
    }

    [Fact]
    public void Matches_SurroundingWhitespaceInTheWatchedName_IsIgnored()
    {
        Assert.True(WatchlistMatcher.Matches(Criteria("  AK-47 | Redline  "), "AK-47 | Redline", 50m, 0.2, 5m));
    }

    [Fact]
    public void Matches_MaxPrice_AlertsAtOrBelow()
    {
        var c = Criteria(maxPrice: 40m);
        Assert.True(WatchlistMatcher.Matches(c, "AK-47 | Redline", 40m, 0.2, 0m));
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 40.01m, 0.2, 0m));
    }

    [Fact]
    public void Matches_MaxFloat_RequiresAFloatAtOrBelow()
    {
        var c = Criteria(maxFloat: 0.07);
        Assert.True(WatchlistMatcher.Matches(c, "AK-47 | Redline", 10m, 0.05, 0m));
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 10m, 0.09, 0m));
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 10m, floatValue: null, 0m)); // no float can't satisfy a float alert
    }

    [Fact]
    public void Matches_MinProfitPercent_AlertsAtOrAbove()
    {
        var c = Criteria(minProfit: 10m);
        Assert.True(WatchlistMatcher.Matches(c, "AK-47 | Redline", 10m, 0.2, 10m));
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 10m, 0.2, 9.9m));
    }

    [Fact]
    public void Matches_AllThresholdsCombined_RequiresEvery()
    {
        var c = Criteria("AK-47 | Redline", maxPrice: 40m, maxFloat: 0.07, minProfit: 10m);
        Assert.True(WatchlistMatcher.Matches(c, "AK-47 | Redline", 35m, 0.05, 12m));
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 35m, 0.05, 8m));  // profit too low
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 45m, 0.05, 12m)); // price too high
    }

    [Fact]
    public void Matches_EmptyName_MatchesAnySkin()
    {
        // Still supported on purpose: a pure-threshold watch ("anything under $100") is a real use
        // case, and the picker leaves the box empty for it.
        var c = Criteria(name: "", maxPrice: 100m);
        Assert.True(WatchlistMatcher.Matches(c, "Anything At All", 50m, null, 0m));
        Assert.True(WatchlistMatcher.Matches(Criteria(name: "   ", maxPrice: 100m), "Anything At All", 50m, null, 0m));
    }
}
