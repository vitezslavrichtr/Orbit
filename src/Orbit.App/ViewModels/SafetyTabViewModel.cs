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
        var settings = new SafetySettings
        {
            TradeMode = IsLiveMode ? TradeMode.Live : TradeMode.Simulation,
            PurchaseMode = IsAutoBuyMode ? PurchaseMode.AutoBuy : PurchaseMode.Confirmation,
            EmergencyStop = EmergencyStopActive,
            MinProfitPercent = decimal.TryParse(MinProfitPercent, out var mp) ? mp : 10m,
            MaxPurchasePrice = decimal.TryParse(MaxPurchasePrice, out var maxP) ? maxP : null,
            MaxDailySpend = decimal.TryParse(MaxDailySpend, out var maxD) ? maxD : null,
            MinLiquidity = int.TryParse(MinLiquidity, out var minLiq) ? minLiq : 1,
            MinHistoricalSales = int.TryParse(MinHistoricalSales, out var minSales) ? minSales : 1,
        };

        await _settingsService.SaveSafetySettingsAsync(settings);
        SaveStatus = "Saved.";
    }
}
