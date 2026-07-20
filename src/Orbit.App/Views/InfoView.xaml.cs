using System.Reflection;
using System.Windows.Controls;

namespace Orbit.App.Views;

public partial class InfoView : UserControl
{
    public InfoView()
    {
        InitializeComponent();

        // Read the version off the assembly so it always matches the csproj <Version> and can
        // never drift from a hardcoded string again.
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionLabel.Text = version is null ? "v?" : $"v{version.Major}.{version.Minor}.{version.Build}";
    }
}
