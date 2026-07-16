using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public enum ChartRange { Day, Week, Month, ThreeMonths, Year, Max }

public partial class DashboardViewModel : ObservableObject
{
    private readonly ScanEngine _scanEngine;
    private readonly AppSettingsService _settingsService;
    private readonly PurchaseRepository _purchaseRepository;
    private readonly PurchaseExecutor _purchaseExecutor;
    private readonly Dispatcher _dispatcher;

    private const int MaxVisibleListings = 5;

    public ObservableCollection<ListingRowViewModel> RecentListings { get; } = [];

    /// <summary>Live+Confirmation purchases awaiting the user's decision, surfaced directly on
    /// the dashboard so an approval can't sit unnoticed in the Activity Log tab.</summary>
    public ObservableCollection<PendingPurchaseDisplay> PendingApprovals { get; } = [];

    /// <summary>Fills the remaining feed slots with empty placeholder rows so the feed always
    /// shows MaxVisibleListings rows total, instead of leaving a dead gap once some — but not
    /// all — slots have real listings. Pending-approval cards occupy slots too.</summary>
    public IEnumerable<int> EmptyPlaceholders =>
        Enumerable.Range(0, Math.Max(0, MaxVisibleListings - RecentListings.Count - PendingApprovals.Count));

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "Ready To Scan Markets";
    [ObservableProperty] private string _currency = "USD";
    [ObservableProperty] private decimal _periodValue;
    [ObservableProperty] private decimal _periodChangePercent;
    [ObservableProperty] private string _periodValueLabel = "0.00";
    [ObservableProperty] private string _periodChangeLabel = "+0.0%";
    [ObservableProperty] private string _sessionStatsLabel = "No scans yet this session";
    [ObservableProperty] private ChartRange _selectedRange = ChartRange.Week;
    [ObservableProperty] private bool _emergencyStopActive;

    private int _sessionScans;
    private int _sessionMatches;
    private decimal? _sessionBestPercent;

    public ObservableCollection<double> SparklinePoints { get; } = [];

    public DashboardViewModel(ScanEngine scanEngine, AppSettingsService settingsService,
        PurchaseRepository purchaseRepository, PurchaseExecutor purchaseExecutor)
    {
        _scanEngine = scanEngine;
        _settingsService = settingsService;
        _purchaseRepository = purchaseRepository;
        _purchaseExecutor = purchaseExecutor;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _scanEngine.ListingEvaluated += OnListingEvaluated;
        _scanEngine.ScanCompleted += OnScanCompleted;
        _scanEngine.ScanError += OnScanError;
        _scanEngine.PurchaseOccurred += OnPurchaseOccurred;

        Currency = _settingsService.ScanSettings.DisplayCurrency;
        EmergencyStopActive = _settingsService.SafetySettings.EmergencyStop;
    }

    public async Task InitializeAsync()
    {
        await RefreshPeriodSummaryAsync();
        await RefreshPendingApprovalsAsync();
    }

    private async Task RefreshPendingApprovalsAsync()
    {
        var pending = await _purchaseRepository.GetPendingConfirmationAsync();
        _dispatcher.Invoke(() =>
        {
            PendingApprovals.Clear();
            foreach (var p in pending) PendingApprovals.Add(new PendingPurchaseDisplay(p));
            OnPropertyChanged(nameof(EmptyPlaceholders));
        });
    }

    [RelayCommand]
    private async Task ApprovePendingAsync(int purchaseId)
    {
        await _purchaseExecutor.ConfirmPendingAsync(purchaseId);
        await RefreshPendingApprovalsAsync();
    }

    [RelayCommand]
    private async Task RejectPendingAsync(int purchaseId)
    {
        await _purchaseExecutor.RejectPendingAsync(purchaseId);
        await RefreshPendingApprovalsAsync();
    }

    [RelayCommand]
    private async Task ToggleScanAsync()
    {
        if (_scanEngine.IsRunning)
        {
            await _scanEngine.StopAsync();
            IsScanning = false;
            StatusText = "Ready To Scan Markets";
        }
        else
        {
            if (_settingsService.SafetySettings.EmergencyStop)
            {
                StatusText = "Emergency stop active — clear it first";
                return;
            }
            await _scanEngine.StartAsync();
            IsScanning = true;
            StatusText = "Scanning Markets...";
        }
    }

    [RelayCommand]
    private void OpenListing(ListingRowViewModel? row)
    {
        if (string.IsNullOrWhiteSpace(row?.ListingUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(row.ListingUrl) { UseShellExecute = true });
        }
        catch (Exception)
        {
            StatusText = "Couldn't open the listing";
        }
    }

    [RelayCommand]
    private async Task EmergencyStopAsync()
    {
        await _settingsService.TriggerEmergencyStopAsync();
        await _scanEngine.StopAsync();
        IsScanning = false;
        EmergencyStopActive = true;
        StatusText = "Emergency Stop Active";
    }

