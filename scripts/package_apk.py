#!/usr/bin/env python3
"""Pack a staged player tree into a signed, aligned APK the way Unity's own build does.

    python3 scripts/package_apk.py work/stage build/game.apk

Layout facts taken from the donor APK that Unity 2022.3.62f3 produced for us
(build/donor.apk), not from guesswork:

- generated data files over 1 MiB are written as `<name>.split0 .. <name>.splitN`, each
  part exactly 1 MiB except the last, and the base name is *not* present. It is a pure
  byte split (the parts concatenate back to the serialized file), an optimisation for
  seeking in uncompressed builds;
- files copied verbatim out of the Editor (`Resources/unity_builtin_extra`,
  `unity default resources`) are never split, even at 3 MB;
- everything is deflated except `resources.arsc` and a few `res/*.png`;
- `META-INF/` is the previous signature and has to go.

Then `zipalign -p -f 4` (page-align the native libs so the loader can mmap them) and
`apksigner` with the debug keystore.
"""
import argparse
import os
import shutil
import subprocess
import sys
import zipfile

SPLIT_LIMIT = 1 << 20
# copied from the Editor, not generated: Unity leaves these as single files
NEVER_SPLIT = {"Resources/unity_builtin_extra", "unity default resources"}
STORE = {"resources.arsc"}

# `--store-data` writes the player's data files into the APK uncompressed. Unity's own
# builds deflate them, which is fine when the data is a few megabytes; with 560 MB of it
# every read of a serialized file has to be inflated into the heap first. Stored entries
# are read straight out of the APK's page cache instead, so they cost clean, evictable
# pages rather than dirty heap. Costs ~120 MB of download size, buys back hundreds of MB
# of RAM on a 3 GB phone.
STORE_DATA_PREFIX = "assets/bin/Data/"

# Only the player's own serialized files are segmented. The donor APK proves the rest
# stays whole at any size: Managed/*.dll (System.Xml, 1.4 MB),
# Managed/Metadata/global-metadata.dat (9.5 MB) and the GUID-named Resources files
# (one is 1.03 MB) are all single entries.
#
# `.resS` is deliberately *not* in this list even though the format docs show a
# `sharedassets0.assets.resS.split0` example. Segmented .resS files do not load: every
# streamed texture in the three split streams (globalgamemanagers, resources,
# sharedassets0) failed with "Could not open file .../<name>.resS for read" and then
# "async texture load: failed to load <name>", 56 textures including the TextMeshPro
# atlases — the glyphs came out as solid blocks. The one .resS that stayed a single
# entry (sharedassets1, 339 KB) loaded every one of its textures. Serialized files go
# through libunity's split-aware reader (the `AndroidSplitFile` symbol), streamed texture
# data is opened by path and must be one entry.
DATA_SUFFIXES = (".assets", ".resource")


def die(msg):
    print("FATAL: " + msg, file=sys.stderr)
    raise SystemExit(1)


def is_segmented(rel):
    """Is this a player data file that Unity segments at 1 MiB?"""
    if not rel.startswith("assets/bin/Data/"):
        return False
    if rel.startswith("assets/bin/Data/Managed/"):
        return False
    if any(rel.endswith("/" + n) for n in NEVER_SPLIT):
        return False
    base = rel.rsplit("/", 1)[-1]
    if base in ("globalgamemanagers",) or (base.startswith("level") and base[5:].isdigit()):
        return True
    return base.endswith(DATA_SUFFIXES)


def split_entries(rel, path):
    """Yield (entry_name, source_path, offset, length) for one staged file."""
    size = os.path.getsize(path)
    if not (is_segmented(rel) and size > SPLIT_LIMIT):
        yield rel, path, 0, size
        return
    part, offset = 0, 0
    while offset < size:
        n = min(SPLIT_LIMIT, size - offset)
        yield f"{rel}.split{part}", path, offset, n
        offset += n
        part += 1


