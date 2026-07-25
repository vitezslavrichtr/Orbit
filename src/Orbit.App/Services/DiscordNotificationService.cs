using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Orbit.App.Services.Discord;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.App.Services;

/// <summary>
/// Delivers Orbit-branded Discord embed notifications through the outgoing webhook channel (no
/// bot invitation or gateway connection required) — opportunities, watchlist hits, pending
/// approvals, completed/failed purchases, and API errors. Every embed's content comes from the
/// shared <see cref="DiscordEmbedFormatter"/>, the same builder <see cref="Discord.DiscordBotService"/>
/// uses for its DMs, so the two channels never show different information for the same event.
///
/// Direct-message delivery for actual notifications now goes through DiscordBotService's
/// persistent gateway connection instead of this class — the one REST DM path still here
/// (TestDmAsync) exists purely so the Profile page can verify a bot token/user id combination
/// before saving it, without needing the whole gateway connection restarted to try a different
/// token.
///
/// Design constraints, all deliberate:
///  - Never blocks scanning: every public method catches everything and callers fire-and-forget.
///  - Rate-limit protected: the webhook has its own send lock and minimum interval. An HTTP 429
///    is honored (Retry-After, capped) with one retry before giving up.
///  - Gated centrally: the enabled flag and webhook URL are re-read from settings on every send,
///    so toggling the setting takes effect immediately.
/// </summary>
public sealed class DiscordNotificationService(
    Func<ScanSettings> settingsProvider, Func<string?> webhookUrlProvider,
    ILogger<DiscordNotificationService> logger, ActivityLogRepository activityLog,
    DiscordBotService bot)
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

    // A DM channel id is stable for a given (bot, user) pair — cache it so repeated test sends
    // don't re-open the channel every time. Keyed on the token too (not just the user id):
    // resetting a leaked bot token used to leave the old bot's channel id cached, so every send
    // kept using the new token against a channel that belonged to the old bot and failed forever.
    private string? _cachedDmChannelId;
    private string? _cachedDmUserId;
    private string? _cachedDmToken;

    public Task NotifyOpportunityAsync(Listing listing, ProfitBreakdown profit, string? marketplaceEmojiTag = null) =>
        DispatchWebhookAsync(DiscordEmbedFormatter.ForOpportunity(listing, profit, CurrentCurrencySymbol(), marketplaceEmojiTag));

    public Task NotifyWatchlistAsync(string watchLabel, Listing listing, ProfitBreakdown profit, string? marketplaceEmojiTag = null) =>
        DispatchWebhookAsync(DiscordEmbedFormatter.ForWatchlist(watchLabel, listing, profit, CurrentCurrencySymbol(), marketplaceEmojiTag));

    public Task NotifyPendingApprovalAsync(PurchaseEntity purchase) =>
        DispatchWebhookAsync(DiscordEmbedFormatter.ForPurchase(
            "Pending Purchase Approval", DiscordEmbedFormatter.ColorOrange, purchase, CurrentCurrencySymbol()));

    public Task NotifyPurchaseCompletedAsync(PurchaseEntity purchase, bool simulated) =>
        DispatchWebhookAsync(DiscordEmbedFormatter.ForPurchase(
            simulated ? "Purchase Completed (Simulation)" : "Purchase Completed",
            DiscordEmbedFormatter.ColorGreen, purchase, CurrentCurrencySymbol()));

    public Task NotifyPurchaseFailedAsync(PurchaseEntity purchase, string? reason) =>
        DispatchWebhookAsync(DiscordEmbedFormatter.ForPurchase(
            "Purchase Failed", DiscordEmbedFormatter.ColorRed, purchase, CurrentCurrencySymbol(), reason ?? "See the Activity Log"));

    public Task NotifyApiErrorAsync(string message) =>
        DispatchWebhookAsync(DiscordEmbedFormatter.ForApiError(message));

    /// <summary>Sends a test embed to the webhook URL currently typed in the form (not
    /// necessarily saved yet), so it can be verified before relying on it.</summary>
    public async Task<(bool Ok, string Message)> TestWebhookAsync(string url)
    {
        if (!IsValidWebhookUrl(url)) return (false, "enter a valid https:// webhook URL first");
        var content = new EmbedContent("✅ Channel Connected", DiscordEmbedFormatter.ColorGreen,
            "Nice, this works. I'll post here when I find a good opportunity, a watchlist hit, or a " +
            "purchase result. You can turn any of that on or off from the Profile page.",
            [], null, null, DateTimeOffset.UtcNow);
        return await SendWebhookAsync(url, BuildWebhookPayload(content));
    }

    /// <summary>Sends a test DM using the bot token and user id currently typed in the form (not
    /// necessarily saved yet) via a one-off REST call — independent of DiscordBotService's
    /// persistent gateway connection, so a not-yet-saved token can be checked without touching
    /// (or needing to restart) whatever bot connection is already live.</summary>
    public async Task<(bool Ok, string Message)> TestDmAsync(string botToken, string userId)
    {
        if (string.IsNullOrWhiteSpace(botToken)) return (false, "enter a bot token first");
        if (!IsValidUserId(userId)) return (false, "enter a valid Discord user ID first");

        var (channelId, error) = await OpenDmChannelAsync(botToken, userId);
        if (channelId is null) return (false, error ?? "could not open a DM channel");

        var pingLine = bot.LatencyMs is { } ms ? $"\n\n📶 Ping: {ms}ms" : "";
        var content = new EmbedContent("✅ Direct Messages Connected", DiscordEmbedFormatter.ColorGreen,
            "Nice, this works. I'll message you here when I find something worth buying, need a purchase " +
            "approved, or just want to check in. You can turn any of that on or off from the Profile page." + pingLine,
            [], null, null, DateTimeOffset.UtcNow);
        return await SendDmMessageAsync(botToken, channelId, BuildWebhookPayload(content));
    }

    // Discord embeds render the marketplace-native USD amount. The desktop UI converts to the
    // user display currency via FxRateService, but the embed formatter builds its own strings from
    // raw USD decimals, so passing a non-USD symbol here would label dollars with the wrong unit —
    // the exact defect FX conversion was added to remove. USD until conversion is threaded through
    // the formatter itself.
    private static string CurrentCurrencySymbol() => DiscordEmbedFormatter.CurrencySymbol("USD");

    private async Task DispatchWebhookAsync(EmbedContent content)
    {
        // Every path below already catches its own expected failure modes (HTTP errors, 429s,
        // unreachable Discord); this outer guard exists only for the unexpected ones — e.g.
        // a locked/corrupt secrets.dat. Every caller fire-and-forgets this method
        // (`_ = _discord.NotifyXAsync(...)`), so anything escaping here becomes an unobserved
        // task exception and the notification silently vanishes with no trace anywhere.
        try
        {
            var settings = settingsProvider();
            var webhookUrl = webhookUrlProvider();
            if (!settings.DiscordNotificationsEnabled || !IsValidWebhookUrl(webhookUrl)) return;

            var (ok, message) = await SendWebhookAsync(webhookUrl!, BuildWebhookPayload(content));
            if (!ok) await ReportFailureAsync($"webhook: {message}");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Discord webhook dispatch failed unexpectedly");
            await ReportFailureAsync($"unexpected error ({ex.GetType().Name})");
        }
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

    private static object BuildWebhookPayload(EmbedContent content)
    {
        var fields = content.Fields.Select(f => new { name = f.Name, value = f.Value, inline = f.Inline }).ToArray();

        var payload = new Dictionary<string, object?>
        {
            ["embeds"] = new[]
            {
                new
                {
                    author = new { name = "Orbit" },
                    title = content.Title,
                    description = content.Description,
                    url = content.Url,
                    thumbnail = content.ThumbnailUrl is null ? null : new { url = content.ThumbnailUrl },
                    color = content.Color,
                    fields,
                    footer = new { text = DiscordFooter.Text },
                    timestamp = content.Timestamp.ToString("o"),
                },
            },
        };

        // Never the raw steam:// inspect link itself — Discord's Components API rejects
        // non-http(s)/discord URLs on a Link button outright. The redirect page hands off to it
        // from the browser instead; a Link button needs no interactions endpoint at all, so a
        // bare webhook (which can't receive interactions) can still safely carry one.
        if (content.InspectUrl is not null)
        {
            payload["components"] = new object[]
            {
                new
                {
                    type = 1,
                    components = new object[]
                    {
                        new { type = 2, style = 5, label = "Inspect", url = DiscordEmbedFormatter.BuildInspectRedirectUrl(content.InspectUrl), emoji = new { name = "🔍" } },
                    },
                },
            };
        }

        return payload;
    }

    private static bool IsValidWebhookUrl(string? url) =>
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
}
