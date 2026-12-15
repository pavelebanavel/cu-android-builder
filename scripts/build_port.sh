#!/usr/bin/env bash
# Build the port APK end to end.
#
#   scripts/build_port.sh [--install] [--out build/probe-game.apk]
#
# Three steps that have to agree with each other, so they live in one place:
#
# 1. Unity builds the player skeleton (IL2CPP, arm64, GLES3) into build/probe.apk.
#    The game's own data is not part of it -- work/stage-neutral holds the transplanted
#    game content and is reused as-is.
# 2. The fresh player's code goes into the stage: libil2cpp.so, global-metadata.dat and
#    two JSON files that the IL2CPP runtime reads to find [RuntimeInitializeOnLoadMethod]
#    hooks (without them nothing initialises). The stage's classes.dex is replaced by the
#    built one and the manifest is pointed at the port's own UnityPlayerActivity -- see
#    scripts/patch_activity.py for why right-click needs that.
# 3. The stage is zipped, aligned and signed (scripts/package_apk.py).
#
# Unity extracts global-metadata.dat into the app's external files dir once and does not
# refresh it on update, so --install clears those caches before starting the game;
# otherwise a rebuilt APK crashes with SIGSEGV on launch.
set -euo pipefail

cd "$(dirname "$0")/.."
ROOT=$PWD
OUT=$ROOT/build/probe-game.apk
PLAYER=$ROOT/build/probe.apk
DO_INSTALL=0

while [ $# -gt 0 ]; do
  case $1 in
    --install) DO_INSTALL=1 ;;
    --out) OUT=$2; shift ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
  shift
done

export ANDROID_SDK_ROOT=${PORT_SDK:-$ROOT/work/sdk}
export ANDROID_NDK_ROOT=${ANDROID_NDK_ROOT:-$HOME/Android/ndk/27.2.12479018}
UNITY_DIR=${PORT_UNITY:-$ROOT/unity/2022.3.62f3}
export JAVA_HOME=$UNITY_DIR/Editor/PlaybackEngines/AndroidPlayer/OpenJDK
export PORT_BACKEND=il2cpp
export PORT_OUT=$PLAYER

# The build hook patches Assembly-CSharp in-process during the Unity build, so the
# converter and the converted mods have to be ready before Unity starts.
export PORT_MODS=$ROOT/unity/Port/Assets/Plugins/Mods
export PORT_MODCONV=$ROOT/tools/modconv/bin/Release/net10.0/modconv.dll
export PORT_UNITY_MANAGED=$UNITY_DIR/Editor/Data/Managed
export PORT_BEPINEX_CORE=${PORT_BEPINEX_CORE:-"$HOME/Games/Casualties Unknown/BepInEx/core"}
export PORT_DOTNET=${PORT_DOTNET:-dotnet}

echo "--- converter"
dotnet build "$ROOT/tools/modconv/modconv.csproj" -c Release -v q >/dev/null

echo "--- mods"
if [ -n "${PORT_SKIP_MODS:-}" ]; then
  echo "kept as built (PORT_SKIP_MODS)"
else
  "$ROOT/scripts/prepare_mods.sh" | tail -3
fi

# The mods' FieldRefAccess rewriting needs the unpatched Assembly-CSharp as a reference,
# so prepare_mods runs first. The player build then has to recompile that assembly: the
# build hook only fires on a fresh compile, and the copy the previous build left behind is
# already patched (patching it again would duplicate every prefix).
rm -f "$ROOT/unity/Port/Library/ScriptAssemblies/Assembly-CSharp.dll" \
      "$ROOT/unity/Port/Library/Bee/PlayerScriptAssemblies/Assembly-CSharp.dll"

