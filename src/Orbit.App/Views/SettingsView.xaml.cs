using System.Windows;
using System.Windows.Controls;
using Orbit.App.ViewModels;

namespace Orbit.App.Views;

public partial class SettingsView : UserControl
{
    private SettingsViewModel ViewModel => (SettingsViewModel)DataContext;

    public SettingsView()
    {
        InitializeComponent();
    }

    private void OnListingsTabChecked(object sender, RoutedEventArgs e) => _ = ViewModel.ListingsTable.RefreshAsync();

    private void OnActivityLogTabChecked(object sender, RoutedEventArgs e) => _ = ViewModel.ActivityLog.RefreshAsync();

    private void OnLiveToggleChecked(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Safety.IsLiveMode) ViewModel.Safety.RequestEnableLiveCommand.Execute(null);
    }

    private void OnLiveToggleUnchecked(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Safety.IsLiveMode) ViewModel.Safety.DisableLiveCommand.Execute(null);
    }
}
