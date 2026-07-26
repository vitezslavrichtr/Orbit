using Orbit.Data;

namespace Orbit.Engine;

/// <summary>Outcome of <see cref="ScanEngine.TryPurchaseCandidateAsync"/> — either a blocked
/// reason (no PurchaseEntity was ever created) or the entity PurchaseExecutor produced.</summary>
public sealed record CandidatePurchaseResult(PurchaseEntity? Entity, string? BlockedReason)
{
    public static CandidatePurchaseResult Blocked(string reason) => new(null, reason);
    public static CandidatePurchaseResult Ok(PurchaseEntity entity) => new(entity, null);
}
