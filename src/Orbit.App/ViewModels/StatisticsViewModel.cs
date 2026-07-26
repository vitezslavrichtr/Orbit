using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public sealed class BreakdownRow(string label, string countLabel, string valueLabel)
{
    public string Label { get; } = label;
    public string CountLabel { get; } = countLabel;
    public string ValueLabel { get; } = valueLabel;
}

public partial class StatisticsViewModel : ObservableObject
{
    private readonly StatisticsService _statistics;
    private readonly AppSettingsService _settings;
    private readonly FxRateService _fx;

    public ObservableCollection<BreakdownRow> MarketplaceBreakdown { get; } = [];
    public ObservableCollection<BreakdownRow> TopSkins { get; } = [];

    [ObservableProperty] private StatsPeriod _selectedPeriod = StatsPeriod.Today;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = "";

    [ObservableProperty] private string _totalScansLabel = "0";
    [ObservableProperty] private string _listingsScannedLabel = "0";
    [ObservableProperty] private string _opportunitiesLabel = "0";
    [ObservableProperty] private string _purchasesLabel = "0";
    [ObservableProperty] private string _successRateLabel = "—";
    [ObservableProperty] private string _avgProfitLabel = "—";
    [ObservableProperty] private string _bestTradeLabel = "—";
    [ObservableProperty] private string _avgScanTimeLabel = "—";
    [ObservableProperty] private bool _hasMarketplaceBreakdown;
    [ObservableProperty] private bool _hasTopSkins;

    public StatisticsViewModel(StatisticsService statistics, AppSettingsService settings, FxRateService fx)
    {
        _statistics = statistics;
        _settings = settings;
        _fx = fx;
    }

    public Task InitializeAsync() => RefreshAsync();

    partial void OnSelectedPeriodChanged(StatsPeriod value) => _ = RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            ErrorMessage = "";
            var s = await _statistics.BuildAsync(SelectedPeriod);

            TotalScansLabel = s.TotalScans.ToString("N0");
            ListingsScannedLabel = s.ListingsScanned.ToString("N0");
            OpportunitiesLabel = s.OpportunitiesFound.ToString("N0");
            PurchasesLabel = s.Purchases.ToString("N0");
            SuccessRateLabel = s.Attempts == 0 ? "—" : $"{s.SuccessRatePercent:0.#}% ({s.Attempts} attempts)";
            AvgProfitLabel = s.OpportunitiesFound == 0
                ? "—"
                : $"{_fx.Money(s.AverageOpportunityProfit)} ({s.AverageOpportunityProfitPercent:0.#}%)";
            // A best OPPORTUNITY (nothing sold yet) must not read as a completed trade.
            BestTradeLabel = s.BestTradeLabel is null
                ? "—"
                : s.BestTradeIsRealized
                    ? $"{_fx.Money(s.BestTradeProfit)} · {s.BestTradeLabel}"
                    : $"{_fx.Money(s.BestTradeProfit)} · {s.BestTradeLabel} (best opportunity — not sold)";
            AvgScanTimeLabel = s.TotalScans == 0 ? "—" : $"{s.AverageScanMs / 1000.0:0.00}s";

            MarketplaceBreakdown.Clear();
            foreach (var b in s.MarketplaceBreakdown)
                MarketplaceBreakdown.Add(new BreakdownRow(b.Label, $"{b.Count} opps", _fx.Money(b.Value)));
            HasMarketplaceBreakdown = MarketplaceBreakdown.Count > 0;

            TopSkins.Clear();
            foreach (var b in s.TopSkins)
                TopSkins.Add(new BreakdownRow(b.Label, $"{b.Count} opps", _fx.Money(b.Value)));
            HasTopSkins = TopSkins.Count > 0;
        }
        catch (Exception ex)
        {
            // Previously uncaught in a fire-and-forget refresh: the page kept showing the old
            // period's figures under the new label with no hint anything had failed.
            ErrorMessage = $"Couldn't load statistics: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
