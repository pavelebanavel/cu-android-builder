#!/usr/bin/env python3
"""Extract every Sprite from the game's Unity data files.

    scripts/extract_sprites.py [game-data-dir] [output-dir]

The output is a flat ``original/`` folder of PNGs plus ``manifest.jsonl`` with the
metadata needed to classify them (name, size, source file, texture, colour stats).
Nothing is overwritten silently: a sprite whose name is already taken gets a
``__2``, ``__3`` ... suffix.
"""
import hashlib
import json
import os
import re
import sys
from collections import Counter

import UnityPy

DEFAULT_DATA = "/home/pavelebanavel/Games/Casualties Unknown/CasualtiesUnknown_Data"
DEFAULT_OUT = os.path.join(os.path.dirname(__file__), "..", "work", "sprites")


def safe(name: str) -> str:
    name = re.sub(r"[^\w.\-+ ]+", "_", name, flags=re.UNICODE).strip(" .")
    return name or "unnamed"


def color_stats(img):
    """Cheap image statistics; no vision model involved."""
    rgba = img.convert("RGBA")
    counts = rgba.getcolors(maxcolors=1 << 24) or []
    colors = sum(1 for count, color in counts if color[3] > 0)
    # Share of fully/partly transparent pixels: sprites are usually isolated on alpha.
    alpha = rgba.getchannel("A").histogram()
    transparent = sum(alpha[:250]) / max(1, rgba.width * rgba.height)
    return colors, round(transparent, 4)


def main():
    data = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else DEFAULT_DATA)
    out = os.path.abspath(sys.argv[2] if len(sys.argv) > 2 else DEFAULT_OUT)
    original = os.path.join(out, "original")
    os.makedirs(original, exist_ok=True)
    manifest_path = os.path.join(out, "manifest.jsonl")

    files = []
    for root, _dirs, names in os.walk(data):
        for n in names:
            p = os.path.join(root, n)
            if os.path.isfile(p) and os.path.getsize(p) >= 1024:
                files.append(p)

    used = set()
    rows = []
    errors = []
    hashes = {}
    for path in files:
        rel = os.path.relpath(path, data)
        try:
            env = UnityPy.load(path)
        except Exception as exc:
            continue
        for obj in env.objects:
            if obj.type.name != "Sprite":
                continue
            try:
                sprite = obj.read()
            except Exception as exc:
                errors.append({"source": rel, "path_id": obj.path_id, "error": f"read: {exc}"})
                continue
            name = sprite.m_Name
            try:
                img = sprite.image
            except Exception as exc:
                errors.append({"source": rel, "path_id": obj.path_id, "name": name,
                               "error": f"image: {exc}"})
                continue
            if img is None:
                errors.append({"source": rel, "path_id": obj.path_id, "name": name,
                               "error": "image: None"})
                continue

            raw = img.tobytes()
            digest = hashlib.sha256(raw).hexdigest()
            # Identical picture under the same name is one asset; keep the first copy.
            dup_key = (name, digest)
            if dup_key in hashes:
                continue
            hashes[dup_key] = True

            base = safe(name)
            fname = base + ".png"
            n = 2
            while fname.lower() in used:
                fname = f"{base}__{n}.png"
                n += 1
            used.add(fname.lower())
            img.save(os.path.join(original, fname), "PNG")

            try:
                tex = sprite.m_RD.texture.read()
                tex_name = tex.m_Name
                tex_w, tex_h = tex.m_Width, tex.m_Height
            except Exception:
                tex_name, tex_w, tex_h = None, None, None
            colors, transparent = color_stats(img)
            rows.append({
                "file": fname,
                "name": name,
                "width": img.width,
                "height": img.height,
                "pixels": img.width * img.height,
                "colors": colors,
                "transparent": transparent,
                "source": rel,
                "path_id": obj.path_id,
                "texture": tex_name,
                "texture_size": [tex_w, tex_h] if tex_w else None,
                "rect": [sprite.m_Rect.x, sprite.m_Rect.y, sprite.m_Rect.width,
                         sprite.m_Rect.height],
                "pivot": [sprite.m_Pivot.x, sprite.m_Pivot.y],
                "pixels_per_unit": sprite.m_PixelsToUnits,
                "border": [sprite.m_Border.x, sprite.m_Border.y,
                           sprite.m_Border.z, sprite.m_Border.w]
                if hasattr(sprite, "m_Border") else None,
            })

    rows.sort(key=lambda r: (r["source"], r["name"].lower()))
    with open(manifest_path, "w", encoding="utf-8") as fh:
        for row in rows:
            fh.write(json.dumps(row, ensure_ascii=False) + "\n")
    if errors:
        with open(os.path.join(out, "errors.jsonl"), "w", encoding="utf-8") as fh:
            for row in errors:
                fh.write(json.dumps(row, ensure_ascii=False) + "\n")

    by_source = Counter(r["source"] for r in rows)
    print(f"extracted {len(rows)} sprites -> {original}")
    for source, count in by_source.most_common():
        print(f"  {count:>5}  {source}")
    print(f"manifest: {manifest_path}")
    if errors:
        print(f"errors:   {len(errors)} (see errors.jsonl)")


if __name__ == "__main__":
    main()
