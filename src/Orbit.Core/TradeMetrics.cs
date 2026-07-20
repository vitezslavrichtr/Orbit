namespace Orbit.Core;

/// <summary>Realized outcome of a completed buy→sell round trip.</summary>
public sealed class RealizedResult
{
    /// <summary>Sale price after the marketplace's sell fee.</summary>
    public required decimal NetProceeds { get; init; }
    public required decimal RealizedProfit { get; init; }
    public required decimal RoiPercent { get; init; }
    public required TimeSpan HoldTime { get; init; }
}

/// <summary>
/// Pure trade P&amp;L math for the portfolio: realized profit/ROI/hold time on a sold item, and
/// unrealized profit on a still-held one. No I/O, fully deterministic, fully unit-tested — the
/// sell-side counterpart to <see cref="ProfitCalculator"/>.
/// </summary>
public static class TradeMetrics
{
    public static RealizedResult Realized(
        decimal purchasePrice, decimal salePrice, decimal saleFeeRate, DateTime boughtAtUtc, DateTime soldAtUtc)
    {
        if (purchasePrice < 0) throw new ArgumentOutOfRangeException(nameof(purchasePrice));
        if (salePrice < 0) throw new ArgumentOutOfRangeException(nameof(salePrice));
        if (saleFeeRate is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(saleFeeRate));

        var netProceeds = NetProceedsOf(salePrice, saleFeeRate);
        var profit = netProceeds - purchasePrice;
        var roi = purchasePrice == 0
            ? 0m
            : Math.Round(profit / purchasePrice * 100m, 2, MidpointRounding.AwayFromZero);

        // Clock skew (a sale timestamped before the buy) shouldn't produce a negative hold time.
        var hold = soldAtUtc - boughtAtUtc;
        if (hold < TimeSpan.Zero) hold = TimeSpan.Zero;

        return new RealizedResult
        {
            NetProceeds = netProceeds,
            RealizedProfit = profit,
            RoiPercent = roi,
            HoldTime = hold,
        };
    }

    /// <summary>
    /// Paper profit on a holding if sold right now at <paramref name="currentValue"/> (its
    /// current reference price), net of the sell fee. Positive = up, negative = down.
    /// </summary>
    public static decimal Unrealized(decimal purchasePrice, decimal currentValue, decimal saleFeeRate)
    {
        if (purchasePrice < 0) throw new ArgumentOutOfRangeException(nameof(purchasePrice));
        if (currentValue < 0) throw new ArgumentOutOfRangeException(nameof(currentValue));
        if (saleFeeRate is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(saleFeeRate));

        return NetProceedsOf(currentValue, saleFeeRate) - purchasePrice;
    }

    private static decimal NetProceedsOf(decimal grossPrice, decimal feeRate) =>
        grossPrice - Math.Round(grossPrice * feeRate, 2, MidpointRounding.AwayFromZero);
}
