namespace Orbit.Core;

/// <summary>An active marketplace listing observed during a scan.</summary>
public sealed class Listing
{
    public required string Id { get; init; }
    public required Marketplace Marketplace { get; init; }
    public required string AssetId { get; init; }
    public required string SkinName { get; init; }
    public required SkinWear Wear { get; init; }
    public double? Float { get; init; }
    public bool StatTrak { get; init; }
    public bool Souvenir { get; init; }
    public IReadOnlyList<string> Stickers { get; init; } = [];
    public required decimal ListedPrice { get; init; }
    public required string Currency { get; init; }
    public required DateTimeOffset SeenAt { get; init; }
    public string? InspectUrl { get; init; }

    /// <summary>Full thumbnail image URL (Steam CDN), if the marketplace provided one.</summary>
    public string? IconUrl { get; init; }

    /// <summary>The item's pattern/paint seed, when the marketplace exposes it. Only meaningful
    /// for a handful of skins (case hardened blue gems, fade %, doppler phases) — null otherwise.</summary>
    public int? PaintSeed { get; init; }

    /// <summary>
    /// Reference pricing the marketplace itself embedded in the listing response
    /// (e.g. CSFloat's predicted/base price). Used as a fallback when no dedicated
    /// price source (PriceEmpire) is configured or reachable.
    /// </summary>
    public MarketReference? EmbeddedReference { get; init; }
}
