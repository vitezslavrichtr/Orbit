using System.Globalization;

namespace Orbit.Core;

/// <summary>
/// A snapshot of USD -> display-currency rates, plus the conversion and formatting rules that go
/// with them. Pure and fully unit-tested; fetching lives in the marketplaces layer.
///
/// EVERY marketplace Orbit reads (CSFloat, Skinport, Waxpeer, …) quotes in USD, so USD is the
/// canonical currency for all stored money — purchase prices, sale prices, safety caps. Display
/// currency is a presentation concern applied at the last moment.
///
/// Honesty rule: if a rate is missing, <see cref="TryConvertFromUsd"/> FAILS rather than falling
/// back to 1.0. Silently rendering a USD number under a EUR symbol is precisely the defect this
/// type exists to remove, so callers must handle the miss (they show USD instead).
/// </summary>
public sealed record FxRates(IReadOnlyDictionary<string, decimal> UsdTo, DateTimeOffset FetchedAtUtc)
{
    public static readonly FxRates None = new(new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase), DateTimeOffset.MinValue);

    /// <summary>Rates older than this are still usable but must be disclosed as stale.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromHours(6);

    public bool HasAny => UsdTo.Count > 0;

    public bool IsStale(DateTimeOffset now) => now - FetchedAtUtc > FreshFor;

    /// <summary>
    /// Converts a USD amount into <paramref name="currency"/>. USD is the identity case and always
    /// succeeds, so a user who never changes currency needs no network at all.
    /// </summary>
    public bool TryConvertFromUsd(decimal usdAmount, string currency, out decimal converted)
    {
        if (IsUsd(currency))
        {
            converted = usdAmount;
            return true;
        }

        if (UsdTo.TryGetValue(currency, out var rate) && rate > 0m)
        {
            converted = usdAmount * rate;
            return true;
        }

        converted = usdAmount;
        return false;
    }

    /// <summary>
    /// The inverse of <see cref="TryConvertFromUsd"/> — turns an amount the USER TYPED in the
    /// display currency back into USD for storage. Every persisted amount is USD, so a sale price
    /// entered while displaying EUR must come back through here or the ledger records the wrong
    /// number.
    /// </summary>
    public bool TryConvertToUsd(decimal displayAmount, string currency, out decimal usd)
    {
        if (IsUsd(currency))
        {
            usd = displayAmount;
            return true;
        }

        if (UsdTo.TryGetValue(currency, out var rate) && rate > 0m)
        {
            usd = displayAmount / rate;
            return true;
        }

        usd = displayAmount;
        return false;
    }

    public static bool IsUsd(string? currency) =>
        string.IsNullOrWhiteSpace(currency) || currency.Equals("USD", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Decimal places to render for a currency. Crypto needs far more than fiat: at ~$60k/BTC a $24
    /// item is 0.0004 BTC, which under fiat's "0.00" would render as a meaningless "0.00".
    /// </summary>
    public static int DecimalsFor(string currency) => currency.ToUpperInvariant() switch
    {
        "BTC" => 8,
        "ETH" => 6,
        "SOL" => 4,
        _ => 2, // USD, EUR, GBP, CZK, CHF, USDT
    };

    /// <summary>
    /// Formats an already-converted amount with its symbol. Symbols that are alphabetic codes
    /// ("CHF ", "Kč ") carry their own trailing space from the shared symbol table, so this only
    /// concatenates. A sign is placed before the symbol ("-$4.20"), never inside it.
    /// </summary>
    public static string Format(decimal amount, string currency, string symbol, bool signed = false)
    {
        var sign = amount < 0m ? "-" : signed ? "+" : "";
        var pattern = "0." + new string('0', DecimalsFor(currency));
        return $"{sign}{symbol}{Math.Abs(amount).ToString(pattern, CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// Suffix form ("24.13€", "24.13 Kč") used by the Dashboard tiles, whose reference design puts
    /// the symbol after the number. A separating space is added only for alphabetic codes, so "€"
    /// stays tight but "Kč"/"CHF"/"USDT" stay readable.
    /// </summary>
    public static string FormatSuffix(decimal amount, string currency, string symbol, bool signed = false)
    {
        var sign = amount < 0m ? "-" : signed ? "+" : "";
        var pattern = "0." + new string('0', DecimalsFor(currency));
        var trimmed = symbol.Trim();
        var separator = trimmed.Length == 0 || char.IsLetter(trimmed[0]) ? " " : "";
        var unit = trimmed.Length == 0 ? currency.ToUpperInvariant() : trimmed;
        return $"{sign}{Math.Abs(amount).ToString(pattern, CultureInfo.InvariantCulture)}{separator}{unit}";
    }
}
