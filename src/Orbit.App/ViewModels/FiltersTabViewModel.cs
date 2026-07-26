using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.App.Services;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public sealed class BlacklistEntryDisplay(BlacklistEntity entity)
{
    public int Id => entity.Id;
    public string Name => entity.SkinNameOrAssetId;
    public string AddedLabel => entity.AddedAtUtc.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture);
}

public sealed class WearOption(SkinWear wear, string label) : ObservableObject
{
    public SkinWear Wear { get; } = wear;
    public string Label { get; } = label;
    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

public sealed class MarketplaceOption(Marketplace marketplace) : ObservableObject
{
    public Marketplace Marketplace { get; } = marketplace;
    public string Label => Marketplace.ToString();
    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

/// <summary>One watchlist entry as shown in the Watchlist card, next to Blacklist.</summary>
/// <param name="nameIsUnmatchable">True when this entry's skin name is not a real catalog skin, so
/// exact matching can never fire it. Applies to entries saved under the old free-form "contains"
/// field (e.g. just "AK-47"): they look fine in the list but would silently never alert, so the row
/// says so instead of leaving the user waiting for an alert that can't come.</param>
public sealed class WatchlistRow(WatchlistEntity entity, bool nameIsUnmatchable = false)
{
    public int Id => entity.Id;
    public bool Enabled => entity.Enabled;
    public string SkinName => string.IsNullOrWhiteSpace(entity.SkinName) ? "(any skin)" : entity.SkinName;
    public string? IconUrl => entity.IconUrl;
    public bool HasIcon => !string.IsNullOrWhiteSpace(entity.IconUrl);
    public bool NameIsUnmatchable { get; } = nameIsUnmatchable;
    public string UnmatchableHint => "Not a recognised skin — remove and re-add it from the dropdown.";

    public string ThresholdsLabel
    {
        get
        {
            var parts = new List<string>();
            if (entity.MaxPrice is { } p) parts.Add($"≤ {p:0.00}");
            if (entity.MaxFloat is { } f) parts.Add($"float ≤ {f.ToString("0.####", CultureInfo.InvariantCulture)}");
            if (entity.MinProfitPercent is { } pr) parts.Add($"profit ≥ {pr:0.#}%");
            return parts.Count == 0 ? "any listing" : string.Join("  ·  ", parts);
        }
    }

    public string LastAlertedLabel => entity.LastAlertedAtUtc is { } t
        ? $"last alert {t.ToLocalTime():MMM d, HH:mm}"
        : "no alerts yet";
}

public partial class FiltersTabViewModel : ObservableObject
{
    private readonly AppSettingsService _settingsService;
    private readonly BlacklistRepository _blacklist;
    private readonly WatchlistRepository _watchlist;
    private readonly SkinCatalogService _skinCatalog;

    /// <summary>The Blacklist and Watchlist skin pickers: the same component, two instances. The
    /// autocomplete behaviour lives once in SkinSearchViewModel and its dropdown markup once in
    /// SettingsView's SkinSuggestionItemTemplate, so the two pickers can't drift apart.</summary>
    public SkinSearchViewModel BlacklistSearch { get; }
    public SkinSearchViewModel WatchSearch { get; }

    public ObservableCollection<BlacklistEntryDisplay> BlacklistEntries { get; } = [];
    public ObservableCollection<string> PresetNames { get; } = [];
    public ObservableCollection<WatchlistRow> WatchlistEntries { get; } = [];

    [ObservableProperty] private string _newPresetName = "";

    [ObservableProperty] private string? _minPrice;
    [ObservableProperty] private string? _maxPrice;
    [ObservableProperty] private string? _minProfit;
    [ObservableProperty] private string? _minProfitPercent;
    [ObservableProperty] private string? _minLiquidity;
    [ObservableProperty] private string? _skinNameContains;
    [ObservableProperty] private string _saveStatus = "";
    [ObservableProperty] private bool _saveStatusIsError;

    // Watchlist add form. The skin itself comes from WatchSearch (catalog-backed), not a text field.
    [ObservableProperty] private string _watchMaxPriceInput = "";
    [ObservableProperty] private string _watchMaxFloatInput = "";
    [ObservableProperty] private string _watchMinProfitInput = "";
    [ObservableProperty] private string _watchAddError = "";
    [ObservableProperty] private bool _hasWatchlistEntries;

