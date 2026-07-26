using Microsoft.Extensions.DependencyInjection;

namespace Orbit.Engine;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOrbitEngine(this IServiceCollection services)
    {
        services.AddSingleton<AppSettingsService>();
        services.AddSingleton<FxRateService>();
        services.AddSingleton<PurchaseGate>();
        services.AddSingleton<PurchaseExecutor>();
        services.AddSingleton<ScanEngine>();
        services.AddSingleton<PortfolioService>();
        services.AddSingleton<StatisticsService>();
        return services;
    }
}
