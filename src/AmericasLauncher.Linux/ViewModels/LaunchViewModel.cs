// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using System.ComponentModel;
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>A runner card on the Launch page.</summary>
public sealed partial class RunnerCardViewModel : ObservableObject
{
    private static readonly IBrush Green = SolidColorBrush.Parse("#22C55E");
    private static readonly IBrush Yellow = SolidColorBrush.Parse("#EAB308");
    private static readonly IBrush Red = SolidColorBrush.Parse("#EF4444");
    private static readonly IBrush Gray = SolidColorBrush.Parse("#475569");

    public RunnerCardViewModel(RunnerProfile profile, LinuxRunnerInfo info)
    {
        Profile = profile;
        Info = info;
        profile.PropertyChanged += OnProfileChanged;
    }

    public RunnerProfile Profile { get; }
    public LinuxRunnerInfo Info { get; }
    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string Notes => string.IsNullOrWhiteSpace(Profile.Notes) ? "" : Profile.Notes!;

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private IBrush _statusBrush = Gray;

    public void SetState(string status, RunnerHealthState health)
    {
        Status = status;
        StatusBrush = health switch
        {
            RunnerHealthState.UpToDate => Green,
            RunnerHealthState.UpdateAvailable => Yellow,
            RunnerHealthState.Broken => Red,
            _ => Gray
        };
    }

    private void OnProfileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunnerProfile.Name)) OnPropertyChanged(nameof(Name));
    }
}

/// <summary>
/// The Launch page: pick a runner, choose GPU and console, get its source, build it, start it with the game, and
/// read its log (with an input line to the game).
/// </summary>
public sealed partial class LaunchViewModel : PageViewModel
{
    private const string LaunchNotice =
        "Before the game starts:\n\n" +
        "• The game collects its pipeline cache while you play. By the second or third time you play, the pipelines are built.\n\n" +
        "• The Xbox Series S / X option does not work with some runners. If you get a black screen or a crash, try the other " +
        "Xbox Series version.\n\n" +
        "• Using each runner's recommended settings is advised. You can see them in Settings.\n\n" +
        "• Under Proton, the first start of a new prefix takes a while (Wine sets it up).";

    private CancellationTokenSource? _opCts;

    public LaunchViewModel(AppServices app) : base(app, "Launch", Icons.Play)
    {
        App.Game.PropertyChanged += (_, _) => Refresh();
        App.SettingsChanged += Reload;
        Reload();
    }

    public ObservableCollection<RunnerCardViewModel> Cards { get; } = new();

