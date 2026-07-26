using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Data;
using Orbit.Security;

namespace Orbit.App.ViewModels;

public enum CredentialStatus { NotConfigured, Testing, Connected, Failed }

/// <summary>One row in the API Credentials page: a marketplace's key entry, save/remove/test
/// actions, and connection status. Test checks whatever is currently typed (unsaved) first, so
/// you don't have to Save before finding out if a key works — it only falls back to the saved
/// key when the input field is empty.</summary>
public partial class MarketplaceCredentialRowViewModel : ObservableObject
{
    private readonly SecretVault _vault;
    private readonly string _secretKey;
    private readonly Func<string?, CancellationToken, Task<(bool Success, string Message)>> _testAsync;
    private readonly ActivityLogRepository _activityLog;

    public Marketplace Marketplace { get; }
    public string DisplayName { get; }
    public string LogoAsset { get; }
    public string PlaceholderHint { get; }

    /// <summary>Only CSFloat is mandatory — it's the only marketplace Orbit scans and buys from.
    /// Everything else is a price-data source that improves the pricing estimate when configured
    /// but is otherwise silently skipped, so a new user shouldn't be blocked by them.</summary>
    public string RequirementLabel { get; }

    /// <summary>
    /// Where to actually get this marketplace's key, and a link to its docs. Empty for rows we have
    /// no verified instructions for — an approximate path would be worse than none.
    ///
    /// This exists because a brand-new user's very first blocker was unanswerable from inside the
    /// app: the onboarding banner said "add a CSFloat API key" and routed here, where nothing said
    /// where a key comes from. The one MANDATORY credential had no guidance while the optional
    /// Discord bot had a full setup link.
    /// </summary>
    public string SetupHint { get; }
    public string SetupUrl { get; }
    public bool HasSetupHelp => SetupHint.Length > 0;

    [ObservableProperty] private string _keyInput = "";
    [ObservableProperty] private string _maskedKey = "";
    [ObservableProperty] private CredentialStatus _status = CredentialStatus.NotConfigured;
    [ObservableProperty] private string _statusMessage = "Not configured yet.";

    public string StatusIconAsset => Status switch
    {
        CredentialStatus.Testing => "/Assets/Icons/ApiStatus/waiting.svg",
        CredentialStatus.Connected => "/Assets/Icons/ApiStatus/connected.svg",
        CredentialStatus.Failed => "/Assets/Icons/ApiStatus/disconnected.svg",
        _ => "/Assets/Icons/ApiStatus/not-configured.svg",
    };

    public string PlaceholderOrMaskedText => string.IsNullOrEmpty(MaskedKey) ? PlaceholderHint : MaskedKey;

    public MarketplaceCredentialRowViewModel(
        Marketplace marketplace,
        string displayName,
        string logoAsset,
        string secretKey,
        SecretVault vault,
        ActivityLogRepository activityLog,
        Func<string?, CancellationToken, Task<(bool Success, string Message)>> testAsync,
        string placeholderHint = "API Key...",
        bool isRequired = false,
        string setupHint = "",
        string setupUrl = "")
    {
        Marketplace = marketplace;
        DisplayName = displayName;
        LogoAsset = logoAsset;
        PlaceholderHint = placeholderHint;
        RequirementLabel = isRequired ? "Required for scanning & purchases" : "Optional — improves pricing accuracy";
        SetupHint = setupHint;
        SetupUrl = setupUrl;
        _secretKey = secretKey;
        _vault = vault;
        _activityLog = activityLog;
        _testAsync = testAsync;

        RefreshMaskedKey();
        if (_vault.HasSecret(_secretKey)) StatusMessage = "Saved — not tested yet.";
    }

    partial void OnStatusChanged(CredentialStatus value) => OnPropertyChanged(nameof(StatusIconAsset));

    private void RefreshMaskedKey()
    {
        MaskedKey = _vault.GetMaskedPreview(_secretKey) ?? "";
        OnPropertyChanged(nameof(PlaceholderOrMaskedText));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(KeyInput))
        {
            Status = CredentialStatus.Failed;
            StatusMessage = "Paste a key into the field first.";
            return;
        }
        _vault.SetSecret(_secretKey, KeyInput.Trim());
        KeyInput = "";
        Status = CredentialStatus.NotConfigured;
        StatusMessage = "Saved — not tested yet.";
        RefreshMaskedKey();
        await _activityLog.LogAsync(ActivityEventType.SettingsChanged, $"{DisplayName} API key saved.");
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (!_vault.HasSecret(_secretKey))
        {
            StatusMessage = "Nothing saved to remove.";
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"Remove the saved {DisplayName} key? Orbit can't recover it — you'll need to paste it again from {DisplayName}.",
            "Orbit — remove API key", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.OK) return;

        _vault.RemoveSecret(_secretKey);
        Status = CredentialStatus.NotConfigured;
        StatusMessage = "Not configured yet.";
        RefreshMaskedKey();
        await _activityLog.LogAsync(ActivityEventType.SettingsChanged, $"{DisplayName} API key removed.");
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        // Prefer whatever's currently typed (unsaved) so a key can be checked before committing
        // it — only fall back to the saved key when the input is empty.
        var candidate = string.IsNullOrWhiteSpace(KeyInput) ? null : KeyInput.Trim();
        var testingUnsaved = candidate is not null;

        if (candidate is null && !_vault.HasSecret(_secretKey))
        {
            Status = CredentialStatus.Failed;
            StatusMessage = "No API key saved yet — type or save one first.";
            return;
        }

        Status = CredentialStatus.Testing;
        StatusMessage = testingUnsaved ? "Testing unsaved key..." : "Testing saved key...";

        try
        {
            var (success, message) = await _testAsync(candidate, CancellationToken.None);
            Status = success ? CredentialStatus.Connected : CredentialStatus.Failed;
            StatusMessage = message;

            if (!success)
            {
                await _activityLog.LogAsync(ActivityEventType.MarketplaceLimitationEncountered,
                    $"{DisplayName} connection test failed: {message}");
            }
        }
        catch (Exception ex)
        {
            Status = CredentialStatus.Failed;
            StatusMessage = $"Test failed: {ex.Message}";
            await _activityLog.LogAsync(ActivityEventType.MarketplaceLimitationEncountered,
                $"{DisplayName} connection test threw an error: {ex.Message}");
        }
    }
}
