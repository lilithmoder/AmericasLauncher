// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Linux.Tests;

/// <summary>LinuxRunnerService.CustomRunnersRoot is static: tests that set it do not run in parallel.</summary>
[CollectionDefinition("RunnersRoot", DisableParallelization = true)]
public class RunnersRootCollection;

[Collection("RunnersRoot")]
public class ComposeTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly List<string> _warnings = new();

    public ComposeTests() => LinuxRunnerService.CustomRunnersRoot = _dir.Path;

    public void Dispose()
    {
        LinuxRunnerService.CustomRunnersRoot = "";
        _dir.Dispose();
    }

    private static RunnerProfile Victory(string id = "cgbj") => new()
    {
        Id = id,
        Name = id,
        LaunchArgs = "run \"{gameExe}\" --execute",
        Exe = "target/x86_64-pc-windows-msvc/release/victory.exe",
        Recommended = new()
        {
            ["nvidia"] = new RecommendedPreset
            {
                Args = "--no-rt",
                Env = [new RecommendedSetting { Name = "VICTORY_FSR_4K", Value = "0" }, new RecommendedSetting { Name = "PRESET_ONLY", Value = "p" }]
            }
        }
    };

    private LaunchRequest Request(RunnerProfile p, string style = "victory", RunnerLaunchOptions? options = null,
        string console = "off", string gpu = "off", bool useRecommended = true) => new()
    {
        Profile = p,
        Info = new LinuxRunnerInfo { Style = style },
        Exe = Path.Combine(LinuxRunnerService.SourceDir(p), p.Exe),
        GameFolder = "/games/My Game/",
        GameExe = "/games/My Game/game_scarlett.exe",
        Options = options,
        ConsoleMode = console,
        Gpu = gpu,
        UseRecommended = useRecommended,
    };

    private LaunchPlan Compose(LaunchRequest req, LinuxConfig? linux = null, string? cache = null) =>
        ProtonLaunchService.Compose(req, linux ?? new LinuxConfig(), cache, _warnings.Add);

    [Fact]
    public void ArgumentsAreSplitThenFilledWithWindowsPaths()
    {
        var plan = Compose(Request(Victory(), console: "s"));
        Assert.Equal(["run", @"Z:\games\My Game\game_scarlett.exe", "--execute", "--console", "series-s"], plan.Args);
        Assert.Equal("1", plan.Env["VICTORY_NO_WATCHDOG"]);
        Assert.Contains("Console: Xbox Series S", plan.Notes);
    }

    [Fact]
    public void XclStyleUsesTheDeviceTypeAndADataRootInThePrefix()
    {
        var p = new RunnerProfile { Id = "xcl-linux", Name = "x", LaunchArgs = "run \"{gameFolder}\"", Exe = "xcl.exe" };
        var plan = Compose(Request(p, style: "xcl", console: "x"));
        Assert.Equal(["run", @"Z:\games\My Game"], plan.Args);
        Assert.Equal("anaconda", plan.Env["XCL_DEVICE_TYPE"]);
        Assert.Equal(@"C:\users\steamuser\AppData\Local\xcl", plan.Env["XCL_DATA_ROOT"]);

        var s = Compose(Request(p, style: "xcl", console: "s"));
        Assert.Equal("lockhart", s.Env["XCL_DEVICE_TYPE"]);
        var off = Compose(Request(p, style: "xcl", console: "off"));
        Assert.False(off.Env.ContainsKey("XCL_DEVICE_TYPE"));
    }

    [Fact]
    public void LayersMergeInOrder()
    {
        var linux = new LinuxConfig();
        linux.ProtonEnv["VICTORY_FSR_4K"] = "global";
        linux.ProtonEnv["GLOBAL_ONLY"] = "{gameFolder}";
        var options = new RunnerLaunchOptions { ExtraArgs = "--mine \"a b\"" };
        options.Env["VICTORY_FSR_4K"] = "user";
        options.Env["VICTORY_NO_WATCHDOG"] = "0";

        var plan = Compose(Request(Victory(), options: options, gpu: "nvidia"), linux);
        Assert.Equal("user", plan.Env["VICTORY_FSR_4K"]);                 // user over preset over global
        Assert.Equal("p", plan.Env["PRESET_ONLY"]);
        Assert.Equal(@"Z:\games\My Game", plan.Env["GLOBAL_ONLY"]);
        Assert.Equal("0", plan.Env["VICTORY_NO_WATCHDOG"]);               // the user's choice is kept
        Assert.Equal("1", plan.Env["PROTON_ENABLE_NVAPI"]);
        Assert.Equal(["run", @"Z:\games\My Game\game_scarlett.exe", "--execute", "--no-rt", "--mine", "a b"], plan.Args);
    }

    [Theory]
    [InlineData("off", true)]
    [InlineData("nvidia", false)]
    public void PresetNeedsAGpuAndRecommendedOn(string gpu, bool useRecommended)
    {
        var plan = Compose(Request(Victory(), gpu: gpu, useRecommended: useRecommended));
        Assert.False(plan.Env.ContainsKey("PRESET_ONLY"));
        Assert.DoesNotContain("--no-rt", plan.Args);
    }

    [Fact]
    public void FilePlaceholderIsReadFromTheLinuxSourceFolder()
    {
        var p = Victory();
        _dir.File(Path.Combine("sources", p.Id, "lists", "skip.txt"), "  0xAB,0xCD \n");
        var options = new RunnerLaunchOptions();
        options.Env["SKIP"] = @"{file:lists\skip.txt}";
        options.Env["SRC"] = "{sourceDir}";
        options.Env["MISSING"] = "{file:nope.txt}";

        var plan = Compose(Request(p, options: options));
        Assert.Equal("0xAB,0xCD", plan.Env["SKIP"]);
        Assert.Equal(WinPath.ToWindows(LinuxRunnerService.SourceDir(p)), plan.Env["SRC"]);
        Assert.False(plan.Env.ContainsKey("MISSING"));
        Assert.Contains(_warnings, w => w.Contains("MISSING"));
    }

    [Fact]
    public void EmptyValueUnsetsAVariable()
    {
        var options = new RunnerLaunchOptions();
        options.Env["PROTON_ENABLE_NVAPI"] = "";
        var plan = Compose(Request(Victory(), options: options));
        Assert.True(plan.Env.ContainsKey("PROTON_ENABLE_NVAPI"));
        Assert.Null(plan.Env["PROTON_ENABLE_NVAPI"]);
    }

    [Fact]
    public void CustomCacheDirIsAWindowsPath()
    {
        var plan = Compose(Request(Victory()), cache: "/mnt/fast/cache/");
        Assert.Equal(@"Z:\mnt\fast\cache", plan.Env["VICTORY_CACHE_DIR"]);
    }

    [Fact]
    public void PlainExesGetNoRunnerRules()
    {
        var p = new RunnerProfile { Id = "nvidia", Name = "Darner" };
        var req = new LaunchRequest
        {
            Profile = p,
            Info = new LinuxRunnerInfo { Prebuilt = true },
            Exe = "/games/My Game/darner.exe",
            GameFolder = "/games/My Game",
            GameExe = "/games/My Game/game.exe",
            RunnerRules = false,
            ArgsTemplate = "",
            ExtraEnv = new Dictionary<string, string> { ["VICTORY_PRELOAD"] = "1" },
            ConsoleMode = "s",
        };
        var plan = Compose(req);
        Assert.Empty(plan.Args);
        Assert.False(plan.Env.ContainsKey("VICTORY_NO_WATCHDOG"));
        Assert.Equal("1", plan.Env["VICTORY_PRELOAD"]);
        Assert.Equal("/games/My Game", plan.WorkingDirectory);
    }
}

