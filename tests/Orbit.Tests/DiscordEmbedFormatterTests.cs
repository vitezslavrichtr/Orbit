using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.Tests;

public class DiscordEmbedFormatterTests
{
    private static Listing BuildListing(
        double? floatValue = 0.15, int? paintSeed = null, IReadOnlyList<string>? stickers = null,
        string? inspectUrl = null, string? iconUrl = null) => new()
    {
        Id = "listing-1",
        Marketplace = Marketplace.CSFloat,
        AssetId = "asset-1",
        SkinName = "AK-47 | Redline",
        Wear = SkinWear.FieldTested,
        Float = floatValue,
        Stickers = stickers ?? [],
        ListedPrice = 10m,
        Currency = "USD",
        SeenAt = DateTimeOffset.UtcNow,
        InspectUrl = inspectUrl,
        IconUrl = iconUrl,
        PaintSeed = paintSeed,
    };

    private static readonly ProfitBreakdown Profit = new()
    {
        PurchasePrice = 10m, EstimatedSellPrice = 20m, SellFeeRate = 0.02m,
        SellingFees = 0.4m, NetProceeds = 19.6m, Profit = 9.6m, ProfitPercent = 96m,
    };

    [Fact]
    public void ForOpportunity_IncludesCorePriceFields()
    {
        var content = DiscordEmbedFormatter.ForOpportunity(BuildListing(), Profit, "$");

        Assert.Equal("Opportunity Found", content.Title);
        Assert.Equal(DiscordEmbedFormatter.ColorBlue, content.Color);
        Assert.Equal("AK-47 | Redline", content.Description);
        Assert.DoesNotContain(content.Fields, f => f.Name.Contains("Item"));
        Assert.Contains(content.Fields, f => f.Name == "💰 Listed Price" && f.Value == "$10.00");
        Assert.Contains(content.Fields, f => f.Name == "📈 Estimated Value" && f.Value == "$20.00");
        Assert.Contains(content.Fields, f => f.Name == "💵 Expected Profit" && f.Value == "$9.60");
        Assert.Contains(content.Fields, f => f.Name == "📊 Profit %" && f.Value == "+96%");
        Assert.DoesNotContain(content.Fields, f => f.Name == "Marketplace");
    }

    [Fact]
    public void ForOpportunity_WithMarketplaceEmojiTag_PrependsItToTheTitle()
    {
        var content = DiscordEmbedFormatter.ForOpportunity(BuildListing(), Profit, "$", "<:CSFloat:123456789012345678>");
        Assert.Equal("<:CSFloat:123456789012345678> Opportunity Found", content.Title);
    }

    [Fact]
    public void ForOpportunity_NoMarketplaceEmojiTag_LeavesTitlePlain()
    {
        var content = DiscordEmbedFormatter.ForOpportunity(BuildListing(), Profit, "$");
        Assert.Equal("Opportunity Found", content.Title);
    }

    [Fact]
    public void ForOpportunity_NoOptionalItemData_OmitsThoseFieldsEntirely()
    {
        var content = DiscordEmbedFormatter.ForOpportunity(
            BuildListing(floatValue: null, paintSeed: null, stickers: [], inspectUrl: null, iconUrl: null), Profit, "$");

        Assert.DoesNotContain(content.Fields, f => f.Name == "🌊 Float");
        Assert.DoesNotContain(content.Fields, f => f.Name == "🎨 Pattern");
        Assert.DoesNotContain(content.Fields, f => f.Name == "🏷️ Stickers");
        Assert.Null(content.InspectUrl);
        Assert.Null(content.ThumbnailUrl);
    }

    [Fact]
    public void ForOpportunity_WithFloatPatternStickersInspectAndThumbnail_IncludesAllOfThem()
    {
        var listing = BuildListing(
            floatValue: 0.012, paintSeed: 387, stickers: ["Sticker | Crown (Foil)"],
            inspectUrl: "steam://rungame/730/inspect", iconUrl: "https://example.com/icon.png");

        var content = DiscordEmbedFormatter.ForOpportunity(listing, Profit, "$");

        Assert.Contains(content.Fields, f => f.Name == "🌊 Float" && f.Value == "0.012");
        Assert.Contains(content.Fields, f => f.Name == "🎨 Pattern" && f.Value == "387");
        Assert.Contains(content.Fields, f => f.Name == "🏷️ Stickers" && f.Value == "Sticker | Crown (Foil)");
        Assert.Equal("steam://rungame/730/inspect", content.InspectUrl);
        Assert.Equal("https://example.com/icon.png", content.ThumbnailUrl);
    }

