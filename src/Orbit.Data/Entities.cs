using Orbit.Core;

namespace Orbit.Data;

// NOTE: timestamps use DateTime (UTC) rather than DateTimeOffset because the SQLite
// EF Core provider cannot translate ORDER BY / comparisons over DateTimeOffset columns.

public sealed class ScanSnapshotEntity
{
    public int Id { get; set; }
    public Marketplace Marketplace { get; set; }
    public string AssetId { get; set; } = "";
    public string SkinName { get; set; } = "";
    public SkinWear Wear { get; set; }
    public double? Float { get; set; }
    public bool StatTrak { get; set; }
    public bool Souvenir { get; set; }
    public decimal ListedPrice { get; set; }
    public string Currency { get; set; } = "USD";
    public decimal EstimatedSellPrice { get; set; }
    public decimal SellingFees { get; set; }
    public decimal Profit { get; set; }
    public decimal ProfitPercent { get; set; }
    public int LiquiditySampleSize { get; set; }
    public DateTime ScanTimeUtc { get; set; }
}

public sealed class PriceHistoryEntity
{
    public int Id { get; set; }
    public string SkinName { get; set; } = "";
    public SkinWear Wear { get; set; }
    public decimal MedianPrice { get; set; }
    public decimal? RecentSalePrice { get; set; }
    public int SampleSize { get; set; }
    public string SourcesCsv { get; set; } = "";
    public DateTime LastUpdatedUtc { get; set; }
}

public sealed class PurchaseEntity
{
    public int Id { get; set; }
    public string AssetId { get; set; } = "";
    /// <summary>The marketplace's own listing id (e.g. CSFloat listing id), needed to execute a
    /// deferred Live+Confirmation purchase without re-fetching the original scan result.</summary>
    public string ListingId { get; set; } = "";
    public Marketplace Marketplace { get; set; }
    public string SkinName { get; set; } = "";
    // Item attributes captured at purchase time so the portfolio can rebuild the market_hash_name
    // and float-match the holding against current sales for an accurate unrealized valuation.
    public SkinWear Wear { get; set; }
    public double? Float { get; set; }
    public bool StatTrak { get; set; }
    public bool Souvenir { get; set; }
    public decimal PurchasePrice { get; set; }
    public decimal EstimatedSellPrice { get; set; }
    public decimal ExpectedProfit { get; set; }
    public decimal ExpectedProfitPercent { get; set; }
    public TradeMode TradeMode { get; set; }
    public PurchaseStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    // Sell-side tracking (set when Status becomes Sold). The app doesn't sell for you, so these
    // are recorded manually when you flip the item elsewhere. SalePrice is the gross sale price;
    // SaleFeeRate is the marketplace's sell-fee rate captured at sale time, so net proceeds and
    // realized profit stay reproducible from the row even if the fee schedule changes later.
    public decimal? SalePrice { get; set; }
    public decimal? SaleFeeRate { get; set; }
    public DateTime? SoldAtUtc { get; set; }

    // Captured at purchase time, same reasoning as Wear/Float/StatTrak/Souvenir above — these
    // exist purely so a Discord notification built later from just this row (no live Listing in
    // hand) can still show a thumbnail/pattern/stickers/inspect link when the marketplace had them.
    public string? IconUrl { get; set; }
    public string? InspectUrl { get; set; }
    public int? PaintSeed { get; set; }
    public string? StickersCsv { get; set; }
}

/// <summary>One completed scan cycle — the structured record behind the Statistics page's
/// "total scans", "opportunities found" and "average scan time" (the text Activity Log can't
/// answer those queries).</summary>
public sealed class ScanRunEntity
{
    public int Id { get; set; }
    public DateTime ScanTimeUtc { get; set; }
    public int ListingsScanned { get; set; }
    public int Matched { get; set; }
    public int Purchased { get; set; }
    public int DurationMs { get; set; }
}

public sealed class ActivityLogEntity
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; }
    public ActivityEventType EventType { get; set; }
    public string Message { get; set; } = "";
}

public sealed class BlacklistEntity
{
    public int Id { get; set; }
    public string SkinNameOrAssetId { get; set; } = "";
    public string? Reason { get; set; }
    public DateTime AddedAtUtc { get; set; }
}

public sealed class SettingEntity
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>A watched skin with optional alert thresholds. The scan loop raises an alert when a
/// listing matches (see Orbit.Core WatchlistMatcher); LastAlertedAtUtc throttles repeat alerts.</summary>
public sealed class WatchlistEntity
{
    public int Id { get; set; }
    /// <summary>Exact skin name in the same "Weapon | Pattern" form as Listing.SkinName and the skin
    /// catalog — picked from the autocomplete, not a free-form substring. Empty means "any skin".</summary>
    public string SkinName { get; set; } = "";
    /// <summary>Icon captured when the skin was picked, so the row renders its thumbnail without
    /// depending on the catalog being loaded (or reachable) later — same reasoning as
    /// PurchaseEntity.IconUrl. Null for an "any skin" watch or a pre-existing entry.</summary>
    public string? IconUrl { get; set; }
    public decimal? MaxPrice { get; set; }
    public double? MaxFloat { get; set; }
    public decimal? MinProfitPercent { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastAlertedAtUtc { get; set; }
}
