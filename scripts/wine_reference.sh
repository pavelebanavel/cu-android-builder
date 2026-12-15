#!/usr/bin/env bash
# Run the shipped Windows build under Wine on a virtual display and capture frames.
#
# Why: the shaders of the original are D3D11 bytecode with Unity's reflection chunk
# stripped, so the only ground truth for "what the effect should look like" is the game
# itself. This gives reference screenshots at known game states, which the Android port
# can be compared against.
#
#   scripts/wine_reference.sh outdir [seconds] [extra unity args...]
set -u
OUT=${1:?usage: wine_reference.sh outdir [seconds] [unity args...]}
SECS=${2:-45}
shift 2 || true
GAME="/home/pavelebanavel/Games/Casualties Unknown"
mkdir -p "$OUT"
OUT=$(cd "$OUT" && pwd)
DISPLAY_NUM=${DISPLAY_NUM:-99}

if ! xdpyinfo -display ":$DISPLAY_NUM" >/dev/null 2>&1; then
  Xvfb ":$DISPLAY_NUM" -screen 0 1920x1080x24 +extension GLX +render -noreset \
    >"$OUT/xvfb.log" 2>&1 &
  XVFB_PID=$!
  for _ in $(seq 1 50); do
    xdpyinfo -display ":$DISPLAY_NUM" >/dev/null 2>&1 && break
    sleep 0.2
  done
else
  XVFB_PID=""
fi

cd "$GAME" || exit 1
export DISPLAY=":$DISPLAY_NUM"
# no WINEDLLOVERRIDES: the reference is the plain game, without BepInEx
export WINEDEBUG=${WINEDEBUG:-fixme-all}
wine CasualtiesUnknown.exe -screen-fullscreen 0 -screen-width 1920 -screen-height 1080 \
  -logFile "$OUT/unity.log" "$@" >"$OUT/wine.log" 2>&1 &
GAME_PID=$!

for i in $(seq 1 "$SECS"); do
  sleep 1
  if ! kill -0 "$GAME_PID" 2>/dev/null; then
    echo "game exited after ${i}s"
    break
  fi
  if [ $((i % 5)) -eq 0 ]; then
    import -display ":$DISPLAY_NUM" -window root "$OUT/shot-$(printf '%03d' "$i").png" 2>/dev/null
  fi
done

kill "$GAME_PID" 2>/dev/null
wait "$GAME_PID" 2>/dev/null
[ -n "$XVFB_PID" ] && kill "$XVFB_PID" 2>/dev/null
ls -la "$OUT"/*.png 2>/dev/null | tail -5
