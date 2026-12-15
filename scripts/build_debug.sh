#!/usr/bin/env bash
# Build the port with the debug shell (see notes in scripts/cushell.py).
#
#   scripts/build_debug.sh [--install]      # ANDROID_SERIAL picks the phone
#
# Uses its own stage (work/stage-debug) so the release stage never holds debug code.
# Mods are kept as already built; run scripts/build_port.sh once if there are none.
set -euo pipefail
cd "$(dirname "$0")/.."
[ -d work/stage-debug ] || cp -a --reflink=auto work/stage-neutral work/stage-debug
PATH="$PWD/.venv/bin:$PATH" PORT_DEBUG_SHELL=1 PORT_SKIP_MODS=1 PORT_KEEP_PREFS=1 \
  PORT_STAGE="$PWD/work/stage-debug" \
  scripts/build_port.sh --out "$PWD/build/CasualtiesUnknown-debugshell.apk" "$@"
