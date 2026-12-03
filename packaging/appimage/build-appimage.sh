#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
#
# Builds AmericasLauncher-x86_64.AppImage from this checkout.
#
#   packaging/appimage/build-appimage.sh                 # version from the csproj
#   VERSION=2.1.2 packaging/appimage/build-appimage.sh   # stamp another version
#
# Needs the .NET 8 SDK, curl, sha256sum and desktop-file-validate. appimagetool and the AppImage runtime are pinned below and downloaded
# once into build/appimage/tools (SHA-256 checked); set APPIMAGETOOL or APPIMAGE_RUNTIME to use local copies.
# No native code is compiled here (the .NET runtime and Skia come prebuilt from NuGet), so the AppImage does not
# depend on how old the build machine's glibc is.
#
# Output: $OUT (default: AmericasLauncher-x86_64.AppImage in the repository root). Work files: $WORK_DIR (default:
# build/appimage).
set -euo pipefail

TOOL_VERSION=1.9.0
TOOL_SHA256=46fdd785094c7f6e545b61afcfb0f3d98d8eab243f644b4b17698c01d06083d1
RUNTIME_VERSION=20251108
RUNTIME_SHA256=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
pkg=$root/packaging/appimage
work=${WORK_DIR:-$root/build/appimage}
appdir=$work/AppDir
out=${OUT:-$root/AmericasLauncher-x86_64.AppImage}

die() { echo "build-appimage: $*" >&2; exit 1; }

# fetch URL DEST SHA256: downloads unless DEST already has the expected hash.
fetch() {
    local url=$1 dest=$2 sha=$3
    if [[ -f $dest ]] && echo "$sha  $dest" | sha256sum -c --status; then return; fi
    echo "Downloading $url"
    curl -fL --retry 3 -o "$dest.part" "$url"
    if ! echo "$sha  $dest.part" | sha256sum -c --status; then
        rm -f "$dest.part"
        die "SHA-256 mismatch for $url"
    fi
    mv "$dest.part" "$dest"
}

command -v dotnet >/dev/null || die "the .NET 8 SDK is needed (Arch/CachyOS: sudo pacman -S dotnet-sdk-8.0)"
command -v curl >/dev/null || die "curl is needed"
# appimagetool refuses to run without it.
command -v desktop-file-validate >/dev/null ||
    die "desktop-file-validate is needed (Arch/CachyOS: sudo pacman -S desktop-file-utils; Debian/Ubuntu: desktop-file-utils)"

mkdir -p "$work/tools"
tool=${APPIMAGETOOL:-}
if [[ -z $tool ]]; then
    tool=$work/tools/appimagetool-$TOOL_VERSION-x86_64.AppImage
    fetch "https://github.com/AppImage/appimagetool/releases/download/$TOOL_VERSION/appimagetool-x86_64.AppImage" \
        "$tool" "$TOOL_SHA256"
    chmod +x "$tool"
fi
runtime=${APPIMAGE_RUNTIME:-}
if [[ -z $runtime ]]; then
    runtime=$work/tools/runtime-$RUNTIME_VERSION-x86_64
    fetch "https://github.com/AppImage/type2-runtime/releases/download/$RUNTIME_VERSION/runtime-x86_64" \
        "$runtime" "$RUNTIME_SHA256"
fi

# A fresh AppDir each time, so files removed from the project do not linger in the image.
if [[ -d $appdir ]]; then rm -rf -- "${appdir:?}"; fi

version_args=()
if [[ -n ${VERSION:-} ]]; then
    version_args=(-p:Version="$VERSION" -p:InformationalVersion="$VERSION-linux")
fi

# A folder publish, not single-file: the AppImage is already one file, and Skia's .so files then load in place.
dotnet publish "$root/src/AmericasLauncher.Linux/AmericasLauncher.Linux.csproj" \
    -c Release -r linux-x64 --self-contained true -p:DebugType=none -nologo \
    ${version_args[@]+"${version_args[@]}"} \
    -o "$appdir/usr/lib/americaslauncher"

[[ -x $appdir/usr/lib/americaslauncher/AmericasLauncher ]] || die "publish did not produce the AmericasLauncher binary"
[[ -f $appdir/usr/lib/americaslauncher/Data/runners.json ]] || die "publish did not copy Data/runners.json"

install -Dm755 "$pkg/AppRun" "$appdir/AppRun"
install -Dm644 "$pkg/americas-launcher.desktop" "$appdir/americas-launcher.desktop"
install -Dm644 "$pkg/americas-launcher.desktop" "$appdir/usr/share/applications/americas-launcher.desktop"
install -Dm644 "$pkg/americas-launcher.png" "$appdir/americas-launcher.png"
install -Dm644 "$pkg/americas-launcher.png" "$appdir/usr/share/icons/hicolor/256x256/apps/americas-launcher.png"
ln -sf americas-launcher.png "$appdir/.DirIcon"

# APPIMAGE_EXTRACT_AND_RUN: appimagetool is itself an AppImage; this way it runs without FUSE (containers, CI).
ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$tool" --no-appstream --runtime-file "$runtime" "$appdir" "$out"

echo
echo "Built $out ($(du -h "$out" | cut -f1))"
echo "Run it:        $out"
echo "Without FUSE:  $out --appimage-extract-and-run"
echo "CLI mode:      $out --cli check"
