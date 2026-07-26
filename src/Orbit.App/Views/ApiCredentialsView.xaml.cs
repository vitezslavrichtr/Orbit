using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Orbit.App.ViewModels;

namespace Orbit.App.Views;

public partial class ApiCredentialsView : UserControl
{
    public ApiCredentialsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Opens the marketplace's API documentation. The URL comes from the row's own view-model rather
    /// than a bound NavigateUri, so the rows with no setup help never attempt an empty-string-to-Uri
    /// conversion. A missing default browser must not take the app down with it.
    /// </summary>
    private void OnSetupLinkClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Hyperlink { DataContext: MarketplaceCredentialRowViewModel row }) return;
        if (string.IsNullOrWhiteSpace(row.SetupUrl)) return;

        try
        {
            Process.Start(new ProcessStartInfo(row.SetupUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            row.StatusMessage = $"Couldn't open {row.SetupUrl} — {ex.Message}";
        }
    }
}
