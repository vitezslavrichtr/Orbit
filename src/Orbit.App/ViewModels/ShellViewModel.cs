using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Orbit.App.ViewModels;

public enum ShellPage { Dashboard, Portfolio, Statistics, Watchlist, Settings, Api, Info, Profile }

/// <summary>
/// Owns in-window navigation: the icon rail (Portfolio/Statistics/Settings/API/Info), the logo
/// (home), and the account button (Profile) swap the content area in place rather than opening
/// separate windows.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    [ObservableProperty] private ShellPage _currentPage = ShellPage.Dashboard;

    public DashboardViewModel Dashboard { get; }
    public PortfolioViewModel Portfolio { get; }
    public StatisticsViewModel Statistics { get; }
    public WatchlistViewModel Watchlist { get; }
    public SettingsViewModel Settings { get; }
    public ApiCredentialsViewModel Api { get; }
    public ProfileViewModel Profile { get; }

    public ShellViewModel(DashboardViewModel dashboard, PortfolioViewModel portfolio, StatisticsViewModel statistics,
        WatchlistViewModel watchlist, SettingsViewModel settings, ApiCredentialsViewModel api, ProfileViewModel profile)
    {
        Dashboard = dashboard;
        Portfolio = portfolio;
        Statistics = statistics;
        Watchlist = watchlist;
        Settings = settings;
        Api = api;
        Profile = profile;
    }

    // Portfolio, Statistics and Watchlist recompute from the database each time they're opened, so
    // they always reflect the latest sales/scans/entries without needing a manual refresh.
    partial void OnCurrentPageChanged(ShellPage value)
    {
        if (value == ShellPage.Dashboard) _ = Dashboard.RefreshAsync();
        else if (value == ShellPage.Portfolio) _ = Portfolio.InitializeAsync();
        else if (value == ShellPage.Statistics) _ = Statistics.InitializeAsync();
        else if (value == ShellPage.Watchlist) _ = Watchlist.InitializeAsync();
    }

    [RelayCommand]
    private void NavigateHome() => CurrentPage = ShellPage.Dashboard;

    [RelayCommand]
    private void NavigatePortfolio() => CurrentPage = ShellPage.Portfolio;

    [RelayCommand]
    private void NavigateStatistics() => CurrentPage = ShellPage.Statistics;

    [RelayCommand]
    private void NavigateWatchlist() => CurrentPage = ShellPage.Watchlist;

    [RelayCommand]
    private void NavigateSettings() => CurrentPage = ShellPage.Settings;

    [RelayCommand]
    private void NavigateApi() => CurrentPage = ShellPage.Api;

    [RelayCommand]
    private void NavigateInfo() => CurrentPage = ShellPage.Info;

    [RelayCommand]
    private void NavigateProfile() => CurrentPage = ShellPage.Profile;
}
