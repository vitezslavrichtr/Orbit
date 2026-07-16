using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Orbit.App.ViewModels;

public enum SettingsTab { Filters, Scan, Safety, ListingsTable, ActivityLog }

public partial class SettingsViewModel : ObservableObject
{
    [ObservableProperty] private SettingsTab _selectedTab = SettingsTab.Filters;

    public FiltersTabViewModel Filters { get; }
    public ScanTabViewModel Scan { get; }
    public SafetyTabViewModel Safety { get; }
    public ListingsTableTabViewModel ListingsTable { get; }
    public ActivityLogTabViewModel ActivityLog { get; }

    public SettingsViewModel(
        FiltersTabViewModel filters,
        ScanTabViewModel scan,
        SafetyTabViewModel safety,
        ListingsTableTabViewModel listingsTable,
        ActivityLogTabViewModel activityLog)
    {
        Filters = filters;
        Scan = scan;
        Safety = safety;
        ListingsTable = listingsTable;
        ActivityLog = activityLog;
    }

    [RelayCommand]
    private void SelectTab(string tab)
    {
        if (Enum.TryParse<SettingsTab>(tab, out var parsed))
        {
            SelectedTab = parsed;
            if (parsed == SettingsTab.ListingsTable) _ = ListingsTable.RefreshAsync();
            if (parsed == SettingsTab.ActivityLog) _ = ActivityLog.RefreshAsync();
        }
    }
}
