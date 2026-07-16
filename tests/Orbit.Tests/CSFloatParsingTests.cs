using System.Text.Json;
using Orbit.Core;
using Orbit.Marketplaces;

namespace Orbit.Tests;

public class CSFloatParsingTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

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
