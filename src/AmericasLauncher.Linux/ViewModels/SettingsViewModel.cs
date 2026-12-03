// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AmericasLauncher.Linux.ViewModels;

/// <summary>A runner's Proton choice on the Proton tab.</summary>
public sealed partial class RunnerProtonRow(string id, string name, string spec) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] private string _spec = spec;
}

/// <summary>One Custom Runner slot (custom, custom2, custom3).</summary>
public sealed partial class CustomRunnerSlot : ObservableObject
{
    public string Id { get; init; } = "";
    public string Slot { get; init; } = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _gitUrl = "";
    [ObservableProperty] private string _style = "victory";
    [ObservableProperty] private string _package = "";
    [ObservableProperty] private string _exe = "";
    [ObservableProperty] private string _target = RustTargets.Msvc;
}

/// <summary>A folder on the Storage tab.</summary>
public sealed partial class StorageItem(string name, string path, bool runner, string? runnerId = null) : ObservableObject
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public bool IsRunner { get; } = runner;
    public string? RunnerId { get; } = runnerId;
    [ObservableProperty] private string _size = "";
    [ObservableProperty] private bool _exists;
}

/// <summary>A host tool on the System check tab.</summary>
public sealed class ToolRow(ToolStatus t)
{
    public string Mark => t.Found ? "OK" : t.Required ? "MISSING" : "optional";
    public string Name => t.Name;
    public string Detail => t.Found ? $"{t.Version}  ({t.Path})" : t.InstallHint;
    public string Purpose => t.Purpose;
    public bool Found => t.Found;
    public bool Required => t.Required;
}