public class ProtonCommandTests
{
    private static ProtonInvocation Invocation(ProtonBackend backend, ProtonBuild? build = null,
        IReadOnlyDictionary<string, string?>? env = null, IReadOnlyList<string>? visible = null) => new(
        backend, "GE-Proton", build, "/home/me/.local/share/AmericasLauncher/prefixes/default", "umu-default",
        "/home/me/src/victory.exe", ["run", @"Z:\mnt\games\g.exe"], env ?? new Dictionary<string, string?> { ["A"] = "1" },
        "/home/me/src", visible ?? [], "/home/me", UmuRun: "/usr/bin/umu-run", SteamClientDir: "/home/me/.steam/steam");

    [Fact]
    public void UmuCommand()
    {
        var cmd = ProtonService.BuildCommand(Invocation(ProtonBackend.Umu, visible: ["/home/me/src", "/mnt/games", "/mnt/games/"]));
        Assert.Equal("/usr/bin/umu-run", cmd.FileName);
        Assert.Equal(["/home/me/src/victory.exe", "run", @"Z:\mnt\games\g.exe"], cmd.Args);
        Assert.Equal("/home/me/.local/share/AmericasLauncher/prefixes/default", cmd.Env["WINEPREFIX"]);
        Assert.Equal("umu-default", cmd.Env["GAMEID"]);
        Assert.Equal("none", cmd.Env["STORE"]);
        Assert.Equal("GE-Proton", cmd.Env["PROTONPATH"]);
        Assert.Equal("/mnt/games", cmd.Env["PRESSURE_VESSEL_FILESYSTEMS_RW"]);
        Assert.Equal("1", cmd.Env["A"]);
        Assert.Equal("/home/me/src", cmd.WorkingDirectory);
        Assert.DoesNotContain(cmd.Env.Keys, k => k.StartsWith("LD_", StringComparison.Ordinal) || k == "APPIMAGE");
    }

