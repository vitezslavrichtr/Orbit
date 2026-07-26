using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

/// <summary>One current holding, priced against the market, as shown in the inventory list.</summary>
public sealed class HoldingRow(HoldingValuation valuation, FxRateService fx)
{
    public int Id => valuation.Holding.Id;
    public string SkinName => valuation.Holding.SkinName.ToUpperInvariant();
    public string WearLabel => PortfolioViewModel.WearShort(valuation.Holding.Wear)
        + (valuation.Holding.StatTrak ? " · ST" : valuation.Holding.Souvenir ? " · SV" : "");
    public string FloatLabel => valuation.Holding.Float is { } f ? f.ToString("0.0000", CultureInfo.InvariantCulture) : "—";
    public string PaidLabel => fx.Money(valuation.Holding.PurchasePrice);
    public string ValueLabel => valuation.CurrentValue is { } v ? fx.Money(v) : "—";
    /// <summary>The raw estimate behind <see cref="ValueLabel"/>. The sell prefill uses THIS rather
    /// than scraping the formatted label — stripping symbol characters off the label broke for every
    /// multi-character symbol (CHF, BTC, ETH, SOL, USDT), prefilling text the validator rejected.</summary>
    public decimal? CurrentValue => valuation.CurrentValue;
    public bool IsPriced => valuation.CurrentValue is not null;
    public decimal UnrealizedProfit => valuation.UnrealizedProfit ?? 0m;
    public string UnrealizedLabel => valuation.UnrealizedProfit is { } p
        ? fx.Money(p, signed: true)
        : "unpriced";
    public string RoiLabel => valuation.UnrealizedRoiPercent is { } r ? $"{(r >= 0 ? "+" : "")}{r:0.#}%" : "—";
}

/// <summary>One completed round trip, as shown in the sold list.</summary>
public sealed class SoldRow(PurchaseEntity sale, FxRateService fx)
{
    private readonly RealizedResult _r = TradeMetrics.Realized(
        sale.PurchasePrice, sale.SalePrice ?? 0m, sale.SaleFeeRate ?? 0m,
        sale.CompletedAtUtc ?? sale.CreatedAtUtc, sale.SoldAtUtc ?? sale.CreatedAtUtc);

    public string SkinName => sale.SkinName.ToUpperInvariant();
    public string PaidLabel => fx.Money(sale.PurchasePrice);
    public string SoldForLabel => fx.Money(sale.SalePrice ?? 0m);
    public decimal RealizedProfit => _r.RealizedProfit;
    public string ProfitLabel => fx.Money(_r.RealizedProfit, signed: true);
    public string RoiLabel => $"{(_r.RoiPercent >= 0 ? "+" : "")}{_r.RoiPercent:0.#}%";
    public string HoldLabel => PortfolioViewModel.FormatHold(_r.HoldTime);
}

public partial class PortfolioViewModel : ObservableObject
{
    private readonly PortfolioService _portfolio;
    private readonly PurchaseRepository _purchases;
    private readonly AppSettingsService _settings;
    private readonly FxRateService _fx;
    private readonly Dispatcher _dispatcher;

    /// <summary>Upper bound on rendered sold rows — the list itself is unbounded and the view isn't
    /// virtualized, so this is what keeps navigating to Portfolio cheap after months of trading.</summary>
    private const int MaxSoldRowsShown = 200;

    public ObservableCollection<HoldingRow> Holdings { get; } = [];
    public ObservableCollection<SoldRow> SoldItems { get; } = [];

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = "";
    [ObservableProperty] private bool _hasHoldings;
    [ObservableProperty] private bool _hasSold;
    [ObservableProperty] private string _modeLabel = "Live";

