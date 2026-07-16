using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Orbit.App.ViewModels;

public enum ShellPage { Dashboard, Settings, Api, Info, Profile }

/// <summary>
/// Owns in-window navigation: the icon rail (Settings/API/Info), the logo (home), and the
/// account button (Profile) swap the content area in place rather than opening separate windows.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    [ObservableProperty] private ShellPage _currentPage = ShellPage.Dashboard;

    public DashboardViewModel Dashboard { get; }
    public SettingsViewModel Settings { get; }
    public ApiCredentialsViewModel Api { get; }
    public ProfileViewModel Profile { get; }

    public ShellViewModel(DashboardViewModel dashboard, SettingsViewModel settings, ApiCredentialsViewModel api, ProfileViewModel profile)
    {
        Dashboard = dashboard;
        Settings = settings;
        Api = api;
        Profile = profile;
    }

    [RelayCommand]
    private void NavigateHome() => CurrentPage = ShellPage.Dashboard;

    [RelayCommand]
    private void NavigateSettings() => CurrentPage = ShellPage.Settings;

    [RelayCommand]
    private void NavigateApi() => CurrentPage = ShellPage.Api;

    [RelayCommand]
    private void NavigateInfo() => CurrentPage = ShellPage.Info;

    [RelayCommand]
    private void NavigateProfile() => CurrentPage = ShellPage.Profile;
}
