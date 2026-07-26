using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>
/// Reference pricing via the PriceEmpire API (api.pricempire.com). Used purely for
/// median/recent-sale price lookups — never for executing trades.
///
/// NOTE: exact response field names below are based on PriceEmpire's public docs
/// (pricempire.com/docs) at time of writing and should be re-verified once a real
/// API key is available for a live test call — see docs/UI_REFERENCE.md.
/// </summary>
public sealed class PriceEmpireClient(HttpClient httpClient, Func<string?> apiKeyProvider, ILogger<PriceEmpireClient> logger)
    : IPriceSource
{
    public Marketplace Marketplace => Marketplace.PriceEmpire;

    public async Task<MarketplaceResult<MarketReference>> GetReferencePriceAsync(
        string skinName, SkinWear wear, bool statTrak, bool souvenir = false, string? credentialOverride = null, CancellationToken ct = default)
    {
        var apiKey = credentialOverride ?? apiKeyProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
            {
                Marketplace = Marketplace.PriceEmpire,
                Capability = "GetReferencePrice",
                Reason = "No PriceEmpire API key configured. Add one on the API page (the plug icon in the left rail).",
            });
        }

        var marketHashName = MarketHashName.Build(skinName, wear, statTrak, souvenir);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"v3/items/prices?app_id=730&market_hash_name={Uri.EscapeDataString(marketHashName)}");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);

            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.PriceEmpire,
                    Capability = "GetReferencePrice",
                    Reason = "PriceEmpire rejected the API key (unauthorized). Verify the key in Settings.",
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<MarketReference>.Error(
                    $"PriceEmpire returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var reference = ParseReference(doc.RootElement, skinName, wear);
            if (reference is null)
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.PriceEmpire,
                    Capability = "GetReferencePrice",
                    Reason = "PriceEmpire response did not contain a recognizable price for this item (possibly delisted/no sales).",
                });
            }

            return new MarketplaceResult<MarketReference>.Success(reference);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "PriceEmpire lookup failed for {SkinName} ({Wear})", skinName, wear);
            return new MarketplaceResult<MarketReference>.Error("Failed to reach PriceEmpire.", ex);
        }
    }

    private static MarketReference? ParseReference(JsonElement root, string skinName, SkinWear wear)
    {
        // Defensive parsing: PriceEmpire's exact shape can vary by plan/version, so we
        // look for the first array/object entry and accept several plausible field names
        // rather than assuming one fixed schema.
        var element = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0
            ? root[0]
            : root;

        if (element.ValueKind != JsonValueKind.Object) return null;

        decimal? median = TryGetDecimal(element, "median", "median_price", "avg", "average");
        decimal? recent = TryGetDecimal(element, "min", "recent", "last_sale", "price");
        int sampleSize = TryGetInt(element, "count", "sample_size", "volume") ?? 0;

        if (median is null && recent is null) return null;

        // PriceEmpire returns every price as an INTEGER NUMBER OF CENTS (confirmed against
        // developers.pricempire.com: "All prices are returned in cents (integer)", e.g. 3800 = $38.00).
        // Consuming these as whole dollars overstated every PriceEmpire value 100x — and since this
        // feeds the averaged market median that can drive a Live+AutoBuy decision, an inflated median
        // fabricates profit on genuinely unprofitable listings. Convert to dollars here.
        median = median / 100m;
        recent = recent / 100m;

        var sources = new List<string>();
        if (element.TryGetProperty("sources", out var sourcesEl) && sourcesEl.ValueKind == JsonValueKind.Object)
        {
            sources.AddRange(sourcesEl.EnumerateObject().Select(p => p.Name));
        }

        return new MarketReference
        {
            SkinName = skinName,
            Wear = wear,
            MedianPrice = median ?? recent!.Value,
            RecentSalePrice = recent,
            SampleSize = sampleSize,
            Sources = sources,
            LastUpdated = DateTimeOffset.UtcNow,
        };
    }

    private static decimal? TryGetDecimal(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var value)) return value;
                // API data is always '.'-decimal regardless of the machine's locale — parse it
                // with InvariantCulture explicitly so a string "12.34" can never be misread as
                // 1234 (or dropped) if this runs under a comma-decimal culture.
                if (prop.ValueKind == JsonValueKind.String &&
                    decimal.TryParse(prop.GetString(), System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
        }
        return null;
    }

    private static int? TryGetInt(JsonElement element, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var value))
            {
                return value;
            }
        }
        return null;
    }
}
