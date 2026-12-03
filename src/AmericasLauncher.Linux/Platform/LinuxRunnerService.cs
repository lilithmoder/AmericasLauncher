// SPDX-License-Identifier: GPL-3.0-only
// The git half of this class is RunnerService (src/AmericasLauncher/Services/RunnerService.cs, upstream commit
// c54dde9) as it is; only BuildAsync and the process helpers are Linux-specific.
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

public enum UpdateStatus { NotInstalled, UpToDate, UpdateAvailable, Unknown }

/// <summary>Downloads a runner's source with git and cross-compiles it for Windows on Linux.</summary>
public sealed class LinuxRunnerService
{
    public static string CustomRunnersRoot { get; set; } = "";

    public static string EffectiveRunnersRoot =>
        !string.IsNullOrWhiteSpace(CustomRunnersRoot) ? CustomRunnersRoot : Paths.Root;

    public static string SourceDir(RunnerProfile p) => Path.Combine(EffectiveRunnersRoot, "sources", p.Id);

    public static string ExePath(RunnerProfile p) => Path.Combine(SourceDir(p), p.Exe);

    public static long GetDirectorySize(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(path, "*", options))
            {
                try { total += new FileInfo(file).Length; } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
        return total;
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var idx = 0;
        while (size >= 1024 && idx < units.Length - 1)
        {
            size /= 1024;
            idx++;
        }
        return $"{size:0.##} {units[idx]}";
    }

