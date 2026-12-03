#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
#
# Starts the AppImage once with AL_SMOKE_TEST=1: it opens the window, shows every page and quits. Uses a throwaway
# data folder, so your settings are not touched, and xvfb-run when there is no display (CI).
#
#   packaging/appimage/smoke-test.sh [path/to/AmericasLauncher-x86_64.AppImage]
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
image=$(readlink -f "${1:-$root/AmericasLauncher-x86_64.AppImage}")
[[ -x $image ]] || { echo "smoke-test: $image is missing or not executable" >&2; exit 1; }

data=$(mktemp -d)
log=$data/smoke.log
trap 'rm -rf -- "${data:?}"' EXIT

run=("$image" --appimage-extract-and-run)
if [[ -z ${DISPLAY:-}${WAYLAND_DISPLAY:-} ]]; then
    command -v xvfb-run >/dev/null || { echo "smoke-test: no display and no xvfb-run" >&2; exit 1; }
    run=(xvfb-run -a "${run[@]}")
fi

# TMPDIR: --appimage-extract-and-run unpacks into $TMPDIR and, with the pinned runtime, leaves the copy behind; this
# way it goes with the throwaway folder.
status=0
XDG_DATA_HOME=$data TMPDIR=$data AL_SMOKE_TEST=1 timeout 180 "${run[@]}" >"$log" 2>&1 || status=$?
cat "$log"

grep -q "window ready." "$log" || { echo "smoke-test: FAILED (the window never opened, exit $status)" >&2; exit 1; }
grep -q "pages shown." "$log" || { echo "smoke-test: FAILED (pages did not all show, exit $status)" >&2; exit 1; }
[[ $status -eq 0 ]] || { echo "smoke-test: FAILED (exit $status)" >&2; exit 1; }
echo "smoke-test: OK"
