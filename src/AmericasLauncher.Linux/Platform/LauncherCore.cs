// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

/// <summary>
/// The launcher's state and the rules that the command line and the window share: settings, the runner list, the
/// Proton builds found, and how a runner card turns into a <see cref="LaunchRequest"/> and a <see cref="ProtonContext"/>.
/// </summary>
public sealed class LauncherCore
{
    private readonly ConfigService _configService = new();

    public LauncherCore(string? home = null)
    {
        Home = home ?? Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Config = _configService.Load();
        Linux = LinuxConfigService.Load();
        Options = LaunchOptionsStore.Load();
        LinuxRunnerService.CustomRunnersRoot = Config.CustomRunnersDir;
        Catalog = RunnerCatalog.Load(Config, Linux);
        ProtonBuilds = ProtonService.Discover(Home);
    }

    public string Home { get; }
    public AppConfig Config { get; }
    public LinuxConfig Linux { get; }
    public LaunchOptionsStore Options { get; }
    public RunnerCatalog Catalog { get; private set; }
    public List<ProtonBuild> ProtonBuilds { get; private set; }
    public LinuxRunnerService Runners { get; } = new();
    public ProtonLaunchService Launcher { get; } = new();

    public void SaveConfig()
    {
        LinuxRunnerService.CustomRunnersRoot = Config.CustomRunnersDir;
        _configService.Save(Config);
    }

    public void SaveLinux() => LinuxConfigService.Save(Linux);

    /// <summary>Reads the runner list again (after a change to Custom Runners or runners.linux.json).</summary>
    public void ReloadCatalog() => Catalog = RunnerCatalog.Load(Config, Linux);

    public void RediscoverProton() => ProtonBuilds = ProtonService.Discover(Home);

    // ----- per-runner choices (same rules as the Windows launcher) -----

