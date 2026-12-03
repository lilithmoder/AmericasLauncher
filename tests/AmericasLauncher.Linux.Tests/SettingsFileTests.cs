// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using AmericasLauncher.Linux.Platform;
using Xunit;

namespace AmericasLauncher.Linux.Tests;

public class DarnerSettingsFileTests
{
    [Fact]
    public void DefaultsSpecialCasesAndSave()
    {
        using var t = new TempDir();
        var path = t.Sub("darner", "darner-settings.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "# mine\r\nOTHER=keep\r\nDARNER_MENU_FRAMEGEN=1\r\n");

        var file = DarnerSettingsFile.Read(path);
        Assert.Equal(new[] { "DARNER_MENU_FRAMEGEN" }, file.Keys);
        var values = DarnerSettingsFile.Values(file);
        Assert.Equal("2", values["DARNER_MENU_FRAMEGEN"]);                       // old "1" is 2x
        foreach (var def in DarnerSettingsFile.All) Assert.True(values.ContainsKey(def.Key), def.Key);

        values["DARNER_MENU_CONSOLE"] = "series-s";
        DarnerSettingsFile.Save(path, values);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no BOM");
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("OTHER=keep\r\n", text);
        Assert.Contains("DARNER_MENU_FRAMEGEN=2\r\n", text);
        Assert.Contains("DARNER_MENU_CONSOLE=series-s\r\n", text);
        Assert.DoesNotContain("\n\n", text.Replace("\r", ""));

        var again = DarnerSettingsFile.Read(path);
        Assert.Equal("series-s", again["DARNER_MENU_CONSOLE"]);
    }

    [Fact]
    public void OnlyTheChosenConsolesPictureSizeIsWritten()
    {
        var values = DarnerSettingsFile.Values(new Dictionary<string, string>());
        values["DARNER_MENU_CONSOLE"] = "series-x";
        Assert.DoesNotContain(DarnerSettingsFile.Wanted(values), w => w.Key == "DARNER_MENU_S_RES");
        Assert.Contains(DarnerSettingsFile.Wanted(values), w => w.Key == "DARNER_MENU_RES");
        values["DARNER_MENU_CONSOLE"] = "series-s";
        Assert.Contains(DarnerSettingsFile.Wanted(values), w => w.Key == "DARNER_MENU_S_RES");
        Assert.DoesNotContain(DarnerSettingsFile.Wanted(values), w => w.Key == "DARNER_MENU_RES");
    }

    [Fact]
    public void MissingFileGivesDefaults()
    {
        Assert.Empty(DarnerSettingsFile.Read("/nonexistent/darner-settings.txt"));
        var values = DarnerSettingsFile.Values(new Dictionary<string, string>());
        foreach (var def in DarnerSettingsFile.Main.Where(d => d.Key != "DARNER_MENU_S_RES"))
            Assert.Equal(def.Default, values[def.Key]);
    }
}

public class FoxHoundIniTests
{
    [Fact]
    public void PathsAreZDrivePathsWithDoubledBackslashes()
    {
        var lines = new List<string> { "[launcher]", "dlss=quality" };
        FoxHoundIni.Set(lines, "game_exe", "/mnt/games/My Game/game_scarlett.exe");
        FoxHoundIni.Set(lines, "dlss", "dlaa");
        Assert.Equal(@"game_exe=Z:\\mnt\\games\\My Game\\game_scarlett.exe", lines[^1]);
        Assert.Equal("dlss=dlaa", lines[1]);
        Assert.Equal("/mnt/games/My Game/game_scarlett.exe", FoxHoundIni.Get(lines, "game_exe"));
        Assert.Equal("dlaa", FoxHoundIni.Get(lines, "dlss"));
        Assert.Null(FoxHoundIni.Get(lines, "fps"));
    }

    [Fact]
    public void AWindowsCDrivePathMapsIntoThePrefix()
    {
        var lines = new List<string> { @"streamline_dir=C:\\users\\steamuser\\sl" };
        Assert.Equal("/pfx/drive_c/users/steamuser/sl", FoxHoundIni.Get(lines, "streamline_dir", "/pfx"));
    }

    [Fact]
    public void WriteUsesCrlf()
    {
        using var t = new TempDir();
        var path = t.Sub("launcher.ini");
        FoxHoundIni.Write(path, ["a=1", "b=2"]);
        Assert.Equal("a=1\r\nb=2\r\n", File.ReadAllText(path));
    }
}

public class ConfigAndToolTests
{
    [Fact]
    public void LinuxConfigRoundTripAndDamagedFile()
    {
        using var t = new TempDir();
        var path = t.Sub("linux.json");
        var c = new LinuxConfig { Backend = ProtonBackend.ProtonScript, XwinLicenseAccepted = true };
        c.RunnerProton["XCL"] = "GE-Proton10-1";
        c.Custom("custom").Style = "xcl";
        LinuxConfigService.Save(c, path);
        Assert.Contains("\"ProtonScript\"", File.ReadAllText(path));

        var loaded = LinuxConfigService.Load(path);
        Assert.Equal(ProtonBackend.ProtonScript, loaded.Backend);
        Assert.True(loaded.XwinLicenseAccepted);
        Assert.Equal("GE-Proton10-1", loaded.ProtonFor("xcl"));              // ids without case
        Assert.Equal("xcl", loaded.Custom("CUSTOM").Style);
        Assert.Equal(LinuxConfig.DefaultUmuProton, loaded.ProtonFor("cgbj"));

        File.WriteAllText(path, "{ broken");
        var fallback = LinuxConfigService.Load(path);
        Assert.Equal(ProtonBackend.Umu, fallback.Backend);
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(t.Path, "linux.json.unreadable-*"));
    }

