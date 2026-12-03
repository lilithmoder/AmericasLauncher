// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Text.RegularExpressions;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

public static class RustTargets
{
    /// <summary>The target upstream builds every runner for; built on Linux with cargo-xwin.</summary>
    public const string Msvc = "x86_64-pc-windows-msvc";

    /// <summary>MinGW target, for forks that document it; built with plain cargo and mingw-w64-gcc.</summary>
    public const string Gnu = "x86_64-pc-windows-gnu";

    public static bool IsMsvc(string target) => target.EndsWith("-msvc", StringComparison.Ordinal);
}

/// <summary>What the Linux build knows about a runner beyond the shared <see cref="RunnerProfile"/>.</summary>
public sealed class LinuxRunnerInfo
{
    public string Target { get; init; } = RustTargets.Msvc;

    /// <summary>"victory" (run "{gameExe}" --execute, --console), "xcl" (run "{gameFolder}", XCL_DEVICE_TYPE) or "none".</summary>
    public string Style { get; init; } = "victory";

    /// <summary>Downloaded as a ready exe (Darner, Leila): never built.</summary>
    public bool Prebuilt { get; init; }

    /// <summary>A build command could not be translated for Linux; the runner needs an entry in runners.linux.json.</summary>
    public bool RecipeMissing { get; init; }

    /// <summary>The upstream commands that could not be translated.</summary>
    public IReadOnlyList<string> Untranslated { get; init; } = Array.Empty<string>();
}

/// <summary>
/// The runners of the Linux build: upstream's runners.json (unchanged, so new runners and recommended settings arrive
/// with upstream merges), then the shipped Data/runners.linux.json, then Paths.Root/runners.linux.json for your own
/// changes. The Windows build commands are translated for Linux (cargo-xwin); a command that cannot be translated
/// marks the runner instead of being run as something else.
/// </summary>
public sealed class RunnerCatalog
{
    public const string DarnerId = "nvidia";
    public const string LeilaId = "leila";
    public const string XclId = "xcl";
    public static readonly string[] CustomIds = ["custom", "custom2", "custom3"];

    private readonly Dictionary<string, LinuxRunnerInfo> _info = new(StringComparer.OrdinalIgnoreCase);

    public List<RunnerProfile> Profiles { get; } = new();

    public static string UserOverridePath => Path.Combine(Paths.Root, "runners.linux.json");

    public static string ShippedOverridePath => Path.Combine(AppContext.BaseDirectory, "Data", "runners.linux.json");

    public LinuxRunnerInfo InfoFor(RunnerProfile p) =>
        _info.TryGetValue(p.Id, out var i) ? i : new LinuxRunnerInfo { Style = "none", Prebuilt = true };

    public RunnerProfile? Find(string id) =>
        Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static bool IsCustom(string id) => CustomIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    /// <summary>Warnings found while loading (an unreadable override file and the like).</summary>
    public List<string> Warnings { get; } = new();

    public static RunnerCatalog Load(AppConfig config, LinuxConfig linux) =>
        Load(ConfigService.LoadProfiles(), config, linux, [ShippedOverridePath, UserOverridePath]);

    public static RunnerCatalog Load(
        List<RunnerProfile> upstream, AppConfig config, LinuxConfig linux, IEnumerable<string> overrideFiles)
    {
        var catalog = new RunnerCatalog();
        var overrides = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in overrideFiles)
            ReadOverrides(file, overrides, catalog.Warnings);

        var profiles = new List<RunnerProfile>(upstream);
        // Runners that only an override file has (it gives at least a name and a gitUrl or exe).
        foreach (var (id, element) in overrides)
        {
            if (profiles.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
            if (!element.TryGetProperty("name", out _)) continue;
            try
            {
                var added = element.Deserialize<RunnerProfile>() ?? new RunnerProfile();
                added.Id = id;
                profiles.Add(added);
            }
            catch (Exception ex) { catalog.Warnings.Add($"runners.linux.json: {id}: {ex.Message}"); }
        }

        foreach (var p in profiles)
        {
            overrides.TryGetValue(p.Id, out var ov);
            catalog._info[p.Id] = Apply(p, ov.ValueKind == JsonValueKind.Object ? ov : null, config, linux);
            catalog.Profiles.Add(p);
        }
        return catalog;
    }

