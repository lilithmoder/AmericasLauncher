#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
#
# Phase 0 feasibility spike for the AmericasLauncher Linux port.
#
# Answers, on your own machine and before any launcher code is trusted:
#   1. Is the toolchain and the NVIDIA driver what the port expects (NVIDIA userspace, not NVK)?
#   2. Do the runners cross-compile on Linux with cargo-xwin (MSVC target), or only with the -gnu target?
#   3. Under umu-run/Proton: do environment variables, Z:\ paths, the working directory, stdout and stdin reach
#      the Windows process?
#   4. Does each runner start your game, and does the launcher's stop sequence (process-group kill, then
#      wineserver -k) leave nothing behind?
#   5. Do Darner (with PROTON_ENABLE_NVAPI=1), Leila and FoxHound open under Proton?
#
# Results are appended to docs/linux-spike.md (a Markdown table). Nothing is installed with sudo; the script only
# runs rustup/cargo in your user account. Runner sources are third-party code: review them before running them.
#
# Usage:
#   scripts/linux-spike.sh [options]
#     --game-folder DIR     unpacked game folder (enables the launch tests)
#     --game-exe FILE       the game's exe (default: DIR/game_scarlett_master.exe)
#     --proton PATH|NAME    Proton build dir, or a umu name such as GE-Proton (default: GE-Proton)
#     --runners LIST        comma list from: cgbj,revictory,xcl,xcl-gustavsi,xcl-linux
#                           (default: cgbj,revictory,xcl-gustavsi,xcl-linux)
#     --work DIR            scratch dir for sources and the prefix (default: ~/.cache/americas-spike)
#     --seconds N           how long each game launch may run before it is stopped (default: 180)
#     --darner FILE         darner.exe to test (default: GAME_FOLDER/darner.exe when it exists)
#     --leila FILE          leila.exe to test
#     --foxhound FILE       Foxhound.exe to test
#     --skip-build          reuse the builds from an earlier run
#     --no-launch           only check tools and build
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
RESULTS="${SPIKE_RESULTS:-${SCRIPT_DIR}/../docs/linux-spike.md}"

GAME_FOLDER=""
GAME_EXE=""
PROTON="GE-Proton"
RUNNERS="cgbj,revictory,xcl-gustavsi,xcl-linux"
WORK="${HOME}/.cache/americas-spike"
SECONDS_PER_RUN=180
DARNER=""
LEILA=""
FOXHOUND=""
SKIP_BUILD=0
NO_LAUNCH=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --game-folder) GAME_FOLDER="$2"; shift 2 ;;
        --game-exe) GAME_EXE="$2"; shift 2 ;;
        --proton) PROTON="$2"; shift 2 ;;
        --runners) RUNNERS="$2"; shift 2 ;;
        --work) WORK="$2"; shift 2 ;;
        --seconds) SECONDS_PER_RUN="$2"; shift 2 ;;
        --darner) DARNER="$2"; shift 2 ;;
        --leila) LEILA="$2"; shift 2 ;;
        --foxhound) FOXHOUND="$2"; shift 2 ;;
        --skip-build) SKIP_BUILD=1; shift ;;
        --no-launch) NO_LAUNCH=1; shift ;;
        -h|--help) sed -n '3,33p' "$0"; exit 0 ;;
        *) echo "Unknown option: $1" >&2; exit 2 ;;
    esac
done

GAME_FOLDER="${GAME_FOLDER%/}"
if [[ -n "$GAME_FOLDER" && -z "$GAME_EXE" ]]; then GAME_EXE="${GAME_FOLDER}/game_scarlett_master.exe"; fi
if [[ -z "$DARNER" && -n "$GAME_FOLDER" && -f "${GAME_FOLDER}/darner.exe" ]]; then DARNER="${GAME_FOLDER}/darner.exe"; fi

