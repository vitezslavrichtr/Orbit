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
public sealed class HoldingRow(HoldingValuation valuation, string currencySymbol)
{
    public int Id => valuation.Holding.Id;
    public string SkinName => valuation.Holding.SkinName.ToUpperInvariant();
    public string WearLabel => PortfolioViewModel.WearShort(valuation.Holding.Wear)
        + (valuation.Holding.StatTrak ? " · ST" : valuation.Holding.Souvenir ? " · SV" : "");
    public string FloatLabel => valuation.Holding.Float is { } f ? f.ToString("0.0000", CultureInfo.InvariantCulture) : "—";
    public string PaidLabel => $"{currencySymbol}{valuation.Holding.PurchasePrice:0.00}";
    public string ValueLabel => valuation.CurrentValue is { } v ? $"{currencySymbol}{v:0.00}" : "—";
    public bool IsPriced => valuation.CurrentValue is not null;
    public decimal UnrealizedProfit => valuation.UnrealizedProfit ?? 0m;
    public string UnrealizedLabel => valuation.UnrealizedProfit is { } p
        ? $"{(p >= 0 ? "+" : "")}{currencySymbol}{p:0.00}"
        : "unpriced";
    public string RoiLabel => valuation.UnrealizedRoiPercent is { } r ? $"{(r >= 0 ? "+" : "")}{r:0.#}%" : "—";
}

/// <summary>One completed round trip, as shown in the sold list.</summary>
public sealed class SoldRow(PurchaseEntity sale, string currencySymbol)
{
    private readonly RealizedResult _r = TradeMetrics.Realized(
        sale.PurchasePrice, sale.SalePrice ?? 0m, sale.SaleFeeRate ?? 0m,
        sale.CompletedAtUtc ?? sale.CreatedAtUtc, sale.SoldAtUtc ?? sale.CreatedAtUtc);

    public string SkinName => sale.SkinName.ToUpperInvariant();
    public string PaidLabel => $"{currencySymbol}{sale.PurchasePrice:0.00}";
    public string SoldForLabel => $"{currencySymbol}{sale.SalePrice ?? 0m:0.00}";
    public decimal RealizedProfit => _r.RealizedProfit;
    public string ProfitLabel => $"{(_r.RealizedProfit >= 0 ? "+" : "")}{currencySymbol}{_r.RealizedProfit:0.00}";
    public string RoiLabel => $"{(_r.RoiPercent >= 0 ? "+" : "")}{_r.RoiPercent:0.#}%";
    public string HoldLabel => PortfolioViewModel.FormatHold(_r.HoldTime);
}

public partial class PortfolioViewModel : ObservableObject
{
    private readonly PortfolioService _portfolio;
    private readonly PurchaseRepository _purchases;
    private readonly AppSettingsService _settings;
    private readonly Dispatcher _dispatcher;

    public ObservableCollection<HoldingRow> Holdings { get; } = [];
    public ObservableCollection<SoldRow> SoldItems { get; } = [];

    [ObservableProperty] private bool _isLoading;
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

    // Inline "mark sold" editor.
    [ObservableProperty] private int? _sellingHoldingId;
    [ObservableProperty] private string _sellPriceInput = "";
    [ObservableProperty] private string _sellError = "";

    public bool IsSelling => SellingHoldingId is not null;

    public PortfolioViewModel(PortfolioService portfolio, PurchaseRepository purchases, AppSettingsService settings)
    {
        _portfolio = portfolio;
        _purchases = purchases;
        _settings = settings;
        _dispatcher = Dispatcher.CurrentDispatcher;

        // Trade mode or a new purchase elsewhere changes what the portfolio should show.
        _settings.SettingsChanged += (_, _) => _dispatcher.Invoke(async () => await RefreshAsync());
    }

    public Task InitializeAsync() => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var mode = _settings.SafetySettings.TradeMode;
            ModeLabel = mode == TradeMode.Live ? "Live" : "Simulation (paper)";
            var symbol = CurrencySymbol(_settings.ScanSettings.DisplayCurrency);

            var view = await _portfolio.BuildAsync(mode);
            var s = view.Summary;

            Holdings.Clear();
            foreach (var h in view.Holdings) Holdings.Add(new HoldingRow(h, symbol));
            SoldItems.Clear();
            foreach (var sale in view.Sold) SoldItems.Add(new SoldRow(sale, symbol));

            HasHoldings = Holdings.Count > 0;
            HasSold = SoldItems.Count > 0;

            TotalProfit = s.TotalProfit;
            TotalProfitLabel = Money(symbol, s.TotalProfit, signed: true);
            RealizedProfit = s.RealizedProfit;
            RealizedProfitLabel = Money(symbol, s.RealizedProfit, signed: true);
            UnrealizedProfit = s.UnrealizedProfit;
            UnrealizedProfitLabel = s.PricedHoldings > 0 ? Money(symbol, s.UnrealizedProfit, signed: true) : "—";
            TotalInvestedLabel = Money(symbol, s.TotalInvested);
            TotalReturnedLabel = Money(symbol, s.TotalReturned);
            CapitalDeployedLabel = Money(symbol, s.CapitalDeployed);
            InventoryValueLabel = s.PricedHoldings > 0 ? Money(symbol, s.CurrentInventoryValue) : "—";
            WinRateLabel = s.Wins + s.Losses == 0 ? "—" : $"{s.WinRatePercent:0.#}% ({s.Wins}/{s.Wins + s.Losses})";
            RoiLabel = s.SoldCount == 0 ? "—" : $"{(s.RealizedRoiPercent >= 0 ? "+" : "")}{s.RealizedRoiPercent:0.#}%";
            AvgHoldLabel = s.AverageHoldTime is { } avg ? FormatHold(avg) : "—";
            HoldingsCountLabel = s.HoldingsCount.ToString();
            SoldCountLabel = s.SoldCount.ToString();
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
        var row = Holdings.FirstOrDefault(h => h.Id == holdingId);
        SellPriceInput = row is { IsPriced: true } ? row.ValueLabel.TrimStart('$', '€', '£', 'K', 'č', ' ') : "";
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
        if (!decimal.TryParse(SellPriceInput, NumberStyles.Number, CultureInfo.InvariantCulture, out var salePrice) || salePrice < 0)
        {
            SellError = "Enter the sale price (e.g. 42.50).";
            return;
        }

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

    private static string CurrencySymbol(string currency) => currency.ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        _ => "",
    };
}
