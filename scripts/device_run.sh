#!/usr/bin/env bash
# Launch the port on the test phone, capture what it says and what it draws.
#
#   scripts/device_run.sh [seconds] [tag]
#
# Writes to work/phone/<tag>/: logcat.txt, shot-*.png, meminfo.txt
# The point is a repeatable loop: clear logcat, start, wait, screenshot, memory, dump log.
set -u
SECS=${1:-40}
TAG=${2:-run}
PKG=com.pavelebanavel.casualtiesunknown.port
# The port's own activity (sits in front of Unity's player so a mouse-sourced BACK can be
# turned back into a right click); scripts/patch_activity.py points the manifest at it.
ACT=$PKG/com.pavlevan.ports.UnityPlayerActivity
OUT=$(cd "$(dirname "$0")/.." && pwd)/work/phone/$TAG
mkdir -p "$OUT"
ADB=${ADB:-adb}

$ADB logcat -c
$ADB shell am force-stop "$PKG"
# keep the process out of Doze/AppFreezer while we watch it
$ADB shell cmd deviceidle whitelist +"$PKG" >/dev/null 2>&1
$ADB shell am set-standby-bucket "$PKG" active >/dev/null 2>&1
$ADB shell am start -n "$ACT" >"$OUT/am-start.txt" 2>&1
sleep 2

for i in $(seq 1 "$SECS"); do
  sleep 1
  if [ $((i % 10)) -eq 0 ]; then
    $ADB exec-out screencap -p >"$OUT/shot-$(printf '%03d' "$i").png" 2>/dev/null
    $ADB shell dumpsys meminfo "$PKG" 2>/dev/null | sed -n '1,12p' >"$OUT/meminfo-$i.txt"
  fi
  # stop early if the process is gone
  if ! $ADB shell pidof "$PKG" >/dev/null 2>&1; then
    echo "process gone after ${i}s"
    break
  fi
done

$ADB logcat -d >"$OUT/logcat.txt" 2>&1
$ADB exec-out screencap -p >"$OUT/shot-final.png" 2>/dev/null
$ADB shell dumpsys meminfo "$PKG" 2>/dev/null | sed -n '1,20p' >"$OUT/meminfo.txt"

echo "--- interesting log lines"
grep -iE "PORT |Language missing|il2cpp|FATAL|AndroidRuntime|lowmemorykiller|kill|Unity *$|Exception" "$OUT/logcat.txt" | tail -25
echo "--- memory"
head -12 "$OUT/meminfo.txt"
echo "--- last shots"
ls -la "$OUT"/shot-*.png 2>/dev/null | tail -3
