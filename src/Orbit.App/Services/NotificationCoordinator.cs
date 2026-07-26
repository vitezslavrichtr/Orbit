using System.Collections.Concurrent;
using System.Windows.Threading;
using Orbit.App.Services.Discord;
using Orbit.Core;
using Orbit.Engine;

namespace Orbit.App.Services;

/// <summary>
/// Listens to scan-engine events and routes them to Windows notifications, sound alerts, the
/// Discord webhook, and the Discord bot's DM queue, according to the user's notification
/// settings. Desktop notifications are delivered via a tray NotifyIcon balloon — on Windows 10+
/// these render as standard toast notifications in the Action Center, with no packaging identity
/// required. All Discord sends are fire-and-forget (webhook) or enqueue-and-return (bot DM): the
/// scan loop is never slowed down by either channel.
///
/// This also owns the tray icon's minimize-to-tray behavior: closing the main window hides it
/// instead of exiting (so the background scanner keeps running), left-clicking the tray icon
/// restores it, and right-clicking shows a custom <see cref="TrayMenuWindow"/> — styled 1:1 from
/// the Figma tray-menu design — with the only real way to quit.
/// </summary>
public sealed class NotificationCoordinator : IDisposable
{
    private readonly ScanEngine _engine;
    private readonly AppSettingsService _settings;
    private readonly DiscordNotificationService _discord;
    private readonly DiscordBotService _bot;
    private readonly Dispatcher _dispatcher;
    private readonly System.Windows.Forms.NotifyIcon _trayIcon;

    // A broken marketplace can error on every cycle; without a cooldown that becomes a wall of
    // identical alerts (there's no natural "distinct item" key for an API error the way there is
    // for a listing). One alert per window here.
    private static readonly TimeSpan ApiErrorCooldown = TimeSpan.FromSeconds(60);
    private DateTime _lastApiErrorAlertUtc = DateTime.MinValue;

    // Opportunity alerts are deduplicated per listing+price (same convention ScanEngine uses for
    // snapshots), NOT by a global time window — a global cooldown meant that once a scan matched
    // several listings at once, only the very first ever got a notification and every other
    // genuinely distinct match inside the window was silently dropped, which defeats the point of
    // "notify on every match." A still-active listing at an unchanged price won't re-notify every
    // scan cycle; a new listing (or the same one re-listed at a different price) will. Trimmed
    // past a size bound so a session running for days/weeks doesn't grow this unbounded — a false
    // re-notification after a trim is harmless, unlike a false silence.
    private readonly ConcurrentDictionary<string, byte> _notifiedListingKeys = new();
    private const int MaxTrackedListingKeys = 5000;

    private bool _firstHideNoticeShown;

    /// <summary>Raised when the user left-clicks the tray icon or picks "Open Orbit" — the
    /// window should be restored and brought to the front.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>Raised when the user picks "Exit" from the tray context menu — the app should
    /// actually shut down rather than hide.</summary>
    public event EventHandler? ExitRequested;

