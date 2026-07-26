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
    Failed,
    // Appended last (stored as an int in PurchaseEntity.Status, so existing rows keep meaning):
    // a purchase that has been atomically claimed for a real buy but whose outcome isn't known
    // yet. Guards against double-spend — a row in this state is NOT re-approvable. If the process
    // dies mid-buy it stays Executing and is surfaced at startup for manual reconciliation rather
    // than silently re-bought.
    Executing,
    // A previously-filled holding the user has recorded as sold. Carries SalePrice / SaleFeeRate /
    // SoldAtUtc so realized profit, ROI and hold time can be computed from the row alone.
    Sold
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
    PurchaseApprovalBlocked,
    WatchlistAlert,
    NotificationDeliveryFailed,
    DiscordInteraction,
    ScanStopped
}
