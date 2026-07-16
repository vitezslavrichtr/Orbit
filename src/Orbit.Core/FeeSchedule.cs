namespace Orbit.Core;

/// <summary>
/// User-configurable selling fee rates per marketplace. Defaults are best-effort
/// approximations of publicly documented rates at the time of writing and MUST be
/// verified/adjusted by the user, since marketplaces change fees without notice.
/// </summary>
public sealed class FeeSchedule
{
    private readonly Dictionary<Marketplace, decimal> _sellFeeRates;

    public FeeSchedule(Dictionary<Marketplace, decimal>? overrides = null)
    {
        _sellFeeRates = new Dictionary<Marketplace, decimal>
        {
            [Marketplace.CSFloat] = 0.02m,
            [Marketplace.Waxpeer] = 0.05m,
            [Marketplace.Skinport] = 0.12m,
            // CsMarketApi is a price-data aggregator, not a marketplace you sell through — no fee.
        };

        if (overrides is null) return;
        foreach (var (marketplace, rate) in overrides)
        {
            _sellFeeRates[marketplace] = rate;
        }
    }

    public decimal GetSellFeeRate(Marketplace marketplace) =>
        _sellFeeRates.TryGetValue(marketplace, out var rate) ? rate : 0m;

    public void SetSellFeeRate(Marketplace marketplace, decimal rate) =>
        _sellFeeRates[marketplace] = rate;
}
