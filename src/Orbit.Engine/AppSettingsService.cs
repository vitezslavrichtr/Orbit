using System.Text.Json;
using Orbit.Core;
using Orbit.Data;

namespace Orbit.Engine;

/// <summary>
/// Loads/persists non-secret user settings (scan, safety, filter) as JSON blobs via
/// Orbit.Data's key-value SettingsRepository. Holds an in-memory cache and raises
/// SettingsChanged so the UI and ScanEngine stay in sync.
/// </summary>
public sealed class AppSettingsService(SettingsRepository settingsRepository, ActivityLogRepository activityLog)
{
    private const string ScanSettingsKey = "scan_settings";
    private const string SafetySettingsKey = "safety_settings";
    private const string FilterCriteriaKey = "filter_criteria";
    private const string FeeOverridesKey = "fee_overrides";
    private const string FilterPresetsKey = "filter_presets";

    public ScanSettings ScanSettings { get; private set; } = new();
    public SafetySettings SafetySettings { get; private set; } = new();
    public FilterCriteria FilterCriteria { get; private set; } = new();
    public FeeSchedule FeeSchedule { get; private set; } = new();

    public event EventHandler? SettingsChanged;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        ScanSettings = await LoadOrDefault(ScanSettingsKey, ScanSettings, ct);
        SafetySettings = await LoadOrDefault(SafetySettingsKey, SafetySettings, ct);
        FilterCriteria = await LoadOrDefault(FilterCriteriaKey, FilterCriteria, ct);

        var overrides = await LoadOrDefault<Dictionary<Marketplace, decimal>?>(FeeOverridesKey, null, ct);
        FeeSchedule = new FeeSchedule(overrides);
    }

    public async Task SaveScanSettingsAsync(ScanSettings settings, CancellationToken ct = default)
    {
        ScanSettings = settings;
        await settingsRepository.SetAsync(ScanSettingsKey, JsonSerializer.Serialize(settings), ct);
        await activityLog.LogAsync(ActivityEventType.SettingsChanged, "Scan settings updated.", ct);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Updates just DisplayCurrency, carrying every other ScanSettings field through
    /// unchanged. The single place that does this copy, so a caller that only cares about the
    /// currency (e.g. the Dashboard's inline picker) never needs its own exhaustive field list —
    /// exactly the kind of hand-copied list that has silently clobbered other fields before.</summary>
    public Task SetDisplayCurrencyAsync(string currency, CancellationToken ct = default)
    {
        var existing = ScanSettings;
        return SaveScanSettingsAsync(new ScanSettings
        {
            ScanInterval = existing.ScanInterval,
            MaxPurchasesPerScan = existing.MaxPurchasesPerScan,
            MaxPurchasesPerDay = existing.MaxPurchasesPerDay,
            DisplayCurrency = currency,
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
        }, ct);
    }

    public async Task SaveSafetySettingsAsync(SafetySettings settings, CancellationToken ct = default)
    {
        SafetySettings = settings;
        await settingsRepository.SetAsync(SafetySettingsKey, JsonSerializer.Serialize(settings), ct);
        await activityLog.LogAsync(ActivityEventType.SettingsChanged, "Safety settings updated.", ct);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SaveFilterCriteriaAsync(FilterCriteria filter, CancellationToken ct = default)
    {
        FilterCriteria = filter;
        await settingsRepository.SetAsync(FilterCriteriaKey, JsonSerializer.Serialize(filter), ct);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Named filter presets ("Knives $50-200", "Cases under $1", ...) the user can
    /// save and re-apply with one click. Stored as a JSON blob in the same settings KV store.</summary>
    public async Task<Dictionary<string, FilterCriteria>> GetFilterPresetsAsync(CancellationToken ct = default) =>
        await LoadOrDefault<Dictionary<string, FilterCriteria>?>(FilterPresetsKey, null, ct) ?? [];

    public async Task SaveFilterPresetsAsync(Dictionary<string, FilterCriteria> presets, CancellationToken ct = default)
    {
        await settingsRepository.SetAsync(FilterPresetsKey, JsonSerializer.Serialize(presets), ct);
    }

    public async Task TriggerEmergencyStopAsync(CancellationToken ct = default)
    {
        await SaveSafetySettingsAsync(CopyWithStop(SafetySettings), ct);
        await activityLog.LogAsync(ActivityEventType.EmergencyStopTriggered, "Emergency stop activated by user.", ct);
    }

    private static SafetySettings CopyWithStop(SafetySettings settings) => new()
    {
        TradeMode = settings.TradeMode,
        PurchaseMode = settings.PurchaseMode,
        EmergencyStop = true,
        MinProfitPercent = settings.MinProfitPercent,
        MaxPurchasePrice = settings.MaxPurchasePrice,
        MaxDailySpend = settings.MaxDailySpend,
        MinLiquidity = settings.MinLiquidity,
        MinHistoricalSales = settings.MinHistoricalSales,
    };

    private async Task<T> LoadOrDefault<T>(string key, T fallback, CancellationToken ct)
    {
        var raw = await settingsRepository.GetAsync(key, ct);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        try
        {
            var value = JsonSerializer.Deserialize<T>(raw);
            return value is null ? fallback : value;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
