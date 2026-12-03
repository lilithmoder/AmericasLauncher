// SPDX-License-Identifier: GPL-3.0-only
using AmericasLauncher.Linux.Platform;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using Xunit;

namespace AmericasLauncher.Linux.Tests;

public class RunnerCatalogTests
{
    private const string Msvc = RustTargets.Msvc;
    private const string AddTarget = "rustup target add " + Msvc;

    private static RunnerCatalog Load(AppConfig? config = null, LinuxConfig? linux = null, params string[] overrideFiles) =>
        RunnerCatalog.Load(ConfigService.LoadProfiles(), config ?? new AppConfig(), linux ?? new LinuxConfig(), overrideFiles);

    [Fact]
    public void EveryUpstreamRunnerHasALinuxRecipe()
    {
        var catalog = Load();
        Assert.NotEmpty(catalog.Profiles);
        foreach (var p in catalog.Profiles)
        {
            var info = catalog.InfoFor(p);
            Assert.False(info.RecipeMissing, $"{p.Id}: {string.Join("; ", info.Untranslated)}");
            foreach (var c in p.BuildCommands)
            {
                Assert.DoesNotContain("+stable", c);
                Assert.DoesNotContain("toolchain install", c);
                Assert.DoesNotContain('\\', c);
            }
            Assert.DoesNotContain('\\', p.Exe);
            Assert.DoesNotContain(p.Dependencies, d => !string.IsNullOrEmpty(d.WingetId));
        }
    }

    [Theory]
    [InlineData("cgbj", "victory.exe")]
    [InlineData("xcl", "xcl.exe")]
    [InlineData("custom", "victory.exe")]
    public void VictoryStyleCommandsAreTranslated(string id, string exe)
    {
        var catalog = Load();
        var p = catalog.Find(id)!;
        Assert.Equal([AddTarget, $"cargo xwin build --target {Msvc} --release --workspace"], p.BuildCommands);
        Assert.Equal($"target/{Msvc}/release/{exe}", p.Exe);
        Assert.Equal(Msvc, catalog.InfoFor(p).Target);
        Assert.Contains(p.Dependencies, d => d.Check == "command:cargo-xwin");
        Assert.Contains(p.Dependencies, d => d.Check == "command:lld-link");
    }

    [Fact]
    public void ReVictoryKeepsItsArguments()
    {
        var p = Load().Find("revictory")!;
        Assert.Equal([AddTarget, $"cargo xwin build --target {Msvc} --locked --release -p victory"], p.BuildCommands);
    }

    [Theory]
    [InlineData(RunnerCatalog.DarnerId)]
    [InlineData(RunnerCatalog.LeilaId)]
    public void DownloadsAreNotBuilt(string id)
    {
        var catalog = Load();
        var p = catalog.Find(id)!;
        Assert.True(catalog.InfoFor(p).Prebuilt);
        Assert.Empty(p.BuildCommands);
        Assert.Empty(p.Dependencies);
    }

    [Fact]
    public void XclIsXclStyleAndTheRestVictoryStyle()
    {
        var catalog = Load();
        Assert.Equal("xcl", catalog.InfoFor(catalog.Find("xcl")!).Style);
        Assert.Equal("victory", catalog.InfoFor(catalog.Find("cgbj")!).Style);
    }

    [Fact]
    public void UnknownCommandsAreFlaggedNotRun()
    {
        var untranslated = new List<string>();
        var result = RunnerCatalog.TranslateCommands(["cmd /c build.bat", "cargo build --release"], Msvc, untranslated);
        Assert.Equal(["cmd /c build.bat"], untranslated);
        Assert.Equal([AddTarget, $"cargo xwin build --target {Msvc} --release"], result);
    }

    [Theory]
    [InlineData("cargo build --release --target x86_64-pc-windows-msvc")]
    [InlineData("cargo build --target=x86_64-pc-windows-msvc --release")]
    public void AnExistingTargetIsReplaced(string command)
    {
        var result = RunnerCatalog.TranslateCommands([command], Msvc, new List<string>());
        Assert.Equal($"cargo xwin build --target {Msvc} --release", result[^1]);
    }

    [Fact]
    public void GnuTargetUsesPlainCargoAndMingw()
    {
        var result = RunnerCatalog.TranslateCommands(["cargo build --release"], RustTargets.Gnu, new List<string>());
        Assert.Equal(["rustup target add " + RustTargets.Gnu, $"cargo build --target {RustTargets.Gnu} --release"], result);
        var deps = RunnerCatalog.LinuxDependencies(result, RustTargets.Gnu);
        Assert.Contains(deps, d => d.Check == "command:x86_64-w64-mingw32-gcc");
        Assert.DoesNotContain(deps, d => d.Check == "command:cargo-xwin");
    }

