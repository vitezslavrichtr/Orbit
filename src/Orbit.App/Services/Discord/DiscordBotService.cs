using System.Collections.Concurrent;
using System.Threading.Channels;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;
using Orbit.Security;

namespace Orbit.App.Services.Discord;

public enum DiscordConnectionState { Disconnected, Connecting, Connected }

/// <summary>
/// Owns Orbit's persistent Discord bot: a single gateway connection kept alive for as long as
/// Orbit itself is running, auto-reconnecting through Discord.Net's own gateway client, exposing
/// slash commands (DiscordCommandModule) and DM delivery (with Approve/Reject buttons for pending
/// purchases) to the rest of the app. Outbound DMs go through an in-memory queue so a message
/// enqueued while disconnected is simply held until the gateway reconnects, then sent in order —
/// nothing is dropped on a transient outage.
///
/// Designed around a single configured recipient (ScanSettings.DiscordUserId) today, but every
/// DM-sending path takes/enqueues a request rather than assuming "the" user, so adding multiple
/// recipients later is a matter of fanning out EnqueueDmAsync, not a redesign.
/// </summary>
public sealed class DiscordBotService : IAsyncDisposable
{
    private readonly SecretVault _vault;
    private readonly ILogger<DiscordBotService> _logger;
    private readonly ActivityLogRepository _activityLog;
    private readonly AppSettingsService _settings;
    private readonly ScanRunRepository _scanRunRepository;
    private readonly StatisticsService _statisticsService;
    private readonly IServiceProvider _serviceProvider;

    private readonly DiscordSocketClient _client;
    private readonly InteractionService _interactions;

