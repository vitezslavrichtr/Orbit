namespace Orbit.Core;

/// <summary>
/// Alert thresholds for one watched skin. Any null threshold is "don't care".
///
/// <paramref name="SkinName"/> is an EXACT skin name in the same "Weapon | Pattern" form as
/// <c>Listing.SkinName</c> and the skin catalog (deliberately NOT a market_hash_name — that carries
/// a wear suffix like "(Field-Tested)" and would never equal a listing's SkinName). An empty value
/// still means "any skin", which is what makes a pure-threshold watch ("anything under $5 at 30%
/// profit") possible.
/// </summary>
public sealed record WatchAlertCriteria(
    string SkinName,
    decimal? MaxPrice,
    double? MaxFloat,
    decimal? MinProfitPercent);

/// <summary>
/// Pure matching of a scanned listing against a watchlist entry's thresholds. A listing matches
/// when its name is the watched skin AND every specified threshold is satisfied (price at or below
/// MaxPrice, float at or below MaxFloat, profit at or above MinProfitPercent). Thresholds left null
/// are ignored. A float threshold never matches a listing with no float.
///
/// The name test is EXACT (case-insensitive), not a substring test. It used to be
/// <c>Contains</c>, which made a watch for "AK-47" fire on every AK-47 skin in the game — the
/// ambiguity the catalog-backed picker exists to remove. An empty watched name is still the
/// explicit "any skin" case.
/// </summary>
public static class WatchlistMatcher
{
    public static bool Matches(
        WatchAlertCriteria criteria, string skinName, decimal price, double? floatValue, decimal profitPercent)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        if (!string.IsNullOrWhiteSpace(criteria.SkinName) &&
            !string.Equals(skinName, criteria.SkinName.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        if (criteria.MaxPrice is { } maxPrice && price > maxPrice) return false;

        if (criteria.MaxFloat is { } maxFloat)
        {
            if (floatValue is not { } f || f > maxFloat) return false;
        }

        if (criteria.MinProfitPercent is { } minProfit && profitPercent < minProfit) return false;

        return true;
    }
}
