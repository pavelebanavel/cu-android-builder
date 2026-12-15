#!/usr/bin/env python3
"""Report which shader-compiler platforms each shader carries.

    scripts/shader_platforms.py <apk-or-dir> [name-filter]

Why: the Android player logs `Desired shader compiler platform N is not available in
shader blob` when a shader has no program for the platform the GPU backend asks for.
Comparing a Unity-built Android APK with our transplanted data shows which number that is.
"""
import os
import sys
import zipfile

import UnityPy


def data_files(src):
    if src.endswith(".apk"):
        z = zipfile.ZipFile(src)
        tmp = os.path.join(os.path.dirname(src), ".sp-tmp")
        os.makedirs(tmp, exist_ok=True)
        out = []
        for i in z.infolist():
            n = i.filename
            if not n.startswith("assets/bin/Data/") or n.endswith("/"):
                continue
            base = os.path.basename(n)
            if "." in base and base.rsplit(".", 1)[1] in ("resS",):
                continue
            if base.startswith(("globalgamemanagers", "level", "resources.assets",
                               "sharedassets", "unity default resources")):
                if ".split" in base:
                    continue
                p = os.path.join(tmp, base.replace(" ", "_"))
                if not os.path.exists(p):
                    with open(p, "wb") as f:
                        f.write(z.read(n))
                out.append(p)
        return out
    d = os.path.join(src, "assets", "bin", "Data")
    return [os.path.join(d, n) for n in sorted(os.listdir(d))
            if os.path.isfile(os.path.join(d, n)) and not n.endswith((".resS", ".json"))]


def main():
    src = sys.argv[1]
    filt = sys.argv[2] if len(sys.argv) > 2 else ""
    seen = {}
    for path in data_files(src):
        try:
            env = UnityPy.load(path)
        except Exception:
            continue
        for obj in env.objects:
            if obj.type.name != "Shader":
                continue
            try:
                t = obj.read_typetree()
            except Exception:
                continue
            name = (t.get("m_ParsedForm") or {}).get("m_Name") or t.get("m_Name") or "?"
            if filt and filt.lower() not in name.lower():
                continue
            plats = set()
            for sub in (t.get("m_ParsedForm") or {}).get("m_SubShaders") or []:
                for p in sub.get("m_Passes") or []:
                    for sp in p.get("m_SubPrograms") or []:
                        for v in sp.get("platforms") or []:
                            plats.add(int(v))
            seen.setdefault(tuple(sorted(plats)), []).append((name, os.path.basename(path)))
    for plats, items in sorted(seen.items(), key=lambda kv: -len(kv[1])):
        print(f"platforms {list(plats)}: {len(items)} shader(s), e.g. "
              + ", ".join(f"{n} [{f}]" for n, f in items[:4]))


if __name__ == "__main__":
    main()