    private static void ReadOverrides(string file, Dictionary<string, JsonElement> into, List<string> warnings)
    {
        try
        {
            if (!File.Exists(file)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!doc.RootElement.TryGetProperty("runners", out var runners) || runners.ValueKind != JsonValueKind.Object) return;
            foreach (var r in runners.EnumerateObject())
            {
                if (r.Value.ValueKind != JsonValueKind.Object) continue;
                // A later file adds to (and wins over) an earlier one, field by field.
                if (into.TryGetValue(r.Name, out var earlier))
                    into[r.Name] = Merge(earlier, r.Value);
                else
                    into[r.Name] = r.Value.Clone();
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"{file} could not be read: {ex.Message}");
        }
    }

    private static JsonElement Merge(JsonElement a, JsonElement b)
    {
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in a.EnumerateObject()) dict[p.Name] = p.Value;
        foreach (var p in b.EnumerateObject()) dict[p.Name] = p.Value;
        return JsonSerializer.SerializeToElement(dict);
    }

    private static string? Text(JsonElement? e, string name) =>
        e is { } el && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static List<string>? List(JsonElement? e, string name) =>
        e is { } el && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : null;

    /// <summary>Applies the override, the Custom Runner settings and the Linux translation to one profile.</summary>
    private static LinuxRunnerInfo Apply(RunnerProfile p, JsonElement? ov, AppConfig config, LinuxConfig linux)
    {
        if (Text(ov, "gitUrl") is { } url) p.GitUrl = url;
        if (Text(ov, "launchArgs") is { } la) p.LaunchArgs = la;
        if (Text(ov, "notes") is { } notes) p.Notes = notes;
        if (Text(ov, "name") is { } name) p.Name = name;

        var target = Text(ov, "linuxTarget") ?? RustTargets.Msvc;
        var style = Text(ov, "style") ?? (string.Equals(p.Id, XclId, StringComparison.OrdinalIgnoreCase) ? "xcl" : "victory");
        List<string> sourceCommands = p.BuildCommands;
        var exe = p.Exe;

        if (IsCustom(p.Id))
        {
            p.GitUrl = p.Id.ToLowerInvariant() switch
            {
                "custom2" => config.CustomRunner2GitUrl,
                "custom3" => config.CustomRunner3GitUrl,
                _ => config.CustomRunnerGitUrl
            };
            if (config.CustomRunnerNames.TryGetValue(p.Id, out var custom) && !string.IsNullOrWhiteSpace(custom)) p.Name = custom;
            var c = linux.Custom(p.Id);
            style = c.Style == "xcl" ? "xcl" : "victory";
            if (!string.IsNullOrWhiteSpace(c.Target)) target = c.Target.Trim();
            var pkg = string.IsNullOrWhiteSpace(c.Package) ? "--workspace" : "-p " + c.Package.Trim();
            sourceCommands = [$"cargo build --release {pkg}"];
            p.LaunchArgs = style == "xcl" ? "run \"{gameFolder}\"" : "run \"{gameExe}\" --execute";
            exe = string.IsNullOrWhiteSpace(c.Exe) ? $"target/release/{(style == "xcl" ? "xcl" : "victory")}.exe" : c.Exe.Trim();
        }

        var prebuilt = string.Equals(p.Id, DarnerId, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(p.Id, LeilaId, StringComparison.OrdinalIgnoreCase);
        if (prebuilt)
        {
            p.BuildCommands = new List<string>();
            p.Dependencies = new List<Dependency>();
            return new LinuxRunnerInfo { Target = target, Style = style == "xcl" ? "xcl" : "victory", Prebuilt = true };
        }

        var explicitCommands = List(ov, "buildCommands");
        var explicitExe = Text(ov, "exe");
        List<string> commands;
        var untranslated = new List<string>();
        if (explicitCommands != null)
        {
            commands = explicitCommands;   // already Linux commands: used as written
        }
        else
        {
            commands = TranslateCommands(sourceCommands, target, untranslated);
        }
        p.BuildCommands = commands;
        p.Exe = explicitExe ?? TranslateExe(exe, target);
        p.Dependencies = LinuxDependencies(commands, target);

        return new LinuxRunnerInfo
        {
            Target = target,
            Style = style,
            RecipeMissing = untranslated.Count > 0,
            Untranslated = untranslated
        };
    }

    private static readonly Regex RustupToolchain = new(@"^rustup\s+toolchain\s+install\b", RegexOptions.CultureInvariant);
    private static readonly Regex CargoBuild = new(@"^cargo\s+(?:\+\S+\s+)?build\b(?<rest>.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex TargetArg = new(@"\s--target(?:\s+|=)\S+", RegexOptions.CultureInvariant);

    /// <summary>
    /// Upstream's Windows build commands as Linux commands: "rustup toolchain install ...-msvc" becomes
    /// "rustup target add &lt;target&gt;" and "cargo [+toolchain] build ARGS" becomes "cargo xwin build --target
    /// &lt;target&gt; ARGS" (plain cargo for a -gnu target). Anything else is not run: it goes to
    /// <paramref name="untranslated"/>.
    /// </summary>
    public static List<string> TranslateCommands(IEnumerable<string> commands, string target, List<string> untranslated)
    {
        var result = new List<string>();
        var addTarget = $"rustup target add {target}";
        foreach (var raw in commands)
        {
            var cmd = raw.Trim();
            if (cmd.Length == 0) continue;
            if (RustupToolchain.IsMatch(cmd))
            {
                if (!result.Contains(addTarget)) result.Add(addTarget);
                continue;
            }
            var m = CargoBuild.Match(cmd);
            if (m.Success)
            {
                var rest = TargetArg.Replace(" " + m.Groups["rest"].Value.Trim(), "").TrimEnd();
                if (!result.Contains(addTarget)) result.Add(addTarget);
                result.Add(RustTargets.IsMsvc(target)
                    ? $"cargo xwin build --target {target}{rest}"
                    : $"cargo build --target {target}{rest}");
                continue;
            }
            untranslated.Add(cmd);
        }
        return result;
    }

    /// <summary>target\release\x.exe -> target/&lt;target&gt;/release/x.exe; other paths only get forward slashes.</summary>
    public static string TranslateExe(string exe, string target)
    {
        var e = (exe ?? "").Replace('\\', '/');
        foreach (var profile in new[] { "release", "debug" })
        {
            var prefix = $"target/{profile}/";
            if (e.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return $"target/{target}/{profile}/" + e[prefix.Length..];
        }
        return e;
    }

    /// <summary>The host tools the translated commands need ("command:x" checks, as upstream's format).</summary>
    public static List<Dependency> LinuxDependencies(IReadOnlyCollection<string> commands, string target)
    {
        var deps = new List<Dependency> { new() { Name = "Git", Check = "command:git" } };
        if (!commands.Any(c => c.StartsWith("cargo", StringComparison.Ordinal) || c.StartsWith("rustup", StringComparison.Ordinal)))
            return deps;
        deps.Add(new Dependency { Name = "Rust (rustup)", Check = "command:rustup" });
        deps.Add(new Dependency { Name = "cargo", Check = "command:cargo" });
        if (RustTargets.IsMsvc(target))
        {
            deps.Add(new Dependency { Name = "cargo-xwin", Check = "command:cargo-xwin" });
            deps.Add(new Dependency { Name = "clang", Check = "command:clang" });
            deps.Add(new Dependency { Name = "lld (lld-link)", Check = "command:lld-link" });
        }
        else
        {
            deps.Add(new Dependency { Name = "MinGW-w64 GCC", Check = "command:x86_64-w64-mingw32-gcc" });
        }
        return deps;
    }
}
