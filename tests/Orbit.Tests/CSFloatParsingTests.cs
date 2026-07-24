using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Orbit.Core;
using Orbit.Marketplaces;

namespace Orbit.Tests;

public class CSFloatParsingTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    /// <summary>Captures the outgoing request body and returns a canned success response.</summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? CapturedBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            CapturedBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"order-1"}"""),
            };
        }
    }

    [Theory]
    [InlineData(20.00, 2000)]
    [InlineData(20.999, 2100)]   // old truncation sent 2099 ($20.99) and underpaid
    [InlineData(12.345, 1235)]   // rounds away from zero, not down
    public async Task BuyNowAsync_ConvertsPriceToCents_ByRoundingNotTruncating(decimal price, long expectedCents)
    {
        using var handler = new CapturingHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://csfloat.com/api/") };
        var client = new CSFloatClient(http, () => "test-key", NullLogger<CSFloatClient>.Instance);

        await client.BuyNowAsync("listing-1", price);

        Assert.NotNull(handler.CapturedBody);
        using var doc = JsonDocument.Parse(handler.CapturedBody!);
        Assert.Equal(expectedCents, doc.RootElement.GetProperty("total_price").GetInt64());
        Assert.Equal("listing-1", doc.RootElement.GetProperty("contract_ids")[0].GetString());
    }

    private const string BaseItem = """
        "item": {
            "asset_id": "22547095285",
            "float_value": 0.028,
            "is_stattrak": false,
            "is_souvenir": false,
            "market_hash_name": "M4A4 | Poseidon (Factory New)"
        """;

    [Fact]
    public void ParseListings_ReferenceObject_UsesPredictedPriceAndQuantity()
    {
        var json = $$"""
            [{
                "id": "324288155723370196",
                "price": 26000,
                {{BaseItem}} },
                "reference": { "base_price": 25000, "predicted_price": 27500, "quantity": 12 }
            }]
            """;

        var listings = CSFloatClient.ParseListings(Parse(json));

        var listing = Assert.Single(listings);
        Assert.Equal(260m, listing.ListedPrice);
        Assert.NotNull(listing.EmbeddedReference);
        Assert.Equal(275m, listing.EmbeddedReference!.MedianPrice);
        Assert.Equal(12, listing.EmbeddedReference.SampleSize);
        Assert.Equal(["CSFloat"], listing.EmbeddedReference.Sources);
    }

    [Fact]
    public void ParseListings_ReferenceWithoutPredicted_FallsBackToBasePrice()
    {
        var json = $$"""
            [{
                "id": "1",
                "price": 26000,
                {{BaseItem}} },
                "reference": { "base_price": 25000, "quantity": 3 }
            }]
            """;

        var listing = Assert.Single(CSFloatClient.ParseListings(Parse(json)));
        Assert.Equal(250m, listing.EmbeddedReference!.MedianPrice);
    }

    [Fact]
    public void ParseListings_ScmOnly_UsesScmPriceAndVolume()
    {
        // Older/docs-shaped payload: no "reference" object, only item.scm.
        var json = $$"""
            [{
                "id": "1",
                "price": 26000,
                {{BaseItem}},
                    "scm": { "price": 175076, "volume": 7 }
                }
            }]
            """;

        var listing = Assert.Single(CSFloatClient.ParseListings(Parse(json)));
        Assert.Equal(1750.76m, listing.EmbeddedReference!.MedianPrice);
        Assert.Equal(7, listing.EmbeddedReference.SampleSize);
    }

    [Fact]
    public void ParseListings_NoReferenceData_LeavesEmbeddedReferenceNull()
    {
        var json = $$"""
            [{ "id": "1", "price": 26000, {{BaseItem}} } }]
            """;

        var listing = Assert.Single(CSFloatClient.ParseListings(Parse(json)));
        Assert.Null(listing.EmbeddedReference);
    }

    [Theory]
    [InlineData("0")]        // zero
    [InlineData("-500")]     // negative
    [InlineData("null")]     // present but null
    [InlineData("\"260\"")]  // present but a string, not a number
    public void ParseListings_MissingOrNonPositivePrice_SkipsTheListing(string priceLiteral)
    {
        // A $0/unparseable price must never produce a listing (which would look like free money to
        // an absolute-profit filter). Mirrors how the recent-sales parser rejects bad prices.
        var json = $$"""
            [{ "id": "1", "price": {{priceLiteral}}, {{BaseItem}} } }]
            """;

        Assert.Empty(CSFloatClient.ParseListings(Parse(json)));
    }

    [Fact]
    public void ParseListings_ItemMetadata_ParsesIconPaintSeedInspectAndStickers()
    {
        var json = """
            [{
                "id": "1",
                "price": 26000,
                "item": {
                    "asset_id": "22547095285",
                    "float_value": 0.028,
                    "is_stattrak": false,
                    "is_souvenir": false,
                    "market_hash_name": "M4A4 | Poseidon (Factory New)",
                    "paint_seed": 420,
                    "inspect_link": "steam://rungame/730/inspect",
                    "icon_url": "-9a81dlWLwJ2UUGb",
                    "stickers": [ { "name": "Sticker | Crown (Foil)" }, { "name": "Titan (Holo) | Katowice 2014" } ]
                }
            }]
            """;

        var listing = Assert.Single(CSFloatClient.ParseListings(Parse(json)));

        Assert.Equal(420, listing.PaintSeed);
        Assert.Equal("steam://rungame/730/inspect", listing.InspectUrl);
        Assert.Equal("https://community.cloudflare.steamstatic.com/economy/image/-9a81dlWLwJ2UUGb", listing.IconUrl);
        Assert.Equal(["Sticker | Crown (Foil)", "Titan (Holo) | Katowice 2014"], listing.Stickers);
    }

    [Fact]
    public void ParseListings_IconUrlAlreadyAbsolute_IsNotDoublePrefixed()
    {
        var json = $$"""
            [{
                "id": "1",
                "price": 26000,
                {{BaseItem}},
                    "icon_url": "https://example.com/already-full.png"
                }
            }]
            """;

        var listing = Assert.Single(CSFloatClient.ParseListings(Parse(json)));
        Assert.Equal("https://example.com/already-full.png", listing.IconUrl);
    }

    [Fact]
    public void ParseListings_NoItemMetadata_LeavesNewFieldsNullOrEmpty()
    {
        var listing = Assert.Single(CSFloatClient.ParseListings(Parse($$"""
            [{ "id": "1", "price": 26000, {{BaseItem}} } }]
            """)));

        Assert.Null(listing.PaintSeed);
        Assert.Null(listing.InspectUrl);
        Assert.Null(listing.IconUrl);
        Assert.Empty(listing.Stickers);
    }

    [Fact]
    public void ParseListings_ZeroScmPrice_IsIgnored()
    {
        var json = $$"""
            [{
                "id": "1",
                "price": 26000,
                {{BaseItem}},
                    "scm": { "price": 0, "volume": 0 }
                }
            }]
            """;

        var listing = Assert.Single(CSFloatClient.ParseListings(Parse(json)));
        Assert.Null(listing.EmbeddedReference);
    }

    [Fact]
    public void ParseRecentSales_DataWrapped_ParsesPriceFloatAndTimestamp()
    {
        var json = """
            { "data": [
                { "price": 26000, "sold_at": "2026-07-01T12:00:00Z", "item": { "float_value": 0.028 } },
                { "price": 27000, "sold_at": "2026-06-15T08:30:00Z", "item": { "float_value": 0.031 } }
            ] }
            """;

        var sales = CSFloatClient.ParseRecentSales(Parse(json));

        Assert.Equal(2, sales.Count);
        Assert.Equal(260m, sales[0].Price);
        Assert.Equal(0.028, sales[0].Float);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), sales[0].SoldAt);
        Assert.Equal(270m, sales[1].Price);
        Assert.Equal(0.031, sales[1].Float);
    }

    [Fact]
    public void ParseRecentSales_BareArray_IsAlsoAccepted()
    {
        var json = """
            [{ "price": 100, "sold_at": "2026-07-01T00:00:00Z", "item": { "float_value": 0.5 } }]
            """;

        var sale = Assert.Single(CSFloatClient.ParseRecentSales(Parse(json)));
        Assert.Equal(1m, sale.Price);
    }

    [Fact]
    public void ParseRecentSales_MissingFloatValue_LeavesFloatNull()
    {
        var json = """
            [{ "price": 100, "sold_at": "2026-07-01T00:00:00Z", "item": {} }]
            """;

        var sale = Assert.Single(CSFloatClient.ParseRecentSales(Parse(json)));
        Assert.Null(sale.Float);
    }

    [Fact]
    public void ParseRecentSales_MissingRequiredFields_SkipsEntry()
    {
        var json = """
            [
                { "sold_at": "2026-07-01T00:00:00Z", "item": { "float_value": 0.1 } },
                { "price": 100, "item": { "float_value": 0.1 } }
            ]
            """;

        Assert.Empty(CSFloatClient.ParseRecentSales(Parse(json)));
    }

    [Theory]
    [InlineData("AK-47 | Redline (Field-Tested)")]
    [InlineData("StatTrak™ AK-47 | Redline (Minimal Wear)")]
    [InlineData("Souvenir AWP | Dragon Lore (Factory New)")]
    [InlineData("★ Karambit | Doppler (Factory New)")]
    [InlineData("Sticker | Crown (Foil)")]          // non-wear parenthetical is part of the name
    [InlineData("Sealed Graffiti | X (Tiger Orange)")]
    [InlineData("Sir Bloody Miami Darryl | The Professionals")] // agent, no parenthetical
    [InlineData("Berlin 2019 Legends Holo/Foil")]   // no parenthetical at all
    public void StripDecorations_RoundTripsWithMarketHashNameBuild(string marketHashName)
    {
        var wear = MarketHashName.ParseWear(marketHashName);
        var statTrak = marketHashName.Contains("StatTrak", StringComparison.OrdinalIgnoreCase);
        var souvenir = marketHashName.Contains("Souvenir", StringComparison.OrdinalIgnoreCase);

        var skinName = CSFloatClient.StripDecorations(marketHashName, statTrak, souvenir, wear);
        var rebuilt = MarketHashName.Build(skinName, wear, statTrak, souvenir);

        Assert.Equal(marketHashName, rebuilt);
    }

    [Fact]
    public void StripDecorations_FoilSticker_KeepsFoilInsteadOfPricingWrongItem()
    {
        // Regression: the old code cut at the first " (", turning this into "Sticker | Crown"
        // and fetching sales for the (far cheaper) paper sticker.
        var name = "Sticker | Crown (Foil)";
        var stripped = CSFloatClient.StripDecorations(name, statTrak: false, souvenir: false,
            wear: MarketHashName.ParseWear(name));
        Assert.Equal("Sticker | Crown (Foil)", stripped);
    }

    [Fact]
    public void BuildListingsQuery_NoFilter_UsesDefaults()
    {
        var query = CSFloatClient.BuildListingsQuery(null);
        Assert.Equal("v1/listings?limit=50&sort_by=most_recent&type=buy_now", query);
    }

    [Fact]
    public void BuildListingsQuery_PriceAndFloatBounds_AreConvertedToCentsAndAppended()
    {
        var filter = new FilterCriteria { MinPrice = 1m, MaxPrice = 100.50m, MinFloat = 0.05, MaxFloat = 0.5 };
        var query = CSFloatClient.BuildListingsQuery(filter);

        Assert.Contains("min_price=100", query);
        Assert.Contains("max_price=10050", query);
        Assert.Contains("min_float=0.05", query);
        Assert.Contains("max_float=0.5", query);
    }
}
