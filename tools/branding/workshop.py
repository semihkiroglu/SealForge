"""Build the SealForge workshop brand kit. Developer tooling only: the app serves committed files.

    pip install -r tools/branding/requirements.txt
    sudo apt-get install potrace
    python tools/branding/workshop.py
"""
from __future__ import annotations

import hashlib
import json
import re
import shutil
import struct
import subprocess
import tempfile
import zipfile
from pathlib import Path

import cairosvg
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.transformPen import TransformPen
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont
from PIL import Image, ImageChops, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[2]
SOURCE = Path(__file__).resolve().parent / "source"
MASTER = SOURCE / "workshop-master.png"
KIT = ROOT / "branding/workshop"
PUBLIC_URL = "https://semihkiroglu.github.io/sealforge-site/"
TEAL, COPPER = (49, 107, 115), (159, 84, 46)

PALETTE = {
    "light": {
        "brand": "#316b73", "brandHover": "#28626a", "warm": "#9f542e", "warmHover": "#8a4526",
        "ink": "#203033", "muted": "#56666a", "paper": "#f7f8f5", "surface": "#ffffff",
        "soft": "#ebf2ef", "line": "#d8e1de", "onBrand": "#ffffff",
    },
    "dark": {
        "brand": "#87c2c6", "brandHover": "#a6d5d6", "warm": "#e5ad7d", "warmHover": "#f0c39a",
        "ink": "#eef5f3", "muted": "#a7bcbb", "paper": "#151b1d", "surface": "#1c2426",
        "soft": "#243033", "line": "#33454a", "onBrand": "#151b1d",
    },
}


def svg(width: int, height: int, body: str, label: str = "SealForge") -> str:
    return (f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" '
            f'viewBox="0 0 {width} {height}" role="img" aria-label="{label}">{body}</svg>\n')


def lettering(font: TTFont, text: str, size: float, x: float, baseline: float) -> str:
    glyphs, cmap = font.getGlyphSet(), font.getBestCmap()
    scale = size / font["head"].unitsPerEm
    pen = SVGPathPen(glyphs)
    for char in text:
        name = cmap[ord(char)]
        glyphs[name].draw(TransformPen(pen, (scale, 0, 0, -scale, x, baseline)))
        x += glyphs[name].width * scale - size * 0.024
    return pen.getCommands()


def split_layers(master: Path) -> tuple[Image.Image, Image.Image]:
    """Separate the flat teal body from the copper tool using the red/blue crossover."""
    image = Image.open(master).convert("RGB")
    red, blue = image.getchannel("R"), image.getchannel("B")
    teal_side = ImageChops.subtract(blue, red).point(lambda v: 255 if v > 2 else 0)
    copper_side = ImageChops.subtract(red, blue).point(lambda v: 255 if v > 2 else 0)
    teal = red.point(lambda v: min(255, round((255 - v) * 255 / (255 - TEAL[0]))))
    copper = blue.point(lambda v: min(255, round((255 - v) * 255 / (255 - COPPER[2]))))
    teal = ImageChops.multiply(teal, teal_side).point(lambda v: v if v > 30 else 0)
    copper = ImageChops.multiply(copper, copper_side).point(lambda v: v if v > 30 else 0)
    teal, copper = teal.filter(ImageFilter.MedianFilter(3)), copper.filter(ImageFilter.MedianFilter(3))
    boxes = [layer.point(lambda v: 255 if v > 24 else 0).getbbox() for layer in (teal, copper)]
    boxes = [box for box in boxes if box]
    union = (min(b[0] for b in boxes), min(b[1] for b in boxes),
             max(b[2] for b in boxes), max(b[3] for b in boxes))
    margin = 22
    union = (max(0, union[0] - margin), max(0, union[1] - margin),
             min(image.width, union[2] + margin), min(image.height, union[3] + margin))
    return teal.crop(union), copper.crop(union)


