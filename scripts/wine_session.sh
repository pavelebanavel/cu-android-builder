#!/usr/bin/env bash
# Long-lived reference session: Xvfb :99 + the shipped game, so that xdotool can drive
# the UI and `import` can capture frames from another shell.
#
#   scripts/wine_session.sh            # foreground, stays up until killed
#   DISPLAY=:99 xdotool mousemove 960 540 click 1
#   DISPLAY=:99 import -window root shot.png
set -u
GAME="/home/pavelebanavel/Games/Casualties Unknown"
DISPLAY_NUM=${DISPLAY_NUM:-99}
OUT=${OUT:-/home/pavelebanavel/Projects/cu-android/work/wine-session}
mkdir -p "$OUT"

if ! xdpyinfo -display ":$DISPLAY_NUM" >/dev/null 2>&1; then
  Xvfb ":$DISPLAY_NUM" -screen 0 1920x1080x24 +extension GLX +render -noreset \
    >"$OUT/xvfb.log" 2>&1 &
  for _ in $(seq 1 50); do
    xdpyinfo -display ":$DISPLAY_NUM" >/dev/null 2>&1 && break
    sleep 0.2
  done
fi

cd "$GAME" || exit 1
export DISPLAY=":$DISPLAY_NUM"
export WINEDEBUG=${WINEDEBUG:-fixme-all}
echo "starting game on :$DISPLAY_NUM, log $OUT/unity.log"
wine CasualtiesUnknown.exe -screen-fullscreen 0 -screen-width 1920 -screen-height 1080 \
  -logFile "$OUT/unity.log" >"$OUT/wine.log" 2>&1
echo "game exited"
