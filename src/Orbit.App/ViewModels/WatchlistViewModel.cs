using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Data;

namespace Orbit.App.ViewModels;

/// <summary>One watchlist entry as shown in the list.</summary>
public sealed class WatchlistRow(WatchlistEntity entity)
{
    public int Id => entity.Id;
    public bool Enabled => entity.Enabled;
    public string SkinName => string.IsNullOrWhiteSpace(entity.SkinName) ? "(any skin)" : entity.SkinName;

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

public partial class WatchlistViewModel : ObservableObject
{
    private readonly WatchlistRepository _repository;
    private readonly Dispatcher _dispatcher;

    public ObservableCollection<WatchlistRow> Entries { get; } = [];

    [ObservableProperty] private bool _hasEntries;

    // Add form.
    [ObservableProperty] private string _skinNameInput = "";
    [ObservableProperty] private string _maxPriceInput = "";
    [ObservableProperty] private string _maxFloatInput = "";
    [ObservableProperty] private string _minProfitInput = "";
    [ObservableProperty] private string _addError = "";

    public WatchlistViewModel(WatchlistRepository repository)
    {
        _repository = repository;
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    public Task InitializeAsync() => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var all = await _repository.GetAllAsync();
        _dispatcher.Invoke(() =>
        {
            Entries.Clear();
            foreach (var e in all) Entries.Add(new WatchlistRow(e));
            HasEntries = Entries.Count > 0;
        });
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        // Require at least a skin name or one threshold, so an empty form can't create a
        // match-everything alert by accident.
        if (string.IsNullOrWhiteSpace(SkinNameInput)
            && string.IsNullOrWhiteSpace(MaxPriceInput)
            && string.IsNullOrWhiteSpace(MaxFloatInput)
            && string.IsNullOrWhiteSpace(MinProfitInput))
        {
            AddError = "Enter a skin name or at least one threshold.";
            return;
        }

        if (!TryParseOptionalDecimal(MaxPriceInput, out var maxPrice)) { AddError = "Max price must be a number."; return; }
        if (!TryParseOptionalDouble(MaxFloatInput, out var maxFloat)) { AddError = "Max float must be a number."; return; }
        if (!TryParseOptionalDecimal(MinProfitInput, out var minProfit)) { AddError = "Min profit % must be a number."; return; }

        await _repository.AddAsync(new WatchlistEntity
        {
            SkinName = SkinNameInput.Trim(),
            MaxPrice = maxPrice,
            MaxFloat = maxFloat,
            MinProfitPercent = minProfit,
            Enabled = true,
            CreatedAtUtc = DateTime.UtcNow,
        });

        SkinNameInput = MaxPriceInput = MaxFloatInput = MinProfitInput = "";
        AddError = "";
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync(int id)
    {
        var row = Entries.FirstOrDefault(e => e.Id == id);
        if (row is null) return;
        await _repository.SetEnabledAsync(id, !row.Enabled);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteAsync(int id)
    {
        await _repository.DeleteAsync(id);
        await RefreshAsync();
    }

    private static bool TryParseOptionalDecimal(string? input, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(input)) return true;
        if (decimal.TryParse(input, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v >= 0)
        {
            value = v;
            return true;
        }
        return false;
    }

    private static bool TryParseOptionalDouble(string? input, out double? value)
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
}
