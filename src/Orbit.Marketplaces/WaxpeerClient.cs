using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>
/// Waxpeer pricing + account test via the official REST API (docs.waxpeer.com,
/// github.com/skylight-ity/waxpeer). Auth is a single API key appended as a query string
/// parameter (`?api={key}`) on every request — no header, no signing. Never used for buying —
/// this app only buys via CSFloat.
/// </summary>
public sealed class WaxpeerClient(HttpClient httpClient, Func<string?> credentialProvider, ILogger<WaxpeerClient> logger)
    : IPriceSource, IAccountTestable
{
    public Marketplace Marketplace => Marketplace.Waxpeer;

    public async Task<MarketplaceResult<MarketReference>> GetReferencePriceAsync(
        string skinName, SkinWear wear, bool statTrak, bool souvenir = false, string? credentialOverride = null, CancellationToken ct = default)
    {
        var apiKey = credentialOverride ?? credentialProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
            {
                Marketplace = Marketplace.Waxpeer,
                Capability = "GetReferencePrice",
                Reason = "No Waxpeer API key configured. Add one on the API page (the plug icon in the left rail).",
            });
        }

        var marketHashName = MarketHashName.Build(skinName, wear, statTrak, souvenir);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"v1/prices?api={Uri.EscapeDataString(apiKey)}&game=csgo&search={Uri.EscapeDataString(marketHashName)}&single=1&minified=0");
            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Waxpeer,
                    Capability = "GetReferencePrice",
                    Reason = "Waxpeer rejected the API key. Verify it in Settings.",
                });
            }
            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<MarketReference>.Error($"Waxpeer returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var reference = ParseItem(doc.RootElement, marketHashName, skinName, wear);
            if (reference is null)
            {
                return new MarketplaceResult<MarketReference>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Waxpeer,
                    Capability = "GetReferencePrice",
                    Reason = "Waxpeer had no listing for this item.",
                });
            }

            return new MarketplaceResult<MarketReference>.Success(reference);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Waxpeer price lookup failed for {SkinName} ({Wear})", skinName, wear);
            return new MarketplaceResult<MarketReference>.Error("Failed to reach Waxpeer.", ex);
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
            using var request = new HttpRequestMessage(HttpMethod.Get, $"v1/user?api={Uri.EscapeDataString(apiKey)}");
            using var response = await httpClient.SendAsync(request, ct);

            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return new MarketplaceResult<AccountStatus>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Waxpeer,
                    Capability = "GetAccountStatus",
                    Reason = "Waxpeer rejected the API key. Verify it in Settings.",
                });
            }
            if (!response.IsSuccessStatusCode)
            {
                return new MarketplaceResult<AccountStatus>.Error($"Waxpeer returned {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            var success = root.TryGetProperty("success", out var successEl) && successEl.ValueKind == JsonValueKind.True;
            if (!success)
            {
                return new MarketplaceResult<AccountStatus>.LimitationResult(new MarketplaceLimitation
                {
                    Marketplace = Marketplace.Waxpeer,
                    Capability = "GetAccountStatus",
                    Reason = "Waxpeer rejected the API key. Verify it in Settings.",
                });
            }

            // Waxpeer denominates money in 1/1000 of a dollar, NOT cents (its API examples show
            // amounts like 15000 = $15.00 and 798500 = $798.50 — divide by 1000). Dividing by 100
            // overstated the balance 10x.
            decimal? balance = null;
            string? name = null;
            if (root.TryGetProperty("user", out var userEl))
            {
                if (userEl.TryGetProperty("wallet", out var walletEl) && walletEl.TryGetDecimal(out var w)) balance = w / 1000m;
                if (userEl.TryGetProperty("name", out var nameEl)) name = nameEl.GetString();
            }

            return new MarketplaceResult<AccountStatus>.Success(new AccountStatus
            {
                Connected = true,
                BalanceAvailable = balance,
                DisplayName = name,
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Waxpeer account status check failed");
            return new MarketplaceResult<AccountStatus>.Error("Failed to reach Waxpeer.", ex);
        }
    }

    private static MarketReference? ParseItem(JsonElement root, string marketHashName, string skinName, SkinWear wear)
    {
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;

        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("name", out var nameEl) ||
                !string.Equals(nameEl.GetString(), marketHashName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Waxpeer denominates prices in 1/1000 of a dollar, NOT cents (API examples: 15000 =
            // $15.00, 798500 = $798.50). Dividing by 100 overstated every Waxpeer price 10x, and
            // since this feeds the averaged market median that can drive a Live+AutoBuy decision, an
            // inflated price fabricates profit on genuinely unprofitable listings. Divide by 1000.
            decimal? min = item.TryGetProperty("min", out var minEl) && minEl.TryGetDecimal(out var m) ? m / 1000m : null;
            int count = item.TryGetProperty("count", out var countEl) && countEl.TryGetInt32(out var c) ? c : 0;

            if (min is null) continue;

            return new MarketReference
            {
                SkinName = skinName,
                Wear = wear,
                MedianPrice = min.Value,
                RecentSalePrice = min,
                SampleSize = count,
                Sources = ["Waxpeer"],
                LastUpdated = DateTimeOffset.UtcNow,
            };
        }

        return null;
    }
}
