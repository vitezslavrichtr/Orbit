namespace Orbit.Core;

/// <summary>Full profit computation for a potential purchase, fees included.</summary>
public sealed class ProfitBreakdown
{
    public required decimal PurchasePrice { get; init; }
    public required decimal EstimatedSellPrice { get; init; }
    public required decimal SellFeeRate { get; init; }
    public required decimal SellingFees { get; init; }
    public required decimal NetProceeds { get; init; }
    public required decimal Profit { get; init; }
    public required decimal ProfitPercent { get; init; }
}
