using Orbit.Core;
using Orbit.Data;
using Orbit.Marketplaces;

namespace Orbit.Engine;

/// <summary>
/// Routes a safety-approved candidate to the correct outcome for the current
/// TradeMode/PurchaseMode. Never calls the marketplace's real buy endpoint unless
/// TradeMode is Live and PurchaseMode is AutoBuy (or the user explicitly confirms
/// a pending Live+Confirmation purchase via ConfirmPendingAsync). Every purchase is
/// persisted first so a Live+Confirmation purchase can be executed later purely from
/// what's in the database — no need to keep the original scan result in memory.
/// </summary>
public sealed class PurchaseExecutor(
    IMarketplaceClient csFloatClient,
    PurchaseRepository purchaseRepository,
    ActivityLogRepository activityLog,
    AppSettingsService settingsService,
    PurchaseGate purchaseGate)
{
    public event EventHandler<PurchaseEventArgs>? PurchaseOccurred;

    public async Task<PurchaseEntity> HandleApprovedCandidateAsync(
        Listing listing, ProfitBreakdown profit, SafetySettings safety, CancellationToken ct = default)
    {
        var entity = new PurchaseEntity
        {
            AssetId = listing.AssetId,
            ListingId = listing.Id,
            Marketplace = listing.Marketplace,
            SkinName = listing.SkinName,
            Wear = listing.Wear,
            Float = listing.Float,
            StatTrak = listing.StatTrak,
            Souvenir = listing.Souvenir,
            IconUrl = listing.IconUrl,
            InspectUrl = listing.InspectUrl,
            PaintSeed = listing.PaintSeed,
            StickersCsv = listing.Stickers.Count > 0 ? string.Join(", ", listing.Stickers) : null,
            PurchasePrice = listing.ListedPrice,
            EstimatedSellPrice = profit.EstimatedSellPrice,
            ExpectedProfit = profit.Profit,
            ExpectedProfitPercent = profit.ProfitPercent,
            TradeMode = safety.TradeMode,
            CreatedAtUtc = DateTime.UtcNow,
        };

        if (safety.TradeMode == TradeMode.Simulation)
        {
            entity.Status = PurchaseStatus.SimulatedFilled;
            entity.CompletedAtUtc = DateTime.UtcNow;
            await purchaseRepository.AddAsync(entity, ct);
            await activityLog.LogAsync(ActivityEventType.PurchaseExecuted,
                $"[Simulation] Bought {listing.SkinName} for {listing.ListedPrice:0.00} (expected profit {profit.Profit:0.00}, {profit.ProfitPercent}%).", ct);
            PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity));
            return entity;
        }

        if (safety.PurchaseMode == PurchaseMode.Confirmation)
        {
            entity.Status = PurchaseStatus.PendingConfirmation;
            await purchaseRepository.AddAsync(entity, ct);
            await activityLog.LogAsync(ActivityEventType.PurchasePending,
                $"Pending your confirmation: {listing.SkinName} for {listing.ListedPrice:0.00} (expected profit {profit.Profit:0.00}, {profit.ProfitPercent}%).", ct);
            PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity));
            return entity;
        }

        // Live + AutoBuy: persist as pending, then execute the real purchase immediately.
        entity.Status = PurchaseStatus.PendingConfirmation;
        await purchaseRepository.AddAsync(entity, ct);
        return await ExecuteLivePurchaseAsync(entity, ct);
    }

    /// <summary>
    /// Called when the user manually approves a Live+Confirmation pending purchase. Safety state
    /// is re-read HERE, at approval time — not trusted from when the purchase was queued — because
    /// the user may have hit the emergency stop, switched back to Simulation, or spent most of the
    /// daily budget since then. A blocked approval stays PendingConfirmation with the reason in the
    /// Activity Log, so it can be retried once the blocker is cleared.
    /// </summary>
    public Task<PurchaseEntity?> ConfirmPendingAsync(int purchaseId, CancellationToken ct = default) =>
        // Serialized on the shared PurchaseGate (same gate the scan-loop buy path uses) so the
        // daily-spend read + buy is atomic against a concurrent approval or auto-buy. Two approvals
        // of different pending rows used to each read the same stale spentToday, both pass the
        // MaxDailySpend check, and both spend — silently overrunning the user's daily cap.
        purchaseGate.RunExclusiveAsync(() => ConfirmPendingCoreAsync(purchaseId, ct), ct);

    private async Task<PurchaseEntity?> ConfirmPendingCoreAsync(int purchaseId, CancellationToken ct)
    {
        var entity = await purchaseRepository.GetByIdAsync(purchaseId, ct);
        if (entity is null || entity.Status != PurchaseStatus.PendingConfirmation) return null;

        var safety = settingsService.SafetySettings;

        if (safety.EmergencyStop)
        {
            const string reason = "emergency stop is active";
            await activityLog.LogAsync(ActivityEventType.PurchaseApprovalBlocked,
                $"Approval of {entity.SkinName} blocked: {reason}.", ct);
            // Raise with a reason (normal "needs approval" emissions carry none) so the UI can
            // show why the Approve click didn't buy, instead of appearing to do nothing.
            PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity, reason));
            return entity;
        }

        // The user flipped back to Simulation since this was queued — honor the approval as a
        // paper trade instead of spending real money under a mode they've turned off.
        if (safety.TradeMode == TradeMode.Simulation)
        {
            entity.TradeMode = TradeMode.Simulation;
            entity.Status = PurchaseStatus.SimulatedFilled;
            entity.CompletedAtUtc = DateTime.UtcNow;
            await purchaseRepository.UpdateStatusAsync(entity.Id, entity.Status, DateTimeOffset.UtcNow, ct, TradeMode.Simulation);
            await activityLog.LogAsync(ActivityEventType.PurchaseExecuted,
                $"[Simulation] Approved {entity.SkinName} recorded as a paper trade — trade mode is Simulation now.", ct);
            PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity));
            return entity;
        }

        var blockers = new List<string>();
        if (safety.MaxPurchasePrice is { } maxPrice && entity.PurchasePrice > maxPrice)
            blockers.Add($"price {entity.PurchasePrice:0.00} exceeds the max purchase price {maxPrice:0.00}");

        var spentToday = await purchaseRepository.GetSpentTodayAsync(safety.TradeMode, ct);
        if (safety.MaxDailySpend is { } maxDaily && spentToday + entity.PurchasePrice > maxDaily)
            blockers.Add($"purchase would exceed the max daily spend {maxDaily:0.00} (already spent {spentToday:0.00})");

        if (blockers.Count > 0)
        {
            var reason = string.Join("; ", blockers);
            await activityLog.LogAsync(ActivityEventType.PurchaseApprovalBlocked,
                $"Approval of {entity.SkinName} blocked: {reason}.", ct);
            PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity, reason));
            return entity;
        }

        return await ExecuteLivePurchaseAsync(entity, ct);
    }

    public async Task RejectPendingAsync(int purchaseId, CancellationToken ct = default)
    {
        var entity = await purchaseRepository.GetByIdAsync(purchaseId, ct);
        if (entity is null || entity.Status != PurchaseStatus.PendingConfirmation) return;

        await purchaseRepository.UpdateStatusAsync(purchaseId, PurchaseStatus.Rejected, DateTimeOffset.UtcNow, ct);
        await activityLog.LogAsync(ActivityEventType.PurchaseRejected, $"{entity.SkinName} purchase rejected by user.", ct);
        entity.Status = PurchaseStatus.Rejected;
        PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity));
    }

    private async Task<PurchaseEntity> ExecuteLivePurchaseAsync(PurchaseEntity entity, CancellationToken ct)
    {
        // Claim the purchase atomically before spending any money: only the caller that flips
        // PendingConfirmation -> Executing proceeds to the real buy. A second concurrent approval,
        // or a re-approval of a row a crash left mid-flight, flips zero rows and is refused here —
        // this is what prevents buying the same listing twice.
        if (!await purchaseRepository.TryTransitionStatusAsync(
                entity.Id, PurchaseStatus.PendingConfirmation, PurchaseStatus.Executing, ct))
        {
            await activityLog.LogAsync(ActivityEventType.PurchaseApprovalBlocked,
                $"Purchase of {entity.SkinName} is already in progress or completed — not buying it again.", ct);
            var current = await purchaseRepository.GetByIdAsync(entity.Id, ct);
            if (current is not null) return current;
            entity.Status = PurchaseStatus.Executing;
            return entity;
        }
        entity.Status = PurchaseStatus.Executing;

        var result = await csFloatClient.BuyNowAsync(entity.ListingId, entity.PurchasePrice, ct);

        switch (result)
        {
            case MarketplaceResult<PurchaseResult>.Success success:
                entity.Status = PurchaseStatus.Filled;
                entity.CompletedAtUtc = DateTime.UtcNow;
                await purchaseRepository.UpdateStatusAsync(entity.Id, entity.Status, DateTimeOffset.UtcNow, ct);
                await activityLog.LogAsync(ActivityEventType.PurchaseExecuted,
                    $"[Live] Bought {entity.SkinName} for {entity.PurchasePrice:0.00} (order {success.Value.MarketplaceOrderId}).", ct);
                PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity));
                return entity;

            case MarketplaceResult<PurchaseResult>.LimitationResult limitation:
                entity.Status = PurchaseStatus.Failed;
                await purchaseRepository.UpdateStatusAsync(entity.Id, entity.Status, DateTimeOffset.UtcNow, ct);
                await activityLog.LogAsync(ActivityEventType.MarketplaceLimitationEncountered,
                    $"CSFloat could not complete purchase of {entity.SkinName}: {limitation.Limitation.Reason}", ct);
                PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity, limitation.Limitation.Reason));
                return entity;

            case MarketplaceResult<PurchaseResult>.Error error:
                entity.Status = PurchaseStatus.Failed;
                await purchaseRepository.UpdateStatusAsync(entity.Id, entity.Status, DateTimeOffset.UtcNow, ct);
                await activityLog.LogAsync(ActivityEventType.PurchaseFailed,
                    $"Purchase of {entity.SkinName} failed: {error.Message}", ct);
                PurchaseOccurred?.Invoke(this, new PurchaseEventArgs(entity, error.Message));
                return entity;

            default:
                throw new InvalidOperationException("Unhandled MarketplaceResult case.");
        }
    }
}
