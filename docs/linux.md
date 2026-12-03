# Americas Launcher on Linux

A Linux build of the launcher (`src/AmericasLauncher.Linux`, Avalonia). It cross-compiles the runners to Windows exes
with cargo-xwin and runs every runner exe (VIctory forks, XCL, Darner, Leila, FoxHound) under Proton, through umu-run
by default. The Windows project is not changed; the Linux build links its models and launch-option code.

**Status:** built and tested in a container without a GPU or the game. The build, launch and stop paths are covered
by tests against fake tools, but whether each runner works under Wine is only known once you run the spike below on
your machine.

## 1. Host packages (CachyOS / Arch)

```sh
sudo pacman -S --needed git rustup clang lld umu-launcher vulkan-tools
rustup default stable            # only if rustup has no toolchain yet
cargo install --locked cargo-xwin   # or: Settings > System check > Install cargo-xwin
```

- `vulkan-tools` is optional; System check uses `vulkaninfo` to tell NVIDIA's driver from NVK (Mesa). Frame
  generation and DLSS need NVIDIA's userspace (`nvidia-utils`), which CachyOS installs with `nvidia-open`.
- Instead of umu-launcher you can pick a Proton build (GE-Proton, `proton-cachyos`) and the "Proton script" backend
  in Settings > Proton.
- The AppImage mounts itself with `fusermount` (from `fuse3` or `fuse2`). Without it, run it with
  `--appimage-extract-and-run`.

## 2. Run the spike first

```sh
scripts/linux-spike.sh --game-folder /path/to/game
```

It checks the driver, builds CGBJ, ReVIctory and two XCL Linux forks, launches each with your game under umu-run,
tests stdin, Z:\ paths and the stop sequence, and appends a results table to `docs/linux-spike.md`. Add `--darner`,
`--leila` and `--foxhound` with exe paths to test those. Runner sources are third-party code: review them first.

## 3. Build and run the AppImage

```sh
sudo pacman -S --needed dotnet-sdk-8.0 desktop-file-utils
packaging/appimage/build-appimage.sh      # writes AmericasLauncher-x86_64.AppImage in the repo root
packaging/appimage/smoke-test.sh          # optional: opens every page once with a throwaway data folder
./AmericasLauncher-x86_64.AppImage
```

The build script downloads pinned, SHA-256 checked copies of appimagetool and the AppImage runtime into
`build/appimage/tools`. The `Linux AppImage` GitHub workflow does the same on `workflow_dispatch`, on pushes that touch
the Linux code, and on `v*` / `linux-v*` tags, and uploads the AppImage as a workflow artifact.

## 4. First start

1. Settings > Game: the game folder and its exe.
2. Settings > System check: everything required shows OK.
3. Launch: pick a runner, **Update Source** (git; you can review the code now), **Build**, then **Launch**. With
   Review Before Build turned off (Settings > Build & Storage), one **Install / Update** button does both steps. The
   first build asks you to accept the Microsoft CRT/SDK licence that cargo-xwin downloads.

Only one game runs at a time: all runners share one Wine prefix by default (so saves and caches are shared, as on
Windows), and Stop Game ends every Windows process in that prefix.

## 5. Command-line mode

Everything the UI does can be checked without it:

```sh
./AmericasLauncher-x86_64.AppImage --cli list
./AmericasLauncher-x86_64.AppImage --cli check
./AmericasLauncher-x86_64.AppImage --cli update cgbj
./AmericasLauncher-x86_64.AppImage --cli build cgbj
./AmericasLauncher-x86_64.AppImage --cli plan cgbj      # the exact command and environment, without starting it
./AmericasLauncher-x86_64.AppImage --cli launch cgbj --seconds 120
./AmericasLauncher-x86_64.AppImage --cli run winecfg
```

## Where things are

Everything lives under `~/.local/share/AmericasLauncher` (`$XDG_DATA_HOME`): `config.json`, `launch-options.json`,
`linux.json` (Proton backend, builds, prefix, Proton environment), `sources/` (runner checkouts and builds),
`prefixes/default` (the Wine prefix), `foxhound/` and `logs/`.

`runners.linux.json` in that folder overrides the shipped Linux build recipes per runner (`gitUrl`, `buildCommands`,
`exe`, `launchArgs`, `linuxTarget`); Settings > Build & Storage opens it.

## Not ported

Translations, the self-updater (rebuild the AppImage instead), the Agility SDK step (vkd3d-proton reports the shader
model itself), winget and Visual Studio set-up, and the release-notes cards.

Wine is not a sandbox: runner and prebuilt exes can read your home folder through `Z:`, just as they read your files
on Windows.
