using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Core;
using Orbit.Marketplaces;

namespace Orbit.Tests;

/// <summary>
/// Guards the money-critical price-unit conversions for the reference-price sources that feed the
/// averaged market median (and thus Live+AutoBuy profit math). A wrong divisor here silently
/// inflates resale estimates and can fabricate "profit" on a losing purchase, so each source's
/// documented denomination is pinned with a canned response.
/// </summary>
public class MarketplacePriceUnitTests
{
    private sealed class CannedHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    }

    private static HttpClient Client(string baseAddress, string json) =>
        new(new CannedHandler(json)) { BaseAddress = new Uri(baseAddress) };

    [Fact]
    public async Task Waxpeer_MinPrice_IsInterpretedAsThousandthsOfADollar()
    {
        // Waxpeer denominates in 1/1000 USD: 15000 => $15.00 (NOT $150.00 under a cents reading).
        var http = Client("https://api.waxpeer.com/",
            """{"success":true,"items":[{"name":"AK-47 | Redline (Field-Tested)","min":15000,"count":4}]}""");
        var client = new WaxpeerClient(http, () => "key", NullLogger<WaxpeerClient>.Instance);

        var result = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        var reference = Assert.IsType<MarketplaceResult<MarketReference>.Success>(result);
        Assert.Equal(15.00m, reference.Value.MedianPrice);
    }

    [Fact]
    public async Task PriceEmpire_Prices_AreInterpretedAsCents()
    {
        // PriceEmpire returns integer cents: 3800 => $38.00 (NOT $3800 under a whole-dollar reading).
        var http = Client("https://api.pricempire.com/", """[{"median":3800,"min":3500,"count":9}]""");
        var client = new PriceEmpireClient(http, () => "key", NullLogger<PriceEmpireClient>.Instance);

        var result = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        var reference = Assert.IsType<MarketplaceResult<MarketReference>.Success>(result);
        Assert.Equal(38.00m, reference.Value.MedianPrice);
        Assert.Equal(35.00m, reference.Value.RecentSalePrice);
    }

    [Fact]
    public async Task CsMarketApi_Prices_AreWholeDollarsNotCents()
    {
        // CSMarketAPI returns plain decimal dollars: 38.00 => $38.00 (no /100 scaling).
        var http = Client("https://api.csmarketapi.com/",
            """{"listings":[{"market":"skinport","median_price":38.00,"min_price":35.00,"listings":9}]}""");
        var client = new CsMarketApiClient(http, () => "key", NullLogger<CsMarketApiClient>.Instance);

        var result = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        var reference = Assert.IsType<MarketplaceResult<MarketReference>.Success>(result);
        Assert.Equal(38.00m, reference.Value.MedianPrice);
        Assert.Equal(35.00m, reference.Value.RecentSalePrice);
    }

    [Fact]
    public async Task CsMarketApi_MultipleMarkets_TakesTheLowestMedian_ConservativeResaleEstimate()
    {
        // Aggregates across markets by taking the LOWEST median/min — a bug that took the max would
        // inflate the resale estimate and fabricate profit. 40 vs 38 => must use 38.
        var http = Client("https://api.csmarketapi.com/",
            """{"listings":[{"market":"skinport","median_price":40.00,"min_price":37.00,"listings":3},{"market":"csfloat","median_price":38.00,"min_price":34.00,"listings":5}]}""");
        var client = new CsMarketApiClient(http, () => "key", NullLogger<CsMarketApiClient>.Instance);

        var result = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        var reference = Assert.IsType<MarketplaceResult<MarketReference>.Success>(result);
        Assert.Equal(38.00m, reference.Value.MedianPrice);   // lowest median
        Assert.Equal(34.00m, reference.Value.RecentSalePrice); // lowest min
        Assert.Equal(8, reference.Value.SampleSize);           // listing counts summed
    }

    [Fact]
    public async Task CsMarketApi_NoPricingData_IsAGracefulLimitationNotAWrongPrice()
    {
        var http = Client("https://api.csmarketapi.com/", """{"listings":[]}""");
        var client = new CsMarketApiClient(http, () => "key", NullLogger<CsMarketApiClient>.Instance);

        var result = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        Assert.IsType<MarketplaceResult<MarketReference>.LimitationResult>(result);
    }
}