PREFIX="${WORK}/prefix"
SOURCES="${WORK}/sources"
LOGS="${WORK}/logs"
mkdir -p "$PREFIX" "$SOURCES" "$LOGS" "$(dirname "$RESULTS")"
# Same layout the launcher uses: the prefix dir is the Wine prefix itself, and pfx -> . lets the plain proton
# script (which wants $STEAM_COMPAT_DATA_PATH/pfx) use the same one.
[[ -e "${PREFIX}/pfx" ]] || ln -s . "${PREFIX}/pfx"

TARGET_MSVC="x86_64-pc-windows-msvc"
TARGET_GNU="x86_64-pc-windows-gnu"
STAMP="$(date '+%Y-%m-%d %H:%M')"
ROWS=()

say()  { printf '\n\033[1;34m== %s\033[0m\n' "$*"; }
ok()   { printf '  \033[32m[ok]\033[0m %s\n' "$*"; }
warn() { printf '  \033[33m[!!]\033[0m %s\n' "$*"; }
row()  { ROWS+=("| $1 | $2 | $3 |"); }   # area, result, notes

# /a/b c/d -> Z:\a\b c\d
winpath() { local p="$1"; printf 'Z:%s' "${p//\//\\}"; }

ask() {
    # ask "question" -> sets REPLY; "-" when there is no terminal
    if [[ -t 0 ]]; then read -r -p "  >> $1 " REPLY; else REPLY="-"; fi
    REPLY="${REPLY//|//}"
}

version_of() { "$@" 2>/dev/null | head -n1; }

runner_url() {
    case "$1" in
        cgbj) echo "https://github.com/DoubleGhosty/cool_fox.git" ;;
        revictory) echo "https://github.com/ReTerryDavis/ReVIctory.git" ;;
        xcl) echo "https://github.com/xcl-dev/xcl.git" ;;
        xcl-gustavsi) echo "https://github.com/gustavsi/xcl.git" ;;
        xcl-linux) echo "https://github.com/Royalflamejlh/xcl-linux.git" ;;
        *) return 1 ;;
    esac
}
runner_cargo_args() {
    case "$1" in
        revictory) echo "--locked --release -p victory" ;;
        *) echo "--release --workspace" ;;
    esac
}
runner_exe_name() { case "$1" in xcl*) echo "xcl.exe" ;; *) echo "victory.exe" ;; esac; }
runner_style() { case "$1" in xcl*) echo "xcl" ;; *) echo "victory" ;; esac; }

# ---------------------------------------------------------------- 1. tools and driver
say "1. Tools and driver"
for tool in git rustup cargo cargo-xwin clang lld-link ld.lld umu-run python3 vulkaninfo nvidia-smi curl; do
    if command -v "$tool" >/dev/null 2>&1; then ok "$tool: $(command -v "$tool")"; else warn "$tool: missing"; fi
done
command -v cargo-xwin >/dev/null 2>&1 || warn "install: cargo install --locked cargo-xwin"
command -v umu-run >/dev/null 2>&1 || warn "install: sudo pacman -S --needed umu-launcher"
command -v clang >/dev/null 2>&1 || warn "install: sudo pacman -S --needed clang lld"

DRIVER="unknown"; MESH="unknown"
if command -v vulkaninfo >/dev/null 2>&1; then
    DRIVER="$(vulkaninfo --summary 2>/dev/null | awk -F'= ' '/driverName/ {print $2; exit}')"
    if vulkaninfo 2>/dev/null | grep -q VK_EXT_mesh_shader; then MESH="yes"; else MESH="no"; fi
fi
PKGS="$(pacman -Q 2>/dev/null | grep -i nvidia | tr '\n' ' ')"
ok "Vulkan driver: ${DRIVER:-unknown}; VK_EXT_mesh_shader: $MESH"
[[ -n "$PKGS" ]] && ok "NVIDIA packages: $PKGS"
case "$DRIVER" in
    *NVK*|*nouveau*) warn "NVK (Mesa) driver: DLSS and frame generation will not work." ;;
esac
row "Driver" "${DRIVER:-unknown}, mesh shaders: $MESH" "${PKGS:-no pacman nvidia packages}"
row "Tools" "cargo-xwin: $(command -v cargo-xwin >/dev/null && echo yes || echo no), umu-run: $(command -v umu-run >/dev/null && echo yes || echo no)" "$(version_of rustc --version)"