    // Bounded so a prolonged gateway outage (revoked token, days offline) can't grow the queue
    // without limit on a process meant to run for days. DropOldest keeps WriteAsync non-blocking
    // (callers never await backpressure) and discards the stalest queued DM once full — the
    // periodic loops below also skip enqueuing while disconnected, so in practice the cap is a
    // belt-and-suspenders ceiling, not something normal operation ever approaches.
    private readonly Channel<DiscordDmRequest> _outbox = Channel.CreateBounded<DiscordDmRequest>(
        new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly ConcurrentDictionary<int, PendingApproval> _pendingApprovals = new();
    private readonly ConcurrentDictionary<string, PendingOpportunity> _pendingOpportunities = new();

    private CancellationTokenSource? _lifetimeCts;
    private Task? _drainTask;
    private Task? _sweepTask;
    private Task? _heartbeatTask;
    private Task? _dailySummaryTask;
    private DateTimeOffset _connectedAtUtc;
    private DateTimeOffset _lastHeartbeatAtUtc;
    private bool _modulesRegistered;

    public DiscordConnectionState State { get; private set; } = DiscordConnectionState.Disconnected;

    public event EventHandler<DiscordConnectionState>? ConnectionStateChanged;

    private sealed record PendingApproval(IUserMessage Message, DateTimeOffset ExpiresAt);

    /// <summary>A "Buy Now" opportunity waiting on a Discord click — the Listing snapshot from the
    /// moment the alert was sent, kept only in memory (never persisted, since no PurchaseEntity
    /// exists yet). Pricing is deliberately NOT cached here: TryPurchaseCandidateAsync always
    /// recomputes it fresh at click time rather than trusting however old this snapshot is. Keyed
    /// by a process-scoped GUID (not a restart-resetting counter) specifically so an old, still-
    /// live button from a previous run can never resolve to a different, unrelated opportunity
    /// after a restart — if Orbit restarts before the button is clicked, the token simply won't
    /// resolve at all, and the handler reports the alert as expired.</summary>
    internal sealed record PendingOpportunity(Listing Listing, IUserMessage Message, DateTimeOffset ExpiresAt);

    public DiscordBotService(
        SecretVault vault, ILogger<DiscordBotService> logger, ActivityLogRepository activityLog,
        AppSettingsService settings, ScanRunRepository scanRunRepository, StatisticsService statisticsService,
        IServiceProvider serviceProvider)
    {
        _vault = vault;
        _logger = logger;
        _activityLog = activityLog;
        _settings = settings;
        _scanRunRepository = scanRunRepository;
        _statisticsService = statisticsService;
        _serviceProvider = serviceProvider;

        _client = new DiscordSocketClient(new DiscordSocketConfig
        {
            GatewayIntents = GatewayIntents.Guilds | GatewayIntents.DirectMessages,
            LogLevel = LogSeverity.Warning,
        });
        _interactions = new InteractionService(_client);

        _client.Log += OnClientLogAsync;
        _client.Ready += OnReadyAsync;
        _client.Connected += OnConnectedAsync;
        _client.Disconnected += OnDisconnectedAsync;
        _client.InteractionCreated += OnInteractionCreatedAsync;

        // Discord.Net.Interactions does NOT throw when a command handler faults — it catches
        // that internally and reports it through this event instead, with IResult.IsSuccess
        // false. The try/catch around ExecuteCommandAsync in OnInteractionCreatedAsync only
        // catches failures BEFORE a module method even starts running (e.g. module construction);
        // a throw from inside /status, /pause, etc. would only ever surface here. Without this
        // subscription, that case was a pure black box — Discord just shows the user "The
        // application did not respond" with zero trace of why anywhere in Orbit.
        _interactions.SlashCommandExecuted += OnSlashCommandExecutedAsync;
        // Same reasoning as the slash-command handler above, but for BUTTONS — and this one matters
        // more, because the button handlers include the real-money Buy Now / Approve paths. A throw
        // inside one of those (after DeferAsync) is caught internally by Discord.Net.Interactions and
        // reported ONLY through this event; without it, a failed purchase-confirmation click would be
        // a complete black box (Discord shows the user a spinner that never resolves, nothing logged).
        _interactions.ComponentCommandExecuted += OnComponentCommandExecutedAsync;
    }

    /// <summary>No-ops if no bot token is configured yet — the bot is entirely optional, and a
    /// fresh install has nothing to log in with.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        // Every branch below now writes to the Activity Log, not just ILogger (which only reaches
        // a Debug listener — invisible in the published build with no attached debugger). Without
        // this, a startup failure here was completely silent: the status pill just stayed on
        // "Disconnected" forever with no trace anywhere of why.
        if (_lifetimeCts is not null)
        {
            await _activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Discord bot StartAsync called again while already started — ignored.", ct);
            return;
        }

        var token = _vault.GetSecret(CredentialKeys.DiscordBotToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            await _activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Discord bot not started: no bot token configured.", ct);
            return;
        }

        await _activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Discord bot starting: logging in to the gateway...", ct);

        try
        {
            if (!_modulesRegistered)
            {
                await _interactions.AddModuleAsync<DiscordCommandModule>(_serviceProvider);
                _modulesRegistered = true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to register Discord command modules");
            await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed, $"Discord bot could not register its command modules: {ex.Message}", ct);
            return;
        }

        _lifetimeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        SetState(DiscordConnectionState.Connecting);

        try
        {
            await _client.LoginAsync(TokenType.Bot, token);
            await _client.StartAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Discord bot failed to start");
            SetState(DiscordConnectionState.Disconnected);
            await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed, $"Discord bot could not connect: {ex.Message}", ct);
            _lifetimeCts.Dispose();
            _lifetimeCts = null;
            return;
        }

        await _activityLog.LogAsync(ActivityEventType.DiscordInteraction,
            "Discord bot gateway login succeeded — waiting for the Ready event (slash commands register once that fires).", ct);

