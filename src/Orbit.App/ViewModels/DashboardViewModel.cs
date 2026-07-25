using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;
using Orbit.Security;

namespace Orbit.App.ViewModels;

public enum ChartRange { Day, Week, Month, ThreeMonths, Year, Max }

public partial class DashboardViewModel : ObservableObject
{
    private readonly ScanEngine _scanEngine;
    private readonly AppSettingsService _settingsService;
    private readonly PurchaseRepository _purchaseRepository;
    private readonly PurchaseExecutor _purchaseExecutor;
    private readonly PortfolioService _portfolioService;
    private readonly StatisticsService _statisticsService;
    private readonly SecretVault _vault;
    private readonly FxRateService _fx;
    private readonly Dispatcher _dispatcher;

    /// <summary>Raised when the user clicks the missing-key banner's "Add key" action — the
    /// shell handles the actual navigation since this VM has no notion of other pages.</summary>
    public event EventHandler? ApiKeySetupRequested;

    /// <summary>Every currency the inline picker (opened by clicking the currency pill) offers.</summary>
    public IReadOnlyList<string> SupportedCurrencies => DiscordEmbedFormatter.SupportedCurrencies;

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

    /// <summary>True while the feed has nothing real to show yet — drives the "start scanning to
    /// see live listings here" placeholder instead of just a wall of empty gray boxes.</summary>
    public bool HasNoListings => RecentListings.Count == 0 && PendingApprovals.Count == 0;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _statusText = "Ready To Scan Markets";
    [ObservableProperty] private string _currency = "USD";
    [ObservableProperty] private bool _isCurrencyPickerOpen;
    [ObservableProperty] private decimal _periodValue;
    [ObservableProperty] private decimal _periodChangePercent;
    [ObservableProperty] private string _periodValueLabel = "0.00";
    [ObservableProperty] private string _periodChangeLabel = "+0.0%";
    [ObservableProperty] private string _sessionStatsLabel = "No scans yet this session";
    [ObservableProperty] private ChartRange _selectedRange = ChartRange.Week;
    [ObservableProperty] private bool _emergencyStopActive;

    // Real KPIs (were placeholder / expected-profit before).
    [ObservableProperty] private string _todayProfitLabel = "—";
    [ObservableProperty] private decimal _todayProfit;
    [ObservableProperty] private string _unrealizedLabel = "—";
    [ObservableProperty] private decimal _unrealized;
    [ObservableProperty] private string _winRateLabel = "—";
    [ObservableProperty] private string _capitalUsedLabel = "—";
    [ObservableProperty] private string _opportunitiesTodayLabel = "0";
    [ObservableProperty] private bool _showMissingKeyBanner;

    private int _sessionScans;
    private int _sessionMatches;
    private decimal? _sessionBestPercent;

    public ObservableCollection<double> SparklinePoints { get; } = [];

    public DashboardViewModel(ScanEngine scanEngine, AppSettingsService settingsService,
        PurchaseRepository purchaseRepository, PurchaseExecutor purchaseExecutor,
        PortfolioService portfolioService, StatisticsService statisticsService, SecretVault vault,
        FxRateService fx)
    {
        _scanEngine = scanEngine;
        _settingsService = settingsService;
        _purchaseRepository = purchaseRepository;
        _purchaseExecutor = purchaseExecutor;
        _portfolioService = portfolioService;
        _statisticsService = statisticsService;
        _vault = vault;
        _fx = fx;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _scanEngine.ListingEvaluated += OnListingEvaluated;
        _scanEngine.ScanCompleted += OnScanCompleted;
        _scanEngine.ScanError += OnScanError;
        _scanEngine.PurchaseOccurred += OnPurchaseOccurred;
        _scanEngine.RunningStateChanged += OnRunningStateChanged;
        // Otherwise, changing the currency from Settings' own dropdown would leave this pill
        // showing the stale value until the app restarted.
        _settingsService.SettingsChanged += (_, _) => _dispatcher.BeginInvoke(() => Currency = _settingsService.ScanSettings.DisplayCurrency);
        // Money labels are converted at render time, so new rates must re-render them.
        _fx.RatesChanged += (_, _) => _dispatcher.BeginInvoke(() => { _ = RefreshRealizedAsync(); _ = RefreshPortfolioKpisAsync(); });

        Currency = _settingsService.ScanSettings.DisplayCurrency;
        EmergencyStopActive = _settingsService.SafetySettings.EmergencyStop;
    }

    public async Task InitializeAsync() => await RefreshAsync();

    /// <summary>Full refresh: realized equity curve (cheap, DB-only) + portfolio KPIs (values
    /// holdings against the market, so more expensive) + pending approvals + the missing-key
    /// check (so the banner disappears the moment the user saves a key and comes back).</summary>
    public async Task RefreshAsync()
    {
        ShowMissingKeyBanner = !_vault.HasSecret(CredentialKeys.CSFloatApiKey);
        await RefreshRealizedAsync();
        await RefreshPortfolioKpisAsync();
        await RefreshPendingApprovalsAsync();
    }