    public List<WearOption> Wears { get; } =
    [
        new(SkinWear.FactoryNew, "FN"),
        new(SkinWear.MinimalWear, "MW"),
        new(SkinWear.FieldTested, "FT"),
        new(SkinWear.WellWorn, "WW"),
        new(SkinWear.BattleScarred, "BS"),
    ];

    // Only marketplaces the app can actually scan listings from. Price aggregators
    // (PriceEmpire) and not-yet-integrated shops don't belong in the filter.
    public List<MarketplaceOption> Marketplaces { get; } = [new(Marketplace.CSFloat)];

    public FiltersTabViewModel(AppSettingsService settingsService, BlacklistRepository blacklist,
        WatchlistRepository watchlist, SkinCatalogService skinCatalog)
    {
        _settingsService = settingsService;
        _blacklist = blacklist;
        _watchlist = watchlist;
        _skinCatalog = skinCatalog;
        _skinCatalog.EnsureLoading();
        BlacklistSearch = new SkinSearchViewModel(skinCatalog);
        WatchSearch = new SkinSearchViewModel(skinCatalog);
        // The wear/marketplace chips are user edits too, but they're child objects — a filter
        // reload would silently reset them along with the text fields, so treat any change to them
        // as an unsaved edit (unless we're the ones loading).
        foreach (var w in Wears) w.PropertyChanged += OnFilterChipChanged;
        foreach (var m in Marketplaces) m.PropertyChanged += OnFilterChipChanged;
        LoadFromSettings();
        _ = RefreshBlacklistAsync();
        _ = RefreshPresetsAsync();
        _ = RefreshWatchlistAsync();

        // Settings can change outside this tab (settings import) — reload the fields so the
        // form never shows stale values, but NOT over unsaved edits.
        _settingsService.SettingsChanged += (_, _) =>
            System.Windows.Application.Current.Dispatcher.Invoke(() => { if (!_hasUnsavedFilterEdits) LoadFromSettings(); });
    }

    private async Task RefreshPresetsAsync()
    {
        var presets = await _settingsService.GetFilterPresetsAsync();
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            PresetNames.Clear();
            foreach (var name in presets.Keys.OrderBy(n => n)) PresetNames.Add(name);
        });
    }

    [RelayCommand]
    private async Task SavePresetAsync()
    {
        var name = NewPresetName.Trim();
        if (name.Length == 0) return;

        if (!TryBuildCriteriaFromFields(out var criteria, out var error))
        {
            Fail(error);
            return;
        }

        var presets = await _settingsService.GetFilterPresetsAsync();
        presets[name] = criteria;
        await _settingsService.SaveFilterPresetsAsync(presets);
        NewPresetName = "";
        await RefreshPresetsAsync();
        Ok($"Preset \"{name}\" saved.");
    }

    /// <summary>Loading a preset applies it immediately — one click to switch strategies.</summary>
    [RelayCommand]
    private async Task LoadPresetAsync(string name)
    {
        var presets = await _settingsService.GetFilterPresetsAsync();
        if (!presets.TryGetValue(name, out var criteria)) return;

        await _settingsService.SaveFilterCriteriaAsync(criteria);
        LoadFromSettings();
        Ok($"Preset \"{name}\" applied.");
    }

    [RelayCommand]
    private async Task DeletePresetAsync(string name)
    {
        var presets = await _settingsService.GetFilterPresetsAsync();
        if (!presets.Remove(name)) return;
        await _settingsService.SaveFilterPresetsAsync(presets);
        await RefreshPresetsAsync();
        Ok($"Preset \"{name}\" deleted.");
    }

