#!/usr/bin/env python3
"""Inventory every Material in the game's data: which shader it uses and with which keywords.

The point is the keyword sets: a Windows build carries D3D11 programs only for the
(shader, keyword) combinations that shipped, so the GLES3 donor must be asked to compile
exactly those. Always-Included alone is not enough — URP strips unused variants, so a
shader with no material referencing it ends up with an empty program blob.

Writes:
  notes/materials.json          every material with resolved shader name + keywords
  notes/material_variants.json  unique (shader, sorted keywords) pairs, for the donor
"""
import json
import os
import sys
from collections import defaultdict

import UnityPy

DATA = "/home/pavelebanavel/Games/Casualties Unknown/CasualtiesUnknown_Data"
HERE = os.path.dirname(os.path.abspath(__file__))
NOTES = os.path.join(HERE, "..", "notes")


def data_files():
    for f in sorted(os.listdir(DATA)):
        p = os.path.join(DATA, f)
        if f.endswith(".assets") or f in ("level0", "level1"):
            if os.path.isfile(p):
                yield p


files = list(data_files())

# path_ids are unique inside one build; collect shader names globally so a material in
# level0 can resolve a shader that lives in globalgamemanagers.assets.
shader_names = {}
for path in files:
    env = UnityPy.load(path)
    for obj in env.objects:
        if obj.type.name != "Shader":
            continue
        try:
            d = obj.read()
        except Exception:
            continue
        pf = getattr(d, "m_ParsedForm", None)
        name = pf.m_Name if pf else ""
        if name:
            shader_names[obj.path_id] = name

rows = []
for path in files:
    base = os.path.basename(path)
    env = UnityPy.load(path)
    for obj in env.objects:
        if obj.type.name != "Material":
            continue
        try:
            m = obj.read()
        except Exception as e:
            print("read-fail", base, obj.path_id, e, file=sys.stderr)
            continue
        ptr = getattr(m, "m_Shader", None)
        pid = getattr(ptr, "m_PathID", None) if ptr is not None else None
        sname = shader_names.get(pid)
        kws = []
        for attr in ("m_ValidKeywords", "m_InvalidKeywords", "m_ShaderKeywords"):
            v = getattr(m, attr, None)
            if isinstance(v, str):
                kws += v.split()
            elif isinstance(v, (list, tuple)):
                kws += [str(x) for x in v if x]
        rows.append({
            "file": base,
            "path_id": obj.path_id,
            "name": getattr(m, "m_Name", ""),
            "shader": sname,
            "shader_path_id": pid,
            "keywords": sorted(set(kws)),
        })

os.makedirs(NOTES, exist_ok=True)
with open(os.path.join(NOTES, "materials.json"), "w") as fh:
    json.dump(rows, fh, indent=1)

per_shader = defaultdict(set)
for r in rows:
    if r["shader"]:
        per_shader[r["shader"]].add(tuple(r["keywords"]))

variants = []
for name, sets in sorted(per_shader.items()):
    for kws in sorted(sets):
        variants.append({"shader": name, "keywords": list(kws)})
with open(os.path.join(NOTES, "material_variants.json"), "w") as fh:
    json.dump(variants, fh, indent=1)

print("materials:", len(rows), "shaders referenced:", len(per_shader),
      "unresolved:", sum(1 for r in rows if not r["shader"]),
      "variants:", len(variants))
for name in sorted(per_shader, key=lambda s: (-len(per_shader[s]), s)):
    print(f"{len(per_shader[name]):4} variants  {name}")
