using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public partial class ScanTabViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;

    // See SafetyTabViewModel for the rationale: don't let a background settings change reload over
    // the user's unsaved edits.
    private bool _loadingFromSettings;
    private bool _hasUnsavedEdits;
    private static readonly HashSet<string> EditableInputs = new()
    {
        nameof(ScanIntervalSeconds), nameof(MaxPurchasesPerScan), nameof(MaxPurchasesPerDay), nameof(DisplayCurrency),
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loadingFromSettings && e.PropertyName is { } name && EditableInputs.Contains(name))
            _hasUnsavedEdits = true;
    }

    [ObservableProperty] private string _scanIntervalSeconds = "30";
    [ObservableProperty] private string _maxPurchasesPerScan = "1";
    [ObservableProperty] private string _maxPurchasesPerDay = "5";
    [ObservableProperty] private string _displayCurrency = "USD";
    [ObservableProperty] private string _saveStatus = "";
    [ObservableProperty] private bool _saveStatusIsError;

    public IReadOnlyList<string> SupportedCurrencies => Currency.Supported;

    public ScanTabViewModel(AppSettingsService settingsService)
    {
        _settingsService = settingsService;
        LoadFromSettings();

        // Settings can change outside this tab (settings import, or the Profile page's own save)
        // — reload so the form never shows stale values, but NOT over unsaved edits.
        _settingsService.SettingsChanged += (_, _) =>
            System.Windows.Application.Current.Dispatcher.Invoke(() => { if (!_hasUnsavedEdits) LoadFromSettings(); });
    }

    private void LoadFromSettings()
    {
        _loadingFromSettings = true;
        try
        {
            var s = _settingsService.ScanSettings;
            ScanIntervalSeconds = ((int)s.ScanInterval.TotalSeconds).ToString();
            MaxPurchasesPerScan = s.MaxPurchasesPerScan.ToString();
            MaxPurchasesPerDay = s.MaxPurchasesPerDay.ToString();
            DisplayCurrency = s.DisplayCurrency;
        }
        finally
        {
            _loadingFromSettings = false;
            _hasUnsavedEdits = false;
        }
    }

    [RelayCommand]
    private void ApplyRecommended()
    {
        ScanIntervalSeconds = "30";
        MaxPurchasesPerScan = "1";
        MaxPurchasesPerDay = "5";
        DisplayCurrency = "USD";
        Ok("Recommended values loaded — press Save to apply.");
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        // Validate before saving. These used to fall back to the factory defaults (30s / 1 / 5) on
        // anything unparseable and STILL report "Saved." — so a typo silently replaced the user's
        // purchase caps with different numbers and told them it worked.
        if (!NumericInput.TryParseCount(ScanIntervalSeconds, out var sec, out var e))
        { Fail($"Scan interval: {e}"); return; }
        // minimum: 1 — a 0 in either cap parses fine but makes the scan loop skip EVERY candidate
        // (`purchasesThisScan >= 0` is always true), so Orbit would scan forever and never buy while
        // still reporting "Saved." Nothing else in the app could explain that, so reject it here and
        // point at the control that actually means "stop buying".
        if (!NumericInput.TryParseCount(MaxPurchasesPerScan, out var mps, out e, minimum: 1))
        { Fail($"Max purchases per scan: {e} At 0, Orbit would scan but never buy — use the Emergency Stop to pause buying."); return; }
        if (!NumericInput.TryParseCount(MaxPurchasesPerDay, out var mpd, out e, minimum: 1))
        { Fail($"Max purchases per day: {e} At 0, Orbit would scan but never buy — use the Emergency Stop to pause buying."); return; }

        // The 5s floor protects the marketplace rate limits; say so instead of clamping silently.
        var clampedInterval = Math.Max(5, sec);
        var intervalNote = clampedInterval != sec ? $" Scan interval raised to the {clampedInterval}s minimum." : "";

        // Only the fields this tab owns. Everything else (notifications, all the Discord settings)
        // carries through automatically via `with` — it used to be a hand-written 16-line copy that
        // silently reset any field someone forgot to list, which shipped as a bug once already.
        var settings = _settingsService.ScanSettings with
        {
            ScanInterval = TimeSpan.FromSeconds(clampedInterval),
            MaxPurchasesPerScan = mps,
            MaxPurchasesPerDay = mpd,
            DisplayCurrency = string.IsNullOrWhiteSpace(DisplayCurrency) ? "USD" : DisplayCurrency.ToUpperInvariant(),
        };

        await _settingsService.SaveScanSettingsAsync(settings);
        ScanIntervalSeconds = clampedInterval.ToString(CultureInfo.InvariantCulture);
        _hasUnsavedEdits = false;
        Ok($"Saved.{intervalNote}");
    }

    /// <summary>Status message + severity — the view painted SaveStatus unconditionally green, so a
    /// rejected save read exactly like a successful one.</summary>
    private void Fail(string message) { SaveStatus = message; SaveStatusIsError = true; }
    private void Ok(string message) { SaveStatus = message; SaveStatusIsError = false; }
}