    public NotificationCoordinator(ScanEngine engine, AppSettingsService settings, DiscordNotificationService discord, DiscordBotService bot)
    {
        _engine = engine;
        _settings = settings;
        _discord = discord;
        _bot = bot;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "Orbit",
            Visible = true,
        };
        // No ContextMenuStrip: the native menu can't reproduce the Figma design (rounded card,
        // custom divider, Manrope type), so right-click opens a borderless WPF popup instead. A
        // left click restores the window, matching the Discord/Steam-style tray convention.
        _trayIcon.MouseUp += (_, args) =>
        {
            if (args.Button == System.Windows.Forms.MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty);
            else if (args.Button == System.Windows.Forms.MouseButtons.Right) ShowTrayMenu();
        };
        // Clicking the toast itself (e.g. "open Orbit to approve") should restore the window —
        // otherwise the user has to go hunt for the tray icon after being told to open Orbit.
        _trayIcon.BalloonTipClicked += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        engine.ListingEvaluated += OnListingEvaluated;
        engine.PurchaseOccurred += OnPurchaseOccurred;
        engine.ScanError += OnScanError;
        engine.WatchlistAlertRaised += OnWatchlistAlert;
    }

    /// <summary>
    /// Closing the window only hides it — Orbit keeps running in the tray either way, but
    /// nothing ever told a first-time user that. Call once, right before the first Hide(); a
    /// no-op every time after. The wording checks IsRunning at the moment it's shown, since it
    /// used to claim scanning was ongoing even when the scanner was stopped/paused.
    /// </summary>
    public void ShowFirstHideNoticeOnce()
    {
        if (_firstHideNoticeShown) return;
        _firstHideNoticeShown = true;

        // Live + running is the one case where a hidden window keeps spending REAL money, so it gets
        // a modal the user has to dismiss rather than a toast — DesktopNotifications is a setting
        // they can switch off, and this particular surprise is not one they can afford to miss.
        // Every other case stays a toast, which is proportionate to "it's idling in the tray".
        if (_engine.IsRunning && _settings.SafetySettings.TradeMode == TradeMode.Live)
        {
            _dispatcher.Invoke(() => System.Windows.MessageBox.Show(
                "Orbit is minimised to the tray, not shut down — and it's scanning in LIVE mode, so it "
                + "can keep buying with real money while the window is closed.\n\n"
                + "To stop it: right-click the tray icon and choose Exit to quit for good, or reopen "
                + "Orbit and press the Emergency Stop to halt buying immediately.",
                "Orbit — still trading in Live mode",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning));
            return;
        }

        var body = _engine.IsRunning
            ? "It'll keep scanning in the background — right-click the tray icon to quit for good."
            : "It's just sitting in the tray for now — right-click the icon to quit for good.";
        ShowToast("Orbit's still here", body, playSound: false);
    }

    private void OnWatchlistAlert(object? sender, WatchlistAlertEventArgs e)
    {
        var emojiTag = _bot.ResolveMarketplaceEmojiTag(e.Listing.Marketplace);

        ShowToast("Watchlist hit",
            $"{e.Listing.SkinName} — {Money(e.Listing.ListedPrice)} ({FormatPercent(e.Profit.ProfitPercent)})", playSound: true);
        _ = _discord.NotifyWatchlistAsync(e.WatchLabel, e.Listing, e.Profit, emojiTag);

        if (_settings.ScanSettings.DiscordDmEnabled && _settings.ScanSettings.DiscordNotifyWatchlist)
        {
            _ = _bot.EnqueueOpportunityDmAsync(
                DiscordEmbedFormatter.ForWatchlist(e.WatchLabel, e.Listing, e.Profit, CurrencySymbol(), emojiTag),
                e.Listing);
        }
    }

    private void ShowTrayMenu() => _dispatcher.Invoke(() =>
    {
        var menu = new TrayMenuWindow();
        menu.OpenClicked += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        menu.ExitClicked += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
        menu.ShowNearCursor();
    });

    private static System.Drawing.Icon LoadAppIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/Assets/Icon/orbit.ico"));
        return new System.Drawing.Icon(resource!.Stream);
    }

    private void OnListingEvaluated(object? sender, ListingEvaluatedEventArgs e)
    {
        if (!e.MatchedFilter) return;

        // Discord used to fire unconditionally below even though the setting is named "Notify on
        // every match" — the noisiest channel was the one that couldn't be turned off.
        if (!_settings.ScanSettings.NotifyOnMatch) return;

        var key = $"{e.Listing.Id}:{e.Listing.ListedPrice}";
        if (!_notifiedListingKeys.TryAdd(key, 0)) return; // already notified this listing at this price

        if (_notifiedListingKeys.Count > MaxTrackedListingKeys) _notifiedListingKeys.Clear();

        var emojiTag = _bot.ResolveMarketplaceEmojiTag(e.Listing.Marketplace);

        ShowToast("Opportunity found",
            $"{e.Listing.SkinName} — {Money(e.Listing.ListedPrice)} ({FormatPercent(e.Profit.ProfitPercent)})",
            playSound: false);
        _ = _discord.NotifyOpportunityAsync(e.Listing, e.Profit, emojiTag);

        if (_settings.ScanSettings.DiscordDmEnabled)
        {
            _ = _bot.EnqueueOpportunityDmAsync(
                DiscordEmbedFormatter.ForOpportunity(e.Listing, e.Profit, CurrencySymbol(), emojiTag),
                e.Listing);
        }
    }

    private void OnPurchaseOccurred(object? sender, PurchaseEventArgs e)
    {
        var p = e.Purchase;
        var dmEnabled = _settings.ScanSettings.DiscordDmEnabled;
        var symbol = CurrencySymbol();

        switch (p.Status)
        {
            case PurchaseStatus.PendingConfirmation when e.Reason is { } blockReason:
                // A blocked approval (over a cap, emergency stop) — tell the user why the Approve
                // click didn't buy instead of leaving it looking like a dead button.
                ShowToast("Approval blocked", $"{p.SkinName}: {blockReason}", playSound: true);
                if (dmEnabled && _settings.ScanSettings.DiscordNotifyApprovalNeeded)
                {
                    _ = _bot.EnqueueDmAsync(DiscordEmbedFormatter.ForPurchase(
                        "Approval Blocked", DiscordEmbedFormatter.ColorRed, p, symbol, blockReason));
                }
                break;

            case PurchaseStatus.PendingConfirmation:
                ShowToast("Approval needed",
                    $"{p.SkinName} for {Money(p.PurchasePrice)} — open Orbit to approve", playSound: true);
                _ = _discord.NotifyPendingApprovalAsync(p);
                if (dmEnabled && _settings.ScanSettings.DiscordNotifyApprovalNeeded)
                {
                    _ = _bot.EnqueueApprovalDmAsync(
                        DiscordEmbedFormatter.ForPurchase("Pending Purchase Approval", DiscordEmbedFormatter.ColorOrange, p, symbol), p.Id);
                }
                break;

            case PurchaseStatus.Filled:
                ShowToast("Purchase complete",
                    $"Bought {p.SkinName} for {Money(p.PurchasePrice)}", playSound: true);
                _ = _discord.NotifyPurchaseCompletedAsync(p, simulated: false);
                if (dmEnabled && _settings.ScanSettings.DiscordNotifyPurchaseCompleted)
                {
                    _ = _bot.EnqueueDmAsync(DiscordEmbedFormatter.ForPurchase("Purchase Completed", DiscordEmbedFormatter.ColorGreen, p, symbol));
                }
                break;

            case PurchaseStatus.SimulatedFilled:
                ShowToast("Simulated purchase",
                    $"[SIM] Bought {p.SkinName} for {Money(p.PurchasePrice)}", playSound: true);
                _ = _discord.NotifyPurchaseCompletedAsync(p, simulated: true);
                if (dmEnabled && _settings.ScanSettings.DiscordNotifyPurchaseCompleted)
                {
                    _ = _bot.EnqueueDmAsync(DiscordEmbedFormatter.ForPurchase(
                        "Purchase Completed (Simulation)", DiscordEmbedFormatter.ColorGreen, p, symbol));
                }
                break;

            case PurchaseStatus.Failed:
                ShowToast("Purchase failed",
                    $"{p.SkinName}: {e.Reason ?? "see Activity Log"}", playSound: true);
                _ = _discord.NotifyPurchaseFailedAsync(p, e.Reason);
                if (dmEnabled && _settings.ScanSettings.DiscordNotifyPurchaseFailed)
                {
                    _ = _bot.EnqueueDmAsync(DiscordEmbedFormatter.ForPurchase(
                        "Purchase Failed", DiscordEmbedFormatter.ColorRed, p, symbol, e.Reason ?? "See the Activity Log"));
                }
                break;
        }
    }

    private void OnScanError(object? sender, ScanErrorEventArgs e)
    {
        var now = DateTime.UtcNow;
        if (now - _lastApiErrorAlertUtc < ApiErrorCooldown) return;
        _lastApiErrorAlertUtc = now;

        // Deliberately Discord-only: the dashboard status bar already points at the Activity
        // Log, and a toast per failing scan cycle would be pure noise.
        _ = _discord.NotifyApiErrorAsync(e.Message);

        if (_settings.ScanSettings.DiscordDmEnabled && _settings.ScanSettings.DiscordNotifyApiError)
        {
            _ = _bot.EnqueueDmAsync(DiscordEmbedFormatter.ForApiError(e.Message));
        }
    }

    // Discord embeds render the marketplace-native USD amount. The desktop UI converts to the
    // user display currency via FxRateService, but the embed formatter builds its own strings from
    // raw USD decimals, so passing a non-USD symbol here would label dollars with the wrong unit —
    // the exact defect FX conversion was added to remove. USD until conversion is threaded through
    // the formatter itself.
    private static string CurrencySymbol() => Currency.Symbol("USD");

    /// <summary>
    /// A toast amount WITH its unit. Every desktop notification used to render a bare "42.50" — no
    /// symbol at all — so the reader had no way to tell what the number was denominated in, and a
    /// user on a non-USD display currency saw a figure that matched neither the app nor their wallet.
    /// Same USD basis and same symbol as the Discord embeds, for the reason documented on
    /// <see cref="CurrencySymbol"/>: these strings are built from raw marketplace USD decimals, not
    /// from the FX-converted values the desktop UI renders.
    /// </summary>
    private static string Money(decimal amount) => $"{CurrencySymbol()}{amount:0.00}";

    private static string FormatPercent(decimal percent) =>
        $"{(percent >= 0 ? "+" : "")}{percent:0.#}%";

    private void ShowToast(string title, string message, bool playSound)
    {
        var s = _settings.ScanSettings;

        // NotifyIcon is a WinForms control created on the UI thread; engine events arrive on
        // background threads, so marshal back before touching it.
        _dispatcher.BeginInvoke(() =>
        {
            if (s.DesktopNotifications)
            {
                _trayIcon.ShowBalloonTip(5000, title, message, System.Windows.Forms.ToolTipIcon.None);
            }
            if (playSound && s.SoundAlerts)
            {
                System.Media.SystemSounds.Exclamation.Play();
            }
        });
    }

    public void Dispose()
    {
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
    }
}
