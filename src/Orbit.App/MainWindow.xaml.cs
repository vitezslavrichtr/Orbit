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

    private void OnTrayExitRequested(object? sender, EventArgs e) => Dispatcher.Invoke(() =>
    {
        _allowClose = true;
        System.Windows.Application.Current.Shutdown();
    });
}
