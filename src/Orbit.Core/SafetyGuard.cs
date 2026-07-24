namespace Orbit.Core;

/// <summary>
/// Pure evaluation of every configured safety guardrail for a candidate purchase.
/// Takes pre-fetched state (already-purchased asset ids, today's spend) so it has
/// no I/O of its own and is fully unit-testable. Emergency stop is checked first
/// and short-circuits every other rule.
/// </summary>
public static class SafetyGuard
{
    public static SafetyCheckResult Evaluate(
        SafetySettings settings,
        Listing listing,
        ProfitBreakdown profit,
        MarketReference reference,
        IReadOnlySet<string> alreadyPurchasedOrPendingAssetIds,
        decimal spentToday)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(profit);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(alreadyPurchasedOrPendingAssetIds);

        if (settings.EmergencyStop)
            return SafetyCheckResult.Fail("Emergency stop is active.");

        var reasons = new List<string>();

        // Defense in depth: a non-positive listed price is never a real, buyable price — it can
        // only come from a malformed/edge marketplace response that slipped through parsing. Never
        // let it reach the buy path (where it would look like "free profit" to an absolute-profit
        // filter). Parsing should already reject these, but this guarantees it regardless.
        if (listing.ListedPrice <= 0)
            reasons.Add($"Listed price {listing.ListedPrice} is not a valid, positive price.");

        if (alreadyPurchasedOrPendingAssetIds.Contains(listing.AssetId))
            reasons.Add("Duplicate: this asset was already purchased or is pending.");

        if (profit.ProfitPercent < settings.MinProfitPercent)
            reasons.Add($"Profit {profit.ProfitPercent}% is below the minimum {settings.MinProfitPercent}%.");

        if (settings.MaxPurchasePrice is { } maxPrice && listing.ListedPrice > maxPrice)
            reasons.Add($"Price {listing.ListedPrice} exceeds max purchase price {maxPrice}.");

        if (settings.MaxDailySpend is { } maxDaily && spentToday + listing.ListedPrice > maxDaily)
            reasons.Add($"Purchase would exceed max daily spend {maxDaily} (already spent {spentToday}).");

        if (reference.SampleSize < settings.MinLiquidity)
            reasons.Add($"Liquidity {reference.SampleSize} is below the minimum {settings.MinLiquidity}.");

        if (reference.SampleSize < settings.MinHistoricalSales)
            reasons.Add($"Historical sales {reference.SampleSize} is below the minimum {settings.MinHistoricalSales}.");

        return reasons.Count == 0 ? SafetyCheckResult.Pass() : SafetyCheckResult.Fail(reasons.ToArray());
    }
}