    [Fact]
    public void ForOpportunity_CSFloatListing_SetsClickableListingUrl()
    {
        var content = DiscordEmbedFormatter.ForOpportunity(BuildListing(), Profit, "$");
        Assert.Equal("https://csfloat.com/item/listing-1", content.Url);
    }

    [Fact]
    public void ForWatchlist_IncludesWatchLabelAndItemFields()
    {
        var content = DiscordEmbedFormatter.ForWatchlist("My AK Watch", BuildListing(), Profit, "€");

        Assert.Equal("Watchlist Hit", content.Title);
        Assert.Equal("AK-47 | Redline", content.Description);
        Assert.Contains(content.Fields, f => f.Name == "👀 Watch" && f.Value == "My AK Watch");
        Assert.Contains(content.Fields, f => f.Name == "💰 Listed Price" && f.Value == "€10.00");
        Assert.DoesNotContain(content.Fields, f => f.Name == "Marketplace");
    }

    [Fact]
    public void ForWatchlist_WithMarketplaceEmojiTag_PrependsItToTheTitle()
    {
        var content = DiscordEmbedFormatter.ForWatchlist("My AK Watch", BuildListing(), Profit, "€", "<:CSFloat:1>");
        Assert.Equal("<:CSFloat:1> Watchlist Hit", content.Title);
    }

    private static PurchaseEntity BuildPurchase(string? stickersCsv = null, int? paintSeed = null, string? inspectUrl = null) => new()
    {
        Id = 42,
        AssetId = "asset-1",
        ListingId = "listing-1",
        Marketplace = Marketplace.CSFloat,
        SkinName = "AWP | Dragon Lore",
        Wear = SkinWear.FactoryNew,
        Float = 0.03,
        PurchasePrice = 100m,
        EstimatedSellPrice = 150m,
        ExpectedProfit = 45m,
        ExpectedProfitPercent = 45m,
        TradeMode = TradeMode.Simulation,
        Status = PurchaseStatus.SimulatedFilled,
        CreatedAtUtc = DateTime.UtcNow,
        StickersCsv = stickersCsv,
        PaintSeed = paintSeed,
        InspectUrl = inspectUrl,
    };

    [Fact]
    public void ForPurchase_SplitsStickersCsvBackIntoIndividualFieldEntries()
    {
        var purchase = BuildPurchase(stickersCsv: "Titan (Holo), iBUYPOWER (Holo)");
        var content = DiscordEmbedFormatter.ForPurchase("Purchase Completed", DiscordEmbedFormatter.ColorGreen, purchase, "$");

        Assert.Contains(content.Fields, f => f.Name == "🏷️ Stickers" && f.Value == "Titan (Holo), iBUYPOWER (Holo)");
        Assert.DoesNotContain(content.Fields, f => f.Name == "Marketplace");
    }

    [Fact]
    public void ForPurchase_InspectUrlGoesOntoEmbedContentNotAField()
    {
        var purchase = BuildPurchase(inspectUrl: "steam://rungame/730/inspect");
        var content = DiscordEmbedFormatter.ForPurchase("Purchase Completed", DiscordEmbedFormatter.ColorGreen, purchase, "$");

        Assert.Equal("steam://rungame/730/inspect", content.InspectUrl);
        Assert.DoesNotContain(content.Fields, f => f.Name == "Inspect");
    }

    [Theory]
    [InlineData(DiscordEmbedFormatter.ColorGreen, "✅")]
    [InlineData(DiscordEmbedFormatter.ColorOrange, "⏳")]
    [InlineData(DiscordEmbedFormatter.ColorRed, "❌")]
    public void ForPurchase_PrependsAnEmojiMatchingTheColor(int color, string expectedEmoji)
    {
        var content = DiscordEmbedFormatter.ForPurchase("Purchase Completed", color, BuildPurchase(), "$");
        Assert.Equal($"{expectedEmoji} Purchase Completed", content.Title);
    }

    [Fact]
    public void ForPurchase_ReasonProvided_AddsReasonFieldLast()
    {
        var content = DiscordEmbedFormatter.ForPurchase(
            "Purchase Failed", DiscordEmbedFormatter.ColorRed, BuildPurchase(), "$", reason: "insufficient balance");

        Assert.Equal("insufficient balance", content.Fields[^1].Value);
        Assert.Equal("⚠️ Reason", content.Fields[^1].Name);
    }