def build_zip(stage, out_apk, store_data=False):
    entries = 0
    raw = split = stored = 0
    with zipfile.ZipFile(out_apk, "w", zipfile.ZIP_DEFLATED, allowZip64=False) as z:
        for root, dirs, files in os.walk(stage):
            dirs.sort()
            for f in sorted(files):
                path = os.path.join(root, f)
                rel = os.path.relpath(path, stage).replace(os.sep, "/")
                if rel.startswith("META-INF/"):
                    continue
                for name, src, off, n in split_entries(rel, path):
                    if name in STORE or (store_data and name.startswith(STORE_DATA_PREFIX)):
                        method = zipfile.ZIP_STORED
                        stored += n
                    else:
                        method = zipfile.ZIP_DEFLATED
                    info = zipfile.ZipInfo(name)
                    info.compress_type = method
                    info.external_attr = 0o644 << 16
                    with open(src, "rb") as fh:
                        fh.seek(off)
                        data = fh.read(n)
                    z.writestr(info, data, compresslevel=6 if method == zipfile.ZIP_DEFLATED else None)
                    entries += 1
                    raw += n
                    if name != rel:
                        split += 1
    print(f"zip: {entries} entries ({split} split parts), {raw / 1e6:.1f} MB of data"
          + (f", {stored / 1e6:.1f} MB of it stored uncompressed" if store_data else ""))
    return entries


def tool(sdk, name):
    build_tools = os.path.join(sdk, "build-tools")
    if not os.path.isdir(build_tools):
        die(f"no build-tools under {sdk}")
    versions = sorted(os.listdir(build_tools), key=lambda v: [int(x) for x in v.split(".") if x.isdigit()])
    for v in reversed(versions):
        p = os.path.join(build_tools, v, name)
        if os.path.exists(p):
            return p
    die(f"{name} not found in any build-tools version")


def run(cmd, env):
    print("  " + " ".join(os.path.basename(c) if i == 0 else c for i, c in enumerate(cmd)))
    r = subprocess.run(cmd, env=env, capture_output=True, text=True)
    if r.returncode != 0:
        print(r.stdout[-3000:])
        print(r.stderr[-3000:])
        die(f"{os.path.basename(cmd[0])} failed with {r.returncode}")
    return r


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("stage")
    ap.add_argument("out_apk")
    ap.add_argument("--sdk", default=os.environ.get("ANDROID_SDK_ROOT", "work/sdk"))
    ap.add_argument("--java-home", default=os.environ.get("JAVA_HOME", ""))
    ap.add_argument("--keystore", default=os.path.expanduser("~/.android/debug.keystore"))
    ap.add_argument("--ks-pass", default="android")
    ap.add_argument("--ks-alias", default="androiddebugkey")
    ap.add_argument("--store-data", action="store_true",
                    help="keep assets/bin/Data uncompressed in the APK (less RAM at run time)")
    a = ap.parse_args()

    if not os.path.isdir(a.stage):
        die(f"no staged tree at {a.stage}")
    if not os.path.exists(a.keystore):
        die(f"no keystore at {a.keystore}")

    env = dict(os.environ)
    if a.java_home:
        env["JAVA_HOME"] = a.java_home
        env["PATH"] = os.path.join(a.java_home, "bin") + ":" + env.get("PATH", "")

    out_dir = os.path.dirname(os.path.abspath(a.out_apk))
    os.makedirs(out_dir, exist_ok=True)
    raw_apk = os.path.join(out_dir, ".raw-" + os.path.basename(a.out_apk))
    aligned = os.path.join(out_dir, ".aligned-" + os.path.basename(a.out_apk))
    for p in (raw_apk, aligned):
        if os.path.exists(p):
            os.remove(p)

    build_zip(a.stage, raw_apk, a.store_data)

    zipalign = tool(a.sdk, "zipalign")
    run([zipalign, "-p", "-f", "4", raw_apk, aligned], env)
    r = run([zipalign, "-c", "-v", "-p", "4", aligned], env)
    if "Verification" not in (r.stdout + r.stderr):
        print((r.stdout + r.stderr)[-1500:])
        die("zipalign verification did not report success")
    print("  zipalign: verified")

    apksigner = tool(a.sdk, "apksigner")
    run([apksigner, "sign",
         "--ks", a.keystore, "--ks-pass", f"pass:{a.ks_pass}",
         "--ks-key-alias", a.ks_alias, "--key-pass", f"pass:{a.ks_pass}",
         "--out", a.out_apk, aligned], env)
    r = run([apksigner, "verify", "--print-certs", a.out_apk], env)
    for line in r.stdout.splitlines():
        if "Signer #1 certificate DN" in line or "Verified using" in line:
            print("  " + line.strip())

    size = os.path.getsize(a.out_apk)
    print(f"signed: {a.out_apk} {size / 1e6:.1f} MB")
    for p in (raw_apk, aligned):
        if os.path.exists(p):
            os.remove(p)
    if size > 2 * 1024 ** 3:
        die("APK is over 2 GB — Android's installer will refuse it")


if __name__ == "__main__":
    main()