    [RelayCommand]
    private void GoToApiSetup() => ApiKeySetupRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ToggleCurrencyPicker() => IsCurrencyPickerOpen = !IsCurrencyPickerOpen;

    [RelayCommand]
    private async Task SelectCurrencyAsync(string currency)
    {
        IsCurrencyPickerOpen = false;
        if (currency == Currency) return;
        Currency = currency;
        await _settingsService.SetDisplayCurrencyAsync(currency);
        // Force a rate refresh for the newly chosen currency so the switch converts immediately
        // rather than showing the USD fallback until the next hourly refresh.
        await _fx.RefreshAsync(force: true);
        await RefreshAsync();
    }

    private async Task RefreshPendingApprovalsAsync()
    {
        var pending = await _purchaseRepository.GetPendingConfirmationAsync();
        _ = _dispatcher.BeginInvoke(() =>
        {
            PendingApprovals.Clear();
            foreach (var p in pending) PendingApprovals.Add(new PendingPurchaseDisplay(p, _fx));
            OnPropertyChanged(nameof(EmptyPlaceholders));
            OnPropertyChanged(nameof(HasNoListings));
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

        _dispatcher.BeginInvoke(() =>
        {
            RecentListings.Insert(0, new ListingRowViewModel(e.Listing, e.Profit, _fx));
            while (RecentListings.Count > MaxVisibleListings)
            {
                RecentListings.RemoveAt(RecentListings.Count - 1);
            }
            OnPropertyChanged(nameof(EmptyPlaceholders));
            OnPropertyChanged(nameof(HasNoListings));

            if (_sessionBestPercent is null || e.Profit.ProfitPercent > _sessionBestPercent)
            {
                _sessionBestPercent = e.Profit.ProfitPercent;
            }
        });
    }

    private void OnScanCompleted(object? sender, ScanCompletedEventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            StatusText = $"{e.ListingsScanned} scanned · {e.Matched} matched · {e.Purchased} bought";

            _sessionScans++;
            _sessionMatches += e.Matched;
            var best = _sessionBestPercent is { } b ? $" · best +{b:0.#}%" : "";
            SessionStatsLabel = $"{_sessionScans} scans · {_sessionMatches} matches{best}";
        });
        // Cheap DB-only refresh each cycle; the network-priced portfolio KPIs update on purchases
        // and navigation, not every 30-second scan.
        _ = RefreshRealizedAsync();
    }

    private void OnScanError(object? sender, ScanErrorEventArgs e)
    {
        // Full detail is logged to the Activity Log; the status bar only has room for a short pointer to it.
        _dispatcher.BeginInvoke(() => StatusText = "Scan issue — check Activity Log");
    }

