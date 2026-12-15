#!/usr/bin/env bash
# Convert all mods from BepInEx/plugins into Assets/Plugins/Mods for the build.
# Usage: scripts/prepare_mods.sh
#
# The script must be run from the project root (where unity/Port and tools/modconv are).
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT=$PWD
MODS_SRC=${PORT_MODS_SRC:-"$HOME/Games/Casualties Unknown/BepInEx/plugins"}
MODS_DST="$ROOT/unity/Port/Assets/Plugins/Mods"
CONVERTER="$ROOT/tools/modconv/bin/Release/net10.0/modconv.dll"
UNITY_DIR=${PORT_UNITY:-$ROOT/unity/2022.3.62f3}
UNITY_MANAGED="$UNITY_DIR/Editor/Data/Managed"
BEPINEX_CORE=${PORT_BEPINEX_CORE:-"$HOME/Games/Casualties Unknown/BepInEx/core"}

mkdir -p "$MODS_DST"
# Mods removed from the source folder must not linger in the build.
rm -f "$MODS_DST"/*.dll

# 1. Build and copy runtime shims (each has its own dotnet project)
dotnet build "$ROOT/tools/modsupport/harmony/0Harmony.csproj" -c Release -v q | { grep -E ' error ' || true; }
dotnet build "$ROOT/tools/modsupport/bepinex/BepInEx.csproj" -c Release -v q | { grep -E ' error ' || true; }
cp "$ROOT/tools/modsupport/harmony/bin/Release/netstandard2.0/0Harmony.dll" "$MODS_DST/"
cp "$ROOT/tools/modsupport/bepinex/bin/Release/netstandard2.1/BepInEx.dll" "$MODS_DST/"

# QoL references DiscordRPC 1.6.1.70 (costura-merged on Windows). The real assembly
# pulls in Microsoft.Win32.Registry, so the build uses a stub with the same name that
# declares only the members QoL touches and reports "not initialized".
dotnet build "$ROOT/tools/modsupport/discordrpc/discordrpc.csproj" -c Release -v q | { grep -E ' error ' || true; }
cp "$ROOT/tools/modsupport/discordrpc/bin/Release/netstandard2.0/DiscordRPC.dll" "$MODS_DST/"

# 2. Rewrite each mod
#    The mod assembly is rewritten to normalize references and replace FieldRefAccess
#    with baked delegates pointing at accessors in the game assembly. An accessor
#    manifest is produced.
#
#    The rewritten mods are placed in the same Mods folder and the manifest accumulates
#    into portmods.accessors.

MANIFEST="$MODS_DST/portmods.accessors"
: > "$MANIFEST"

# The rewrite resolves the game's own types (Body, PlayerCamera, ...) through this
# assembly. Without it every FieldRefAccess site degrades to "cannot resolve" and the mods
# come out with no accessors at all -- which only shows up later as missing behaviour on
# the phone, so refuse to produce them.
GAME_REF="$ROOT/unity/Port/Library/ScriptAssemblies/Assembly-CSharp.dll"
if [ ! -f "$GAME_REF" ]; then
  echo "prepare_mods: $GAME_REF is missing." >&2
  echo "  Run a player build (or a script compile) first: the mods are rewritten against it." >&2
  exit 1
fi

SEARCH_DIRS=(
  "$ROOT/unity/Port/Library/ScriptAssemblies"
  "$UNITY_MANAGED/UnityEngine"
  "$UNITY_MANAGED"
  "$BEPINEX_CORE"
  "$MODS_DST"
)

rewrite_mod() {
  local src="$1"
  local base=$(basename "$src")
  local dst="$MODS_DST/$base"
  echo "rewriting $base"
  dotnet "$CONVERTER" rewrite "$src" "$dst" \
    --search "${SEARCH_DIRS[@]}" \
    --accessors-out "$MANIFEST"
}

shopt -s nullglob
MODS=("$MODS_SRC"/*.dll)
for mod in "${MODS[@]}"; do
  case $(basename "$mod") in
    0Harmony.dll|BepInEx.dll|DiscordRPC.dll) continue ;;  # replaced by the shims above
  esac
  rewrite_mod "$mod"
done

# 3. Dedup the manifest (it accumulates from all three mods)
sort -u "$MANIFEST" -o "$MANIFEST"
if [ ! -s "$MANIFEST" ] && [ -f "$MODS_SRC/ComfortsUnknown.Performance.dll" ]; then
  echo "prepare_mods: no field accessors were produced; the mods would be missing behaviour." >&2
  exit 1
fi
echo "prepared mods -> $MODS_DST"
echo "manifest lines: $(wc -l < "$MANIFEST")"
