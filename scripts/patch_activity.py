#!/usr/bin/env python3
"""Point the staged APK at the port's own UnityPlayerActivity and bring its dex along.

    python3 scripts/patch_activity.py build/probe.apk work/stage-neutral

Why this exists: Android turns a mouse's right button into KEYCODE_BACK in the input
pipeline (the kernel key layout does it; AOSP's KeyboardInputMapper then reports it as a
key event), so the app never sees a mouse button at all. Unity's player turns that BACK
into Escape, which is why right-click closes panels and gets recorded as the Escape key
when rebinding. The only place left to tell the two apart is the Activity, before Unity's
player sees the event -- see
Assets/Plugins/Android/com/pavlevan/ports/UnityPlayerActivity.java.

That activity has to be the one in the manifest. The manifest is binary Android XML, so
the patch is a byte replacement of the activity name inside the string pool. Both names
are the same length (38 chars), so no offsets, no chunk sizes, nothing else changes --
which is checked here instead of trusted.

The dex comes from the freshly built player: Unity compiles Assets/Plugins/Android/*.java
into it, so copying it over the stage's dex is enough. The rest of the player stays the
game's transplanted data.
"""
import sys
import zipfile

OLD = "com.unity3d.player.UnityPlayerActivity"
NEW = "com.pavlevan.ports.UnityPlayerActivity"


def main() -> int:
    if len(sys.argv) != 3:
        print(__doc__.strip().splitlines()[2], file=sys.stderr)
        return 2
    apk, stage = sys.argv[1], sys.argv[2]

    if len(OLD) != len(NEW):
        print(f"FAIL: name lengths differ ({len(OLD)} vs {len(NEW)}), in-place patch is unsafe")
        return 1

    with zipfile.ZipFile(apk) as z:
        dex = z.read("classes.dex")
        manifest = z.read("AndroidManifest.xml")

    open(f"{stage}/classes.dex", "wb").write(dex)

    path = f"{stage}/AndroidManifest.xml"
    data = open(path, "rb").read()

    old16, new16 = OLD.encode("utf-16-le"), NEW.encode("utf-16-le")
    hits = data.count(old16)
    already = data.count(new16)
    if hits == 0 and already == 1:
        print(f"already patched: {path} -> {NEW} | classes.dex {len(dex)} bytes")
        return 0
    if hits != 1:
        print(f"FAIL: expected exactly 1 UTF-16 activity name in the manifest, found {hits} old / {already} new")
        return 1
    if data.count(OLD.encode("utf-8")):
        print("FAIL: activity name also present as UTF-8, patch would leave it behind")
        return 1

    open(path, "wb").write(data.replace(old16, new16))
    print(f"patched: {path} -> {NEW} | classes.dex {len(dex)} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
