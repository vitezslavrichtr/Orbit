using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>
/// Skinport pricing + account test via the official REST API (docs.skinport.com). Never used
/// for buying — this app only buys via CSFloat.
///
/// Credential format: the single "API key" field stores "clientId:clientSecret" (Skinport issues
/// a client ID/secret pair, not a single key) — the whole string is base64-encoded directly for
/// the Basic auth header, matching Skinport's own documented `Base64(clientId:clientSecret)` scheme.
/// </summary>
public sealed class SkinportClient(HttpClient httpClient, Func<string?> credentialProvider, ILogger<SkinportClient> logger)
    : IPriceSource, IAccountTestable
{
    public Marketplace Marketplace => Marketplace.Skinport;

    public async Task<MarketplaceResult<MarketReference>> GetReferencePriceAsync(
        string skinName, SkinWear wear, bool statTrak, string? credentialOverride = null, CancellationToken ct = default)
    {
        var marketHashName = MarketHashName.Build(skinName, wear, statTrak, souvenir: false);

        try
        {
            // The items endpoint is Skinport's public catalog — no auth required, but we still
            // require a saved key for consistency with the rest of the app's credential model.
            if (string.IsNullOrWhiteSpace(credentialOverride ?? credentialProvider()))
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Skinport,
                    Capability = "GetReferencePrice",
                    Reason = "No Skinport API credentials configured. Add them on the API page (the plug icon in the left rail).",
                });
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/items?app_id=730&currency=USD&tradable=0");
            using var response = await httpClient.SendAsync(request, ct);

            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<MarketReference>.Error($"Skinport returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var reference = ParseItem(doc.RootElement, marketHashName, skinName, wear);
            if (reference is null)
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Skinport,
                    Capability = "GetReferencePrice",
                    Reason = "Skinport had no listing for this item.",
                });
            }

            return new MarketplaceResult<MarketReference>.Success(reference);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Skinport price lookup failed for {SkinName} ({Wear})", skinName, wear);
            return new MarketplaceResult<MarketReference>.Error("Failed to reach Skinport.", ex);
        }
    }

    public async Task<MarketplaceResult<AccountStatus>> GetAccountStatusAsync(string? credentialOverride = null, CancellationToken ct = default)
    {
        var credential = credentialOverride ?? credentialProvider();
        if (string.IsNullOrWhiteSpace(credential))
        {
            return new MarketplaceResult<AccountStatus>.Success(new AccountStatus { Connected = false });
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/account/transactions?page=1");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.Trim())));

            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<AccountStatus>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Skinport,
                    Capability = "GetAccountStatus",
                    Reason = "Skinport rejected the client ID/secret pair. Verify it in Settings.",
                });
            }
            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<AccountStatus>.Error($"Skinport returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            return new MarketplaceResult<AccountStatus>.Success(new AccountStatus { Connected = true });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Skinport account status check failed");
            return new MarketplaceResult<AccountStatus>.Error("Failed to reach Skinport.", ex);
        }
    }

    private static MarketReference? ParseItem(JsonElement root, string marketHashName, string skinName, SkinWear wear)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;

        foreach (var item in root.EnumerateArray())
        {
            if (!item.TryGetProperty("market_hash_name", out var nameEl) ||
                !string.Equals(nameEl.GetString(), marketHashName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            decimal? median = item.TryGetProperty("median_price", out var medEl) && medEl.ValueKind == JsonValueKind.Number
                ? medEl.GetDecimal()
                : null;
            decimal? min = item.TryGetProperty("min_price", out var minEl) && minEl.ValueKind == JsonValueKind.Number
                ? minEl.GetDecimal()
                : null;
            int quantity = item.TryGetProperty("quantity", out var qtyEl) && qtyEl.ValueKind == JsonValueKind.Number
                ? qtyEl.GetInt32()
                : 0;

            if (median is null && min is null) return null;

            return new MarketReference
            {
                SkinName = skinName,
                Wear = wear,
                MedianPrice = median ?? min!.Value,
                RecentSalePrice = min,
                SampleSize = quantity,
                Sources = ["Skinport"],
                LastUpdated = DateTimeOffset.UtcNow,
            };
        }

        return null;
    }
}
