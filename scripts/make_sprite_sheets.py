#!/usr/bin/env python3
"""Build one contact sheet per library category for quick visual review.

    scripts/make_sprite_sheets.py [sprites-dir]

Sheets land in work/sprites/sheets/<style>-<category>.png. Large categories are
split into <style>-<category>-2.png, -3.png, ... so every sheet stays readable.
"""
import json
import os
import sys
from collections import defaultdict

from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
SPRITES = os.path.abspath(sys.argv[1]) if len(sys.argv) > 1 else os.path.join(ROOT, "work", "sprites")
OUT = os.path.join(SPRITES, "sheets")

CELL_W, CELL_H = 150, 150
COLS, PER_SHEET = 10, 100
LABEL_H = 18
FONT = ImageFont.truetype("/usr/share/fonts/TTF/DejaVuSans.ttf", 12)


def checker(w, h):
    tile = Image.new("RGBA", (w, h), (70, 70, 70, 255))
    d = ImageDraw.Draw(tile)
    for y in range(0, h, 12):
        for x in range(0, w, 12):
            if (x // 12 + y // 12) % 2:
                d.rectangle([x, y, x + 11, y + 11], fill=(92, 92, 92, 255))
    return tile


def sheet(items, out):
    rows = (len(items) + COLS - 1) // COLS
    canvas = Image.new("RGB", (COLS * CELL_W, rows * (CELL_H + LABEL_H)), (40, 40, 40))
    draw = ImageDraw.Draw(canvas)
    for i, item in enumerate(items):
        cx = (i % COLS) * CELL_W
        cy = (i // COLS) * (CELL_H + LABEL_H)
        img = Image.open(os.path.join(SPRITES, item["library_path"])).convert("RGBA")
        img.thumbnail((CELL_W - 8, CELL_H - 8), Image.NEAREST)
        # Nearest-neighbour upscale only for very small sprites, so details stay visible.
        if max(img.width, img.height) < 48:
            scale = min((CELL_W - 8) / img.width, (CELL_H - 8) / img.height)
            img = img.resize((int(img.width * scale), int(img.height * scale)), Image.NEAREST)
        bg = checker(CELL_W, CELL_H)
        bg.alpha_composite(img, ((CELL_W - img.width) // 2, (CELL_H - img.height) // 2))
        canvas.paste(bg.convert("RGB"), (cx, cy))
        label = item["name"] if len(item["name"]) <= 22 else item["name"][:21] + "…"
        draw.text((cx + 3, cy + CELL_H + 1), label, font=FONT, fill=(235, 235, 235))
    canvas.save(out)


def main():
    rows = [json.loads(line) for line in open(os.path.join(SPRITES, "library.jsonl"),
                                              encoding="utf-8")]
    os.makedirs(OUT, exist_ok=True)
    for old in os.listdir(OUT):
        if old.endswith(".png"):
            os.remove(os.path.join(OUT, old))
    groups = defaultdict(list)
    for row in rows:
        groups[(row["style"], row["category"])].append(row)
    total = 0
    for (style, category), items in sorted(groups.items()):
        items.sort(key=lambda r: (r["name"].lower(), r["file"]))
        parts = (len(items) + PER_SHEET - 1) // PER_SHEET
        for part in range(parts):
            chunk = items[part * PER_SHEET:(part + 1) * PER_SHEET]
            suffix = "" if part == 0 else f"-{part + 1}"
            name = f"{style}-{category}{suffix}.png"
            sheet(chunk, os.path.join(OUT, name))
            total += 1
    print(f"{total} sheets -> {OUT}")


if __name__ == "__main__":
    main()
