"""Build committed brand assets, never at application runtime.

pip install -r tools/branding/requirements.txt
python tools/branding/mark.py --site ../sealforge-site
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import zipfile

import cairosvg
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.transformPen import TransformPen
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
SOURCE = Path(__file__).resolve().parent / "source"
KIT = ROOT / "branding"
ASSETS = KIT / "assets"
WEB = ROOT / "src/SealForge.Web/wwwroot"
PUBLIC_URL = "https://semihkiroglu.github.io/sealforge-site/"
PALETTE = {"indigo": "#6366f1", "iris": "#818cf8", "ink": "#1a1d23", "graphite": "#0f1117", "paper": "#f8f9fb", "white": "#ffffff"}
# A closed seal contains the approval cutout: key custody + verified signature.
SEAL = ("M21 5H43Q45.4 5 46.6 7.1L59 28.5Q61 32 59 35.5L46.6 56.9"
        "Q45.4 59 43 59H21Q18.6 59 17.4 56.9L5 35.5Q3 32 5 28.5L17.4 7.1Q18.6 5 21 5Z"
        "M18.8 31.8L23 27.6L28.7 33.3L42.6 19.4L46.8 23.6L28.7 41.7Z")


def svg(width: int, height: int, body: str) -> str:
    return (f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" '
            f'viewBox="0 0 {width} {height}" role="img" aria-label="SealForge">{body}</svg>\n')


def mark(color: str) -> str:
    return f'<path fill="{color}" fill-rule="evenodd" d="{SEAL}"/>'


def lettering(font: TTFont, text: str, size: float, x: float, baseline: float) -> str:
    glyphs, cmap = font.getGlyphSet(), font.getBestCmap()
    scale = size / font["head"].unitsPerEm
    pen = SVGPathPen(glyphs)
    for char in text:
        name = cmap[ord(char)]
        glyphs[name].draw(TransformPen(pen, (scale, 0, 0, -scale, x, baseline)))
        x += glyphs[name].width * scale - size * 0.024
    return pen.getCommands()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--site", type=Path, help="Synchronize assets to the existing static site")
    args = parser.parse_args()
    if args.site and not (args.site / "index.html").is_file():
        parser.error("--site must point at the existing sealforge-site directory")
    ASSETS.mkdir(parents=True, exist_ok=True)
    font = instantiateVariableFont(TTFont(SOURCE / "Inter.ttf"), {"wght": 650, "opsz": 24})
    word = lettering(font, "SealForge", 42, 78, 45)
    variants = {"on-light": (PALETTE["indigo"], PALETTE["ink"]),
                "on-dark": (PALETTE["iris"], PALETTE["white"]),
                "black": ("#000000", "#000000"), "white": ("#ffffff", "#ffffff")}
    generated: list[Path] = []

    def emit(name: str, content: str, *, png_width: int = 0, pdf: bool = False) -> None:
        target = ASSETS / f"{name}.svg"
        target.write_text(content, encoding="utf-8")
        generated.append(target)
        if png_width:
            dest = target.with_suffix(".png")
            cairosvg.svg2png(bytestring=content.encode(), write_to=str(dest), output_width=png_width)
            generated.append(dest)
        if pdf:
            dest = target.with_suffix(".pdf")
            cairosvg.svg2pdf(bytestring=content.encode(), write_to=str(dest))
            generated.append(dest)

    for name, (accent, ink) in variants.items():
        emit(f"symbol-{name}", svg(64, 64, mark(accent)), png_width=1024)
        emit(f"logo-{name}", svg(300, 64, mark(accent) + f'<path fill="{ink}" d="{word}"/>'), png_width=1200, pdf=True)
        stacked_word = lettering(font, "SealForge", 42, 39, 157)
        emit(f"logo-stacked-{name}", svg(300, 180,
             f'<g transform="translate(106 0) scale(1.375)">{mark(accent)}</g>'
             f'<path fill="{ink}" d="{stacked_word}"/>'), png_width=1200)

    tile = f'<rect width="64" height="64" rx="15" fill="{PALETTE["graphite"]}"/><g transform="translate(7 7) scale(.78125)">{mark(PALETTE["iris"])}</g>'
    emit("app-icon", svg(64, 64, tile), png_width=1024)
    emit("app-icon-maskable", svg(64, 64,
         f'<rect width="64" height="64" fill="{PALETTE["graphite"]}"/>'
         f'<g transform="translate(13 13) scale(.59375)">{mark(PALETTE["iris"])}</g>'), png_width=512)
    for size in (16, 32, 48, 64, 128, 180, 192, 256, 512):
        dest = ASSETS / f"icon-{size}.png"
        cairosvg.svg2png(bytestring=svg(64, 64, tile).encode(), write_to=str(dest), output_width=size, output_height=size)
        generated.append(dest)
    dest = ASSETS / "favicon.ico"
    with Image.open(ASSETS / "app-icon.png") as icon:
        icon.save(dest, sizes=[(16, 16), (32, 32), (48, 48), (64, 64)])
    generated.append(dest)

    # Opaque paper protects the dark wordmark in dark-mode email clients.
    emit("email-logo", svg(324, 88, '<rect width="324" height="88" rx="8" fill="#ffffff"/>'
         f'<g transform="translate(12 12)">{mark(PALETTE["indigo"])}<path fill="{PALETTE["ink"]}" d="{word}"/></g>'), png_width=648)
    signature = f'''<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>SealForge email signature</title></head><body>
<table role="presentation" cellpadding="0" cellspacing="0" border="0" style="font-family:Arial,Helvetica,sans-serif;color:#1a1d23;background:#ffffff;max-width:360px;">
<tr><td style="padding:0 0 10px;"><a href="{PUBLIC_URL}" style="text-decoration:none;"><img src="{PUBLIC_URL}assets/brand/email-logo.png" width="216" height="59" alt="SealForge" style="display:block;border:0;width:216px;height:59px;"></a></td></tr>
<tr><td style="padding:0 12px 8px;font-size:13px;line-height:20px;color:#4b5563;">Self-hosted code signing.<br>Your software. Your signature. Your keys.</td></tr>
<tr><td style="padding:0 12px 12px;font-size:13px;line-height:20px;"><a href="{PUBLIC_URL}" style="color:#4f46e5;text-decoration:underline;">Explore SealForge</a></td></tr>
</table></body></html>\n'''
    dest = ASSETS / "email-signature.html"
    dest.write_text(signature, encoding="utf-8")
    generated.append(dest)
    lines = [lettering(font, text, 66, 72, baseline) for text, baseline in
             [("Your software.", 252), ("Your signature.", 334), ("Your keys.", 416)]]
    tagline = lettering(font, "Self-hosted code signing", 24, 72, 534)
    emit("social-card", svg(1200, 630,
         f'<rect width="1200" height="630" fill="{PALETTE["graphite"]}"/>'
         f'<g transform="translate(72 54)">{mark(PALETTE["iris"])}<path fill="#ffffff" d="{word}"/></g>'
         f'<path fill="#ffffff" d="{lines[0]}{lines[1]}"/><path fill="{PALETTE["iris"]}" d="{lines[2]}"/>'
         f'<path fill="#cbd0df" d="{tagline}"/>'
         f'<g transform="translate(800 190) scale(4.5)">{mark(PALETTE["iris"])}</g>'), png_width=1200)
    dest = ASSETS / "palette.json"
    dest.write_text(json.dumps(PALETTE, indent=2) + "\n", encoding="utf-8")
    generated.append(dest)
    shutil.copyfile(SOURCE / "OFL.txt", ASSETS / "FONT-LICENSE.txt")
    generated.append(ASSETS / "FONT-LICENSE.txt")
    manifest = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in sorted(generated)}
    (KIT / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

    web_brand = WEB / "brand"
    web_brand.mkdir(parents=True, exist_ok=True)
    for name in ("logo-on-light.svg", "logo-on-dark.svg", "symbol-on-light.svg", "symbol-on-dark.svg", "icon-192.png", "icon-512.png"):
        shutil.copyfile(ASSETS / name, web_brand / name)
    for target, source in {"favicon.svg": "app-icon.svg", "favicon.png": "icon-64.png", "favicon.ico": "favicon.ico", "apple-touch-icon.png": "icon-180.png", "mark.svg": "symbol-on-light.svg"}.items():
        shutil.copyfile(ASSETS / source, WEB / target)
    archive = KIT / "sealforge-brand-kit.zip"
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as bundle:
        for source in sorted(generated + [KIT / "manifest.json", KIT / "README.md"]):
            bundle.write(source, source.relative_to(KIT))
    if args.site:
        site = args.site.resolve()
        for source in generated:
            target = site / "assets/brand" / source.name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)
        for target, source in {"mark.svg": "symbol-on-light.svg", "favicon.svg": "app-icon.svg", "favicon-32.png": "icon-32.png", "apple-touch-icon.png": "icon-180.png", "icon-512.png": "icon-512.png", "og.png": "social-card.png", "favicon.ico": "favicon.ico"}.items():
            shutil.copyfile(ASSETS / source, site / "assets/img" / target)
        downloads = site / "assets/downloads"
        downloads.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(archive, downloads / archive.name)
    print(f"Built {len(generated)} assets. Archive: {archive}")
    print(f"Application: {web_brand}; site sync: {args.site or 'not requested'}")


if __name__ == "__main__":
    main()
