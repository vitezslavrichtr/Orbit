namespace Orbit.Core;

public sealed class ScanSettings
{
    public TimeSpan ScanInterval { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxPurchasesPerScan { get; init; } = 1;
    public int MaxPurchasesPerDay { get; init; } = 5;
    public string DisplayCurrency { get; init; } = "USD";

    // Floor, not ceiling: recent-sales pricing always looks back at least this far so the
    // estimate has enough volume to be meaningful, even for slow-moving skins.
    public int SalesHistoryWindowDays { get; init; } = 30;

    // Notification preferences. These live on ScanSettings (rather than their own settings
    // blob) so existing saved JSON keeps deserializing — missing properties just fall back
    // to these defaults. Match alerts default off: a permissive filter can match many
    // listings per scan, which would be pure noise.
    public bool DesktopNotifications { get; init; } = true;
    public bool SoundAlerts { get; init; } = true;
    public bool NotifyOnMatch { get; init; }
    // Default off: a fresh install has no webhook/token configured, so defaulting these on made
    // the Profile page show two "Enable" switches already flipped for integrations that were
    // never set up. The service also gates on a non-empty URL/token, so off is the honest default.
    public bool DiscordNotificationsEnabled { get; init; }
    // The webhook URL is a bearer credential, so it lives in the encrypted SecretVault
    // (CredentialKeys.DiscordWebhookUrl) — NOT in this plaintext settings blob.

    // Direct-message delivery via a Discord bot, independent of (and in addition to) the
    // webhook above. The bot token itself lives in the encrypted SecretVault, not here.
    public bool DiscordDmEnabled { get; init; }
    public string DiscordUserId { get; init; } = "";

    // Per-event DM toggles. Default true (matching the pre-existing always-on behavior for these
    // events) — NotifyOnMatch above is the one exception that already defaulted off.
    public bool DiscordNotifyApprovalNeeded { get; init; } = true;
    public bool DiscordNotifyPurchaseCompleted { get; init; } = true;
    public bool DiscordNotifyPurchaseFailed { get; init; } = true;
    public bool DiscordNotifyWatchlist { get; init; } = true;
    public bool DiscordNotifyApiError { get; init; } = true;

    // A pending-approval DM's Approve/Reject buttons stop working after this long — Discord
    // interaction tokens don't live forever either, and an approval decision made on stale
    // pricing/safety state is exactly the kind of thing the safety re-validation on click exists
    // to catch, but it's cleaner to just expire the ask than rely solely on that.
    public int DiscordApprovalTimeoutMinutes { get; init; } = 15;

    // Both default off: a fresh install has no bot connected yet, and periodic DMs from a bot
    // the user hasn't verified works yet would be a surprising first impression.
    public bool DiscordDailySummaryEnabled { get; init; }
    public bool DiscordHeartbeatEnabled { get; init; }
    public int DiscordHeartbeatIntervalMinutes { get; init; } = 360;
}
