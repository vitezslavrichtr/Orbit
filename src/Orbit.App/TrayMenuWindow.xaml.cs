using System.Windows;
using System.Windows.Input;

namespace Orbit.App;

/// <summary>
/// Borderless popup that replaces the native tray context menu, styled 1:1 from the Figma
/// tray-menu design (node 780:12): dark card, thin divider, muted Manrope labels. Positioned
/// next to the cursor when the tray icon is right-clicked, and dismissed on click-away or
/// Escape like a real context menu.
/// </summary>
public partial class TrayMenuWindow : Window
{
    private bool _closed;

    public event EventHandler? OpenClicked;
    public event EventHandler? ExitClicked;

    public TrayMenuWindow()
    {
        InitializeComponent();
    }

    /// <summary>Positions the window with its bottom-right corner near the current cursor
    /// position — the usual spot for a system-tray flyout — and shows it. Uses the system DPI
    /// directly rather than a window handle, since the window has not been shown yet.</summary>
    public void ShowNearCursor()
    {
        var scale = GetDpiScale();
        var cursor = System.Windows.Forms.Cursor.Position;
        var workArea = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;

        var cursorX = cursor.X / scale;
        var cursorY = cursor.Y / scale;
        var workLeft = workArea.Left / scale;
        var workTop = workArea.Top / scale;
        var workRight = workArea.Right / scale;
        var workBottom = workArea.Bottom / scale;

        Left = Math.Clamp(cursorX - Width, workLeft, workRight - Width);
        Top = Math.Clamp(cursorY - Height, workTop, workBottom - Height);

        Show();
        Activate();
    }

    private static double GetDpiScale()
    {
        using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
        return g.DpiX / 96.0;
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        OpenClicked?.Invoke(this, EventArgs.Empty);
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        ExitClicked?.Invoke(this, EventArgs.Empty);
    }

    private void OnDeactivated(object? sender, EventArgs e) => CloseOnce();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) CloseOnce();
    }

    private void CloseOnce()
    {
        // Closing raises Deactivated as part of teardown, which would otherwise re-enter here.
        if (_closed) return;
        _closed = true;
        Close();
    }
}
