namespace Orbit.Core;

/// <summary>
/// User-configurable filter applied to scanned+priced listings. Defaults favor observable
/// Simulation-mode testing ($1-$100 items, ≥5% profit, CSFloat) — real defaults, not just a UI
/// display trick, so the feed is actually filtered from the moment the app starts, with or
/// without the user visiting the Filters tab and pressing Save.
/// </summary>
public sealed class FilterCriteria
{
    public decimal? MinPrice { get; init; } = 1m;
    public decimal? MaxPrice { get; init; } = 100m;
    public decimal? MinProfit { get; init; }
    public decimal? MinProfitPercent { get; init; } = 5m;
    public IReadOnlyCollection<Marketplace>? Marketplaces { get; init; } = [Marketplace.CSFloat];
    public string? SkinNameContains { get; init; }
    public IReadOnlyCollection<SkinWear>? Wears { get; init; }
    public double? MinFloat { get; init; }
    public double? MaxFloat { get; init; }
    public int? MinLiquidity { get; init; }
}

public static class FilterEngine
{
    /// <summary>
    /// Evaluates a scanned listing + its priced result against the filter.
    /// Liquidity is approximated by the reference's recent-sales sample size.
    /// </summary>
    public static bool Matches(Listing listing, MarketReference reference, ProfitBreakdown profit, FilterCriteria filter)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(profit);
        ArgumentNullException.ThrowIfNull(filter);

        if (filter.MinPrice is { } minPrice && listing.ListedPrice < minPrice) return false;
        if (filter.MaxPrice is { } maxPrice && listing.ListedPrice > maxPrice) return false;
        if (filter.MinProfit is { } minProfit && profit.Profit < minProfit) return false;
        if (filter.MinProfitPercent is { } minProfitPercent && profit.ProfitPercent < minProfitPercent) return false;
        if (filter.Marketplaces is { Count: > 0 } marketplaces && !marketplaces.Contains(listing.Marketplace)) return false;
        if (!string.IsNullOrWhiteSpace(filter.SkinNameContains) &&
            !listing.SkinName.Contains(filter.SkinNameContains, StringComparison.OrdinalIgnoreCase)) return false;
        if (filter.Wears is { Count: > 0 } wears && !wears.Contains(listing.Wear)) return false;
        if (filter.MinFloat is { } minFloat && listing.Float is { } f1 && f1 < minFloat) return false;
        if (filter.MaxFloat is { } maxFloat && listing.Float is { } f2 && f2 > maxFloat) return false;
        if (filter.MinLiquidity is { } minLiquidity && reference.SampleSize < minLiquidity) return false;

        return true;
    }
}