    public static bool IsLeila(RunnerProfile p) => p.Id.Equals(RunnerCatalog.LeilaId, StringComparison.OrdinalIgnoreCase);
    public static bool IsXcl(RunnerProfile p) => p.Id.Equals(RunnerCatalog.XclId, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the runner has no AMD / Nvidia preset choice (XCL-style runners and Leila).</summary>
    public bool HasNoGpuChoice(RunnerProfile p) => IsLeila(p) || Catalog.InfoFor(p).Style == "xcl";

    /// <summary>
    /// Series S/X choice: VIctory-style runners (--execute) and every XCL-style runner (XCL_DEVICE_TYPE). Upstream's
    /// RunnerProfile.SupportsConsole only knows the id "xcl", not the Linux forks or XCL-style Custom Runners.
    /// </summary>
    public bool SupportsConsole(RunnerProfile p) =>
        !IsLeila(p) && (Catalog.InfoFor(p).Style == "xcl" || p.LaunchArgs.Contains("--execute", StringComparison.Ordinal));

    /// <summary>"amd", "nvidia" or "off"; every runner starts with it off.</summary>
    public string GpuFor(RunnerProfile p) =>
        Config.RunnerGpu.TryGetValue(p.Id, out var g) && g is "amd" or "nvidia" or "off" ? g : "off";

    public void SetGpu(RunnerProfile p, string gpu) => Config.RunnerGpu[p.Id] = gpu;

    /// <summary>"x", "s" or "off"; an old Series S choice is kept.</summary>
    public string ConsoleFor(RunnerProfile p)
    {
        if (Config.ConsoleMode.TryGetValue(p.Id, out var m) && m is "x" or "s" or "off") return m;
        return Config.SeriesS.TryGetValue(p.Id, out var s) && s ? "s" : "off";
    }

    public void SetConsole(RunnerProfile p, string mode)
    {
        Config.ConsoleMode[p.Id] = mode;
        Config.SeriesS.Remove(p.Id);
    }

    public static string NextGpu(string gpu) => gpu switch { "off" => "amd", "amd" => "nvidia", _ => "off" };
    public static string NextConsole(string mode) => mode switch { "x" => "s", "s" => "off", _ => "x" };

    // ----- Proton -----

    public PrefixLayout PrefixFor(string runnerId) => new(Linux.PrefixFor(runnerId));

    /// <summary>
    /// Where and how a runner runs. With umu, a Proton spec that matches no folder (such as "GE-Proton") is passed on
    /// for umu to download; the script backend needs a real folder.
    /// </summary>
    public ProtonContext ContextFor(string runnerId)
    {
        var spec = Linux.ProtonFor(runnerId);
        var build = ProtonService.Resolve(spec, ProtonBuilds);
        if (Linux.Backend == ProtonBackend.ProtonScript && build == null)
            throw new InvalidOperationException(
                $"No Proton build matches \"{spec}\". Pick one in Settings > Proton, or switch the backend to umu-run.");
        return new ProtonContext(Linux.Backend, spec, build, PrefixFor(runnerId), Linux.GameId, Home);
    }

    /// <summary>Checks the game paths like the Windows launcher: both set, both there, the exe inside the folder.</summary>
    public string? GamePathProblem()
    {
        if (string.IsNullOrWhiteSpace(Config.GameFolder) || string.IsNullOrWhiteSpace(Config.GameExe))
            return "Game Folder and Game Exe are not selected. Please select them in Settings.";
        var folder = Path.GetFullPath(Config.GameFolder).TrimEnd('/') + "/";
        var exe = Path.GetFullPath(Config.GameExe);
        if (!exe.StartsWith(folder, StringComparison.Ordinal))
            return "The game exe must be inside the selected game folder.";
        if (!Directory.Exists(folder)) return $"The game folder does not exist: {folder}";
        if (!File.Exists(exe)) return $"The game exe does not exist: {exe}";
        return null;
    }

    /// <summary>The launch of a built runner, with the card's GPU and console choices and its Launch Options.</summary>
    public LaunchRequest RunnerRequest(RunnerProfile p, IReadOnlyDictionary<string, string>? extraEnv = null) => new()
    {
        Profile = p,
        Info = Catalog.InfoFor(p),
        Exe = LinuxRunnerService.ExePath(p),
        WorkingDirectory = LinuxRunnerService.SourceDir(p),
        GameFolder = Path.GetFullPath(Config.GameFolder),
        GameExe = Path.GetFullPath(Config.GameExe),
        Options = Options.Get(p.Id),
        ConsoleMode = ConsoleFor(p),
        Gpu = HasNoGpuChoice(p) ? "off" : GpuFor(p),
        UseRecommended = Config.UseRecommended,
        ExtraEnv = extraEnv,
    };

    /// <summary>
    /// The launch of a downloaded exe (Darner, Leila, FoxHound): no arguments, no presets, its folder as working
    /// directory. Your Launch Options for <paramref name="optionsId"/> still apply.
    /// </summary>
    public LaunchRequest PlainRequest(
        RunnerProfile p, string exe, string optionsId, IReadOnlyDictionary<string, string>? extraEnv = null,
        string? logFile = null) => new()
    {
        Profile = p,
        Info = Catalog.InfoFor(p),
        Exe = exe,
        WorkingDirectory = Path.GetDirectoryName(exe),
        GameFolder = string.IsNullOrWhiteSpace(Config.GameFolder) ? "" : Path.GetFullPath(Config.GameFolder),
        GameExe = string.IsNullOrWhiteSpace(Config.GameExe) ? "" : Path.GetFullPath(Config.GameExe),
        Options = Options.Get(optionsId),
        RunnerRules = false,
        ArgsTemplate = "",
        ExtraEnv = extraEnv,
        LogFile = logFile,
    };

    /// <summary>Folders the game may need to see inside umu's container.</summary>
    public IEnumerable<string> VisiblePaths()
    {
        if (!string.IsNullOrWhiteSpace(Config.GameFolder)) yield return Config.GameFolder;
        if (!string.IsNullOrWhiteSpace(Config.CustomCacheDir)) yield return Config.CustomCacheDir;
        yield return LinuxRunnerService.EffectiveRunnersRoot;
    }

    public LaunchPlan Compose(LaunchRequest request, Action<string> warn) =>
        ProtonLaunchService.Compose(request, Linux, string.IsNullOrWhiteSpace(Config.CustomCacheDir) ? null : Config.CustomCacheDir, warn);
}
