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

        services.AddSingleton<IPriceSource>(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var vault = sp.GetRequiredService<SecretVault>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PriceEmpireClient>>();
            return new PriceEmpireClient(httpFactory.CreateClient(nameof(PriceEmpireClient)),
                () => vault.GetSecret(CredentialKeys.PriceEmpireApiKey), logger);
        });

        services.AddSingleton<IMarketplaceClient>(sp =>
        {
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var vault = sp.GetRequiredService<SecretVault>();
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<CSFloatClient>>();
            return new CSFloatClient(httpFactory.CreateClient(nameof(CSFloatClient)),
                () => vault.GetSecret(CredentialKeys.CSFloatApiKey), logger);
        });

        // Waxpeer, Skinport, and CSMarketAPI are registered as their own concrete types (not via
        // the shared IPriceSource slot, which stays PriceEmpire-only for the scan engine) — they
        // exist only to back the API Credentials page's connection test and a secondary price
        // lookup, and are not wired into scanning/buying.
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

        return services;
    }
}