    // KPI tiles.
    [ObservableProperty] private string _totalProfitLabel = "—";
    [ObservableProperty] private decimal _totalProfit;
    [ObservableProperty] private string _realizedProfitLabel = "—";
    [ObservableProperty] private decimal _realizedProfit;
    [ObservableProperty] private string _unrealizedProfitLabel = "—";
    [ObservableProperty] private decimal _unrealizedProfit;
    [ObservableProperty] private string _totalInvestedLabel = "—";
    [ObservableProperty] private string _totalReturnedLabel = "—";
    [ObservableProperty] private string _capitalDeployedLabel = "—";
    [ObservableProperty] private string _inventoryValueLabel = "—";
    [ObservableProperty] private string _winRateLabel = "—";
    [ObservableProperty] private string _avgHoldLabel = "—";
    [ObservableProperty] private string _roiLabel = "—";
    [ObservableProperty] private string _holdingsCountLabel = "0";
    [ObservableProperty] private string _soldCountLabel = "0";
    [ObservableProperty] private string _soldTruncatedNote = "";
    [ObservableProperty] private string _unpricedHoldingsNote = "";

    // Inline "mark sold" editor.
    [ObservableProperty] private int? _sellingHoldingId;
    [ObservableProperty] private string _sellingSkinName = "";
    [ObservableProperty] private string _sellPriceInput = "";
    [ObservableProperty] private string _sellError = "";

    public bool IsSelling => SellingHoldingId is not null;

    public PortfolioViewModel(PortfolioService portfolio, PurchaseRepository purchases,
        AppSettingsService settings, FxRateService fx)
    {
        _portfolio = portfolio;
        _purchases = purchases;
        _settings = settings;
        _fx = fx;
        _dispatcher = Dispatcher.CurrentDispatcher;

        // Trade mode or a new purchase elsewhere changes what the portfolio should show.
        _settings.SettingsChanged += (_, _) => _dispatcher.Invoke(async () => await RefreshAsync());
        // Fresh exchange rates change every money label on this page.
        _fx.RatesChanged += (_, _) => _dispatcher.Invoke(async () => await RefreshAsync());
    }

    public Task InitializeAsync() => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            ErrorMessage = "";
            var mode = _settings.SafetySettings.TradeMode;
            ModeLabel = mode == TradeMode.Live ? "Live" : "Simulation (paper)";

            var view = await _portfolio.BuildAsync(mode);
            var s = view.Summary;

            Holdings.Clear();
            foreach (var h in view.Holdings) Holdings.Add(new HoldingRow(h, _fx));
            // Cap the RENDERED rows only. The sold list is unbounded (it grows for the lifetime of
            // the account) and this is a non-virtualizing ItemsControl, so every row became a full
            // card visual on navigation — thousands of them after months of trading. The aggregates
            // above still come from PortfolioService's COMPLETE list, so capping the view can't
            // distort realized P&L; the true count stays in SoldCountLabel.
            SoldItems.Clear();
            foreach (var sale in view.Sold.Take(MaxSoldRowsShown)) SoldItems.Add(new SoldRow(sale, _fx));
            SoldTruncatedNote = view.Sold.Count > MaxSoldRowsShown
                ? $"Showing the {MaxSoldRowsShown} most recent of {view.Sold.Count} sales. Totals above cover all of them."
                : "";

            HasHoldings = Holdings.Count > 0;
            HasSold = SoldItems.Count > 0;

            TotalProfit = s.TotalProfit;
            TotalProfitLabel = _fx.Money(s.TotalProfit, signed: true);
            RealizedProfit = s.RealizedProfit;
            RealizedProfitLabel = _fx.Money(s.RealizedProfit, signed: true);
            UnrealizedProfit = s.UnrealizedProfit;
            UnrealizedProfitLabel = s.PricedHoldings > 0 ? _fx.Money(s.UnrealizedProfit, signed: true) : "—";
            TotalInvestedLabel = _fx.Money(s.TotalInvested);
            TotalReturnedLabel = _fx.Money(s.TotalReturned);
            CapitalDeployedLabel = _fx.Money(s.CapitalDeployed);
            InventoryValueLabel = s.PricedHoldings > 0 ? _fx.Money(s.CurrentInventoryValue) : "—";
            WinRateLabel = s.Wins + s.Losses == 0 ? "—" : $"{s.WinRatePercent:0.#}% ({s.Wins}/{s.Wins + s.Losses})";
            RoiLabel = s.SoldCount == 0 ? "—" : $"{(s.RealizedRoiPercent >= 0 ? "+" : "")}{s.RealizedRoiPercent:0.#}%";
            AvgHoldLabel = s.AverageHoldTime is { } avg ? FormatHold(avg) : "—";
            HoldingsCountLabel = s.HoldingsCount.ToString();
            SoldCountLabel = s.SoldCount.ToString();

