"""Draws Leve's icon and installer pictures. Run again only when the mark changes: python3 build/make-art.py  (needs Pillow)"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src/Leve.App/Assets"
GOLD, LIGHT, INK, EDGE, GREY = "#C8B48A", "#E6D6B3", "#09090B", "#EAE2D2", "#9A958A"
SS = 4


def mark(draw, cx, cy, s):
    """Two chevrons pressing a bar thin. s is the mark's height."""
    w = s * 0.13

    def line(points, colour):
        draw.line(points, fill=colour, width=round(w), joint="curve")
        for x, y in points:
            draw.ellipse([x - w / 2, y - w / 2, x + w / 2, y + w / 2], fill=colour)

    for way in (-1, 1):
        line([(cx - s * .27, cy + way * s * .43), (cx, cy + way * s * .22), (cx + s * .27, cy + way * s * .43)], GOLD)
    line([(cx - s * .40, cy), (cx + s * .40, cy)], LIGHT)


def icon(size):
    n = size * SS
    img = Image.new("RGBA", (n, n))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([0, 0, n - 1, n - 1], n * .22, fill=EDGE)
    e = n * .016
    d.rounded_rectangle([e, e, n - 1 - e, n - 1 - e], n * .205, fill=INK)
    mark(d, n / 2, n / 2, n * .62)
    return img.resize((size, size), Image.LANCZOS)


def small(size):
    n = size * SS
    img = Image.new("RGB", (n, n), INK)
    mark(ImageDraw.Draw(img), n / 2, n / 2, n * .62)
    return img.resize((size, size), Image.LANCZOS)


def wizard(w, h):
    img = Image.new("RGB", (w * SS, h * SS), INK)
    d = ImageDraw.Draw(img)
    u = w * SS / 410
    mark(d, 205 * u, 278 * u, 132 * u)
    for text, font, size, y, colour in [("Leve", "CormorantGaramond-500", 130, 470, LIGHT), ("by Noctera", "Inter-300", 30, 571, GREY)]:
        d.text((205 * u, y * u), text, font=ImageFont.truetype(str(ASSETS / f"Fonts/{font}.ttf"), round(size * u)), fill=colour, anchor="mm")
    return img.resize((w, h), Image.LANCZOS)


big = icon(512)
big.save(ASSETS / "Leve.png")
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
images = [icon(s) for s in sizes]
images[-1].save(ASSETS / "Leve.ico", sizes=[(s, s) for s in sizes], append_images=images[:-1])
out = ROOT / "build/installer"
for s in (55, 138):
    small(s).save(out / f"small-{s}.bmp")
for w, h in ((164, 314), (410, 797)):
    wizard(w, h).save(out / f"wizard-{w}.bmp")
