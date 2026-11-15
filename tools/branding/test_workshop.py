"""Contract checks for the workshop brand kit. Run after tools/branding/workshop.py."""
from __future__ import annotations

import hashlib
import json
import re
import zipfile
from pathlib import Path
from xml.etree import ElementTree

from PIL import Image

KIT = Path(__file__).resolve().parents[2] / "branding/workshop"
failures: list[str] = []


def check(condition: bool, message: str) -> None:
    if not condition:
        failures.append(message)


def luminance(hex_color: str) -> float:
    values = [int(hex_color[i:i + 2], 16) / 255 for i in (1, 3, 5)]
    linear = [v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4 for v in values]
    return sum(w * v for w, v in zip((0.2126, 0.7152, 0.0722), linear))


def contrast(a: str, b: str) -> float:
    high, low = sorted((luminance(a), luminance(b)), reverse=True)
    return (high + 0.05) / (low + 0.05)


manifest = json.loads((KIT / "manifest.json").read_text())
on_disk = {str(p.relative_to(KIT)) for p in KIT.rglob("*") if p.is_file()
           and p.suffix != ".zip" and p.name != "manifest.json"}
check(set(manifest) == on_disk, f"manifest mismatch: {set(manifest) ^ on_disk}")
for name, digest in manifest.items():
    check(hashlib.sha256((KIT / name).read_bytes()).hexdigest() == digest, f"hash drift: {name}")

for svg_file in sorted(KIT.rglob("*.svg")):
    text = svg_file.read_text()
    # Repo-authored files from workshop.py; not untrusted input, so no defusedxml needed.
    root = ElementTree.fromstring(text)
    check(root.get("viewBox") is not None, f"{svg_file.name}: no viewBox")
    check("<image" not in text, f"{svg_file.name}: embedded raster")

for size in (16, 32, 48, 64, 128, 180, 192, 256, 512, 1024):
    with Image.open(KIT / f"icon/icon-{size}.png") as icon:
        check(icon.size == (size, size), f"icon-{size}: {icon.size}")
with Image.open(KIT / "icon/favicon.ico") as ico:
    check(sorted(ico.info.get("sizes", [])) == [(16, 16), (32, 32), (48, 48), (64, 64)],
          f"favicon sizes: {ico.info.get('sizes')}")

archive = KIT / "sealforge-brand-kit-workshop.zip"
with zipfile.ZipFile(archive) as bundle:
    check(bundle.testzip() is None, "archive is corrupt")
    entries = set(bundle.namelist())
    check(entries == set(manifest) | {"manifest.json"}, f"archive differs: {entries ^ (set(manifest) | {'manifest.json'})}")
    for name in entries:
        check(bundle.read(name) == (KIT / name).read_bytes(), f"archive bytes differ: {name}")

palette = json.loads((KIT / "raw/palette.json").read_text())["palette"]
for mode in ("light", "dark"):
    tokens = palette[mode]
    check(contrast(tokens["ink"], tokens["paper"]) >= 4.5, f"{mode}: ink on paper")
    check(contrast(tokens["brand"], tokens["paper"]) >= 4.5, f"{mode}: brand on paper")
    check(contrast(tokens["muted"], tokens["paper"]) >= 4.5, f"{mode}: muted on paper")
check(palette["dark"]["paper"] != palette["light"]["paper"], "dark paper must differ")

for doc in ("brand-guidelines", "letterhead"):
    pdf = KIT / f"docs/{doc}.pdf"
    check(pdf.is_file() and pdf.stat().st_size > 10_000, f"{doc}.pdf missing or empty")
    pages = len(re.findall(rb"/Type\s*/Page[^s]", pdf.read_bytes()))
    check(pages >= (9 if doc == "brand-guidelines" else 1), f"{doc}.pdf pages: {pages}")
    check((KIT / f"docs/{doc}.html").is_file(), f"{doc}.html source missing")

signature = (KIT / "email/signature.html").read_text()
check("assets/brand-workshop/email-logo.png" in signature, "signature must use the hosted logo")
check("localhost" not in signature and "127.0.0.1" not in signature, "signature must be public")

if failures:
    raise SystemExit("FAILED:\n  " + "\n  ".join(failures))
print(f"OK: {len(manifest)} files verified, {len(list(KIT.rglob('*.svg')))} SVGs, "
      f"archive {archive.stat().st_size // 1024} KiB")
