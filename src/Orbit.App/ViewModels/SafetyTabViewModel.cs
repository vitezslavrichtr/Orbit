using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public partial class SafetyTabViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;

    private const string LiveConfirmationPhrase = "I UNDERSTAND";

    [ObservableProperty] private bool _isLiveMode;
    [ObservableProperty] private bool _isAutoBuyMode;
    [ObservableProperty] private bool _emergencyStopActive;
    [ObservableProperty] private string _minProfitPercent = "10";
    [ObservableProperty] private string? _maxPurchasePrice;
    [ObservableProperty] private string? _maxDailySpend;
    [ObservableProperty] private string _minLiquidity = "1";
    [ObservableProperty] private string _minHistoricalSales = "1";
    [ObservableProperty] private string _saveStatus = "";
    [ObservableProperty] private bool _showLiveConfirmationPrompt;
    [ObservableProperty] private string _liveConfirmationInput = "";
    [ObservableProperty] private string _liveConfirmationError = "";

    public SafetyTabViewModel(AppSettingsService settingsService)
    {
        _settingsService = settingsService;
        LoadFromSettings();

        // Settings can change outside this tab (settings import, emergency stop from the
        // dashboard) — reload so the form never shows stale values.
        _settingsService.SettingsChanged += (_, _) =>
            System.Windows.Application.Current.Dispatcher.Invoke(LoadFromSettings);
    }

    private void LoadFromSettings()
    {
        var s = _settingsService.SafetySettings;
        IsLiveMode = s.TradeMode == TradeMode.Live;
        IsAutoBuyMode = s.PurchaseMode == PurchaseMode.AutoBuy;
        EmergencyStopActive = s.EmergencyStop;
        MinProfitPercent = s.MinProfitPercent.ToString();
        MaxPurchasePrice = s.MaxPurchasePrice?.ToString();
        MaxDailySpend = s.MaxDailySpend?.ToString();
        MinLiquidity = s.MinLiquidity.ToString();
        MinHistoricalSales = s.MinHistoricalSales.ToString();
    }

    [RelayCommand]
    private void RequestEnableLive()
    {
        if (IsLiveMode) return;
        ShowLiveConfirmationPrompt = true;
        LiveConfirmationInput = "";
        LiveConfirmationError = "";
    }

    [RelayCommand]
    private void ConfirmEnableLive()
    {
        if (!string.Equals(LiveConfirmationInput.Trim(), LiveConfirmationPhrase, StringComparison.Ordinal))
        {
            LiveConfirmationError = $"Type \"{LiveConfirmationPhrase}\" exactly to enable Live trading.";
            return;
        }

        IsLiveMode = true;
        ShowLiveConfirmationPrompt = false;
    }

    [RelayCommand]
    private void CancelEnableLive()
    {
        ShowLiveConfirmationPrompt = false;
        IsLiveMode = false;
        OnPropertyChanged(nameof(IsLiveMode));
    }

    [RelayCommand]
    private void DisableLive() => IsLiveMode = false;

    [RelayCommand]
    private async Task ClearEmergencyStopAsync()
    {
        var s = _settingsService.SafetySettings;
        await _settingsService.SaveSafetySettingsAsync(new SafetySettings
        {
            TradeMode = s.TradeMode,
            PurchaseMode = s.PurchaseMode,
            EmergencyStop = false,
            MinProfitPercent = s.MinProfitPercent,
            MaxPurchasePrice = s.MaxPurchasePrice,
            MaxDailySpend = s.MaxDailySpend,
            MinLiquidity = s.MinLiquidity,
            MinHistoricalSales = s.MinHistoricalSales,
        });
        EmergencyStopActive = false;
    }

    /// <summary>Testing-friendly guardrails; mode toggles are left untouched.
    /// The user still has to press Save for these to take effect.</summary>
    [RelayCommand]
    private void ApplyRecommended()
    {
        MinProfitPercent = "10";
        MaxPurchasePrice = "50";
        MaxDailySpend = "200";
        MinLiquidity = "1";
        MinHistoricalSales = "1";
        SaveStatus = "Recommended values loaded — press Save to apply.";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // Validate before building the settings. A cap field that is non-empty but unparseable
        // must NOT silently coalesce to null — null means "no cap", so a typo like "50,00" used
        // to delete a spend limit while cheerfully showing "Saved." An empty field is the only
        // legitimate way to mean "no cap".
        if (!TryParseRequired(MinProfitPercent, out var minProfit, out var e1)) { SaveStatus = $"Min profit %: {e1}"; return; }
        if (!TryParseOptional(MaxPurchasePrice, out var maxPurchase, out var e2)) { SaveStatus = $"Max purchase price: {e2}"; return; }
        if (!TryParseOptional(MaxDailySpend, out var maxDaily, out var e3)) { SaveStatus = $"Max daily spend: {e3}"; return; }
        if (!TryParseIntRequired(MinLiquidity, out var minLiq, out var e4)) { SaveStatus = $"Min liquidity: {e4}"; return; }
        if (!TryParseIntRequired(MinHistoricalSales, out var minSales, out var e5)) { SaveStatus = $"Min historical sales: {e5}"; return; }

        var settings = new SafetySettings
        {
            TradeMode = IsLiveMode ? TradeMode.Live : TradeMode.Simulation,
            PurchaseMode = IsAutoBuyMode ? PurchaseMode.AutoBuy : PurchaseMode.Confirmation,
            EmergencyStop = EmergencyStopActive,
            MinProfitPercent = minProfit,
            MaxPurchasePrice = maxPurchase,
            MaxDailySpend = maxDaily,
            MinLiquidity = minLiq,
            MinHistoricalSales = minSales,
        };

        await _settingsService.SaveSafetySettingsAsync(settings);
        SaveStatus = "Saved.";
    }

    private static bool TryParseRequired(string? input, out decimal value, out string error)
    {
        if (decimal.TryParse(input, out value) && value >= 0) { error = ""; return true; }
        value = 0m; error = "enter a number (e.g. 10)."; return false;
    }

    // An empty field legitimately means "no cap"; a non-empty field must parse to a non-negative number.
    private static bool TryParseOptional(string? input, out decimal? value, out string error)
    {
        if (string.IsNullOrWhiteSpace(input)) { value = null; error = ""; return true; }
        if (decimal.TryParse(input, out var parsed) && parsed >= 0) { value = parsed; error = ""; return true; }
        value = null; error = "enter a number, or clear it for no cap."; return false;
    }

    private static bool TryParseIntRequired(string? input, out int value, out string error)
    {
        if (int.TryParse(input, out value) && value >= 0) { error = ""; return true; }
        value = 0; error = "enter a whole number (e.g. 1)."; return false;
    }
}
