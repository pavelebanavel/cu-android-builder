#!/usr/bin/env python3
"""Texture memory budget of the staged port.

    scripts/texture_budget.py [stage-dir]

Why: the desktop build peaks at ~2.1 GB and the test phone has 2.7 GB total. Textures are
the one big knob we control (RGBA32 vs compressed), so this prints what we would spend
per texture and per format, largest first.
"""
import os
import sys
from collections import defaultdict

import UnityPy

STAGE = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    os.path.dirname(__file__), "..", "work", "stage-il2cpp")

BPP = {  # bytes per pixel, uncompressed
    "Alpha8": 1, "R8": 1,
    "RGB24": 3, "BGR24": 3,
    "RGBA32": 4, "ARGB32": 4, "BGRA32": 4,
    "RGB565": 2, "ARGB4444": 2, "RGBA4444": 2, "ARGB1555": 2,
    "RHalf": 2, "RGHalf": 4, "RGBAHalf": 8,
    "RFloat": 4, "RGFloat": 8, "RGBAFloat": 16,
}


def main():
    data = os.path.join(STAGE, "assets", "bin", "Data")
    total = 0
    per_format = defaultdict(lambda: [0, 0])
    rows = []
    for name in sorted(os.listdir(data)):
        path = os.path.join(data, name)
        if not os.path.isfile(path) or os.path.getsize(path) < 1024:
            continue
        try:
            env = UnityPy.load(path)
        except Exception:
            continue
        for obj in env.objects:
            if obj.type.name != "Texture2D":
                continue
            try:
                t = obj.read()
            except Exception:
                continue
            fmt = t.m_TextureFormat
            if not isinstance(fmt, str):
                try:
                    from UnityPy.enums import TextureFormat
                    fmt = TextureFormat(int(fmt)).name
                except Exception:
                    fmt = str(fmt)
            w, h = t.m_Width, t.m_Height
            bpp = BPP.get(fmt)
            if bpp:
                size = w * h * bpp
            else:  # compressed: 4x4 block
                block = {"ETC_RGB4": 8, "ETC2_RGBA8": 16, "ASTC_RGBA_4x4": 16,
                         "ASTC_RGBA_6x6": 16 / 2.25, "DXT1": 8, "DXT5": 16}.get(fmt, 16)
                size = (w // 4) * (h // 4) * block
            size = int(size)
            total += size
            per_format[fmt][0] += size
            per_format[fmt][1] += 1
            rows.append((size, t.m_Name, fmt, w, h))

    rows.sort(reverse=True)
    print(f"{'MB':>8}  {'name':<40} {'format':<14} size")
    for size, n, fmt, w, h in rows[:25]:
        print(f"{size / 1048576:8.1f}  {n[:40]:<40} {fmt:<14} {w}x{h}")
    print()
    for fmt, (size, n) in sorted(per_format.items(), key=lambda kv: -kv[1][0]):
        print(f"{size / 1048576:8.1f} MB  {fmt:<14} {n} texture(s)")
    print(f"{total / 1048576:8.1f} MB  TOTAL ({len(rows)} textures)")


if __name__ == "__main__":
    main()