    [Fact]
    public void ForPurchase_NoReason_OmitsReasonField()
    {
        var content = DiscordEmbedFormatter.ForPurchase("Purchase Completed", DiscordEmbedFormatter.ColorGreen, BuildPurchase(), "$");
        Assert.DoesNotContain(content.Fields, f => f.Name == "⚠️ Reason");
    }

    [Fact]
    public void ForPurchase_VeryLongReason_IsTruncatedUnderDiscordsFieldLimit()
    {
        // Discord rejects an embed with any field value over 1024 chars — an over-long marketplace
        // or exception reason would take the whole failure notification down with it.
        var content = DiscordEmbedFormatter.ForPurchase(
            "Purchase Failed", DiscordEmbedFormatter.ColorRed, BuildPurchase(), "$", reason: new string('x', 3000));

        var reasonField = content.Fields.Single(f => f.Name == "⚠️ Reason");
        Assert.True(reasonField.Value.Length <= 1024, $"Reason field was {reasonField.Value.Length} chars");
        Assert.EndsWith("…", reasonField.Value);
    }

    [Fact]
    public void ForApiError_TruncatesVeryLongMessages()
    {
        var content = DiscordEmbedFormatter.ForApiError(new string('x', 2000));
        var detail = Assert.Single(content.Fields);
        Assert.True(detail.Value.Length <= 901); // 900 chars + the ellipsis character
        Assert.EndsWith("…", detail.Value);
    }

    [Fact]
    public void ForApiError_PrependsAWarningEmojiToTheTitle()
    {
        var content = DiscordEmbedFormatter.ForApiError("boom");
        Assert.Equal("🚨 API Error", content.Title);
    }

    [Fact]
    public void ForStatus_EmergencyStopActive_UsesRedColor()
    {
        var content = DiscordEmbedFormatter.ForStatus(
            scanRunning: false, TradeMode.Live, PurchaseMode.Confirmation, emergencyStop: true,
            scansToday: 0, matchesToday: 0, purchasesToday: 0, avgOpportunityProfitPercent: 0m);

        Assert.Equal(DiscordEmbedFormatter.ColorRed, content.Color);
        Assert.Contains(content.Fields, f => f.Name == "🚨 Emergency Stop" && f.Value == "ACTIVE");
    }

    [Fact]
    public void ForStatus_NotStopped_UsesBlueColor()
    {
        var content = DiscordEmbedFormatter.ForStatus(
            scanRunning: true, TradeMode.Simulation, PurchaseMode.Confirmation, emergencyStop: false,
            scansToday: 5, matchesToday: 2, purchasesToday: 1, avgOpportunityProfitPercent: 12.5m);

        Assert.Equal(DiscordEmbedFormatter.ColorBlue, content.Color);
        Assert.Contains(content.Fields, f => f.Name == "🖥️ Scanner" && f.Value == "Running");
        Assert.Contains(content.Fields, f => f.Name == "📊 Avg Opportunity Profit" && f.Value == "+12.5%");
        Assert.Equal("📡 Orbit Status", content.Title);
    }

    [Fact]
    public void ForDailySummary_BestTradePresent_AddsBestTradeField()
    {
        var summary = new StatisticsSummary(
            StatsPeriod.Today, TotalScans: 10, ListingsScanned: 500, OpportunitiesFound: 8, AverageScanMs: 120,
            Purchases: 3, Attempts: 3, SuccessRatePercent: 100m, AverageOpportunityProfit: 5m, AverageOpportunityProfitPercent: 15m,
            BestTradeProfit: 42.5m, BestTradeLabel: "Karambit | Fade", BestTradeIsRealized: true,
            MarketplaceBreakdown: [], TopSkins: []);

        var content = DiscordEmbedFormatter.ForDailySummary(summary, "$");

        Assert.Contains(content.Fields, f => f.Name == "🏆 Best Trade" && f.Value == "Karambit | Fade ($42.50)");
        Assert.Equal("📊 Daily Summary", content.Title);
    }

    [Fact]
    public void ForDailySummary_NoBestTrade_OmitsBestTradeField()
    {
        var summary = new StatisticsSummary(
            StatsPeriod.Today, 0, 0, 0, 0, 0, 0, 0m, 0m, 0m, 0m, null, false, [], []);

        var content = DiscordEmbedFormatter.ForDailySummary(summary, "$");

        Assert.DoesNotContain(content.Fields, f => f.Name == "🏆 Best Trade");
    }

