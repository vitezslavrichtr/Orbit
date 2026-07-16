namespace Orbit.Core;

/// <summary>
/// Reported when a marketplace's public/official API cannot support a requested
/// capability. Never a signal to work around the limitation (scraping, captcha
/// solving, session hijacking) — only to surface it to the user.
/// </summary>
public sealed class MarketplaceLimitation
{
    public required Marketplace Marketplace { get; init; }
    public required string Capability { get; init; }
    public required string Reason { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Result wrapper distinguishing success, a marketplace limitation, or a transient error.</summary>
public abstract class MarketplaceResult<T>
{
    public sealed class Success(T value) : MarketplaceResult<T>
    {
        public T Value { get; } = value;
    }

    public sealed class LimitationResult(MarketplaceLimitation limitation) : MarketplaceResult<T>
    {
        public MarketplaceLimitation Limitation { get; } = limitation;
    }

    public sealed class Error(string message, Exception? exception = null) : MarketplaceResult<T>
    {
        public string Message { get; } = message;
        public Exception? Exception { get; } = exception;
    }
}
