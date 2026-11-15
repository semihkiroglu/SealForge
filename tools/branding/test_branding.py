"""Asset integrity and consumer-identity checks; no application or database needed."""
import hashlib
import json
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET
import zipfile

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
KIT = ROOT / "branding"
ASSETS = KIT / "assets"
WEB = ROOT / "src/SealForge.Web/wwwroot"


class BrandingTests(unittest.TestCase):
    def test_manifest_covers_real_files(self):
        manifest = json.loads((KIT / "manifest.json").read_text())
        self.assertGreater(len(manifest), 30)
        self.assertEqual(set(manifest), {p.name for p in ASSETS.iterdir() if p.is_file()})
        for name, digest in manifest.items():
            with self.subTest(name=name):
                self.assertEqual(digest, hashlib.sha256((ASSETS / name).read_bytes()).hexdigest())

    def test_svg_has_only_outlined_artwork(self):
        for path in ASSETS.glob("*.svg"):
            with self.subTest(name=path.name):
                # Only parses our generated local SVG files, never uploads or network input.
                svg = ET.fromstring(path.read_text())
                self.assertEqual(svg.attrib["aria-label"], "SealForge")
                self.assertIsNotNone(svg.find(".//{http://www.w3.org/2000/svg}path"))
                self.assertFalse(any(x.tag.rsplit("}", 1)[-1] in ("script", "text", "image", "foreignObject") for x in svg.iter()))
                self.assertFalse(any(key.endswith("href") for node in svg.iter() for key in node.attrib))

    def test_exports_have_padding_and_transparency(self):
        for path in ASSETS.glob("logo-*.png"):
            with self.subTest(name=path.name), Image.open(path) as image:
                self.assertEqual(image.width, 1200)
                self.assertEqual(image.mode, "RGBA")
                box = image.getchannel("A").getbbox()
                assert box is not None, f"blank export: {path.name}"
                self.assertGreater(box[0], 0)
                self.assertGreater(box[1], 0)
                self.assertLess(box[2], image.width)
                self.assertLess(box[3], image.height)

    def test_symbol_cutout_is_transparent(self):
        with Image.open(ASSETS / "symbol-on-light.png") as image:
            alpha = image.getchannel("A")
            self.assertEqual(alpha.getpixel((round(28.7 * 16), round(37 * 16))), 0)
            self.assertEqual(alpha.getpixel((32 * 16, 12 * 16)), 255)

    def test_icons_social_and_email(self):
        for size in (16, 32, 48, 64, 128, 180, 192, 256, 512):
            with self.subTest(size=size), Image.open(ASSETS / f"icon-{size}.png") as image:
                self.assertEqual(image.size, (size, size))
                self.assertIsNotNone(image.getbbox())
        with Image.open(ASSETS / "app-icon-maskable.png") as image:
            self.assertEqual(image.convert("RGBA").getchannel("A").getextrema(), (255, 255))
        with Image.open(ASSETS / "social-card.png") as image:
            self.assertEqual(image.size, (1200, 630))
        with Image.open(ASSETS / "email-logo.png") as image:
            self.assertEqual(image.size, (648, 176))
        email = (ASSETS / "email-signature.html").read_text()
        self.assertIn('https://semihkiroglu.github.io/sealforge-site/assets/brand/email-logo.png', email)
        self.assertNotIn('<svg', email)
        self.assertNotIn('<script', email)
        self.assertIn('alt="SealForge"', email)

    def test_application_consumes_exact_exports(self):
        for name in ("logo-on-light.svg", "logo-on-dark.svg", "symbol-on-light.svg", "symbol-on-dark.svg", "icon-192.png", "icon-512.png"):
            self.assertEqual((WEB / "brand" / name).read_bytes(), (ASSETS / name).read_bytes())
        self.assertEqual((WEB / "favicon.svg").read_bytes(), (ASSETS / "app-icon.svg").read_bytes())

    def test_archive_contains_assets_and_guide(self):
        with zipfile.ZipFile(KIT / "sealforge-brand-kit.zip") as archive:
            self.assertIsNone(archive.testzip())
            self.assertIn('README.md', archive.namelist())
            for path in ASSETS.iterdir():
                self.assertEqual(archive.read(f'assets/{path.name}'), path.read_bytes())


if __name__ == "__main__":
    unittest.main(verbosity=2)