    [Theory]
    [InlineData(@"target\release\victory.exe", "target/x86_64-pc-windows-msvc/release/victory.exe")]
    [InlineData("target/debug/x.exe", "target/x86_64-pc-windows-msvc/debug/x.exe")]
    [InlineData(@"bin\x.exe", "bin/x.exe")]
    public void ExePaths(string exe, string expected) => Assert.Equal(expected, RunnerCatalog.TranslateExe(exe, Msvc));

    [Fact]
    public void ShippedOverridesAddTheXclLinuxForks()
    {
        var catalog = Load(overrideFiles: RunnerCatalog.ShippedOverridePath);
        Assert.Empty(catalog.Warnings);
        foreach (var id in new[] { "xcl-gustavsi", "xcl-linux" })
        {
            var p = catalog.Find(id)!;
            Assert.NotNull(p);
            Assert.Equal("xcl", catalog.InfoFor(p).Style);
            Assert.StartsWith("https://github.com/", p.GitUrl);
            Assert.Equal($"target/{Msvc}/release/xcl.exe", p.Exe);
            Assert.Contains("{gameFolder}", p.LaunchArgs);
            Assert.False(catalog.InfoFor(p).RecipeMissing);
        }
    }

    [Fact]
    public void UserOverridesWinFieldByFieldAndCommandsAreUsedAsWritten()
    {
        using var dir = new TempDir();
        var shipped = dir.File("shipped.json", """
            // comment lines are allowed
            { "runners": { "cgbj": { "gitUrl": "https://example.invalid/a.git", "notes": "shipped" } } }
            """);
        var user = dir.File("user.json", """
            { "runners": {
                "cgbj": { "notes": "mine", "buildCommands": ["make windows"], "exe": "out/victory.exe" },
                "newone": { "name": "New One", "gitUrl": "https://example.invalid/n.git", "exe": "n.exe", "buildCommands": [] },
                "nameless": { "gitUrl": "https://example.invalid/x.git" }
            } }
            """);
        var catalog = Load(null, null, shipped, user);
        var cgbj = catalog.Find("cgbj")!;
        Assert.Equal("https://example.invalid/a.git", cgbj.GitUrl);
        Assert.Equal("mine", cgbj.Notes);
        Assert.Equal(["make windows"], cgbj.BuildCommands);
        Assert.Equal("out/victory.exe", cgbj.Exe);
        Assert.False(catalog.InfoFor(cgbj).RecipeMissing);

        Assert.Equal("New One", catalog.Find("newone")!.Name);
        Assert.Null(catalog.Find("nameless"));
    }

    [Fact]
    public void ADamagedOverrideFileIsAWarning()
    {
        using var dir = new TempDir();
        var bad = dir.File("bad.json", "{ not json");
        var catalog = Load(null, null, bad);
        Assert.Single(catalog.Warnings);
        Assert.NotEmpty(catalog.Profiles);
    }

    [Fact]
    public void CustomRunnerSettingsShapeTheBuildAndLaunch()
    {
        var config = new AppConfig { CustomRunner2GitUrl = "https://example.invalid/fork.git" };
        config.CustomRunnerNames["custom2"] = "My Fork";
        var linux = new LinuxConfig();
        linux.Custom("custom2").Style = "xcl";
        linux.Custom("custom2").Package = "xcl-cli";
        linux.Custom("custom2").Exe = "target/x86_64-pc-windows-msvc/release/xcl-cli.exe";

        var catalog = Load(config, linux);
        var p = catalog.Find("custom2")!;
        Assert.Equal("My Fork", p.Name);
        Assert.Equal("https://example.invalid/fork.git", p.GitUrl);
        Assert.Equal("xcl", catalog.InfoFor(p).Style);
        Assert.Equal("run \"{gameFolder}\"", p.LaunchArgs);
        Assert.Equal([AddTarget, $"cargo xwin build --target {Msvc} --release -p xcl-cli"], p.BuildCommands);
        Assert.Equal("target/x86_64-pc-windows-msvc/release/xcl-cli.exe", p.Exe);

        var custom1 = catalog.Find("custom")!;
        Assert.Equal("run \"{gameExe}\" --execute", custom1.LaunchArgs);
        Assert.Equal($"target/{Msvc}/release/victory.exe", custom1.Exe);
    }
}
