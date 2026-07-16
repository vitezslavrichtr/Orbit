namespace Orbit.Core;

public sealed class ScanSettings
{
    public TimeSpan ScanInterval { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxPurchasesPerScan { get; init; } = 1;
    public int MaxPurchasesPerDay { get; init; } = 5;
    public string DisplayCurrency { get; init; } = "USD";

    // Notification preferences. These live on ScanSettings (rather than their own settings
    // blob) so existing saved JSON keeps deserializing — missing properties just fall back
    // to these defaults. Match alerts default off: a permissive filter can match many
    // listings per scan, which would be pure noise.
    public bool DesktopNotifications { get; init; } = true;
    public bool SoundAlerts { get; init; } = true;
    public bool NotifyOnMatch { get; init; }
    public bool DiscordNotificationsEnabled { get; init; } = true;
    public string DiscordWebhookUrl { get; init; } = "";
}
