namespace Orbit.Core;

/// <summary>Alert thresholds for one watched skin. Any null threshold is "don't care".</summary>
public sealed record WatchAlertCriteria(
    string SkinNameContains,
    decimal? MaxPrice,
    double? MaxFloat,
    decimal? MinProfitPercent);

/// <summary>
/// Pure matching of a scanned listing against a watchlist entry's thresholds. A listing matches
/// when its name contains the watched text AND every specified threshold is satisfied (price at
/// or below MaxPrice, float at or below MaxFloat, profit at or above MinProfitPercent). Thresholds
/// left null are ignored. A float threshold never matches a listing with no float.
/// </summary>
public static class WatchlistMatcher
{
    public static bool Matches(
        WatchAlertCriteria criteria, string skinName, decimal price, double? floatValue, decimal profitPercent)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        if (!string.IsNullOrWhiteSpace(criteria.SkinNameContains) &&
            (skinName is null || !skinName.Contains(criteria.SkinNameContains, StringComparison.OrdinalIgnoreCase)))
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