    [Fact]
    public void UmuUsesAnInstalledBuildFolderAndKeepsTheUsersFilesystems()
    {
        var build = new ProtonBuild("GE-Proton9-20", "/home/me/.steam/root/compatibilitytools.d/GE-Proton9-20", null, "Steam");
        var cmd = ProtonService.BuildCommand(Invocation(ProtonBackend.Umu, build,
            env: new Dictionary<string, string?> { ["PRESSURE_VESSEL_FILESYSTEMS_RW"] = "/opt/x" }, visible: ["/mnt/games"]));
        Assert.Equal(build.Dir, cmd.Env["PROTONPATH"]);
        Assert.Equal("/opt/x:/mnt/games", cmd.Env["PRESSURE_VESSEL_FILESYSTEMS_RW"]);
    }

    [Fact]
    public void ScriptCommand()
    {
        var build = new ProtonBuild("proton-cachyos", "/usr/share/steam/compatibilitytools.d/proton-cachyos", null, "system package");
        var cmd = ProtonService.BuildCommand(Invocation(ProtonBackend.ProtonScript, build));
        Assert.Equal("/usr/share/steam/compatibilitytools.d/proton-cachyos/proton", cmd.FileName);
        Assert.Equal(["waitforexitandrun", "/home/me/src/victory.exe", "run", @"Z:\mnt\games\g.exe"], cmd.Args);
        Assert.Equal("/home/me/.local/share/AmericasLauncher/prefixes/default", cmd.Env["STEAM_COMPAT_DATA_PATH"]);
        Assert.Equal("/home/me/.steam/steam", cmd.Env["STEAM_COMPAT_CLIENT_INSTALL_PATH"]);
        Assert.True(cmd.Env.ContainsKey("WINEPREFIX"));
        Assert.Null(cmd.Env["WINEPREFIX"]);
        Assert.False(cmd.Env.ContainsKey("PROTONPATH"));
    }

    [Fact]
    public void ScriptNeedsAnInstalledBuild() =>
        Assert.Throws<InvalidOperationException>(() => ProtonService.BuildCommand(Invocation(ProtonBackend.ProtonScript)));

    [Fact]
    public void StartInfoRunsThroughShWithTheLogAndACleanEnvironment()
    {
        var saved = ToolchainService.AppImageVariables.ToDictionary(v => v, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", "/tmp/.mount_x/usr/lib");
            Environment.SetEnvironmentVariable("APPIMAGE", "/x.AppImage");
            ToolchainService.CleanEnvironment();

            var cmd = new LaunchCommand("/usr/bin/umu-run", ["/a b/v.exe", "run"],
                new Dictionary<string, string?> { ["WINEPREFIX"] = "/p", ["GONE"] = null }, "/tmp");
            var psi = ProtonLaunchService.StartInfo(cmd, "/tmp/game.log");
            var argv = psi.ArgumentList.ToList();
            Assert.Equal("exec \"$@\" >>\"$AL_LOG\" 2>&1", argv[argv.IndexOf("-c") + 1]);
            Assert.Equal(["sh", "/usr/bin/umu-run", "/a b/v.exe", "run"], argv[(argv.IndexOf("-c") + 2)..]);
            Assert.Equal("/tmp/game.log", psi.Environment["AL_LOG"]);
            Assert.Equal("/p", psi.Environment["WINEPREFIX"]);
            Assert.False(psi.Environment.ContainsKey("LD_LIBRARY_PATH"));
            Assert.False(psi.Environment.ContainsKey("APPIMAGE"));
            Assert.True(psi.RedirectStandardInput);
            Assert.False(psi.RedirectStandardOutput);
        }
        finally
        {
            foreach (var (k, v) in saved) Environment.SetEnvironmentVariable(k, v);
        }
    }
}

public class ProtonDiscoveryTests
{
    private static void FakeBuild(string dir, bool wine = true)
    {
        Directory.CreateDirectory(Path.Combine(dir, "files", "bin"));
        File.WriteAllText(Path.Combine(dir, "proton"), "#!/usr/bin/env python3\n");
        if (wine)
        {
            File.WriteAllText(Path.Combine(dir, "files", "bin", "wine"), "");
            File.WriteAllText(Path.Combine(dir, "files", "bin", "wineserver"), "");
        }
    }

