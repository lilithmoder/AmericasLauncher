// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Linux.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>What every page shares: settings and runners, dialogs, and the one game that may run at a time.</summary>
public sealed class AppServices
{
    public AppServices(LauncherCore core, IDialogs dialogs)
    {
        Core = core;
        Dialogs = dialogs;
    }

    public LauncherCore Core { get; }
    public IDialogs Dialogs { get; }
    public GameSlot Game { get; } = new();

    /// <summary>Raised when the runner list or settings that pages show changed (Custom Runners, folders, Proton).</summary>
    public event Action? SettingsChanged;

    public void NotifySettingsChanged() => SettingsChanged?.Invoke();

    /// <summary>
    /// Starts a game under Proton for a page: its output goes to that page's log and the log's input line types into
    /// it. False when another game is running or the start failed (the reason is in the log).
    /// </summary>
    public bool StartGame(string owner, LogViewModel log, string runnerId, LaunchRequest request, Action? onEnded = null)
    {
        if (!Game.TryClaim(owner))
        {
            log.Write($"[!!] {Game.Owner} is running a game. Stop it first.");
            return false;
        }
        try
        {
            var plan = Core.Compose(request, log.Write);
            var ctx = Core.ContextFor(runnerId);
            RunningGame? game = null;
            game = Core.Launcher.Start(plan, ctx, log.Write, () => Dispatcher.UIThread.Post(() =>
            {
                if (game != null && ReferenceEquals(Game.Current, game)) Game.Release();
                log.Sender = null;
                onEnded?.Invoke();
            }), Core.VisiblePaths());
            Game.Current = game;
            log.Sender = game.SendInput;
            log.Write("Started.");
            return true;
        }
        catch (Exception ex)
        {
            log.Write("[!!] " + ex.Message);
            Game.Release();
            return false;
        }
    }

    public Task<bool> StartGameAsync(string owner, LogViewModel log, string runnerId, LaunchRequest request, Action? onEnded = null) =>
        Task.FromResult(StartGame(owner, log, runnerId, request, onEnded));

    /// <summary>Stops the running game and every Windows process of its prefix.</summary>
    public async Task StopGameAsync(LogViewModel log)
    {
        if (Game.Current is not { } game) return;
        log.Write("Stopping...");
        var leftovers = await game.StopAsync(log.Write);
        log.Write(leftovers == 0 ? "Stopped." : $"Stopped ({leftovers} leftover process(es) ended).");
        if (ReferenceEquals(Game.Current, game) && game.HasExited) Game.Release();
    }

    /// <summary>Opens a folder or link; a problem is shown as a message.</summary>
    public async Task OpenAsync(string target)
    {
        if (Desktop.Open(target) is { } problem) await Dialogs.Message("Open", problem);
    }
}

/// <summary>
/// The running game. Runners, Darner, Leila and FoxHound share one Wine prefix, and Stop ends every Windows process
/// in it, so only one of them runs at a time.
/// </summary>
public sealed partial class GameSlot : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    private RunningGame? _current;

    /// <summary>Who started it ("Launch", "Darner", ...).</summary>
    [ObservableProperty] private string _owner = "";

    /// <summary>True from the click until the game has stopped (including the start-up).</summary>
    [ObservableProperty] private bool _busy;

    public bool IsRunning => Current != null;

    public bool TryClaim(string owner)
    {
        if (Busy || Current != null) return false;
        Busy = true;
        Owner = owner;
        return true;
    }

    public void Release()
    {
        Current = null;
        Busy = false;
        Owner = "";
    }
}

/// <summary>A page of the sidebar.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    protected PageViewModel(AppServices app, string title, string icon)
    {
        App = app;
        Title = title;
        Icon = icon;
    }

    protected AppServices App { get; }
    protected LauncherCore Core => App.Core;

    public string Title { get; }

    /// <summary>A path geometry (24x24) for the sidebar.</summary>
    public string Icon { get; }

    /// <summary>Called each time the page is shown.</summary>
    public virtual Task OnShownAsync() => Task.CompletedTask;
}
