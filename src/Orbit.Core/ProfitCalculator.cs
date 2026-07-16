namespace Orbit.Core;

/// <summary>Pure profit math. No I/O, fully deterministic, fully unit-tested.</summary>
public static class ProfitCalculator
{
    public static ProfitBreakdown Calculate(decimal purchasePrice, decimal estimatedSellPrice, decimal sellFeeRate)
    {
        if (purchasePrice < 0) throw new ArgumentOutOfRangeException(nameof(purchasePrice));
        if (estimatedSellPrice < 0) throw new ArgumentOutOfRangeException(nameof(estimatedSellPrice));
        if (sellFeeRate is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(sellFeeRate));

        var sellingFees = Math.Round(estimatedSellPrice * sellFeeRate, 2, MidpointRounding.AwayFromZero);
        var netProceeds = estimatedSellPrice - sellingFees;
        var profit = netProceeds - purchasePrice;
        var profitPercent = purchasePrice == 0
            ? 0m
            : Math.Round(profit / purchasePrice * 100m, 2, MidpointRounding.AwayFromZero);

        return new ProfitBreakdown
        {
            PurchasePrice = purchasePrice,
            EstimatedSellPrice = estimatedSellPrice,
            SellFeeRate = sellFeeRate,
            SellingFees = sellingFees,
            NetProceeds = netProceeds,
            Profit = profit,
            ProfitPercent = profitPercent,
        };
    }

    public static ProfitBreakdown Calculate(Listing listing, MarketReference reference, FeeSchedule feeSchedule)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(feeSchedule);

        var sellFeeRate = feeSchedule.GetSellFeeRate(listing.Marketplace);
        var estimatedSellPrice = reference.RecentSalePrice ?? reference.MedianPrice;
        return Calculate(listing.ListedPrice, estimatedSellPrice, sellFeeRate);
    }
}
