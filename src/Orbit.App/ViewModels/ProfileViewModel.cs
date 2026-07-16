using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.App.Services;
using Orbit.Core;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

/// <summary>
/// The Profile page (opened via the account button): owns the Discord notification
/// configuration — enable toggle, webhook URL, and a test button that fires a real embed at
/// whatever URL is currently typed, so the webhook can be verified before saving.
/// </summary>
public partial class ProfileViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;
    private readonly DiscordWebhookService _discord;

    [ObservableProperty] private bool _discordEnabled = true;
    [ObservableProperty] private string _discordWebhookUrl = "";
    [ObservableProperty] private string _statusMessage = "";

    public ProfileViewModel(AppSettingsService settingsService, DiscordWebhookService discord)
    {
        _settingsService = settingsService;
        _discord = discord;
        LoadFromSettings();

        // Settings can change outside this page (settings import) — reload so the form
        // never shows stale values.
        _settingsService.SettingsChanged += (_, _) =>
            System.Windows.Application.Current.Dispatcher.Invoke(LoadFromSettings);
    }

    private void LoadFromSettings()
    {
        var s = _settingsService.ScanSettings;
        DiscordEnabled = s.DiscordNotificationsEnabled;
        DiscordWebhookUrl = s.DiscordWebhookUrl;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var current = _settingsService.ScanSettings;
        await _settingsService.SaveScanSettingsAsync(new ScanSettings
        {
            ScanInterval = current.ScanInterval,
            MaxPurchasesPerScan = current.MaxPurchasesPerScan,
            MaxPurchasesPerDay = current.MaxPurchasesPerDay,
            DisplayCurrency = current.DisplayCurrency,
            DesktopNotifications = current.DesktopNotifications,
            SoundAlerts = current.SoundAlerts,
            NotifyOnMatch = current.NotifyOnMatch,
            DiscordNotificationsEnabled = DiscordEnabled,
            DiscordWebhookUrl = DiscordWebhookUrl.Trim(),
        });
        StatusMessage = "Saved.";
    }

    [RelayCommand]
    private async Task TestWebhookAsync()
    {
        StatusMessage = "Sending test notification...";
        var (ok, message) = await _discord.TestAsync(DiscordWebhookUrl.Trim());
        StatusMessage = ok
            ? "Test delivered — check your Discord channel."
            : $"Test failed: {message}.";
    }
}
