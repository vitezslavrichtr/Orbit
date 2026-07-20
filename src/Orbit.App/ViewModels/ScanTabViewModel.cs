using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

/// <summary>Everything a settings backup contains. Secrets (API keys) live in the DPAPI vault
/// and are deliberately never part of an export.</summary>
public sealed record ExportedSettings(
    ScanSettings? Scan,
    SafetySettings? Safety,
    FilterCriteria? Filter,
    Dictionary<string, FilterCriteria>? Presets);

public partial class ScanTabViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;

    [ObservableProperty] private string _scanIntervalSeconds = "30";
    [ObservableProperty] private string _maxPurchasesPerScan = "1";
    [ObservableProperty] private string _maxPurchasesPerDay = "5";
    [ObservableProperty] private string _displayCurrency = "USD";
    [ObservableProperty] private bool _desktopNotifications = true;
    [ObservableProperty] private bool _soundAlerts = true;
    [ObservableProperty] private bool _notifyOnMatch;
    [ObservableProperty] private string _saveStatus = "";

    public ScanTabViewModel(AppSettingsService settingsService)
    {
        _settingsService = settingsService;
        LoadFromSettings();

        // Settings can change outside this tab (settings import) — reload so the form
        // never shows stale values.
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
        DesktopNotifications = s.DesktopNotifications;
        SoundAlerts = s.SoundAlerts;
        NotifyOnMatch = s.NotifyOnMatch;
    }

    [RelayCommand]
    private async Task ExportSettingsAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON files|*.json",
            FileName = "orbit-settings.json",
            Title = "Export Orbit settings",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var payload = new ExportedSettings(
                StripSecrets(_settingsService.ScanSettings),
                _settingsService.SafetySettings,
                _settingsService.FilterCriteria,
                await _settingsService.GetFilterPresetsAsync());
            await File.WriteAllTextAsync(dialog.FileName,
                JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            SaveStatus = "Settings exported (API keys and Discord webhook are never included).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveStatus = $"Export failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "JSON files|*.json",
            Title = "Import Orbit settings",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var json = await File.ReadAllTextAsync(dialog.FileName);
            var payload = JsonSerializer.Deserialize<ExportedSettings>(json);
            if (payload is null) throw new JsonException("Empty file.");

            if (payload.Scan is { } scan) await _settingsService.SaveScanSettingsAsync(scan);
            if (payload.Safety is { } safety) await _settingsService.SaveSafetySettingsAsync(safety);
            if (payload.Filter is { } filter) await _settingsService.SaveFilterCriteriaAsync(filter);
            if (payload.Presets is { } presets) await _settingsService.SaveFilterPresetsAsync(presets);

            SaveStatus = "Settings imported.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SaveStatus = "Import failed: not a valid Orbit settings file.";
        }
    }

    [RelayCommand]
    private void ApplyRecommended()
    {
        ScanIntervalSeconds = "30";
        MaxPurchasesPerScan = "1";
        MaxPurchasesPerDay = "5";
        DisplayCurrency = "USD";
        DesktopNotifications = true;
        SoundAlerts = true;
        NotifyOnMatch = false;
        SaveStatus = "Recommended values loaded — press Save to apply.";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var existing = _settingsService.ScanSettings;
        var settings = new ScanSettings
        {
            ScanInterval = TimeSpan.FromSeconds(int.TryParse(ScanIntervalSeconds, out var sec) ? Math.Max(5, sec) : 30),
            MaxPurchasesPerScan = int.TryParse(MaxPurchasesPerScan, out var mps) ? Math.Max(0, mps) : 1,
            MaxPurchasesPerDay = int.TryParse(MaxPurchasesPerDay, out var mpd) ? Math.Max(0, mpd) : 5,
            DisplayCurrency = string.IsNullOrWhiteSpace(DisplayCurrency) ? "USD" : DisplayCurrency.ToUpperInvariant(),
            // Not editable on this tab — carry through so it isn't reset to its default on every save.
            SalesHistoryWindowDays = existing.SalesHistoryWindowDays,
            DesktopNotifications = DesktopNotifications,
            SoundAlerts = SoundAlerts,
            NotifyOnMatch = NotifyOnMatch,
            // Discord settings are owned by the Profile page — carry ALL of them through unchanged.
            // Every field must be copied: any one omitted silently reverts to its ScanSettings
            // default when this tab is saved (the per-event toggles default true, the timeout 15,
            // the heartbeat interval 360), wiping the user's Profile-page configuration.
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

    /// <summary>
    /// Copy of the scan settings with the Discord webhook URL (a bearer credential — anyone
    /// holding it can post to or delete the channel) and user id blanked, so a shared settings
    /// backup keeps the "no secrets in the export" promise the UI makes.
    /// </summary>
    private static ScanSettings StripSecrets(ScanSettings s) => new()
    {
        ScanInterval = s.ScanInterval,
        MaxPurchasesPerScan = s.MaxPurchasesPerScan,
        MaxPurchasesPerDay = s.MaxPurchasesPerDay,
        DisplayCurrency = s.DisplayCurrency,
        SalesHistoryWindowDays = s.SalesHistoryWindowDays,
        DesktopNotifications = s.DesktopNotifications,
        SoundAlerts = s.SoundAlerts,
        NotifyOnMatch = s.NotifyOnMatch,
        // Discord webhook URL and user id are blanked (both are effectively bearer identifiers);
        // every other Discord preference is exported so an import restores the user's full setup.
        DiscordNotificationsEnabled = s.DiscordNotificationsEnabled,
        DiscordWebhookUrl = "",
        DiscordDmEnabled = s.DiscordDmEnabled,
        DiscordUserId = "",
        DiscordNotifyApprovalNeeded = s.DiscordNotifyApprovalNeeded,
        DiscordNotifyPurchaseCompleted = s.DiscordNotifyPurchaseCompleted,
        DiscordNotifyPurchaseFailed = s.DiscordNotifyPurchaseFailed,
        DiscordNotifyWatchlist = s.DiscordNotifyWatchlist,
        DiscordNotifyApiError = s.DiscordNotifyApiError,
        DiscordApprovalTimeoutMinutes = s.DiscordApprovalTimeoutMinutes,
        DiscordDailySummaryEnabled = s.DiscordDailySummaryEnabled,
        DiscordHeartbeatEnabled = s.DiscordHeartbeatEnabled,
        DiscordHeartbeatIntervalMinutes = s.DiscordHeartbeatIntervalMinutes,
    };
}
