using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>
/// CSFloat listings + trading via the official API (docs.csfloat.com). This is the only
/// marketplace this app buys from. Confirmed against a live (unauthenticated) request:
/// GET /v1/listings returns 403 "You need to be logged in to search listings" — so browsing
/// requires an API key despite some third-party docs suggesting otherwise. docs.csfloat.com
/// doesn't document a purchase endpoint at all; BuyNowAsync's POST /v1/listings/buy with a
/// contract_ids array is the endpoint CSFloat's own web client calls, cross-checked against
/// several independent reverse-engineered clients (csfloat_api, csfloat_go) since there's no
/// official spec to verify against. If CSFloat's API does not support a required capability,
/// GetActiveListingsAsync/BuyNowAsync return a MarketplaceLimitation instead of attempting any
/// workaround. GetRecentSalesAsync hits another undocumented-but-confirmed endpoint,
/// GET /v1/history/{market_hash_name}/sales, which is CSFloat's only source of per-sale
/// price+float+timestamp data — nothing else in this app has that.
/// </summary>
public sealed class CSFloatClient(HttpClient httpClient, Func<string?> apiKeyProvider, ILogger<CSFloatClient> logger)
    : IMarketplaceClient, IAccountTestable, ISalesHistorySource
{
    public Marketplace Marketplace => Marketplace.CSFloat;

    public async Task<MarketplaceResult<IReadOnlyList<Listing>>> GetActiveListingsAsync(FilterCriteria? filter = null, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildListingsQuery(filter));
            ApplyAuth(request);

            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<IReadOnlyList<Listing>>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.CSFloat,
                    Capability = "GetActiveListings",
                    Reason = "CSFloat requires an authenticated API key to browse listings. Add one on the API page (the plug icon in the left rail).",
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<IReadOnlyList<Listing>>.Error(
                    $"CSFloat returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var listings = ParseListings(doc.RootElement);
            return new MarketplaceResult<IReadOnlyList<Listing>>.Success(listings);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "CSFloat GetActiveListings failed");
            return new MarketplaceResult<IReadOnlyList<Listing>>.Error("Failed to reach CSFloat.", ex);
        }
    }

    public async Task<MarketplaceResult<AccountStatus>> GetAccountStatusAsync(string? credentialOverride = null, CancellationToken ct = default)
    {
        var apiKey = credentialOverride ?? apiKeyProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new MarketplaceResult<AccountStatus>.Success(new AccountStatus { Connected = false });
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/me");
            ApplyAuth(request, credentialOverride);

            using var response = await httpClient.SendAsync(request, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<AccountStatus>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.CSFloat,
                    Capability = "GetAccountStatus",
                    Reason = "CSFloat rejected the API key (unauthorized). Verify the key in Settings.",
                });
            }
            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<AccountStatus>.Error($"CSFloat returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            decimal? balance = root.TryGetProperty("balance", out var balEl) && balEl.TryGetDecimal(out var b) ? b / 100m : null;
            string? name = root.TryGetProperty("username", out var nameEl) ? nameEl.GetString() : null;

            return new MarketplaceResult<AccountStatus>.Success(new AccountStatus
            {
                Connected = true,
                BalanceAvailable = balance,
                DisplayName = name,
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "CSFloat GetAccountStatus failed");
            return new MarketplaceResult<AccountStatus>.Error("Failed to reach CSFloat.", ex);
        }
    }

    public async Task<MarketplaceResult<PurchaseResult>> BuyNowAsync(
        string listingId, decimal expectedTotalPrice, CancellationToken ct = default)
    {
        var apiKey = apiKeyProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new MarketplaceResult<PurchaseResult>.LimitationResult(new MarketplaceLimitation
            {
                Marketplace = Marketplace.CSFloat,
                Capability = "BuyNow",
                Reason = "No CSFloat API key configured. Add one on the API page (the plug icon in the left rail).",
            });
        }

        try
        {
            // CSFloat's official docs don't cover purchasing at all; this is the endpoint their
            // own web client calls (confirmed against multiple independent reverse-engineered
            // clients): a bulk buy accepting one or more listing/contract IDs at once.
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/listings/buy");
            ApplyAuth(request);
            request.Content = JsonContent.Create(new
            {
                // Round, don't truncate: (long)(20.999m * 100) would send 2099 (=$20.99) and
                // underpay the listing. AwayFromZero matches how prices are shown elsewhere.
                total_price = (long)Math.Round(expectedTotalPrice * 100m, MidpointRounding.AwayFromZero),
                contract_ids = new[] { listingId },
            });

            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.NotImplemented)
            {
                return new MarketplaceResult<PurchaseResult>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.CSFloat,
                    Capability = "BuyNow",
                    Reason = "CSFloat's API did not accept the buy-now request (endpoint unavailable for this account/listing). No workaround was attempted.",
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                return new MarketplaceResult<PurchaseResult>.Error($"CSFloat purchase failed: {(int)response.StatusCode} {body}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            string? orderId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : listingId;

            return new MarketplaceResult<PurchaseResult>.Success(new PurchaseResult
            {
                Success = true,
                MarketplaceOrderId = orderId,
                ActualPrice = expectedTotalPrice,
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogError(ex, "CSFloat BuyNow failed for listing {ListingId}", listingId);
            return new MarketplaceResult<PurchaseResult>.Error("Failed to reach CSFloat for purchase.", ex);
        }
    }

    public async Task<MarketplaceResult<IReadOnlyList<RecentSale>>> GetRecentSalesAsync(
        string marketHashName, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"v1/history/{Uri.EscapeDataString(marketHashName)}/sales");
            ApplyAuth(request);

            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.NotImplemented)
            {
                return new MarketplaceResult<IReadOnlyList<RecentSale>>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.CSFloat,
                    Capability = "GetRecentSales",
                    Reason = "CSFloat's sales-history endpoint did not accept the request (endpoint unavailable for this account/item). No workaround was attempted.",
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<IReadOnlyList<RecentSale>>.Error(
                    $"CSFloat returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var sales = ParseRecentSales(doc.RootElement);
            return new MarketplaceResult<IReadOnlyList<RecentSale>>.Success(sales);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "CSFloat GetRecentSales failed for {MarketHashName}", marketHashName);
            return new MarketplaceResult<IReadOnlyList<RecentSale>>.Error("Failed to reach CSFloat.", ex);
        }
    }

    internal static IReadOnlyList<RecentSale> ParseRecentSales(JsonElement root)
    {
        var array = root.ValueKind == JsonValueKind.Array
            ? root
            : root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data
                : default;

        if (array.ValueKind != JsonValueKind.Array) return [];

        var sales = new List<RecentSale>();
        foreach (var el in array.EnumerateArray())
        {
            var sale = TryParseRecentSale(el);
            if (sale is not null) sales.Add(sale);
        }
        return sales;
    }

    private static RecentSale? TryParseRecentSale(JsonElement el)
    {
        if (!el.TryGetProperty("price", out var priceEl) || !priceEl.TryGetDecimal(out var cents)) return null;
        if (!el.TryGetProperty("sold_at", out var soldAtEl) || !soldAtEl.TryGetDateTimeOffset(out var soldAt)) return null;

        double? floatValue = el.TryGetProperty("item", out var itemEl) &&
            itemEl.TryGetProperty("float_value", out var floatEl) && floatEl.TryGetDouble(out var f)
                ? f
                : null;

        return new RecentSale
        {
            Price = cents / 100m,
            Float = floatValue,
            SoldAt = soldAt,
        };
    }

    /// <summary>
    /// Pushes the server-side-capable parts of the filter (price/float bounds, per
    /// docs.csfloat.com) into the listings query. Prices are converted to cents.
    /// Only buy-now listings are requested — auctions can't be bought instantly.
    /// </summary>
    internal static string BuildListingsQuery(FilterCriteria? filter)
    {
        // limit is capped at 50 by CSFloat's API — requesting more returns 400 Bad Request.
        var query = "v1/listings?limit=50&sort_by=most_recent&type=buy_now";
        if (filter is null) return query;

        if (filter.MinPrice is { } minPrice && minPrice > 0) query += $"&min_price={(long)(minPrice * 100)}";
        if (filter.MaxPrice is { } maxPrice && maxPrice > 0) query += $"&max_price={(long)(maxPrice * 100)}";
        if (filter.MinFloat is { } minFloat) query += $"&min_float={minFloat.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        if (filter.MaxFloat is { } maxFloat) query += $"&max_float={maxFloat.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        return query;
    }

    private void ApplyAuth(HttpRequestMessage request, string? credentialOverride = null)
    {
        var apiKey = credentialOverride ?? apiKeyProvider();
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Add("Authorization", apiKey);
        }
    }

    internal static IReadOnlyList<Listing> ParseListings(JsonElement root)
    {
        var array = root.ValueKind == JsonValueKind.Array
            ? root
            : root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data
                : default;

        if (array.ValueKind != JsonValueKind.Array) return [];

        var results = new List<Listing>();
        foreach (var el in array.EnumerateArray())
        {
            var listing = TryParseListing(el);
            if (listing is not null) results.Add(listing);
        }
        return results;
    }

    private static Listing? TryParseListing(JsonElement el)
    {
        if (!el.TryGetProperty("id", out var idEl)) return null;
        if (!el.TryGetProperty("price", out var priceEl)) return null;
        if (!el.TryGetProperty("item", out var itemEl)) return null;

        // CSFloat prices are in cents. Reject the listing outright if the price is missing,
        // non-numeric, or non-positive instead of silently defaulting to $0 — a $0 "listing"
        // is not a real, buyable price and, with an absolute-profit filter, would look like
        // free money. The ValueKind guard matters: JsonElement.TryGetDecimal THROWS (not returns
        // false) on a Null/String element, so a single "price": null listing would otherwise abort
        // the whole batch parse. Mirrors TryParseRecentSale's handling of an unparseable price.
        if (priceEl.ValueKind != System.Text.Json.JsonValueKind.Number
            || !priceEl.TryGetDecimal(out var cents) || cents <= 0) return null;
        var priceDecimal = cents / 100m;

        var marketHashName = itemEl.TryGetProperty("market_hash_name", out var mhnEl) ? mhnEl.GetString() ?? "" : "";
        if (marketHashName.Length == 0) return null;

        var wear = MarketHashName.ParseWear(marketHashName);
        var statTrak = marketHashName.Contains("StatTrak", StringComparison.OrdinalIgnoreCase);
        var souvenir = marketHashName.Contains("Souvenir", StringComparison.OrdinalIgnoreCase);
        var skinName = StripDecorations(marketHashName, statTrak, souvenir, wear);

        double? floatValue = itemEl.TryGetProperty("float_value", out var floatEl) && floatEl.TryGetDouble(out var f) ? f : null;
        var assetId = itemEl.TryGetProperty("asset_id", out var assetEl) ? assetEl.GetString() ?? idEl.GetString()! : idEl.GetString()!;

        int? paintSeed = itemEl.TryGetProperty("paint_seed", out var seedEl) && seedEl.TryGetInt32(out var seed) ? seed : null;
        string? inspectUrl = itemEl.TryGetProperty("inspect_link", out var inspectEl) ? inspectEl.GetString() : null;
        string? iconUrl = BuildIconUrl(itemEl);
        var stickers = itemEl.TryGetProperty("stickers", out var stickersEl) && stickersEl.ValueKind == JsonValueKind.Array
            ? stickersEl.EnumerateArray()
                .Select(s => s.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .ToList()
            : (IReadOnlyList<string>)[];

        return new Listing
        {
            Id = idEl.GetString()!,
            Marketplace = Marketplace.CSFloat,
            AssetId = assetId,
            SkinName = skinName,
            Wear = wear,
            Float = floatValue,
            StatTrak = statTrak,
            Souvenir = souvenir,
            Stickers = stickers,
            ListedPrice = priceDecimal,
            Currency = "USD",
            SeenAt = DateTimeOffset.UtcNow,
            InspectUrl = inspectUrl,
            IconUrl = iconUrl,
            PaintSeed = paintSeed,
            EmbeddedReference = TryParseEmbeddedReference(el, itemEl, skinName, wear),
        };
    }

    /// <summary>CSFloat's item.icon_url is a bare Steam economy image hash, not a full URL.</summary>
    private static string? BuildIconUrl(JsonElement itemEl)
    {
        if (!itemEl.TryGetProperty("icon_url", out var iconEl)) return null;
        var hash = iconEl.GetString();
        if (string.IsNullOrWhiteSpace(hash)) return null;
        return hash.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? hash
            : $"https://community.cloudflare.steamstatic.com/economy/image/{hash}";
    }

    /// <summary>
    /// CSFloat embeds its own reference pricing in each listing: a "reference" object
    /// (predicted_price/base_price/quantity, live API) and/or the Steam Community Market
    /// snapshot "item.scm" (price/volume, per docs.csfloat.com). All prices are cents.
    /// Preferred order: predicted_price → base_price → scm.price.
    /// </summary>
    private static MarketReference? TryParseEmbeddedReference(JsonElement listingEl, JsonElement itemEl, string skinName, SkinWear wear)
    {
        decimal? referencePrice = null;
        int sampleSize = 0;

        if (listingEl.TryGetProperty("reference", out var refEl) && refEl.ValueKind == JsonValueKind.Object)
        {
            if (refEl.TryGetProperty("predicted_price", out var predEl) && predEl.TryGetDecimal(out var pred) && pred > 0)
                referencePrice = pred / 100m;
            else if (refEl.TryGetProperty("base_price", out var baseEl) && baseEl.TryGetDecimal(out var basePrice) && basePrice > 0)
                referencePrice = basePrice / 100m;

            if (refEl.TryGetProperty("quantity", out var qtyEl) && qtyEl.TryGetInt32(out var qty))
                sampleSize = qty;
        }

        if (itemEl.TryGetProperty("scm", out var scmEl) && scmEl.ValueKind == JsonValueKind.Object)
        {
            if (referencePrice is null &&
                scmEl.TryGetProperty("price", out var scmPriceEl) && scmPriceEl.TryGetDecimal(out var scmPrice) && scmPrice > 0)
                referencePrice = scmPrice / 100m;

            if (sampleSize == 0 &&
                scmEl.TryGetProperty("volume", out var volEl) && volEl.TryGetInt32(out var vol))
                sampleSize = vol;
        }

        if (referencePrice is null) return null;

        return new MarketReference
        {
            SkinName = skinName,
            Wear = wear,
            MedianPrice = referencePrice.Value,
            SampleSize = sampleSize,
            Sources = ["CSFloat"],
            LastUpdated = DateTimeOffset.UtcNow,
        };
    }

    internal static string StripDecorations(string marketHashName, bool statTrak, bool souvenir, SkinWear wear)
    {
        var name = marketHashName;
        if (statTrak) name = name.Replace("StatTrak™ ", "", StringComparison.OrdinalIgnoreCase);
        if (souvenir) name = name.Replace("Souvenir ", "", StringComparison.OrdinalIgnoreCase);

        // Only strip a *trailing* wear parenthetical, and only when a wear was actually parsed.
        // Items with no wear band (stickers, cases, agents, charms, music kits) or whose
        // parenthetical is part of the real name — "Sticker | Crown (Foil)", "(Holo)" — must keep
        // it. The old code cut at the FIRST " (", turning "Sticker | Crown (Foil)" into
        // "Sticker | Crown" and pricing the listing against the wrong (often 10x off) item.
        // Keeping the suffix also makes StripDecorations the exact inverse of MarketHashName.Build.
        if (wear == SkinWear.NoWear) return name;
        var parenIndex = name.LastIndexOf(" (", StringComparison.Ordinal);
        return parenIndex > 0 && name.EndsWith(")", StringComparison.Ordinal) ? name[..parenIndex] : name;
    }
}