    [Fact]
    public void FindsBuildsSkipsOtherFoldersAndDuplicates()
    {
        using var t = new TempDir();
        var custom = t.Sub("compat");
        var system = t.Sub("system");
        FakeBuild(Path.Combine(custom, "GE-Proton9-9"));
        FakeBuild(Path.Combine(custom, "GE-Proton9-20"));
        FakeBuild(Path.Combine(system, "proton-cachyos"));
        Directory.CreateDirectory(Path.Combine(custom, "NotProton"));
        Directory.CreateDirectory(Path.Combine(system, "LegacyRuntime"));
        Directory.CreateSymbolicLink(Path.Combine(system, "GE-link"), Path.Combine(custom, "GE-Proton9-20"));

        var found = ProtonService.Discover(t.Path, [(custom, "custom"), (system, "system"), (t.Sub("missing"), "x")]);
        Assert.Equal(["GE-Proton9-9", "GE-Proton9-20", "proton-cachyos"], found.Select(b => b.Name));
        Assert.EndsWith("files/bin/wineserver", found[0].WineServer);

        Assert.Equal("GE-Proton9-20", ProtonService.Resolve("GE-Proton", found)!.Name);
        Assert.Equal("GE-Proton9-9", ProtonService.Resolve("ge-proton9-9", found)!.Name);
        Assert.Equal("proton-cachyos", ProtonService.Resolve(Path.Combine(system, "proton-cachyos"), found)!.Name);
        Assert.Null(ProtonService.Resolve("Proton-Experimental", found));
        Assert.Null(ProtonService.Resolve("", found));
    }

    [Fact]
    public void SteamProtonBeforeItsFirstRunCounts()
    {
        using var t = new TempDir();
        var dir = Path.Combine(t.Path, "Proton 9.0");
        FakeBuild(dir, wine: false);
        File.WriteAllText(Path.Combine(dir, "files.tar.xz"), "");
        Directory.Delete(Path.Combine(dir, "files"), true);
        Assert.NotNull(ProtonService.FromDir(dir));
        Assert.Null(ProtonService.FromDir(t.Path));
    }

    [Fact]
    public void NaturalOrder()
    {
        var names = new List<string> { "GE-Proton10-1", "GE-Proton9-20", "GE-Proton9-9" };
        names.Sort(NaturalComparer.Instance);
        Assert.Equal(["GE-Proton9-9", "GE-Proton9-20", "GE-Proton10-1"], names);
    }

    [Fact]
    public void OnlyFoldersOutsideHomeAreListed() =>
        Assert.Equal(["/mnt/games", "/home/meow"],
            ProtonService.VisibleOutsideHome(["/home/me/x", "/home/me", "/mnt/games/", "/mnt/games", "/home/meow", ""], "/home/me"));
}

public class PrefixTests
{
    [Fact]
    public void WindowsFoldersInsideThePrefix()
    {
        var p = new PrefixLayout("/data/prefixes/default/");
        Assert.Equal("/data/prefixes/default", p.Dir);
        Assert.Equal("/data/prefixes/default/drive_c/users/steamuser/AppData/Local", p.LocalAppData);
        Assert.Equal("/data/prefixes/default/drive_c/users/steamuser/AppData/Local/darner/darner-settings.txt", p.DarnerSettingsFile);
        Assert.Equal("/data/prefixes/default/drive_c/users/steamuser/AppData/Local/foxhound/launcher.ini", p.FoxHoundIni);
        Assert.Equal(p.XclHome, WinPath.ToUnix(ProtonLaunchService.XclDataRoot, p.Dir));
    }

    [Theory]
    [InlineData("/data/prefixes/default", true)]
    [InlineData("/data/prefixes/default/", true)]
    [InlineData("/data/prefixes/default/pfx", true)]
    [InlineData("/data/prefixes/default/pfx/", true)]
    [InlineData("/data/prefixes/default2", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MatchesTheWaysProtonNamesIt(string? wineprefix, bool expected) =>
        Assert.Equal(expected, new PrefixLayout("/data/prefixes/default").Matches(wineprefix));

    [Fact]
    public void EnsureLayoutLinksPfxToItself()
    {
        using var t = new TempDir();
        var p = new PrefixLayout(t.Sub("prefix"));
        p.EnsureLayout();
        p.EnsureLayout();
        var link = new DirectoryInfo(Path.Combine(p.Dir, "pfx"));
        Assert.Equal(".", link.LinkTarget);
        Assert.False(p.IsInitialised);
    }

    [Fact]
    public void PrefixChoice()
    {
        var linux = new LinuxConfig();
        Assert.Equal(Path.Combine(Paths.Root, "prefixes", "default"), linux.PrefixFor("cgbj"));
        linux.PrefixDir = "/mnt/prefix";
        Assert.Equal("/mnt/prefix", linux.PrefixFor("cgbj"));
        linux.PerRunnerPrefix = true;
        Assert.Equal(Path.Combine(Paths.Root, "prefixes", "cgbj"), linux.PrefixFor("cgbj"));
    }
}
