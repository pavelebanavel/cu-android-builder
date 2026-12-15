#!/usr/bin/env python3
"""Give the staged APK a layered adaptive icon.

    python3 scripts/patch_icons.py work/stage build/probe.apk

`scripts/icon/` holds the art:

    skin.png         the cat's body
    accent.png       eye patch, paws and tail
    dark-accent.png  the pupil and the nose
    testicon.png     the shaded original, used where an adaptive icon is not possible

The normal icon is `testicon.png` itself, on a background: solid pink on Android 8-11 and
`@android:color/system_accent1_100` on Android 12+, so it follows the wallpaper palette.
The launcher draws that foreground over its own plate, so the shaded original with its
pink marks is what shows. `skin.png`, `accent.png` and `dark-accent.png` are read for the
themed layer alone, which needs the cat's parts separately.

Android 13 themed icons paint the `<monochrome>` layer with a single colour, but the
launcher keeps that layer's alpha, so each alpha level blends with the launcher's
background and reads as another tone of the same hue. The body and the pupil stay
opaque, the eye patch is the lightest mark, the paws and tail sit between, and the nose
is a faint highlight. That gives four tones out of one colour, instead of the flat
silhouette a two-value mask would produce.

The stage's resource table only has Unity's original icon resources and no
monochrome layer, so this script rebuilds `resources.arsc` with aapt2 and replaces
the staged `res/` tree. All existing resource IDs are pinned with `--stable-ids`,
so the manifest, the dex and the IL2CPP code keep finding the same resources.
"""
import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

from PIL import Image, ImageChops

ROOT = Path(__file__).resolve().parent.parent
ICON_DIR = ROOT / "scripts/icon"
TESTICON = ICON_DIR / "testicon.png"
SKIN_PNG = ICON_DIR / "skin.png"
ACCENT_PNG = ICON_DIR / "accent.png"
DARK_PNG = ICON_DIR / "dark-accent.png"

BACKGROUND = "#E8B4B8"
CANVAS = 432
SAFE = 0.60
SYSTEM_BACKGROUND = "@android:color/system_accent1_100"

# Themed icon tones, as a share of the launcher's tint: 1.0 is solid tint, smaller values
# let the launcher background through. The eye patch is the lightest mark, the paws and
# tail sit between it and the body, and the nose is a faint highlight on the head.
PATCH_ALPHA = 0.41
LIMB_ALPHA = 0.69
NOSE_ALPHA = 0.78
FACE_CUT = 130  # accent marks above this row belong to the face, the rest to the limbs

ADAPTIVE_XML = """<?xml version="1.0" encoding="utf-8"?>
<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">
    <background android:drawable="{background}"/>
    <foreground android:drawable="@mipmap/ic_launcher_foreground"/>
    <monochrome android:drawable="@mipmap/ic_launcher_monochrome"/>
</adaptive-icon>
"""

VALUES_XML = """<?xml version="1.0" encoding="utf-8"?>
<resources>
    <color name="staticSplashScreenBackgroundColor">#ff231f20</color>
    <item type="id" name="unitySurfaceView"/>
    <string name="FreeformWindowOrientation_landscape"></string>
    <string name="FreeformWindowOrientation_portrait"></string>
    <string name="FreeformWindowSize_maximize"></string>
    <string name="FreeformWindowSize_phone"></string>
    <string name="FreeformWindowSize_tablet"></string>
    <string name="app_name">Casualties Unknown</string>
    <string name="game_view_content_description">Game view</string>
</resources>
"""

VALUES_V30_XML = """<?xml version="1.0" encoding="utf-8"?>
<resources>
    <string name="FreeformWindowOrientation_landscape">landscape</string>
    <string name="FreeformWindowOrientation_portrait">portrait</string>
    <string name="FreeformWindowSize_maximize">maximize</string>
    <string name="FreeformWindowSize_phone">phone</string>
    <string name="FreeformWindowSize_tablet">tablet</string>
</resources>
"""

