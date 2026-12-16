"""
Vigia -- turns the icon (assets/icon.svg: a spyglass on a rounded tile) into the
program's icons, one for each theme colour.
Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
Date: December 14, 2026
SPDX-License-Identifier: GPL-2.0-only

    python tools/make_icons.py         (needs Pillow and a Chromium browser: Edge, Chrome or Brave)

The drawing uses #3FA9E6 for the tile and #9FD4F3 for the glass of the lens. For each theme
colour both are replaced (the glass becomes the tile mixed half with white), the SVG is drawn
by the browser in headless mode at 1024 px and reduced, so every size has smooth edges. The keys and
their order are those of src/Vigia/Accents.cs; the tiles are a little different from the
accents there, so that each icon reads well on its own.

Writes:
  src/Vigia/icons/vigia_<key>.ico   one per theme colour, 16-256 px
  src/Vigia/Vigia.ico               the default (sky blue), for the program file
  assets/vigia.png                  the default at 1024 px, for the manuals and the installer
  docs/images/icon_palette.png      every colour in one picture, for anyone who wants to use them
"""

import subprocess
import tempfile
from pathlib import Path

from PIL import Image

from common import find_browser

ROOT = Path(__file__).resolve().parent.parent
TILE, GLASS = "#3FA9E6", "#9FD4F3"
PALETTE = [
    ("gold", "#C8961E"), ("purple", "#5B2A86"), ("sky", "#3FA9E6"), ("ember", "#E8602C"),
    ("red", "#C8102E"), ("yellow", "#F2B705"), ("green", "#1E9E4A"), ("teal", "#00897B"),
    ("blue", "#1F5FD1"), ("pink", "#D81B79"), ("black", "#1E1E20"), ("white", "#F7F7F5"),
]
DEFAULT = "sky"
SIZES = [16, 24, 32, 48, 64, 128, 256]


def mix_white(hex_colour, amount):
    rgb = [int(hex_colour[i:i + 2], 16) for i in (1, 3, 5)]
    return "#" + "".join(f"{round(c + (255 - c) * amount):02X}" for c in rgb)


def render(svg_text, out_png, work):
    """The SVG drawn by the headless browser on a transparent page, 1024 x 1024."""
    page = work / "icon.html"
    page.write_text("<!doctype html><html><body style='margin:0;background:transparent'>"
                    + svg_text.replace('width="1024" height="1024"', 'width="1024" height="1024" style="display:block"')
                    + "</body></html>", encoding="utf-8")
    subprocess.run([find_browser(), "--headless=new", "--disable-gpu", "--no-first-run", "--hide-scrollbars",
                    "--default-background-color=00000000", "--window-size=1024,1024",
                    f"--user-data-dir={work / 'profile'}", f"--screenshot={out_png}", page.as_uri()],
                   check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=120)


def main():
    svg = (ROOT / "assets" / "icon.svg").read_text(encoding="utf-8")
    if TILE not in svg or GLASS not in svg:
        raise SystemExit(f"make_icons.py: the icon no longer uses {TILE} and {GLASS}")
    icons = ROOT / "src" / "Vigia" / "icons"
    images = ROOT / "docs" / "images"
    images.mkdir(parents=True, exist_ok=True)
    smalls = []
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        for key, tile in PALETTE:
            png = work / f"{key}.png"
            render(svg.replace(GLASS, mix_white(tile, 0.5)).replace(TILE, tile), png, work)
            big = Image.open(png).convert("RGBA")
            small = big.resize((256, 256), Image.LANCZOS)
            small.save(icons / f"vigia_{key}.ico", sizes=[(n, n) for n in SIZES])
            if key == DEFAULT:
                small.save(ROOT / "src" / "Vigia" / "Vigia.ico", sizes=[(n, n) for n in SIZES])
                big.save(ROOT / "assets" / "vigia.png")
            smalls.append(small.resize((128, 128), Image.LANCZOS))
    cols = 6
    sheet = Image.new("RGBA", (cols * 148 + 20, 2 * 148 + 20), (0, 0, 0, 0))
    for i, sm in enumerate(smalls):
        sheet.alpha_composite(sm, (20 + (i % cols) * 148, 20 + (i // cols) * 148))
    sheet.save(images / "icon_palette.png")
    print("icons written:", ", ".join(k for k, _ in PALETTE))


if __name__ == "__main__":
    main()
