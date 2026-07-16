using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Data;

namespace Orbit.App.ViewModels;

public sealed class ListingRowDisplay(ScanSnapshotEntity entity)
{
    public string SkinName => entity.SkinName;
    public string Marketplace => entity.Marketplace.ToString();
    public string Listed => entity.ListedPrice.ToString("0.00");
    public string EstValue => entity.EstimatedSellPrice.ToString("0.00");
    public string Fees => entity.SellingFees.ToString("0.00");
    public string Profit => entity.Profit.ToString("0.00");
    public bool IsProfitable => entity.Profit >= 0;
    public string ProfitPercent => $"{(entity.ProfitPercent >= 0 ? "+" : "")}{entity.ProfitPercent:0.0}%";
    // InvariantCulture keeps the month name in English regardless of the machine's locale.
    public string ScanTime => entity.ScanTimeUtc.ToLocalTime().ToString("MMM d, HH:mm:ss", CultureInfo.InvariantCulture);
}

public partial class ListingsTableTabViewModel : ObservableObject
{
    private readonly ScanSnapshotRepository _snapshotRepository;

    public ObservableCollection<ListingRowDisplay> Rows { get; } = [];

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = "";

    public ListingsTableTabViewModel(ScanSnapshotRepository snapshotRepository)
    {
        _snapshotRepository = snapshotRepository;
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
            foreach (var r in recent) Rows.Add(new ListingRowDisplay(r));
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