        var lifetimeToken = _lifetimeCts.Token;
        _connectedAtUtc = DateTimeOffset.UtcNow;
        _lastHeartbeatAtUtc = _connectedAtUtc;
        // Task.Run so these loops run on the thread pool rather than capturing whatever context
        // called StartAsync (the WPF UI thread, since OnStartup fires this). That keeps StopAsync's
        // `await task` at exit from depending on the UI thread — which OnExit blocks — so shutdown
        // can't deadlock the same way the scan loop otherwise would.
        _drainTask = Task.Run(() => DrainOutboxAsync(lifetimeToken));
        _sweepTask = Task.Run(() => SweepExpiredApprovalsAsync(lifetimeToken));
        _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(lifetimeToken));
        _dailySummaryTask = Task.Run(() => DailySummaryLoopAsync(lifetimeToken));
    }

    public async Task StopAsync()
    {
        if (_lifetimeCts is null) return;
        _lifetimeCts.Cancel();

        foreach (var task in new[] { _drainTask, _sweepTask, _heartbeatTask, _dailySummaryTask })
        {
            if (task is null) continue;
            // Swallow ALL exceptions, not just cancellation: a loop that previously faulted must not
            // rethrow here and skip LogoutAsync/StopAsync for the remaining tasks. ConfigureAwait so
            // teardown never needs the UI thread OnExit has blocked.
            try { await task.ConfigureAwait(false); } catch { /* task is terminal either way */ }
        }

        try
        {
            await _client.LogoutAsync().ConfigureAwait(false);
            await _client.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while stopping Discord bot");
        }

        SetState(DiscordConnectionState.Disconnected);
        _lifetimeCts.Dispose();
        _lifetimeCts = null;
    }

    /// <summary>Queues a plain notification DM. Held in memory until the bot is connected —
    /// nothing is sent (or lost) while offline.</summary>
    public ValueTask EnqueueDmAsync(EmbedContent embed) =>
        _outbox.Writer.WriteAsync(new DiscordDmRequest(embed, null));

    /// <summary>Queues a pending-purchase DM with Approve/Reject buttons and starts its
    /// auto-expiry countdown once it's actually sent.</summary>
    public ValueTask EnqueueApprovalDmAsync(EmbedContent embed, int purchaseId) =>
        _outbox.Writer.WriteAsync(new DiscordDmRequest(embed, purchaseId));

    /// <summary>Queues an Opportunity Found / Watchlist Hit DM with Buy Now / Dismiss buttons —
    /// the listing hasn't necessarily gone through PurchaseExecutor yet (it may have been capped
    /// or skipped by the auto pipeline), so clicking Buy Now re-runs it through
    /// <see cref="ScanEngine.TryPurchaseCandidateAsync"/> from scratch, pricing included.</summary>
    public ValueTask EnqueueOpportunityDmAsync(EmbedContent embed, Listing listing) =>
        _outbox.Writer.WriteAsync(new DiscordDmRequest(embed, null, listing));

    private async Task DrainOutboxAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var request in _outbox.Reader.ReadAllAsync(ct))
            {
                // A request enqueued mid-outage just waits here — no special resume logic needed,
                // this loop is the resume logic: it keeps polling connection state and, once
                // Connected, drains whatever built up in order.
                while (State != DiscordConnectionState.Connected)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                }

                try
                {
                    await SendDmAsync(request, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to deliver a queued Discord DM");
                    await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed,
                        $"Discord bot could not deliver a DM: {ex.Message}", ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // expected on stop
        }
    }

    private async Task SendDmAsync(DiscordDmRequest request, CancellationToken ct)
    {
        var userIdRaw = _settings.ScanSettings.DiscordUserId;
        if (!ulong.TryParse(userIdRaw, out var userId))
        {
            _logger.LogWarning("Discord DM skipped: no valid Discord user ID configured.");
            return;
        }

        var options = new RequestOptions { CancelToken = ct };
        var user = await _client.Rest.GetUserAsync(userId, options);
        if (user is null)
        {
            await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed,
                "Discord bot could not resolve the configured Discord user ID — check it on the Profile page.", ct);
            return;
        }

        var dm = await user.CreateDMChannelAsync(options);
        var (authorName, authorIconUrl) = ResolveLogoAuthor();
        var embed = request.Embed.ToDiscordEmbed(authorName, authorIconUrl);

        MessageComponent? components = null;
        string? opportunityToken = null;

        if (request.ApprovalPurchaseId is { } purchaseId)
        {
            var builder = new ComponentBuilder()
                .WithButton("Approve", $"orbit_approve:{purchaseId}", ButtonStyle.Success, emote: new Emoji("✅"))
                .WithButton("Reject", $"orbit_reject:{purchaseId}", ButtonStyle.Danger, emote: new Emoji("❌"));
            AddInspectButton(builder, request.Embed);
            components = builder.Build();
        }
        else if (request.BuyNowListing is not null)
        {
            // A GUID, not an incrementing counter: the counter resets to 0 on every restart, so an
            // old still-live button from a previous run could resolve to a brand-new, unrelated
            // opportunity that happened to get the same small number reused after restart —
            // buying the wrong item. A process-scoped GUID makes that collision practically
            // impossible regardless of restarts.
            opportunityToken = Guid.NewGuid().ToString("N");
            var builder = new ComponentBuilder()
                .WithButton("Buy Now", $"orbit_buynow:{opportunityToken}", ButtonStyle.Success, emote: new Emoji("🛒"))
                .WithButton("Dismiss", $"orbit_dismiss:{opportunityToken}", ButtonStyle.Danger, emote: new Emoji("❌"));
            AddInspectButton(builder, request.Embed);
            components = builder.Build();
        }

        var message = await dm.SendMessageAsync(embed: embed, components: components, options: options);

        if (request.ApprovalPurchaseId is { } id)
        {
            var timeoutMinutes = Math.Max(1, _settings.ScanSettings.DiscordApprovalTimeoutMinutes);
            _pendingApprovals[id] = new PendingApproval(message, DateTimeOffset.UtcNow + TimeSpan.FromMinutes(timeoutMinutes));
        }
        else if (opportunityToken is { } token && request.BuyNowListing is { } opportunityListing)
        {
            var timeoutMinutes = Math.Max(1, _settings.ScanSettings.DiscordApprovalTimeoutMinutes);
            _pendingOpportunities[token] = new PendingOpportunity(
                opportunityListing, message, DateTimeOffset.UtcNow + TimeSpan.FromMinutes(timeoutMinutes));
        }
    }

    /// <summary>Adds an Inspect button pointing at the redirect page (never the raw steam://
    /// inspect link itself, which Discord's Components API rejects outright — see
    /// DiscordEmbedFormatter.BuildInspectRedirectUrl). Only added when the listing actually has
    /// an inspect link; a listing without one just gets no button, same as before.</summary>
    private static void AddInspectButton(ComponentBuilder builder, EmbedContent embed)
    {
        if (embed.InspectUrl is null) return;
        builder.WithButton("Inspect", style: ButtonStyle.Link, url: DiscordEmbedFormatter.BuildInspectRedirectUrl(embed.InspectUrl), emote: new Emoji("🔍"));
    }

    /// <summary>Registers a fresh pending opportunity for an already-sent message — used when a
    /// Buy Now attempt gets blocked or fails and the resulting "Not Purchased" card gets its own
    /// Retry button: the original token was already consumed by the click that got us here, so
    /// Retry needs a new one to attach to the same message.</summary>
    internal string RegisterPendingOpportunity(Listing listing, IUserMessage message)
    {
        var token = Guid.NewGuid().ToString("N");
        var timeoutMinutes = Math.Max(1, _settings.ScanSettings.DiscordApprovalTimeoutMinutes);
        _pendingOpportunities[token] = new PendingOpportunity(listing, message, DateTimeOffset.UtcNow + TimeSpan.FromMinutes(timeoutMinutes));
        return token;
    }

    /// <summary>Atomically claims a pending "Buy Now" opportunity — the first click (or the
    /// expiry sweep) to touch a given token wins; a rapid double-click on the same button only
    /// ever triggers one purchase attempt.</summary>
    internal bool TryTakePendingOpportunity(string token, out PendingOpportunity? opportunity) =>
        _pendingOpportunities.TryRemove(token, out opportunity);

    /// <summary>Looks up a custom emoji by name (case-insensitive, ignoring separators —
    /// "CSFloat", "CS Float" and "cs-float" all match) across every guild this bot is currently a
    /// member of. Falls back to the given text/emoji if the user hasn't uploaded a matching one
    /// yet (or the bot isn't connected at all) — self-heals the moment they add it, no restart
    /// needed.</summary>
    public string ResolveEmojiTag(string emojiName, string fallback)
    {
        var wanted = Normalize(emojiName);
        foreach (var guild in _client.Guilds)
        {
            var match = guild.Emotes.FirstOrDefault(e => Normalize(e.Name) == wanted);
            if (match is not null) return match.Animated ? $"<a:{match.Name}:{match.Id}>" : $"<:{match.Name}:{match.Id}>";
        }
        return fallback;
    }

    /// <summary>Marketplace-specific emoji for alert titles (e.g. a listing's own source), with a
    /// generic Unicode fallback per marketplace until the user uploads one named after it.</summary>
    public string ResolveMarketplaceEmojiTag(Marketplace marketplace) =>
        ResolveEmojiTag(marketplace.ToString(), FallbackEmoji(marketplace));

    /// <summary>Orbit's own brand mark for the embed author line. Embed AUTHOR fields render
    /// only plain text, not emoji tags — a raw "&lt;:name:id&gt;" tag shows up as literal text
    /// there, confirmed by testing this live. So once a custom emoji named "Orbit" exists on a
    /// server the bot is in, its CDN image is used as the author ICON with the name left blank
    /// (icon-only — a zero-width space, since Discord requires a non-empty name), rather than
    /// ever embedding broken tag text. Falls back to the plain word "Orbit" with no icon until
    /// one is uploaded.</summary>
    public (string Name, string? IconUrl) ResolveLogoAuthor()
    {
        const string zeroWidthSpace = "\u200b";
        var wanted = Normalize("Orbit");
        foreach (var guild in _client.Guilds)
        {
            var match = guild.Emotes.FirstOrDefault(e => Normalize(e.Name) == wanted);
            if (match is not null) return (zeroWidthSpace, match.Url);
        }
        return ("Orbit", null);
    }

    /// <summary>Current gateway heartbeat latency in milliseconds, or null while disconnected.</summary>
    public int? LatencyMs => State == DiscordConnectionState.Connected ? _client.Latency : null;

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string FallbackEmoji(Marketplace marketplace) => marketplace switch
    {
        Marketplace.CSFloat => "🔷",
        Marketplace.Waxpeer => "🕯️",
        Marketplace.Skinport => "⛴️",
        Marketplace.CsMarketApi => "🏬",
        Marketplace.PriceEmpire => "👑",
        _ => "🛒",
    };

    private async Task SweepExpiredApprovalsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); }
            catch (OperationCanceledException) { break; }

            var now = DateTimeOffset.UtcNow;
            foreach (var (purchaseId, pending) in _pendingApprovals)
            {
                if (pending.ExpiresAt > now) continue;
                if (!_pendingApprovals.TryRemove(purchaseId, out _)) continue;

                // The whole per-entry body — not just the Discord edit — is caught here. A
                // transient failure logging ONE expired entry (e.g. SQLite momentarily busy) must
                // not escape this foreach: an uncaught throw would kill _sweepTask for the rest of
                // the process's life, silently disabling expiry for every other pending entry
                // (now and in the future) with no visible symptom beyond "buttons never expire."
                try
                {
                    try
                    {
                        await pending.Message.ModifyAsync(m =>
                        {
                            m.Content = "This approval request expired without a response.";
                            m.Components = new ComponentBuilder().Build();
                        });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to edit an expired Discord approval message");
                    }

                    await _activityLog.LogAsync(ActivityEventType.PurchaseApprovalBlocked,
                        $"Discord approval request for purchase #{purchaseId} expired without a response.", ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to process an expired Discord approval");
                }
            }

            foreach (var (token, pending) in _pendingOpportunities)
            {
                if (pending.ExpiresAt > now) continue;
                if (!_pendingOpportunities.TryRemove(token, out _)) continue;

                try
                {
                    try
                    {
                        await pending.Message.ModifyAsync(m =>
                        {
                            m.Content = "This opportunity expired without a response.";
                            m.Components = new ComponentBuilder().Build();
                        });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to edit an expired Discord opportunity message");
                    }

                    await _activityLog.LogAsync(ActivityEventType.DiscordInteraction,
                        $"Discord Buy Now opportunity for {pending.Listing.SkinName} expired without a response.", ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to process an expired Discord opportunity");
                }
            }
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var intervalMinutes = Math.Max(5, _settings.ScanSettings.DiscordHeartbeatIntervalMinutes);
            try { await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), ct); }
            catch (OperationCanceledException) { break; }

            // Guard the whole body (not just the Delay): a single transient DB error from
            // GetSinceAsync must skip ONE heartbeat, not fault the task and silently kill the
            // heartbeat — the one signal that tells the user an unattended bot is still alive — for
            // the rest of the process's life. Mirrors SweepExpiredApprovalsAsync's per-iteration guard.
            try
            {
                if (!_settings.ScanSettings.DiscordHeartbeatEnabled || !_settings.ScanSettings.DiscordDmEnabled) continue;
                // A heartbeat is a "right now" liveness ping; queuing it while offline only to flush a
                // stale flood on reconnect is worse than skipping it.
                if (State != DiscordConnectionState.Connected) continue;

                var since = _lastHeartbeatAtUtc;
                _lastHeartbeatAtUtc = DateTimeOffset.UtcNow;
                var runs = await _scanRunRepository.GetSinceAsync(since.UtcDateTime, ct);

                var embed = DiscordEmbedFormatter.ForHeartbeat(
                    DateTimeOffset.UtcNow - _connectedAtUtc, runs.Count, runs.Sum(r => r.Matched), runs.Sum(r => r.Purchased));
                await EnqueueDmAsync(embed);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Heartbeat iteration failed; skipping one heartbeat");
                await SafeLogAsync(ActivityEventType.NotificationDeliveryFailed,
                    $"Discord heartbeat skipped due to a transient error: {ex.Message}");
            }
        }
    }

    /// <summary>Fires roughly once every 24h of continuous bot uptime rather than at a fixed
    /// clock time — simpler, and "daily" only needs to mean "about once a day," not midnight-exact.</summary>
    private async Task DailySummaryLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromHours(24), ct); }
            catch (OperationCanceledException) { break; }

            // Same per-iteration guard as the heartbeat: a transient StatisticsService/DB failure
            // must skip one summary, not silently kill the daily-summary loop forever.
            try
            {
                if (!_settings.ScanSettings.DiscordDailySummaryEnabled || !_settings.ScanSettings.DiscordDmEnabled) continue;
                if (State != DiscordConnectionState.Connected) continue;

                var today = await _statisticsService.BuildAsync(StatsPeriod.Today, ct);
                var symbol = DiscordEmbedFormatter.CurrencySymbol("USD"); // see NotificationCoordinator.CurrencySymbol
                await EnqueueDmAsync(DiscordEmbedFormatter.ForDailySummary(today, symbol));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Daily summary iteration failed; will retry next cycle");
                await SafeLogAsync(ActivityEventType.NotificationDeliveryFailed,
                    $"Discord daily summary skipped due to a transient error: {ex.Message}");
            }
        }
    }

    /// <summary>Activity-log write that can't itself throw — used from the periodic loops' catch
    /// handlers, where the DB may be exactly what just failed and a throwing log would re-kill the
    /// very loop the catch is trying to keep alive.</summary>
    private async Task SafeLogAsync(ActivityEventType type, string message)
    {
        try { await _activityLog.LogAsync(type, message); }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to write an activity-log entry"); }
    }

    private bool _slashCommandsRegistered;

    private async Task OnReadyAsync()
    {
        // Ready fires again after every full gateway reconnect, but GLOBAL commands persist on
        // Discord's side once registered — re-POSTing them on every reconnect is a wasted (and
        // rate-limited) call. Register once per process; the flag is only set on success, so a
        // failed first attempt still retries on the next Ready.
        if (_slashCommandsRegistered) return;
        try
        {
            var commands = await _interactions.RegisterCommandsGloballyAsync();
            _slashCommandsRegistered = true;
            _logger.LogInformation("Discord slash commands registered.");
            // The ILogger calls above only reach a Debug-output listener — invisible in the
            // published build with no attached debugger. This is the only place a registration
            // failure (or a silent zero-commands result) would ever be visible to the user.
            await _activityLog.LogAsync(ActivityEventType.DiscordInteraction,
                $"Discord slash commands registered globally ({commands.Count}: {string.Join(", ", commands.Select(c => "/" + c.Name))}). " +
                "First-time global registration can take Discord itself up to ~1 hour to propagate to your client.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to register Discord slash commands");
            await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed,
                $"Discord slash command registration failed: {ex.Message}");
        }
    }

    private Task OnConnectedAsync()
    {
        SetState(DiscordConnectionState.Connected);
        return Task.CompletedTask;
    }

    private Task OnDisconnectedAsync(Exception ex)
    {
        // Discord.Net's own gateway client reconnects automatically — this is purely for
        // surfacing status to the UI, not a manual retry loop.
        _logger.LogWarning(ex, "Discord gateway disconnected — reconnecting automatically");
        SetState(DiscordConnectionState.Connecting);
        return Task.CompletedTask;
    }

    private async Task OnInteractionCreatedAsync(SocketInteraction interaction)
    {
        try
        {
            var context = new SocketInteractionContext(_client, interaction);
            await _interactions.ExecuteCommandAsync(context, _serviceProvider);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Discord interaction handling failed");
            await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed,
                $"Discord interaction dispatch failed before the command could run: {ex.Message}");
        }
    }

    private async Task OnSlashCommandExecutedAsync(SlashCommandInfo command, IInteractionContext context, IResult result)
    {
        if (result.IsSuccess) return;

        _logger.LogWarning("Discord slash command /{Command} failed: {Error} — {Reason}", command.Name, result.Error, result.ErrorReason);
        await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed,
            $"Discord slash command /{command.Name} failed ({result.Error}): {result.ErrorReason}");
    }

    private async Task OnComponentCommandExecutedAsync(ComponentCommandInfo command, IInteractionContext context, IResult result)
    {
        if (result.IsSuccess) return;

        _logger.LogWarning("Discord button '{Command}' failed: {Error} — {Reason}", command.Name, result.Error, result.ErrorReason);
        await _activityLog.LogAsync(ActivityEventType.NotificationDeliveryFailed,
            $"Discord button interaction '{command.Name}' failed ({result.Error}): {result.ErrorReason}");
    }

    private Task OnClientLogAsync(LogMessage message)
    {
        if (message.Exception is not null)
            _logger.LogWarning(message.Exception, "Discord.Net [{Source}]: {Message}", message.Source, message.Message);
        else
            _logger.LogDebug("Discord.Net [{Source}]: {Message}", message.Source, message.Message);
        return Task.CompletedTask;
    }

    private void SetState(DiscordConnectionState state)
    {
        if (State == state) return;
        State = state;
        ConnectionStateChanged?.Invoke(this, state);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _client.Dispose();
    }
}

public sealed record DiscordDmRequest(EmbedContent Embed, int? ApprovalPurchaseId, Listing? BuyNowListing = null);
