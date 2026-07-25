using System.Globalization;
using Orbit.Core;
using Orbit.Data;

namespace Orbit.Engine;

public sealed record EmbedField(string Name, string Value, bool Inline);

/// <summary>Everything needed to render one Discord embed, independent of whichever transport
/// (webhook REST call or the bot's gateway-connected DM) ends up sending it. InspectUrl is kept
/// out of Fields deliberately — both transports render it as an actual "Inspect" button (a Link
/// button on the webhook, an interaction-free Link button on the bot too) rather than a plain
/// markdown link buried in the field list.</summary>
public sealed record EmbedContent(
    string Title, int Color, string? Description, IReadOnlyList<EmbedField> Fields,
    string? ThumbnailUrl, string? Url, DateTimeOffset Timestamp, string? InspectUrl = null);

/// <summary>
/// Pure, side-effect-free builder for every Discord embed Orbit sends — opportunities, watchlist
/// hits, pending approvals, completed/failed purchases, API errors, daily summaries, heartbeats.
/// No Discord.Net or WPF types here on purpose: this lives at the same tier as StatisticsService,
/// is exercised directly by unit tests, and both the webhook (Orbit.App's
/// DiscordNotificationService) and the gateway bot (Orbit.App's DiscordBotService) build their
/// own wire format from the same EmbedContent so the two channels never drift in what information
/// they show.
/// </summary>
public static class DiscordEmbedFormatter
{
    public const int ColorGreen = 0x1EEF24;
    public const int ColorOrange = 0xFF9D00;
    public const int ColorRed = 0xFF1A1A;
    public const int ColorBlue = 0x374CFF;

    // Discord won't render a steam:// URL as clickable in any form — not a Components Link
    // button (rejects the send outright), not a masked markdown link, not even bare unmasked
    // text (all three tried and confirmed). This tiny static page (source: inspect-redirect/ at
    // the repo root) takes the real inspect link in a query param, validates it's genuinely a
    // steam://rungame/730/... CS2 link (never an open redirector for anything else), and hands
    // off to it client-side — something only a browser, not Discord itself, is allowed to do.
    private const string InspectRedirectBaseUrl = "https://inspect-redirect.vercel.app";

    /// <summary>Wraps a raw steam:// inspect link in the redirect page's URL so Discord will
    /// actually render it as a clickable Inspect button/link.</summary>
    public static string BuildInspectRedirectUrl(string steamInspectUrl) =>
        $"{InspectRedirectBaseUrl}/?u={Uri.EscapeDataString(steamInspectUrl)}";

    public static EmbedContent ForOpportunity(Listing listing, ProfitBreakdown profit, string currencySymbol, string? marketplaceEmojiTag = null)
    {
        var fields = new List<EmbedField>();
        AppendPriceFields(fields, currencySymbol, listing.ListedPrice, profit.EstimatedSellPrice, profit.Profit, profit.ProfitPercent);
        AppendItemDetailFields(fields, listing.Float, listing.PaintSeed, listing.Stickers);

        return new EmbedContent(TitleWithEmoji("Opportunity Found", marketplaceEmojiTag), ColorBlue, listing.SkinName, fields,
            listing.IconUrl, ListingUrl(listing.Marketplace, listing.Id), DateTimeOffset.UtcNow, listing.InspectUrl);
    }

    public static EmbedContent ForWatchlist(string watchLabel, Listing listing, ProfitBreakdown profit, string currencySymbol, string? marketplaceEmojiTag = null)
    {
        var fields = new List<EmbedField> { new("👀 Watch", watchLabel, false) };
        AppendPriceFields(fields, currencySymbol, listing.ListedPrice, profit.EstimatedSellPrice, profit.Profit, profit.ProfitPercent);
        AppendItemDetailFields(fields, listing.Float, listing.PaintSeed, listing.Stickers);

        return new EmbedContent(TitleWithEmoji("Watchlist Hit", marketplaceEmojiTag), ColorBlue, listing.SkinName, fields,
            listing.IconUrl, ListingUrl(listing.Marketplace, listing.Id), DateTimeOffset.UtcNow, listing.InspectUrl);
    }

    public static EmbedContent ForPurchase(string title, int color, PurchaseEntity purchase, string currencySymbol, string? reason = null)
    {
        var fields = new List<EmbedField>();
        AppendPriceFields(fields, currencySymbol, purchase.PurchasePrice, purchase.EstimatedSellPrice, purchase.ExpectedProfit, purchase.ExpectedProfitPercent);

        var stickers = string.IsNullOrWhiteSpace(purchase.StickersCsv)
            ? (IReadOnlyList<string>)[]
            : purchase.StickersCsv.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        AppendItemDetailFields(fields, purchase.Float, purchase.PaintSeed, stickers);

        // Truncated: Discord rejects any embed with a field value over 1024 chars (EmbedBuilder
        // throws, the raw-JSON webhook gets a 400) — and a marketplace/exception reason can run
        // long. An over-long reason would take the WHOLE failure notification down with it.
        if (reason is not null) fields.Add(new EmbedField("⚠️ Reason", Truncate(reason, 1000), false));

        return new EmbedContent(TitleWithEmoji(title, PurchaseTitleEmoji(color)), color, purchase.SkinName, fields,
            purchase.IconUrl, ListingUrl(purchase.Marketplace, purchase.ListingId), DateTimeOffset.UtcNow, purchase.InspectUrl);
    }

