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
                _settingsService.ScanSettings,
                _settingsService.SafetySettings,
                _settingsService.FilterCriteria,
                await _settingsService.GetFilterPresetsAsync());
            await File.WriteAllTextAsync(dialog.FileName,
                JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            SaveStatus = "Settings exported (API keys are never included).";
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
        var settings = new ScanSettings
        {
            ScanInterval = TimeSpan.FromSeconds(int.TryParse(ScanIntervalSeconds, out var sec) ? Math.Max(5, sec) : 30),
            MaxPurchasesPerScan = int.TryParse(MaxPurchasesPerScan, out var mps) ? Math.Max(0, mps) : 1,
            MaxPurchasesPerDay = int.TryParse(MaxPurchasesPerDay, out var mpd) ? Math.Max(0, mpd) : 5,
            DisplayCurrency = string.IsNullOrWhiteSpace(DisplayCurrency) ? "USD" : DisplayCurrency.ToUpperInvariant(),
            DesktopNotifications = DesktopNotifications,
            SoundAlerts = SoundAlerts,
            NotifyOnMatch = NotifyOnMatch,
            // Discord settings are owned by the Profile page — carry them through unchanged.
            DiscordNotificationsEnabled = _settingsService.ScanSettings.DiscordNotificationsEnabled,
            DiscordWebhookUrl = _settingsService.ScanSettings.DiscordWebhookUrl,
        };

        await _settingsService.SaveScanSettingsAsync(settings);
        SaveStatus = "Saved.";
    }
}
