#!/usr/bin/env python3
# Copyright (C) 2026 Bezda86
# SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception
"""Creates the icon files of StorageFerry from the SVG sources in design/ikona/.

    python tools/ikona.py

StorageFerry_small.svg (drawn on a 16 px grid) gives the sizes 16, 20 and 24 px,
StorageFerry.svg the sizes 32, 40, 48, 64 and 256 px. Output:
  design/ikona/StorageFerry.ico  all sizes; up to 64 px as 32-bit BMP, 256 px as PNG
  design/ikona/StorageFerry.png  256 px
The output depends only on the SVG files, so running the script again changes nothing in Git.

Needs rsvg-convert (librsvg, e.g. the Debian/Ubuntu package librsvg2-bin) and Pillow.
"""

from __future__ import annotations

import argparse
import io
import shutil
import struct
import subprocess
import sys
from pathlib import Path

from PIL import Image

ICON_DIR = Path(__file__).resolve().parent.parent / "design" / "ikona"
LARGE_SVG = ICON_DIR / "StorageFerry.svg"
SMALL_SVG = ICON_DIR / "StorageFerry_small.svg"
ICO_FILE = ICON_DIR / "StorageFerry.ico"
PNG_FILE = ICON_DIR / "StorageFerry.png"

SMALL_SIZES = (16, 20, 24)
LARGE_SIZES = (32, 40, 48, 64, 256)
PNG_SIZE = 256
PNG_ENTRY_MIN_SIZE = 256  # ICO entries of this size are stored as PNG, smaller ones as BMP


def render(svg: Path, size: int) -> Image.Image:
    """Renders the SVG to a square RGBA image of the given size in pixels."""
    result = subprocess.run(
        ["rsvg-convert", "--width", str(size), "--height", str(size), str(svg)],
        check=True,
        capture_output=True,
    )
    image = Image.open(io.BytesIO(result.stdout)).convert("RGBA")
    if image.size != (size, size):
        raise ValueError(f"{svg.name}: čekal jsem {size} × {size} px, vyšlo {image.size[0]} × {image.size[1]} px")
    return image


def png_bytes(image: Image.Image) -> bytes:
    buffer = io.BytesIO()
    image.save(buffer, format="PNG", optimize=True)
    return buffer.getvalue()


def bmp_bytes(image: Image.Image) -> bytes:
    """ICO entry as a 32-bit BMP: BITMAPINFOHEADER with double height, BGRA rows bottom-up, then the AND mask."""
    width, height = image.size
    header = struct.pack("<IiiHHIIiiII", 40, width, height * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    pixels = image.tobytes("raw", "BGRA")
    row = width * 4
    colors = b"".join(pixels[y * row:(y + 1) * row] for y in reversed(range(height)))

    # The AND mask marks fully transparent pixels; Windows uses the alpha channel, older readers the mask.
    alpha = image.getchannel("A").tobytes()
    mask_row = (width + 31) // 32 * 4
    mask = bytearray()
    for y in reversed(range(height)):
        bits = bytearray(mask_row)
        for x in range(width):
            if alpha[y * width + x] == 0:
                bits[x // 8] |= 0x80 >> (x % 8)
        mask += bits
    return header + colors + bytes(mask)


def ico_bytes(images: list[Image.Image]) -> bytes:
    """ICO file with one entry per image, from the smallest."""
    entries = []
    for image in sorted(images, key=lambda item: item.size[0]):
        size = image.size[0]
        entries.append((size, png_bytes(image) if size >= PNG_ENTRY_MIN_SIZE else bmp_bytes(image)))

    directory = bytearray(struct.pack("<HHH", 0, 1, len(entries)))
    data = bytearray()
    offset = 6 + 16 * len(entries)
    for size, entry in entries:
        side = 0 if size >= 256 else size  # 0 means 256 px
        directory += struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(entry), offset + len(data))
        data += entry
    return bytes(directory + data)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Vytvoří StorageFerry.ico a StorageFerry.png ze SVG v design/ikona/.")
    parser.parse_args(argv)

    if shutil.which("rsvg-convert") is None:
        print("Chybí rsvg-convert (librsvg, v Debianu a Ubuntu balíček librsvg2-bin).", file=sys.stderr)
        return 1
    for svg in (LARGE_SVG, SMALL_SVG):
        if not svg.is_file():
            print(f"Chybí {svg}.", file=sys.stderr)
            return 1

    images = [render(SMALL_SVG, size) for size in SMALL_SIZES] + [render(LARGE_SVG, size) for size in LARGE_SIZES]
    ICO_FILE.write_bytes(ico_bytes(images))
    PNG_FILE.write_bytes(png_bytes(render(LARGE_SVG, PNG_SIZE)))

    sizes = ", ".join(str(size) for size in sorted(SMALL_SIZES + LARGE_SIZES))
    print(f"Hotovo: {ICO_FILE.name} ({sizes} px), {PNG_FILE.name} ({PNG_SIZE} px).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