# Proton builds the launcher would find.
say "Proton builds found"
for d in "$HOME/.steam/root/compatibilitytools.d" "$HOME/.local/share/Steam/compatibilitytools.d" \
         "/usr/share/steam/compatibilitytools.d" "$HOME/.local/share/Steam/steamapps/common" \
         "$HOME/.var/app/com.valvesoftware.Steam/data/Steam/compatibilitytools.d"; do
    [[ -d "$d" ]] || continue
    for p in "$d"/*; do
        [[ -f "$p/proton" ]] && ok "$p"
    done
done

# ---------------------------------------------------------------- 2. builds
declare -A EXE
build_one() {
    local id="$1" url dir args log exe
    url="$(runner_url "$id")" || { warn "unknown runner $id"; return; }
    dir="${SOURCES}/${id}"
    args="$(runner_cargo_args "$id")"
    log="${LOGS}/build-${id}.log"

    if [[ -d "$dir/.git" ]]; then
        git -C "$dir" fetch --depth 1 origin >/dev/null 2>&1 && git -C "$dir" reset --hard FETCH_HEAD >/dev/null 2>&1
    else
        git clone --depth 1 "$url" "$dir" >"$log" 2>&1 || { warn "$id: clone failed"; row "Build $id" "clone failed" "$url"; return; }
    fi
    local rev; rev="$(git -C "$dir" rev-parse --short HEAD)"

    local tools
    tools="$(grep -rlE 'dxc\.exe|fxc\.exe|rc\.exe|embed[-_]resource|winres' --include=build.rs --include=Cargo.toml "$dir" 2>/dev/null | sed "s|$dir/||" | tr '\n' ' ')"
    [[ -n "$tools" ]] && warn "$id: build scripts mention Windows tools/resources: $tools"

    say "Building $id ($rev) with cargo-xwin ($TARGET_MSVC); log: $log"
    # shellcheck disable=SC2086
    if (cd "$dir" && rustup target add "$TARGET_MSVC" && XWIN_ACCEPT_LICENSE=1 cargo xwin build --target "$TARGET_MSVC" $args) >>"$log" 2>&1; then
        exe="$dir/target/$TARGET_MSVC/release/$(runner_exe_name "$id")"
        if [[ -f "$exe" ]]; then ok "$id: $exe"; EXE[$id]="$exe"; row "Build $id" "msvc ok" "$rev"; return; fi
        warn "$id: build finished but $(runner_exe_name "$id") is missing"
    else
        warn "$id: msvc build failed (last lines below)"; tail -n 15 "$log" | sed 's/^/      /'
    fi

    say "Retrying $id with the -gnu target (needs mingw-w64-gcc)"
    # shellcheck disable=SC2086
    if (cd "$dir" && rustup target add "$TARGET_GNU" && cargo build --target "$TARGET_GNU" $args) >>"$log" 2>&1; then
        exe="$dir/target/$TARGET_GNU/release/$(runner_exe_name "$id")"
        if [[ -f "$exe" ]]; then ok "$id: $exe"; EXE[$id]="$exe"; row "Build $id" "gnu ok (msvc failed)" "$rev; see $log"; return; fi
    fi
    warn "$id: both targets failed"; tail -n 15 "$log" | sed 's/^/      /'
    row "Build $id" "FAILED" "$rev; see $log"
}

IFS=',' read -r -a RUNNER_LIST <<<"$RUNNERS"
if [[ $SKIP_BUILD -eq 0 ]]; then
    say "2. Building runners (this can take a long time the first time)"
    for id in "${RUNNER_LIST[@]}"; do build_one "$id"; done
else
    for id in "${RUNNER_LIST[@]}"; do
        for t in "$TARGET_MSVC" "$TARGET_GNU"; do
            exe="${SOURCES}/${id}/target/${t}/release/$(runner_exe_name "$id")"
            [[ -f "$exe" ]] && { EXE[$id]="$exe"; break; }
        done
    done
fi

# ---------------------------------------------------------------- 3. Proton plumbing
umu() {
    # umu PROTON-ENV... -- exe args ; runs umu-run with the spike prefix
    WINEPREFIX="$PREFIX" GAMEID="umu-default" STORE="none" PROTONPATH="$PROTON" umu-run "$@"
}

proton_wineserver() {
    # The wineserver of the Proton build in use, for "wineserver -k" from the host.
    local base="$PROTON"
    if [[ ! -d "$base" ]]; then
        base="$(ls -d "$HOME/.local/share/Steam/compatibilitytools.d/${PROTON}"* 2>/dev/null | sort -V | tail -n1)"
        [[ -z "$base" ]] && base="$(ls -d "$HOME/.local/share/umu/compatibilitytools/${PROTON}"* 2>/dev/null | sort -V | tail -n1)"
    fi
    for w in "$base/files/bin/wineserver" "$base/dist/bin/wineserver"; do [[ -x "$w" ]] && { echo "$w"; return; }; done
    return 1
}

leftovers() {
    # PIDs of Windows processes (comm *.exe) or wineserver that belong to the spike prefix.
    local pid comm envf
    for envf in /proc/[0-9]*/environ; do
        pid="${envf#/proc/}"; pid="${pid%/environ}"
        comm="$(cat "/proc/$pid/comm" 2>/dev/null)" || continue
        [[ "$comm" == *.exe || "$comm" == wineserver ]] || continue
        tr '\0' '\n' <"$envf" 2>/dev/null | grep -qE "^WINEPREFIX=${PREFIX}(/pfx)?/?$" && echo "$pid:$comm"
    done
}

