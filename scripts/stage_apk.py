#!/usr/bin/env python3
"""Stage a transplanted APK: donor player skeleton + the game's data folder.

    python3 scripts/stage_apk.py build/donor.apk "<game>/<Game>_Data" work/stage

Two backends, picked by what the donor APK contains:

Mono (donor has `Managed/*.dll`): the donor's data dir is wiped and refilled with the
game's, then the donor's BCL/engine assemblies replace the game's Windows ones (a Windows
BCL P/Invokes kernel32; on the phone that is a hang, not an error).

IL2CPP (donor has `Managed/Metadata/global-metadata.dat`): the donor's data dir stays and
only the game's *content* is overlaid — levels, globalgamemanagers, assets, resource
streams. The IL2CPP runtime half (libil2cpp.so, global-metadata.dat, the builtin resource
files that Unity itself compiled for GLES3) is exactly what we must keep, and the game's
Mono assemblies are useless here.

Both: `Plugins/` is dropped (x86_64 Windows DLLs: Steam, Burst, named pipe), `boot.config`
is dropped (it describes a Windows player), and `Lang/` + `custommusic/` go to the APK's
StreamingAssets area instead of the data dir.

Asset surgery (shaders, texture formats, player settings) is `patch_assets.py`; this
script only decides which file goes where and proves the counts.
"""
import argparse
import json
import os
import shutil
import sys
import tempfile
import zipfile

# files in the game's data folder that must NOT be transplanted as-is
SKIP_DIRS = ("Managed", "Plugins")
SKIP_FILES = ("boot.config",)

# IL2CPP: the donor's player runtime and its Editor-compiled builtin resources win
IL2CPP_SKIP_FILES = ("boot.config", "app.info", "ScriptingAssemblies.json",
                     "RuntimeInitializeOnLoads.json",
                     "Resources/unity_builtin_extra", "Resources/unity default resources",
                     "unity default resources")
# user-facing files the game reads from Application.dataPath on Windows; on Android they
# live in the APK's StreamingAssets area
STREAMING_DIRS = ("Lang", "custommusic")

# assemblies the game ships that the donor also ships: the donor's copy wins
BCL_PREFIXES = ("mscorlib", "netstandard", "System", "Mono.", "UnityEngine", "Unity.",
                "Microsoft.CSharp")


def die(msg):
    print("FATAL: " + msg, file=sys.stderr)
    raise SystemExit(1)


def unzip_apk(apk, dest):
    if os.path.isdir(dest):
        shutil.rmtree(dest)
    os.makedirs(dest)
    with zipfile.ZipFile(apk) as z:
        z.extractall(dest)
    return dest


