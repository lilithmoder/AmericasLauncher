// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>The window: a sidebar of pages, the page shown, and a banner while the game paths are missing.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(AppServices app)
    {
        App = app;
        Launch = new LaunchViewModel(app);
        Home = new HomeViewModel(app, Launch);
        Darner = new DarnerViewModel(app);
        FoxHound = new FoxHoundViewModel(app);
        GameData = new GameDataViewModel(app);
        PortStatus = new PortStatusViewModel(app);
        Settings = new SettingsViewModel(app);
        Pages = [Home, Launch, Darner, FoxHound, GameData, PortStatus, Settings];
        app.SettingsChanged += UpdateBanner;
        foreach (var w in app.Core.Catalog.Warnings) Launch.Log.Write("[!!] " + w);
        UpdateBanner();
        _selectedPage = Home;
        _ = Home.OnShownAsync();
    }

    public AppServices App { get; }
    public HomeViewModel Home { get; }
    public LaunchViewModel Launch { get; }
    public DarnerViewModel Darner { get; }
    public FoxHoundViewModel FoxHound { get; }
    public GameDataViewModel GameData { get; }
    public PortStatusViewModel PortStatus { get; }
    public SettingsViewModel Settings { get; }
    public IReadOnlyList<PageViewModel> Pages { get; }

    public string Version => "Americas Launcher " + AppInfo.Version;

    [ObservableProperty] private PageViewModel _selectedPage;
    [ObservableProperty] private string _banner = "";
    [ObservableProperty] private bool _showBanner;

    partial void OnSelectedPageChanged(PageViewModel value)
    {
        if (value != Settings) Settings.SaveOptionsNow();
        _ = value.OnShownAsync();
    }

    private void UpdateBanner()
    {
        var problem = App.Core.GamePathProblem();
        ShowBanner = problem != null;
        Banner = problem ?? "";
    }

    [RelayCommand]
    private void GoToSettings() => SelectedPage = Settings;

    /// <summary>Called when the window closes: pending Launch Options are saved; a running game keeps running.</summary>
    public void OnClosing() => Settings.SaveOptionsNow();
}
