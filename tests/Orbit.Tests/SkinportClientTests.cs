using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Core;
using Orbit.Marketplaces;

namespace Orbit.Tests;

public class SkinportClientTests
{
    private const string CatalogJson = """
        [
            { "market_hash_name": "AK-47 | Redline (Field-Tested)", "median_price": 25.50, "min_price": 20.00, "quantity": 12 },
            { "market_hash_name": "AWP | Asiimov (Field-Tested)", "median_price": 90.00, "min_price": 85.00, "quantity": 3 }
        ]
        """;

    /// <summary>Counts requests and always returns the same catalog, so tests can assert the
    /// client fetched it at most once per lookup burst instead of once per lookup.</summary>
    private sealed class CountingHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CatalogJson) });
        }
    }

    private static SkinportClient CreateClient(CountingHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.skinport.com/") };
        return new SkinportClient(http, () => "client-id:client-secret", NullLogger<SkinportClient>.Instance);
    }

    [Fact]
    public async Task GetReferencePrice_MultipleLookups_FetchTheCatalogOnlyOnce()
    {
        using var handler = new CountingHandler();
        var client = CreateClient(handler);

        var a = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);
        var b = await client.GetReferencePriceAsync("AWP | Asiimov", SkinWear.FieldTested, statTrak: false);
        var c = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        Assert.Equal(1, handler.RequestCount); // one fetch served all three lookups
        Assert.IsType<MarketplaceResult<MarketReference>.Success>(a);
        Assert.IsType<MarketplaceResult<MarketReference>.Success>(b);
        Assert.IsType<MarketplaceResult<MarketReference>.Success>(c);
    }

    [Fact]
    public async Task GetReferencePrice_ParsesMedianMinAndQuantity()
    {
        using var handler = new CountingHandler();
        var client = CreateClient(handler);

        var result = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        var success = Assert.IsType<MarketplaceResult<MarketReference>.Success>(result);
        Assert.Equal(25.50m, success.Value.MedianPrice);
        Assert.Equal(20.00m, success.Value.RecentSalePrice);
        Assert.Equal(12, success.Value.SampleSize);
    }

    [Fact]
    public async Task GetReferencePrice_ItemNotInCatalog_ReturnsLimitation()
    {
        using var handler = new CountingHandler();
        var client = CreateClient(handler);

        var result = await client.GetReferencePriceAsync("Desert Eagle | Blaze", SkinWear.FactoryNew, statTrak: false);

        Assert.IsType<MarketplaceResult<MarketReference>.LimitationResult>(result);
    }

    [Fact]
    public async Task GetReferencePrice_NoCredential_ReturnsLimitationWithoutAnyRequest()
    {
        using var handler = new CountingHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.skinport.com/") };
        var client = new SkinportClient(http, () => null, NullLogger<SkinportClient>.Instance);

        var result = await client.GetReferencePriceAsync("AK-47 | Redline", SkinWear.FieldTested, statTrak: false);

        Assert.IsType<MarketplaceResult<MarketReference>.LimitationResult>(result);
        Assert.Equal(0, handler.RequestCount);
    }
}
