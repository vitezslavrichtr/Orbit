using Orbit.Core;

namespace Orbit.Marketplaces;

public sealed class AccountStatus
{
    public required bool Connected { get; init; }
    public decimal? BalanceAvailable { get; init; }
    public string? DisplayName { get; init; }
}

public sealed class PurchaseResult
{
    public required bool Success { get; init; }
    public string? MarketplaceOrderId { get; init; }
    public decimal? ActualPrice { get; init; }
}

/// <summary>A marketplace that supports both scanning listings and executing purchases.</summary>
public interface IMarketplaceClient
{
    Marketplace Marketplace { get; }

    /// <param name="filter">
    /// When supplied, criteria the marketplace can apply server-side (price/float bounds) are
    /// pushed into the query so rate-limited requests return mostly-relevant listings. The full
    /// filter is still applied client-side afterwards — this is purely an efficiency hint.
    /// </param>
    Task<MarketplaceResult<IReadOnlyList<Listing>>> GetActiveListingsAsync(FilterCriteria? filter = null, CancellationToken ct = default);

    /// <param name="credentialOverride">
    /// When supplied, used instead of the saved credential — lets the API Credentials page test
    /// a candidate key before it's saved. Null means "use whatever is currently saved."
    /// </param>
    Task<MarketplaceResult<AccountStatus>> GetAccountStatusAsync(string? credentialOverride = null, CancellationToken ct = default);

    /// <summary>
    /// Executes a real purchase via the marketplace's official API only. Callers (Orbit.Engine)
    /// are responsible for ensuring TradeMode == Live and every SafetyGuard check has passed
    /// before ever invoking this — this method performs no safety checks of its own.
    /// </summary>
    Task<MarketplaceResult<PurchaseResult>> BuyNowAsync(
        string listingId, decimal expectedTotalPrice, CancellationToken ct = default);
}
