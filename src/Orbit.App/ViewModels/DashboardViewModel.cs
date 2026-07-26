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
    public IReadOnlyList<string> SupportedCurrencies => Orbit.Core.Currency.Supported;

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

    /// <summary>
    /// The empty-feed message, which has to depend on whether a scan is actually running: the text
    /// was previously a fixed "press Start below to begin scanning", so a user who HAD pressed Start
    /// and was waiting for the first match was told to press it again.
    /// </summary>
    public string FeedEmptyMessage => EmergencyStopActive
        ? "Emergency stop is active — clear it in Settings › Safety to resume scanning."
        : IsScanning
            ? "Scanning… no listings have matched your filters yet. Loosen them in Settings › Filters if this stays empty."
            : "No listings yet — press Start below to begin scanning for live opportunities.";

    [NotifyPropertyChangedFor(nameof(FeedEmptyMessage))]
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
    [NotifyPropertyChangedFor(nameof(FeedEmptyMessage))]
    [ObservableProperty] private bool _emergencyStopActive;

    /// <summary>
    /// Whether the PERSISTED trade mode is Live — the single highest-stakes fact in the app, and it
    /// used to appear nowhere on the page that actually arms the scanner (only on Settings › Safety
    /// and the Portfolio header). Drives the badge above the Start button so "will this spend real
    /// money?" is answerable at a glance, in both directions: a user who forgot they enabled Live,
    /// and a user who thinks they're Live but is still paper-trading.
    /// </summary>
    [NotifyPropertyChangedFor(nameof(TradeModeLabel))]
    [NotifyPropertyChangedFor(nameof(TradeModeTooltip))]
    [ObservableProperty] private bool _isLiveMode;

    public string TradeModeLabel => IsLiveMode ? "LIVE · REAL MONEY" : "SIMULATION · PAPER";

    public string TradeModeTooltip => IsLiveMode
        ? "Live mode: matching purchases spend real money on CSFloat, under your safety limits. Change it in Settings › Safety."
        : "Simulation mode: purchases are recorded as paper trades and no real money moves. Change it in Settings › Safety.";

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
        // showing the stale value until the app restarted. The trade-mode badge rides the same
        // event so flipping Live on the Safety tab is reflected here without a restart.
        _settingsService.SettingsChanged += (_, _) => _dispatcher.BeginInvoke(() =>
        {
            Currency = _settingsService.ScanSettings.DisplayCurrency;
            IsLiveMode = _settingsService.SafetySettings.TradeMode == TradeMode.Live;
        });
        // Money labels are converted at render time, so new rates must re-render them.
        _fx.RatesChanged += (_, _) => _dispatcher.BeginInvoke(() => { _ = RefreshRealizedAsync(); _ = RefreshPortfolioKpisAsync(); });

        Currency = _settingsService.ScanSettings.DisplayCurrency;
        EmergencyStopActive = _settingsService.SafetySettings.EmergencyStop;
        IsLiveMode = _settingsService.SafetySettings.TradeMode == TradeMode.Live;
    }

    public async Task InitializeAsync() => await RefreshAsync();

    /// <summary>Full refresh: realized equity curve (cheap, DB-only) + portfolio KPIs (values
    /// holdings against the market, so more expensive) + pending approvals + the missing-key
    /// check (so the banner disappears the moment the user saves a key and comes back).</summary>
    public async Task RefreshAsync()
    {
        ShowMissingKeyBanner = !_vault.HasSecret(CredentialKeys.CSFloatApiKey);
        // Re-read on every navigation back here as well as on SettingsChanged: this badge is the
        // user's answer to "is real money at risk right now", so it must never be able to go stale.
        IsLiveMode = _settingsService.SafetySettings.TradeMode == TradeMode.Live;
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
        // Report the outcome in-app. The executor raises a reason for a blocked approval, but the
        // only surface for it was a Windows toast — which a user can switch off — so clicking
        // Approve on a blocked purchase looked like it did nothing at all.
        var result = await _purchaseExecutor.ConfirmPendingAsync(purchaseId);
        StatusText = result switch
        {
            null => "That approval was already handled.",
            { Status: PurchaseStatus.PendingConfirmation } => "Approval blocked by a safety limit — see Activity Log.",
            { Status: PurchaseStatus.Filled } => $"Bought {result.SkinName}.",
            { Status: PurchaseStatus.SimulatedFilled } => $"Recorded {result.SkinName} as a paper trade (Simulation mode).",
            _ => "Approval didn't complete — see Activity Log.",
        };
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
            // StopAsync waits for the in-flight scan cycle to unwind, which can take a moment;
            // without this the button just sat there looking dead until it returned.
            StatusText = "Stopping…";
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
            // The "+" used to be hardcoded, so a negative best rendered as "best +-2.4%".
            var best = _sessionBestPercent is { } b ? $" · best {(b >= 0 ? "+" : "")}{b:0.#}%" : "";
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
            if (e.Source == ScanTrigger.DiscordEmergencyStop)
            {
                EmergencyStopActive = true;
                StatusText = "Emergency Stop Active (Discord)";
                return;
            }

            StatusText = e.Source == ScanTrigger.Discord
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
        // The user's LOCAL midnight, converted to UTC — matching StatisticsService.CutoffFor. This
        // used to be DateTime.UtcNow.Date, so the Dashboard's "Today" and the Statistics page's
        // "Today" disagreed by up to a day's worth of sales for anyone not on UTC.
        var todayStart = DateTime.Today.ToUniversalTime();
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
        var symbol = Orbit.Core.Currency.Symbol(currency).Trim();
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
        // Return NO points (not twelve zeros) when there's nothing to plot. Twelve zeros made the
        // "Not enough data yet" empty state unreachable — its visibility keys off Count == 0 — so a
        // brand-new account saw a real-looking flat line instead.
        if (span <= TimeSpan.Zero || soldInRange.Count == 0) return [];

        var bucketSize = span / bucketCount;
        var buckets = new decimal[bucketCount];
        var touched = new bool[bucketCount];
        decimal running = 0;

        foreach (var p in soldInRange)
        {
            var soldAt = new DateTimeOffset(p.SoldAtUtc ?? p.CreatedAtUtc, TimeSpan.Zero);
            var index = Math.Clamp((int)((soldAt - effectiveSince) / bucketSize), 0, bucketCount - 1);
            var r = TradeMetrics.Realized(p.PurchasePrice, p.SalePrice ?? 0m, p.SaleFeeRate ?? 0m,
                p.CompletedAtUtc ?? p.CreatedAtUtc, p.SoldAtUtc ?? p.CreatedAtUtc);
            running += r.RealizedProfit;
            buckets[index] = running;
            touched[index] = true;
        }

        // Carry the running total forward across buckets with no sales. Keyed on "was this bucket
        // written?" rather than "is it zero" — using zero as the sentinel mis-drew the curve whenever
        // cumulative profit legitimately returned to exactly 0.
        for (var i = 1; i < bucketCount; i++)
        {
            if (!touched[i]) buckets[i] = buckets[i - 1];
        }

        return buckets.ToList();
    }
}
