using Orbit.Core;
using Orbit.Data;

namespace Orbit.Engine;

public sealed class ListingEvaluatedEventArgs(Listing listing, MarketReference reference, ProfitBreakdown profit, bool matchedFilter) : EventArgs
{
    public Listing Listing { get; } = listing;
    public MarketReference Reference { get; } = reference;
    public ProfitBreakdown Profit { get; } = profit;
    public bool MatchedFilter { get; } = matchedFilter;
}

public sealed class PurchaseEventArgs(PurchaseEntity purchase, string? reason = null) : EventArgs
{
    public PurchaseEntity Purchase { get; } = purchase;
    public string? Reason { get; } = reason;
}

public sealed class ScanCompletedEventArgs(int listingsScanned, int matched, int purchased, DateTimeOffset completedAt) : EventArgs
{
    public int ListingsScanned { get; } = listingsScanned;
    public int Matched { get; } = matched;
    public int Purchased { get; } = purchased;
    public DateTimeOffset CompletedAt { get; } = completedAt;
}

public sealed class ScanErrorEventArgs(string message, Exception? exception) : EventArgs
{
    public string Message { get; } = message;
    public Exception? Exception { get; } = exception;
}

/// <summary>A scanned listing matched a watchlist entry's alert thresholds.</summary>
public sealed class WatchlistAlertEventArgs(string watchLabel, Listing listing, ProfitBreakdown profit) : EventArgs
{
    public string WatchLabel { get; } = watchLabel;
    public Listing Listing { get; } = listing;
    public ProfitBreakdown Profit { get; } = profit;
}

/// <summary>ScanEngine.IsRunning changed. Carries WHO changed it (the Dashboard's own Start/Stop
/// button vs. a Discord /pause or /resume command) so a UI that only calls StartAsync/StopAsync
/// on its own button click can still stay in sync when something else outside it flips the
/// engine's state — and can say specifically where the change came from.</summary>
public sealed class ScanRunningStateChangedEventArgs(bool isRunning, string source) : EventArgs
{
    public bool IsRunning { get; } = isRunning;
    public string Source { get; } = source;
}
