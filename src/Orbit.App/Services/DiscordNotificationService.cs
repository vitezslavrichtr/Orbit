using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.Core;
using Orbit.Data;
using Orbit.Security;

namespace Orbit.App.Services;

/// <summary>
/// Delivers Orbit-branded Discord embed notifications for scanner events — opportunities,
/// pending approvals, completed/failed purchases, and API errors — through two independent,
/// optional channels: an outgoing webhook posted to a channel, and a direct message sent by a
/// Discord bot. Either, both, or neither can be enabled; each is dispatched in parallel and a
/// failure on one channel never affects the other.
///
/// Design constraints, all deliberate:
///  - Never blocks scanning: every public method catches everything and callers fire-and-forget.
///  - Rate-limit protected per channel: the webhook and the bot DM each have their own send lock
///    and minimum interval, since Discord rate-limits them independently. An HTTP 429 is honored
///    (Retry-After, capped) with one retry before giving up.
///  - Gated centrally: enabled flags, the webhook URL, the DM user id, and the bot token are all
///    re-read from settings/vault on every send, so toggling a setting takes effect immediately.
/// </summary>
public sealed class DiscordNotificationService(
    Func<ScanSettings> settingsProvider, SecretVault vault, ILogger<DiscordNotificationService> logger,
    ActivityLogRepository activityLog)
{
    private const string ApiBase = "https://discord.com/api/v10";

    // Delivery failures otherwise only reach a Debug logger that doesn't exist in the published
    // build, so a deleted webhook or reset token would silently stop alerts forever. Surface them
    // to the Activity Log, throttled so a persistent outage doesn't flood it.
    private static readonly TimeSpan FailureLogCooldown = TimeSpan.FromMinutes(10);
    private DateTime _lastFailureLogUtc = DateTime.MinValue;
    private readonly object _failureLogLock = new();

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly TimeSpan MinSendInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _webhookLock = new(1, 1);
    private readonly SemaphoreSlim _dmLock = new(1, 1);
    private DateTime _lastWebhookSendUtc = DateTime.MinValue;
    private DateTime _lastDmSendUtc = DateTime.MinValue;

    // A DM channel id is stable for a given (bot, user) pair — cache it so a burst of alerts
    // doesn't re-open the channel on every send. Keyed on the token too (not just the user id):
    // resetting a leaked bot token used to leave the old bot's channel id cached, so every send
    // kept using the new token against a channel that belonged to the old bot and failed forever.
    private string? _cachedDmChannelId;
    private string? _cachedDmUserId;
    private string? _cachedDmToken;

    public const int ColorGreen = 0x1EEF24;
    public const int ColorOrange = 0xFF9D00;
    public const int ColorRed = 0xFF1A1A;
    public const int ColorBlue = 0x374CFF;

    private sealed record EmbedField(string Name, string Value, bool Inline);

    public Task NotifyOpportunityAsync(Listing listing, ProfitBreakdown profit)
    {
        var symbol = CurrencySymbol(settingsProvider().DisplayCurrency);
        var fields = new List<EmbedField>
        {
            new("Item", listing.SkinName, false),
            new("Listed Price", $"{symbol}{listing.ListedPrice:0.00}", true),
            new("Estimated Value", $"{symbol}{profit.EstimatedSellPrice:0.00}", true),
            new("Profit", FormatPercent(profit.ProfitPercent), true),
            new("Marketplace", listing.Marketplace.ToString(), true),
        };
        if (listing.Float is { } f) fields.Insert(4, new EmbedField("Float", f.ToString("0.####"), true));

        return DispatchAsync("Opportunity Found", ColorGreen, fields, ListingLink(listing.Marketplace, listing.Id));
    }

    public Task NotifyWatchlistAsync(string watchLabel, Listing listing, ProfitBreakdown profit)
    {
        var symbol = CurrencySymbol(settingsProvider().DisplayCurrency);
        var fields = new List<EmbedField>
        {
            new("Watch", watchLabel, false),
            new("Item", listing.SkinName, false),
            new("Listed Price", $"{symbol}{listing.ListedPrice:0.00}", true),
            new("Profit", FormatPercent(profit.ProfitPercent), true),
        };
        if (listing.Float is { } f) fields.Add(new EmbedField("Float", f.ToString("0.####"), true));
        return DispatchAsync("Watchlist Hit", ColorBlue, fields, ListingLink(listing.Marketplace, listing.Id));
    }

    public Task NotifyPendingApprovalAsync(PurchaseEntity purchase) =>
        DispatchAsync("Pending Purchase Approval", ColorOrange, PurchaseFields(purchase),
            ListingLink(purchase.Marketplace, purchase.ListingId));

    public Task NotifyPurchaseCompletedAsync(PurchaseEntity purchase, bool simulated) =>
        DispatchAsync(simulated ? "Purchase Completed (Simulation)" : "Purchase Completed",
            ColorGreen, PurchaseFields(purchase),
            simulated ? null : ListingLink(purchase.Marketplace, purchase.ListingId));

    public Task NotifyPurchaseFailedAsync(PurchaseEntity purchase, string? reason)
    {
        var fields = PurchaseFields(purchase);
        fields.Add(new EmbedField("Reason", reason ?? "See the Activity Log", false));
        return DispatchAsync("Purchase Failed", ColorRed, fields, null);
    }

    public Task NotifyApiErrorAsync(string message) =>
        DispatchAsync("API Error", ColorRed, [new EmbedField("Details", Truncate(message, 900), false)], null);

    /// <summary>Sends a test embed to the webhook URL currently typed in the form (not
    /// necessarily saved yet), so it can be verified before relying on it.</summary>
    public async Task<(bool Ok, string Message)> TestWebhookAsync(string url)
    {
        if (!IsValidWebhookUrl(url)) return (false, "enter a valid https:// webhook URL first");
        return await SendWebhookAsync(url, BuildPayload("Test Notification", ColorBlue,
            [new EmbedField("Status", "Orbit is connected to this channel.", false)], null));
    }

    /// <summary>Sends a test DM using the bot token and user id currently typed in the form (not
    /// necessarily saved yet).</summary>
    public async Task<(bool Ok, string Message)> TestDmAsync(string botToken, string userId)
    {
        if (string.IsNullOrWhiteSpace(botToken)) return (false, "enter a bot token first");
        if (!IsValidUserId(userId)) return (false, "enter a valid Discord user ID first");

        var (channelId, error) = await OpenDmChannelAsync(botToken, userId);
        if (channelId is null) return (false, error ?? "could not open a DM channel");

        return await SendDmMessageAsync(botToken, channelId, BuildPayload("Test Notification", ColorBlue,
            [new EmbedField("Status", "Orbit can message you directly.", false)], null));
    }

    private List<EmbedField> PurchaseFields(PurchaseEntity p)
    {
        var symbol = CurrencySymbol(settingsProvider().DisplayCurrency);
        var fields = new List<EmbedField>
        {
            new("Item", p.SkinName, false),
            new("Listed Price", $"{symbol}{p.PurchasePrice:0.00}", true),
            new("Estimated Value", $"{symbol}{p.EstimatedSellPrice:0.00}", true),
            new("Profit", FormatPercent(p.ExpectedProfitPercent), true),
            new("Marketplace", p.Marketplace.ToString(), true),
        };
        if (p.Float is { } f) fields.Add(new EmbedField("Float", f.ToString("0.####"), true));
        return fields;
    }

    /// <summary>Prefix symbol matching the display-currency convention used across the app's
    /// other views (Dashboard/Portfolio/Statistics) — bare numbers were ambiguous currency-wise.</summary>
    private static string CurrencySymbol(string currency) => currency.ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        _ => "",
    };

    private async Task DispatchAsync(string title, int color, List<EmbedField> fields, string? description)
    {
        // Every path below already catches its own expected failure modes (HTTP errors, 429s,
        // unreachable Discord); this outer guard exists only for the unexpected ones — e.g.
        // vault.GetSecret hitting a locked/corrupt secrets.dat (IOException isn't one of the
        // types SecretVault.ReadStore swallows). Every caller fires-and-forgets this method
        // (`_ = _discord.NotifyXAsync(...)`), so anything escaping here becomes an unobserved
        // task exception and the notification silently vanishes with no trace anywhere.
        try
        {
            var settings = settingsProvider();
            var payload = BuildPayload(title, color, fields, description);

            var sends = new List<Task<(string Channel, bool Ok, string Message)>>();
            if (settings.DiscordNotificationsEnabled && IsValidWebhookUrl(settings.DiscordWebhookUrl))
                sends.Add(Tagged("webhook", SendWebhookAsync(settings.DiscordWebhookUrl, payload)));

            if (settings.DiscordDmEnabled && IsValidUserId(settings.DiscordUserId))
            {
                var token = vault.GetSecret(CredentialKeys.DiscordBotToken);
                if (!string.IsNullOrWhiteSpace(token))
                    sends.Add(Tagged("bot DM", SendDmAsync(token, settings.DiscordUserId, payload)));
            }

            if (sends.Count == 0) return;

            var results = await Task.WhenAll(sends);
            var failures = results.Where(r => !r.Ok).ToList();
            if (failures.Count > 0)
                await ReportFailureAsync($"{string.Join(" & ", failures.Select(f => f.Channel))}: {failures[0].Message}");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Discord dispatch failed unexpectedly");
            await ReportFailureAsync($"unexpected error ({ex.GetType().Name})");
        }
    }

    private static async Task<(string Channel, bool Ok, string Message)> Tagged(string channel, Task<(bool Ok, string Message)> send)
    {
        var (ok, message) = await send;
        return (channel, ok, message);
    }

    /// <summary>Logs a delivery failure to the Activity Log, throttled to at most once per window.</summary>
    private async Task ReportFailureAsync(string detail)
    {
        lock (_failureLogLock)
        {
            if (DateTime.UtcNow - _lastFailureLogUtc < FailureLogCooldown) return;
            _lastFailureLogUtc = DateTime.UtcNow;
        }
        try
        {
            await activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed,
                $"Discord notification not delivered ({detail}). Alerts may be silently failing — check the Profile page.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to log Discord delivery failure");
        }
    }

    private async Task<(bool Ok, string Message)> SendDmAsync(string botToken, string userId, object payload)
    {
        var (channelId, error) = await OpenDmChannelAsync(botToken, userId);
        if (channelId is null) return (false, error ?? "could not open a DM channel");
        return await SendDmMessageAsync(botToken, channelId, payload);
    }

    /// <summary>Opens (or reuses a cached) DM channel with the target user. Requires the bot to
    /// share at least one server with that user — Discord rejects DMs otherwise.</summary>
    private async Task<(string? ChannelId, string? Error)> OpenDmChannelAsync(string botToken, string userId)
    {
        if (_cachedDmChannelId is not null && _cachedDmUserId == userId && _cachedDmToken == botToken)
            return (_cachedDmChannelId, null);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/users/@me/channels")
            {
                Content = JsonContent.Create(new { recipient_id = userId }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bot", botToken);

            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var reason = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "the bot token is invalid",
                    HttpStatusCode.Forbidden => "the bot can't message this user — invite it to a server you're both in",
                    _ => $"Discord returned {(int)response.StatusCode}",
                };
                logger.LogWarning("Discord DM channel open failed: {Status}", response.StatusCode);
                return (null, reason);
            }

            using var stream = await response.Content.ReadAsStreamAsync();
            var doc = await JsonDocument.ParseAsync(stream);
            var channelId = doc.RootElement.GetProperty("id").GetString();
            _cachedDmChannelId = channelId;
            _cachedDmUserId = userId;
            _cachedDmToken = botToken;
            return (channelId, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            logger.LogWarning(ex, "Discord DM channel open failed");
            return (null, "could not reach Discord");
        }
    }

    private Task<(bool Ok, string Message)> SendDmMessageAsync(string botToken, string channelId, object payload) =>
        SendCoreAsync(_dmLock, () => _lastDmSendUtc, v => _lastDmSendUtc = v, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/channels/{channelId}/messages")
            {
                Content = JsonContent.Create(payload),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bot", botToken);
            return request;
        });

    private Task<(bool Ok, string Message)> SendWebhookAsync(string url, object payload) =>
        SendCoreAsync(_webhookLock, () => _lastWebhookSendUtc, v => _lastWebhookSendUtc = v, () =>
            new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) });

    private async Task<(bool Ok, string Message)> SendCoreAsync(
        SemaphoreSlim gate, Func<DateTime> getLastSend, Action<DateTime> setLastSend, Func<HttpRequestMessage> buildRequest)
    {
        await gate.WaitAsync();
        try
        {
            var wait = MinSendInterval - (DateTime.UtcNow - getLastSend());
            if (wait > TimeSpan.Zero) await Task.Delay(wait);

            for (var attempt = 0; attempt < 2; attempt++)
            {
                setLastSend(DateTime.UtcNow);
                using var request = buildRequest();
                using var response = await Http.SendAsync(request);

                if ((int)response.StatusCode == 429)
                {
                    var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2);
                    if (retryAfter > MaxRetryAfter) retryAfter = MaxRetryAfter;
                    logger.LogWarning("Discord rate limit hit — retrying in {Delay}s", retryAfter.TotalSeconds);
                    await Task.Delay(retryAfter);
                    continue;
                }

                if (response.IsSuccessStatusCode) return (true, "delivered");

                logger.LogWarning("Discord send returned {Status}", (int)response.StatusCode);
                return (false, $"Discord returned {(int)response.StatusCode}");
            }
            return (false, "rate limited by Discord");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            logger.LogWarning(ex, "Discord delivery failed");
            return (false, "could not reach Discord");
        }
        finally
        {
            gate.Release();
        }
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

    private static bool IsValidWebhookUrl(string url) =>
        // Must be an actual Discord webhook, not just any https URL — otherwise a mistyped or
        // maliciously-imported URL would send item names, prices, and profit margins to an
        // arbitrary host. Matches https://discord.com|discordapp.com/api/webhooks/...
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host is "discord.com" or "discordapp.com" or "canary.discord.com" or "ptb.discord.com"
        && uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidUserId(string userId) =>
        !string.IsNullOrWhiteSpace(userId) && userId.Length is >= 15 and <= 25 && userId.All(char.IsDigit);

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
