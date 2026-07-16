namespace Orbit.Core;

/// <summary>Aggregated reference pricing for a skin, sourced from PriceEmpire.</summary>
public sealed class MarketReference
{
    public required string SkinName { get; init; }
    public required SkinWear Wear { get; init; }
    public required decimal MedianPrice { get; init; }
    public decimal? RecentSalePrice { get; init; }
    public required int SampleSize { get; init; }
    public required IReadOnlyList<string> Sources { get; init; }
    public required DateTimeOffset LastUpdated { get; init; }

    /// <summary>Whether enough historical sales exist to trust this reference as liquid.</summary>
    public bool MeetsMinimumSampleSize(int minHistoricalSales) => SampleSize >= minHistoricalSales;
}
