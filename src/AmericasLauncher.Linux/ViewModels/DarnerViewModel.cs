// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>One choice of a game setting.</summary>
public sealed record SettingChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One line of the Darner settings editor: a list of choices, or a text box.</summary>
public sealed partial class SettingRowViewModel : ObservableObject
{
    public SettingRowViewModel(NvOtherSetting def)
    {
        Def = def;
        Choices = def.Values.Select(v => new SettingChoice(v.Value, v.Label.Length == 0 ? "(auto)" : v.Label)).ToList();
    }

    public NvOtherSetting Def { get; }
    public string Key => Def.Key;
    public string Label => Def.Label;
    public string Hint => Def.Hint;
    public bool IsText => Def.IsText;
    public bool IsChoice => !Def.IsText;
    public IReadOnlyList<SettingChoice> Choices { get; }

    [ObservableProperty] private SettingChoice? _selected;
    [ObservableProperty] private string _text = "";

    public string Value => IsText ? Text : Selected?.Value ?? Def.Default;

    public void Set(string value)
    {
        if (IsText) Text = value;
        else Selected = Choices.FirstOrDefault(c => c.Value == value) ?? Choices.FirstOrDefault(c => c.Value == Def.Default) ?? Choices[0];
    }
}

public sealed class SettingGroupViewModel(string name, IReadOnlyList<SettingRowViewModel> rows)
{
    public string Name { get; } = name;
    public IReadOnlyList<SettingRowViewModel> Rows { get; } = rows;
}

/// <summary>
/// Darner (the "Nvidia" runner of the Windows launcher): darner.exe is downloaded into the game folder and started
/// with no arguments under Proton; its settings file lives in the prefix's AppData\Local\darner.
/// </summary>
public sealed partial class DarnerViewModel : PageViewModel
{
    private const string OwnerName = "Darner";

    public DarnerViewModel(AppServices app) : base(app, OwnerName, Icons.Chip)
    {
        Groups = DarnerSettingsFile.All
            .GroupBy(d => d.Group)
            .Select(g => new SettingGroupViewModel(g.Key, g.Select(d => new SettingRowViewModel(d)).ToList()))
            .ToList();
        App.Game.PropertyChanged += (_, _) => Refresh();
        UpdateState();
    }

    public LogViewModel Log { get; } = new(showInput: true);

    public IReadOnlyList<SettingGroupViewModel> Groups { get; }