    private void OnListingEvaluated(object? sender, ListingEvaluatedEventArgs e)
    {
        if (!e.MatchedFilter) return;

        _dispatcher.Invoke(() =>
        {
            RecentListings.Insert(0, new ListingRowViewModel(e.Listing, e.Profit));
            while (RecentListings.Count > MaxVisibleListings)
            {
                RecentListings.RemoveAt(RecentListings.Count - 1);
            }
            OnPropertyChanged(nameof(EmptyPlaceholders));

            if (_sessionBestPercent is null || e.Profit.ProfitPercent > _sessionBestPercent)
            {
                _sessionBestPercent = e.Profit.ProfitPercent;
            }
        });
    }

    private void OnScanCompleted(object? sender, ScanCompletedEventArgs e)
    {
        _dispatcher.Invoke(() =>
        {
            StatusText = $"{e.ListingsScanned} scanned · {e.Matched} matched · {e.Purchased} bought";

            _sessionScans++;
            _sessionMatches += e.Matched;
            var best = _sessionBestPercent is { } b ? $" · best +{b:0.#}%" : "";
            SessionStatsLabel = $"{_sessionScans} scans · {_sessionMatches} matches{best}";
        });
        _ = RefreshPeriodSummaryAsync();
    }

    private void OnScanError(object? sender, ScanErrorEventArgs e)
    {
        // Full detail is logged to the Activity Log; the status bar only has room for a short pointer to it.
        _dispatcher.Invoke(() => StatusText = "Scan issue — check Activity Log");
    }

    private void OnPurchaseOccurred(object? sender, PurchaseEventArgs e)
    {
        _ = RefreshPeriodSummaryAsync();
        _ = RefreshPendingApprovalsAsync();
    }

    partial void OnSelectedRangeChanged(ChartRange value) => _ = RefreshPeriodSummaryAsync();

    private async Task RefreshPeriodSummaryAsync()
    {
        var since = SelectedRange switch
        {
            ChartRange.Day => DateTimeOffset.UtcNow.AddDays(-1),
            ChartRange.Week => DateTimeOffset.UtcNow.AddDays(-7),
            ChartRange.Month => DateTimeOffset.UtcNow.AddMonths(-1),
            ChartRange.ThreeMonths => DateTimeOffset.UtcNow.AddMonths(-3),
            ChartRange.Year => DateTimeOffset.UtcNow.AddYears(-1),
            _ => DateTimeOffset.MinValue,
        };

        var recent = await _purchaseRepository.GetRecentAsync(500);
        var inRange = recent.Where(p => p.CreatedAtUtc >= since.UtcDateTime &&
            (p.Status == PurchaseStatus.Filled || p.Status == PurchaseStatus.SimulatedFilled)).ToList();

        var totalProfit = inRange.Sum(p => p.ExpectedProfit);
        var totalSpent = inRange.Sum(p => p.PurchasePrice);
        var percent = totalSpent == 0 ? 0m : Math.Round(totalProfit / totalSpent * 100m, 1);

        _dispatcher.Invoke(() =>
        {
            PeriodValue = totalProfit;
            PeriodChangePercent = percent;
            PeriodValueLabel = $"{totalProfit:0.00}{CurrencySymbol(Currency)}";
            PeriodChangeLabel = $"{(percent >= 0 ? "+" : "")}{percent:0.0}%";

            SparklinePoints.Clear();
            var buckets = BuildSparklineBuckets(inRange, since);
            foreach (var b in buckets) SparklinePoints.Add((double)b);
        });
    }

    /// <summary>Suffix symbol per the reference design ("24.13€"); falls back to the code.</summary>
    private static string CurrencySymbol(string currency) => currency.ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        "CZK" => " Kč",
        _ => $" {currency}",
    };

    private static List<decimal> BuildSparklineBuckets(List<PurchaseEntity> purchases, DateTimeOffset since)
    {
        const int bucketCount = 12;
        var now = DateTimeOffset.UtcNow;
        var span = now - since;
        if (span <= TimeSpan.Zero || purchases.Count == 0) return Enumerable.Repeat(0m, bucketCount).ToList();

        var bucketSize = span / bucketCount;
        var buckets = new decimal[bucketCount];
        decimal running = 0;

        foreach (var p in purchases.OrderBy(p => p.CreatedAtUtc))
        {
            var offset = p.CreatedAtUtc - since;
            var index = Math.Clamp((int)(offset / bucketSize), 0, bucketCount - 1);
            running += p.ExpectedProfit;
            buckets[index] = running;
        }

        for (var i = 1; i < bucketCount; i++)
        {
            if (buckets[i] == 0) buckets[i] = buckets[i - 1];
        }

        return buckets.ToList();
    }
}