STYLES_XML = """<?xml version="1.0" encoding="utf-8"?>
<resources>
    <style name="BaseUnityTheme" parent="@android:style/Theme.Material.Light.NoActionBar.Fullscreen"/>
    <style name="UnityThemeSelector" parent="BaseUnityTheme">
        <item name="android:windowBackground">@android:color/black</item>
    </style>
    <style name="UnityThemeSelector.Translucent" parent="UnityThemeSelector">
        <item name="android:windowBackground">@android:color/transparent</item>
        <item name="android:windowIsTranslucent">true</item>
    </style>
</resources>
"""

STYLES_V31_XML = """<?xml version="1.0" encoding="utf-8"?>
<resources>
    <style name="BaseUnityTheme" parent="@android:style/Theme.Holo.Light.NoActionBar.Fullscreen">
        <item name="android:windowSplashScreenBackground">@color/staticSplashScreenBackgroundColor</item>
        <item name="android:windowSplashScreenAnimatedIcon">@color/staticSplashScreenBackgroundColor</item>
        <item name="android:windowSplashScreenAnimationDuration">0</item>
        <item name="android:windowSplashScreenIconBackgroundColor">@color/staticSplashScreenBackgroundColor</item>
    </style>
</resources>
"""

MANIFEST_XML = """<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="{package}">
    <application android:label="@string/app_name" android:icon="@mipmap/app_icon" android:theme="@style/UnityThemeSelector"/>
</manifest>
"""

# The resource names and values above are the ones the Unity player ships. If a
# future Unity or game version changes them, the build should stop here instead of
# silently dropping a resource the game reads by ID.
EXPECTED = [
    ("color", "staticSplashScreenBackgroundColor"),
    ("id", "unitySurfaceView"),
    ("mipmap", "app_icon"),
    ("mipmap", "app_icon_round"),
    ("mipmap", "ic_launcher_background"),
    ("mipmap", "ic_launcher_foreground"),
    ("string", "FreeformWindowOrientation_landscape"),
    ("string", "FreeformWindowOrientation_portrait"),
    ("string", "FreeformWindowSize_maximize"),
    ("string", "FreeformWindowSize_phone"),
    ("string", "FreeformWindowSize_tablet"),
    ("string", "app_name"),
    ("string", "game_view_content_description"),
    ("style", "BaseUnityTheme"),
    ("style", "UnityThemeSelector"),
    ("style", "UnityThemeSelector.Translucent"),
]


def die(message):
    print("FATAL: " + message, file=sys.stderr)
    raise SystemExit(1)


def run(cmd):
    r = subprocess.run([str(c) for c in cmd], capture_output=True, text=True)
    if r.returncode:
        sys.stderr.write(r.stdout[-3000:] + r.stderr[-3000:])
        die(f"{Path(str(cmd[0])).name} failed with {r.returncode}")
    return r


def find_sdk():
    for cand in (os.environ.get("ANDROID_SDK_ROOT"), os.environ.get("PORT_SDK"),
                 ROOT / "work/sdk"):
        if cand and Path(cand).is_dir():
            return Path(cand)
    die("no Android SDK: set ANDROID_SDK_ROOT or PORT_SDK")


def find_tool(sdk, name):
    build_tools = sdk / "build-tools"
    if not build_tools.is_dir():
        die(f"no build-tools under {sdk}")
    versions = sorted((p for p in build_tools.iterdir() if p.is_dir()),
                      key=lambda p: [int(x) for x in p.name.split(".") if x.isdigit()])
    for version in reversed(versions):
        path = version / name
        if path.exists():
            return path
    die(f"{name} not found in any build-tools version under {sdk}")


def find_android_jar(sdk):
    platforms = sdk / "platforms"
    jars = []
    for jar in platforms.glob("android-*/android.jar"):
        try:
            level = int(jar.parent.name.split("-", 1)[1])
        except (IndexError, ValueError):
            continue
        jars.append((level, jar))
    if not jars:
        die(f"no android.jar under {platforms}")
    return max(jars)[1]


