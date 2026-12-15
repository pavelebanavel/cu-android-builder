#!/usr/bin/env python3
"""Unpack a .unitypackage (tar.gz of GUID dirs) into a Unity project's Assets/.

Deterministic replacement for AssetDatabase.ImportPackage, which is deferred and
does not finish in a -quit batchmode run.
"""
import os
import sys
import tarfile

pkg, project = sys.argv[1], sys.argv[2]
dest_root = os.path.join(project, "Assets")
count = 0
with tarfile.open(pkg, "r:gz") as tf:
    names = tf.getnames()
    dirs = sorted({n.split("/")[0] for n in names if "/" in n})
    for g in dirs:
        try:
            pathname = tf.extractfile(f"{g}/pathname").read().decode("utf-8").strip()
        except KeyError:
            continue
        if not pathname:
            continue
        try:
            asset = tf.extractfile(f"{g}/asset")
        except KeyError:
            asset = None
        pathname = pathname[7:] if pathname.startswith("Assets/") else pathname
        target = os.path.join(dest_root, pathname)
        if asset is not None:
            os.makedirs(os.path.dirname(target), exist_ok=True)
            with open(target, "wb") as fh:
                fh.write(asset.read())
            count += 1
        try:
            meta = tf.extractfile(f"{g}/asset.meta")
        except KeyError:
            meta = None
        if meta is not None:
            with open(target + ".meta", "wb") as fh:
                fh.write(meta.read())
        # directories recorded as assets (pathname of folder)
        if asset is None and not os.path.splitext(pathname)[1]:
            os.makedirs(target, exist_ok=True)
print(f"unpacked {count} assets into {dest_root}")
