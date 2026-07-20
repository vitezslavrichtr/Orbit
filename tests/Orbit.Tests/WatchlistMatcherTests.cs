using Orbit.Core;

namespace Orbit.Tests;

public class WatchlistMatcherTests
{
    private static WatchAlertCriteria Criteria(string name = "AK-47 | Redline",
        decimal? maxPrice = null, double? maxFloat = null, decimal? minProfit = null) =>
        new(name, maxPrice, maxFloat, minProfit);

    [Fact]
    public void Matches_NameOnly_IsCaseInsensitiveSubstring()
    {
        Assert.True(WatchlistMatcher.Matches(Criteria("redline"), "AK-47 | Redline (Field-Tested)", 50m, 0.2, 5m));
        Assert.False(WatchlistMatcher.Matches(Criteria("Asiimov"), "AK-47 | Redline (Field-Tested)", 50m, 0.2, 5m));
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
        var c = Criteria("Redline", maxPrice: 40m, maxFloat: 0.07, minProfit: 10m);
        Assert.True(WatchlistMatcher.Matches(c, "AK-47 | Redline", 35m, 0.05, 12m));
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 35m, 0.05, 8m));  // profit too low
        Assert.False(WatchlistMatcher.Matches(c, "AK-47 | Redline", 45m, 0.05, 12m)); // price too high
    }

    [Fact]
    public void Matches_EmptyName_MatchesAnySkin()
    {
        var c = Criteria(name: "", maxPrice: 100m);
        Assert.True(WatchlistMatcher.Matches(c, "Anything At All", 50m, null, 0m));
    }
}