    /// <summary>Deletes a folder; symbolic links inside are removed, never followed (a prefix links to "/" as Z:).</summary>
    public static void DeleteDirectorySafe(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists && info.LinkTarget == null) return;
        if (info.LinkTarget != null) { info.Delete(); return; }
        foreach (var entry in info.EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget != null || entry is FileInfo) entry.Delete();
            else DeleteDirectorySafe(entry.FullName);
        }
        info.Delete();
    }

    public bool IsInstalled(RunnerProfile p) => p.Exe.Length > 0 && File.Exists(ExePath(p));

    public static bool HasSource(RunnerProfile p) => Directory.Exists(Path.Combine(SourceDir(p), ".git"));

    public static int KillRunnerProcesses(RunnerProfile p, PrefixLayout prefix)
    {
        var killed = 0;
        foreach (var proc in ProcessTracker.ExeProcesses(prefix, Path.GetFileName(p.Exe)))
            if (ProcessTracker.Signal(proc.Pid, ProcessTracker.SigKill)) killed++;
        return killed;
    }

    public static (TimeSpan Cpu, int Count) GetRunnerCpuTime(RunnerProfile p, PrefixLayout prefix) =>
        ProcessTracker.CpuTime(prefix, Path.GetFileName(p.Exe));

    // ---------------------------------------------------------------- git (as upstream)

    public async Task<string> GetInstalledVersionAsync(RunnerProfile p, CancellationToken ct = default)
    {
        var dir = SourceDir(p);
        if (!Directory.Exists(Path.Combine(dir, ".git"))) return "";
        try { return await GetHeadAsync(dir, ct); }
        catch { return ""; }
    }

    public async Task<UpdateStatus> CheckForUpdateAsync(RunnerProfile p, CancellationToken ct = default, bool sourceOnly = false)
    {
        if (sourceOnly ? !HasSource(p) : !IsInstalled(p)) return UpdateStatus.NotInstalled;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var local = await GetHeadAsync(SourceDir(p), cts.Token, full: true);
            if (local == "") return UpdateStatus.Unknown;
            var remote = await RemoteHeadAsync(p, cts.Token);
            if (remote == "") return UpdateStatus.Unknown;
            return string.Equals(local, remote, StringComparison.OrdinalIgnoreCase) ? UpdateStatus.UpToDate : UpdateStatus.UpdateAvailable;
        }
        catch
        {
            return UpdateStatus.Unknown;
        }
    }

    public async Task<RunnerHealthState> CheckHealthAsync(RunnerProfile p, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(p.GitUrl)) return IsInstalled(p) ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            var lines = new List<string>();
            var code = await ProcessRunner.RunAsync("git", $"ls-remote \"{p.GitUrl}\" HEAD", null,
                s => { lock (lines) lines.Add(s); }, cts.Token);
            if (code != 0) return RunnerHealthState.Broken;
            if (!IsInstalled(p)) return RunnerHealthState.NotInstalled;
            var local = await GetHeadAsync(SourceDir(p), cts.Token, full: true);
            string remote;
            lock (lines) remote = FirstHash(lines);
            if (local != "" && remote != "" && !string.Equals(local, remote, StringComparison.OrdinalIgnoreCase))
                return RunnerHealthState.UpdateAvailable;
            return RunnerHealthState.UpToDate;
        }
        catch
        {
            return IsInstalled(p) ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled;
        }
    }

    private static async Task<string> RemoteHeadAsync(RunnerProfile p, CancellationToken ct)
    {
        var lines = new List<string>();
        var code = await ProcessRunner.RunAsync("git", $"ls-remote \"{p.GitUrl}\" HEAD", null, s => { lock (lines) lines.Add(s); }, ct);
        if (code != 0) return "";
        lock (lines) return FirstHash(lines);
    }

    private static string FirstHash(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length >= 40 && l[..40].All(Uri.IsHexDigit))?[..40] ?? "";

    public async Task<string> GetSourceVersionAsync(RunnerProfile p, CancellationToken ct = default)
    {
        if (!HasSource(p)) return "";
        try { return await GetHeadAsync(SourceDir(p), ct); }
        catch { return ""; }
    }

    /// <summary>Downloads or updates the source with git only; nothing is built (so it can be reviewed first).</summary>
    public async Task<bool> UpdateSourceAsync(RunnerProfile p, Action<string> log, bool reviewStep = true, CancellationToken ct = default)
    {
        var notBuilt = reviewStep ? " Nothing was built." : "";
        if (string.IsNullOrWhiteSpace(p.GitUrl))
        {
            log($"[!!] {p.Name} has no repository URL. For a Custom Runner, set it in Settings > Custom Runners.");
            return false;
        }
        log($"=== {p.Name}: checking git ===");
        if (!await ToolchainService.EnsureAsync(new Dependency { Name = "Git", Check = "command:git" }, log, ct)) return false;

        var dir = SourceDir(p);
        var before = "";
        if (HasSource(p))
        {
            before = await GetHeadAsync(dir, ct, full: true);
            log(reviewStep ? "=== Updating source (download only, nothing is built) ===" : "=== Updating source ===");
            // The remote URL may have changed (runners.linux.json, a Custom Runner URL): follow it.
            await ProcessRunner.RunAsync("git", $"remote set-url origin \"{p.GitUrl}\"", dir, _ => { }, ct);
            if (await ProcessRunner.RunAsync("git", "fetch --prune origin", dir, log, ct) != 0)
            {
                log("[!!] git fetch failed.");
                return false;
            }
            var trackResult = await ProcessRunner.RunAndCaptureAsync("git", "rev-parse --abbrev-ref --symbolic-full-name @{u}", dir, ct);
            var upstream = string.IsNullOrWhiteSpace(trackResult) ? "origin/HEAD" : trackResult.Trim();
            if (await ProcessRunner.RunAsync("git", $"reset --hard {upstream}", dir, log, ct) != 0)
            {
                log("[!!] git reset failed.");
                return false;
            }
        }
        else
        {
            log(reviewStep ? "=== Downloading source (nothing is built) ===" : "=== Downloading source ===");
            if (Directory.Exists(dir)) DeleteDirectorySafe(dir);   // leftover from a failed clone
            Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
            if (await ProcessRunner.RunAsync("git", $"clone --depth 1 \"{p.GitUrl}\" \"{dir}\"", null, log, ct) != 0)
            {
                log("[!!] git clone failed.");
                log("If it says the repository was not found, the runner may have been deleted or the URL is wrong " +
                    "(for a Custom Runner, check the GitHub URL in Settings). The launcher never asks for a GitHub login.");
                return false;
            }
        }

        var after = await GetHeadAsync(dir, ct, full: true);
        var shortAfter = after.Length > 7 ? after[..7] : after;
        if (before == "")
        {
            log($"[ok] Source downloaded ({shortAfter}).{notBuilt}");
        }
        else if (string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
        {
            log($"[ok] Source is already up to date ({shortAfter}). Nothing new was downloaded.");
            return true;
        }
        else
        {
            var shortBefore = before.Length > 7 ? before[..7] : before;
            log($"[ok] Source updated {shortBefore} -> {shortAfter}.{notBuilt} New commits:");
            var commits = await ProcessRunner.RunAndCaptureAsync("git", $"log --oneline --no-decorate -n 30 {before}..{after}", dir, ct);
            foreach (var line in commits.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                log("    " + line.TrimEnd());
            var stat = await ProcessRunner.RunAndCaptureAsync("git", $"diff --shortstat {before} {after}", dir, ct);
            if (!string.IsNullOrWhiteSpace(stat)) log("   " + stat.Trim());
        }

        if (reviewStep) log($"Review the source in {dir}, then click 'Build'.");
        return true;
    }

    public async Task<bool> InstallOrUpdateAsync(
        RunnerProfile p, LinuxRunnerInfo info, AppConfig config, LinuxConfig linux, Action<string> log, CancellationToken ct = default) =>
        await UpdateSourceAsync(p, log, reviewStep: false, ct) && await BuildAsync(p, info, config, linux, log, ct);

    /// <summary>
    /// Builds the source already on disk with the Linux commands (cargo-xwin for the MSVC target). Each command runs
    /// as a bash script in the source folder. Returns true when the exe is there.
    /// </summary>
    public async Task<bool> BuildAsync(
        RunnerProfile p, LinuxRunnerInfo info, AppConfig config, LinuxConfig linux, Action<string> log, CancellationToken ct = default)
    {
        if (info.Prebuilt)
        {
            log($"{p.Name} is downloaded ready-made; there is nothing to build.");
            return IsInstalled(p);
        }
        if (!HasSource(p))
        {
            log($"[!!] {p.Name} has no source yet. Click 'Update Source' first.");
            return false;
        }
        if (info.RecipeMissing)
        {
            log($"[!!] {p.Name}: these build commands have no Linux equivalent, so nothing is run:");
            foreach (var c in info.Untranslated) log("      " + c);
            log($"     Add \"buildCommands\" and \"exe\" for \"{p.Id}\" to {RunnerCatalog.UserOverridePath}.");
            return false;
        }

        log($"=== {p.Name}: checking requirements ===");
        foreach (var dependency in p.Dependencies)
            if (!await ToolchainService.EnsureAsync(dependency, log, ct)) return false;

        var usesXwin = p.BuildCommands.Any(c => c.Contains("cargo xwin", StringComparison.Ordinal));
        if (usesXwin && !linux.XwinLicenseAccepted)
        {
            log("[!!] cargo-xwin downloads Microsoft's C runtime and Windows SDK libraries, which come under Microsoft's licence " +
                "(https://go.microsoft.com/fwlink/?LinkId=2086102). Accept it once (the build asks, or Settings > Build tools), then build again.");
            return false;
        }

        var dir = SourceDir(p);
        var after = await GetHeadAsync(dir, ct);
        if (IsInstalled(p) && config.InstalledVersions.TryGetValue(p.Id, out var built) &&
            string.Equals(built, after, StringComparison.OrdinalIgnoreCase))
        {
            log($"Already built from this source ({after}).");
            return true;
        }

        log($"=== Building {after} from the local source for {info.Target} (this can take several minutes) ===");
        var env = new Dictionary<string, string?>
        {
            ["CARGO_TERM_COLOR"] = "always",
            ["CARGO_TERM_PROGRESS_WHEN"] = "never",
        };
        if (usesXwin) env["XWIN_ACCEPT_LICENSE"] = "1";

        var scriptDir = Path.Combine(Paths.Root, "tmp");
        Directory.CreateDirectory(scriptDir);
        var script = Path.Combine(scriptDir, $"build-{p.Id}.sh");
        foreach (var command in p.BuildCommands)
        {
            log($"> {command}");
            await File.WriteAllTextAsync(script, "#!/usr/bin/env bash\nset -eo pipefail\n" + command + "\n", ct);
            var code = await ProcessRunner.RunAsync("bash", $"\"{script}\"", dir, log, ct, env);
            if (code != 0)
            {
                log($"[!!] Command failed with exit code {code}.");
                if (usesXwin)
                    log("     If a build script calls a Windows tool (dxc.exe, fxc.exe, rc.exe), this runner cannot be built on Linux " +
                        $"as it is; you can try the -gnu target with \"linuxTarget\" in {RunnerCatalog.UserOverridePath}.");
                return false;
            }
        }

        if (!IsInstalled(p))
        {
            log($"[!!] Build finished, but '{p.Exe}' was not found.");
            return false;
        }

        config.InstalledVersions[p.Id] = after;
        log($"[ok] {p.Name} is ready ({after}): {ExePath(p)}");
        return true;
    }

    private static async Task<string> GetHeadAsync(string dir, CancellationToken ct, bool full = false)
    {
        var lines = new List<string>();
        var code = await ProcessRunner.RunAsync("git", full ? "rev-parse HEAD" : "rev-parse --short HEAD", dir,
            s => { lock (lines) lines.Add(s); }, ct);
        lock (lines) return code == 0 ? (lines.FirstOrDefault()?.Trim() ?? "") : "";
    }
}
