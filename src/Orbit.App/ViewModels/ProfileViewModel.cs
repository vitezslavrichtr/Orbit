using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.App.Services;
using Orbit.App.Services.Discord;
using Orbit.Core;
using Orbit.Engine;
using Orbit.Security;

namespace Orbit.App.ViewModels;

/// <summary>Everything a settings backup contains. Secrets (API keys) live in the DPAPI vault
/// and are deliberately never part of an export.</summary>
public sealed record ExportedSettings(
    ScanSettings? Scan,
    SafetySettings? Safety,
    FilterCriteria? Filter,
    Dictionary<string, FilterCriteria>? Presets);

/// <summary>
/// The Profile page (opened via the account button): owns the two Discord notification delivery
/// channels — an outgoing webhook to a channel, and a persistent bot that sends direct messages
/// (with interactive Approve/Reject buttons, slash commands, daily summaries and heartbeats) —
/// each with its own enable toggle and a test button that exercises whatever is currently typed
/// (not necessarily saved yet), so either can be verified before committing to it. Also owns local
/// (non-Discord) notification preferences and the settings backup/restore actions — grouped here
/// rather than on the Scan tab so every notification-related and account-adjacent control lives
/// in one place.
/// </summary>
public partial class ProfileViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;
    private readonly DiscordNotificationService _discord;
    private readonly DiscordBotService _bot;
    private readonly SecretVault _vault;

    [ObservableProperty] private bool _discordEnabled = true;
    [ObservableProperty] private string _discordWebhookUrl = "";
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _statusIsError;

    [ObservableProperty] private bool _dmEnabled = true;
    [ObservableProperty] private string _discordUserId = "";
    [ObservableProperty] private string _botTokenInput = "";
    [ObservableProperty] private string _maskedBotToken = "";
    [ObservableProperty] private string _dmStatusMessage = "";
    [ObservableProperty] private bool _dmStatusIsError;
    [ObservableProperty] private string _botConnectionStatus = "Disconnected";

    // Per-event DM toggles — the webhook stays governed by the single DiscordEnabled switch above,
    // but the bot can now do enough (buttons, slash commands, periodic messages) that a single
    // on/off switch for every kind of DM stopped being enough.
    [ObservableProperty] private bool _notifyApprovalNeeded = true;
    [ObservableProperty] private bool _notifyPurchaseCompleted = true;
    [ObservableProperty] private bool _notifyPurchaseFailed = true;
    [ObservableProperty] private bool _notifyWatchlist = true;
    [ObservableProperty] private bool _notifyApiError = true;
    [ObservableProperty] private bool _dailySummaryEnabled;
    [ObservableProperty] private bool _heartbeatEnabled;
    [ObservableProperty] private int _heartbeatIntervalMinutes = 360;
    [ObservableProperty] private int _approvalTimeoutMinutes = 15;

    // Local (non-Discord) notifications — moved here from the Scan tab so every notification
    // control, Discord or not, lives on one page.
    [ObservableProperty] private bool _desktopNotifications = true;
    [ObservableProperty] private bool _soundAlerts = true;
    [ObservableProperty] private bool _notifyOnMatch;

    public string BotTokenPlaceholderOrMasked => string.IsNullOrEmpty(MaskedBotToken) ? "Bot token..." : MaskedBotToken;

    public ProfileViewModel(AppSettingsService settingsService, DiscordNotificationService discord, DiscordBotService bot, SecretVault vault)
    {
        _settingsService = settingsService;
        _discord = discord;
        _bot = bot;
        _vault = vault;
        LoadFromSettings();
        RefreshMaskedBotToken();
        BotConnectionStatus = FormatConnectionState(_bot.State);

        // Settings can change outside this page (settings import) — reload so the form
        // never shows stale values.
        _settingsService.SettingsChanged += (_, _) =>
            System.Windows.Application.Current.Dispatcher.Invoke(LoadFromSettings);

        _bot.ConnectionStateChanged += (_, state) =>
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() => BotConnectionStatus = FormatConnectionState(state));
    }

    private static string FormatConnectionState(DiscordConnectionState state) => state switch
    {
        DiscordConnectionState.Connected => "Connected",
        DiscordConnectionState.Connecting => "Connecting…",
        _ => "Disconnected",
    };

    private void LoadFromSettings()
    {
        var s = _settingsService.ScanSettings;
        DiscordEnabled = s.DiscordNotificationsEnabled;
        // The webhook URL is a bearer credential, kept in the encrypted vault (not the settings
        // blob). Shown in a plain field for editing, same as before — only its storage changed.
        DiscordWebhookUrl = _vault.GetSecret(CredentialKeys.DiscordWebhookUrl) ?? "";
        DmEnabled = s.DiscordDmEnabled;
        DiscordUserId = s.DiscordUserId;
        NotifyApprovalNeeded = s.DiscordNotifyApprovalNeeded;
        NotifyPurchaseCompleted = s.DiscordNotifyPurchaseCompleted;
        NotifyPurchaseFailed = s.DiscordNotifyPurchaseFailed;
        NotifyWatchlist = s.DiscordNotifyWatchlist;
        NotifyApiError = s.DiscordNotifyApiError;
        DailySummaryEnabled = s.DiscordDailySummaryEnabled;
        HeartbeatEnabled = s.DiscordHeartbeatEnabled;
        HeartbeatIntervalMinutes = s.DiscordHeartbeatIntervalMinutes;
        ApprovalTimeoutMinutes = s.DiscordApprovalTimeoutMinutes;
        DesktopNotifications = s.DesktopNotifications;
        SoundAlerts = s.SoundAlerts;
        NotifyOnMatch = s.NotifyOnMatch;
    }

    private void RefreshMaskedBotToken()
    {
        MaskedBotToken = _vault.GetMaskedPreview(CredentialKeys.DiscordBotToken) ?? "";
        OnPropertyChanged(nameof(BotTokenPlaceholderOrMasked));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // This used to have no error handling at all: an exception anywhere in here (settings
        // write, vault write, or bot connect) failed the whole save silently — [RelayCommand]'s
        // generated AsyncRelayCommand doesn't surface a faulted Task to the UI on its own, so
        // nothing told the user it didn't work. Every step is now wrapped, and every outcome is
        // mirrored to BOTH status fields (top webhook card + this Direct Message card) — a page
        // this long means the click and the message can easily be in different card, so whichever
        // one is currently in view still shows it.
        try
        {
            var current = _settingsService.ScanSettings;
            await _settingsService.SaveScanSettingsAsync(new ScanSettings
            {
                ScanInterval = current.ScanInterval,
                MaxPurchasesPerScan = current.MaxPurchasesPerScan,
                MaxPurchasesPerDay = current.MaxPurchasesPerDay,
                DisplayCurrency = current.DisplayCurrency,
                SalesHistoryWindowDays = current.SalesHistoryWindowDays,
                DesktopNotifications = DesktopNotifications,
                SoundAlerts = SoundAlerts,
                NotifyOnMatch = NotifyOnMatch,
                DiscordNotificationsEnabled = DiscordEnabled,
                DiscordDmEnabled = DmEnabled,
                DiscordUserId = DiscordUserId.Trim(),
                DiscordNotifyApprovalNeeded = NotifyApprovalNeeded,
                DiscordNotifyPurchaseCompleted = NotifyPurchaseCompleted,
                DiscordNotifyPurchaseFailed = NotifyPurchaseFailed,
                DiscordNotifyWatchlist = NotifyWatchlist,
                DiscordNotifyApiError = NotifyApiError,
                DiscordDailySummaryEnabled = DailySummaryEnabled,
                DiscordHeartbeatEnabled = HeartbeatEnabled,
                DiscordHeartbeatIntervalMinutes = HeartbeatIntervalMinutes,
                DiscordApprovalTimeoutMinutes = ApprovalTimeoutMinutes,
            });
        }
        catch (Exception ex)
        {
            SetBothStatus($"Save failed: {ex.Message}", isError: true);
            return;
        }

        // The webhook URL is a bearer credential too, so it goes into the encrypted vault next to
        // the bot token — never the plaintext settings blob. Empty input clears it.
        try
        {
            var webhook = DiscordWebhookUrl.Trim();
            if (string.IsNullOrEmpty(webhook)) _vault.RemoveSecret(CredentialKeys.DiscordWebhookUrl);
            else _vault.SetSecret(CredentialKeys.DiscordWebhookUrl, webhook);
        }
        catch (Exception ex)
        {
            SetBothStatus($"Settings saved, but the webhook URL could not be stored: {ex.Message}", isError: true);
            return;
        }

        // The bot token is a much more powerful credential than a webhook URL (it can act
        // anywhere the bot is installed), so — like marketplace API keys — it goes into the
        // encrypted vault, never into the plaintext settings blob, and is cleared from the
        // input the moment it's saved.
        if (!string.IsNullOrWhiteSpace(BotTokenInput))
        {
            try
            {
                _vault.SetSecret(CredentialKeys.DiscordBotToken, BotTokenInput.Trim());
                BotTokenInput = "";
                RefreshMaskedBotToken();
            }
            catch (Exception ex)
            {
                SetBothStatus($"Settings saved, but the bot token could not be stored: {ex.Message}", isError: true);
                return;
            }
        }

        SetBothStatus("Saved.", isError: false);

        // Connect (or leave connected) the moment DMs are enabled and a token exists; disconnect
        // the moment they're turned off — no need to restart Orbit for either direction to apply.
        // Awaited (not fire-and-forget) so a connect failure is visible on this same click instead
        // of silently leaving the status pill on "Disconnected" with no explanation.
        try
        {
            if (DmEnabled)
            {
                await _bot.StartAsync();
            }
            else
            {
                await _bot.StopAsync();
            }
        }
        catch (Exception ex)
        {
            SetBothStatus($"Saved, but the bot could not connect: {ex.Message}", isError: true);
        }
    }

    private void SetBothStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
        DmStatusMessage = message;
        DmStatusIsError = isError;
    }

    [RelayCommand]
    private void RemoveBotToken()
    {
        _vault.RemoveSecret(CredentialKeys.DiscordBotToken);
        RefreshMaskedBotToken();
        DmStatusMessage = "Bot token removed.";
        DmStatusIsError = false;
    }

    [RelayCommand]
    private async Task TestWebhookAsync()
    {
        StatusMessage = "Sending test notification...";
        StatusIsError = false;
        var (ok, message) = await _discord.TestWebhookAsync(DiscordWebhookUrl.Trim());
        StatusMessage = ok
            ? "Test delivered — check your Discord channel."
            : $"Test failed: {message}.";
        StatusIsError = !ok;
    }

    [RelayCommand]
    private async Task TestDmAsync()
    {
        // Prefer whatever's currently typed (unsaved) so a token can be checked before
        // committing it — only fall back to the saved token when the input is empty.
        var token = string.IsNullOrWhiteSpace(BotTokenInput) ? _vault.GetSecret(CredentialKeys.DiscordBotToken) : BotTokenInput.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            DmStatusMessage = "Test failed: no bot token saved yet — type or save one first.";
            DmStatusIsError = true;
            return;
        }

        DmStatusMessage = "Sending test message...";
        DmStatusIsError = false;
        var (ok, message) = await _discord.TestDmAsync(token, DiscordUserId.Trim());
        DmStatusMessage = ok
            ? "Test delivered — check your Discord DMs."
            : $"Test failed: {message}.";
        DmStatusIsError = !ok;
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
            SetBothStatus("Settings exported (API keys and Discord webhook are never included).", isError: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetBothStatus($"Export failed: {ex.Message}", isError: true);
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

            var downgradedForSafety = false;
            if (payload.Safety is { } safety)
            {
                var current = _settingsService.SafetySettings;
                // An imported file must never be a path to enabling real-money auto-buy — or to
                // clearing an active emergency stop — without the explicit "I UNDERSTAND" flow the
                // Safety tab enforces. Import every threshold/cap, but force the money-critical
                // switches to a safe posture and keep an already-active emergency stop on.
                var wouldEnableLiveAutoBuy = safety.TradeMode == TradeMode.Live || safety.PurchaseMode == PurchaseMode.AutoBuy;
                var wouldClearEmergencyStop = current.EmergencyStop && !safety.EmergencyStop;
                downgradedForSafety = wouldEnableLiveAutoBuy || wouldClearEmergencyStop;

                await _settingsService.SaveSafetySettingsAsync(new SafetySettings
                {
                    TradeMode = TradeMode.Simulation,
                    PurchaseMode = PurchaseMode.Confirmation,
                    EmergencyStop = current.EmergencyStop || safety.EmergencyStop,
                    MinProfitPercent = safety.MinProfitPercent,
                    MaxPurchasePrice = safety.MaxPurchasePrice,
                    MaxDailySpend = safety.MaxDailySpend,
                    MinLiquidity = safety.MinLiquidity,
                    MinHistoricalSales = safety.MinHistoricalSales,
                });
            }

            if (payload.Filter is { } filter) await _settingsService.SaveFilterCriteriaAsync(filter);
            if (payload.Presets is { } presets) await _settingsService.SaveFilterPresetsAsync(presets);

            SetBothStatus(downgradedForSafety
                ? "Settings imported. Trade mode was kept on Simulation/Confirmation for safety — re-enable Live or Auto-Buy yourself in Settings → Safety."
                : "Settings imported.", isError: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SetBothStatus("Import failed: not a valid Orbit settings file.", isError: true);
        }
    }

    /// <summary>
    /// Copy of the scan settings with the Discord user id blanked, so a shared settings backup
    /// keeps the "no secrets in the export" promise the UI makes. The webhook URL is no longer a
    /// field here at all — it lives only in the encrypted vault — so it can't reach an export.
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
        // User id is blanked (an effectively bearer DM-target identifier); every other Discord
        // preference is exported so an import restores the user's full setup.
        DiscordNotificationsEnabled = s.DiscordNotificationsEnabled,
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
