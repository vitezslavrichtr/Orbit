using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.App.Services;
using Orbit.Core;
using Orbit.Engine;
using Orbit.Security;

namespace Orbit.App.ViewModels;

/// <summary>
/// The Profile page (opened via the account button): owns the two Discord notification delivery
/// channels — an outgoing webhook to a channel, and direct messages sent by a bot — each with its
/// own enable toggle and a test button that exercises whatever is currently typed (not
/// necessarily saved yet), so either can be verified before committing to it.
/// </summary>
public partial class ProfileViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;
    private readonly DiscordNotificationService _discord;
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

    public string BotTokenPlaceholderOrMasked => string.IsNullOrEmpty(MaskedBotToken) ? "Bot token..." : MaskedBotToken;

    public ProfileViewModel(AppSettingsService settingsService, DiscordNotificationService discord, SecretVault vault)
    {
        _settingsService = settingsService;
        _discord = discord;
        _vault = vault;
        LoadFromSettings();
        RefreshMaskedBotToken();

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
        DmEnabled = s.DiscordDmEnabled;
        DiscordUserId = s.DiscordUserId;
    }

    private void RefreshMaskedBotToken()
    {
        MaskedBotToken = _vault.GetMaskedPreview(CredentialKeys.DiscordBotToken) ?? "";
        OnPropertyChanged(nameof(BotTokenPlaceholderOrMasked));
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
            DiscordDmEnabled = DmEnabled,
            DiscordUserId = DiscordUserId.Trim(),
        });

        // The bot token is a much more powerful credential than a webhook URL (it can act
        // anywhere the bot is installed), so — like marketplace API keys — it goes into the
        // encrypted vault, never into the plaintext settings blob, and is cleared from the
        // input the moment it's saved.
        if (!string.IsNullOrWhiteSpace(BotTokenInput))
        {
            _vault.SetSecret(CredentialKeys.DiscordBotToken, BotTokenInput.Trim());
            BotTokenInput = "";
            RefreshMaskedBotToken();
        }

        StatusMessage = "Saved.";
        StatusIsError = false;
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
}
