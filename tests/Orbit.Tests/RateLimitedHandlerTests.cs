using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Orbit.Marketplaces;

namespace Orbit.Tests;

public class RateLimitedHandlerTests
{
    private sealed class StubHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            CallCount++;
            return Task.FromResult(respond(CallCount));
        }
    }

    private static HttpClient CreateClient(HttpMessageHandler inner, TimeSpan minInterval)
    {
        var handler = new RateLimitedHandler(minInterval) { InnerHandler = inner };
        return new HttpClient(handler);
    }

    [Fact]
    public async Task FirstRequest_DoesNotWait()
    {
        var stub = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = CreateClient(stub, TimeSpan.FromSeconds(5)); // would fail the test if a wait were applied

        var sw = Stopwatch.StartNew();
        await http.GetAsync("http://localhost/test");
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 500, $"first request should not wait, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task ConsecutiveRequests_AreSpacedByAtLeastMinInterval()
    {
        var stub = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = CreateClient(stub, TimeSpan.FromMilliseconds(150));

        var sw = Stopwatch.StartNew();
        await http.GetAsync("http://localhost/test");
        await http.GetAsync("http://localhost/test");
        await http.GetAsync("http://localhost/test");
        sw.Stop();

        // Two gaps of ~150ms between three requests — allow generous slack for CI scheduling jitter.
        Assert.True(sw.ElapsedMilliseconds >= 250, $"expected >= ~300ms for two gaps, took {sw.ElapsedMilliseconds}ms");
        Assert.Equal(3, stub.CallCount);
    }

    [Fact]
    public async Task Http429WithRetryAfterDelta_DelaysTheNextRequest()
    {
        var stub = new StubHandler(call =>
        {
            if (call == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMilliseconds(300));
                return response;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        // Tiny min interval so any measured delay is clearly attributable to the 429 backoff, not this.
        using var http = CreateClient(stub, TimeSpan.FromMilliseconds(5));

        var first = await http.GetAsync("http://localhost/test");
        Assert.Equal(HttpStatusCode.TooManyRequests, first.StatusCode);

        var sw = Stopwatch.StartNew();
        var second = await http.GetAsync("http://localhost/test");
        sw.Stop();

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(sw.ElapsedMilliseconds >= 200, $"expected the 429's Retry-After to delay the next request, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task Http429WithRetryAfterHttpDate_DelaysTheNextRequest()
    {
        // Regression: the handler used to read only RetryAfter.Delta and silently fell back to a
        // fixed 5s when the server sent the HTTP-DATE form, under-waiting against the real backoff.
        var stub = new StubHandler(call =>
        {
            if (call == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMilliseconds(300));
                return response;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var http = CreateClient(stub, TimeSpan.FromMilliseconds(5));

        await http.GetAsync("http://localhost/test");

        var sw = Stopwatch.StartNew();
        var second = await http.GetAsync("http://localhost/test");
        sw.Stop();

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(sw.ElapsedMilliseconds >= 150, $"expected the date-form Retry-After to delay the next request, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task Http429WithPastRetryAfterDate_DoesNotSkipBackoffEntirely()
    {
        // A stale/past Retry-After date (or clock skew) must clamp to the safe default, not treat
        // it as "no wait" (which a raw Date - UtcNow would, going negative).
        var stub = new StubHandler(call =>
        {
            if (call == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(-30));
                return response;
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var http = CreateClient(stub, TimeSpan.FromMilliseconds(5));

        var first = await http.GetAsync("http://localhost/test");
        Assert.Equal(HttpStatusCode.TooManyRequests, first.StatusCode);

        // The clamp uses the 5s default; we don't wait the full 5s in a test, just assert the
        // resolver picked a positive backoff rather than a negative/zero one.
        Assert.True(RateLimitedHandler.ResolveRetryAfter(BuildDateResponse(DateTimeOffset.UtcNow.AddSeconds(-30))) >= TimeSpan.FromSeconds(1));
    }

    private static HttpResponseMessage BuildDateResponse(DateTimeOffset date)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(date);
        return response;
    }

    [Fact]
    public async Task AlreadyCancelledToken_ThrowsWithoutHangingOrCallingInner()
    {
        var stub = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = CreateClient(stub, TimeSpan.FromSeconds(5));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => http.GetAsync("http://localhost/test", cts.Token));
        Assert.Equal(0, stub.CallCount);
    }
}
