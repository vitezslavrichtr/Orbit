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
    public string DiscordWebhookUrl { get; init; } = "";

    // Direct-message delivery via a Discord bot, independent of (and in addition to) the
    // webhook above. The bot token itself lives in the encrypted SecretVault, not here.
    public bool DiscordDmEnabled { get; init; }
    public string DiscordUserId { get; init; } = "";
}
