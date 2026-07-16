namespace Orbit.Core;

/// <summary>
/// All guardrails that gate a real or simulated purchase. Defaults favor observable
/// Simulation-mode testing (10% profit target, $50/item, $200/day caps) — safe because
/// Simulation + Confirmation is the default and Live requires a typed confirmation.
/// </summary>
public sealed class SafetySettings
{
    public TradeMode TradeMode { get; init; } = TradeMode.Simulation;
    public PurchaseMode PurchaseMode { get; init; } = PurchaseMode.Confirmation;
    public bool EmergencyStop { get; init; }

    public decimal MinProfitPercent { get; init; } = 10m;
    public decimal? MaxPurchasePrice { get; init; } = 50m;
    public decimal? MaxDailySpend { get; init; } = 200m;
    public int MinLiquidity { get; init; } = 1;
    public int MinHistoricalSales { get; init; } = 1;
}
