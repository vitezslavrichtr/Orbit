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

    public ObservableCollection<BreakdownRow> MarketplaceBreakdown { get; } = [];
    public ObservableCollection<BreakdownRow> TopSkins { get; } = [];

    [ObservableProperty] private StatsPeriod _selectedPeriod = StatsPeriod.Today;
    [ObservableProperty] private bool _isLoading;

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

    public StatisticsViewModel(StatisticsService statistics, AppSettingsService settings)
    {
        _statistics = statistics;
        _settings = settings;
    }

    public Task InitializeAsync() => RefreshAsync();

    partial void OnSelectedPeriodChanged(StatsPeriod value) => _ = RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var symbol = CurrencySymbol(_settings.ScanSettings.DisplayCurrency);
            var s = await _statistics.BuildAsync(SelectedPeriod);

            TotalScansLabel = s.TotalScans.ToString("N0");
            ListingsScannedLabel = s.ListingsScanned.ToString("N0");
            OpportunitiesLabel = s.OpportunitiesFound.ToString("N0");
            PurchasesLabel = s.Purchases.ToString("N0");
            SuccessRateLabel = s.Attempts == 0 ? "—" : $"{s.SuccessRatePercent:0.#}% ({s.Attempts} attempts)";
            AvgProfitLabel = s.OpportunitiesFound == 0
                ? "—"
                : $"{symbol}{s.AverageOpportunityProfit:0.00} ({s.AverageOpportunityProfitPercent:0.#}%)";
            BestTradeLabel = s.BestTradeLabel is null
                ? "—"
                : $"{symbol}{s.BestTradeProfit:0.00} · {s.BestTradeLabel}";
            AvgScanTimeLabel = s.TotalScans == 0 ? "—" : $"{s.AverageScanMs / 1000.0:0.00}s";

            MarketplaceBreakdown.Clear();
            foreach (var b in s.MarketplaceBreakdown)
                MarketplaceBreakdown.Add(new BreakdownRow(b.Label, $"{b.Count} opps", $"{symbol}{b.Value:0.00}"));
            HasMarketplaceBreakdown = MarketplaceBreakdown.Count > 0;

            TopSkins.Clear();
            foreach (var b in s.TopSkins)
                TopSkins.Add(new BreakdownRow(b.Label, $"{b.Count} opps", $"{symbol}{b.Value:0.00}"));
            HasTopSkins = TopSkins.Count > 0;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static string CurrencySymbol(string currency) => currency.ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        _ => "",
    };
}
