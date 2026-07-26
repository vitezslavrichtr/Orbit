using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Orbit.Data;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOrbitData(this IServiceCollection services, string? dbPath = null)
    {
        var path = dbPath ?? OrbitDbContext.GetDefaultDbPath();
        services.AddDbContextFactory<OrbitDbContext>(options =>
            options.UseSqlite($"Data Source={path}").AddInterceptors(new SqlitePragmaInterceptor()));

        services.AddSingleton<PurchaseRepository>();
        services.AddSingleton<ScanSnapshotRepository>();
        services.AddSingleton<ScanRunRepository>();
        services.AddSingleton<ActivityLogRepository>();
        services.AddSingleton<SettingsRepository>();
        services.AddSingleton<BlacklistRepository>();
        services.AddSingleton<PriceHistoryRepository>();
        services.AddSingleton<WatchlistRepository>();

        return services;
    }

    public static async Task ApplyMigrationsAsync(this IServiceProvider provider)
    {
        var factory = provider.GetRequiredService<IDbContextFactory<OrbitDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
    }
}
