namespace Orbit.Core;

/// <summary>A single historical sale of an item, as reported by a marketplace's sales-history feed.</summary>
public sealed class RecentSale
{
    public required decimal Price { get; init; }
    public double? Float { get; init; }
    public required DateTimeOffset SoldAt { get; init; }
}
