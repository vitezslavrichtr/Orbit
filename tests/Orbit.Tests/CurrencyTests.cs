using Orbit.Core;

namespace Orbit.Tests;

/// <summary>
/// Pins the currency vocabulary now that it lives in Core (architecture audit F2). It previously
/// sat on DiscordEmbedFormatter, so the FX service and the desktop currency picker both had to
/// reach into a Discord embed builder to format money — these tests assert the vocabulary from
/// Core, independent of any output channel.
/// </summary>
public sealed class CurrencyTests
{
    [Theory]
    [InlineData("USD", "$")]
    [InlineData("EUR", "€")]
    [InlineData("GBP", "£")]
    [InlineData("CZK", "Kč ")]
    [InlineData("CHF", "CHF ")]
    [InlineData("BTC", "₿")]
    [InlineData("ETH", "Ξ")]
    [InlineData("SOL", "◎")]
    [InlineData("USDT", "₮")]
    public void Symbol_KnownCurrency_ReturnsItsSymbol(string currency, string expected)
    {
        Assert.Equal(expected, Currency.Symbol(currency));
    }

    [Fact]
    public void Symbol_IsCaseInsensitive()
    {
        Assert.Equal("$", Currency.Symbol("usd"));
        Assert.Equal("Kč ", Currency.Symbol("czk"));
    }

    [Fact]
    public void Symbol_UnknownCurrency_ReturnsEmptySoCallersCanFallBackToTheCode()
    {
        Assert.Equal("", Currency.Symbol("XYZ"));
    }

    [Fact]
    public void Supported_IsTheExpectedPickerListInOrder()
    {
        Assert.Equal(["CZK", "USD", "EUR", "CHF", "BTC", "ETH", "SOL", "USDT"], Currency.Supported);
    }

    [Fact]
    public void EverySupportedCurrency_HasASymbol()
    {
        // A currency reachable from the picker must never render as a bare, unit-less number.
        foreach (var code in Currency.Supported)
            Assert.False(string.IsNullOrEmpty(Currency.Symbol(code)), $"{code} has no symbol");
    }

    [Fact]
    public void EverySupportedCurrency_HasDeclaredDecimalPrecision()
    {
        // Guards the crypto case: at ~$60k/BTC a $24 item is 0.0004 BTC, which under fiat's 2dp
        // would render as a meaningless "0.00".
        foreach (var code in Currency.Supported)
            Assert.True(FxRates.DecimalsFor(code) >= 2, $"{code} has too little precision");

        Assert.True(FxRates.DecimalsFor("BTC") > FxRates.DecimalsFor("USD"));
    }
}
