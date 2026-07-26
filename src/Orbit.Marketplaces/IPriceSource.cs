using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>Read-only reference pricing source (PriceEmpire). Never used to execute trades.</summary>
public interface IPriceSource
{
    Marketplace Marketplace { get; }

    /// <param name="credentialOverride">
    /// When supplied, used instead of the saved credential — lets the API Credentials page test
    /// a candidate key before it's saved. Null means "use whatever is currently saved."
    /// </param>
    Task<MarketplaceResult<MarketReference>> GetReferencePriceAsync(
        string skinName, SkinWear wear, bool statTrak, bool souvenir = false, string? credentialOverride = null, CancellationToken ct = default);
}
