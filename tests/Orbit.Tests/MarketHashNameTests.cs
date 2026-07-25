using Orbit.Core;
using Orbit.Marketplaces;

namespace Orbit.Tests;

/// <summary>
/// Pins the EXACT market_hash_name string. This is the key Orbit sends to CSFloat sales-history and
/// to every reference-price source (PriceEmpire, Waxpeer, CSMarketAPI) — if the format drifts by a
/// character (the StatTrak™ symbol, a wear-label hyphen, the Souvenir prefix) the lookup silently
/// misses and the item is priced wrong (or not at all), which directly corrupts the buy decision.
/// A round-trip test alone can't catch a systematic format error, since Build and ParseWear share
/// the same labels — so these assert the literal string.
/// </summary>
public sealed class MarketHashNameTests
{
    [Fact]
    public void Build_PlainSkin_AppendsWearInParensWithNoPrefix()
    {
        Assert.Equal("AK-47 | Redline (Field-Tested)",
            MarketHashName.Build("AK-47 | Redline", SkinWear.FieldTested, statTrak: false, souvenir: false));
    }

    [Fact]
    public void Build_StatTrak_UsesTheTrademarkSymbolAndTrailingSpace()
    {
        // The "™" and the space after it are load-bearing — Steam's canonical name includes both.
        Assert.Equal("StatTrak™ AK-47 | Redline (Field-Tested)",
            MarketHashName.Build("AK-47 | Redline", SkinWear.FieldTested, statTrak: true, souvenir: false));
    }

    [Fact]
    public void Build_Souvenir_PrependsSouvenir()
    {
        Assert.Equal("Souvenir AWP | Dragon Lore (Factory New)",
            MarketHashName.Build("AWP | Dragon Lore", SkinWear.FactoryNew, statTrak: false, souvenir: true));
    }

    [Fact]
    public void Build_StatTrakAndSouvenir_StatTrakWins()
    {
        // A real item is never both, but the prefix logic prefers StatTrak — pin it so a refactor
        // can't silently produce "Souvenir StatTrak…" or drop one.
        Assert.Equal("StatTrak™ M4A1-S | Hyper Beast (Minimal Wear)",
            MarketHashName.Build("M4A1-S | Hyper Beast", SkinWear.MinimalWear, statTrak: true, souvenir: true));
    }

    [Theory]
    [InlineData(SkinWear.FactoryNew, "AK-47 | Redline (Factory New)")]
    [InlineData(SkinWear.MinimalWear, "AK-47 | Redline (Minimal Wear)")]
    [InlineData(SkinWear.FieldTested, "AK-47 | Redline (Field-Tested)")]
    [InlineData(SkinWear.WellWorn, "AK-47 | Redline (Well-Worn)")]
    [InlineData(SkinWear.BattleScarred, "AK-47 | Redline (Battle-Scarred)")]
    public void Build_EachWear_ProducesItsCanonicalLabel(SkinWear wear, string expected)
    {
        Assert.Equal(expected, MarketHashName.Build("AK-47 | Redline", wear, statTrak: false, souvenir: false));
    }

    [Fact]
    public void Build_NoWear_HasNoWearSuffix()
    {
        // Stickers, cases, agents etc. have no wear — the name must NOT get a "(…)" suffix.
        Assert.Equal("Sticker | Titan (Holo) | Katowice 2014",
            MarketHashName.Build("Sticker | Titan (Holo) | Katowice 2014", SkinWear.NoWear, statTrak: false, souvenir: false));
    }

    [Theory]
    [InlineData("AK-47 | Redline (Factory New)", SkinWear.FactoryNew)]
    [InlineData("AWP | Asiimov (Field-Tested)", SkinWear.FieldTested)]
    [InlineData("★ Karambit | Fade (Minimal Wear)", SkinWear.MinimalWear)]
    [InlineData("Glock-18 | Fade (Well-Worn)", SkinWear.WellWorn)]
    [InlineData("USP-S | Kill Confirmed (Battle-Scarred)", SkinWear.BattleScarred)]
    public void ParseWear_ExtractsTheWearFromAName(string name, SkinWear expected)
    {
        Assert.Equal(expected, MarketHashName.ParseWear(name));
    }

    [Fact]
    public void ParseWear_IsCaseInsensitive()
    {
        Assert.Equal(SkinWear.FieldTested, MarketHashName.ParseWear("ak-47 | redline (field-tested)"));
    }

    [Fact]
    public void ParseWear_NoWearLabel_ReturnsNoWear()
    {
        Assert.Equal(SkinWear.NoWear, MarketHashName.ParseWear("Sticker | Titan (Holo) | Katowice 2014"));
    }

    [Fact]
    public void BuildThenParse_RoundTripsTheWear()
    {
        var name = MarketHashName.Build("Desert Eagle | Blaze", SkinWear.FactoryNew, statTrak: true, souvenir: false);
        Assert.Equal(SkinWear.FactoryNew, MarketHashName.ParseWear(name));
    }
}
