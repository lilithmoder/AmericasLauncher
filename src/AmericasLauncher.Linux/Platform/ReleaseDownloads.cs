// SPDX-License-Identifier: GPL-3.0-only
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AmericasLauncher.Services;

namespace AmericasLauncher.Linux.Platform;

public sealed record ReleaseAsset(string Name, string Url, long Size, string? Sha256);

public sealed record Release(string Tag, string Name, bool Draft, IReadOnlyList<ReleaseAsset> Assets)
{
    public ReleaseAsset? Asset(string name) =>
        Assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The ready-made downloads: Darner (darner.exe, listed in upstream's link-for-darner/link.txt), Leila (leila.exe from
/// its GitHub releases), FoxHound (a zip from its GitHub releases) and, for XCL, Microsoft's DirectX Shader Compiler.
/// Moved here from the Windows MainWindow partials; the sources and rules are the same.
/// </summary>
public static partial class ReleaseDownloads
{
    public const string DarnerSite = "https://codefloe.com";
    public const string DarnerRepo = "TrustNo1/Darner";

    /// <summary>Upstream's list of Darner versions (the GitHub API, not the raw CDN, so a new line shows at once).</summary>
    public const string DarnerLinkFile =
        "https://api.github.com/repos/isaac-btw/americaslauncher/contents/link-for-darner/link.txt?ref=main";

    public const string LeilaRepo = "tshadofr/Leila";
    public const string LeilaExeName = "leila.exe";

    public const string FoxHoundRepo = "readmet3xt-lab/foxhound";
    public const string FoxHoundAsset = "foxhound-windows-x64.zip";
    public const string FoxHoundExeName = "Foxhound.exe";

    public const string DxcRepo = "microsoft/DirectXShaderCompiler";
    public static readonly string[] DxcDlls = ["dxcompiler.dll", "dxil.dll"];

    /// <summary>SHA-256 of leila.exe per tag, from the release notes (as the Windows launcher has it).</summary>
    public static readonly IReadOnlyDictionary<string, string> LeilaSha256 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["v1.0.0"] = "c79e0264a17807e407ba15d8a8f05d6329b3418352e32e7afc8fcea902190b08",
    };

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"AmericasLauncher/{AppInfo.Version}");
        return client;
    }

    // ---------------------------------------------------------------- Darner

    [GeneratedRegex(@"Darner\s+(\S+)\s*=\s*(https?://\S+)")]
    private static partial Regex DarnerLine();

    /// <summary>Every "Darner &lt;tag&gt; = &lt;url&gt;" line, newest tag first.</summary>
    public static List<(string Tag, string Url)> ParseDarnerLinks(string text)
    {
        var list = DarnerLine().Matches(text).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        list.Sort((a, b) => CompareTags(b.Item1, a.Item1));
        return list;
    }

    public static async Task<List<(string Tag, string Url)>> DarnerLinksAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, DarnerLinkFile);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.raw"));
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var list = ParseDarnerLinks(await resp.Content.ReadAsStringAsync(ct));
        if (list.Count == 0) throw new InvalidOperationException("link.txt has no Darner download link.");
        return list;
    }

    public static string DarnerFallbackUrl(string tag) => $"{DarnerSite}/{DarnerRepo}/releases/download/{tag}/darner.exe";

    /// <summary>Compares tags by the numbers in them (v2026.12.02.10 is newer than v2026.12.02.9).</summary>
    public static int CompareTags(string a, string b)
    {
        static long[] Numbers(string t) => Regex.Matches(t, @"\d+").Select(m => long.TryParse(m.Value, out var n) ? n : 0).ToArray();
        var x = Numbers(a);
        var y = Numbers(b);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var xi = i < x.Length ? x[i] : 0;
            var yi = i < y.Length ? y[i] : 0;
            if (xi != yi) return xi.CompareTo(yi);
        }
        return 0;
    }

    // ---------------------------------------------------------------- GitHub releases

    public static List<Release> ParseReleases(string json)
    {
        var list = new List<Release>();
        using var doc = JsonDocument.Parse(json);
        IEnumerable<JsonElement> items = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray()
            : new[] { doc.RootElement };
        foreach (var rel in items)
        {
            if (rel.ValueKind != JsonValueKind.Object) continue;
            var assets = new List<ReleaseAsset>();
            if (rel.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in a.EnumerateArray())
                {
                    var digest = Str(asset, "digest");
                    assets.Add(new ReleaseAsset(
                        Str(asset, "name"), Str(asset, "browser_download_url"),
                        asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var size) ? size : 0,
                        digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null));
                }
            }
            var tag = Str(rel, "tag_name");
            if (tag.Length == 0) continue;
            list.Add(new Release(tag, Str(rel, "name") is { Length: > 0 } n ? n : tag,
                rel.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True, assets));
        }
        return list;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>The non-draft releases of a GitHub repository, newest first.</summary>
    public static async Task<List<Release>> GitHubReleasesAsync(string repo, int perPage = 30, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases?per_page={perPage}");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return ParseReleases(await resp.Content.ReadAsStringAsync(ct)).Where(r => !r.Draft).ToList();
    }

    // ---------------------------------------------------------------- downloads

    /// <summary>
    /// Downloads to "&lt;target&gt;.part" and moves it into place. With <paramref name="sha256"/> the file is kept only
    /// if it matches. Returns the SHA-256 of what was downloaded.
    /// </summary>
    public static async Task<string> DownloadAsync(
        string url, string target, Action<string>? progress, string? sha256, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + ".part";
        try
        {
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long done = 0;
                var lastShown = DateTime.MinValue;
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    done += n;
                    if (progress != null && DateTime.UtcNow - lastShown > TimeSpan.FromMilliseconds(500))
                    {
                        lastShown = DateTime.UtcNow;
                        progress(total > 0 ? $"{done * 100 / total}%" : $"{done / 1048576} MB");
                    }
                }
            }
            return Keep(part, target, sha256);
        }
        catch
        {
            try { File.Delete(part); } catch { /* ignore */ }
            throw;
        }
    }

    /// <summary>Moves a finished download into place when its SHA-256 matches (or none is expected); returns the hash.</summary>
    internal static string Keep(string part, string target, string? sha256)
    {
        var hash = FileSha256(part);
        if (!string.IsNullOrEmpty(sha256) && !string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 mismatch: expected {sha256}, got {hash}. The file was not kept.");
        File.Move(part, target, overwrite: true);
        return hash;
    }

    public static string FileSha256(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    }

    /// <summary>
    /// Downloads and unpacks the newest FoxHound zip into <paramref name="dir"/> (replacing what is there). A zip that
    /// wraps everything in one folder is unpacked one level up. Returns the release tag.
    /// </summary>
    public static async Task<string> InstallFoxHoundAsync(string dir, Action<string> log, CancellationToken ct = default)
    {
        var release = (await GitHubReleasesAsync(FoxHoundRepo, 10, ct)).FirstOrDefault(r => r.Asset(FoxHoundAsset) != null)
                      ?? throw new InvalidOperationException($"No FoxHound release has {FoxHoundAsset}.");
        var asset = release.Asset(FoxHoundAsset)!;
        var zip = Path.Combine(Paths.Root, "downloads", FoxHoundAsset);
        log($"Downloading FoxHound {release.Tag} ...");
        await DownloadAsync(asset.Url, zip, s => log("    download: " + s), asset.Sha256, ct);

        if (Directory.Exists(dir)) LinuxRunnerService.DeleteDirectorySafe(dir);
        Directory.CreateDirectory(dir);
        ZipFile.ExtractToDirectory(zip, dir, overwriteFiles: true);
        var entries = Directory.GetFileSystemEntries(dir);
        if (entries.Length == 1 && Directory.Exists(entries[0]))
        {
            var inner = entries[0];
            foreach (var e in Directory.GetFileSystemEntries(inner))
            {
                var dest = Path.Combine(dir, Path.GetFileName(e));
                if (Directory.Exists(e)) Directory.Move(e, dest); else File.Move(e, dest);
            }
            Directory.Delete(inner);
        }
        log($"[ok] FoxHound {release.Tag} unpacked in {dir}");
        return release.Tag;
    }

    /// <summary>
    /// Puts dxcompiler.dll and dxil.dll (XCL compiles shaders with them; Windows has them from its SDK) beside the
    /// runner's exe, from the newest DirectX Shader Compiler release. The zip is kept only when its SHA-256 matches
    /// the digest GitHub publishes for the asset. True when both DLLs are there.
    /// </summary>
    public static async Task<bool> EnsureDxcAsync(string exeDir, Action<string> log, CancellationToken ct = default)
    {
        if (DxcDlls.All(d => File.Exists(Path.Combine(exeDir, d)))) return true;
        try
        {
            var release = (await GitHubReleasesAsync(DxcRepo, 5, ct))
                .FirstOrDefault(r => r.Assets.Any(IsDxcWindowsZip))
                ?? throw new InvalidOperationException("no release with a Windows dxc zip");
            var asset = release.Assets.First(IsDxcWindowsZip);
            var zipPath = Path.Combine(Paths.Root, "downloads", asset.Name);
            if (!File.Exists(zipPath) || (asset.Sha256 != null && !string.Equals(FileSha256(zipPath), asset.Sha256, StringComparison.OrdinalIgnoreCase)))
            {
                log($"[..] Downloading the DirectX Shader Compiler {release.Tag} (for XCL) ...");
                if (asset.Sha256 == null) log("[!!] GitHub gives no SHA-256 for this file: it cannot be checked.");
                await DownloadAsync(asset.Url, zipPath, s => log("    download: " + s), asset.Sha256, ct);
            }
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var dll in DxcDlls)
            {
                var entry = zip.Entries.FirstOrDefault(e =>
                                e.FullName.Replace('\\', '/').EndsWith($"bin/x64/{dll}", StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidDataException($"{dll} is missing from {asset.Name}");
                entry.ExtractToFile(Path.Combine(exeDir, dll), overwrite: true);
            }
            log($"[ok] DirectX Shader Compiler {release.Tag} put beside {exeDir}");
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log($"[!!] Could not get the DirectX Shader Compiler: {ex.Message}. XCL may fail to compile shaders.");
            return false;
        }
    }

    private static bool IsDxcWindowsZip(ReleaseAsset a) =>
        Regex.IsMatch(a.Name, @"^dxc_[\w.\-]*\.zip$", RegexOptions.IgnoreCase) &&
        !a.Name.Contains("linux", StringComparison.OrdinalIgnoreCase) &&
        !a.Name.Contains("arm", StringComparison.OrdinalIgnoreCase);
}