            // Unpriced holdings contribute 0 to Total Profit / Inventory Value / Unrealized, which
            // silently understated them. Disclose the exclusion so the totals aren't read as final.
            var unpriced = s.HoldingsCount - s.PricedHoldings;
            UnpricedHoldingsNote = unpriced > 0
                ? $"{unpriced} of {s.HoldingsCount} holdings couldn't be priced (no recent sales) — they're excluded from Inventory Value and Unrealized/Total Profit."
                : "";
        }
        catch (Exception ex)
        {
            // Valuing holdings hits the network; a failure used to throw out of this fire-and-forget
            // refresh, leaving a zeroed page indistinguishable from "you have no holdings".
            ErrorMessage = $"Couldn't load your portfolio: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void BeginSell(int holdingId)
    {
        SellingHoldingId = holdingId;
        SellError = "";
        // Prefill with the current estimated value if we have it, so one click + Enter is typical.
        // Formatted from the raw decimal, never scraped off the display label — the old
        // TrimStart('$','€','£','K','č',' ') left "CHF "/"BTC "/"ETH "/"SOL "/"USDT " in place, so the
        // prefill was text this VM's own validator then rejected.
        // Prefilled in the DISPLAY currency (with that currency's precision) because that's the
        // currency the user is reading and will type in; ConfirmSell converts it back to USD.
        var row = Holdings.FirstOrDefault(h => h.Id == holdingId);
        SellingSkinName = row?.SkinName ?? "";
        SellPriceInput = row?.CurrentValue is { } value ? _fx.ToEditableString(value) : "";
        OnPropertyChanged(nameof(IsSelling));
    }

    [RelayCommand]
    private void CancelSell()
    {
        SellingHoldingId = null;
        SellPriceInput = "";
        SellError = "";
        OnPropertyChanged(nameof(IsSelling));
    }

    [RelayCommand]
    private async Task ConfirmSellAsync()
    {
        if (SellingHoldingId is not { } id) return;
        // Strict parse: NumberStyles.Number allowed thousands separators, so a European user typing
        // "42,50" recorded a 4250 sale — a 100x corruption of the money ledger and every realized
        // P&L figure derived from it. NumericInput rejects ambiguous input instead of guessing.
        if (!NumericInput.TryParseAmount(SellPriceInput, out var typedPrice, out var priceError))
        {
            SellError = priceError;
            return;
        }

        // The user typed in the display currency; the ledger stores USD. Without this the sale
        // price would be recorded as though the typed number were already dollars.
        var salePrice = _fx.ToUsd(typedPrice);

        var holding = (await _purchases.GetByIdAsync(id));
        var feeRate = holding is null ? 0m : _settings.FeeSchedule.GetSellFeeRate(holding.Marketplace);

        var ok = await _purchases.MarkSoldAsync(id, salePrice, feeRate, DateTime.UtcNow);
        if (!ok)
        {
            SellError = "This item couldn't be marked sold (already sold?).";
            return;
        }

        CancelSell();
        await RefreshAsync();
    }

    internal static string WearShort(SkinWear wear) => wear switch
    {
        SkinWear.FactoryNew => "FN",
        SkinWear.MinimalWear => "MW",
        SkinWear.FieldTested => "FT",
        SkinWear.WellWorn => "WW",
        SkinWear.BattleScarred => "BS",
        _ => "—",
    };

    internal static string FormatHold(TimeSpan hold)
    {
        if (hold.TotalDays >= 1) return $"{hold.TotalDays:0.#}d";
        if (hold.TotalHours >= 1) return $"{hold.TotalHours:0.#}h";
        return $"{Math.Max(1, hold.TotalMinutes):0}m";
    }

    private static string Money(string symbol, decimal value, bool signed = false)
    {
        var sign = signed && value >= 0 ? "+" : value < 0 ? "-" : "";
        return $"{sign}{symbol}{Math.Abs(value):0.00}";
    }
}
