// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>A launcher.ini choice row.</summary>
public sealed partial class IniChoiceViewModel(string key, string label, string def, IReadOnlyList<SettingChoice> choices) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Default { get; } = def;
    public IReadOnlyList<SettingChoice> Choices { get; } = choices;
    [ObservableProperty] private SettingChoice? _selected;
}

/// <summary>A launcher.ini text row.</summary>
public sealed partial class IniTextViewModel(string key, string label, string def) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Default { get; } = def;
    [ObservableProperty] private string _text = "";
}

/// <summary>
/// FoxHound (github.com/readmet3xt-lab/foxhound): its release zip is unpacked into the launcher's folder and
/// Foxhound.exe is started under Proton. Its launcher.ini (in the prefix) is edited here with Linux paths.
/// </summary>
public sealed partial class FoxHoundViewModel : PageViewModel
{
    private const string OwnerName = "FoxHound";

    public FoxHoundViewModel(AppServices app) : base(app, OwnerName, Icons.Fox)
    {
        Choices = FoxHoundIni.Choices
            .Select(c => new IniChoiceViewModel(c.Key, c.Label, c.Default, c.Values.Select(v => new SettingChoice(v.Value, v.Label)).ToList()))
            .ToList();
        Texts = FoxHoundIni.Texts.Select(t => new IniTextViewModel(t.Key, t.Label, t.Default)).ToList();
        App.Game.PropertyChanged += (_, _) => Refresh();
        UpdateState();
    }

    public static string Root => Path.Combine(Paths.Root, "foxhound");
    public static string Exe => Path.Combine(Root, ReleaseDownloads.FoxHoundExeName);
    public bool Installed => File.Exists(Exe);

    public LogViewModel Log { get; } = new(showInput: false);
    public IReadOnlyList<IniChoiceViewModel> Choices { get; }
    public IReadOnlyList<IniTextViewModel> Texts { get; }

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _gameExe = "";
    [ObservableProperty] private string _streamlineDir = "";
    [ObservableProperty] private string _iniNote = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWork), nameof(CanLaunch))]
    private bool _busy;

    public bool RunningHere => App.Game.IsRunning && App.Game.Owner == OwnerName;
    public bool CanWork => !Busy && !RunningHere;
    public bool CanLaunch => !Busy && (RunningHere || (!App.Game.Busy && Installed));
    public string LaunchText => RunningHere ? "Stop" : "Open FoxHound";
    private PrefixLayout Prefix => Core.PrefixFor("foxhound");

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
            ? $"Installed{(Core.Config.FoxHoundTag.Length > 0 ? $" (release {Core.Config.FoxHoundTag})" : "")} in {Root}."
            : "Not installed yet. Click Install.";
        OnPropertyChanged(nameof(Installed));
        Refresh();
    }

    public override Task OnShownAsync()
    {
        UpdateState();
        LoadIni();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task Install()
    {
        if (!CanWork) return;
        Busy = true;
        Status = "Downloading FoxHound...";
        try
        {
            Core.Config.FoxHoundTag = await ReleaseDownloads.InstallFoxHoundAsync(Root, Log.Write);
            Core.SaveConfig();
            if (!Installed) Log.Write($"[!!] {ReleaseDownloads.FoxHoundExeName} was not found in the zip.");
            UpdateState();
        }
        catch (Exception ex)
        {
            Status = "Install failed: " + ex.Message;
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task Check()
    {
        Busy = true;
        try
        {
            var tag = (await ReleaseDownloads.GitHubReleasesAsync(ReleaseDownloads.FoxHoundRepo, 10))
                .FirstOrDefault(r => r.Asset(ReleaseDownloads.FoxHoundAsset) != null)?.Tag ?? "";
            Status = tag.Length == 0 ? "No release with a Windows zip was found."
                : string.Equals(tag, Core.Config.FoxHoundTag, StringComparison.OrdinalIgnoreCase) && Installed ? $"Up to date (release {tag})."
                : string.IsNullOrEmpty(Core.Config.FoxHoundTag) ? $"Latest release: {tag}. Click Install to download it."
                : $"A new release is available ({Core.Config.FoxHoundTag} -> {tag}). Click Install to update.";
        }
        catch { Status = "Could not check (offline?)."; }
        finally { Busy = false; }
    }

    [RelayCommand]
    private Task Releases() => App.OpenAsync($"https://github.com/{ReleaseDownloads.FoxHoundRepo}/releases");

    [RelayCommand]
    private async Task LaunchOrStop()
    {
        if (RunningHere)
        {
            await App.StopGameAsync(Log);
            return;
        }
        if (!Installed) return;
        var profile = new RunnerProfile { Id = "foxhound", Name = "FoxHound" };
        var request = new LaunchRequest
        {
            Profile = profile,
            Info = new LinuxRunnerInfo { Prebuilt = true, Style = "none" },
            Exe = Exe,
            WorkingDirectory = Root,
            Options = Core.Options.Get("foxhound"),
            RunnerRules = false,
            ArgsTemplate = "",
            LogFile = Path.Combine(Paths.Root, "logs", "foxhound.log"),
        };
        await App.StartGameAsync(OwnerName, Log, "foxhound", request);
    }

    // ------------------------------------------------------------- launcher.ini

    [RelayCommand]
    private void LoadIni()
    {
        var path = Prefix.FoxHoundIni;
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        foreach (var c in Choices)
        {
            var v = FoxHoundIni.Get(lines, c.Key) ?? c.Default;
            c.Selected = c.Choices.FirstOrDefault(x => x.Value == v) ?? c.Choices.FirstOrDefault(x => x.Value == c.Default);
        }
        foreach (var t in Texts) t.Text = FoxHoundIni.Get(lines, t.Key) ?? t.Default;
        GameExe = FoxHoundIni.Get(lines, "game_exe", Prefix.Dir) ?? Core.Config.GameExe;
        StreamlineDir = FoxHoundIni.Get(lines, "streamline_dir", Prefix.Dir) ?? "";
        IniNote = File.Exists(path) ? $"launcher.ini: {path}" : "No launcher.ini yet: FoxHound's defaults are shown. Saving creates it.";
    }

    [RelayCommand]
    private void SaveIni()
    {
        try
        {
            var path = Prefix.FoxHoundIni;
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            foreach (var c in Choices) FoxHoundIni.Set(lines, c.Key, c.Selected?.Value ?? c.Default);
            foreach (var t in Texts) FoxHoundIni.Set(lines, t.Key, t.Text.Trim());
            if (GameExe.Trim().Length > 0) FoxHoundIni.Set(lines, "game_exe", GameExe.Trim());
            if (StreamlineDir.Trim().Length > 0) FoxHoundIni.Set(lines, "streamline_dir", StreamlineDir.Trim());
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            FoxHoundIni.Write(path, lines);
            IniNote = $"Saved to {path}.";
        }
        catch (Exception ex) { IniNote = "Could not save: " + ex.Message; }
    }

    [RelayCommand]
    private async Task BrowseGameExe()
    {
        var file = await App.Dialogs.PickFile("Choose the game exe", GameExe.Length > 0 ? GameExe : Core.Config.GameFolder, "Windows programs", ["*.exe"]);
        if (!string.IsNullOrWhiteSpace(file)) GameExe = file;
    }

    [RelayCommand]
    private async Task BrowseStreamline()
    {
        var dir = await App.Dialogs.PickFolder("Choose the Streamline (DLSS) folder", StreamlineDir.Length > 0 ? StreamlineDir : Core.Home);
        if (!string.IsNullOrWhiteSpace(dir)) StreamlineDir = dir;
    }
}