def stage_data(game_data, dest):
    """Copy the game's data over the donor's, keeping the donor's Managed as the base."""
    data_dir = os.path.join(dest, "assets", "bin", "Data")
    if not os.path.isdir(data_dir):
        die("donor APK has no assets/bin/Data")

    donor_managed = os.path.join(data_dir, "Managed")
    if not os.path.isdir(donor_managed):
        die("donor APK has no Managed/ — is it a Mono build?")

    # the donor's data dir is about to be replaced, so keep its Managed/ and the two
    # manifests somewhere safe first: they are the half of the port the game lacks
    keep = tempfile.mkdtemp(prefix="donor-managed-")
    shutil.copytree(donor_managed, os.path.join(keep, "Managed"))
    for name in ("ScriptingAssemblies.json", "RuntimeInitializeOnLoads.json"):
        p = os.path.join(data_dir, name)
        if os.path.exists(p):
            shutil.copy2(p, os.path.join(keep, name))
    donor_managed = os.path.join(keep, "Managed")

    # wipe everything the donor put there, Managed is re-seeded from the game
    for name in os.listdir(data_dir):
        p = os.path.join(data_dir, name)
        if os.path.isdir(p):
            shutil.rmtree(p)
        else:
            os.remove(p)

    copied = 0
    for root, dirs, files in os.walk(game_data):
        rel_root = os.path.relpath(root, game_data)
        top = rel_root.split(os.sep)[0]
        if top in SKIP_DIRS:
            dirs[:] = []
            continue
        for f in files:
            if rel_root == "." and f in SKIP_FILES:
                continue
            src = os.path.join(root, f)
            rel = os.path.relpath(src, game_data)
            dst = os.path.join(data_dir, rel)
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            shutil.copy2(src, dst)
            copied += 1
    print(f"staged {copied} game data files")

    # game assemblies, then the donor's BCL/engine assemblies on top
    game_managed = os.path.join(game_data, "Managed")
    out_managed = os.path.join(data_dir, "Managed")
    os.makedirs(out_managed, exist_ok=True)
    game_dlls = [f for f in os.listdir(game_managed) if f.endswith(".dll")]
    for f in game_dlls:
        shutil.copy2(os.path.join(game_managed, f), os.path.join(out_managed, f))
    swapped, donor_only = 0, []
    for f in sorted(os.listdir(donor_managed)):
        if not f.endswith(".dll"):
            continue
        src = os.path.join(donor_managed, f)
        dst = os.path.join(out_managed, f)
        existed = os.path.exists(dst)
        shutil.copy2(src, dst)
        if existed:
            swapped += 1
        else:
            donor_only.append(f)
    print(f"managed: {len(game_dlls)} game assemblies, {swapped} replaced by the donor's, "
          f"{len(donor_only)} added: {', '.join(donor_only)}")
    if swapped < 15:
        die(f"swapped only {swapped} assemblies — the donor Managed/ looks wrong")

    # JSON manifests
    merge_manifests(data_dir, donor_managed)
    fix_builtin_paths(data_dir)
    return data_dir


def fix_builtin_paths(data_dir):
    """Move the builtin resources file where the Android player looks for it.

    A Windows player keeps `Resources/unity default resources`; the Android player opens
    `assets/bin/Data/unity default resources` (the donor APK proves the path — its own
    `Library/unity default resources` external resolves to the data root). `unity_builtin_extra`
    stays under `Resources/` on both platforms.
    """
    src = os.path.join(data_dir, "Resources", "unity default resources")
    dst = os.path.join(data_dir, "unity default resources")
    if os.path.exists(src):
        shutil.move(src, dst)
        print(f"builtin: Resources/unity default resources -> unity default resources")
    if not os.path.exists(dst):
        die("no unity default resources — the player would start without builtin assets")


def place(dst, src):
    """Copy one staged file, dropping a previous build's split parts for the same name.

    The donor APK stores its own data files as `<name>.splitN`, and our staging leaves
    those in place when it overwrites `<name>` with the game's single file. Packaging
    would then emit both, and the stale parts would win inside the zip.
    """
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    d, base = os.path.dirname(dst), os.path.basename(dst)
    for f in os.listdir(d):
        if f.startswith(base + ".split"):
            os.remove(os.path.join(d, f))
    shutil.copy2(src, dst)


def il2cpp_donor(dest):
    data = os.path.join(dest, "assets", "bin", "Data")
    return os.path.exists(os.path.join(data, "Managed", "Metadata", "global-metadata.dat"))


