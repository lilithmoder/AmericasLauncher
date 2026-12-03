// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

public enum DistroFamily { Arch, Fedora, Debian, Other }

/// <summary>One host tool as Settings > System check shows it.</summary>
public sealed record ToolStatus(
    string Name, string Command, bool Found, string? Path, string Version, bool Required, string Purpose, string InstallHint);

/// <summary>
/// The host tools the Linux build needs (in place of winget and Visual Studio on Windows). Nothing is installed with
/// sudo: tools that live in your user account (cargo-xwin, rustup targets) are installed on request, and for the rest
/// the command for your distribution is shown.
/// </summary>
public static class ToolchainService
{
    /// <summary>
    /// A launcher started from a desktop file or an AppImage does not read your shell's startup files, so rustup's
    /// ~/.cargo/bin and ~/.local/bin are often missing from PATH: they are added here, first.
    /// </summary>
    public static void PreparePath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var cargoHome = Environment.GetEnvironmentVariable("CARGO_HOME");
        var extra = new[]
        {
            string.IsNullOrWhiteSpace(cargoHome) ? System.IO.Path.Combine(home, ".cargo", "bin") : System.IO.Path.Combine(cargoHome, "bin"),
            System.IO.Path.Combine(home, ".local", "bin")
        };
        var path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
        var parts = path.Split(':', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var dir in extra.Reverse())
        {
            if (Directory.Exists(dir) && !parts.Contains(dir)) parts.Insert(0, dir);
        }
        Environment.SetEnvironmentVariable("PATH", string.Join(':', parts));
    }

    /// <summary>
    /// Variables an AppImage sets for itself that must not reach git, cargo, umu or Proton (a stray LD_LIBRARY_PATH
    /// breaks the Steam Linux Runtime). Removed from the launcher's own environment at startup, so every child
    /// process starts clean.
    /// </summary>
    public static readonly string[] AppImageVariables = ["LD_LIBRARY_PATH", "LD_PRELOAD", "APPDIR", "APPIMAGE", "ARGV0", "OWD"];

    public static void CleanEnvironment()
    {
        foreach (var name in AppImageVariables) Environment.SetEnvironmentVariable(name, null);
    }

    /// <summary>The full path of a command found on PATH, or null.</summary>
    public static string? Which(string command)
    {
        if (command.Contains('/')) return File.Exists(command) ? command : null;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = System.IO.Path.Combine(dir, command);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static DistroFamily DetectDistro(string osRelease = "/etc/os-release")
    {
        try
        {
            var text = File.Exists(osRelease) ? File.ReadAllText(osRelease) : "";
            var ids = string.Join(' ', text.Split('\n')
                .Where(l => l.StartsWith("ID=", StringComparison.Ordinal) || l.StartsWith("ID_LIKE=", StringComparison.Ordinal))
                .Select(l => l[(l.IndexOf('=') + 1)..].Trim('"', ' ')));
            if (ids.Contains("arch")) return DistroFamily.Arch;            // Arch, CachyOS, EndeavourOS, Manjaro
            if (ids.Contains("fedora") || ids.Contains("rhel")) return DistroFamily.Fedora;
            if (ids.Contains("debian") || ids.Contains("ubuntu")) return DistroFamily.Debian;
        }
        catch { /* unknown */ }
        return DistroFamily.Other;
    }

    private static readonly DistroFamily Distro = DetectDistro();

    /// <summary>What to run to get a missing command, for the system's distribution.</summary>
    public static string InstallHint(string command, DistroFamily? distro = null)
    {
        var d = distro ?? Distro;
        string Pkg(string arch, string fedora, string debian) => d switch
        {
            DistroFamily.Arch => $"sudo pacman -S --needed {arch}",
            DistroFamily.Fedora => $"sudo dnf install {fedora}",
            DistroFamily.Debian => $"sudo apt install {debian}",
            _ => $"install the package that provides '{command}'"
        };
        return command switch
        {
            "git" => Pkg("git", "git", "git"),
            "rustup" or "cargo" => Pkg("rustup", "rustup", "rustup") + "  (then: rustup default stable)",
            "cargo-xwin" => "cargo install --locked cargo-xwin  (the launcher can do this for you)",
            "clang" => Pkg("clang", "clang", "clang"),
            "lld-link" => Pkg("lld", "lld", "lld"),
            "x86_64-w64-mingw32-gcc" => Pkg("mingw-w64-gcc", "mingw64-gcc", "gcc-mingw-w64-x86-64"),
            "umu-run" => d == DistroFamily.Debian
                ? "install the .deb from github.com/Open-Wine-Components/umu-launcher/releases"
                : Pkg("umu-launcher", "umu-launcher", "umu-launcher"),
            "setsid" or "xdg-open" => Pkg(command == "setsid" ? "util-linux" : "xdg-utils",
                command == "setsid" ? "util-linux" : "xdg-utils", command == "setsid" ? "util-linux" : "xdg-utils"),
            "vulkaninfo" => Pkg("vulkan-tools", "vulkan-tools", "vulkan-tools"),
            _ => $"install '{command}'"
        };
    }

    private static readonly (string Name, string Command, string VersionArgs, bool Required, string Purpose)[] Tools =
    [
        ("Git", "git", "--version", true, "downloads runner sources"),
        ("rustup", "rustup", "--version", true, "Rust toolchains and the Windows targets"),
        ("cargo", "cargo", "--version", true, "builds the runners"),
        ("cargo-xwin", "cargo-xwin", "--version", true, "cross-compiles runners for Windows (MSVC target)"),
        ("clang", "clang", "--version", true, "C/C++ parts of runners (as clang-cl)"),
        ("lld", "lld-link", "--version", true, "links the Windows exes"),
        ("umu-launcher", "umu-run", "--version", false, "runs Proton in the Steam Linux Runtime (default backend)"),
        ("setsid", "setsid", "--version", true, "lets Stop Game end the whole game process group"),
        ("xdg-open", "xdg-open", "--version", false, "opens folders and links"),
        ("MinGW-w64 GCC", "x86_64-w64-mingw32-gcc", "--version", false, "only for runners set to the -gnu target"),
        ("vulkaninfo", "vulkaninfo", "--summary", false, "shows the GPU driver below"),
    ];

    public static async Task<List<ToolStatus>> CheckAllAsync(CancellationToken ct = default)
    {
        var list = new List<ToolStatus>();
        foreach (var t in Tools)
        {
            var path = Which(t.Command);
            var version = "";
            if (path != null && t.Command != "vulkaninfo")
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                try { version = FirstLine(await ProcessRunner.RunAndCaptureAsync(path, t.VersionArgs, null, cts.Token)); }
                catch { /* shown without a version */ }
            }
            list.Add(new ToolStatus(t.Name, t.Command, path != null, path, version, t.Required, t.Purpose, InstallHint(t.Command)));
        }
        return list;
    }

    /// <summary>The Vulkan driver name and whether it offers mesh shaders, from vulkaninfo (empty when unknown).</summary>
    public static async Task<(string Driver, bool? MeshShaders)> GpuDriverAsync(CancellationToken ct = default)
    {
        var vk = Which("vulkaninfo");
        if (vk == null) return ("", null);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var summary = await ProcessRunner.RunAndCaptureAsync(vk, "--summary", null, cts.Token);
        var driver = summary.Split('\n').Select(l => l.Trim())
            .Where(l => l.StartsWith("driverName", StringComparison.Ordinal))
            .Select(l => l[(l.IndexOf('=') + 1)..].Trim())
            .FirstOrDefault() ?? "";
        var full = await ProcessRunner.RunAndCaptureAsync(vk, "", null, cts.Token);
        bool? mesh = full.Length == 0 ? null : full.Contains("VK_EXT_mesh_shader", StringComparison.Ordinal);
        return (driver, mesh);
    }

    private static string FirstLine(string text) => text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";

    public static bool IsAvailable(Dependency d) =>
        d.Check.StartsWith("command:", StringComparison.Ordinal) && Which(d.Check["command:".Length..]) != null;

    /// <summary>
    /// Makes sure a runner's dependency is there. cargo-xwin is installed into your account with cargo; for anything
    /// else the install command is written to the log and false is returned.
    /// </summary>
    public static async Task<bool> EnsureAsync(Dependency d, Action<string> log, CancellationToken ct = default)
    {
        if (IsAvailable(d))
        {
            log($"[ok] {d.Name} found.");
            return true;
        }

        var command = d.Check.StartsWith("command:", StringComparison.Ordinal) ? d.Check["command:".Length..] : d.Check;
        if (command == "cargo-xwin" && Which("cargo") is { } cargo)
        {
            log("[..] cargo-xwin is missing: installing it into your account with 'cargo install --locked cargo-xwin' (a few minutes)...");
            var code = await ProcessRunner.RunAsync(cargo, "install --locked cargo-xwin", null, log, ct);
            if (code == 0 && IsAvailable(d))
            {
                log("[ok] cargo-xwin installed.");
                return true;
            }
            log("[!!] cargo-xwin could not be installed (see above).");
            return false;
        }

        log($"[!!] {d.Name} is missing. Install it with: {InstallHint(command)}");
        log("     Then press the button again. (The launcher never runs sudo itself.)");
        return false;
    }
}
