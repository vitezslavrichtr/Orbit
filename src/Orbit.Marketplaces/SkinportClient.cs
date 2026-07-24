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
    private sealed record CatalogEntry(decimal? Median, decimal? Min, int Quantity);

    // Skinport publicly rate-limits v1/items to ~8 requests per 5 minutes. GetReferencePriceAsync
    // used to fetch the ENTIRE catalog (thousands of items, multi-MB) on every single lookup — a
    // scan with more than a handful of distinct skins would 429 itself almost immediately, and
    // Skinport would silently drop out of the pricing median from then on. One fetch now serves
    // every lookup for the cache's lifetime.
    private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim _catalogLock = new(1, 1);
    private Dictionary<string, CatalogEntry>? _catalogCache;
    private DateTimeOffset _catalogCacheExpiresAt = DateTimeOffset.MinValue;

    public Marketplace Marketplace => Marketplace.Skinport;

    public async Task<MarketplaceResult<MarketReference>> GetReferencePriceAsync(
        string skinName, SkinWear wear, bool statTrak, bool souvenir = false, string? credentialOverride = null, CancellationToken ct = default)
    {
        var marketHashName = MarketHashName.Build(skinName, wear, statTrak, souvenir);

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

        var (catalog, error) = await GetCatalogAsync(ct);
        if (catalog is null)
        {
            return new MarketplaceResult<MarketReference>.Error(error ?? "Failed to reach Skinport.");
        }

        if (!catalog.TryGetValue(marketHashName, out var entry) || (entry.Median is null && entry.Min is null))
        {
            return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
            {
                Marketplace = Marketplace.Skinport,
                Capability = "GetReferencePrice",
                Reason = "Skinport had no listing for this item.",
            });
        }

        return new MarketplaceResult<MarketReference>.Success(new MarketReference
        {
            SkinName = skinName,
            Wear = wear,
            MedianPrice = entry.Median ?? entry.Min!.Value,
            RecentSalePrice = entry.Min,
            SampleSize = entry.Quantity,
            Sources = ["Skinport"],
            LastUpdated = DateTimeOffset.UtcNow,
        });
    }

    /// <summary>
    /// Returns the cached catalog if still fresh, otherwise fetches and re-caches it. Concurrent
    /// callers during a miss share one in-flight fetch instead of each firing their own request.
    /// </summary>
    private async Task<(Dictionary<string, CatalogEntry>? Catalog, string? Error)> GetCatalogAsync(CancellationToken ct)
    {
        if (_catalogCache is { } cached && DateTimeOffset.UtcNow < _catalogCacheExpiresAt)
        {
            return (cached, null);
        }

        await _catalogLock.WaitAsync(ct);
        try
        {
            // Re-check after acquiring the lock: another caller may have just refreshed it.
            if (_catalogCache is { } refreshed && DateTimeOffset.UtcNow < _catalogCacheExpiresAt)
            {
                return (refreshed, null);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/items?app_id=730&currency=USD&tradable=0");
            using var response = await httpClient.SendAsync(request, ct);

            if (!response.IsSuccessStatusCode)
            {
                return (null, $"Skinport returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var parsed = ParseCatalog(doc.RootElement);
            _catalogCache = parsed;
            _catalogCacheExpiresAt = DateTimeOffset.UtcNow + CatalogCacheTtl;
            return (parsed, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Skinport catalog fetch failed");
            return (null, "Failed to reach Skinport.");
        }
        finally
        {
            _catalogLock.Release();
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

    /// <summary>Parses the whole catalog response once into a by-name lookup, keyed
    /// case-insensitively since Skinport's own casing has been observed to vary.</summary>
    private static Dictionary<string, CatalogEntry> ParseCatalog(JsonElement root)
    {
        var result = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase);
        if (root.ValueKind != JsonValueKind.Array) return result;

        foreach (var item in root.EnumerateArray())
        {
            if (!item.TryGetProperty("market_hash_name", out var nameEl)) continue;
            var name = nameEl.GetString();
            if (string.IsNullOrEmpty(name)) continue;

            decimal? median = item.TryGetProperty("median_price", out var medEl) && medEl.ValueKind == JsonValueKind.Number
                ? medEl.GetDecimal()
                : null;
            decimal? min = item.TryGetProperty("min_price", out var minEl) && minEl.ValueKind == JsonValueKind.Number
                ? minEl.GetDecimal()
                : null;
            int quantity = item.TryGetProperty("quantity", out var qtyEl) && qtyEl.ValueKind == JsonValueKind.Number
                ? qtyEl.GetInt32()
                : 0;

            result[name] = new CatalogEntry(median, min, quantity);
        }

        return result;
    }
}