    public static EmbedContent ForApiError(string message) =>
        new(TitleWithEmoji("API Error", "🚨"), ColorRed, null, [new EmbedField("📄 Details", Truncate(message, 900), false)], null, null, DateTimeOffset.UtcNow);

    public static EmbedContent ForStatus(bool scanRunning, TradeMode tradeMode, PurchaseMode purchaseMode, bool emergencyStop,
        int scansToday, int matchesToday, int purchasesToday, decimal avgOpportunityProfitPercent)
    {
        var fields = new List<EmbedField>
        {
            new("🖥️ Scanner", scanRunning ? "Running" : "Stopped", true),
            new("⚙️ Mode", $"{tradeMode} / {purchaseMode}", true),
            new("🚨 Emergency Stop", emergencyStop ? "ACTIVE" : "Off", true),
            new("🔁 Scans Today", scansToday.ToString(), true),
            new("🎯 Matches Today", matchesToday.ToString(), true),
            new("🛍️ Purchases Today", purchasesToday.ToString(), true),
            new("📊 Avg Opportunity Profit", FormatPercent(avgOpportunityProfitPercent), true),
        };
        return new EmbedContent(TitleWithEmoji("Orbit Status", "📡"), emergencyStop ? ColorRed : ColorBlue, null, fields, null, null, DateTimeOffset.UtcNow);
    }

    public static EmbedContent ForDailySummary(StatisticsSummary today, string currencySymbol)
    {
        var fields = new List<EmbedField>
        {
            new("🔁 Scans", today.TotalScans.ToString(), true),
            new("📋 Listings Scanned", today.ListingsScanned.ToString(), true),
            new("🔎 Opportunities", today.OpportunitiesFound.ToString(), true),
            new("🛍️ Purchases", today.Purchases.ToString(), true),
            new("✅ Success Rate", string.Create(CultureInfo.InvariantCulture, $"{today.SuccessRatePercent:0.#}%"), true),
            new("📊 Avg Profit", FormatPercent(today.AverageOpportunityProfitPercent), true),
        };
        if (today.BestTradeLabel is { } label)
        {
            // A best OPPORTUNITY seen (nothing sold yet) must not be presented as a completed trade —
            // same honesty fix as the Statistics page. Only the realized case keeps the "Best Trade" label.
            var value = string.Create(CultureInfo.InvariantCulture, $"{label} ({currencySymbol}{today.BestTradeProfit:0.00})");
            fields.Add(today.BestTradeIsRealized
                ? new EmbedField("🏆 Best Trade", value, false)
                : new EmbedField("🏆 Best Opportunity", $"{value} — not sold", false));
        }

        return new EmbedContent(TitleWithEmoji("Daily Summary", "📊"), ColorBlue, null, fields, null, null, DateTimeOffset.UtcNow);
    }

    public static EmbedContent ForHeartbeat(TimeSpan onlineFor, int scansSince, int matchesSince, int purchasesSince)
    {
        var fields = new List<EmbedField>
        {
            new("🕒 Online For", FormatDuration(onlineFor), true),
            new("🔁 Scans", scansSince.ToString(), true),
            new("🎯 Matches", matchesSince.ToString(), true),
            new("🛍️ Purchases", purchasesSince.ToString(), true),
        };
        return new EmbedContent(TitleWithEmoji("Orbit is online", "💓"), ColorGreen, null, fields, null, null, DateTimeOffset.UtcNow);
    }

    public static EmbedContent ForHelp()
    {
        var fields = new List<EmbedField>
        {
            new("⌨️ Commands",
                "**/status** — scanner status, mode, and today's stats\n" +
                "**/pause** — stop the scanner\n" +
                "**/resume** — start the scanner\n" +
                "**/emergencystop** — halt scanning and purchasing immediately\n" +
                "**/help** — this message", false),
            new("🛒 Opportunity & Watchlist alerts",
                "**Buy Now** — buy it now, through every safety check (spend caps, profit minimums, emergency stop, and more)\n" +
                "**Dismiss** — close the alert, no purchase\n" +
                "**🔍 Inspect** — view the item in-game\n" +
                "If Buy Now is blocked or fails, the alert turns red with a tip on what to fix and a **Retry** button.", false),
            new("✅ Purchase approval alerts",
                "**Approve** — confirm and execute the purchase\n" +
                "**Reject** — cancel it\n" +
                "**🔍 Inspect** — view the item in-game", false),
            new("⚙️ Settings",
                "Notification preferences, safety limits, and trade mode all live on the **Profile** and **Settings** " +
                "pages inside Orbit — nothing here can change those, only react to what's already configured.", false),
        };
        return new EmbedContent(TitleWithEmoji("Orbit Help", "📖"), ColorBlue,
            "Everything Orbit's Discord bot can do for you.", fields, null, null, DateTimeOffset.UtcNow);
    }

