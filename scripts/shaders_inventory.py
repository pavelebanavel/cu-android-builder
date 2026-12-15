#!/usr/bin/env python3
"""Inventory every Shader object in the game's data: name, platform tags, size.

Writes shaders.json next to this script's parent work dir and prints a summary
split into stock / custom buckets.
"""
import json
import os
import sys
from collections import Counter

import UnityPy

DATA = "/home/pavelebanavel/Games/Casualties Unknown/CasualtiesUnknown_Data"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "notes", "shaders.json")

files = [
    os.path.join(DATA, f)
    for f in os.listdir(DATA)
    if f.endswith(".assets") or f in ("level0", "level1", "globalgamemanagers")
]
files = [f for f in files if os.path.isfile(f)]

rows = []
for path in files:
    try:
        env = UnityPy.load(path)
    except Exception as e:
        print("skip", path, e, file=sys.stderr)
        continue
    for obj in env.objects:
        if obj.type.name != "Shader":
            continue
        try:
            d = obj.read()
        except Exception as e:
            print("read-fail", path, obj.path_id, e, file=sys.stderr)
            continue
        name = getattr(d, "m_Name", None) or getattr(d, "m_ParsedForm", None) and d.m_ParsedForm.m_Name
        plats = []
        try:
            plats = sorted({p.platform for p in d.platforms})
        except Exception:
            pass
        comp = 0
        try:
            comp = len(d.m_CompressedLengths) if d.m_CompressedLengths else 0
        except Exception:
            pass
        rows.append({
            "file": os.path.basename(path),
            "path_id": obj.path_id,
            "name": name,
            "platforms": plats,
            "compressed_len_count": comp,
        })

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with open(OUT, "w") as fh:
    json.dump(rows, fh, indent=1)

print("total shaders:", len(rows))
print("platform tags seen:", Counter(p for r in rows for p in r["platforms"]).most_common())
stock_prefixes = ("Sprites/", "Universal Render Pipeline/", "TextMeshPro/", "Hidden/", "UI/",
                  "Legacy Shaders/", "Particles/", "Mobile/", "Skybox/", "Unlit/")
stock, custom = [], []
for r in rows:
    (stock if (r["name"] or "").startswith(stock_prefixes) else custom).append(r)
print("stock:", len(stock), "custom:", len(custom))
print("\n--- custom names ---")
for r in sorted(custom, key=lambda x: str(x["name"])):
    print(" ", r["name"], r["platforms"])
