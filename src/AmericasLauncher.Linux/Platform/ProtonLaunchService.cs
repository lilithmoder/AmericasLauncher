// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

/// <summary>What to start: a runner (with its rules: presets, console, watchdog) or a plain prebuilt exe.</summary>
public sealed class LaunchRequest
{
    public required RunnerProfile Profile { get; init; }
    public required LinuxRunnerInfo Info { get; init; }

    /// <summary>The Windows exe on the Linux file system.</summary>
    public required string Exe { get; init; }

    public string? WorkingDirectory { get; init; }
    public string GameFolder { get; init; } = "";
    public string GameExe { get; init; } = "";
    public RunnerLaunchOptions? Options { get; init; }
    public string ConsoleMode { get; init; } = "off";
    public string Gpu { get; init; } = "off";
    public bool UseRecommended { get; init; } = true;

    /// <summary>False for Leila, FoxHound and Darner: no presets, no console flag, no VICTORY_* defaults, no arguments.</summary>
    public bool RunnerRules { get; init; } = true;

    /// <summary>The argument template; null = the profile's launchArgs.</summary>
    public string? ArgsTemplate { get; init; }

    /// <summary>Extra variables for this start only (e.g. VICTORY_PRELOAD=1).</summary>
    public IReadOnlyDictionary<string, string>? ExtraEnv { get; init; }

    /// <summary>The log file the game's output goes to (default logs/game.log).</summary>
    public string? LogFile { get; init; }
}

/// <summary>The exact process that <see cref="LaunchRequest"/> turns into, before Proton is added.</summary>
public sealed class LaunchPlan
{
    public required string Exe { get; init; }
    public required List<string> Args { get; init; }
    public required Dictionary<string, string?> Env { get; init; }
    public required string WorkingDirectory { get; init; }
    public required string LogFile { get; init; }

    /// <summary>Lines for the log: what was applied.</summary>
    public List<string> Notes { get; } = new();
}

/// <summary>Where and how Proton runs (from Settings).</summary>
public sealed record ProtonContext(
    ProtonBackend Backend, string ProtonSpec, ProtonBuild? Build, PrefixLayout Prefix, string GameId, string Home);

/// <summary>A started game: its output goes to a log file that is followed; it can be typed to and stopped.</summary>
public sealed class RunningGame
{
    private readonly Process _process;
    private readonly ProtonContext _ctx;

    internal RunningGame(Process process, int pgid, ProtonContext ctx)
    {
        _process = process;
        Pgid = pgid;
        _ctx = ctx;
    }

    public int Pid => _process.Id;
    public int Pgid { get; }
    public bool HasExited { get { try { return _process.HasExited; } catch { return true; } } }

    /// <summary>Writes one line to the game's input (the log box's input field).</summary>
    public void SendInput(string text)
    {
        try
        {
            if (_process.HasExited) return;
            _process.StandardInput.WriteLine(text);
            _process.StandardInput.Flush();
        }
        catch { /* exited */ }
    }

    /// <summary>Stops the game and every Windows process of its prefix.</summary>
    public Task<int> StopAsync(Action<string> log)
    {
        // With umu and a name such as "GE-Proton", the build is downloaded by the first launch: look for it again.
        var build = _ctx.Build ?? ProtonService.Resolve(_ctx.ProtonSpec, ProtonService.Discover(_ctx.Home));
        return ProcessTracker.StopAsync(Pgid, _process, build?.WineServer, _ctx.Prefix, log, TimeSpan.FromSeconds(5));
    }
}

/// <summary>
/// Starts runners and prebuilt exes under Proton. The same rules as LaunchService on Windows: the runner's recommended
/// settings, your Launch Options over them, VICTORY_NO_WATCHDOG, the Series S/X choice, and the game's output written
/// to a file (never a pipe the game could block on) that is followed for the log.
/// </summary>
public sealed class ProtonLaunchService
{
    public static string DefaultLogFile => Path.Combine(Paths.Root, "logs", "game.log");

    /// <summary>XCL's data folder as Windows sees it: AppData\Local\xcl of the prefix's user (PrefixLayout.XclHome).</summary>
    public const string XclDataRoot = @"C:\users\" + PrefixLayout.WindowsUser + @"\AppData\Local\xcl";

