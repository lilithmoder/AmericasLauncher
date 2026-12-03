// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Text.Json.Serialization;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

/// <summary>How runner exes are started under Proton.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtonBackend
{
    /// <summary>umu-run: Proton inside the Steam Linux Runtime container (the default).</summary>
    Umu,

    /// <summary>Proton's own "proton" script, without the runtime container (no umu needed).</summary>
    ProtonScript
}

/// <summary>A Custom Runner slot's Linux settings: how its repository is built and started.</summary>
public sealed class CustomRunnerLinux
{
    /// <summary>"victory" (run "{gameExe}" --execute) or "xcl" (run "{gameFolder}").</summary>
    public string Style { get; set; } = "victory";

    /// <summary>Exe path inside the source folder; empty = target/&lt;target&gt;/release/victory.exe or xcl.exe.</summary>
    public string Exe { get; set; } = "";

    /// <summary>cargo package to build (-p); empty = the whole workspace.</summary>
    public string Package { get; set; } = "";

    /// <summary>Rust target; empty = x86_64-pc-windows-msvc (built with cargo-xwin).</summary>
    public string Target { get; set; } = "";
}

/// <summary>
/// Settings only the Linux build has, kept in linux.json next to config.json, so the shared AppConfig (and the
/// Windows launcher's config format) stays as it is.
/// </summary>
public sealed class LinuxConfig
{
    public const string DefaultUmuProton = "GE-Proton";

    public ProtonBackend Backend { get; set; } = ProtonBackend.Umu;

    /// <summary>A Proton folder, or (umu only) a name umu downloads itself, such as "GE-Proton".</summary>
    public string DefaultProton { get; set; } = DefaultUmuProton;

    /// <summary>Runner id -> Proton for that runner (empty or missing = <see cref="DefaultProton"/>).</summary>
    public Dictionary<string, string> RunnerProton { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The Wine prefix; empty = Paths.Root/prefixes/default.</summary>
    public string PrefixDir { get; set; } = "";

    /// <summary>One prefix per runner (prefixes/&lt;id&gt;) instead of one shared prefix.</summary>
    public bool PerRunnerPrefix { get; set; }

    /// <summary>umu's GAMEID: umu-default applies no game fixes.</summary>
    public string GameId { get; set; } = "umu-default";

    /// <summary>The Microsoft CRT / Windows SDK licence that cargo-xwin downloads was accepted in the launcher.</summary>
    public bool XwinLicenseAccepted { get; set; }

    /// <summary>Environment for every runner, under the recommended settings and your Launch Options.</summary>
    public Dictionary<string, string> ProtonEnv { get; set; } = new(StringComparer.Ordinal)
    {
        ["PROTON_ENABLE_NVAPI"] = "1",
        ["__GL_SHADER_DISK_CACHE_SKIP_CLEANUP"] = "1",
    };

    /// <summary>Custom Runner id (custom, custom2, custom3) -> how it is built and started.</summary>
    public Dictionary<string, CustomRunnerLinux> CustomRunners { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string ProtonFor(string runnerId) =>
        RunnerProton.TryGetValue(runnerId, out var p) && !string.IsNullOrWhiteSpace(p) ? p : DefaultProton;

    public CustomRunnerLinux Custom(string id)
    {
        if (!CustomRunners.TryGetValue(id, out var c)) CustomRunners[id] = c = new CustomRunnerLinux();
        return c;
    }

    /// <summary>The Wine prefix a runner uses.</summary>
    public string PrefixFor(string runnerId)
    {
        if (PerRunnerPrefix) return Path.Combine(Paths.Root, "prefixes", runnerId);
        return string.IsNullOrWhiteSpace(PrefixDir) ? Path.Combine(Paths.Root, "prefixes", "default") : PrefixDir;
    }
}

public static class LinuxConfigService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(Paths.Root, "linux.json");

    public static LinuxConfig Load() => Load(FilePath);

    public static LinuxConfig Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<LinuxConfig>(File.ReadAllText(path), Options) is { } c)
            {
                // The serializer makes plain dictionaries; runner ids are compared without case everywhere else.
                c.RunnerProton = new(c.RunnerProton ?? new(), StringComparer.OrdinalIgnoreCase);
                c.CustomRunners = new(c.CustomRunners ?? new(), StringComparer.OrdinalIgnoreCase);
                c.ProtonEnv ??= new();
                return c;
            }
        }
        catch (JsonException)
        {
            // A damaged file is kept aside, as LaunchOptionsStore does, and the defaults are used.
            try { File.Move(path, $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}"); } catch { /* best effort */ }
        }
        return new LinuxConfig();
    }

    public static void Save(LinuxConfig config) => Save(config, FilePath);

    public static void Save(LinuxConfig config, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, Options));
        File.Move(temp, path, overwrite: true);
    }
}
