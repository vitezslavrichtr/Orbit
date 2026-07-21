using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public partial class ScanTabViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;

    [ObservableProperty] private string _scanIntervalSeconds = "30";
    [ObservableProperty] private string _maxPurchasesPerScan = "1";
    [ObservableProperty] private string _maxPurchasesPerDay = "5";
    [ObservableProperty] private string _displayCurrency = "USD";
    [ObservableProperty] private string _saveStatus = "";

    public IReadOnlyList<string> SupportedCurrencies => DiscordEmbedFormatter.SupportedCurrencies;

    public ScanTabViewModel(AppSettingsService settingsService)
    {
        _settingsService = settingsService;
        LoadFromSettings();

        // Settings can change outside this tab (settings import, or the Profile page's own save)
        // — reload so the form never shows stale values.
        _settingsService.SettingsChanged += (_, _) =>
            System.Windows.Application.Current.Dispatcher.Invoke(LoadFromSettings);
    }

    private void LoadFromSettings()
    {
        var s = _settingsService.ScanSettings;
        ScanIntervalSeconds = ((int)s.ScanInterval.TotalSeconds).ToString();
        MaxPurchasesPerScan = s.MaxPurchasesPerScan.ToString();
        MaxPurchasesPerDay = s.MaxPurchasesPerDay.ToString();
        DisplayCurrency = s.DisplayCurrency;
    }

    [RelayCommand]
    private void ApplyRecommended()
    {
        ScanIntervalSeconds = "30";
        MaxPurchasesPerScan = "1";
        MaxPurchasesPerDay = "5";
        DisplayCurrency = "USD";
        SaveStatus = "Recommended values loaded — press Save to apply.";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // Notifications and Discord settings are owned by the Profile page — carry EVERY one of
        // those fields through unchanged. Omitting any one of them silently reverts it to its
        // ScanSettings default the next time this tab is saved (this has already bitten the
        // Discord fields once — see the commit history — so this list must stay exhaustive).
        var existing = _settingsService.ScanSettings;
        var settings = new ScanSettings
        {
            ScanInterval = TimeSpan.FromSeconds(int.TryParse(ScanIntervalSeconds, out var sec) ? Math.Max(5, sec) : 30),
            MaxPurchasesPerScan = int.TryParse(MaxPurchasesPerScan, out var mps) ? Math.Max(0, mps) : 1,
            MaxPurchasesPerDay = int.TryParse(MaxPurchasesPerDay, out var mpd) ? Math.Max(0, mpd) : 5,
            DisplayCurrency = string.IsNullOrWhiteSpace(DisplayCurrency) ? "USD" : DisplayCurrency.ToUpperInvariant(),
            // Not editable on this tab — carry through so it isn't reset to its default on every save.
            SalesHistoryWindowDays = existing.SalesHistoryWindowDays,
            DesktopNotifications = existing.DesktopNotifications,
            SoundAlerts = existing.SoundAlerts,
            NotifyOnMatch = existing.NotifyOnMatch,
            DiscordNotificationsEnabled = existing.DiscordNotificationsEnabled,
            DiscordWebhookUrl = existing.DiscordWebhookUrl,
            DiscordDmEnabled = existing.DiscordDmEnabled,
            DiscordUserId = existing.DiscordUserId,
            DiscordNotifyApprovalNeeded = existing.DiscordNotifyApprovalNeeded,
            DiscordNotifyPurchaseCompleted = existing.DiscordNotifyPurchaseCompleted,
            DiscordNotifyPurchaseFailed = existing.DiscordNotifyPurchaseFailed,
            DiscordNotifyWatchlist = existing.DiscordNotifyWatchlist,
            DiscordNotifyApiError = existing.DiscordNotifyApiError,
            DiscordApprovalTimeoutMinutes = existing.DiscordApprovalTimeoutMinutes,
            DiscordDailySummaryEnabled = existing.DiscordDailySummaryEnabled,
            DiscordHeartbeatEnabled = existing.DiscordHeartbeatEnabled,
            DiscordHeartbeatIntervalMinutes = existing.DiscordHeartbeatIntervalMinutes,
        };

        await _settingsService.SaveScanSettingsAsync(settings);
        SaveStatus = "Saved.";
    }
}