    /// <summary>
    /// Works out the exe, arguments and environment of a start. Paths the Windows process sees are Z:\ paths; a
    /// {file:...} value is still read from the runner's folder on Linux.
    /// </summary>
    public static LaunchPlan Compose(LaunchRequest req, LinuxConfig linux, string? customCacheRoot, Action<string> warn)
    {
        var p = req.Profile;
        var sourceDir = LinuxRunnerService.SourceDir(p);
        var gameFolder = req.GameFolder.TrimEnd('/');
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();

        // 1) Settings > Proton > environment for every runner (underneath everything else).
        foreach (var (name, value) in linux.ProtonEnv)
            if (LaunchOptionsService.IsValidName(name))
                env[name] = value.Length == 0 ? null : WinPath.FillPlaceholders(value, gameFolder, req.GameExe, sourceDir);

        // 2) The runner's recommended settings for the chosen card, with your Launch Options on top (as LaunchService).
        var merged = new RunnerLaunchOptions();
        RecommendedPreset? preset = null;
        if (req.RunnerRules)
        {
            var applyRecommended = req.UseRecommended && req.Gpu != "off" &&
                                   !string.Equals(p.Id, RunnerCatalog.DarnerId, StringComparison.OrdinalIgnoreCase);
            preset = applyRecommended ? p.PresetFor(req.Gpu) : null;
            if (preset != null)
            {
                foreach (var e in preset.Env) merged.Env[e.Name] = e.Value;
                merged.ExtraArgs = preset.Args ?? "";
            }
        }
        if (req.Options != null)
        {
            foreach (var (name, value) in req.Options.Env) merged.Env[name] = value;
            if (!string.IsNullOrWhiteSpace(req.Options.ExtraArgs))
                merged.ExtraArgs = (merged.ExtraArgs + " " + req.Options.ExtraArgs).Trim();
        }

        // Placeholders become Windows paths first; ResolveEnv then only has {file:...} left, which it reads on Linux.
        var filled = new RunnerLaunchOptions { ExtraArgs = merged.ExtraArgs };
        foreach (var (name, value) in merged.Env)
            filled.Env[name] = WinPath.FillPlaceholders(value, gameFolder, req.GameExe, sourceDir);
        foreach (var (name, value) in LaunchOptionsService.ResolveEnv(filled, sourceDir, "", "", warn))
            env[name] = value;

        if (req.ExtraEnv != null)
            foreach (var (name, value) in req.ExtraEnv) env[name] = value;

        // 3) The launcher's own variables, as on Windows.
        if (req.RunnerRules)
        {
            if (!env.ContainsKey("VICTORY_NO_WATCHDOG")) env["VICTORY_NO_WATCHDOG"] = "1";
            if (!string.IsNullOrWhiteSpace(customCacheRoot) && !env.ContainsKey("VICTORY_CACHE_DIR"))
                env["VICTORY_CACHE_DIR"] = WinPath.ToWindows(customCacheRoot);
        }

        // 4) Arguments: split first, then fill each one, so spaces and backslashes in paths never need quoting.
        var template = req.ArgsTemplate ?? (req.RunnerRules ? p.LaunchArgs : "");
        var args = CommandLine.Split(LaunchOptionsService.ComposeArgs(template, filled))
            .Select(a => WinPath.FillPlaceholders(a, gameFolder, req.GameExe, sourceDir))
            .ToList();

        if (req.RunnerRules)
        {
            var xclStyle = req.Info.Style == "xcl";
            var supportsConsole = xclStyle || template.Contains("--execute", StringComparison.Ordinal);
            if (supportsConsole && req.ConsoleMode != "off")
            {
                if (xclStyle) env["XCL_DEVICE_TYPE"] = req.ConsoleMode == "s" ? "lockhart" : "anaconda";
                else args.AddRange(["--console", req.ConsoleMode == "s" ? "series-s" : "series-x"]);
            }
            // XCL keeps its caches and saves where XCL_DATA_ROOT says; inside the prefix, so Game Data can find them.
            if (xclStyle && !env.ContainsKey("XCL_DATA_ROOT")) env["XCL_DATA_ROOT"] = XclDataRoot;
            if (supportsConsole)
                notes.Add($"Console: {(req.ConsoleMode == "off" ? "OFF" : req.ConsoleMode == "s" ? "Xbox Series S" : "Xbox Series X")}");
            if (preset != null)
                notes.Add($"Recommended settings: {p.Name} / {(req.Gpu == "nvidia" ? "Nvidia" : "AMD")} ({preset.Env.Count} variable(s)" +
                          (string.IsNullOrWhiteSpace(preset.Args) ? "" : $", arguments: {preset.Args}") + ")");
            else if (!req.UseRecommended)
                notes.Add("Recommended settings are turned off (Settings).");
            if (req.Options is { IsEmpty: false })
                notes.Add($"Your launch options for {p.Name}: {req.Options.Env.Count} environment variable(s)" +
                          (string.IsNullOrWhiteSpace(req.Options.ExtraArgs) ? "" : $", extra arguments: {req.Options.ExtraArgs.Trim()}"));
        }

        var plan = new LaunchPlan
        {
            Exe = req.Exe,
            Args = args,
            Env = env,
            WorkingDirectory = req.WorkingDirectory ?? Path.GetDirectoryName(req.Exe)!,
            LogFile = req.LogFile ?? DefaultLogFile,
        };
        plan.Notes.AddRange(notes);
        return plan;
    }

