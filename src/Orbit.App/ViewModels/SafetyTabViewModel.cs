using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public partial class SafetyTabViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;

    // Dirty-tracking: a background settings change (another tab's save, an import, an emergency stop
    // from the Dashboard) used to reload this form unconditionally, silently discarding whatever the
    // user was in the middle of typing into a money-critical field. We now skip that reload while the
    // form has unsaved edits.
    private bool _loadingFromSettings;
    private bool _hasUnsavedEdits;
    private static readonly HashSet<string> EditableInputs = new()
    {
        nameof(MinProfitPercent), nameof(MaxPurchasePrice), nameof(MaxDailySpend),
        nameof(MinLiquidity), nameof(MinHistoricalSales), nameof(IsLiveMode), nameof(IsAutoBuyMode),
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loadingFromSettings && e.PropertyName is { } name && EditableInputs.Contains(name))
            _hasUnsavedEdits = true;
    }

    private const string LiveConfirmationPhrase = "I UNDERSTAND";

    // Pending (what the toggles show) vs persisted (what the engine will actually do). These used to
    // be one value, so flipping a toggle immediately relabelled the card — the Trade Mode caption
    // could read "Simulation — no real money moves" while the saved setting was still Live and the
    // scan loop was buying for real. The captions now describe the PERSISTED state and an explicit
    // hint appears while a toggle is staged but unsaved.
    [NotifyPropertyChangedFor(nameof(HasUnsavedModeChange))]
    [ObservableProperty] private bool _isLiveMode;
    [NotifyPropertyChangedFor(nameof(HasUnsavedModeChange))]
    [ObservableProperty] private bool _isAutoBuyMode;
    [NotifyPropertyChangedFor(nameof(HasUnsavedModeChange))]
    [ObservableProperty] private bool _isLivePersisted;
    [NotifyPropertyChangedFor(nameof(HasUnsavedModeChange))]
    [ObservableProperty] private bool _isAutoBuyPersisted;
    [ObservableProperty] private bool _saveStatusIsError;
    [ObservableProperty] private bool _emergencyStopActive;

    /// <summary>True while a mode toggle has been flipped but not yet saved.</summary>
    public bool HasUnsavedModeChange => IsLiveMode != IsLivePersisted || IsAutoBuyMode != IsAutoBuyPersisted;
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
        // dashboard) — reload so the form never shows stale values, but NOT over unsaved edits.
        _settingsService.SettingsChanged += (_, _) =>
            System.Windows.Application.Current.Dispatcher.Invoke(() => { if (!_hasUnsavedEdits) LoadFromSettings(); });
    }

    private void LoadFromSettings()
    {
        _loadingFromSettings = true;
        try
        {
        var s = _settingsService.SafetySettings;
        IsLiveMode = s.TradeMode == TradeMode.Live;
        IsAutoBuyMode = s.PurchaseMode == PurchaseMode.AutoBuy;
        IsLivePersisted = IsLiveMode;
        IsAutoBuyPersisted = IsAutoBuyMode;
        EmergencyStopActive = s.EmergencyStop;
        MinProfitPercent = s.MinProfitPercent.ToString();
        MaxPurchasePrice = s.MaxPurchasePrice?.ToString();
        MaxDailySpend = s.MaxDailySpend?.ToString();
        MinLiquidity = s.MinLiquidity.ToString();
        MinHistoricalSales = s.MinHistoricalSales.ToString();
        }
        finally
        {
            _loadingFromSettings = false;
            _hasUnsavedEdits = false;
        }
    }

    /// <summary>
    /// Auto-Buy means Orbit purchases matching items with no per-item approval — the most
    /// consequential switch on the page after Live, but it was a single unguarded toggle. Confirm
    /// before enabling it (reverting the toggle if declined). Live is what actually gates real money,
    /// and it has its own I-UNDERSTAND flow, so the copy points that out rather than blocking.
    /// </summary>
    partial void OnIsAutoBuyModeChanged(bool value)
    {
        if (_loadingFromSettings || !value) return;

        var confirm = System.Windows.MessageBox.Show(
            "Auto-Buy lets Orbit purchase matching items on its own, with no per-item approval.\n\n" +
            "It only spends REAL money while Trade Mode is Live (in Simulation these are paper trades). " +
            "Your safety limits still apply.\n\nEnable Auto-Buy?",
            "Orbit — enable Auto-Buy", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.OK) IsAutoBuyMode = false;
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
        if (!TryParseRequired(MinProfitPercent, out var minProfit, out var e1)) { Fail($"Min profit %: {e1}"); return; }
        if (!TryParseOptional(MaxPurchasePrice, out var maxPurchase, out var e2)) { Fail($"Max purchase price: {e2}"); return; }
        if (!TryParseOptional(MaxDailySpend, out var maxDaily, out var e3)) { Fail($"Max daily spend: {e3}"); return; }
        if (!TryParseIntRequired(MinLiquidity, out var minLiq, out var e4)) { Fail($"Min liquidity: {e4}"); return; }
        if (!TryParseIntRequired(MinHistoricalSales, out var minSales, out var e5)) { Fail($"Min historical sales: {e5}"); return; }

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
        // Captions read from the PERSISTED state, so refresh it now that the save landed — otherwise
        // the "unsaved" hint would linger after a successful Save.
        IsLivePersisted = settings.TradeMode == TradeMode.Live;
        IsAutoBuyPersisted = settings.PurchaseMode == PurchaseMode.AutoBuy;
        _hasUnsavedEdits = false; // form now matches persisted state
        Ok($"Saved.{DescribeUncappedSpend(settings)}");
    }

    /// <summary>
    /// Names any spend cap that just saved as "no limit". A blank field legitimately means uncapped,
    /// but it looks identical to a field the user simply hasn't filled in — so a save that removed a
    /// real-money ceiling has to say so out loud rather than reporting a bare "Saved."
    /// Worded harder in Live, where an uncapped setting spends actual money.
    /// </summary>
    private static string DescribeUncappedSpend(SafetySettings settings)
    {
        var uncapped = new List<string>();
        if (settings.MaxPurchasePrice is null) uncapped.Add("max purchase price");
        if (settings.MaxDailySpend is null) uncapped.Add("max daily spend");
        if (uncapped.Count == 0) return "";

        var joined = string.Join(" and ", uncapped);
        return settings.TradeMode == TradeMode.Live
            ? $" Live mode with NO LIMIT on {joined} — Orbit can spend real money without a ceiling."
            : $" No limit set for {joined} — set one before switching to Live.";
    }

    /// <summary>Status message + its severity. SaveStatus used to be painted unconditionally in
    /// success-green by the view, so a rejected save ("Max daily spend: …") read exactly like
    /// "Saved." to anyone skimming for a green light.</summary>
    private void Fail(string message) { SaveStatus = message; SaveStatusIsError = true; }
    private void Ok(string message) { SaveStatus = message; SaveStatusIsError = false; }

    // All three delegate to NumericInput, which rejects group separators. The bare
    // decimal.TryParse(input, out value) these used previously defaults to NumberStyles.Number, and
    // since the app forces InvariantCulture that made "," a THOUSANDS separator — so a user typing
    // "50,00" into Max Daily Spend silently saved a 5000 cap, 100x what they intended, on the very
    // control that limits how much real money Orbit may spend.
    private static bool TryParseRequired(string? input, out decimal value, out string error) =>
        NumericInput.TryParseAmount(input, out value, out error);

    // An empty field legitimately means "no cap"; a non-empty field must parse to a non-negative number.
    private static bool TryParseOptional(string? input, out decimal? value, out string error)
    {
        if (NumericInput.TryParseOptionalAmount(input, out value, out error)) return true;
        if (error == NumericInput.CommaHint) return false;
        error = "enter a number, or clear it for no cap.";
        return false;
    }

    private static bool TryParseIntRequired(string? input, out int value, out string error) =>
        NumericInput.TryParseCount(input, out value, out error);
}