def trace(mask: Image.Image, workdir: Path) -> tuple[str, str, int, int]:
    bitmap = mask.point(lambda v: 0 if v > 150 else 255).convert("L")  # potrace expects black ink
    source = workdir / "mask.bmp"
    bitmap.save(source, format="BMP")
    target = workdir / "mask.svg"
    subprocess.run(["potrace", "--svg", "--flat", "-t", "12", "-a", "1.0", "-O", "0.35",
                    "-o", str(target), str(source)], check=True)
    text = target.read_text()
    # potrace emits tenth-pixel coordinates and a Y flip; keep its group transform intact.
    transform = re.search(r'<g[^>]*transform="([^"]+)"', text).group(1)
    paths = re.findall(r'\sd="([^"]+)"', text)
    width, height = bitmap.size
    return "".join(f'<path fill-rule="evenodd" d="{contour}"/>' for contour in paths), transform, width, height


def main() -> None:
    for folder in ("logo", "symbol", "icon", "email", "social", "raw", "docs"):
        (KIT / folder).mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        workdir = Path(tmp)
        body_mask, accent_mask = split_layers(MASTER)
        body_path, trace_transform, width, height = trace(body_mask, workdir)
        accent_path, _, _, _ = trace(accent_mask, workdir)
    for name, mask in (("body", body_mask), ("accent", accent_mask)):
        mask.save(KIT / "raw" / f"layer-{name}.png")
    shutil.copyfile(MASTER, KIT / "raw/workshop-master.png")
    scale = 100 / width
    size = (round(width * scale), round(height * scale))
    body_group = f'<g transform="scale({scale:.4f})"><g transform="{trace_transform}">{body_path}</g></g>'
    accent_group = f'<g transform="scale({scale:.4f})"><g transform="{trace_transform}">{accent_path}</g></g>'

    def emblem(fill: str, accent: str | None) -> str:
        return (body_group.replace("<g ", f'<g fill="{fill}" ', 1)
                + accent_group.replace("<g ", f'<g fill="{accent or fill}" ', 1))

    size = (round(width * scale), round(height * scale))
    emit_svg = KIT / "symbol"
    variants = {"color": (PALETTE["light"]["brand"], PALETTE["light"]["warm"])}
    for name, (fill, accent) in variants.items():
        (emit_svg / f"symbol-{name}.svg").write_text(svg(*size, emblem(fill, accent)))
    (emit_svg / "symbol-mono.svg").write_text(svg(*size, emblem("#203033", None)))
    (emit_svg / "symbol-white.svg").write_text(svg(*size, emblem("#ffffff", None)))
    (emit_svg / "symbol-on-dark.svg").write_text(
        svg(*size, emblem(PALETTE["dark"]["brand"], PALETTE["dark"]["warm"])))

    font = instantiateVariableFont(TTFont(SOURCE / "Inter.ttf"), {"wght": 650, "opsz": 24})
    word_size, word_x, word_baseline = 40, 68, 46
    word = lettering(font, "SealForge", word_size, word_x, word_baseline)
    symbol_height = 58
    glyph_scale = symbol_height / size[1]
    glyph_width = size[0] * glyph_scale
    word_width = sum(font.getGlyphSet()[font.getBestCmap()[ord(c)]].width
                     for c in "SealForge") * word_size / font["head"].unitsPerEm
    for name, brand, warm, ink in (
            ("on-light", PALETTE["light"]["brand"], PALETTE["light"]["warm"], PALETTE["light"]["ink"]),
            ("on-dark", PALETTE["dark"]["brand"], PALETTE["dark"]["warm"], PALETTE["dark"]["ink"]),
            ("black", "#000000", "#000000", "#000000"),
            ("white", "#ffffff", "#ffffff", "#ffffff")):
        accent = None if name in ("black", "white") else warm
        lockup = (f'<g transform="translate(6 {(64 - symbol_height) / 2:.2f}) scale({glyph_scale:.6f})">'
                  f'{emblem(brand, accent)}</g><path fill="{ink}" d="{word}"/>')
        (emit_svg.parent / "logo" / f"logo-{name}.svg").write_text(svg(300, 64, lockup))
        stack_x = (300 - glyph_width) / 2
        stack_word = lettering(font, "SealForge", word_size, (300 - word_width) / 2, 150)
        stack_body = (f'<g transform="translate({stack_x:.2f} 4) scale({glyph_scale:.6f})">'
                      f'{emblem(brand, accent)}</g><path fill="{ink}" d="{stack_word}"/>')
        (emit_svg.parent / "logo" / f"logo-stacked-{name}.svg").write_text(svg(300, 172, stack_body))

    # Micro icon: hand-simplified geometry so the head, stamp and sheet survive 16 px.
    def icon(brand: str, warm: str, paper: str = "#ffffff") -> str:
        return (f'<circle cx="31" cy="22" r="14" fill="{brand}"/>'
                f'<ellipse cx="40.6" cy="27" rx="5.8" ry="4.8" fill="{brand}"/>'
                f'<circle cx="25.6" cy="19.4" r="2.5" fill="{paper}"/>'
                f'<rect x="30.6" y="33.4" width="5.2" height="9.6" rx="2.3" fill="{warm}"/>'
                f'<rect x="7" y="42.4" width="50" height="16.4" rx="3.6" fill="{paper}"/>'
                f'<circle cx="20.4" cy="50.4" r="2.5" fill="{warm}"/>'
                f'<path d="M25.4 51 q2.8-2.6 5.2 0t5 0" fill="none" stroke="{warm}" '
                f'stroke-width="2.2" stroke-linecap="round"/>')
    (KIT / "icon" / "icon.svg").write_text(svg(64, 64, icon(PALETTE["light"]["brand"], PALETTE["light"]["warm"])))
    (KIT / "icon" / "icon-mono.svg").write_text(svg(64, 64, icon("#203033", "#203033")))
    # 16 px cannot carry the imprint: it turns into a smudge. Head, tool and sheet only.
    micro = (f'<circle cx="31" cy="22" r="14.5" fill="{PALETTE["dark"]["brand"]}"/>'
             f'<ellipse cx="41" cy="27.4" rx="6" ry="5" fill="{PALETTE["dark"]["brand"]}"/>'
             f'<rect x="30" y="34" width="6" height="9.4" rx="2.6" fill="{PALETTE["dark"]["warm"]}"/>'
             f'<rect x="7" y="42.4" width="50" height="16.4" rx="3.6" fill="#eef5f3"/>')
    (KIT / "icon" / "icon-16.svg").write_text(
        svg(64, 64, f'<rect width="64" height="64" rx="14" fill="{PALETTE["dark"]["paper"]}"/>'
                    f'<g transform="translate(3.5 3.5) scale(.890625)">{micro}</g>'))
    tile = (f'<rect width="64" height="64" rx="14" fill="{PALETTE["dark"]["paper"]}"/>'
            f'<g transform="translate(3.5 3.5) scale(.890625)">'
            f'{icon(PALETTE["dark"]["brand"], PALETTE["dark"]["warm"], "#eef5f3")}</g>')
    (KIT / "icon" / "icon-tile.svg").write_text(svg(64, 64, tile))

    png = {}
    def render(source: Path, target: Path, width_px: int) -> None:
        cairosvg.svg2png(url=str(source), write_to=str(target), output_width=width_px)
        png[str(target)] = width_px

    render(KIT / "symbol/symbol-color.svg", KIT / "symbol/symbol-1024.png", 1024)
    render(KIT / "symbol/symbol-on-dark.svg", KIT / "symbol/symbol-on-dark-1024.png", 1024)
    for name in ("on-light", "on-dark", "black", "white"):
        render(KIT / f"logo/logo-{name}.svg", KIT / f"logo/logo-{name}-1200.png", 1200)
        render(KIT / f"logo/logo-stacked-{name}.svg", KIT / f"logo/logo-stacked-{name}-900.png", 900)
    for px in (16, 32, 48, 64, 128, 180, 192, 256, 512, 1024):
        source = KIT / ("icon/icon-16.svg" if px == 16 else "icon/icon-tile.svg")
        render(source, KIT / f"icon/icon-{px}.png", px)
    render(KIT / "icon/icon.svg", KIT / "icon/icon-512.png", 512)
    render(KIT / "icon/icon-mono.svg", KIT / "icon/icon-mono-512.png", 512)
    # Pillow only resamples one source for ICO; write PNG-compressed entries so 16 px
    # comes from the micro drawing instead of a downscaled smudge.
    sizes = (16, 32, 48, 64)
    images = [(px, (KIT / f"icon/icon-{px}.png").read_bytes()) for px in sizes]
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    directory, payload = b"", b""
    for px, data in images:
        directory += struct.pack("<BBBBHHII", px, px, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
        payload += data
    (KIT / "icon/favicon.ico").write_bytes(header + directory + payload)
    with Image.open(KIT / "icon/icon-180.png") as touch:
        touch.save(KIT / "icon/apple-touch-icon.png")

    card = Image.new("RGB", (1200, 630), PALETTE["dark"]["paper"])
    draw = ImageDraw.Draw(card)
    logo = Image.open(KIT / "logo/logo-on-dark-1200.png")
    logo.thumbnail((560, 150), Image.Resampling.LANCZOS)
    card.paste(logo, (72, 74), logo)
    symbol = Image.open(KIT / "symbol/symbol-on-dark-1024.png")
    symbol.thumbnail((360, 360), Image.Resampling.LANCZOS)
    card.paste(symbol, (790, 150), symbol)
    card.save(KIT / "social/social-card.png")

    (KIT / "raw/palette.json").write_text(json.dumps(
        {"palette": PALETTE, "master": "workshop-master.png",
         "layers": {"body": "layer-body.png", "accent": "layer-accent.png"},
         "note": "Teal is the brand colour. Copper marks the maker's tool and imprint only."},
        indent=2) + "\n")
    (KIT / "raw/viewbox.json").write_text(json.dumps(
        {"symbol": f"{size[0]}x{size[1]}", "trace_scale": round(scale, 6),
         "master_pixels": f"{width}x{height}"}, indent=2) + "\n")
    print(f"Symbol {size[0]}x{size[1]} from {width}x{height}; {len(png)} PNG rendered")

    # Email: an opaque light plate keeps the dark wordmark readable in dark-mode clients.
    plate = (f'<rect width="324" height="88" rx="8" fill="#ffffff"/>'
             f'<g transform="translate(12 12)">'
             f'<g transform="translate(6 {(64 - symbol_height) / 2:.2f}) scale({glyph_scale:.6f})">'
             f'{emblem(PALETTE["light"]["brand"], PALETTE["light"]["warm"])}</g>'
             f'<path fill="{PALETTE["light"]["ink"]}" d="{word}"/></g>')
    (KIT / "email" / "email-logo.svg").write_text(svg(324, 88, plate))
    cairosvg.svg2png(url=str(KIT / "email/email-logo.svg"),
                     write_to=str(KIT / "email" / "email-logo.png"), output_width=648)
    signature = f'''<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>SealForge email signature</title></head><body>
<table role="presentation" cellpadding="0" cellspacing="0" border="0" style="font-family:Arial,Helvetica,sans-serif;color:#203033;background:#ffffff;max-width:380px;">
<tr><td style="padding:0 0 10px;"><a href="{PUBLIC_URL}" style="text-decoration:none;"><img src="{PUBLIC_URL}assets/brand-workshop/email-logo.png" width="216" height="59" alt="SealForge" style="display:block;border:0;width:216px;height:59px;"></a></td></tr>
<tr><td style="padding:0 12px 8px;font-size:13px;line-height:20px;color:#56666a;">Self-hosted code signing.<br>Your keys stay home. Your signature leaves the workshop.</td></tr>
<tr><td style="padding:0 12px 12px;font-size:13px;line-height:20px;"><a href="{PUBLIC_URL}" style="color:#316b73;text-decoration:underline;">Explore SealForge</a></td></tr>
</table></body></html>
'''
    (KIT / "email" / "signature.html").write_text(signature)

    files = sorted(path for path in KIT.rglob("*") if path.is_file()
                   and path.suffix != ".zip" and path.name != "manifest.json")
    manifest = {str(path.relative_to(KIT)): hashlib.sha256(path.read_bytes()).hexdigest()
                for path in files}
    (KIT / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
    archive = KIT / "sealforge-brand-kit-workshop.zip"
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
        for path in files + [KIT / "manifest.json"]:
            bundle.write(path, path.relative_to(KIT))
    print(f"{len(files) + 1} files, archive {archive.stat().st_size // 1024} KiB")


if __name__ == "__main__":
    main()