    public LogViewModel Log { get; } = new(showInput: true);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(IsLeila), nameof(IsBuildable), nameof(IsCustom))]
    private RunnerCardViewModel? _selected;

    [ObservableProperty] private string _gpuText = "GPU: Off";
    [ObservableProperty] private bool _canGpu;
    [ObservableProperty] private string _consoleText = "Console: OFF";
    [ObservableProperty] private bool _canConsole;
    [ObservableProperty] private string _versionText = "";
    [ObservableProperty] private string _detailsText = "";
    [ObservableProperty] private string _recommendedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWork), nameof(CanLaunch))]
    private bool _busy;

    [ObservableProperty] private string _busyText = "";

    public bool HasSelection => Selected != null;
    public bool IsLeila => Selected != null && LauncherCore.IsLeila(Selected.Profile);
    public bool IsBuildable => Selected is { Info.Prebuilt: false };
    public bool IsCustom => Selected != null && RunnerCatalog.IsCustom(Selected.Id);
    public bool ReviewBeforeBuild => Core.Config.ReviewBeforeBuild;
    public bool RunningHere => App.Game.IsRunning && App.Game.Owner == Title;
    public bool CanWork => !Busy && !RunningHere;
    public bool CanLaunch => !Busy && (RunningHere || !App.Game.Busy);
    public string LaunchText => RunningHere ? "Stop Game" : App.Game.Busy && App.Game.Owner == Title ? "Starting..." : "Launch";

    private void Refresh()
    {
        OnPropertyChanged(nameof(RunningHere));
        OnPropertyChanged(nameof(CanWork));
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(LaunchText));
        OnPropertyChanged(nameof(ReviewBeforeBuild));
    }

    /// <summary>Builds the cards again (start-up, and after Custom Runner or override changes).</summary>
    public void Reload()
    {
        var keep = Selected?.Id ?? Core.Config.SelectedRunnerId;
        Cards.Clear();
        foreach (var p in Core.Catalog.Profiles)
        {
            if (p.Id.Equals(RunnerCatalog.DarnerId, StringComparison.OrdinalIgnoreCase)) continue;   // its own page
            Cards.Add(new RunnerCardViewModel(p, Core.Catalog.InfoFor(p)));
        }
        Selected = Cards.FirstOrDefault(c => c.Id.Equals(keep, StringComparison.OrdinalIgnoreCase)) ?? Cards.FirstOrDefault();
        foreach (var card in Cards) UpdateCardState(card);
        Refresh();
    }

    partial void OnSelectedChanged(RunnerCardViewModel? value)
    {
        if (value == null) return;
        if (Core.Config.SelectedRunnerId != value.Id)
        {
            Core.Config.SelectedRunnerId = value.Id;
            Core.SaveConfig();
        }
        UpdateChoices();
        UpdateDetails();
        _ = RefreshVersionAsync();
    }

    private string LeilaExe => string.IsNullOrWhiteSpace(Core.Config.LeilaFolder)
        ? "" : Path.Combine(Core.Config.LeilaFolder, ReleaseDownloads.LeilaExeName);

    private bool Installed(RunnerProfile p) =>
        LauncherCore.IsLeila(p) ? LeilaExe != "" && File.Exists(LeilaExe) : Core.Runners.IsInstalled(p);

    private void UpdateCardState(RunnerCardViewModel card)
    {
        var p = card.Profile;
        if (LauncherCore.IsLeila(p))
        {
            var installed = Installed(p);
            card.SetState(installed ? $"Downloaded{(Core.Config.LeilaTag.Length > 0 ? " " + Core.Config.LeilaTag : "")}" : "Not downloaded",
                installed ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled);
            return;
        }
        if (card.Info.RecipeMissing) { card.SetState("No Linux build recipe", RunnerHealthState.Broken); return; }
        if (string.IsNullOrWhiteSpace(p.GitUrl)) { card.SetState("No repository set", RunnerHealthState.NotInstalled); return; }
        card.SetState(Core.Runners.IsInstalled(p) ? "Built" : LinuxRunnerService.HasSource(p) ? "Source only" : "Not installed",
            Core.Runners.IsInstalled(p) ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled);
    }

    private void UpdateChoices()
    {
        if (Selected is not { } card) return;
        var p = card.Profile;
        CanGpu = !Core.HasNoGpuChoice(p);
        GpuText = !CanGpu ? "GPU: N/A" : Core.GpuFor(p) switch { "nvidia" => "GPU: Nvidia", "amd" => "GPU: AMD", _ => "GPU: Off" };
        CanConsole = Core.SupportsConsole(p);
        ConsoleText = !CanConsole ? "Console: N/A" : Core.ConsoleFor(p) switch { "s" => "Xbox Series S", "x" => "Xbox Series X", _ => "Console: OFF" };

        var gpu = Core.GpuFor(p);
        var preset = CanGpu && gpu != "off" && Core.Config.UseRecommended ? p.PresetFor(gpu) : null;
        RecommendedText = !CanGpu ? "" :
            !Core.Config.UseRecommended ? "Recommended settings are off (Settings)." :
            gpu == "off" ? "GPU is Off: no recommended settings are applied. Pick AMD or Nvidia to use them." :
            preset == null ? "This runner has no recommended settings for this card." :
            $"Recommended ({(gpu == "nvidia" ? "Nvidia" : "AMD")}): " +
            string.Join(", ", preset.Env.Select(e => $"{e.Name}={e.Value}")) +
            (string.IsNullOrWhiteSpace(preset.Args) ? "" : $"  args: {preset.Args}");
    }

    private void UpdateDetails()
    {
        if (Selected is not { } card) { DetailsText = ""; return; }
        var p = card.Profile;
        if (LauncherCore.IsLeila(p))
        {
            DetailsText = $"Prebuilt: leila.exe from github.com/{ReleaseDownloads.LeilaRepo}, started with no arguments under Proton.\n" +
                          (LeilaExe.Length > 0 ? $"Folder: {Core.Config.LeilaFolder}" : "Not downloaded yet: use Install last.");
            return;
        }
        var lines = new List<string>
        {
            $"Repository: {(string.IsNullOrWhiteSpace(p.GitUrl) ? "(none)" : p.GitUrl)}",
            $"Target: {card.Info.Target}   Style: {card.Info.Style}",
            $"Source: {LinuxRunnerService.SourceDir(p)}",
            $"Exe: {p.Exe}",
            $"Proton: {Core.Linux.ProtonFor(p.Id)}   Prefix: {Core.Linux.PrefixFor(p.Id)}",
        };
        if (card.Info.RecipeMissing)
            lines.Add("No Linux build recipe for: " + string.Join("; ", card.Info.Untranslated) +
                      $". Add \"buildCommands\" to {RunnerCatalog.UserOverridePath}.");
        else
            lines.Add("Build: " + string.Join("  &&  ", p.BuildCommands));
        DetailsText = string.Join("\n", lines);
    }

    private async Task RefreshVersionAsync()
    {
        if (Selected is not { } card) return;
        var p = card.Profile;
        if (LauncherCore.IsLeila(p))
        {
            VersionText = Installed(p) ? $"Leila {Core.Config.LeilaTag}".Trim() : "Leila is not downloaded.";
            return;
        }
        var source = await Core.Runners.GetSourceVersionAsync(p);
        var built = Core.Config.InstalledVersions.TryGetValue(p.Id, out var b) && Core.Runners.IsInstalled(p) ? b : "";
        if (!ReferenceEquals(card, Selected)) return;
        VersionText = source.Length == 0 ? "No source yet."
            : built.Length == 0 ? $"Source {source}, not built yet."
            : built == source ? $"Built from {source}."
            : $"Source {source}, built from {built}: build again to use the new source.";
    }

    // ------------------------------------------------------------- GPU and console

    [RelayCommand]
    private void CycleGpu()
    {
        if (Selected is not { } card || !CanGpu) return;
        Core.SetGpu(card.Profile, LauncherCore.NextGpu(Core.GpuFor(card.Profile)));
        Core.SaveConfig();
        UpdateChoices();
    }

    [RelayCommand]
    private void CycleConsole()
    {
        if (Selected is not { } card || !CanConsole) return;
        Core.SetConsole(card.Profile, LauncherCore.NextConsole(Core.ConsoleFor(card.Profile)));
        Core.SaveConfig();
        UpdateChoices();
    }

    // ------------------------------------------------------------- source and build

    private async Task RunOpAsync(string what, Func<CancellationToken, Task> op)
    {
        if (Busy) return;
        Busy = true;
        BusyText = what;
        _opCts = new CancellationTokenSource();
        try { await op(_opCts.Token); }
        catch (OperationCanceledException) { Log.Write("Cancelled."); }
        catch (Exception ex) { Log.Write("[!!] " + ex.Message); }
        finally
        {
            _opCts.Dispose();
            _opCts = null;
            Busy = false;
            BusyText = "";
            foreach (var c in Cards) UpdateCardState(c);
            UpdateDetails();
            await RefreshVersionAsync();
        }
    }

    [RelayCommand]
    private void CancelOperation() => _opCts?.Cancel();

    [RelayCommand]
    private Task UpdateSource() => Selected is { } card
        ? RunOpAsync("Updating source...", ct => Core.Runners.UpdateSourceAsync(card.Profile, Log.Write, reviewStep: true, ct))
        : Task.CompletedTask;

    [RelayCommand]
    private Task Build() => Selected is { } card ? RunOpAsync("Building...", ct => BuildAsync(card.Profile, ct)) : Task.CompletedTask;

    [RelayCommand]
    private Task InstallUpdate() => Selected is { } card
        ? RunOpAsync("Installing...", async ct =>
        {
            if (await Core.Runners.UpdateSourceAsync(card.Profile, Log.Write, reviewStep: false, ct))
                await BuildAsync(card.Profile, ct);
        })
        : Task.CompletedTask;

    /// <summary>Update (git) and build one runner; used by Quick Play too. True when the exe is ready.</summary>
    public async Task<bool> InstallAndBuildAsync(RunnerProfile p)
    {
        var ok = false;
        await RunOpAsync("Installing...", async ct =>
        {
            ok = await Core.Runners.UpdateSourceAsync(p, Log.Write, reviewStep: false, ct) && await BuildAsync(p, ct);
        });
        return ok;
    }

    private async Task<bool> BuildAsync(RunnerProfile p, CancellationToken ct)
    {
        if (!await EnsureXwinLicenseAsync(p)) return false;
        var ok = await Core.Runners.BuildAsync(p, Core.Catalog.InfoFor(p), Core.Config, Core.Linux, Log.Write, ct);
        if (ok) Core.SaveConfig();
        return ok;
    }

    private async Task<bool> EnsureXwinLicenseAsync(RunnerProfile p)
    {
        if (Core.Linux.XwinLicenseAccepted || !p.BuildCommands.Any(c => c.Contains("cargo xwin", StringComparison.Ordinal)))
            return true;
        var ok = await App.Dialogs.Confirm("Microsoft licence",
            "To build Windows programs on Linux, cargo-xwin downloads Microsoft's C runtime and Windows SDK libraries " +
            "(about 1 GB, kept in ~/.cache/cargo-xwin). They come under Microsoft's licence:\n\n" +
            "https://go.microsoft.com/fwlink/?LinkId=2086102\n\nDo you accept it?", "Accept", "Cancel");
        if (!ok) return false;
        Core.Linux.XwinLicenseAccepted = true;
        Core.SaveLinux();
        return true;
    }

    [RelayCommand]
    private Task CheckUpdates() => RunOpAsync("Checking...", async ct =>
    {
        Log.Write("Checking the runners' repositories...");
        foreach (var card in Cards.ToList())
        {
            var p = card.Profile;
            if (card.Info.Prebuilt || card.Info.RecipeMissing || string.IsNullOrWhiteSpace(p.GitUrl)) continue;
            var health = await Core.Runners.CheckHealthAsync(p, ct);
            card.SetState(health switch
            {
                RunnerHealthState.UpdateAvailable => "Update available",
                RunnerHealthState.Broken => "Repository unreachable",
                RunnerHealthState.UpToDate => "Up to date",
                _ => "Not installed"
            }, health);
            Log.Write($"  {p.Name}: {card.Status}");
        }
    });

    [RelayCommand]
    private async Task OpenSource()
    {
        if (Selected is { } card) await App.OpenAsync(LauncherCore.IsLeila(card.Profile) ? Core.Config.LeilaFolder : LinuxRunnerService.SourceDir(card.Profile));
    }

    [RelayCommand]
    private async Task OpenRepository()
    {
        if (Selected is { } card && card.Profile.GitUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            await App.OpenAsync(card.Profile.GitUrl.EndsWith(".git", StringComparison.Ordinal) ? card.Profile.GitUrl[..^4] : card.Profile.GitUrl);
    }

    [RelayCommand]
    private async Task RenameCustom()
    {
        if (Selected is not { } card || !RunnerCatalog.IsCustom(card.Id)) return;
        var name = await App.Dialogs.Prompt("Rename", "Name of this Custom Runner:", card.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        Core.Config.CustomRunnerNames[card.Id] = name.Trim();
        card.Profile.Name = name.Trim();
        Core.SaveConfig();
    }

    // ------------------------------------------------------------- Leila

    [RelayCommand]
    private Task LeilaInstallLast() => RunOpAsync("Downloading Leila...", ct => InstallLeilaAsync(null, ct));

    [RelayCommand]
    private async Task LeilaInstallOld()
    {
        List<Release> releases;
        try { releases = (await ReleaseDownloads.GitHubReleasesAsync(ReleaseDownloads.LeilaRepo)).Where(r => r.Asset(ReleaseDownloads.LeilaExeName) != null).ToList(); }
        catch (Exception ex) { await App.Dialogs.Message("Install old", "Could not load the Leila releases: " + ex.Message); return; }
        if (releases.Count == 0) { await App.Dialogs.Message("Install old", "No releases with a leila.exe were found."); return; }
        var i = await App.Dialogs.Choose("Install an older version", "Choose a release of leila.exe to download:",
            releases.Select(r => r.Tag == Core.Config.LeilaTag ? $"{r.Name}  (installed)" : r.Name).ToList());
        if (i < 0) return;
        await RunOpAsync("Downloading Leila...", ct => InstallLeilaAsync(releases[i], ct));
    }

    private async Task InstallLeilaAsync(Release? release, CancellationToken ct)
    {
        release ??= (await ReleaseDownloads.GitHubReleasesAsync(ReleaseDownloads.LeilaRepo, 30, ct))
            .FirstOrDefault(r => r.Asset(ReleaseDownloads.LeilaExeName) != null)
            ?? throw new InvalidOperationException("No Leila release has a leila.exe.");
        var folder = await App.Dialogs.PickFolder("Choose a folder for leila.exe",
            Directory.Exists(Core.Config.LeilaFolder) ? Core.Config.LeilaFolder : Core.Home);
        if (string.IsNullOrWhiteSpace(folder)) return;

        var asset = release.Asset(ReleaseDownloads.LeilaExeName)!;
        var expected = ReleaseDownloads.LeilaSha256.TryGetValue(release.Tag, out var known) ? known : asset.Sha256;
        Log.Write($"Downloading leila.exe {release.Tag} ...");
        var hash = await ReleaseDownloads.DownloadAsync(asset.Url, Path.Combine(folder, ReleaseDownloads.LeilaExeName),
            s => Dispatcher.UIThread.Post(() => BusyText = "Downloading Leila... " + s), expected, ct);
        Log.Write(expected == null ? $"[ok] leila.exe {release.Tag} downloaded (SHA-256 {hash}, not checked: no known hash)."
            : $"[ok] leila.exe {release.Tag} downloaded and its SHA-256 checked.");
        Core.Config.LeilaFolder = folder;
        Core.Config.LeilaTag = release.Tag;
        Core.SaveConfig();
    }

    // ------------------------------------------------------------- launch

    [RelayCommand]
    private async Task LaunchOrStop()
    {
        if (RunningHere)
        {
            await App.StopGameAsync(Log);
            return;
        }
        if (Selected is { } card) await LaunchAsync(card.Profile);
    }

    /// <summary>Starts a runner with the game (Quick Play uses this too).</summary>
    public async Task LaunchAsync(RunnerProfile p, bool askFirst = true)
    {
        if (App.Game.Busy)
        {
            Log.Write($"[!!] {App.Game.Owner} is running a game. Stop it first.");
            return;
        }
        LaunchRequest request;
        if (LauncherCore.IsLeila(p))
        {
            if (!Installed(p)) { Log.Write("Click 'Install last' first."); return; }
            request = Core.PlainRequest(p, LeilaExe, p.Id);
        }
        else
        {
            if (!Core.Runners.IsInstalled(p))
            {
                Log.Write(Core.Config.ReviewBeforeBuild ? "Click 'Update Source', then 'Build' first." : "Click 'Install / Update' first.");
                return;
            }
            if (Core.GamePathProblem() is { } problem) { Log.Write(problem); return; }
            if (askFirst && !await App.Dialogs.Confirm("Before you launch", LaunchNotice)) return;
            if (Core.Catalog.InfoFor(p).Style == "xcl")
                await ReleaseDownloads.EnsureDxcAsync(Path.GetDirectoryName(LinuxRunnerService.ExePath(p))!, Log.Write);
            request = Core.RunnerRequest(p);
        }
        await App.StartGameAsync(Title, Log, p.Id, request);
    }
}