    [Theory]
    [InlineData("NAME=\"CachyOS Linux\"\nID=cachyos\nID_LIKE=arch\n", DistroFamily.Arch)]
    [InlineData("ID=arch\n", DistroFamily.Arch)]
    [InlineData("ID=fedora\n", DistroFamily.Fedora)]
    [InlineData("ID=ubuntu\nID_LIKE=debian\n", DistroFamily.Debian)]
    [InlineData("ID=nixos\n", DistroFamily.Other)]
    public void Distro(string osRelease, DistroFamily expected)
    {
        using var t = new TempDir();
        Assert.Equal(expected, ToolchainService.DetectDistro(t.File("os-release", osRelease)));
    }

    [Fact]
    public void InstallHintsNeverRunSudoThemselves()
    {
        Assert.Equal("sudo pacman -S --needed lld", ToolchainService.InstallHint("lld-link", DistroFamily.Arch));
        Assert.Equal("sudo pacman -S --needed umu-launcher", ToolchainService.InstallHint("umu-run", DistroFamily.Arch));
        Assert.StartsWith("cargo install --locked cargo-xwin", ToolchainService.InstallHint("cargo-xwin", DistroFamily.Arch));
    }

    [Fact]
    public void WhichFindsOnPath()
    {
        Assert.NotNull(ToolchainService.Which("sh"));
        Assert.Null(ToolchainService.Which("definitely-not-a-command-xyz"));
    }
}

public class ReleaseParsingTests
{
    [Fact]
    public void DarnerLinksNewestFirst()
    {
        var links = ReleaseDownloads.ParseDarnerLinks("""
            Darner v2026.12.02.9 = https://cdn.example/a/darner.exe
            junk line
            Darner v2026.12.02.10 = https://cdn.example/b/darner.exe
            Darner v2026.11.30.1= https://cdn.example/c/darner.exe
            """);
        Assert.Equal(["v2026.12.02.10", "v2026.12.02.9", "v2026.11.30.1"], links.Select(l => l.Tag));
        Assert.Equal("https://cdn.example/b/darner.exe", links[0].Url);
    }

    [Fact]
    public void ReleasesWithDigests()
    {
        var releases = ReleaseDownloads.ParseReleases("""
            [
              { "tag_name": "v1.1.0", "name": "", "draft": true, "assets": [] },
              { "tag_name": "v1.0.0", "name": "First", "assets": [
                  { "name": "leila.exe", "browser_download_url": "https://x/leila.exe", "size": 12,
                    "digest": "sha256:c79e0264a17807e407ba15d8a8f05d6329b3418352e32e7afc8fcea902190b08" },
                  { "name": "notes.txt", "browser_download_url": "https://x/notes.txt", "size": 1 } ] },
              { "name": "no tag" }
            ]
            """);
        Assert.Equal(2, releases.Count);
        Assert.True(releases[0].Draft);
        var leila = releases[1].Asset("LEILA.EXE")!;
        Assert.Equal("c79e0264a17807e407ba15d8a8f05d6329b3418352e32e7afc8fcea902190b08", leila.Sha256);
        Assert.Equal(12, leila.Size);
        Assert.Null(releases[1].Asset("notes.txt")!.Sha256);
        Assert.Equal("First", releases[1].Name);
    }

    [Fact]
    public void TagOrder()
    {
        Assert.True(ReleaseDownloads.CompareTags("v1.10", "v1.9") > 0);
        Assert.Equal(0, ReleaseDownloads.CompareTags("v1.0", "1.0.0"));
    }

    [Fact]
    public void ADownloadIsKeptOnlyWhenItsHashMatches()
    {
        using var t = new TempDir();
        const string helloSha = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
        var part = t.File("x.bin.part", "hello");
        var target = t.Sub("x.bin");
        Assert.Throws<InvalidDataException>(() => ReleaseDownloads.Keep(part, target, new string('0', 64)));
        Assert.False(File.Exists(target));
        Assert.Equal(helloSha, ReleaseDownloads.Keep(part, target, helloSha.ToUpperInvariant()));
        Assert.True(File.Exists(target));
        Assert.False(File.Exists(part));
    }
}