def stage_data_il2cpp(game_data, dest):
    """Overlay the game's content on the donor's IL2CPP player; keep its runtime half.

    The game's Mono assemblies are useless here: IL2CPP runs from global-metadata.dat,
    which our build generated from the ported source. The donor's builtin resource files
    are kept too, because Unity compiled them for GLES3 while the game's carry D3D11
    programs only.
    """
    data_dir = os.path.join(dest, "assets", "bin", "Data")
    if not os.path.isdir(data_dir):
        die("donor APK has no assets/bin/Data")
    if not os.path.exists(os.path.join(dest, "lib", "arm64-v8a", "libil2cpp.so")):
        die("donor APK has no lib/arm64-v8a/libil2cpp.so — not an IL2CPP build")

    copied, kept = 0, []
    for root, dirs, files in os.walk(game_data):
        rel_root = os.path.relpath(root, game_data)
        top = rel_root.split(os.sep)[0]
        if rel_root == ".":
            dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        for f in files:
            src = os.path.join(root, f)
            rel = os.path.relpath(src, game_data).replace(os.sep, "/")
            if rel in IL2CPP_SKIP_FILES:
                kept.append(rel)
                continue
            if top in STREAMING_DIRS:
                dst = os.path.join(dest, "assets", rel)  # StreamingAssets root
            else:
                dst = os.path.join(data_dir, rel)
            place(dst, src)
            copied += 1
    print(f"staged {copied} game files; {len(kept)} player-owned files kept from the donor "
          f"({', '.join(kept)})")

    required = ("globalgamemanagers", "globalgamemanagers.assets", "resources.assets",
                "level0", "level1", "sharedassets0.assets", "sharedassets1.assets",
                "Managed/Metadata/global-metadata.dat")
    missing = [n for n in required if not os.path.exists(os.path.join(data_dir, n))]
    if missing:
        die("missing after staging: " + ", ".join(missing))
    managed = os.path.join(data_dir, "Managed")
    leaked = [f for f in os.listdir(managed) if f.endswith(".dll")]
    if leaked:
        die(f"{len(leaked)} Mono assemblies leaked into the IL2CPP data dir: {leaked[:3]}")
    return data_dir


def merge_manifests(data_dir, donor_managed):
    """Keep the game's lists; add donor entries the game lacks."""
    donor_data = os.path.join(os.path.dirname(donor_managed), "..")
    for name in ("ScriptingAssemblies.json", "RuntimeInitializeOnLoads.json"):
        donor_path = os.path.normpath(os.path.join(donor_managed, "..", name))
        game_path = os.path.join(data_dir, name)
        if not (os.path.exists(donor_path) and os.path.exists(game_path)):
            print(f"manifest {name}: skipped (missing on one side)")
            continue
        donor = json.load(open(donor_path))
        game = json.load(open(game_path))
        added = 0
        if name == "ScriptingAssemblies.json":
            have = set(game.get("names", []))
            for n in donor.get("names", []):
                if n not in have:
                    game.setdefault("names", []).append(n)
                    added += 1
        else:
            have = {(e.get("assemblyName"), e.get("nameSpace"), e.get("className"),
                     e.get("methodName")) for e in game.get("root", [])}
            for e in donor.get("root", []):
                key = (e.get("assemblyName"), e.get("nameSpace"), e.get("className"),
                       e.get("methodName"))
                if key not in have:
                    game.setdefault("root", []).append(e)
                    added += 1
        json.dump(game, open(game_path, "w"), indent=1)
        print(f"manifest {name}: kept the game's, added {added} donor entries")


def report(dest):
    data = os.path.join(dest, "assets", "bin", "Data")
    total = sum(os.path.getsize(os.path.join(r, f)) for r, _, fs in os.walk(dest) for f in fs)
    data_size = sum(os.path.getsize(os.path.join(r, f)) for r, _, fs in os.walk(data) for f in fs)
    print(f"stage: {total / 1e6:.0f} MB total, data {data_size / 1e6:.0f} MB")
    lib_root = os.path.join(dest, "lib")
    for abi in sorted(os.listdir(lib_root)):
        libs = sorted(os.listdir(os.path.join(lib_root, abi)))
        print(f"libs[{abi}]:", ", ".join(libs))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("donor_apk")
    ap.add_argument("game_data")
    ap.add_argument("dest")
    a = ap.parse_args()
    unzip_apk(a.donor_apk, a.dest)
    if il2cpp_donor(a.dest):
        print("backend: IL2CPP (donor carries global-metadata.dat)")
        stage_data_il2cpp(a.game_data, a.dest)
    else:
        print("backend: Mono (donor carries Managed/*.dll)")
        stage_data(a.game_data, a.dest)
    report(a.dest)


if __name__ == "__main__":
    main()
