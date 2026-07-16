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
            var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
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
}
