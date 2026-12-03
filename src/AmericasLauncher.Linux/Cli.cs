// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux;

/// <summary>
/// "AmericasLauncher --cli ..." runs one step without the window, with the same settings and rules: useful for
/// checking a runner's build or launch from a terminal.
/// </summary>
internal static class Cli
{
    private const string Usage = """
        Usage: AmericasLauncher --cli <command> [options]

          list                      the runners, how each is built on Linux, and whether it is built
          check                     tools, GPU driver, Proton builds and settings
          update <id>               download or update a runner's source (git)
          build <id> [--accept-xwin-license]
                                    build the source that is there (cargo-xwin); the flag records that you accept
                                    the Microsoft CRT/SDK licence cargo-xwin downloads
          plan <id>                 print the exact command and environment a launch would use, without starting it
          launch <id> [--seconds N] start a built runner with the game from Settings; Ctrl+C (or N seconds) stops it
          run <exe> [args...]       run any Windows exe in the runner prefix (e.g. winecfg, cmd.exe)
          version                   the launcher's version
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        try
        {
            using var cts = new CancellationTokenSource();
            var core = new LauncherCore();
            foreach (var w in core.Catalog.Warnings) Console.Error.WriteLine("[!!] " + w);

            switch (args[0])
            {
                case "version":
                    Console.WriteLine(AppInfo.Version);
                    return 0;
                case "list":
                    return List(core);
                case "check":
                    return await CheckAsync(core);
                case "update":
                    return await UpdateAsync(core, Runner(core, args), cts.Token);
                case "build":
                    return await BuildAsync(core, Runner(core, args), args.Contains("--accept-xwin-license"), cts.Token);
                case "plan":
                    return Plan(core, Runner(core, args));
                case "launch":
                    return await LaunchAsync(core, Runner(core, args), Seconds(args));
                case "run":
                    if (args.Length < 2) throw new ArgumentException("run needs an exe.");
                    return await RunExeAsync(core, args[1], args[2..]);
                default:
                    Console.Error.WriteLine($"Unknown command \"{args[0]}\".");
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Console.Error.WriteLine("[!!] " + ex.Message);
            return 2;
        }
    }

    private static RunnerProfile Runner(LauncherCore core, string[] args)
    {
        if (args.Length < 2) throw new ArgumentException($"{args[0]} needs a runner id (see \"list\").");
        return core.Catalog.Find(args[1]) ?? throw new ArgumentException($"No runner with id \"{args[1]}\" (see \"list\").");
    }

    private static int? Seconds(string[] args)
    {
        var i = Array.IndexOf(args, "--seconds");
        if (i < 0) return null;
        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out var s) || s <= 0)
            throw new ArgumentException("--seconds needs a positive number.");
        return s;
    }

    private static void Log(string line) => Console.WriteLine(TerminalText.StripControlSequences(line));

    private static int List(LauncherCore core)
    {
        foreach (var p in core.Catalog.Profiles)
        {
            var info = core.Catalog.InfoFor(p);
            var state = info.Prebuilt ? "download"
                : info.RecipeMissing ? "no Linux build recipe"
                : core.Runners.IsInstalled(p) ? "built"
                : LinuxRunnerService.HasSource(p) ? "source only" : "not installed";
            Console.WriteLine($"{p.Id,-14} {p.Name,-32} {state,-22} {(info.Prebuilt ? "" : info.Target)}");
            if (!info.Prebuilt && !string.IsNullOrEmpty(p.GitUrl)) Console.WriteLine($"{"",-14} {p.GitUrl}");
            if (!info.Prebuilt && p.Exe.Length > 0) Console.WriteLine($"{"",-14} exe: {p.Exe}");
            foreach (var c in info.Untranslated) Console.WriteLine($"{"",-14} untranslated: {c}");
        }
        return 0;
    }

    private static async Task<int> CheckAsync(LauncherCore core)
    {
        Console.WriteLine($"Americas Launcher {AppInfo.Version}, data in {Paths.Root}");
        Console.WriteLine($"Distribution family: {ToolchainService.DetectDistro()}");
        Console.WriteLine();
        var missing = 0;
        foreach (var t in await ToolchainService.CheckAllAsync())
        {
            var mark = t.Path != null ? "[ok]" : t.Required ? "[!!]" : "[--]";
            if (t.Path == null && t.Required) missing++;
            Console.WriteLine($"{mark} {t.Command,-24} {(t.Path != null ? t.Version : "missing: " + t.InstallHint)}");
        }

        Console.WriteLine();
        var (driver, mesh) = await ToolchainService.GpuDriverAsync();
        Console.WriteLine($"Vulkan driver: {(driver.Length > 0 ? driver : "unknown (vulkaninfo missing or failed)")}" +
                          (mesh == null ? "" : mesh.Value ? ", VK_EXT_mesh_shader: yes" : ", VK_EXT_mesh_shader: NO"));

        Console.WriteLine();
        Console.WriteLine($"Proton backend: {core.Linux.Backend}, default Proton: {core.Linux.DefaultProton}");
        if (core.ProtonBuilds.Count == 0) Console.WriteLine("No Proton builds found in Steam's folders.");
        foreach (var b in core.ProtonBuilds) Console.WriteLine($"  {b.Name,-28} {b.Dir}");
        Console.WriteLine($"Prefix: {core.Linux.PrefixFor("default")}");
        Console.WriteLine($"Game: {(string.IsNullOrEmpty(core.Config.GameExe) ? "(not set)" : core.Config.GameExe)}");
        if (core.GamePathProblem() is { } problem) Console.WriteLine("  " + problem);
        return missing == 0 ? 0 : 1;
    }

    private static async Task<int> UpdateAsync(LauncherCore core, RunnerProfile p, CancellationToken ct)
    {
        if (core.Catalog.InfoFor(p).Prebuilt)
            throw new InvalidOperationException($"{p.Name} is a download, not a source; use the window to install it.");
        var ok = await core.Runners.UpdateSourceAsync(p, Log, reviewStep: false, ct);
        return ok ? 0 : 1;
    }

    private static async Task<int> BuildAsync(LauncherCore core, RunnerProfile p, bool acceptLicense, CancellationToken ct)
    {
        if (acceptLicense && !core.Linux.XwinLicenseAccepted)
        {
            core.Linux.XwinLicenseAccepted = true;
            core.SaveLinux();
        }
        var ok = await core.Runners.BuildAsync(p, core.Catalog.InfoFor(p), core.Config, core.Linux, Log, ct);
        if (ok) core.SaveConfig();
        return ok ? 0 : 1;
    }

    private static int Plan(LauncherCore core, RunnerProfile p)
    {
        if (core.GamePathProblem() is { } problem) Console.Error.WriteLine("[!!] " + problem);
        var plan = core.Compose(core.RunnerRequest(p), w => Console.Error.WriteLine("[!!] " + w));
        var ctx = core.ContextFor(p.Id);
        var cmd = ProtonLaunchService.ProtonCommand(plan, ctx, core.VisiblePaths());
        foreach (var n in plan.Notes) Console.WriteLine(n);
        Console.WriteLine($"cwd: {cmd.WorkingDirectory}");
        foreach (var (k, v) in cmd.Env.OrderBy(e => e.Key, StringComparer.Ordinal))
            Console.WriteLine(v == null ? $"unset {k}" : $"{k}={v}");
        Console.WriteLine(CommandLine.Join(new[] { cmd.FileName }.Concat(cmd.Args)));
        return 0;
    }

    private static async Task<int> LaunchAsync(LauncherCore core, RunnerProfile p, int? seconds)
    {
        if (core.GamePathProblem() is { } problem) throw new InvalidOperationException(problem);
        if (!core.Runners.IsInstalled(p)) throw new InvalidOperationException($"{p.Name} is not built yet (\"build {p.Id}\").");
        var plan = core.Compose(core.RunnerRequest(p), w => Console.Error.WriteLine("[!!] " + w));
        return await StartAndWaitAsync(core, p.Id, plan, seconds);
    }

    private static async Task<int> RunExeAsync(LauncherCore core, string exe, string[] args)
    {
        // A bare name (winecfg, cmd.exe, regedit) is found by Wine on its own path.
        var exePath = File.Exists(exe) ? Path.GetFullPath(exe) : exe;
        var plan = new LaunchPlan
        {
            Exe = exePath,
            Args = args.ToList(),
            Env = new Dictionary<string, string?>(),
            WorkingDirectory = File.Exists(exe) ? Path.GetDirectoryName(exePath)! : core.Home,
            LogFile = Path.Combine(Paths.Root, "logs", "cli-run.log"),
        };
        return await StartAndWaitAsync(core, "default", plan, null);
    }

    private static async Task<int> StartAndWaitAsync(LauncherCore core, string runnerId, LaunchPlan plan, int? seconds)
    {
        var ctx = core.ContextFor(runnerId);
        var exited = new TaskCompletionSource();
        var game = core.Launcher.Start(plan, ctx, Log, () => exited.TrySetResult(), core.VisiblePaths());

        var stopRequested = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopRequested.TrySetResult(); };

        // Lines typed in the terminal go to the game, like the log's input box.
        _ = Task.Run(() =>
        {
            try
            {
                while (Console.In.ReadLine() is { } line) game.SendInput(line);
            }
            catch { /* no terminal */ }
        });

        var waits = new List<Task> { exited.Task, stopRequested.Task };
        if (seconds != null) waits.Add(Task.Delay(TimeSpan.FromSeconds(seconds.Value)));
        var first = await Task.WhenAny(waits);
        if (first != exited.Task)
        {
            Log("Stopping...");
            var leftovers = await game.StopAsync(Log);
            await Task.WhenAny(exited.Task, Task.Delay(3000));
            Log(leftovers == 0 ? "Stopped." : $"Stopped ({leftovers} leftover process(es) killed).");
        }
        return 0;
    }
}