stop_group() {
    # stop_group PGID : the launcher's stop sequence
    local pgid="$1"
    kill -TERM -- "-$pgid" 2>/dev/null
    for _ in 1 2 3 4 5; do kill -0 -- "-$pgid" 2>/dev/null || break; sleep 1; done
    kill -KILL -- "-$pgid" 2>/dev/null
    local ws; if ws="$(proton_wineserver)"; then WINEPREFIX="$PREFIX" "$ws" -k 2>/dev/null; fi
    sleep 2
}

if [[ $NO_LAUNCH -eq 1 ]] || ! command -v umu-run >/dev/null 2>&1; then
    [[ $NO_LAUNCH -eq 0 ]] && warn "umu-run is missing: skipping every Proton test"
else
    say "3. Proton plumbing (first run downloads the Steam Linux Runtime and Proton; be patient)"
    PLOG="${LOGS}/plumbing.log"; : >"$PLOG"
    umu wineboot -u >>"$PLOG" 2>&1 && ok "prefix initialised: $PREFIX" || warn "wineboot failed, see $PLOG"

    out="$(cd /tmp && AL_SPIKE=hello-from-linux umu cmd.exe /c 'echo ENV=%AL_SPIKE% & cd' 2>>"$PLOG" | tr -d '\r')"
    if grep -q 'ENV=hello-from-linux' <<<"$out"; then ok "env vars and stdout reach the Windows process"; r_env=yes; else warn "env/stdout test failed: $out"; r_env=no; fi
    cwd_line="$(grep -E '^[A-Z]:\\' <<<"$out" | head -n1)"
    ok "working directory seen by Windows when started from /tmp: ${cwd_line:-unknown}"

    out="$(printf 'typed-input\r\n' | umu cmd.exe /v:on /c 'set /p X= & echo GOT=!X!' 2>>"$PLOG" | tr -d '\r')"
    if grep -q 'GOT=typed-input' <<<"$out"; then ok "stdin reaches the Windows process"; r_stdin=yes; else warn "stdin test failed: $out"; r_stdin=no; fi
    row "Proton plumbing" "env+stdout: $r_env, stdin: $r_stdin" "cwd from /tmp: ${cwd_line:-unknown}; Proton: $PROTON"

    if [[ -n "$GAME_EXE" ]]; then
        wexe="$(winpath "$GAME_EXE")"
        out="$(umu cmd.exe /c "if exist \"$wexe\" (echo FOUND) else (echo MISSING)" 2>>"$PLOG" | tr -d '\r')"
        if grep -q FOUND <<<"$out"; then ok "Z:\\ path to the game resolves ($wexe)"; r_z=yes
        else warn "game exe not visible inside Proton: $wexe (outside \$HOME? the launcher adds PRESSURE_VESSEL_FILESYSTEMS_RW)"; r_z=no; fi
        row "Z: path" "$r_z" "$wexe"
    fi
