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
}