    private async Task RefreshBlacklistAsync()
    {
        var entries = await _blacklist.GetAllAsync();
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            BlacklistEntries.Clear();
            foreach (var e in entries) BlacklistEntries.Add(new BlacklistEntryDisplay(e));
        });
    }

    [RelayCommand]
    private async Task AddBlacklistEntryAsync()
    {
        // Free text stays valid here: the blacklist deliberately also accepts a raw asset id, so it
        // can't require a catalog match the way the watchlist picker does.
        var value = BlacklistSearch.Query.Trim();
        if (value.Length == 0) return;
        await _blacklist.AddAsync(value, reason: null);
        BlacklistSearch.Clear();
        await RefreshBlacklistAsync();
    }

    [RelayCommand]
    private async Task RemoveBlacklistEntryAsync(int id)
    {
        await _blacklist.RemoveAsync(id);
        await RefreshBlacklistAsync();
    }

    private async Task RefreshWatchlistAsync()
    {
        var all = await _watchlist.GetAllAsync();
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            WatchlistEntries.Clear();
            foreach (var e in all) WatchlistEntries.Add(new WatchlistRow(e, IsUnmatchable(e.SkinName)));
            HasWatchlistEntries = WatchlistEntries.Count > 0;
        });
    }

    [RelayCommand]
    private async Task AddWatchAsync()
    {
        var typedSkin = WatchSearch.Query.Trim();

        // Require at least a skin or one threshold, so an empty form can't create a
        // match-everything alert by accident.
        if (typedSkin.Length == 0
            && string.IsNullOrWhiteSpace(WatchMaxPriceInput)
            && string.IsNullOrWhiteSpace(WatchMaxFloatInput)
            && string.IsNullOrWhiteSpace(WatchMinProfitInput))
        {
            WatchAddError = "Pick a skin or set at least one threshold.";
            return;
        }

        // The watched name must be a REAL catalog skin, because matching is now exact — a typo would
        // otherwise save an entry that can never fire. Skipped when the catalog isn't loaded
        // (offline/first run), since rejecting everything then would make the feature unusable;
        // in that case the name is taken as typed, exactly as before.
        SkinCatalogEntry? resolved = null;
        if (typedSkin.Length > 0 && WatchSearch.CanValidate)
        {
            resolved = WatchSearch.Resolve();
            if (resolved is null)
            {
                WatchAddError = "Pick a skin from the dropdown — matching is exact, so a partial name won't alert.";
                return;
            }
        }

        if (!TryParseOptionalDecimal(WatchMaxPriceInput, out var maxPrice)) { WatchAddError = "Max price must be a number."; return; }
        if (!TryParseOptionalFloat(WatchMaxFloatInput, out var maxFloat)) { WatchAddError = "Max float must be a number."; return; }
        if (!TryParseOptionalDecimal(WatchMinProfitInput, out var minProfit)) { WatchAddError = "Min profit % must be a number."; return; }

        await _watchlist.AddAsync(new WatchlistEntity
        {
            // The catalog's canonical name when resolved, so casing/spacing always matches what the
            // scan engine compares against.
            SkinName = resolved?.Name ?? typedSkin,
            IconUrl = resolved?.Image,
            MaxPrice = maxPrice,
            MaxFloat = maxFloat,
            MinProfitPercent = minProfit,
            Enabled = true,
            CreatedAtUtc = DateTime.UtcNow,
        });

        WatchSearch.Clear();
        WatchMaxPriceInput = WatchMaxFloatInput = WatchMinProfitInput = "";
        WatchAddError = "";
        await RefreshWatchlistAsync();
    }

    /// <summary>A saved watch name that isn't a real catalog skin can never match, since matching is
    /// exact. Only claimed when the catalog is actually loaded — offline we can't know, and flagging
    /// every entry then would be worse than saying nothing.</summary>
    private bool IsUnmatchable(string skinName) =>
        !string.IsNullOrWhiteSpace(skinName) && _skinCatalog.IsLoaded && _skinCatalog.Find(skinName) is null;

    [RelayCommand]
    private async Task ToggleWatchEnabledAsync(int id)
    {
        var row = WatchlistEntries.FirstOrDefault(e => e.Id == id);
        if (row is null) return;
        await _watchlist.SetEnabledAsync(id, !row.Enabled);
        await RefreshWatchlistAsync();
    }

    [RelayCommand]
    private async Task DeleteWatchAsync(int id)
    {
        await _watchlist.DeleteAsync(id);
        await RefreshWatchlistAsync();
    }

    // Strict (no thousands separators) so a watchlist max-price of "1,50" can't become 150.
    private static bool TryParseOptionalDecimal(string? input, out decimal? value) =>
        NumericInput.TryParseOptionalAmount(input, out value, out _);

    private static bool TryParseOptionalFloat(string? input, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(input)) return true;
        if (double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 1)
        {
            value = v;
            return true;
        }
        return false;
    }

    // See SafetyTabViewModel: don't let a background settings change reload over unsaved edits.
    private bool _loadingFromSettings;
    private bool _hasUnsavedFilterEdits;
    private static readonly HashSet<string> EditableFilterInputs = new()
    {
        nameof(MinPrice), nameof(MaxPrice), nameof(MinProfit), nameof(MinProfitPercent),
        nameof(MinLiquidity), nameof(SkinNameContains),
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loadingFromSettings && e.PropertyName is { } name && EditableFilterInputs.Contains(name))
            _hasUnsavedFilterEdits = true;
    }

    private void OnFilterChipChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_loadingFromSettings) _hasUnsavedFilterEdits = true;
    }

    private void LoadFromSettings()
    {
        _loadingFromSettings = true;
        try
        {
            // FilterCriteria's own defaults already hold the recommended values, so whatever comes
            // back here — default or previously saved — is genuinely what's active, no separate
            // "nothing saved yet" case needed.
            var f = _settingsService.FilterCriteria;
            MinPrice = f.MinPrice?.ToString();
            MaxPrice = f.MaxPrice?.ToString();
            MinProfit = f.MinProfit?.ToString();
            MinProfitPercent = f.MinProfitPercent?.ToString();
            MinLiquidity = f.MinLiquidity?.ToString();
            SkinNameContains = f.SkinNameContains;

            foreach (var w in Wears) w.IsSelected = f.Wears?.Contains(w.Wear) ?? false;
            foreach (var m in Marketplaces) m.IsSelected = f.Marketplaces?.Contains(m.Marketplace) ?? (m.Marketplace == Marketplace.CSFloat);
        }
        finally
        {
            _loadingFromSettings = false;
            _hasUnsavedFilterEdits = false;
        }
    }

    /// <summary>Testing-friendly starting point: $1–$100 items at ≥5% profit on CSFloat,
    /// all wears. The user still has to press Save for these to take effect.</summary>
    [RelayCommand]
    private void ApplyRecommended()
    {
        MinPrice = "1";
        MaxPrice = "100";
        MinProfit = null;
        MinProfitPercent = "5";
        MinLiquidity = null;
        SkinNameContains = null;
        foreach (var w in Wears) w.IsSelected = false;
        foreach (var m in Marketplaces) m.IsSelected = m.Marketplace == Marketplace.CSFloat;
        Ok("Recommended values loaded — press Save to apply.");
    }

    /// <summary>
    /// Builds the criteria, or reports which field is wrong. Every numeric field is parsed strictly
    /// via <see cref="NumericInput"/>: the previous helpers used a bare TryParse that (a) treated a
    /// decimal comma as a thousands separator — so "1,50" in Max Price became a 150 buy ceiling —
    /// and (b) silently returned null ("no filter") for anything unparseable while Save still
    /// reported "Saved.". Both silently changed which items Orbit would buy.
    /// </summary>
    private bool TryBuildCriteriaFromFields(out FilterCriteria criteria, out string error)
    {
        criteria = new FilterCriteria();

        if (!NumericInput.TryParseOptionalAmount(MinPrice, out var minPrice, out var e))
        { error = $"Min price: {e}"; return false; }
        if (!NumericInput.TryParseOptionalAmount(MaxPrice, out var maxPrice, out e))
        { error = $"Max price: {e}"; return false; }
        if (!NumericInput.TryParseOptionalAmount(MinProfit, out var minProfit, out e))
        { error = $"Min profit: {e}"; return false; }
        if (!NumericInput.TryParseOptionalAmount(MinProfitPercent, out var minProfitPercent, out e))
        { error = $"Min profit %: {e}"; return false; }
        if (!NumericInput.TryParseOptionalCount(MinLiquidity, out var minLiquidity, out e))
        { error = $"Min liquidity: {e}"; return false; }

        if (minPrice is { } lo && maxPrice is { } hi && lo > hi)
        { error = "Min price can't be higher than max price."; return false; }

        criteria = new FilterCriteria
        {
            MinPrice = minPrice,
            MaxPrice = maxPrice,
            MinProfit = minProfit,
            MinProfitPercent = minProfitPercent,
            MinLiquidity = minLiquidity,
            SkinNameContains = string.IsNullOrWhiteSpace(SkinNameContains) ? null : SkinNameContains,
            Wears = Wears.Where(w => w.IsSelected).Select(w => w.Wear).ToList(),
            Marketplaces = Marketplaces.Where(m => m.IsSelected).Select(m => m.Marketplace).ToList(),
        };
        error = "";
        return true;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!TryBuildCriteriaFromFields(out var criteria, out var error))
        {
            Fail(error);
            return;
        }
        await _settingsService.SaveFilterCriteriaAsync(criteria);
        _hasUnsavedFilterEdits = false;
        Ok("Saved.");
    }

    /// <summary>Status message + severity — the view painted SaveStatus unconditionally green, so a
    /// rejected save read exactly like a successful one.</summary>
    private void Fail(string message) { SaveStatus = message; SaveStatusIsError = true; }
    private void Ok(string message) { SaveStatus = message; SaveStatusIsError = false; }
}
