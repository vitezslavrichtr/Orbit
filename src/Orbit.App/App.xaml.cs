using System.IO;
using System.Threading;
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

    // Session-scoped names (no Global\ prefix) — the case we're guarding is the same user double-
    // launching a tray-minimized Orbit, which is always within one session. The GUID suffix keeps
    // the names from colliding with any unrelated app's mutex.
    private const string SingleInstanceMutexName = "Orbit-SingleInstance-3f9a1c7b-6e21-4d0a-9b8e-1c2d3e4f5a6b";
    private const string ShowWindowEventName = "Orbit-ShowWindow-3f9a1c7b-6e21-4d0a-9b8e-1c2d3e4f5a6b";
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowSignal;
    private RegisteredWaitHandle? _showWindowRegistration;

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

        // Refuse to become a second process BEFORE touching orbit.db or the Discord gateway. Two
        // instances would share one SQLite file AND each keep its own in-memory money-safety state
        // (PurchaseGate, daily-spend/purchase-count reads), so the same opportunity could be bought
        // twice in Live mode with the caps silently overrun. If one is already running, poke it to
        // surface its window and exit.
        if (!TryAcquireSingleInstance())
        {
            Shutdown();
            return;
        }

        // async void with no guard = a startup exception (e.g. a locked DB during migration) gets
        // swallowed by DispatcherUnhandledException, leaving a headless zombie: no window, no tray
        // icon, process still resident. Catch it here and exit cleanly instead.
        try
        {
            await InitializeAsync();
        }
        catch (Exception ex)
        {
            LogCrash(ex, "OnStartup");
            MessageBox.Show(
                $"Orbit couldn't start.\n\n{ex.Message}\n\nDetails were written to the crash log. " +
                "If Orbit was already running, close the other copy and try again.",
                "Orbit — startup failed", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private async Task InitializeAsync()
    {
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

        // Exchange rates: load the cached ones synchronously-ish (a single settings read) so money
        // renders converted on first paint, but never block the window on the network — the fetch
        // is fire-and-forget and every label re-renders via RatesChanged when it lands.
        var fx = Services.GetRequiredService<FxRateService>();
        _ = fx.InitializeAsync();

        // Fire-and-forget: the bot logging in (or discovering there's no token yet) must never
        // delay the window from showing. DiscordBotService.StartAsync no-ops cleanly if disabled.
        if (settings.ScanSettings.DiscordDmEnabled)
        {
            _ = Services.GetRequiredService<Orbit.App.Services.Discord.DiscordBotService>().StartAsync();
        }

        var viewModel = Services.GetRequiredService<DashboardViewModel>();

        // Instantiated for its event subscriptions + tray icon; must exist on the UI thread
        // before the first scan can fire notifications.
        Services.GetRequiredService<NotificationCoordinator>();

        var mainWindow = Services.GetRequiredService<MainWindow>();
        mainWindow.Show();

        // Now that the window exists, start listening for a second launch that wants us to surface it.
        RegisterSecondInstanceListener(mainWindow);

        // Populate the dashboard AFTER the window is up. InitializeAsync values holdings against the
        // sales-history source (rate-limited CSFloat HTTP), so awaiting it before Show() meant a
        // returning user with holdings stared at nothing — the app looked like it hadn't launched.
        // Its own refreshes marshal to the dispatcher and are non-fatal, so fire-and-forget is safe.
        _ = viewModel.InitializeAsync();
    }

    /// <summary>
    /// Acquires the single-instance mutex. Returns true if this is the first (or only) instance and
    /// startup should continue; false if another instance already owns it (we've signalled that one
    /// to surface its window and this process should exit). Never blocks startup on an OS error —
    /// if the named mutex can't be created it degrades to allowing the launch.
    /// </summary>
    private bool TryAcquireSingleInstance()
    {
        var createdNew = false;
        try
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out createdNew);
        }
        catch (AbandonedMutexException)
        {
            // A previous instance crashed while holding it — ownership passes to us, which is fine.
            createdNew = true;
        }
        catch (Exception ex)
        {
            LogCrash(ex, "SingleInstance.Acquire");
            return true; // don't refuse to launch just because the guard couldn't be set up
        }

        if (createdNew)
        {
            try { _showWindowSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName); }
            catch (Exception ex) { LogCrash(ex, "SingleInstance.Signal"); }
            return true;
        }

        // Another instance holds the mutex: ask it to bring its window to the front, then exit.
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
        }
        catch (Exception ex)
        {
            LogCrash(ex, "SingleInstance.Notify");
        }
        return false;
    }

    private void RegisterSecondInstanceListener(MainWindow window)
    {
        if (_showWindowSignal is null) return;
        _showWindowRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showWindowSignal,
            (_, _) => window.Dispatcher.BeginInvoke(window.SurfaceFromAnotherInstance),
            state: null, millisecondsTimeOutInterval: Timeout.Infinite, executeOnlyOnce: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Stop listening for second-instance signals and release the mutex early, so a relaunch
        // immediately after exit isn't rejected against a mutex we're still holding.
        try { _showWindowRegistration?.Unregister(null); } catch { /* best-effort teardown */ }
        try { _showWindowSignal?.Dispose(); } catch { /* best-effort teardown */ }

        // Disposes IDisposable/IAsyncDisposable singletons — most importantly the tray NotifyIcon,
        // which would otherwise linger as a ghost icon after the process exits. The scan loop and
        // Discord background tasks are detached (Task.Run) with ConfigureAwait(false) teardown, so
        // blocking here no longer deadlocks the UI thread — but bound the wait anyway so a wedged
        // gateway logout can never hang exit. On timeout we proceed and let the process terminate.
        if (Services is IAsyncDisposable asyncDisposable)
        {
            try
            {
                var disposeTask = asyncDisposable.DisposeAsync().AsTask();
                if (!disposeTask.Wait(TimeSpan.FromSeconds(8)))
                {
                    LogCrash(new TimeoutException("Container disposal did not finish within 8s at exit."), "OnExit.DisposeAsync");
                }
            }
            catch (Exception ex)
            {
                LogCrash(ex, "OnExit.DisposeAsync");
            }
        }

        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* not owned / already released */ }
        try { _singleInstanceMutex?.Dispose(); } catch { /* best-effort teardown */ }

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
