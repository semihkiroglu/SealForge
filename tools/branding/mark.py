"""Generate the SealForge brand mark and the app icon set.

Single source of truth for the mark geometry: a flat-top hexagon (the "seal")
with a check inside. Writes the SVG sources and the rasterised icons straight
into the web app's wwwroot, so regenerating is one command:

    python3 tools/branding/mark.py

Requires Pillow (rasterisation only); the emitted files are committed, so the
script only has to run when the geometry or the colours change.
"""

from __future__ import annotations

import pathlib

from PIL import Image, ImageDraw

MARK = "#8b7dff"          # brand accent, readable on the dark tile and in isolation
TILE = "#0f1117"          # app dark background
HEXAGON = "21.1,12 16.55,19.9 7.45,19.9 2.9,12 7.45,4.1 16.55,4.1"
CHECK = [(8.6, 12.25), (11.05, 14.7), (15.85, 9.3)]
STROKE = 1.9              # in the 24-unit viewBox
SS = 4                    # supersampling factor for antialiased edges

WEB_ROOT = pathlib.Path(__file__).resolve().parents[2] / "src/SealForge.Web/wwwroot"

# mark.svg — bare mark, inherits the surrounding text colour.
MARK_SVG = f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" role="img" aria-label="SealForge">
  <polygon points="{HEXAGON}" stroke="currentColor" stroke-width="{STROKE}" stroke-linejoin="round" />
  <path d="M8.6 12.25 L11.05 14.7 L15.85 9.3" stroke="currentColor" stroke-width="{STROKE}"
        stroke-linecap="round" stroke-linejoin="round" />
</svg>
"""

# favicon.svg — mark on the dark app tile, self-contained so it works as a tab icon.
FAVICON_SVG = f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" role="img" aria-label="SealForge">
  <rect width="24" height="24" rx="5.5" fill="{TILE}" />
  <polygon points="{HEXAGON}" fill="none" stroke="{MARK}" stroke-width="1.7" stroke-linejoin="round" />
  <path d="M8.6 12.25 L11.05 14.7 L15.85 9.3" fill="none" stroke="{MARK}" stroke-width="1.7"
        stroke-linecap="round" stroke-linejoin="round" />
</svg>
"""


def rasterise(size: int) -> Image.Image:
    """Render the tiled mark at `size` px with the hexagon and check antialiased."""
    canvas = size * SS
    img = Image.new("RGBA", (canvas, canvas), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)
    draw.rounded_rectangle((0, 0, canvas - 1, canvas - 1), radius=round(canvas * 0.23), fill=TILE)

    scale = canvas / 24
    hexagon = [tuple(float(v) * scale for v in point.split(",")) for point in HEXAGON.split()]
    draw.polygon(hexagon, outline=MARK, width=max(1, round(1.7 * scale)))
    draw.line([(x * scale, y * scale) for x, y in CHECK],
              fill=MARK, width=max(1, round(1.7 * scale)), joint="curve")
    return img.resize((size, size), Image.Resampling.LANCZOS)


def sample(img: Image.Image, x: int, y: int) -> tuple[int, int, int]:
    raw = img.convert("RGB").getpixel((x, y))
    assert isinstance(raw, tuple), f"unexpected pixel payload {raw!r}"
    return int(raw[0]), int(raw[1]), int(raw[2])


def main() -> None:
    WEB_ROOT.mkdir(parents=True, exist_ok=True)
    (WEB_ROOT / "mark.svg").write_text(MARK_SVG, encoding="utf-8")
    (WEB_ROOT / "favicon.svg").write_text(FAVICON_SVG, encoding="utf-8")

    targets = {"favicon.png": 64, "apple-touch-icon.png": 180}
    for name, size in targets.items():
        rasterise(size).save(WEB_ROOT / name)

    # Self-check: the tile is dark at the corner and the mark paints the accent colour.
    accent = tuple(int(MARK.lstrip("#")[i:i + 2], 16) for i in (0, 2, 4))
    for name, size in targets.items():
        img = Image.open(WEB_ROOT / name)
        assert img.size == (size, size), f"{name}: unexpected size {img.size}"
        corner = sample(img, 1, 1)
        assert all(channel < 40 for channel in corner), f"{name}: tile corner is not dark ({corner})"
        # A point on the check stroke, in viewBox units scaled to this raster.
        on_check = sample(img, round(8.6 * size / 24), round(12.25 * size / 24))
        assert all(abs(a - b) < 24 for a, b in zip(on_check, accent)), \
            f"{name}: mark is missing at the check ({on_check} vs {accent})"
    print(f"wrote mark.svg, favicon.svg, {', '.join(targets)} to {WEB_ROOT}")


if __name__ == "__main__":
    main()
