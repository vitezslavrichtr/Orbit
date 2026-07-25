using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public sealed class ListingRowDisplay(ScanSnapshotEntity entity, FxRateService fx)
{
    public string SkinName => entity.SkinName;
    public string Marketplace => entity.Marketplace.ToString();
    public string Listed => fx.Money(entity.ListedPrice);
    public string EstValue => fx.Money(entity.EstimatedSellPrice);
    public string Fees => fx.Money(entity.SellingFees);
    public string Profit => fx.Money(entity.Profit, signed: true);
    public bool IsProfitable => entity.Profit >= 0;
    /// <summary>Raw signed profit % so the view can colour it by sign — the column was hardcoded
    /// green, so a loss rendered as a green (positive-looking) figure.</summary>
    public decimal ProfitPercentValue => entity.ProfitPercent;
    public string ProfitPercent => $"{(entity.ProfitPercent >= 0 ? "+" : "")}{entity.ProfitPercent:0.0}%";
    // InvariantCulture keeps the month name in English regardless of the machine's locale.
    public string ScanTime => entity.ScanTimeUtc.ToLocalTime().ToString("MMM d, HH:mm:ss", CultureInfo.InvariantCulture);
}

public partial class ListingsTableTabViewModel : ObservableObject
{
    private readonly ScanSnapshotRepository _snapshotRepository;
    private readonly FxRateService _fx;

    public ObservableCollection<ListingRowDisplay> Rows { get; } = [];

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = "";

    public ListingsTableTabViewModel(ScanSnapshotRepository snapshotRepository, FxRateService fx)
    {
        _snapshotRepository = snapshotRepository;
        _fx = fx;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsLoading = true;
        ErrorMessage = "";
        try
        {
            var recent = await _snapshotRepository.GetRecentAsync(200);
            Rows.Clear();
            foreach (var r in recent) Rows.Add(new ListingRowDisplay(r, _fx));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't load listings: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