    [Fact]
    public void ForDailySummary_BestIsUnrealizedOpportunity_LabelsItAsOpportunityNotTrade()
    {
        // Nothing sold yet: the "best" is a scan-time opportunity, and it must NOT be presented as a
        // completed trade (same honesty fix as the Statistics page's Best Trade tile).
        var summary = new StatisticsSummary(
            StatsPeriod.Today, TotalScans: 5, ListingsScanned: 200, OpportunitiesFound: 4, AverageScanMs: 100,
            Purchases: 0, Attempts: 0, SuccessRatePercent: 0m, AverageOpportunityProfit: 3m, AverageOpportunityProfitPercent: 12m,
            BestTradeProfit: 20m, BestTradeLabel: "AWP | Asiimov", BestTradeIsRealized: false,
            MarketplaceBreakdown: [], TopSkins: []);

        var content = DiscordEmbedFormatter.ForDailySummary(summary, "$");

        Assert.DoesNotContain(content.Fields, f => f.Name == "🏆 Best Trade");
        var field = content.Fields.Single(f => f.Name == "🏆 Best Opportunity");
        Assert.Contains("not sold", field.Value);
    }

    [Theory]
    [InlineData(30, 0, "0h 30m")]
    [InlineData(90, 0, "1h 30m")]
    public void ForHeartbeat_UnderADay_FormatsAsHoursAndMinutes(int minutes, int extraDays, string expected)
    {
        var content = DiscordEmbedFormatter.ForHeartbeat(TimeSpan.FromMinutes(minutes) + TimeSpan.FromDays(extraDays), 3, 1, 0);
        Assert.Contains(content.Fields, f => f.Name == "🕒 Online For" && f.Value == expected);
    }

    [Fact]
    public void ForHeartbeat_OverADay_FormatsAsDaysAndHours()
    {
        var content = DiscordEmbedFormatter.ForHeartbeat(TimeSpan.FromDays(2) + TimeSpan.FromHours(5), 10, 4, 1);
        Assert.Contains(content.Fields, f => f.Name == "🕒 Online For" && f.Value == "2d 5h");
        Assert.Equal("💓 Orbit is online", content.Title);
    }

    [Theory]
    [InlineData("USD", "$")]
    [InlineData("usd", "$")]
    [InlineData("EUR", "€")]
    [InlineData("GBP", "£")]
    [InlineData("CZK", "Kč ")]
    [InlineData("CHF", "CHF ")]
    [InlineData("BTC", "₿")]
    [InlineData("ETH", "Ξ")]
    [InlineData("SOL", "◎")]
    [InlineData("USDT", "₮")]
    [InlineData("JPY", "")]
    public void CurrencySymbol_MapsKnownCurrenciesCaseInsensitively(string currency, string expected)
    {
        Assert.Equal(expected, DiscordEmbedFormatter.CurrencySymbol(currency));
    }

    [Fact]
    public void SupportedCurrencies_MatchesTheAgreedList()
    {
        Assert.Equal(["CZK", "USD", "EUR", "CHF", "BTC", "ETH", "SOL", "USDT"], DiscordEmbedFormatter.SupportedCurrencies);
    }

    [Fact]
    public void BuildInspectRedirectUrl_WrapsAndEncodesTheSteamLink()
    {
        var url = DiscordEmbedFormatter.BuildInspectRedirectUrl("steam://rungame/730/76561202255233023/+csgo_econ_action_preview%20DEADBEEF");

        Assert.StartsWith("https://inspect-redirect.vercel.app/?u=", url);
        var encoded = url["https://inspect-redirect.vercel.app/?u=".Length..];
        Assert.Equal("steam://rungame/730/76561202255233023/+csgo_econ_action_preview%20DEADBEEF", Uri.UnescapeDataString(encoded));
    }

    [Fact]
    public void ForHelp_ListsCommandsAndButtonsAcrossFields()
    {
        var content = DiscordEmbedFormatter.ForHelp();

        Assert.Equal("📖 Orbit Help", content.Title);
        Assert.Contains(content.Fields, f => f.Name == "⌨️ Commands" && f.Value.Contains("/status") && f.Value.Contains("/help"));
        Assert.Contains(content.Fields, f => f.Name == "🛒 Opportunity & Watchlist alerts" && f.Value.Contains("Buy Now"));
        Assert.Contains(content.Fields, f => f.Name == "✅ Purchase approval alerts" && f.Value.Contains("Approve"));
    }
}
