// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>
/// Home: Quick Play. One runner chosen once (OneClickRunnerId, as on Windows); Play gets and builds it when needed,
/// then starts the game. Its log is the Launch page's log.
/// </summary>
public sealed partial class HomeViewModel : PageViewModel
{
    private readonly LaunchViewModel _launch;

    public HomeViewModel(AppServices app, LaunchViewModel launch) : base(app, "Home", Icons.Home)
    {
        _launch = launch;
        App.SettingsChanged += Reload;
        App.Game.PropertyChanged += (_, _) => Refresh();
        _launch.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LaunchViewModel.Busy)) Refresh(); };
        Reload();
    }

    public LogViewModel Log => _launch.Log;

    public ObservableCollection<RunnerProfile> Runners { get; } = new();

    [ObservableProperty] private RunnerProfile? _runner;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _gameText = "";
    [ObservableProperty] private bool _gameMissing;

    public bool CanPlay => !_launch.Busy && (RunningHere || !App.Game.Busy) && Runner != null;
    public bool RunningHere => App.Game.IsRunning && App.Game.Owner == _launch.Title;
    public string PlayText => RunningHere ? "Stop Game" : "Play";

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(RunningHere));
        OnPropertyChanged(nameof(PlayText));
        ShowStatus();
    }

    private void Reload()
    {
        Runners.Clear();
        foreach (var c in _launch.Cards) Runners.Add(c.Profile);
        Runner = Runners.FirstOrDefault(r => r.Id.Equals(Core.Config.OneClickRunnerId, StringComparison.OrdinalIgnoreCase));
        ShowStatus();
    }

    partial void OnRunnerChanged(RunnerProfile? value)
    {
        if (value != null && Core.Config.OneClickRunnerId != value.Id)
        {
            Core.Config.OneClickRunnerId = value.Id;
            Core.SaveConfig();
        }
        Refresh();
    }

    public override Task OnShownAsync()
    {
        ShowStatus();
        return Task.CompletedTask;
    }

    private void ShowStatus()
    {
        var problem = Core.GamePathProblem();
        GameMissing = problem != null;
        GameText = problem ?? $"Game: {Core.Config.GameExe}";
        if (Runner is not { } p) { Status = "Choose the runner Quick Play uses."; return; }
        var info = Core.Catalog.InfoFor(p);
        Status = LauncherCore.IsLeila(p)
            ? "Leila: download it on the Launch page (Install last), then Play."
            : info.RecipeMissing ? $"{p.Name} has no Linux build recipe; see the Launch page's Details."
            : Core.Runners.IsInstalled(p) ? $"{p.Name} is built and ready."
            : $"{p.Name} is not built yet: Play downloads and builds it first (several minutes).";
    }

    [RelayCommand]
    private async Task Play()
    {
        if (RunningHere)
        {
            await App.StopGameAsync(Log);
            return;
        }
        if (Runner is not { } p) return;
        if (!LauncherCore.IsLeila(p) && !Core.Runners.IsInstalled(p))
        {
            Log.Write($"=== Quick Play: getting and building {p.Name} ===");
            if (!await _launch.InstallAndBuildAsync(p)) { ShowStatus(); return; }
        }
        await _launch.LaunchAsync(p);
        ShowStatus();
    }

    [RelayCommand]
    private async Task Update()
    {
        if (Runner is not { } p || LauncherCore.IsLeila(p)) return;
        var status = await Core.Runners.CheckForUpdateAsync(p);
        if (status == UpdateStatus.UpToDate) { Log.Write($"{p.Name} is up to date."); return; }
        if (status == UpdateStatus.Unknown) Log.Write($"Could not check {p.Name} (offline?); updating anyway.");
        await _launch.InstallAndBuildAsync(p);
        ShowStatus();
    }
}
