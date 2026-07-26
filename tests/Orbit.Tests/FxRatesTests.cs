using Orbit.Core;

namespace Orbit.Tests;

/// <summary>
/// Covers the conversion/formatting contract behind the display-currency feature. Before this
/// existed the picker only swapped the SYMBOL — a real $24.13 rendered as "24.13€" — so every
/// price, profit and cap was mislabeled for any non-USD user.
/// </summary>
public sealed class FxRatesTests
{
    private static FxRates Rates(params (string Code, decimal Rate)[] pairs) =>
        new(pairs.ToDictionary(p => p.Code, p => p.Rate, StringComparer.OrdinalIgnoreCase), DateTimeOffset.UtcNow);

    [Fact]
    public void TryConvertFromUsd_Usd_IsIdentityEvenWithNoRatesAtAll()
    {
        // A user who never leaves USD must need no network and get exact numbers.
        Assert.True(FxRates.None.TryConvertFromUsd(24.13m, "USD", out var converted));
        Assert.Equal(24.13m, converted);
    }

    [Fact]
    public void TryConvertFromUsd_KnownRate_Converts()
    {
        Assert.True(Rates(("EUR", 0.92m)).TryConvertFromUsd(100m, "EUR", out var converted));
        Assert.Equal(92m, converted);
    }

    [Fact]
    public void TryConvertFromUsd_MissingRate_FailsRatherThanPretendingItIsOneToOne()
    {
        // The whole point: never render a USD figure under a foreign symbol.
        Assert.False(Rates(("EUR", 0.92m)).TryConvertFromUsd(100m, "CZK", out var converted));
        Assert.Equal(100m, converted); // caller falls back to showing USD
    }

    [Fact]
    public void TryConvertFromUsd_NonPositiveRate_IsTreatedAsMissing()
    {
        Assert.False(Rates(("EUR", 0m)).TryConvertFromUsd(100m, "EUR", out _));
        Assert.False(Rates(("EUR", -1m)).TryConvertFromUsd(100m, "EUR", out _));
    }

    [Fact]
    public void ConvertToUsd_RoundTripsWhatTheUserTyped()
    {
        // A sale price typed while displaying EUR must be stored as USD or the ledger is wrong.
        var rates = Rates(("EUR", 0.92m));
        Assert.True(rates.TryConvertFromUsd(50m, "EUR", out var shown));
        Assert.True(rates.TryConvertToUsd(shown, "EUR", out var backToUsd));
        Assert.Equal(50m, backToUsd);
    }

    [Fact]
    public void ConvertToUsd_MissingRate_LeavesTheAmountAlone()
    {
        // Matches the display fallback: the field was labelled in USD, so the input already is USD.
        Assert.False(FxRates.None.TryConvertToUsd(42m, "CZK", out var usd));
        Assert.Equal(42m, usd);
    }

    [Theory]
    [InlineData("USD", 2)]
    [InlineData("EUR", 2)]
    [InlineData("CZK", 2)]
    [InlineData("USDT", 2)]
    [InlineData("SOL", 4)]
    [InlineData("ETH", 6)]
    [InlineData("BTC", 8)]
    public void DecimalsFor_CryptoGetsEnoughPrecisionToNotRoundToZero(string currency, int expected)
    {
        Assert.Equal(expected, FxRates.DecimalsFor(currency));
    }

    [Fact]
    public void Format_Btc_KeepsASmallAmountVisibleInsteadOfRoundingToZero()
    {
        // At ~$60k/BTC a $24 item is 0.0004 BTC — under fiat's "0.00" that renders as "0.00".
        var formatted = FxRates.Format(0.0004m, "BTC", "₿");
        Assert.Equal("₿0.00040000", formatted);
    }

    [Fact]
    public void Format_Negative_PutsTheMinusBeforeTheSymbolNotInsideIt()
    {
        Assert.Equal("-$4.20", FxRates.Format(-4.20m, "USD", "$"));
    }

    [Fact]
    public void Format_SignedPositive_ShowsAPlus()
    {
        Assert.Equal("+$4.20", FxRates.Format(4.20m, "USD", "$", signed: true));
    }

    [Fact]
    public void FormatSuffix_SpacesAlphabeticCodesButNotSymbols()
    {
        Assert.Equal("24.13€", FxRates.FormatSuffix(24.13m, "EUR", "€"));
        Assert.Equal("24.13 Kč", FxRates.FormatSuffix(24.13m, "CZK", "Kč "));
        Assert.Equal("-24.13€", FxRates.FormatSuffix(-24.13m, "EUR", "€"));
    }

    [Fact]
    public void FormatSuffix_UnknownSymbol_FallsBackToTheCurrencyCode()
    {
        // Better an explicit "24.13 XYZ" than a bare, ambiguous "24.13".
        Assert.Equal("24.13 XYZ", FxRates.FormatSuffix(24.13m, "XYZ", ""));
    }

    [Fact]
    public void IsStale_OldSnapshot_IsReportedStaleSoTheUiCanDiscloseIt()
    {
        var old = new FxRates(
            new Dictionary<string, decimal> { ["EUR"] = 0.92m },
            DateTimeOffset.UtcNow - FxRates.FreshFor - TimeSpan.FromMinutes(1));

        Assert.True(old.IsStale(DateTimeOffset.UtcNow));
        Assert.True(Rates(("EUR", 0.92m)).IsStale(DateTimeOffset.UtcNow) is false);
    }

    [Fact]
    public void IsUsd_TreatsNullAndBlankAsUsd()
    {
        Assert.True(FxRates.IsUsd(null));
        Assert.True(FxRates.IsUsd(""));
        Assert.True(FxRates.IsUsd("usd"));
        Assert.False(FxRates.IsUsd("EUR"));
    }
}
