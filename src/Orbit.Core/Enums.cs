namespace Orbit.Core;

public enum Marketplace
{
    CSFloat,
    PriceEmpire,
    Waxpeer,
    Skinport,
    CsMarketApi
}

public enum SkinWear
{
    FactoryNew,
    MinimalWear,
    FieldTested,
    WellWorn,
    BattleScarred,
    NoWear
}

public enum TradeMode
{
    Simulation,
    Live
}

public enum PurchaseMode
{
    Confirmation,
    AutoBuy
}

public enum PurchaseStatus
{
    SimulatedFilled,
    PendingConfirmation,
    Filled,
    Rejected,
    Failed
}

public enum ActivityEventType
{
    ScanStarted,
    ScanCompleted,
    ScanError,
    ListingEvaluated,
    PurchasePending,
    PurchaseExecuted,
    PurchaseRejected,
    PurchaseFailed,
    EmergencyStopTriggered,
    MarketplaceLimitationEncountered,
    SettingsChanged,
    // Appended last: ActivityLog rows store this enum as an int, so existing DB rows keep
    // their meaning only if new values never reorder the ones above.
    PurchaseApprovalBlocked
}
