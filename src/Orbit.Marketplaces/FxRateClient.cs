using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>
/// Fetches USD -> display-currency rates. Two public, key-free sources, because no single free one
/// covers both sides:
///   - fiat (EUR/GBP/CZK/CHF) from open.er-api.com, which returns USD-based rates directly;
///   - crypto (BTC/ETH/SOL/USDT) from CoinGecko, which returns USD PER COIN and so has to be
///     inverted into coins-per-USD.
///
/// Both are best-effort: a partial result is still useful (fiat works even if CoinGecko is down),
/// and a total failure returns null so the caller keeps the last known rates or falls back to USD
/// display. This never throws at the caller.
/// </summary>
public sealed class FxRateClient(HttpClient httpClient, ILogger<FxRateClient> logger)
{
    private static readonly string[] FiatCodes = ["EUR", "GBP", "CZK", "CHF"];

    // CoinGecko id -> the currency code Orbit displays.
    private static readonly (string Id, string Code)[] CryptoIds =
    [
        ("bitcoin", "BTC"),
        ("ethereum", "ETH"),
        ("solana", "SOL"),
        ("tether", "USDT"),
    ];

    public async Task<FxRates?> GetRatesAsync(CancellationToken ct = default)
    {
        var rates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        foreach (var (fetch, label) in new (Func<Dictionary<string, decimal>, CancellationToken, Task>, string)[]
                 {
                     (AddFiatRatesAsync, "fiat"),
                     (AddCryptoRatesAsync, "crypto"),
                 })
        {
            try
            {
                await fetch(rates, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One source failing must not lose the other's rates.
                logger.LogWarning(ex, "Could not refresh {Kind} exchange rates", label);
            }
        }

        return rates.Count == 0 ? null : new FxRates(rates, DateTimeOffset.UtcNow);
    }

    private async Task AddFiatRatesAsync(Dictionary<string, decimal> rates, CancellationToken ct)
    {
        using var response = await httpClient.GetAsync("https://open.er-api.com/v6/latest/USD", ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Fiat rate lookup returned {Status}", (int)response.StatusCode);
            return;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (!json.RootElement.TryGetProperty("rates", out var ratesElement)) return;

        foreach (var code in FiatCodes)
        {
            if (ratesElement.TryGetProperty(code, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetDecimal(out var rate) && rate > 0m)
            {
                rates[code] = rate;
            }
        }
    }

    private async Task AddCryptoRatesAsync(Dictionary<string, decimal> rates, CancellationToken ct)
    {
        var ids = string.Join(",", CryptoIds.Select(c => c.Id));
        using var response = await httpClient.GetAsync(
            $"https://api.coingecko.com/api/v3/simple/price?ids={ids}&vs_currencies=usd", ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Crypto rate lookup returned {Status}", (int)response.StatusCode);
            return;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        foreach (var (id, code) in CryptoIds)
        {
            if (json.RootElement.TryGetProperty(id, out var coin) &&
                coin.TryGetProperty("usd", out var usd) &&
                usd.ValueKind == JsonValueKind.Number &&
                usd.TryGetDecimal(out var usdPerCoin) && usdPerCoin > 0m)
            {
                // The API gives USD per coin; Orbit needs coins per USD.
                rates[code] = 1m / usdPerCoin;
            }
        }
    }
}