def dump_resources(aapt2, apk):
    """{ (type, name): {"id": int, "entries": [{"density", "file", "type"}]} }"""
    out = run([aapt2, "dump", "resources", apk]).stdout
    resources = {}
    current = None
    for line in out.splitlines():
        if line.startswith("  type "):
            current = None
            continue
        m = re.match(r"\s+resource (0x[0-9a-fA-F]+) ([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)\s*$", line)
        if m:
            current = {"id": int(m.group(1), 16), "entries": []}
            resources[(m.group(2), m.group(3))] = current
            continue
        m = re.match(r"\s+\(([^)]*)\) \(file\) (\S+) type=(\w+)", line)
        if m and current is not None:
            current["entries"].append({"density": m.group(1), "file": m.group(2),
                                       "type": m.group(3)})
    return resources


def rgba(value):
    return tuple(int(value[i:i + 2], 16) for i in (1, 3, 5)) + (255,)


def cat_bbox(layers):
    """Union of every layer's non-transparent area, so all layers share one frame."""
    box = None
    for layer in layers:
        b = Image.open(layer).convert("RGBA").getbbox()
        if not b:
            continue
        box = b if box is None else (min(box[0], b[0]), min(box[1], b[1]),
                                     max(box[2], b[2]), max(box[3], b[3]))
    if box is None:
        die("icon layers are fully transparent")
    return box