/// <summary>Settings: game paths, Proton, Launch Options, Custom Runners, build folders and storage, system check.</summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    public static readonly string[] Backends = ["umu-run (Steam Linux Runtime)", "Proton script (no umu)"];
    public static readonly string[] Styles = ["victory", "xcl"];
    public static readonly string[] Targets = [RustTargets.Msvc, RustTargets.Gnu];

    private readonly DispatcherTimer _optionsSave;
    private bool _loadingOptions;

    public SettingsViewModel(AppServices app) : base(app, "Settings", Icons.Settings)
    {
        _optionsSave = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => SaveOptionsNow());
        LoadAll();
    }

    private void LoadAll()
    {
        GameFolder = Core.Config.GameFolder;
        GameExe = Core.Config.GameExe;
        BackendIndex = Core.Linux.Backend == ProtonBackend.Umu ? 0 : 1;
        DefaultProton = Core.Linux.DefaultProton;
        PrefixDir = Core.Linux.PrefixDir;
        PerRunnerPrefix = Core.Linux.PerRunnerPrefix;
        GameId = Core.Linux.GameId;
        ProtonEnvText = string.Join(Environment.NewLine, Core.Linux.ProtonEnv.Select(e => $"{e.Key}={e.Value}"));
        UseRecommended = Core.Config.UseRecommended;
        ReviewBeforeBuild = Core.Config.ReviewBeforeBuild;
        XwinAccepted = Core.Linux.XwinLicenseAccepted;
        RunnersDir = Core.Config.CustomRunnersDir;
        CacheDir = Core.Config.CustomCacheDir;
        LoadRunnerLists();
        LoadCustomSlots();
    }

    public override async Task OnShownAsync()
    {
        UpdateProtonBuilds();
        if (Tools.Count == 0) await CheckSystem();
    }

    // ================================================================ Game

    [ObservableProperty] private string _gameFolder = "";
    [ObservableProperty] private string _gameExe = "";
    [ObservableProperty] private string _gameProblem = "";

    partial void OnGameFolderChanged(string value) => GameProblem = "";

    [RelayCommand]
    private async Task BrowseGameFolder()
    {
        var dir = await App.Dialogs.PickFolder("Choose the game folder", GameFolder.Length > 0 ? GameFolder : Core.Home);
        if (string.IsNullOrWhiteSpace(dir)) return;
        GameFolder = dir;
        SaveGame();
    }

    [RelayCommand]
    private async Task BrowseGameExe()
    {
        var file = await App.Dialogs.PickFile("Choose the game exe", GameFolder.Length > 0 ? GameFolder : Core.Home, "Windows programs", ["*.exe"]);
        if (string.IsNullOrWhiteSpace(file)) return;
        GameExe = file;
        if (GameFolder.Length == 0) GameFolder = Path.GetDirectoryName(file) ?? "";
        SaveGame();
    }

    [RelayCommand]
    private void SaveGame()
    {
        Core.Config.GameFolder = GameFolder.Trim();
        Core.Config.GameExe = GameExe.Trim();
        Core.SaveConfig();
        GameProblem = Core.GamePathProblem() ?? "Saved.";
        App.NotifySettingsChanged();
    }

    // ================================================================ Proton

    [ObservableProperty] private int _backendIndex;
    [ObservableProperty] private string _defaultProton = "";
    [ObservableProperty] private string _prefixDir = "";
    [ObservableProperty] private bool _perRunnerPrefix;
    [ObservableProperty] private string _gameId = "";
    [ObservableProperty] private string _protonEnvText = "";
    [ObservableProperty] private string _protonNote = "";
    [ObservableProperty] private string _protonBuildsText = "";

    public ObservableCollection<RunnerProtonRow> RunnerProton { get; } = new();

    public LogViewModel PrefixLog { get; } = new();

    private void UpdateProtonBuilds()
    {
        ProtonBuildsText = Core.ProtonBuilds.Count == 0
            ? "No Proton builds found in Steam's folders. With umu-run, \"GE-Proton\" makes umu download the newest GE-Proton."
            : string.Join(Environment.NewLine, Core.ProtonBuilds.Select(b => $"{b.Name,-28} {b.Source,-22} {b.Dir}"));
    }

    [RelayCommand]
    private void RescanProton()
    {
        Core.RediscoverProton();
        UpdateProtonBuilds();
    }

    private async Task<string?> ChooseProtonAsync(string current)
    {
        var names = new List<string> { LinuxConfig.DefaultUmuProton + "  (umu downloads the newest)" };
        names.AddRange(Core.ProtonBuilds.Select(b => $"{b.Name}  ({b.Source})"));
        names.Add("Another folder...");
        var i = await App.Dialogs.Choose("Proton", $"Now: {(current.Length == 0 ? "(default)" : current)}", names);
        if (i < 0) return null;
        if (i == 0) return LinuxConfig.DefaultUmuProton;
        if (i == names.Count - 1)
        {
            var dir = await App.Dialogs.PickFolder("Choose a Proton folder (it has a 'proton' script)", Core.Home);
            if (dir == null) return null;
            if (ProtonService.FromDir(dir) == null)
            {
                await App.Dialogs.Message("Proton", $"{dir} is not a Proton build (no 'proton' script and files/bin/wine).");
                return null;
            }
            return dir;
        }
        return Core.ProtonBuilds[i - 1].Name;
    }

    [RelayCommand]
    private async Task ChooseDefaultProton()
    {
        if (await ChooseProtonAsync(DefaultProton) is { } spec) DefaultProton = spec;
    }

    [RelayCommand]
    private async Task ChooseRunnerProton(RunnerProtonRow row)
    {
        if (await ChooseProtonAsync(row.Spec) is { } spec) row.Spec = spec == DefaultProton ? "" : spec;
    }

    [RelayCommand]
    private async Task BrowsePrefix()
    {
        var dir = await App.Dialogs.PickFolder("Choose a folder for the Wine prefix", PrefixDir.Length > 0 ? PrefixDir : Paths.Root);
        if (!string.IsNullOrWhiteSpace(dir)) PrefixDir = dir;
    }

    [RelayCommand]
    private void SaveProton()
    {
        var env = LaunchOptionsService.ParseEnv(ProtonEnvText, out var errors);
        if (errors.Count > 0)
        {
            ProtonNote = "Not saved: " + string.Join(" ", errors);
            return;
        }
        if (BackendIndex == 1 && ProtonService.Resolve(DefaultProton, Core.ProtonBuilds) == null)
        {
            ProtonNote = $"Not saved: the Proton script backend needs an installed Proton build; \"{DefaultProton}\" is not one.";
            return;
        }
        Core.Linux.Backend = BackendIndex == 0 ? ProtonBackend.Umu : ProtonBackend.ProtonScript;
        Core.Linux.DefaultProton = DefaultProton.Trim().Length == 0 ? LinuxConfig.DefaultUmuProton : DefaultProton.Trim();
        Core.Linux.PrefixDir = PrefixDir.Trim();
        Core.Linux.PerRunnerPrefix = PerRunnerPrefix;
        Core.Linux.GameId = GameId.Trim().Length == 0 ? "umu-default" : GameId.Trim();
        Core.Linux.ProtonEnv = new Dictionary<string, string>(env, StringComparer.Ordinal);
        Core.Linux.RunnerProton.Clear();
        foreach (var row in RunnerProton.Where(r => r.Spec.Trim().Length > 0)) Core.Linux.RunnerProton[row.Id] = row.Spec.Trim();
        Core.SaveLinux();
        ProtonNote = "Saved.";
        App.NotifySettingsChanged();
    }

    private bool RunWine(string exe, params string[] args)
    {
        var plan = new LaunchPlan
        {
            Exe = exe,
            Args = args.ToList(),
            Env = new Dictionary<string, string?>(),
            WorkingDirectory = Core.Home,
            LogFile = Path.Combine(Paths.Root, "logs", "prefix.log"),
        };
        if (!App.Game.TryClaim("Settings"))
        {
            PrefixLog.Write($"[!!] {App.Game.Owner} is running a game. Stop it first.");
            return false;
        }
        try
        {
            RunningGame? game = null;
            game = Core.Launcher.Start(plan, Core.ContextFor("default"), PrefixLog.Write,
                () => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(App.Game.Current, game)) App.Game.Release(); }));
            App.Game.Current = game;
            return true;
        }
        catch (Exception ex)
        {
            PrefixLog.Write("[!!] " + ex.Message);
            App.Game.Release();
            return false;
        }
    }

    [RelayCommand]
    private void InitPrefix()
    {
        PrefixLog.Write("Setting up the Wine prefix (wineboot -u); the first time takes a minute or two...");
        RunWine("wineboot", "-u");
    }

    [RelayCommand]
    private void Winecfg() => RunWine("winecfg");

    [RelayCommand]
    private Task OpenPrefix()
    {
        var p = Core.PrefixFor("default");
        Directory.CreateDirectory(p.Dir);
        return App.OpenAsync(p.Dir);
    }

    // ================================================================ Launch Options

    [ObservableProperty] private bool _useRecommended;
    public ObservableCollection<RunnerProfile> OptionRunners { get; } = new();
    [ObservableProperty] private RunnerProfile? _optionsRunner;
    [ObservableProperty] private string _optionsEnvText = "";
    [ObservableProperty] private string _optionsArgs = "";
    [ObservableProperty] private string _optionsNote = "";
    [ObservableProperty] private string _recommendedText = "";

    partial void OnUseRecommendedChanged(bool value)
    {
        if (Core.Config.UseRecommended == value) return;
        Core.Config.UseRecommended = value;
        Core.SaveConfig();
        App.NotifySettingsChanged();
    }

    private void LoadRunnerLists()
    {
        var keepOptions = OptionsRunner?.Id;
        OptionRunners.Clear();
        foreach (var p in Core.Catalog.Profiles) OptionRunners.Add(p);
        OptionRunners.Add(new RunnerProfile { Id = "foxhound", Name = "FoxHound" });
        OptionsRunner = OptionRunners.FirstOrDefault(r => r.Id == keepOptions) ?? OptionRunners.FirstOrDefault();

        RunnerProton.Clear();
        foreach (var p in Core.Catalog.Profiles)
            RunnerProton.Add(new RunnerProtonRow(p.Id, p.Name, Core.Linux.RunnerProton.TryGetValue(p.Id, out var s) ? s : ""));
    }

    partial void OnOptionsRunnerChanged(RunnerProfile? value)
    {
        _loadingOptions = true;
        var o = value == null ? null : Core.Options.Get(value.Id);
        OptionsEnvText = o == null ? "" : string.Join(Environment.NewLine, o.Env.Select(e => $"{e.Key}={e.Value}"));
        OptionsArgs = o?.ExtraArgs ?? "";
        OptionsNote = Core.Options.TakeNotice() ?? "";
        RecommendedText = value == null || value.Recommended.Count == 0 ? "This runner has no recommended settings."
            : string.Join(Environment.NewLine + Environment.NewLine, value.Recommended.Select(kv =>
                $"{kv.Key.ToUpperInvariant()}: {kv.Value.Summary}" + Environment.NewLine +
                string.Join(Environment.NewLine, kv.Value.Env.Select(e => $"  {e.Name}={e.Value}  {e.Description}")) +
                (string.IsNullOrWhiteSpace(kv.Value.Args) ? "" : Environment.NewLine + "  arguments: " + kv.Value.Args)));
        _loadingOptions = false;
    }

    partial void OnOptionsEnvTextChanged(string value) => ScheduleOptionsSave();
    partial void OnOptionsArgsChanged(string value) => ScheduleOptionsSave();

    private void ScheduleOptionsSave()
    {
        if (_loadingOptions) return;
        _optionsSave.Stop();
        _optionsSave.Start();
    }

    /// <summary>Saves the Launch Options 400 ms after the last change (as the Windows editor).</summary>
    public void SaveOptionsNow()
    {
        _optionsSave.Stop();
        if (OptionsRunner is not { } p) return;
        var env = LaunchOptionsService.ParseEnv(OptionsEnvText, out var errors);
        if (errors.Count > 0)
        {
            OptionsNote = "Not saved yet: " + string.Join(" ", errors);
            return;
        }
        var options = new RunnerLaunchOptions { ExtraArgs = OptionsArgs.Trim() };
        foreach (var (k, v) in env) options.Env[k] = v;
        Core.Options.Set(p.Id, options);
        OptionsNote = Core.Options.Save() ?? $"Saved for {p.Name}. An empty value (NAME=) removes the variable.";
    }

    // ================================================================ Custom Runners

    public ObservableCollection<CustomRunnerSlot> CustomSlots { get; } = new();
    [ObservableProperty] private string _customNote = "";

    private void LoadCustomSlots()
    {
        CustomSlots.Clear();
        var urls = new[] { Core.Config.CustomRunnerGitUrl, Core.Config.CustomRunner2GitUrl, Core.Config.CustomRunner3GitUrl };
        for (var i = 0; i < RunnerCatalog.CustomIds.Length; i++)
        {
            var id = RunnerCatalog.CustomIds[i];
            var c = Core.Linux.Custom(id);
            CustomSlots.Add(new CustomRunnerSlot
            {
                Id = id,
                Slot = $"Custom Runner {i + 1}",
                Name = Core.Config.CustomRunnerNames.TryGetValue(id, out var n) ? n : "",
                GitUrl = urls[i],
                Style = c.Style == "xcl" ? "xcl" : "victory",
                Package = c.Package,
                Exe = c.Exe,
                Target = string.IsNullOrWhiteSpace(c.Target) ? RustTargets.Msvc : c.Target,
            });
        }
    }

    [RelayCommand]
    private void SaveCustomRunners()
    {
        foreach (var s in CustomSlots)
        {
            var url = s.GitUrl.Trim();
            if (url.Length > 0 && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("git@", StringComparison.Ordinal))
            {
                CustomNote = $"{s.Slot}: the repository URL should start with https://.";
                return;
            }
            switch (s.Id)
            {
                case "custom2": Core.Config.CustomRunner2GitUrl = url; break;
                case "custom3": Core.Config.CustomRunner3GitUrl = url; break;
                default: Core.Config.CustomRunnerGitUrl = url; break;
            }
            if (s.Name.Trim().Length > 0) Core.Config.CustomRunnerNames[s.Id] = s.Name.Trim();
            else Core.Config.CustomRunnerNames.Remove(s.Id);
            var c = Core.Linux.Custom(s.Id);
            c.Style = s.Style;
            c.Package = s.Package.Trim();
            c.Exe = s.Exe.Trim();
            c.Target = s.Target == RustTargets.Msvc ? "" : s.Target;
        }
        Core.SaveConfig();
        Core.SaveLinux();
        Core.ReloadCatalog();
        LoadRunnerLists();
        App.NotifySettingsChanged();
        CustomNote = "Saved. Build the runner again for a change of package, exe or target.";
    }

    // ================================================================ Build and storage

    [ObservableProperty] private bool _reviewBeforeBuild;
    [ObservableProperty] private bool _xwinAccepted;
    [ObservableProperty] private string _runnersDir = "";
    [ObservableProperty] private string _cacheDir = "";
    [ObservableProperty] private bool _coolStartPrefix;
    [ObservableProperty] private string _storageNote = "";
    public ObservableCollection<StorageItem> Storage { get; } = new();

    public string OverrideFile => RunnerCatalog.UserOverridePath;

    partial void OnReviewBeforeBuildChanged(bool value)
    {
        if (Core.Config.ReviewBeforeBuild == value) return;
        Core.Config.ReviewBeforeBuild = value;
        Core.SaveConfig();
        App.NotifySettingsChanged();
    }

    partial void OnXwinAcceptedChanged(bool value)
    {
        if (Core.Linux.XwinLicenseAccepted == value) return;
        Core.Linux.XwinLicenseAccepted = value;
        Core.SaveLinux();
    }

    [RelayCommand]
    private Task OpenXwinLicense() => App.OpenAsync("https://go.microsoft.com/fwlink/?LinkId=2086102");

    [RelayCommand]
    private async Task BrowseRunnersDir()
    {
        var dir = await App.Dialogs.PickFolder("Where runner sources are kept", RunnersDir.Length > 0 ? RunnersDir : Paths.Root);
        if (string.IsNullOrWhiteSpace(dir)) return;
        RunnersDir = dir;
        SaveFolders();
    }

    [RelayCommand]
    private async Task BrowseCacheDir()
    {
        var dir = await App.Dialogs.PickFolder("Pipeline / shader cache folder (VICTORY_CACHE_DIR)", CacheDir.Length > 0 ? CacheDir : Core.Home);
        if (string.IsNullOrWhiteSpace(dir)) return;
        CacheDir = dir;
        SaveFolders();
    }

    [RelayCommand]
    private void ResetFolders()
    {
        RunnersDir = "";
        CacheDir = "";
        SaveFolders();
    }

    private void SaveFolders()
    {
        Core.Config.CustomRunnersDir = RunnersDir.Trim();
        Core.Config.CustomCacheDir = CacheDir.Trim();
        Core.SaveConfig();
        App.NotifySettingsChanged();
        _ = RefreshStorage();
    }

    [RelayCommand]
    private async Task OpenOverrideFile()
    {
        if (!File.Exists(OverrideFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OverrideFile)!);
            await File.WriteAllTextAsync(OverrideFile,
                "// Your changes to the runner list (see Data/runners.linux.json in the launcher for the format).\n{ \"runners\": { } }\n");
        }
        await App.OpenAsync(OverrideFile);
    }

    private string PipelineCacheDir => CacheDir.Trim().Length > 0 ? CacheDir.Trim() : Path.Combine(Core.PrefixFor("default").VictoryHome, "cache");

    private static string XwinCache =>
        Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "cargo-xwin");

    [RelayCommand]
    private async Task RefreshStorage()
    {
        Storage.Clear();
        foreach (var p in Core.Catalog.Profiles.Where(p => !Core.Catalog.InfoFor(p).Prebuilt))
            Storage.Add(new StorageItem(p.Name, LinuxRunnerService.SourceDir(p), true, p.Id));
        Storage.Add(new StorageItem("Pipeline / shader cache", PipelineCacheDir, false));
        Storage.Add(new StorageItem("cargo-xwin (Microsoft CRT and SDK)", XwinCache, false));
        Storage.Add(new StorageItem("Downloads", Path.Combine(Paths.Root, "downloads"), false));
        Storage.Add(new StorageItem("Logs", Path.Combine(Paths.Root, "logs"), false));
        Storage.Add(new StorageItem("Wine prefixes", Path.Combine(Paths.Root, "prefixes"), false));
        var items = Storage.ToList();
        var sizes = await Task.Run(() => items.Select(i => (Directory.Exists(i.Path), LinuxRunnerService.GetDirectorySize(i.Path))).ToList());
        for (var i = 0; i < items.Count; i++)
        {
            items[i].Exists = sizes[i].Item1;
            items[i].Size = sizes[i].Item1 ? LinuxRunnerService.FormatBytes(sizes[i].Item2) : "Not there";
        }
    }

    [RelayCommand]
    private async Task DeleteStorage(StorageItem item)
    {
        if (App.Game.Busy) { await App.Dialogs.Message("Storage", "Stop the game first."); return; }
        if (!await App.Dialogs.Confirm("Delete", $"Delete {item.Name}?\n\n{item.Path}", "Delete")) return;
        try
        {
            await Task.Run(() => LinuxRunnerService.DeleteDirectorySafe(item.Path));
            if (item.RunnerId != null)
            {
                Core.Config.InstalledVersions.Remove(item.RunnerId);
                Core.SaveConfig();
                App.NotifySettingsChanged();
            }
        }
        catch (Exception ex) { await App.Dialogs.Message("Delete", $"Failed to delete {item.Name}: {ex.Message}"); }
        await RefreshStorage();
    }

    [RelayCommand]
    private async Task OpenStorage(StorageItem item) => await App.OpenAsync(item.Path);

    [RelayCommand]
    private async Task CoolStart()
    {
        if (App.Game.Busy) { await App.Dialogs.Message("Cool Start", "Stop the game first."); return; }
        var text = "Cool Start deletes all runner sources and builds, the pipeline / shader cache, downloads and logs, " +
                   "and resets the launcher's runner and cache folders." +
                   (CoolStartPrefix ? "\n\nThe Wine prefix is deleted too: saves, mods and settings of every runner in it are lost." :
                       "\n\nThe Wine prefix (saves, mods, game settings) is kept.") +
                   "\n\nAre you sure you want to start fresh?";
        if (!await App.Dialogs.Confirm("Cool Start (Clean Reset)", text, "Start fresh")) return;
        try
        {
            var dirs = new List<string>
            {
                Path.Combine(LinuxRunnerService.EffectiveRunnersRoot, "sources"),
                PipelineCacheDir,
                Path.Combine(Paths.Root, "downloads"),
                Path.Combine(Paths.Root, "logs"),
                Path.Combine(Paths.Root, "tmp"),
            };
            if (CoolStartPrefix) dirs.Add(Path.Combine(Paths.Root, "prefixes"));
            await Task.Run(() =>
            {
                foreach (var d in dirs.Distinct(StringComparer.Ordinal))
                    if (Directory.Exists(d)) LinuxRunnerService.DeleteDirectorySafe(d);
            });
            Core.Config.InstalledVersions.Clear();
            Core.Config.CustomRunnersDir = "";
            Core.Config.CustomCacheDir = "";
            Core.SaveConfig();
            RunnersDir = "";
            CacheDir = "";
            App.NotifySettingsChanged();
            await App.Dialogs.Message("Cool Start", "Cool Start complete. All runners and local files have been reset.");
        }
        catch (Exception ex)
        {
            await App.Dialogs.Message("Cool Start", "Cool Start failed: " + ex.Message);
        }
        await RefreshStorage();
    }

    // ================================================================ System check

    public ObservableCollection<ToolRow> Tools { get; } = new();
    [ObservableProperty] private string _gpuText = "";
    [ObservableProperty] private string _systemNote = "";
    [ObservableProperty] private bool _checking;

    [RelayCommand]
    private async Task CheckSystem()
    {
        if (Checking) return;
        Checking = true;
        try
        {
            // umu-run is needed only for the umu backend (the default).
            var umu = Core.Linux.Backend == ProtonBackend.Umu;
            var tools = (await ToolchainService.CheckAllAsync())
                .Select(t => t.Command == "umu-run" ? t with { Required = umu } : t).ToList();
            Tools.Clear();
            foreach (var t in tools) Tools.Add(new ToolRow(t));
            var (driver, mesh) = await ToolchainService.GpuDriverAsync();
            GpuText = driver.Length == 0 ? "Vulkan driver: unknown (install vulkan-tools for vulkaninfo)."
                : $"Vulkan driver: {driver}" + (mesh == null ? "" : mesh.Value ? ", mesh shaders: yes" : ", mesh shaders: NO (runners need VK_EXT_mesh_shader)") +
                  (driver.Contains("NVK", StringComparison.OrdinalIgnoreCase) ? ". NVK (Mesa) has no DLSS / frame generation: turn PROTON_ENABLE_NVAPI off." : "");
            var missing = tools.Where(t => t.Required && !t.Found).ToList();
            SystemNote = missing.Count == 0 ? "Everything needed is installed."
                : $"Missing: {string.Join(", ", missing.Select(m => m.Name))}. Install commands are shown above " +
                  $"({ToolchainService.DetectDistro()} family).";
            UpdateProtonBuilds();
        }
        finally { Checking = false; }
    }

    [RelayCommand]
    private async Task InstallCargoXwin()
    {
        var log = new List<string>();
        SystemNote = "Installing cargo-xwin (cargo install --locked cargo-xwin); this takes a few minutes...";
        var ok = await ToolchainService.EnsureAsync(new Dependency { Name = "cargo-xwin", Check = "command:cargo-xwin" }, s => { lock (log) log.Add(s); });
        SystemNote = ok ? "cargo-xwin is installed." : "Could not install cargo-xwin: " + string.Join(" ", log.TakeLast(3));
        await CheckSystem();
    }
}
