using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace Orbit.App.Views;

public partial class ProfileView : UserControl
{
    public ProfileView()
    {
        InitializeComponent();
    }

    // WPF Hyperlink doesn't open a browser on its own — it just raises this event.
    private void OnDiscordDocsHyperlinkClick(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }
}
