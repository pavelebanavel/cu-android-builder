#!/usr/bin/env python3
"""Rewrite the build-target field in the serialized-file headers of a staged port.

    python3 scripts/patch_platform.py work/stage-il2cpp [--dry]

Why: we transplant the *content* of a Windows player (levels, assets, globalgamemanagers)
into an Android player. Unity stamps every serialized file with the platform it was built
for, and the player refuses to open a file stamped for someone else:

    The file can not be loaded because it was created for another build target ...
    File's Build target is: 19            (19 = StandaloneWindows64, 13 = Android)
    Unknown error occurred while loading '.../globalgamemanagers'

which on device shows up as "Unable to initialize the Unity Engine." and a black screen.
The stamp is a plain int32 right after the Unity version string in the file header, so it
can be corrected without touching any asset data.
"""
import argparse
import os
import re
import sys

# Unity's BuildTarget platform ids as they appear in the SerializedFile header.
PLATFORM_NAMES = {
    2: "WebPlayer",
    5: "StandaloneWindows",
    7: "Editor",
    9: "iOS",
    13: "Android",
    17: "WebGL",
    19: "StandaloneWindows64",
    21: "PS4",
    23: "XboxOne",
    25: "Switch",
}
ANDROID = 13

VERSION_RE = re.compile(rb"^\d+\.\d+\.\d+[abfp]\d+\x00")
# not serialized files: raw resource streams, text, and segmented parts of the above
SKIP_SUFFIXES = (".resS", ".json", ".split0", ".split1", ".split2", ".split3", ".split4",
                 ".split5", ".split6", ".split7", ".split8", ".split9")
SKIP_NAMES = {"boot.config", "unity_app_guid"}


def version_field_offset(head: bytes):
    """Offset of the int32 build-target field, or None if this is not a serialized file.

    Layout: u32 metadataSize, u32 fileSize, u32 version, u32 dataOffset, u8 endianness,
    u8[3] reserved, then the null-terminated Unity version string, then the platform id.
    """
    i = 16  # after the fixed part of the header
    m = VERSION_RE.match(head, i)
    if not m:
        # some versions carry extra fields before the string; look for it a bit further in
        m = re.compile(rb"\d+\.\d+\.\d+[abfp]\d+\x00").search(head[:512], 16)
        if not m:
            return None
    return m.end()


def scan(path):
    with open(path, "rb") as f:
        head = f.read(512)
    off = version_field_offset(head)
    if off is None or off + 4 > len(head):
        return None
    return off, int.from_bytes(head[off:off + 4], "little")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("stage")
    ap.add_argument("--dry", action="store_true")
    a = ap.parse_args()
    data = os.path.join(a.stage, "assets", "bin", "Data")
    if not os.path.isdir(data):
        sys.exit(f"no staged data at {data}")

    patched = 0
    already = 0
    for name in sorted(os.listdir(data)):
        path = os.path.join(data, name)
        if not os.path.isfile(path) or name in SKIP_NAMES or name.endswith(SKIP_SUFFIXES):
            continue
        got = scan(path)
        if got is None:
            continue
        off, plat = got
        if plat == ANDROID:
            already += 1
            continue
        if plat not in PLATFORM_NAMES:
            print(f"  ? {name}: unknown platform id {plat}, left alone")
            continue
        print(f"  {name}: {PLATFORM_NAMES[plat]} ({plat}) -> Android ({ANDROID})")
        if not a.dry:
            with open(path, "r+b") as f:
                f.seek(off)
                f.write(ANDROID.to_bytes(4, "little"))
        patched += 1

    print(f"patched {patched} file(s); {already} already Android")


if __name__ == "__main__":
    main()