fi

# ---------------------------------------------------------------- 4. game launches
launch_test() {
    # launch_test NAME EXE [ENV=VAL ...] -- ARGS...
    local name="$1" exe="$2"; shift 2
    local envs=()
    while [[ $# -gt 0 && "$1" != "--" ]]; do envs+=("$1"); shift; done
    [[ "${1:-}" == "--" ]] && shift
    local log="${LOGS}/run-${name}.log"; : >"$log"

    say "Launching $name for up to ${SECONDS_PER_RUN}s; log: $log"
    echo "  > $exe $*"
    (
        cd "$(dirname "$exe")" || exit 1
        exec setsid env "${envs[@]}" WINEPREFIX="$PREFIX" GAMEID="umu-default" STORE="none" PROTONPATH="$PROTON" \
            PRESSURE_VESSEL_FILESYSTEMS_RW="${GAME_FOLDER:-/nonexistent}:${SOURCES}" \
            umu-run "$exe" "$@" >>"$log" 2>&1 </dev/null
    ) &
    local pid=$! t=0
    while kill -0 "$pid" 2>/dev/null && [[ $t -lt $SECONDS_PER_RUN ]]; do sleep 1; t=$((t + 1)); done
    local exited="no"; kill -0 "$pid" 2>/dev/null || exited="yes (after ${t}s)"
    ask "$name: what did you see (e.g. 'menu', 'black window', 'crash', 'no window')?"
    local seen="$REPLY"
    stop_group "$pid"
    local left; left="$(leftovers | tr '\n' ' ')"
    if [[ -z "$left" ]]; then ok "stop: nothing left behind"; else warn "stop: still running: $left"; fi
    local lines; lines="$(wc -l <"$log")"
    tail -n 8 "$log" | sed 's/^/      /'
    row "Run $name" "${seen:--}" "exited by itself: $exited; log lines: $lines; leftovers: ${left:-none}"
}

if [[ $NO_LAUNCH -eq 0 && -n "$GAME_FOLDER" ]] && command -v umu-run >/dev/null 2>&1; then
    [[ -f "$GAME_EXE" ]] || warn "game exe not found: $GAME_EXE"
    say "4. Game launches (each one is stopped with the launcher's stop sequence)"
    for id in "${RUNNER_LIST[@]}"; do
        exe="${EXE[$id]:-}"
        [[ -n "$exe" ]] || continue
        if [[ "$(runner_style "$id")" == "xcl" ]]; then
            launch_test "$id" "$exe" XCL_DATA_ROOT="$(winpath "${WORK}/xcl-data")" XCL_DEVICE_TYPE=anaconda \
                -- run "$(winpath "$GAME_FOLDER")"
        else
            launch_test "$id" "$exe" VICTORY_NO_WATCHDOG=1 -- run "$(winpath "$GAME_EXE")" --execute --console series-x
        fi
    done

    [[ -n "$DARNER" && -f "$DARNER" ]] && launch_test darner "$DARNER" PROTON_ENABLE_NVAPI=1 --
    [[ -n "$LEILA" && -f "$LEILA" ]] && launch_test leila "$LEILA" --
    [[ -n "$FOXHOUND" && -f "$FOXHOUND" ]] && launch_test foxhound "$FOXHOUND" PROTON_ENABLE_NVAPI=1 --
fi

# ---------------------------------------------------------------- results
{
    echo
    echo "## Spike run $STAMP"
    echo
    echo "| Area | Result | Notes |"
    echo "|---|---|---|"
    printf '%s\n' "${ROWS[@]}"
} >>"$RESULTS"
say "Results appended to $RESULTS"
printf '%s\n' "${ROWS[@]}"
