namespace Orbit.Engine;

/// <summary>
/// A single process-wide mutex serializing every money-spending "check-then-act" sequence in
/// Orbit. Both the automated scan loop (<see cref="ScanEngine.TryPurchaseCandidateAsync"/>) and
/// the manual approval path (<see cref="PurchaseExecutor.ConfirmPendingAsync"/>) run their
/// budget/duplicate checks and the resulting buy under THIS one gate.
///
/// Why a shared singleton rather than a per-class lock: the daily-spend and duplicate guards read
/// state (today's spend, purchased/pending asset ids) and only afterward commit a purchase. If a
/// scan-loop auto-buy and a Discord/desktop approval — or two concurrent approvals — evaluated
/// their guards against the same stale read and then both bought, the MaxDailySpend cap (a core
/// money-safety limit) could be silently overrun. Serializing every buy on one gate makes each
/// decision see the previous purchase's committed effect.
/// </summary>
public sealed class PurchaseGate : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<T> RunExclusiveAsync<T>(Func<Task<T>> action, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await action();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
