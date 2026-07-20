using Microsoft.EntityFrameworkCore;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.Tests;

/// <summary>
/// Covers the JSON persistence contract AppSettingsService relies on: every Save*Async round-trips
/// through a fresh LoadAsync (i.e. a second app launch), and corrupt/legacy JSON in the store falls
/// back to defaults instead of crashing startup.
/// </summary>
public sealed class AppSettingsServiceTests : IDisposable
{
    private sealed class TempDbFactory : IDbContextFactory<OrbitDbContext>, IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-settings-{Guid.NewGuid():N}.db");
        private readonly DbContextOptions<OrbitDbContext> _options;

        public TempDbFactory()
        {
            _options = new DbContextOptionsBuilder<OrbitDbContext>().UseSqlite($"Data Source={_path}").Options;
            using var db = new OrbitDbContext(_options);
            db.Database.EnsureCreated();
        }

        public OrbitDbContext CreateDbContext() => new(_options);

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(_path); } catch (IOException) { /* temp */ }
        }
    }

    private readonly TempDbFactory _dbFactory = new();
    private readonly SettingsRepository _settingsRepository;
    private readonly ActivityLogRepository _activityLog;

    public AppSettingsServiceTests()
    {
        _settingsRepository = new SettingsRepository(_dbFactory);
        _activityLog = new ActivityLogRepository(_dbFactory);
    }

    public void Dispose() => _dbFactory.Dispose();

    private AppSettingsService NewService() => new(_settingsRepository, _activityLog);

    [Fact]
    public async Task SaveScanSettingsAsync_ThenLoadOnAFreshInstance_RoundTripsAllValues()
    {
        var saved = new ScanSettings
        {
            ScanInterval = TimeSpan.FromSeconds(45),
            MaxPurchasesPerScan = 3,
            MaxPurchasesPerDay = 12,
            DisplayCurrency = "EUR",
            SalesHistoryWindowDays = 60,
            DesktopNotifications = false,
            SoundAlerts = false,
            NotifyOnMatch = true,
            DiscordNotificationsEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/abc",
            DiscordDmEnabled = true,
            DiscordUserId = "123456789",
        };
        await NewService().SaveScanSettingsAsync(saved);

        var reloaded = NewService();
        await reloaded.LoadAsync();

        Assert.Equal(saved.ScanInterval, reloaded.ScanSettings.ScanInterval);
        Assert.Equal(saved.MaxPurchasesPerScan, reloaded.ScanSettings.MaxPurchasesPerScan);
        Assert.Equal(saved.MaxPurchasesPerDay, reloaded.ScanSettings.MaxPurchasesPerDay);
        Assert.Equal(saved.DisplayCurrency, reloaded.ScanSettings.DisplayCurrency);
        Assert.Equal(saved.SalesHistoryWindowDays, reloaded.ScanSettings.SalesHistoryWindowDays);
        Assert.Equal(saved.DesktopNotifications, reloaded.ScanSettings.DesktopNotifications);
        Assert.Equal(saved.SoundAlerts, reloaded.ScanSettings.SoundAlerts);
        Assert.Equal(saved.NotifyOnMatch, reloaded.ScanSettings.NotifyOnMatch);
        Assert.Equal(saved.DiscordNotificationsEnabled, reloaded.ScanSettings.DiscordNotificationsEnabled);
        Assert.Equal(saved.DiscordWebhookUrl, reloaded.ScanSettings.DiscordWebhookUrl);
        Assert.Equal(saved.DiscordDmEnabled, reloaded.ScanSettings.DiscordDmEnabled);
        Assert.Equal(saved.DiscordUserId, reloaded.ScanSettings.DiscordUserId);
    }

    [Fact]
    public async Task SaveSafetySettingsAsync_ThenLoadOnAFreshInstance_RoundTripsAllValues()
    {
        var saved = new SafetySettings
        {
            TradeMode = TradeMode.Live,
            PurchaseMode = PurchaseMode.AutoBuy,
            EmergencyStop = false,
            MinProfitPercent = 8m,
            MaxPurchasePrice = 250m,
            MaxDailySpend = 1000m,
            MinLiquidity = 3,
            MinHistoricalSales = 2,
        };
        await NewService().SaveSafetySettingsAsync(saved);

        var reloaded = NewService();
        await reloaded.LoadAsync();

        Assert.Equal(saved.TradeMode, reloaded.SafetySettings.TradeMode);
        Assert.Equal(saved.PurchaseMode, reloaded.SafetySettings.PurchaseMode);
        Assert.Equal(saved.EmergencyStop, reloaded.SafetySettings.EmergencyStop);
        Assert.Equal(saved.MinProfitPercent, reloaded.SafetySettings.MinProfitPercent);
        Assert.Equal(saved.MaxPurchasePrice, reloaded.SafetySettings.MaxPurchasePrice);
        Assert.Equal(saved.MaxDailySpend, reloaded.SafetySettings.MaxDailySpend);
        Assert.Equal(saved.MinLiquidity, reloaded.SafetySettings.MinLiquidity);
        Assert.Equal(saved.MinHistoricalSales, reloaded.SafetySettings.MinHistoricalSales);
    }

    [Fact]
    public async Task SaveFilterCriteriaAsync_ThenLoadOnAFreshInstance_RoundTripsAllValues()
    {
        var saved = new FilterCriteria
        {
            MinPrice = 5m,
            MaxPrice = 500m,
            MinProfit = 2m,
            MinProfitPercent = 15m,
            Marketplaces = [Marketplace.CSFloat, Marketplace.Skinport],
            SkinNameContains = "AK-47",
            Wears = [SkinWear.FactoryNew, SkinWear.MinimalWear],
            MinFloat = 0.01,
            MaxFloat = 0.15,
            MinLiquidity = 4,
        };
        await NewService().SaveFilterCriteriaAsync(saved);

        var reloaded = NewService();
        await reloaded.LoadAsync();

        Assert.Equal(saved.MinPrice, reloaded.FilterCriteria.MinPrice);
        Assert.Equal(saved.MaxPrice, reloaded.FilterCriteria.MaxPrice);
        Assert.Equal(saved.MinProfit, reloaded.FilterCriteria.MinProfit);
        Assert.Equal(saved.MinProfitPercent, reloaded.FilterCriteria.MinProfitPercent);
        Assert.Equal(saved.Marketplaces, reloaded.FilterCriteria.Marketplaces);
        Assert.Equal(saved.SkinNameContains, reloaded.FilterCriteria.SkinNameContains);
        Assert.Equal(saved.Wears, reloaded.FilterCriteria.Wears);
        Assert.Equal(saved.MinFloat, reloaded.FilterCriteria.MinFloat);
        Assert.Equal(saved.MaxFloat, reloaded.FilterCriteria.MaxFloat);
        Assert.Equal(saved.MinLiquidity, reloaded.FilterCriteria.MinLiquidity);
    }

    [Fact]
    public async Task SaveFilterPresetsAsync_ThenGetOnAFreshInstance_RoundTripsTheDictionary()
    {
        var presets = new Dictionary<string, FilterCriteria>
        {
            ["Knives $50-200"] = new() { MinPrice = 50m, MaxPrice = 200m },
            ["Cases under $1"] = new() { MaxPrice = 1m },
        };
        await NewService().SaveFilterPresetsAsync(presets);

        var reloaded = await NewService().GetFilterPresetsAsync();

        Assert.Equal(2, reloaded.Count);
        Assert.Equal(50m, reloaded["Knives $50-200"].MinPrice);
        Assert.Equal(200m, reloaded["Knives $50-200"].MaxPrice);
        Assert.Equal(1m, reloaded["Cases under $1"].MaxPrice);
    }

    [Fact]
    public async Task GetFilterPresetsAsync_WhenNeverSaved_ReturnsEmptyNotNull()
    {
        var presets = await NewService().GetFilterPresetsAsync();

        Assert.NotNull(presets);
        Assert.Empty(presets);
    }

    [Fact]
    public async Task LoadAsync_CorruptJsonInStore_FallsBackToDefaultsInsteadOfThrowing()
    {
        await _settingsRepository.SetAsync("scan_settings", "{ not valid json !!");
        await _settingsRepository.SetAsync("safety_settings", "null-ish garbage");
        await _settingsRepository.SetAsync("filter_criteria", "[]"); // wrong shape entirely

        var service = NewService();
        await service.LoadAsync(); // must not throw

        Assert.Equal(new ScanSettings().MaxPurchasesPerScan, service.ScanSettings.MaxPurchasesPerScan);
        Assert.Equal(new SafetySettings().MaxPurchasePrice, service.SafetySettings.MaxPurchasePrice);
        Assert.Equal(new FilterCriteria().MinProfitPercent, service.FilterCriteria.MinProfitPercent);
    }

    [Fact]
    public async Task LoadAsync_NothingEverSaved_UsesDefaultsForEveryBlob()
    {
        var service = NewService();
        await service.LoadAsync();

        Assert.Equal(new ScanSettings().ScanInterval, service.ScanSettings.ScanInterval);
        Assert.Equal(new SafetySettings().TradeMode, service.SafetySettings.TradeMode);
        Assert.Equal(new FilterCriteria().MaxPrice, service.FilterCriteria.MaxPrice);
    }

    [Fact]
    public async Task TriggerEmergencyStopAsync_SetsEmergencyStopAndPreservesOtherFields()
    {
        var service = NewService();
        await service.SaveSafetySettingsAsync(new SafetySettings
        {
            TradeMode = TradeMode.Live,
            PurchaseMode = PurchaseMode.AutoBuy,
            MinProfitPercent = 20m,
            MaxPurchasePrice = 300m,
            MaxDailySpend = 900m,
            MinLiquidity = 5,
            MinHistoricalSales = 3,
        });

        await service.TriggerEmergencyStopAsync();

        Assert.True(service.SafetySettings.EmergencyStop);
        Assert.Equal(TradeMode.Live, service.SafetySettings.TradeMode);
        Assert.Equal(PurchaseMode.AutoBuy, service.SafetySettings.PurchaseMode);
        Assert.Equal(20m, service.SafetySettings.MinProfitPercent);
        Assert.Equal(300m, service.SafetySettings.MaxPurchasePrice);
        Assert.Equal(900m, service.SafetySettings.MaxDailySpend);
        Assert.Equal(5, service.SafetySettings.MinLiquidity);
        Assert.Equal(3, service.SafetySettings.MinHistoricalSales);

        var log = await _activityLog.GetRecentAsync(10);
        Assert.Contains(log, e => e.EventType == ActivityEventType.EmergencyStopTriggered);
    }

    [Fact]
    public async Task LoadAsync_FeeOverridesSaved_BuildsFeeScheduleFromThem()
    {
        var overrides = new Dictionary<Marketplace, decimal> { [Marketplace.CSFloat] = 0.03m };
        await _settingsRepository.SetAsync("fee_overrides", System.Text.Json.JsonSerializer.Serialize(overrides));

        var service = NewService();
        await service.LoadAsync();

        Assert.Equal(0.03m, service.FeeSchedule.GetSellFeeRate(Marketplace.CSFloat));
    }
}