    private static string TitleWithEmoji(string title, string? emoji) => emoji is null ? title : $"{emoji} {title}";

    private static string PurchaseTitleEmoji(int color) => color switch
    {
        ColorGreen => "✅",
        ColorOrange => "⏳",
        ColorRed => "❌",
        _ => "🛒",
    };

    // Every numeric interpolation below goes through CultureInfo.InvariantCulture explicitly —
    // this must format identically regardless of the machine's locale (comma- vs. dot-decimal),
    // not rely on App.xaml.cs having forced the thread's culture, since this class is also
    // exercised directly by unit tests running under whatever culture the test host started with.
    private static void AppendPriceFields(
        List<EmbedField> fields, string currencySymbol, decimal listedPrice, decimal estimatedSellPrice, decimal profit, decimal profitPercent)
    {
        fields.Add(new EmbedField("💰 Listed Price", string.Create(CultureInfo.InvariantCulture, $"{currencySymbol}{listedPrice:0.00}"), true));
        fields.Add(new EmbedField("📈 Estimated Value", string.Create(CultureInfo.InvariantCulture, $"{currencySymbol}{estimatedSellPrice:0.00}"), true));
        fields.Add(new EmbedField("💵 Expected Profit", string.Create(CultureInfo.InvariantCulture, $"{currencySymbol}{profit:0.00}"), true));
        fields.Add(new EmbedField("📊 Profit %", FormatPercent(profitPercent), true));
    }

    private static void AppendItemDetailFields(
        List<EmbedField> fields, double? floatValue, int? paintSeed, IReadOnlyList<string> stickers)
    {
        if (floatValue is { } f) fields.Add(new EmbedField("🌊 Float", f.ToString("0.####", CultureInfo.InvariantCulture), true));
        if (paintSeed is { } seed) fields.Add(new EmbedField("🎨 Pattern", seed.ToString(CultureInfo.InvariantCulture), true));
        if (stickers.Count > 0) fields.Add(new EmbedField("🏷️ Stickers", string.Join(", ", stickers), false));
    }

    /// <summary>The marketplace's own https page for a listing — public (not just used for the
    /// embed's title link) so a caller that only has a Listing in hand (e.g. the Discord "Buy
    /// Now" success card) can build the same URL for an Inspect button without duplicating this
    /// switch. Discord won't linkify a steam:// inspect link anywhere (message text, masked
    /// markdown links, or Components Link buttons all refuse/ignore it) — this https page is the
    /// actual clickable stand-in, and the marketplace's own site can hand off to steam:// from
    /// the browser, which Discord itself won't do.</summary>
    public static string? ListingUrl(Marketplace marketplace, string listingId) => marketplace switch
    {
        Marketplace.CSFloat when listingId.Length > 0 => $"https://csfloat.com/item/{Uri.EscapeDataString(listingId)}",
        _ => null,
    };

    private static string FormatDuration(TimeSpan span) =>
        span.TotalDays >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalDays}d {span.Hours}h")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h {span.Minutes}m");

    private static string FormatPercent(decimal percent) =>
        string.Create(CultureInfo.InvariantCulture, $"{(percent >= 0 ? "+" : "")}{percent:0.#}%");

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    /// <summary>Every currency Orbit's Display Currency setting accepts, in the order a picker
    /// should present them — the single source of truth for that list app-wide.</summary>
    public static readonly string[] SupportedCurrencies = ["CZK", "USD", "EUR", "CHF", "BTC", "ETH", "SOL", "USDT"];

    /// <summary>Shared by every Discord surface (webhook payloads, bot embeds, slash command
    /// replies) — and every WPF view model that formats a price — so a price never renders as a
    /// bare, currency-ambiguous number. GBP is kept even though it's not in
    /// <see cref="SupportedCurrencies"/> so a value saved before that list existed still formats
    /// correctly.</summary>
    public static string CurrencySymbol(string currency) => currency.ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        "CZK" => "Kč ",
        "CHF" => "CHF ",
        "BTC" => "₿",
        "ETH" => "Ξ",
        "SOL" => "◎",
        "USDT" => "₮",
        _ => "",
    };
}
