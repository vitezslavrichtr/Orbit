using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>
/// CSMarketAPI pricing + account test via its official REST API (api.csmarketapi.com,
/// documented at api.csmarketapi.com/openapi.json). This is a pure price-data aggregator
/// across many marketplaces (Steam, Skinport, CSFloat, DMarket, etc.) — not a place to buy or
/// sell — so it has no selling fee and is never wired into the buy engine, only used for
/// reference pricing and the API Credentials page's connection test.
///
/// Auth: API key as the `key` query string parameter on every request (OpenAPI security scheme
/// "APIKeyQuery"). Prices in responses are plain decimal dollars, not cents.
/// </summary>
public sealed class CsMarketApiClient(HttpClient httpClient, Func<string?> credentialProvider, ILogger<CsMarketApiClient> logger)
    : IPriceSource, IAccountTestable
{
    public Marketplace Marketplace => Marketplace.CsMarketApi;

    public async Task<MarketplaceResult<MarketReference>> GetReferencePriceAsync(
        string skinName, SkinWear wear, bool statTrak, bool souvenir = false, string? credentialOverride = null, CancellationToken ct = default)
    {
        var apiKey = credentialOverride ?? credentialProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
            {
                Marketplace = Marketplace.CsMarketApi,
                Capability = "GetReferencePrice",
                Reason = "No CSMarketAPI key configured. Add one on the API page (the plug icon in the left rail).",
            });
        }

        var marketHashName = MarketHashName.Build(skinName, wear, statTrak, souvenir);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"v1/listings/latest/aggregate?key={Uri.EscapeDataString(apiKey)}&market_hash_name={Uri.EscapeDataString(marketHashName)}&currency=USD");
            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.CsMarketApi,
                    Capability = "GetReferencePrice",
                    Reason = "CSMarketAPI rejected the API key. Verify it in Settings.",
                });
            }
            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<MarketReference>.Error($"CSMarketAPI returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var reference = ParseAggregate(doc.RootElement, skinName, wear);
            if (reference is null)
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.CsMarketApi,
                    Capability = "GetReferencePrice",
                    Reason = "CSMarketAPI had no pricing data for this item.",
                });
            }

            return new MarketplaceResult<MarketReference>.Success(reference);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "CSMarketAPI price lookup failed for {SkinName} ({Wear})", skinName, wear);
            return new MarketplaceResult<MarketReference>.Error("Failed to reach CSMarketAPI.", ex);
        }
    }

    public async Task<MarketplaceResult<AccountStatus>> GetAccountStatusAsync(string? credentialOverride = null, CancellationToken ct = default)
    {
        var apiKey = credentialOverride ?? credentialProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new MarketplaceResult<AccountStatus>.Success(new AccountStatus { Connected = false });
        }

        try
        {
            // /v1/markets/ requires only the API key and returns a small fixed list — the
            // cheapest authenticated call available, so it doubles as a connection test.
            using var request = new HttpRequestMessage(HttpMethod.Get, $"v1/markets/?key={Uri.EscapeDataString(apiKey)}");
            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<AccountStatus>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.CsMarketApi,
                    Capability = "GetAccountStatus",
                    Reason = "CSMarketAPI rejected the API key. Verify it in Settings.",
                });
            }
            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<AccountStatus>.Error($"CSMarketAPI returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            // CSMarketAPI is a pure data API — there's no account/balance concept, just a valid key.
            return new MarketplaceResult<AccountStatus>.Success(new AccountStatus { Connected = true });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "CSMarketAPI account status check failed");
            return new MarketplaceResult<AccountStatus>.Error("Failed to reach CSMarketAPI.", ex);
        }
    }

    /// <summary>
    /// Aggregates the response's per-marketplace listing entries into one reference price by
    /// taking the lowest median/min across all returned markets — a deliberately conservative
    /// estimate of resale value, consistent with this app's other price sources.
    /// </summary>
    private static MarketReference? ParseAggregate(JsonElement root, string skinName, SkinWear wear)
    {
        if (!root.TryGetProperty("listings", out var listings) || listings.ValueKind != JsonValueKind.Array) return null;

        decimal? bestMedian = null;
        decimal? bestMin = null;
        int totalListings = 0;
        var sources = new List<string>();

        foreach (var listing in listings.EnumerateArray())
        {
            if (listing.TryGetProperty("market", out var marketEl) && marketEl.ValueKind == JsonValueKind.String)
            {
                sources.Add(marketEl.GetString()!);
            }
            if (listing.TryGetProperty("median_price", out var medEl) && medEl.ValueKind == JsonValueKind.Number)
            {
                var value = medEl.GetDecimal();
                if (bestMedian is null || value < bestMedian) bestMedian = value;
            }
            if (listing.TryGetProperty("min_price", out var minEl) && minEl.ValueKind == JsonValueKind.Number)
            {
                var value = minEl.GetDecimal();
                if (bestMin is null || value < bestMin) bestMin = value;
            }
            if (listing.TryGetProperty("listings", out var countEl) && countEl.ValueKind == JsonValueKind.Number)
            {
                totalListings += countEl.GetInt32();
            }
        }

        if (bestMedian is null && bestMin is null) return null;

        return new MarketReference
        {
            SkinName = skinName,
            Wear = wear,
            MedianPrice = bestMedian ?? bestMin!.Value,
            RecentSalePrice = bestMin,
            SampleSize = totalListings,
            Sources = sources,
            LastUpdated = DateTimeOffset.UtcNow,
        };
    }
}