    /// <summary>The Proton command for a plan (umu-run or the proton script), without starting it.</summary>
    public static LaunchCommand ProtonCommand(LaunchPlan plan, ProtonContext ctx, IEnumerable<string>? visiblePaths = null)
    {
        var visible = new List<string> { Path.GetDirectoryName(plan.Exe)!, plan.WorkingDirectory, ctx.Prefix.Dir };
        if (visiblePaths != null) visible.AddRange(visiblePaths);
        return ProtonService.BuildCommand(new ProtonInvocation(
            ctx.Backend, ctx.ProtonSpec, ctx.Build, ctx.Prefix.Dir, ctx.GameId, plan.Exe, plan.Args, plan.Env,
            plan.WorkingDirectory, visible.Where(Directory.Exists).ToList(), ctx.Home,
            UmuRun: ToolchainService.Which("umu-run")));
    }

    /// <summary>
    /// The process actually started: setsid (its own process group, so Stop reaches everything it starts) running
    /// sh, which sends all output to the log file and then becomes the Proton command.
    /// </summary>
    public static ProcessStartInfo StartInfo(LaunchCommand cmd, string logFile)
    {
        var setsid = ToolchainService.Which("setsid");
        var psi = new ProcessStartInfo
        {
            FileName = setsid ?? "/bin/sh",
            WorkingDirectory = cmd.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,   // the log's input box writes to the game
        };
        if (setsid != null) psi.ArgumentList.Add("/bin/sh");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("exec \"$@\" >>\"$AL_LOG\" 2>&1");
        psi.ArgumentList.Add("sh");
        psi.ArgumentList.Add(cmd.FileName);
        foreach (var a in cmd.Args) psi.ArgumentList.Add(a);
        LaunchOptionsService.Apply(psi.Environment, cmd.Env);
        psi.Environment["AL_LOG"] = logFile;
        return psi;
    }

    /// <summary>Starts the plan under Proton. <paramref name="onExited"/> may be called from a background thread.</summary>
    public RunningGame Start(
        LaunchPlan plan, ProtonContext ctx, Action<string> log, Action? onExited = null,
        IEnumerable<string>? visiblePaths = null)
    {
        if (ctx.Backend == ProtonBackend.Umu && ToolchainService.Which("umu-run") == null)
            throw new InvalidOperationException(
                $"umu-run is not installed ({ToolchainService.InstallHint("umu-run")}). " +
                "Install it, or switch to the Proton script in Settings > Proton.");
        ctx.Prefix.EnsureLayout();
        var cmd = ProtonCommand(plan, ctx, visiblePaths);
        foreach (var note in plan.Notes) log(note);
        log($"Proton: {(ctx.Backend == ProtonBackend.Umu ? "umu-run" : "proton script")}, {ctx.Build?.Name ?? ctx.ProtonSpec}, prefix {ctx.Prefix.Dir}");
        log($"> {plan.Exe} {CommandLine.Join(plan.Args)}");

        Directory.CreateDirectory(Path.GetDirectoryName(plan.LogFile)!);
        try { File.WriteAllText(plan.LogFile, ""); } catch { /* still open: append */ }

        var psi = StartInfo(cmd, plan.LogFile);
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var tailDone = new CancellationTokenSource();
        Task? tail = null;
        process.Exited += (_, _) =>
        {
            try
            {
                tailDone.Cancel();
                tail?.Wait(2000);
                log($"Process exited with code {process.ExitCode}.");
            }
            catch { /* ignore */ }
            try { onExited?.Invoke(); } catch { /* ignore */ }
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("Failed to start the process.");
        }
        tail = Task.Run(() => TailAsync(plan.LogFile, log, tailDone.Token));
        return new RunningGame(process, psi.FileName.EndsWith("setsid", StringComparison.Ordinal) ? process.Id : -1, ctx);
    }

    /// <summary>Follows the log file and passes new lines on; drains what is left when cancelled (as LaunchService).</summary>
    private static async Task TailAsync(string path, Action<string> log, CancellationToken stop)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            while (true)
            {
                var line = await reader.ReadLineAsync();
                if (line != null) { log(line.TrimEnd('\r')); continue; }
                if (stop.IsCancellationRequested) break;
                try { await Task.Delay(250, stop); } catch (OperationCanceledException) { }
            }
        }
        catch { /* the log is only a convenience */ }
    }
}
