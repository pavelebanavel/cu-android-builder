#!/usr/bin/env bash
# Prepare the test phone (OPPO CPH1931, SD665, 3 GB, Android 10) for running the port.
#
# Why: the game peaks at ~2.1 GB on the desktop, the phone has 2.7 GB total and ~1 GB free.
# Every megabyte held by ColorOS bloat is a megabyte the game does not get, and ColorOS
# freezer/OTA services are exactly the things that kill a 400 MB APK mid-run.
#
# Everything here is reversible: `pm disable-user` is undone by `pm enable` (see
# restore_device.sh, generated next to this script's output list).
#
#   scripts/prepare_device.sh          # apply
#   scripts/prepare_device.sh --dry    # print what would be touched
set -u
DRY=0
[ "${1:-}" = "--dry" ] && DRY=1
OUT=$(cd "$(dirname "$0")/.." && pwd)/work/phone
mkdir -p "$OUT"
ADB=${ADB:-adb}

# Bloat that costs RAM/CPU or interrupts a fullscreen game. Deliberately conservative:
# telephony, systemui, launcher, settings, packageinstaller, permissioncontroller and
# every Qualcomm/IMS service are left alone.
PKGS="
com.heytap.mcs
com.coloros.sau
com.coloros.sauhelper
com.oppo.ota
com.oppo.otaui
com.nearme.romupdate
com.oppo.tzupdate
com.coloros.deepthinker
com.coloros.athena
com.dolby.daxservice
com.oppo.multimedia.dolby
com.oppo.smartvolume
com.android.bluetooth
com.android.bluetoothmidiservice
com.android.nfc
com.dsi.ant.server
com.coloros.gamespace
com.coloros.floatassistant
com.coloros.oshare
com.coloros.wifibackuprestore
com.coloros.backuprestore.remoteservice
com.heytap.datamigration
com.coloros.healthcheck
com.coloros.healthservice
com.oppo.qualityprotect
com.coloros.oppoguardelf
com.oppo.resmonitor
com.coloros.safecenter
com.coloros.ocrservice
com.coloros.translate.engine
com.coloros.sceneservice
com.coloros.ocs.opencapabilityservice
com.coloros.childrenspace
com.coloros.focusmode
com.coloros.lockassistant
com.coloros.blacklist
com.coloros.blacklistapp
com.oppo.quicksearchbox
com.oppo.postmanservice
com.oppo.nw
com.oppo.rftoolkit
com.oppo.wifiage
com.oppo.wifirf
com.oppo.bttestmode
com.oppo.lfeh
com.oppo.mimosiso
com.oppo.engineermode
com.oppo.engineermode.camera
com.oppo.engineermode.network
com.nearme.atlas
com.oppo.atlas
com.google.android.webview
com.google.android.apps.restore
com.google.android.onetimeinitializer
com.google.android.setupwizard
com.google.android.configupdater
com.google.android.feedback
com.google.android.gmsintegration
com.google.android.tag
com.google.android.printservice.recommendation
com.google.android.apps.work.oobconfig
com.google.ar.core
com.facebook.appmanager
com.facebook.system
"

# Third-party apps that only burn memory on a dedicated test phone.
# Termux and the keyboard stay: Termux is a shell on the device, the IME may be needed
# for in-game text entry.
USER_PKGS="
com.follow.clashx
com.newoether.agora
com.google.ar.lens
com.coloros.oppopods
com.sadellie.unitto
io.github.aedev.flow
io.github.jqssun.helium
me.zhanghai.android.files
"

run() {
  if [ "$DRY" = 1 ]; then echo "+ $*"; else "$@"; fi
}

echo "# disabling system bloat"
: >"$OUT/disabled-by-us.txt"
for p in $PKGS; do
  if $ADB shell pm list packages -e | grep -qx "package:$p"; then
    echo "+ disable $p"
    run $ADB shell pm disable-user --user 0 "$p" >/dev/null 2>&1
    echo "$p" >>"$OUT/disabled-by-us.txt"
  fi
done

echo "# disabling spare user apps"
for p in $USER_PKGS; do
  if $ADB shell pm list packages -e | grep -qx "package:$p"; then
    echo "+ disable $p"
    run $ADB shell pm disable-user --user 0 "$p" >/dev/null 2>&1
    echo "$p" >>"$OUT/disabled-by-us.txt"
  fi
done

echo "# stopping everything still running from those lists"
for p in $PKGS $USER_PKGS; do
  run $ADB shell am force-stop "$p" >/dev/null 2>&1
done

echo "# killing background processes"
run $ADB shell am kill-all >/dev/null 2>&1

echo "# device settings"
run $ADB shell settings put global animator_duration_scale 0
run $ADB shell settings put global transition_animation_scale 0
run $ADB shell settings put global window_animation_scale 0
run $ADB shell settings put global wifi_scan_always_enabled 0
run $ADB shell settings put system screen_brightness_mode 0
run $ADB shell settings put system screen_brightness 160
run $ADB shell settings put system screen_off_timeout 1800000
run $ADB shell svc power stayon usb
run $ADB shell settings put global development_settings_enabled 1
# bigger logcat ring, so a crash is still readable after a long run
run $ADB shell logcat -G 16M >/dev/null 2>&1

echo
echo "# memory now"
$ADB shell grep -E "MemTotal|MemAvailable" /proc/meminfo
$ADB shell dumpsys meminfo 2>/dev/null | sed -n '/Total PSS by process/,/^$/p' | head -8
