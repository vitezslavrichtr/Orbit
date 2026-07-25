using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Orbit.App.Services;
using Orbit.App.ViewModels;

namespace Orbit.App;

public partial class MainWindow : Window
{
    private readonly NotificationCoordinator _notifications;

    // Scanning (and any pending purchases) must keep running when the window is "closed" —
    // only the tray's Exit command actually terminates the process, so every other close path
    // (the custom X button, Alt+F4) is intercepted and turned into a hide instead.
    private bool _allowClose;

    public MainWindow(ShellViewModel viewModel, NotificationCoordinator notifications)
    {
        InitializeComponent();
        DataContext = viewModel;

        _notifications = notifications;
        _notifications.OpenRequested += OnTrayOpenRequested;
        _notifications.ExitRequested += OnTrayExitRequested;
        Closing += OnWindowClosing;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        FitToScreen();
    }

    /// <summary>
    /// The window is a fixed-canvas design (1005x669), so on a small or heavily-scaled display its
    /// lower controls could sit off the bottom of the screen with no way to reach them (the window
    /// is intentionally non-resizable and its content is hard-clipped). Rather than rework the whole
    /// pixel-matched layout, scale the entire UI down uniformly to fit the work area — everything
    /// stays visible and proportional. Never scales UP.
    /// </summary>
    private void FitToScreen()
    {
        const double designWidth = 1005, designHeight = 669;
        var work = SystemParameters.WorkArea; // device-independent pixels, already DPI-adjusted
        var scale = Math.Min(1.0, Math.Min(work.Width / designWidth, work.Height / designHeight));
        if (scale >= 1.0) return;

        RootScale.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
        Width = designWidth * scale;
        Height = designHeight * scale;
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        _notifications.ShowFirstHideNoticeOnce();
        Hide();
    }

    private void OnTrayOpenRequested(object? sender, EventArgs e) => Dispatcher.Invoke(() =>
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    });

    /// <summary>Called when a second Orbit launch is refused by the single-instance guard: bring
    /// this (the already-running) window to the front, same as the tray's Open command, so the
    /// user sees their existing instance instead of nothing happening.</summary>
    public void SurfaceFromAnotherInstance()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void OnTrayExitRequested(object? sender, EventArgs e) => Dispatcher.Invoke(() =>
    {
        _allowClose = true;
        System.Windows.Application.Current.Shutdown();
    });
}