def placed(layer, bbox, size, fraction, color=None, resample=Image.NEAREST):
    """Crop a layer to the shared cat bbox and centre it on a square canvas."""
    crop = layer.crop(bbox)
    limit = int(size * fraction)
    width, height = crop.size
    scale = min(limit / width, limit / height)
    if scale >= 1:
        scale = int(scale)
    new_size = (max(1, round(width * scale)), max(1, round(height * scale)))
    if new_size != crop.size:
        crop = crop.resize(new_size, resample)
    if color is not None:
        solid = Image.new("RGBA", crop.size, color)
        solid.putalpha(crop.getchannel("A"))
        crop = solid
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    canvas.alpha_composite(crop, ((size - new_size[0]) // 2, (size - new_size[1]) // 2))
    return canvas


def blobs(mask):
    """Every connected opaque area of a mask, each returned as its own mask."""
    width, height = mask.size
    pixels = mask.load()
    seen = bytearray(width * height)
    found = []
    for y in range(height):
        for x in range(width):
            if not pixels[x, y] or seen[y * width + x]:
                continue
            stack = [(x, y)]
            seen[y * width + x] = 1
            points = []
            while stack:
                cx, cy = stack.pop()
                points.append((cx, cy))
                for nx, ny in ((cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1)):
                    if 0 <= nx < width and 0 <= ny < height:
                        i = ny * width + nx
                        if pixels[nx, ny] and not seen[i]:
                            seen[i] = 1
                            stack.append((nx, ny))
            blob = Image.new("L", (width, height), 0)
            draw = blob.load()
            for px, py in points:
                draw[px, py] = 255
            found.append(blob)
    return found


def split_marks(mask, cut):
    """Split a layer into the marks above `cut` and the marks below it.

    `accent.png` holds the eye patch next to the head and the paws and tail lower down.
    The themed icon gives those two groups different tones, so they are separated here.
    """
    face = Image.new("L", mask.size, 0)
    limbs = Image.new("L", mask.size, 0)
    for blob in blobs(mask):
        bottom = blob.getbbox()[3]
        target = face if bottom <= cut else limbs
        target.paste(255, mask=blob)
    return face, limbs


def tone(mask, bbox, alpha):
    """Place an alpha mask on the canvas and fade it to `alpha` of full strength."""
    layer = Image.merge("RGBA", (mask, mask, mask, mask))
    channel = placed(layer, bbox, CANVAS, SAFE).getchannel("A")
    if alpha < 1:
        channel = channel.point(lambda v: round(v * alpha))
    return channel


def build_images():
    for path in (TESTICON, SKIN_PNG, ACCENT_PNG, DARK_PNG):
        if not path.is_file():
            die(f"missing icon file {path}")
    testicon = Image.open(TESTICON).convert("RGBA")
    skin = Image.open(SKIN_PNG).convert("RGBA")
    accent = Image.open(ACCENT_PNG).convert("RGBA")
    dark = Image.open(DARK_PNG).convert("RGBA")
    bbox = cat_bbox((TESTICON, SKIN_PNG, ACCENT_PNG, DARK_PNG))

    # The normal icon is `testicon.png` on the shared frame: the shaded original with its
    # pink marks, not a flat repaint. The layers below are only for the themed icon.
    foreground = placed(testicon, bbox, CANVAS, SAFE)

    background = Image.new("RGB", (CANVAS, CANVAS), rgba(BACKGROUND)[:3])

    # Themed icons: the launcher paints this one layer with a single tint but keeps its
    # alpha, so each level below blends with the launcher background as another tone.
    face, limbs = split_marks(accent.getchannel("A"), FACE_CUT)
    dark_blobs = blobs(dark.getchannel("A"))
    pupil = max(dark_blobs, key=lambda blob: blob.histogram()[255])
    nose = ImageChops.subtract(dark.getchannel("A"), pupil)

    mask = Image.new("L", (CANVAS, CANVAS), 0)
    for layer, alpha in ((skin.getchannel("A"), 1.0),
                         (face, PATCH_ALPHA),
                         (limbs, LIMB_ALPHA),
                         (pupil, 1.0),
                         (nose, NOSE_ALPHA)):
        mask = ImageChops.lighter(mask, tone(layer, bbox, alpha))

    monochrome = Image.new("RGBA", (CANVAS, CANVAS), (255, 255, 255, 0))
    monochrome.putalpha(mask)

    # Where adaptive icons are off, the launcher draws the plain bitmap: `testicon.png`
    # itself, uncropped and unscaled, not a composed icon.
    legacy = testicon.copy()

    return {
        "app_icon.png": legacy,
        "ic_launcher_background.png": background,
        "ic_launcher_foreground.png": foreground,
        "ic_launcher_monochrome.png": monochrome,
    }


def write_sources(tmp, package, ids, images):
    res = tmp / "res"
    for folder in ("values", "values-v30", "values-v31", "mipmap-mdpi",
                   "mipmap-anydpi", "mipmap-anydpi-v31"):
        (res / folder).mkdir(parents=True, exist_ok=True)

    (res / "values/values.xml").write_text(VALUES_XML, encoding="utf-8")
    (res / "values-v30/values.xml").write_text(VALUES_V30_XML, encoding="utf-8")
    (res / "values/styles.xml").write_text(STYLES_XML, encoding="utf-8")
    (res / "values-v31/styles.xml").write_text(STYLES_V31_XML, encoding="utf-8")

    base = ADAPTIVE_XML.format(background="@mipmap/ic_launcher_background")
    v31 = ADAPTIVE_XML.format(background=SYSTEM_BACKGROUND)
    (res / "mipmap-anydpi/app_icon.xml").write_text(base, encoding="utf-8")
    (res / "mipmap-anydpi/app_icon_round.xml").write_text(base, encoding="utf-8")
    (res / "mipmap-anydpi-v31/app_icon.xml").write_text(v31, encoding="utf-8")
    (res / "mipmap-anydpi-v31/app_icon_round.xml").write_text(v31, encoding="utf-8")

    for name, image in images.items():
        image.save(res / "mipmap-mdpi" / name)

    (tmp / "AndroidManifest.xml").write_text(
        MANIFEST_XML.format(package=package), encoding="utf-8")
    lines = [f"{package}:{kind}/{name} = 0x{value:08x}"
             for (kind, name), value in sorted(ids.items())]
    (tmp / "stable-ids.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")


def verify(aapt2, linked, ids):
    resources = dump_resources(aapt2, linked)
    for key in (("mipmap", "app_icon"), ("mipmap", "app_icon_round"),
                ("mipmap", "ic_launcher_background"),
                ("mipmap", "ic_launcher_foreground"),
                ("mipmap", "ic_launcher_monochrome")):
        if key not in resources:
            die(f"rebuilt resource table lost {key[0]}/{key[1]}")
    for key, value in ids.items():
        if resources.get(key, {}).get("id") != value:
            die(f"rebuilt resource table moved {key[0]}/{key[1]} from "
                f"0x{value:08x} to 0x{resources.get(key, {}).get('id', 0):08x}")

    base = run([aapt2, "dump", "xmltree", "--file",
                "res/mipmap-anydpi-v21/app_icon.xml", linked]).stdout
    v31 = run([aapt2, "dump", "xmltree", "--file",
               "res/mipmap-anydpi-v31/app_icon.xml", linked]).stdout
    for tree, label in ((base, "base"), (v31, "v31")):
        for layer in ("background", "foreground", "monochrome"):
            if f"E: {layer}" not in tree:
                die(f"{label} icon XML has no <{layer}> layer:\n{tree}")
    if f"@0x{ids[('mipmap', 'ic_launcher_monochrome')]:08x}" not in base:
        die(f"base icon XML does not point at the monochrome layer:\n{base}")
    if "0x0106003a" not in v31:
        die(f"v31 icon XML does not use system_accent1_100:\n{v31}")


def install(stage, linked):
    shutil.rmtree(stage / "res", ignore_errors=True)
    with zipfile.ZipFile(linked) as z:
        for name in z.namelist():
            if name == "resources.arsc":
                (stage / "resources.arsc").write_bytes(z.read(name))
            elif name.startswith("res/"):
                target = stage / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(z.read(name))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("stage", help="staged APK tree, e.g. work/stage")
    ap.add_argument("player_apk", help="the fresh player APK, e.g. build/probe.apk")
    a = ap.parse_args()

    stage = Path(a.stage)
    player = Path(a.player_apk)
    if not (stage / "resources.arsc").is_file():
        die(f"{stage} is not a staged APK tree")
    if not player.is_file():
        die(f"no player APK at {player}")

    sdk = find_sdk()
    aapt2 = find_tool(sdk, "aapt2")
    android_jar = find_android_jar(sdk)
    package = run([aapt2, "dump", "packagename", player]).stdout.strip()
    if not package:
        die(f"could not read the package name from {player}")

    resources = dump_resources(aapt2, player)
    missing = [f"{kind}/{name}" for kind, name in EXPECTED if (kind, name) not in resources]
    if missing:
        die("player resource table changed, missing: " + ", ".join(missing))

    ids = {key: resources[key]["id"] for key in EXPECTED}
    mipmap_ids = [info["id"] for (kind, _), info in resources.items() if kind == "mipmap"]
    monochrome_id = (max(mipmap_ids) & 0xffff0000) | ((max(mipmap_ids) & 0xffff) + 1)
    ids[("mipmap", "ic_launcher_monochrome")] = monochrome_id

    images = build_images()
    with tempfile.TemporaryDirectory(prefix="cu-icon-") as tmp:
        tmp = Path(tmp)
        write_sources(tmp, package, ids, images)
        compiled = tmp / "compiled.zip"
        linked = tmp / "linked.apk"
        run([aapt2, "compile", "--dir", tmp / "res", "-o", compiled])
        run([aapt2, "link", "-o", linked, "--manifest", tmp / "AndroidManifest.xml",
             "-I", android_jar, "--min-sdk-version", "26", "--target-sdk-version", "33",
             "--stable-ids", tmp / "stable-ids.txt", compiled])
        verify(aapt2, linked, ids)
        install(stage, linked)

    print(f"icons: adaptive foreground {TESTICON.name} on pink / system_accent1_100; "
          f"themed from {SKIN_PNG.name}, {ACCENT_PNG.name}, {DARK_PNG.name}; "
          f"monochrome 0x{monochrome_id:08x}")


if __name__ == "__main__":
    main()