    /// <summary>
    /// Keeps the Start/Stop button and status bar in sync when something OTHER than this button
    /// changes whether the scanner is running — namely a Discord /pause or /resume command,
    /// which calls ScanEngine directly and has no other way to tell this page about it. Also
    /// fires for this button's own clicks (ToggleScanAsync calls StartAsync/StopAsync too), which
    /// is harmless: it sets the same text ToggleScanAsync's own follow-up line already sets.
    /// </summary>
    private void OnRunningStateChanged(object? sender, ScanRunningStateChangedEventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            IsScanning = e.IsRunning;
            if (e.Source == "Discord-EmergencyStop")
            {
                EmergencyStopActive = true;
                StatusText = "Emergency Stop Active (Discord)";
                return;
            }

            StatusText = e.Source == "Discord"
                ? (e.IsRunning ? "Resumed via Discord" : "Paused via Discord")
                : (e.IsRunning ? "Scanning Markets..." : "Ready To Scan Markets");
        });
    }

    private void OnPurchaseOccurred(object? sender, PurchaseEventArgs e)
    {
        _ = RefreshAsync();
    }

    partial void OnSelectedRangeChanged(ChartRange value) => _ = RefreshRealizedAsync();

    /// <summary>
    /// The headline number and equity curve are REALIZED profit from actual recorded sales in the
    /// selected range — not the expected profit at scan time the dashboard used to show (which was
    /// pure hope). DB-only, so it's cheap enough to run on every scan cycle.
    /// </summary>
    private async Task RefreshRealizedAsync()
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

        var mode = _settingsService.SafetySettings.TradeMode;
        var sold = await _purchaseRepository.GetSoldAsync(mode);
        var inRange = sold
            .Where(p => (p.SoldAtUtc ?? p.CreatedAtUtc) >= since.UtcDateTime)
            .OrderBy(p => p.SoldAtUtc ?? p.CreatedAtUtc)
            .ToList();

        decimal realized = 0m, invested = 0m, todayRealized = 0m;
        var todayStart = DateTime.UtcNow.Date;
        foreach (var p in inRange)
        {
            var r = TradeMetrics.Realized(p.PurchasePrice, p.SalePrice ?? 0m, p.SaleFeeRate ?? 0m,
                p.CompletedAtUtc ?? p.CreatedAtUtc, p.SoldAtUtc ?? p.CreatedAtUtc);
            realized += r.RealizedProfit;
            invested += p.PurchasePrice;
            if ((p.SoldAtUtc ?? p.CreatedAtUtc) >= todayStart) todayRealized += r.RealizedProfit;
        }
        var percent = invested == 0m ? 0m : Math.Round(realized / invested * 100m, 1, MidpointRounding.AwayFromZero);
        var buckets = BuildRealizedEquityCurve(inRange, since);

        _ = _dispatcher.BeginInvoke(() =>
        {
            PeriodValue = realized;
            PeriodChangePercent = percent;
            PeriodValueLabel = _fx.MoneySuffix(realized);
            PeriodChangeLabel = $"{(percent >= 0 ? "+" : "")}{percent:0.0}%";
            TodayProfit = todayRealized;
            TodayProfitLabel = _fx.MoneySuffix(todayRealized, signed: true);

            SparklinePoints.Clear();
            foreach (var b in buckets) SparklinePoints.Add((double)b);
        });
    }

    /// <summary>Portfolio-wide KPIs that value current holdings against the market (hits the
    /// sales-history source), so this runs on navigation/purchases, not every scan cycle.</summary>
    private async Task RefreshPortfolioKpisAsync()
    {
        var mode = _settingsService.SafetySettings.TradeMode;
        var view = await _portfolioService.BuildAsync(mode);
        var todayStats = await _statisticsService.BuildAsync(StatsPeriod.Today);
        var s = view.Summary;

        _ = _dispatcher.BeginInvoke(() =>
        {
            Unrealized = s.UnrealizedProfit;
            UnrealizedLabel = s.PricedHoldings > 0
                ? _fx.MoneySuffix(s.UnrealizedProfit, signed: true)
                : "—";
            WinRateLabel = s.Wins + s.Losses == 0 ? "—" : $"{s.WinRatePercent:0.#}%";
            CapitalUsedLabel = _fx.MoneySuffix(s.CapitalDeployed);
            OpportunitiesTodayLabel = todayStats.OpportunitiesFound.ToString("N0");
        });
    }

    /// <summary>Suffix symbol per the reference design ("24.13€"). Sources the actual symbol
    /// from DiscordEmbedFormatter (the one shared list, so a new currency never has to be added
    /// in two places) and adds a separating space only for multi-character symbols/codes —
    /// "24.13€" but "24.13 Kč" / "24.13 CHF".</summary>
    private static string CurrencySymbol(string currency)
    {
        var symbol = DiscordEmbedFormatter.CurrencySymbol(currency).Trim();
        if (symbol.Length == 0) return $" {currency}";
        return symbol.Length > 1 ? $" {symbol}" : symbol;
    }

    /// <summary>Cumulative realized profit over the range — a real equity curve, keyed on each
    /// item's sale date and summing its realized (fee-adjusted) profit.</summary>
    private static List<decimal> BuildRealizedEquityCurve(List<PurchaseEntity> soldInRange, DateTimeOffset since)
    {
        const int bucketCount = 12;
        var effectiveSince = since == DateTimeOffset.MinValue && soldInRange.Count > 0
            ? new DateTimeOffset((soldInRange[0].SoldAtUtc ?? soldInRange[0].CreatedAtUtc), TimeSpan.Zero)
            : since;
        var now = DateTimeOffset.UtcNow;
        var span = now - effectiveSince;
        if (span <= TimeSpan.Zero || soldInRange.Count == 0) return Enumerable.Repeat(0m, bucketCount).ToList();

        var bucketSize = span / bucketCount;
        var buckets = new decimal[bucketCount];
        decimal running = 0;

        foreach (var p in soldInRange)
        {
            var soldAt = new DateTimeOffset(p.SoldAtUtc ?? p.CreatedAtUtc, TimeSpan.Zero);
            var index = Math.Clamp((int)((soldAt - effectiveSince) / bucketSize), 0, bucketCount - 1);
            var r = TradeMetrics.Realized(p.PurchasePrice, p.SalePrice ?? 0m, p.SaleFeeRate ?? 0m,
                p.CompletedAtUtc ?? p.CreatedAtUtc, p.SoldAtUtc ?? p.CreatedAtUtc);
            running += r.RealizedProfit;
            buckets[index] = running;
        }

        for (var i = 1; i < bucketCount; i++)
        {
            if (buckets[i] == 0) buckets[i] = buckets[i - 1];
        }

        return buckets.ToList();
    }
}