# Unity refuses to build with a stale editor prefs file after a failed run.
[ -n "${PORT_KEEP_PREFS:-}" ] || rm -rf "$HOME/.config/unity3d/prefs"
mkdir -p "$ROOT/logs"
echo "--- unity build"
"$UNITY_DIR/Editor/Unity" -quit -batchmode -nographics \
  -projectPath "$ROOT/unity/Port" -buildTarget Android \
  -executeMethod BuildScript.BuildOnly -logFile "$ROOT/logs/build.log" 2>&1 | tail -2 || true
if ! grep -q "Build Finished, Result: Success" "$ROOT/logs/build.log"; then
  echo "unity build failed:" >&2
  grep -E "error CS[0-9]+|^Error:|BuildFinished" "$ROOT/logs/build.log" | head -20 >&2
  exit 1
fi

echo "--- stage"
STAGE=${PORT_STAGE:-$ROOT/work/stage-neutral}
# With PORT_GAME_DATA set the stage is rebuilt from the game's own files every time.
if [ -n "${PORT_GAME_DATA:-}" ]; then
  python3 scripts/stage_apk.py "$PLAYER" "$PORT_GAME_DATA" "$STAGE" | tail -3
  python3 scripts/patch_assets.py "$STAGE" "$PLAYER" > "$ROOT/logs/patch_assets.log" 2>&1 ||
    { tail -20 "$ROOT/logs/patch_assets.log" >&2; exit 1; }
else
  # Shader programs live in the stage's serialized data, but they are compiled from the
  # Unity project into the fresh player. A cached stage would otherwise keep the program
  # from whenever it was last re-staged: that is how the hand-ported RainShader (Fungal
  # Pools) and, before it, Snowfall/FogShader reached the test build but not the APK.
  # Re-sync only the shaders; textures and player settings stay cached.
  echo "--- stage shaders"
  python3 scripts/patch_assets.py "$STAGE" "$PLAYER" --shaders-only
fi
python3 scripts/patch_activity.py "$PLAYER" "$STAGE"
python3 scripts/patch_manifest.py "$STAGE" android.permission.VIBRATE
unzip -p "$PLAYER" lib/arm64-v8a/libil2cpp.so > "$STAGE/lib/arm64-v8a/libil2cpp.so"
unzip -p "$PLAYER" assets/bin/Data/Managed/Metadata/global-metadata.dat > "$STAGE/assets/bin/Data/Managed/Metadata/global-metadata.dat"
unzip -p "$PLAYER" assets/bin/Data/RuntimeInitializeOnLoads.json > "$STAGE/assets/bin/Data/RuntimeInitializeOnLoads.json"
unzip -p "$PLAYER" assets/bin/Data/ScriptingAssemblies.json > "$STAGE/assets/bin/Data/ScriptingAssemblies.json"

# IL2CPP stores embedded assembly resources (QoL's locale JSON, its UI images, ...) in
# one <assembly>-resources.dat per assembly, loaded from Data/Managed/Resources. The stage
# keeps a copy from whenever it was made, so a mod added later silently loses every
# embedded resource; replace the whole folder with the player's.
rm -rf "$STAGE/assets/bin/Data/Managed/Resources"
mkdir -p "$STAGE/assets/bin/Data/Managed/Resources"
unzip -o -q "$PLAYER" 'assets/bin/Data/Managed/Resources/*' -d "$STAGE"

echo "--- icons"
python3 scripts/patch_icons.py "$STAGE" "$PLAYER"

echo "--- package"
python3 scripts/package_apk.py "$STAGE" "$OUT" --store-data | tail -1

if [ "$DO_INSTALL" = 1 ]; then
  PKG=com.pavelebanavel.casualtiesunknown.port
  echo "--- install"
  adb install -r -d "$OUT" | tail -1
  adb shell "rm -rf /sdcard/Android/data/$PKG/files/il2cpp /sdcard/Android/data/$PKG/files/.port-unpack"
  adb shell am force-stop "$PKG"
  adb logcat -c
  adb shell am start -n "$PKG/com.pavlevan.ports.UnityPlayerActivity" >/dev/null
fi
