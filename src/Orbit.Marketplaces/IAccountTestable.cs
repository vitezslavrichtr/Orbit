using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>Implemented by marketplace clients that support a lightweight authenticated
/// connection check (used by the API Credentials page's "Test" button), independent of
/// whether the marketplace is also used for pricing or trading.</summary>
public interface IAccountTestable
{
    Marketplace Marketplace { get; }

    /// <param name="credentialOverride">
    /// When supplied, used instead of the saved credential — lets the API Credentials page test
    /// a candidate key before it's saved. Null means "use whatever is currently saved."
    /// </param>
    Task<MarketplaceResult<AccountStatus>> GetAccountStatusAsync(string? credentialOverride = null, CancellationToken ct = default);
}
