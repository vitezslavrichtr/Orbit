using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>
/// Read-only per-sale sales history (price + float + timestamp), used to price a listing
/// against comparable recent sales rather than a single aggregate number. Narrower than
/// <see cref="IPriceSource"/> because only CSFloat exposes anything like this today.
/// </summary>
public interface ISalesHistorySource
{
    Marketplace Marketplace { get; }

    Task<MarketplaceResult<IReadOnlyList<RecentSale>>> GetRecentSalesAsync(
        string marketHashName, CancellationToken ct = default);
}
