#!/usr/bin/env python3
"""Dump the GameObject tree (names, RectTransform anchors, active state) of a level file.

    scripts/dump_scene.py level0            # tree of level0
    scripts/dump_scene.py level1 --names    # flat name list only

The main menu is diegetic: the artwork is the menu, so hit targets exist only in the
scene. This reads them out instead of probing the screen blind.
"""
import os
import sys

import UnityPy

DATA = os.path.join(os.path.dirname(__file__), "..", "work", "stage-il2cpp",
                    "assets", "bin", "Data")


def pid_of(obj):
    return getattr(obj, "path_id", None) or getattr(obj, "m_PathID", None)


def main():
    level = sys.argv[1]
    names_only = "--names" in sys.argv
    env = UnityPy.load(os.path.join(DATA, level))

    gos = {}
    for obj in env.objects:
        if obj.type.name == "GameObject":
            try:
                go = obj.read()
            except Exception:
                continue
            gos[pid_of(obj)] = go

    rects = {}
    for obj in env.objects:
        if obj.type.name != "RectTransform":
            continue
        try:
            rt = obj.read()
        except Exception:
            continue
        go = getattr(rt, "m_GameObject", None)
        gp = getattr(go, "m_PathID", None) or getattr(go, "path_id", None)
        if gp:
            rects[gp] = rt

    transforms = {}
    for obj in env.objects:
        if obj.type.name not in ("Transform", "RectTransform"):
            continue
        try:
            tr = obj.read()
        except Exception:
            continue
        transforms[pid_of(obj)] = tr

    children = {}
    roots = []
    for pid, go in gos.items():
        tr = go.m_Component if hasattr(go, "m_Component") else None
        tpid = None
        if tr:
            for c in tr:
                comp = c.component if hasattr(c, "component") else c
                cp = getattr(comp, "m_PathID", None) or getattr(comp, "path_id", None)
                if cp in transforms:
                    tpid = cp
                    break
        go._tpid = tpid
        if tpid is None:
            roots.append(pid)
            continue
        t = transforms[tpid]
        father = getattr(t, "m_Father", None)
        fp = getattr(father, "m_PathID", None) or getattr(father, "path_id", None)
        if fp and fp in transforms:
            children.setdefault(fp, []).append(pid)
        else:
            roots.append(pid)

    def walk(pid, depth):
        go = gos[pid]
        name = go.m_Name
        active = getattr(go, "m_IsActive", True)
        rt = rects.get(pid)
        extra = ""
        if rt is not None and not names_only:
            extra = (f" pos=({rt.m_AnchoredPosition.x:.0f},{rt.m_AnchoredPosition.y:.0f})"
                     f" size=({rt.m_SizeDelta.x:.0f},{rt.m_SizeDelta.y:.0f})")
        if not names_only:
            print(f"{'  ' * depth}{name}{' [off]' if not active else ''}{extra}")
        else:
            print(f"{'  ' * depth}{name}")
        for c in children.get(go._tpid, []):
            walk(c, depth + 1)

    for r in roots:
        walk(r, 0)


if __name__ == "__main__":
    main()
