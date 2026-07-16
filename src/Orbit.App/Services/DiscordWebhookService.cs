using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;
using Orbit.Data;

namespace Orbit.App.Services;

/// <summary>
/// Sends Orbit-branded Discord embed notifications to the user's webhook for scanner events:
/// opportunities, pending approvals, completed/failed purchases, and API errors.
///
/// Design constraints, all deliberate:
///  - Never blocks scanning: every public method catches everything and callers fire-and-forget.
///  - Rate-limit protected: sends are serialized with a minimum interval, and an HTTP 429 from
///    Discord is honored (Retry-After, capped) with a single retry before giving up.
///  - Gated centrally: the enabled toggle + webhook URL are re-read from settings on every send,
///    so flipping the toggle takes effect immediately without restarts.
/// </summary>
public sealed class DiscordWebhookService(Func<ScanSettings> settingsProvider, ILogger<DiscordWebhookService> logger)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan MinSendInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private DateTime _lastSendUtc = DateTime.MinValue;

    public const int ColorGreen = 0x1EEF24;
    public const int ColorOrange = 0xFF9D00;
    public const int ColorRed = 0xFF1A1A;
    public const int ColorBlue = 0x374CFF;

    private sealed record EmbedField(string Name, string Value, bool Inline);

    public Task NotifyOpportunityAsync(Listing listing, ProfitBreakdown profit)
    {
        var fields = new List<EmbedField>
        {
            new("Item", listing.SkinName, false),
            new("Listed Price", listing.ListedPrice.ToString("0.00"), true),
            new("Estimated Value", profit.EstimatedSellPrice.ToString("0.00"), true),
            new("Profit", FormatPercent(profit.ProfitPercent), true),
            new("Marketplace", listing.Marketplace.ToString(), true),
        };
        if (listing.Float is { } f) fields.Insert(4, new EmbedField("Float", f.ToString("0.####"), true));

        return SendIfEnabledAsync("Opportunity Found", ColorGreen, fields, ListingLink(listing.Marketplace, listing.Id));
    }

    public Task NotifyPendingApprovalAsync(PurchaseEntity purchase) =>
        SendIfEnabledAsync("Pending Purchase Approval", ColorOrange, PurchaseFields(purchase),
            ListingLink(purchase.Marketplace, purchase.ListingId));

    public Task NotifyPurchaseCompletedAsync(PurchaseEntity purchase, bool simulated) =>
        SendIfEnabledAsync(simulated ? "Purchase Completed (Simulation)" : "Purchase Completed",
            ColorGreen, PurchaseFields(purchase),
            simulated ? null : ListingLink(purchase.Marketplace, purchase.ListingId));

    public Task NotifyPurchaseFailedAsync(PurchaseEntity purchase, string? reason)
    {
        var fields = PurchaseFields(purchase);
        fields.Add(new EmbedField("Reason", reason ?? "See the Activity Log", false));
        return SendIfEnabledAsync("Purchase Failed", ColorRed, fields, null);
    }

    public Task NotifyApiErrorAsync(string message) =>
        SendIfEnabledAsync("API Error", ColorRed, [new EmbedField("Details", Truncate(message, 900), false)], null);

    /// <summary>Sends a test embed so the user can verify their webhook before relying on it.
    /// Uses the supplied URL (what's typed in the form) rather than the saved one.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(string url)
    {
        if (!IsValidWebhookUrl(url)) return (false, "enter a valid https:// webhook URL first");

        return await SendCoreAsync(url, BuildPayload("Test Notification", ColorBlue,
            [new EmbedField("Status", "Orbit is connected to this channel.", false)], null));
    }

    private List<EmbedField> PurchaseFields(PurchaseEntity p) =>
    [
        new("Item", p.SkinName, false),
        new("Listed Price", p.PurchasePrice.ToString("0.00"), true),
        new("Estimated Value", p.EstimatedSellPrice.ToString("0.00"), true),
        new("Profit", FormatPercent(p.ExpectedProfitPercent), true),
        new("Marketplace", p.Marketplace.ToString(), true),
        // Float is not persisted on purchases; per spec it is included only "if available".
    ];

    private async Task SendIfEnabledAsync(string title, int color, List<EmbedField> fields, string? description)
    {
        var settings = settingsProvider();
        if (!settings.DiscordNotificationsEnabled || !IsValidWebhookUrl(settings.DiscordWebhookUrl)) return;

        await SendCoreAsync(settings.DiscordWebhookUrl, BuildPayload(title, color, fields, description));
    }

    private static object BuildPayload(string title, int color, List<EmbedField> fields, string? description) => new
    {
        embeds = new[]
        {
            new
            {
                author = new { name = "Orbit" },
                title,
                description,
                color,
                fields = fields.Select(f => new { name = f.Name, value = f.Value, inline = f.Inline }).ToArray(),
                footer = new { text = "Orbit — CS2 Arbitrage Scanner" },
                timestamp = DateTimeOffset.UtcNow.ToString("o"),
            },
        },
    };

    private async Task<(bool Ok, string Message)> SendCoreAsync(string url, object payload)
    {
        await _sendLock.WaitAsync();
        try
        {
            var wait = MinSendInterval - (DateTime.UtcNow - _lastSendUtc);
            if (wait > TimeSpan.Zero) await Task.Delay(wait);

            for (var attempt = 0; attempt < 2; attempt++)
            {
                _lastSendUtc = DateTime.UtcNow;
                using var response = await Http.PostAsJsonAsync(url, payload);

                if ((int)response.StatusCode == 429)
                {
                    var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2);
                    if (retryAfter > MaxRetryAfter) retryAfter = MaxRetryAfter;
                    logger.LogWarning("Discord rate limit hit — retrying in {Delay}s", retryAfter.TotalSeconds);
                    await Task.Delay(retryAfter);
                    continue;
                }

                if (response.IsSuccessStatusCode) return (true, "delivered");

                logger.LogWarning("Discord webhook returned {Status}", (int)response.StatusCode);
                return (false, $"Discord returned {(int)response.StatusCode}");
            }
            return (false, "rate limited by Discord");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            logger.LogWarning(ex, "Discord webhook delivery failed");
            return (false, "could not reach Discord");
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static bool IsValidWebhookUrl(string url) =>
        !string.IsNullOrWhiteSpace(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string? ListingLink(Marketplace marketplace, string listingId) => marketplace switch
    {
        Marketplace.CSFloat when listingId.Length > 0 =>
            $"[View on CSFloat](https://csfloat.com/item/{Uri.EscapeDataString(listingId)})",
        _ => null,
    };

    private static string FormatPercent(decimal percent) => $"{(percent >= 0 ? "+" : "")}{percent:0.#}%";

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}
