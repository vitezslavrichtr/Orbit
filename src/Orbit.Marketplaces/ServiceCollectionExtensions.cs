using Microsoft.Extensions.DependencyInjection;
using Orbit.Security;

namespace Orbit.Marketplaces;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOrbitMarketplaces(this IServiceCollection services)
    {
        services.AddSingleton<SecretVault>();

        // 15s timeout everywhere: the default 100s means one hung marketplace request could
        // stall a scan cycle for over a minute.
        var requestTimeout = TimeSpan.FromSeconds(15);

        services.AddHttpClient(nameof(PriceEmpireClient), client =>
            {
                client.BaseAddress = new Uri("https://api.pricempire.com/");
                client.Timeout = requestTimeout;
            })
            .AddHttpMessageHandler(() => new RateLimitedHandler(TimeSpan.FromMilliseconds(500)));

        services.AddHttpClient(nameof(CSFloatClient), client =>
            {
                client.BaseAddress = new Uri("https://csfloat.com/api/");
                client.Timeout = requestTimeout;
            })
            .AddHttpMessageHandler(() => new RateLimitedHandler(TimeSpan.FromMilliseconds(500)));

        services.AddHttpClient(nameof(WaxpeerClient), client =>
            {
                client.BaseAddress = new Uri("https://api.waxpeer.com/");
                client.Timeout = requestTimeout;
            })
            .AddHttpMessageHandler(() => new RateLimitedHandler(TimeSpan.FromMilliseconds(500)));

        services.AddHttpClient(nameof(SkinportClient), client =>
            {
                client.BaseAddress = new Uri("https://api.skinport.com/");
                client.Timeout = requestTimeout;
            })
            .AddHttpMessageHandler(() => new RateLimitedHandler(TimeSpan.FromMilliseconds(500)));

        services.AddHttpClient(nameof(CsMarketApiClient), client =>
            {
                client.BaseAddress = new Uri("https://api.csmarketapi.com/");
                client.Timeout = requestTimeout;
            })
            .AddHttpMessageHandler(() => new RateLimitedHandler(TimeSpan.FromMilliseconds(500)));

        // Exchange rates: no BaseAddress (the two upstreams are on different hosts) and no
        // rate-limit handler — this fires a couple of times an hour at most, not per listing.
        services.AddHttpClient(nameof(FxRateClient), client => client.Timeout = requestTimeout);

        services.AddSingleton(sp => new FxRateClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(FxRateClient)),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<FxRateClient>>()));

        services.AddSingleton<IPriceSource>(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var vault = sp.GetRequiredService<SecretVault>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PriceEmpireClient>>();
            return new PriceEmpireClient(httpFactory.CreateClient(nameof(PriceEmpireClient)),
                () => vault.GetSecret(CredentialKeys.PriceEmpireApiKey), logger);
        });

        // Registered as its own concrete singleton, then exposed under both interfaces it
        // implements, so IMarketplaceClient (buying) and ISalesHistorySource (pricing) share the
        // same instance/HttpClient rather than each creating their own CSFloatClient.
        services.AddSingleton(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var vault = sp.GetRequiredService<SecretVault>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<CSFloatClient>>();
            return new CSFloatClient(httpFactory.CreateClient(nameof(CSFloatClient)),
                () => vault.GetSecret(CredentialKeys.CSFloatApiKey), logger);
        });
        services.AddSingleton<IMarketplaceClient>(sp => sp.GetRequiredService<CSFloatClient>());
        services.AddSingleton<ISalesHistorySource>(sp => sp.GetRequiredService<CSFloatClient>());

        // Waxpeer, Skinport, and CSMarketAPI are registered as their own concrete types (not the
        // shared single-instance IPriceSource slot above, which the API Credentials page still
        // resolves as "the" PriceEmpire client) — they back the credentials page's connection
        // test AND feed the aggregated all-markets median below, used by the scan engine.
        services.AddSingleton(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var vault = sp.GetRequiredService<SecretVault>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<WaxpeerClient>>();
            return new WaxpeerClient(httpFactory.CreateClient(nameof(WaxpeerClient)),
                () => vault.GetSecret(CredentialKeys.WaxpeerApiKey), logger);
        });

        services.AddSingleton(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var vault = sp.GetRequiredService<SecretVault>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SkinportClient>>();
            return new SkinportClient(httpFactory.CreateClient(nameof(SkinportClient)),
                () => vault.GetSecret(CredentialKeys.SkinportApiKey), logger);
        });

        services.AddSingleton(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var vault = sp.GetRequiredService<SecretVault>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<CsMarketApiClient>>();
            return new CsMarketApiClient(httpFactory.CreateClient(nameof(CsMarketApiClient)),
                () => vault.GetSecret(CredentialKeys.CsMarketApiKey), logger);
        });

        // Every current-market price source the scan engine averages together for its
        // MedianPrice signal. Sources without a configured key just return a LimitationResult
        // per-call (existing graceful-degradation behavior) and are skipped, same as today.
        services.AddSingleton<IReadOnlyList<IPriceSource>>(sp =>
        [
            sp.GetRequiredService<IPriceSource>(),
            sp.GetRequiredService<WaxpeerClient>(),
            sp.GetRequiredService<SkinportClient>(),
            sp.GetRequiredService<CsMarketApiClient>(),
        ]);

        return services;
    }
}
