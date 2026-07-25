using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Marketplaces;

namespace Orbit.Tests;

/// <summary>
/// Covers FxRateClient's two-source rate fetch. The load-bearing subtlety is the CRYPTO INVERSION:
/// CoinGecko returns USD-PER-COIN, but Orbit stores COINS-PER-USD (1 / price), and getting that
/// backwards would make a $24 item render as thousands of BTC. Also pins that the two sources are
/// independent — one being down still yields the other's rates — and that a total failure returns
/// null rather than a bogus rate set.
/// </summary>
public sealed class FxRateClientTests
{
    private const string FiatJson =
        """{"result":"success","base_code":"USD","rates":{"EUR":0.92,"GBP":0.79,"CZK":23.0,"CHF":0.88}}""";

    // BTC $60,000/coin, ETH $3,000, SOL $150, USDT $1.
    private const string CryptoJson =
        """{"bitcoin":{"usd":60000},"ethereum":{"usd":3000},"solana":{"usd":150},"tether":{"usd":1.0}}""";

    /// <summary>Routes by host: er-api.com => fiat, coingecko => crypto. A host can be forced to a
    /// non-success status to simulate one source being down.</summary>
    private sealed class RoutingHandler(
        string? fiatJson, string? cryptoJson,
        HttpStatusCode fiatStatus = HttpStatusCode.OK, HttpStatusCode cryptoStatus = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var host = request.RequestUri!.Host;
            var (status, json) = host.Contains("coingecko")
                ? (cryptoStatus, cryptoJson)
                : (fiatStatus, fiatJson);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json ?? "") });
        }
    }

    private static FxRateClient Build(RoutingHandler handler) =>
        new(new HttpClient(handler), NullLogger<FxRateClient>.Instance);

    [Fact]
    public async Task GetRatesAsync_Fiat_UsesTheRateDirectly()
    {
        var rates = await Build(new RoutingHandler(FiatJson, CryptoJson)).GetRatesAsync();

        Assert.NotNull(rates);
        Assert.Equal(0.92m, rates!.UsdTo["EUR"]);
        Assert.Equal(23.0m, rates.UsdTo["CZK"]);
    }

    [Fact]
    public async Task GetRatesAsync_Crypto_IsInvertedToCoinsPerUsd()
    {
        var rates = await Build(new RoutingHandler(FiatJson, CryptoJson)).GetRatesAsync();

        Assert.NotNull(rates);
        // 1 / 60000 USD-per-BTC = coins per USD.
        Assert.Equal(1m / 60000m, rates!.UsdTo["BTC"]);
        Assert.Equal(1m / 3000m, rates.UsdTo["ETH"]);
        Assert.Equal(1m / 150m, rates.UsdTo["SOL"]);
        Assert.Equal(1m, rates.UsdTo["USDT"]);
    }

    [Fact]
    public async Task GetRatesAsync_ConvertsA24DollarItemToASaneBtcAmount()
    {
        // Regression against the inversion getting flipped: $24 should be ~0.0004 BTC, not 1.44M.
        var rates = await Build(new RoutingHandler(FiatJson, CryptoJson)).GetRatesAsync();

        Assert.True(rates!.TryConvertFromUsd(24m, "BTC", out var btc));
        // ~0.0004 BTC. Precision-tolerant: the service converts as amount * (1/price), which differs
        // from 24/60000 only in decimal's last place — the point is the magnitude, not the last digit.
        Assert.Equal(0.0004m, btc, precision: 6);
        Assert.True(btc < 1m);
    }

    [Fact]
    public async Task GetRatesAsync_CryptoSourceDown_StillReturnsFiatRates()
    {
        var rates = await Build(new RoutingHandler(FiatJson, cryptoJson: null, cryptoStatus: HttpStatusCode.ServiceUnavailable))
            .GetRatesAsync();

        Assert.NotNull(rates);
        Assert.Equal(0.92m, rates!.UsdTo["EUR"]);
        Assert.False(rates.UsdTo.ContainsKey("BTC")); // crypto missing, but fiat survived
    }

    [Fact]
    public async Task GetRatesAsync_FiatSourceDown_StillReturnsCryptoRates()
    {
        var rates = await Build(new RoutingHandler(fiatJson: null, CryptoJson, fiatStatus: HttpStatusCode.InternalServerError))
            .GetRatesAsync();

        Assert.NotNull(rates);
        Assert.Equal(1m / 60000m, rates!.UsdTo["BTC"]);
        Assert.False(rates.UsdTo.ContainsKey("EUR"));
    }

    [Fact]
    public async Task GetRatesAsync_BothSourcesDown_ReturnsNullNotAnEmptyRateSet()
    {
        var rates = await Build(new RoutingHandler(
            fiatJson: null, cryptoJson: null,
            fiatStatus: HttpStatusCode.InternalServerError, cryptoStatus: HttpStatusCode.ServiceUnavailable))
            .GetRatesAsync();

        // null lets the service keep its last-known rates / fall back to USD, rather than caching
        // an empty set that would look like "no currency converts".
        Assert.Null(rates);
    }

    [Fact]
    public async Task GetRatesAsync_NonPositiveOrGarbageRate_IsSkipped()
    {
        var badFiat = """{"rates":{"EUR":0,"GBP":"oops","CZK":23.0}}""";
        var rates = await Build(new RoutingHandler(badFiat, CryptoJson)).GetRatesAsync();

        Assert.NotNull(rates);
        Assert.False(rates!.UsdTo.ContainsKey("EUR")); // 0 rejected
        Assert.False(rates.UsdTo.ContainsKey("GBP"));  // non-numeric rejected
        Assert.Equal(23.0m, rates.UsdTo["CZK"]);       // valid one kept
    }
}
