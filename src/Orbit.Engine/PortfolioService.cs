using Orbit.Core;
using Orbit.Data;
using Orbit.Marketplaces;

namespace Orbit.Engine;

/// <summary>A current holding priced against the market right now (null value = couldn't price it).</summary>
public sealed record HoldingValuation(
    PurchaseEntity Holding,
    decimal? CurrentValue,
    decimal? UnrealizedProfit,
    decimal? UnrealizedRoiPercent);

/// <summary>Aggregate portfolio metrics for one trade mode.</summary>
public sealed record PortfolioSummary(
    int HoldingsCount,
    decimal CapitalDeployed,
    decimal CurrentInventoryValue,
    decimal UnrealizedProfit,
    int PricedHoldings,
    int SoldCount,
    decimal TotalInvested,
    decimal TotalReturned,
    decimal RealizedProfit,
    decimal RealizedRoiPercent,
    int Wins,
    int Losses,
    decimal WinRatePercent,
    TimeSpan? AverageHoldTime,
    decimal TotalProfit);

public sealed record PortfolioView(
    PortfolioSummary Summary,
    IReadOnlyList<HoldingValuation> Holdings,
    IReadOnlyList<PurchaseEntity> Sold);

/// <summary>
/// Builds the portfolio picture — realized P&amp;L from recorded sales, and unrealized P&amp;L by
/// float-matching each current holding against recent sales (the same estimator the scanner uses).
/// Deliberately independent of <see cref="ScanEngine"/>: valuing the portfolio must never perturb
/// the money-critical scan/buy pricing path, and only reads data, never trades.
/// </summary>
public sealed class PortfolioService(
    PurchaseRepository purchaseRepository,
    ISalesHistorySource salesHistorySource,
    AppSettingsService settingsService)
{
    public async Task<PortfolioView> BuildAsync(TradeMode tradeMode, CancellationToken ct = default)
    {
        var holdings = await purchaseRepository.GetHoldingsAsync(tradeMode, ct);
        var sold = await purchaseRepository.GetSoldAsync(tradeMode, ct);
        var fees = settingsService.FeeSchedule;
        var window = TimeSpan.FromDays(settingsService.ScanSettings.SalesHistoryWindowDays);
        var now = DateTimeOffset.UtcNow;

        // --- Realized side ---
        decimal totalInvested = 0m, totalReturned = 0m, realizedProfit = 0m;
        int wins = 0, losses = 0;
        var holdTicks = new List<double>();
        foreach (var s in sold)
        {
            var r = TradeMetrics.Realized(
                s.PurchasePrice, s.SalePrice ?? 0m, s.SaleFeeRate ?? 0m,
                s.CompletedAtUtc ?? s.CreatedAtUtc, s.SoldAtUtc ?? s.CreatedAtUtc);
            totalInvested += s.PurchasePrice;
            totalReturned += r.NetProceeds;
            realizedProfit += r.RealizedProfit;
            if (r.RealizedProfit > 0) wins++;
            else if (r.RealizedProfit < 0) losses++;
            holdTicks.Add(r.HoldTime.TotalSeconds);
        }
        var decided = wins + losses;
        var winRate = decided == 0 ? 0m : Math.Round((decimal)wins / decided * 100m, 1, MidpointRounding.AwayFromZero);
        var realizedRoi = totalInvested == 0m ? 0m : Math.Round(realizedProfit / totalInvested * 100m, 2, MidpointRounding.AwayFromZero);
        TimeSpan? avgHold = holdTicks.Count == 0 ? null : TimeSpan.FromSeconds(holdTicks.Average());

        // --- Unrealized side: value each holding via float-matched recent sales ---
        decimal capitalDeployed = 0m, inventoryValue = 0m, unrealized = 0m;
        var pricedHoldings = 0;
        var salesCache = new Dictionary<string, IReadOnlyList<RecentSale>>(StringComparer.OrdinalIgnoreCase);
        var valuations = new List<HoldingValuation>(holdings.Count);

        foreach (var h in holdings)
        {
            capitalDeployed += h.PurchasePrice;

            var marketHashName = MarketHashName.Build(h.SkinName, h.Wear, h.StatTrak, h.Souvenir);
            var sales = await GetSalesAsync(salesCache, marketHashName, ct);
            var estimate = SalesPriceEstimator.Estimate(h.Float, sales, now, window);

            if (estimate.Price is not { } gross)
            {
                valuations.Add(new HoldingValuation(h, null, null, null));
                continue;
            }

            var feeRate = fees.GetSellFeeRate(h.Marketplace);
            var unrealizedProfit = TradeMetrics.Unrealized(h.PurchasePrice, gross, feeRate);
            var net = gross - Math.Round(gross * feeRate, 2, MidpointRounding.AwayFromZero);
            var roi = h.PurchasePrice == 0m ? 0m : Math.Round(unrealizedProfit / h.PurchasePrice * 100m, 2, MidpointRounding.AwayFromZero);

            inventoryValue += net;
            unrealized += unrealizedProfit;
            pricedHoldings++;
            valuations.Add(new HoldingValuation(h, gross, unrealizedProfit, roi));
        }

        var summary = new PortfolioSummary(
            HoldingsCount: holdings.Count,
            CapitalDeployed: capitalDeployed,
            CurrentInventoryValue: inventoryValue,
            UnrealizedProfit: unrealized,
            PricedHoldings: pricedHoldings,
            SoldCount: sold.Count,
            TotalInvested: totalInvested,
            TotalReturned: totalReturned,
            RealizedProfit: realizedProfit,
            RealizedRoiPercent: realizedRoi,
            Wins: wins,
            Losses: losses,
            WinRatePercent: winRate,
            AverageHoldTime: avgHold,
            TotalProfit: realizedProfit + unrealized);

        return new PortfolioView(summary, valuations, sold);
    }

    private async Task<IReadOnlyList<RecentSale>> GetSalesAsync(
        Dictionary<string, IReadOnlyList<RecentSale>> cache, string marketHashName, CancellationToken ct)
    {
        if (cache.TryGetValue(marketHashName, out var cached)) return cached;

        var result = await salesHistorySource.GetRecentSalesAsync(marketHashName, ct);
        var sales = result is MarketplaceResult<IReadOnlyList<RecentSale>>.Success success ? success.Value : [];
        cache[marketHashName] = sales;
        return sales;
    }
}
