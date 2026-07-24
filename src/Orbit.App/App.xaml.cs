using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Orbit.App.Services;
using Orbit.App.ViewModels;
using Orbit.Data;
using Orbit.Engine;
using Orbit.Marketplaces;

namespace Orbit.App;

public partial class App : Application
{
    public IServiceProvider Services { get; private set; } = null!;

    private string? _lastDialogMessage;
    private DateTime _lastDialogAtUtc = DateTime.MinValue;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The whole app is English regardless of the machine's Windows locale. Dates were
        // already forced invariant individually; this makes every number format (prices,
        // percents, log messages) invariant too, so "9.80" never renders as "9,80".
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogCrash(args.ExceptionObject as Exception, "AppDomain.UnhandledException");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash(args.Exception, "TaskScheduler.UnobservedTaskException");
            args.SetObserved();
        };

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddDebug());
        services.AddOrbitData();
        services.AddOrbitMarketplaces();
        services.AddOrbitEngine();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<PortfolioViewModel>();
        services.AddSingleton<StatisticsViewModel>();
        services.AddSingleton<MainWindow>();

        services.AddSingleton<FiltersTabViewModel>();
        services.AddSingleton<ScanTabViewModel>();
        services.AddSingleton<SafetyTabViewModel>();
        services.AddSingleton<ListingsTableTabViewModel>();
        services.AddSingleton<ActivityLogTabViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<ApiCredentialsViewModel>();
        services.AddSingleton<ShellViewModel>();

        services.AddSingleton<SkinCatalogService>();
        services.AddSingleton<Orbit.App.Services.Discord.DiscordBotService>();
        services.AddSingleton(sp => new DiscordNotificationService(
            () => sp.GetRequiredService<AppSettingsService>().ScanSettings,
            () => sp.GetRequiredService<Orbit.Security.SecretVault>().GetSecret(Orbit.Security.CredentialKeys.DiscordWebhookUrl),
            sp.GetRequiredService<ILogger<DiscordNotificationService>>(),
            sp.GetRequiredService<ActivityLogRepository>(),
            sp.GetRequiredService<Orbit.App.Services.Discord.DiscordBotService>()));
        services.AddSingleton<ProfileViewModel>();
        services.AddSingleton<NotificationCoordinator>();

        Services = services.BuildServiceProvider();

        await Services.ApplyMigrationsAsync();

        // A 24/7 scanner writes thousands of rows a day; without pruning orbit.db grows forever.
        await Services.GetRequiredService<ScanSnapshotRepository>().PruneOlderThanAsync(TimeSpan.FromDays(30));
        await Services.GetRequiredService<ScanRunRepository>().PruneOlderThanAsync(TimeSpan.FromDays(90));
        await Services.GetRequiredService<ActivityLogRepository>().PruneOlderThanAsync(TimeSpan.FromDays(30));

        // A purchase left in Executing means the process died between claiming it and recording
        // the outcome — we don't know if the money left the account. Surface it for manual
        // reconciliation instead of silently dropping it or (worse) re-buying it.
        var purchases = Services.GetRequiredService<PurchaseRepository>();
        var activity = Services.GetRequiredService<ActivityLogRepository>();
        foreach (var stuck in await purchases.GetExecutingAsync())
        {
            await activity.LogAsync(Orbit.Core.ActivityEventType.PurchaseApprovalBlocked,
                $"Purchase of {stuck.SkinName} ({stuck.PurchasePrice:0.00}) was interrupted mid-buy — " +
                "check your CSFloat account to confirm whether it went through before retrying.");
        }

        var settings = Services.GetRequiredService<AppSettingsService>();
        await settings.LoadAsync();

        // Fire-and-forget: the bot logging in (or discovering there's no token yet) must never
        // delay the window from showing. DiscordBotService.StartAsync no-ops cleanly if disabled.
        if (settings.ScanSettings.DiscordDmEnabled)
        {
            _ = Services.GetRequiredService<Orbit.App.Services.Discord.DiscordBotService>().StartAsync();
        }

        var viewModel = Services.GetRequiredService<DashboardViewModel>();
        await viewModel.InitializeAsync();

        // Instantiated for its event subscriptions + tray icon; must exist on the UI thread
        // before the first scan can fire notifications.
        Services.GetRequiredService<NotificationCoordinator>();

        var mainWindow = Services.GetRequiredService<MainWindow>();
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Disposes IDisposable/IAsyncDisposable singletons — most importantly the tray
        // NotifyIcon, which would otherwise linger as a ghost icon in the system tray after the
        // process exits. ScanEngine only implements IAsyncDisposable, so the container's
        // synchronous Dispose() throws ("type only implements IAsyncDisposable") — DisposeAsync
        // is the one the built-in ServiceProvider supports for that case; block on it since the
        // app is exiting anyway.
        if (Services is IAsyncDisposable asyncDisposable)
        {
            asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        base.OnExit(e);
    }

    /// <summary>
    /// Last-resort safety net: an unhandled exception on the UI thread would otherwise kill the
    /// whole app. Log full details and keep running instead of crashing on a single bad action.
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception, "DispatcherUnhandledException");
        e.Handled = true;

        // A single bad binding can throw once per row in a list — every occurrence is still
        // logged above, but only pop one dialog per burst so it can't stack dozens of copies.
        var now = DateTime.UtcNow;
        var sameAsLast = e.Exception.Message == _lastDialogMessage && (now - _lastDialogAtUtc) < TimeSpan.FromSeconds(3);
        _lastDialogMessage = e.Exception.Message;
        _lastDialogAtUtc = now;
        if (sameAsLast) return;

        var logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orbit", "crash.log");
        MessageBox.Show(
            $"Something went wrong, but Orbit will keep running.\n\n{e.Exception.Message}\n\n" +
            $"Full details were written to {logPath} — attach it if you report this.",
            "Orbit — unexpected error", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static void LogCrash(Exception? ex, string source)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orbit");
            Directory.CreateDirectory(dir);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}\n{ex}\n\n";
            File.AppendAllText(Path.Combine(dir, "crash.log"), line);
        }
        catch
        {
            // Logging must never itself throw during crash handling.
        }
    }
}
