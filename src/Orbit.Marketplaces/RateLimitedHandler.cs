namespace Orbit.Marketplaces;

/// <summary>
/// Enforces a minimum delay between outgoing requests per marketplace and backs off on
/// HTTP 429 using the Retry-After header when present. This exists to respect published
/// rate limits, never to work around them.
/// </summary>
public sealed class RateLimitedHandler(TimeSpan minInterval) : DelegatingHandler
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _nextAllowedAt = DateTimeOffset.MinValue;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var wait = _nextAllowedAt - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }
            _nextAllowedAt = DateTimeOffset.UtcNow + minInterval;
        }
        finally
        {
            _gate.Release();
        }

        var response = await base.SendAsync(request, ct);

        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ResolveRetryAfter(response);
            await _gate.WaitAsync(ct);
            try
            {
                _nextAllowedAt = DateTimeOffset.UtcNow + retryAfter;
            }
            finally
            {
                _gate.Release();
            }
        }

        return response;
    }

    /// <summary>
    /// Retry-After can be sent as either delta-seconds ("120") or an absolute HTTP-date; .NET
    /// surfaces exactly one of Delta/Date accordingly. Reading only Delta silently dropped the
    /// date form to a fixed 5s backoff — under-waiting against a server that asked for much
    /// longer and inviting a repeat 429. Honor both forms; clamp a past/negative date (stale
    /// header or clock skew) to the safe default rather than treating it as "no wait".
    /// </summary>
    internal static TimeSpan ResolveRetryAfter(HttpResponseMessage response)
    {
        var fallback = TimeSpan.FromSeconds(5);
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
            return delta > TimeSpan.Zero ? delta : fallback;
        if (retryAfter?.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            return remaining > TimeSpan.Zero ? remaining : fallback;
        }
        return fallback;
    }
}