    [ObservableProperty] private string _status = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWork), nameof(CanLaunch))]
    private bool _busy;

    /// <summary>"Preload shaders" for the next start only (VICTORY_PRELOAD=1).</summary>
    [ObservableProperty] private bool _preload;

    [ObservableProperty] private string _settingsPath = "";
    [ObservableProperty] private string _settingsNote = "";

    private RunnerProfile? Profile => Core.Catalog.Find(RunnerCatalog.DarnerId);
    private string Exe => string.IsNullOrWhiteSpace(Core.Config.NvidiaFolder) ? "" : Path.Combine(Core.Config.NvidiaFolder, "darner.exe");
    public bool Installed => Exe != "" && File.Exists(Exe);
    public bool RunningHere => App.Game.IsRunning && App.Game.Owner == OwnerName;
    public bool CanWork => !Busy && !RunningHere;
    public bool CanLaunch => !Busy && (RunningHere || (!App.Game.Busy && Installed));
    public string LaunchText => RunningHere ? "Stop" : "Launch";
    private PrefixLayout Prefix => Core.PrefixFor(RunnerCatalog.DarnerId);

    private void Refresh()
    {
        OnPropertyChanged(nameof(RunningHere));
        OnPropertyChanged(nameof(CanWork));
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(LaunchText));
    }

    private void UpdateState()
    {
        Status = Installed
            ? $"Installed{(Core.Config.NvidiaTag.Length > 0 ? $" (release {Core.Config.NvidiaTag})" : "")}: {Exe}"
            : "Not installed yet. Click Install last.";
        OnPropertyChanged(nameof(Installed));
        Refresh();
    }

    public override Task OnShownAsync()
    {
        UpdateState();
        LoadSettings();
        return Task.CompletedTask;
    }

    private async Task RunAsync(string status, Func<Task> op)
    {
        if (Busy) return;
        Busy = true;
        Status = status;
        try { await op(); }
        catch (Exception ex) { Log.Write("[!!] " + ex.Message); }
        finally
        {
            Busy = false;
            if (Status == status) UpdateState();
            else { OnPropertyChanged(nameof(Installed)); Refresh(); }
        }
    }

    [RelayCommand]
    private Task InstallLast() => RunAsync("Loading the newest release...", async () =>
    {
        var latest = (await ReleaseDownloads.DarnerLinksAsync())[0];
        await InstallAsync(latest.Tag, latest.Url);
    });

    [RelayCommand]
    private async Task InstallOld()
    {
        List<(string Tag, string Url)> links;
        try { links = await ReleaseDownloads.DarnerLinksAsync(); }
        catch (Exception ex) { await App.Dialogs.Message("Install old", "Could not load the releases: " + ex.Message); return; }
        var i = await App.Dialogs.Choose("Install an older version", "Choose a release of darner.exe to download:",
            links.Select(l => l.Tag == Core.Config.NvidiaTag ? $"{l.Tag}  (installed)" : l.Tag).ToList());
        if (i < 0) return;
        await RunAsync("Downloading...", () => InstallAsync(links[i].Tag, links[i].Url));
    }

    private async Task InstallAsync(string tag, string url)
    {
        await App.Dialogs.Message("Darner",
            "darner.exe must be downloaded into the folder where your game files and the game's exe are " +
            "(the folder that contains game_scarlett_master.exe).\n\nNext, choose that folder.");
        var folder = await App.Dialogs.PickFolder("Choose the folder with your game files and exe",
            Directory.Exists(Core.Config.NvidiaFolder) ? Core.Config.NvidiaFolder : Core.Config.GameFolder);
        if (string.IsNullOrWhiteSpace(folder)) { UpdateState(); return; }

        Log.Write($"Downloading darner.exe {tag} ...");
        try
        {
            await ReleaseDownloads.DownloadAsync(url, Path.Combine(folder, "darner.exe"),
                s => Dispatcher.UIThread.Post(() => Status = "Downloading darner.exe... " + s), null);
        }
        catch (Exception first)
        {
            // The link in link.txt can expire; the release page of the project has the same file.
            Log.Write($"[!!] {first.Message}; trying {ReleaseDownloads.DarnerSite} ...");
            await ReleaseDownloads.DownloadAsync(ReleaseDownloads.DarnerFallbackUrl(tag), Path.Combine(folder, "darner.exe"),
                s => Dispatcher.UIThread.Post(() => Status = "Downloading darner.exe... " + s), null);
        }
        Core.Config.NvidiaFolder = folder;
        Core.Config.NvidiaTag = tag;
        Core.SaveConfig();
        Log.Write($"Downloaded: {Exe} (release {tag}). Its download is not hash-checked (the project publishes no hashes).");
        UpdateState();
    }

    [RelayCommand]
    private Task Check() => RunAsync("Checking for updates...", async () =>
    {
        string message;
        try
        {
            var latest = (await ReleaseDownloads.DarnerLinksAsync())[0].Tag;
            message = string.IsNullOrEmpty(Core.Config.NvidiaTag) ? $"Latest release: {latest}. The installed version is unknown: click Install last to update."
                : string.Equals(latest, Core.Config.NvidiaTag, StringComparison.OrdinalIgnoreCase) ? $"Up to date (release {latest})."
                : $"An update is available ({Core.Config.NvidiaTag} -> {latest}). Click Install last to update.";
        }
        catch { message = "Could not check (offline?)."; }
        Status = message;
    });

    [RelayCommand]
    private async Task DeleteExe()
    {
        if (!CanWork) { await App.Dialogs.Message("Darner", "Stop the game before deleting darner.exe."); return; }
        if (!Installed) { await App.Dialogs.Message("Darner", "There is no darner.exe to delete yet. Install the runner first."); return; }
        if (!await App.Dialogs.Confirm("Darner", $"Delete {Exe}?", "Delete")) return;
        try
        {
            File.Delete(Exe);
            Core.Config.NvidiaTag = "";
            Core.SaveConfig();
        }
        catch (Exception ex) { await App.Dialogs.Message("Darner", "Could not delete darner.exe: " + ex.Message); }
        UpdateState();
    }

    [RelayCommand]
    private async Task OpenFolder()
    {
        if (Installed) await App.OpenAsync(Core.Config.NvidiaFolder);
    }

    [RelayCommand]
    private async Task LaunchOrStop()
    {
        if (RunningHere)
        {
            await App.StopGameAsync(Log);
            return;
        }
        if (!Installed || Profile is not { } p) { Log.Write("Click 'Install last' first."); return; }
        Dictionary<string, string>? extra = null;
        if (Preload)
        {
            Preload = false;
            extra = new Dictionary<string, string> { ["VICTORY_PRELOAD"] = "1" };
            Log.Write("Preloading shaders first (VICTORY_PRELOAD=1): this can take a while.");
        }
        var request = Core.PlainRequest(p, Exe, p.Id, extra, Path.Combine(AmericasLauncher.Services.Paths.Root, "logs", "darner.log"));
        await App.StartGameAsync(OwnerName, Log, p.Id, request, onEnded: LoadSettings);   // the first run creates the settings file
    }

    // ------------------------------------------------------------- settings file

    [RelayCommand]
    private void LoadSettings()
    {
        var path = Prefix.DarnerSettingsFile;
        SettingsPath = path;
        var file = DarnerSettingsFile.Read(path);
        var values = DarnerSettingsFile.Values(file);
        foreach (var row in Groups.SelectMany(g => g.Rows))
            row.Set(values.TryGetValue(row.Key, out var v) ? v : row.Def.Default);
        SettingsNote = File.Exists(path)
            ? "These are the settings the game's F1 menu saves. They are applied at every start."
            : "No settings file yet: the game's defaults are shown. Saving creates the file.";
    }

    [RelayCommand]
    private void SaveSettings()
    {
        try
        {
            var values = Groups.SelectMany(g => g.Rows).ToDictionary(r => r.Key, r => r.Value);
            DarnerSettingsFile.Save(Prefix.DarnerSettingsFile, values);
            SettingsNote = $"Saved to {Prefix.DarnerSettingsFile}.";
        }
        catch (Exception ex)
        {
            SettingsNote = "Could not save: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task Keybinds()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Avalonia.Thickness(0, 0, 0, 8) };
        var row = 0;
        foreach (var (action, keys) in DarnerSettingsFile.DefaultKeybinds)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var a = new TextBlock { Text = action, Margin = new Avalonia.Thickness(0, 3) };
            var k = new TextBlock { Text = keys, Margin = new Avalonia.Thickness(12, 3, 0, 3), FontWeight = Avalonia.Media.FontWeight.SemiBold };
            Grid.SetRow(a, row); Grid.SetRow(k, row); Grid.SetColumn(k, 1);
            grid.Children.Add(a); grid.Children.Add(k);
            row++;
        }
        var note = new TextBlock
        {
            Text = "These are the default mouse and keyboard keys. The game's F1 > KEY BINDINGS changes them; " +
                   $"they are saved in bindings.ini in {Prefix.DarnerHome}.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 12),
        };
        var panel = new StackPanel { Children = { note, grid } };
        await App.Dialogs.Show("Keybinds", new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
    }
}
