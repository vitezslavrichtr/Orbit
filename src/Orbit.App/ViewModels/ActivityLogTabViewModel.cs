using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.App.ViewModels;

public sealed class ActivityLogRowDisplay(ActivityLogEntity entity)
{
    public string Message => entity.Message;
    // InvariantCulture keeps the month name in English regardless of the machine's locale.
    public string Time => entity.TimestampUtc.ToLocalTime().ToString("MMM d, HH:mm:ss", CultureInfo.InvariantCulture);
    public ActivityEventType EventType => entity.EventType;

    public string DotColor => EventType switch
    {
        ActivityEventType.PurchaseExecuted => "SuccessGreenBrush",
        ActivityEventType.PurchaseFailed or ActivityEventType.ScanError => "DangerRedBrush",
        ActivityEventType.MarketplaceLimitationEncountered or ActivityEventType.PurchaseRejected
            or ActivityEventType.PurchaseApprovalBlocked => "StatTrakOrangeBrush",
        _ => "TextMutedBrush",
    };
}

public sealed class PendingPurchaseDisplay(PurchaseEntity entity, FxRateService fx)
{
    public int Id => entity.Id;
    public string SkinName => entity.SkinName;
    public string Marketplace => entity.Marketplace.ToString();
    public string PriceLabel => fx.Money(entity.PurchasePrice);
    public string ProfitLabel => $"expected profit {fx.Money(entity.ExpectedProfit, signed: true)} ({entity.ExpectedProfitPercent:0.#}%)";
}

public partial class ActivityLogTabViewModel : ObservableObject
{
    private readonly ActivityLogRepository _activityLogRepository;
    private readonly PurchaseRepository _purchaseRepository;
    private readonly PurchaseExecutor _purchaseExecutor;
    private readonly FxRateService _fx;
    private readonly Dispatcher _dispatcher;

    public ObservableCollection<ActivityLogRowDisplay> Entries { get; } = [];
    public ObservableCollection<PendingPurchaseDisplay> PendingApprovals { get; } = [];

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = "";

    public ActivityLogTabViewModel(ActivityLogRepository activityLogRepository, PurchaseRepository purchaseRepository, PurchaseExecutor purchaseExecutor, FxRateService fx)
    {
        _activityLogRepository = activityLogRepository;
        _purchaseRepository = purchaseRepository;
        _purchaseExecutor = purchaseExecutor;
        _fx = fx;
        // Captured on the UI thread at DI construction. PurchaseOccurred fires on whatever thread
        // ran the purchase — the scan-loop background thread, or the Discord gateway thread for a
        // Buy Now / Approve click — so the refresh (which clears+repopulates bound collections)
        // must be marshaled here, or WPF throws a cross-thread CollectionChanged and this tab
        // silently flips to an error exactly when an autonomous/Discord purchase happens.
        _dispatcher = Dispatcher.CurrentDispatcher;
        _purchaseExecutor.PurchaseOccurred += (_, _) => _dispatcher.BeginInvoke(() => _ = RefreshAsync());
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            ErrorMessage = "";
            var recent = await _activityLogRepository.GetRecentAsync(200);
            Entries.Clear();
            foreach (var e in recent) Entries.Add(new ActivityLogRowDisplay(e));

            var pending = await _purchaseRepository.GetPendingConfirmationAsync();
            PendingApprovals.Clear();
            foreach (var p in pending) PendingApprovals.Add(new PendingPurchaseDisplay(p, _fx));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't load activity log: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task ApproveAsync(int purchaseId)
    {
        await _purchaseExecutor.ConfirmPendingAsync(purchaseId);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RejectAsync(int purchaseId)
    {
        await _purchaseExecutor.RejectPendingAsync(purchaseId);
        await RefreshAsync();
    }
}
