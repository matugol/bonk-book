"""Draws thunderstore/icon.png (256x256): a redraw of the game's scoreboard knockout symbol
(ICN_Scoreboard_KO: red boxing glove over an orange burst), which the game only ships at 36x35.

The "Bonk Book" title uses the game's UI font, Chiron GoRound TC Black (SIL Open Font License; free from
Google Fonts, or found in the game's files). Pass the .ttf path as the first argument:

    python thunderstore/make_icon.py path/to/ChironGoRoundTC-Black.ttf   (needs Pillow)

Drawn at 4x and downsampled for smooth edges.
"""
import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

SIZE = 256
SS = 4  # supersampling
W = SIZE * SS

# Colours sampled from the game's sprite.
RED = (238, 62, 83, 255)
RED_DARK = (195, 52, 66, 255)
RED_LIGHT = (247, 104, 118, 255)
ORANGE = (255, 170, 98, 255)
ORANGE_DARK = (240, 140, 72, 255)
GREEN = (81, 108, 83, 255)
GREEN_DARK = (62, 84, 64, 255)
INK = (73, 65, 48, 255)
CREAM = (250, 240, 218, 255)
CREAM_EDGE = (226, 208, 172, 255)


def s(v: float) -> float:
    return v * SS


def rot(points, cx, cy, deg):
    a = math.radians(deg)
    ca, sa = math.cos(a), math.sin(a)
    return [(cx + (x - cx) * ca - (y - cy) * sa, cy + (x - cx) * sa + (y - cy) * ca) for x, y in points]


def ellipse_pts(cx, cy, rx, ry, deg=0.0, n=180, a0=0.0, a1=360.0):
    pts = []
    for i in range(n + 1):
        t = math.radians(a0 + (a1 - a0) * i / n)
        pts.append((cx + rx * math.cos(t), cy + ry * math.sin(t)))
    return rot(pts, cx, cy, deg)


def burst(cx, cy, radii, inner, spikes, start_deg):
    pts = []
    for i in range(spikes * 2):
        ang = math.radians(start_deg + i * 180.0 / spikes)
        r = radii[(i // 2) % len(radii)] if i % 2 == 0 else inner
        pts.append((cx + r * math.cos(ang), cy + r * math.sin(ang)))
    return pts


def scaled(pts, k=1.0, ox=0.0, oy=0.0):
    """To supersampled pixels; k/ox/oy scale about the tile centre and shift (used for the glove)."""
    return [(s(128 + (x - 128) * k + ox), s(128 + (y - 128) * k + oy)) for x, y in pts]


GK, GOX, GOY = 0.82, 6, 6  # glove scale and offset


def g(pts):
    return scaled(pts, GK, GOX, GOY)


def draw_symbol() -> Image.Image:
    """The glove and burst on a transparent W x W layer (a 0..256 frame, supersampled)."""
    img = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # Burst behind the glove, up and right.
    bx, by = 150, 112
    radii = [86, 72, 82, 68, 90, 74, 80, 70, 86, 72, 78]
    d.polygon(scaled(burst(bx, by, radii, 58, 11, -80)), fill=ORANGE_DARK)
    d.polygon(scaled(burst(bx, by, [r - 10 for r in radii], 50, 11, -80)), fill=ORANGE)

    # Glove, pointing up-right at the burst.
    ang = -38.0
    gx, gy = 118, 138

    # Cuff (wrist) behind the fist, down-left.
    cuff = [(gx - 102, gy - 30), (gx - 52, gy - 34), (gx - 48, gy + 34), (gx - 98, gy + 40)]
    cuff_shadow = [(x, y + 8) for x, y in cuff]
    d.polygon(g(rot(cuff_shadow, gx, gy, ang)), fill=INK)
    d.polygon(g(rot(cuff, gx, gy, ang)), fill=GREEN)
    band = [(gx - 102, gy - 30), (gx - 88, gy - 31), (gx - 84, gy + 38), (gx - 98, gy + 40)]
    d.polygon(g(rot(band, gx, gy, ang)), fill=GREEN_DARK)

    # Fist: big rounded body + thumb lobe on top, like the game's two-lobed glove.
    body = ellipse_pts(gx + 4, gy + 6, 74, 52, ang)
    thumb = ellipse_pts(gx - 28, gy - 30, 40, 34, ang - 10)
    # shadow side (lower right) drawn first, slightly offset
    d.polygon(g([(x + 3, y + 7) for x, y in body]), fill=RED_DARK)
    d.polygon(g(body), fill=RED)
    d.polygon(g([(x + 2, y + 5) for x, y in thumb]), fill=RED_DARK)
    d.polygon(g(thumb), fill=RED)

    # Crease between thumb and knuckles.
    crease = ellipse_pts(gx - 8, gy - 10, 34, 30, ang - 10, n=60, a0=200, a1=300)
    d.line(g(crease), fill=RED_DARK, width=int(s(7)), joint="curve")

    # Highlight on the knuckles.
    hl = ellipse_pts(gx + 30, gy - 22, 30, 12, ang + 8, n=60, a0=190, a1=320)
    d.line(g(hl), fill=RED_LIGHT, width=int(s(8)), joint="curve")

    return img


TITLE = "Bonk Book"
SYMBOL_BOX = (34, 14, 188)  # x, y, size of the symbol on the tile (256 frame)
TITLE_Y = 214  # vertical centre of the title
TITLE_WIDTH = 204  # title is sized to this width


def main() -> None:
    if len(sys.argv) < 2:
        sys.exit("usage: python thunderstore/make_icon.py path/to/ChironGoRoundTC-Black.ttf")
    font_path = sys.argv[1]

    img = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # Background: rounded cream tile with a darker rim (the scoreboard panel's colours).
    m = 6
    d.rounded_rectangle((s(m), s(m), s(SIZE - m), s(SIZE - m)), radius=s(44), fill=CREAM_EDGE)
    d.rounded_rectangle((s(m + 7), s(m + 7), s(SIZE - m - 7), s(SIZE - m - 7)), radius=s(38), fill=CREAM)

    # Symbol, shrunk into the upper part of the tile.
    x, y, size = SYMBOL_BOX
    sym = draw_symbol().resize((int(s(size)), int(s(size))), Image.LANCZOS)
    img.alpha_composite(sym, (int(s(x)), int(s(y))))

    # Title: game font, red with a dark ink outline, sized to TITLE_WIDTH and centred.
    stroke = 3.5
    pt = 40.0
    font = ImageFont.truetype(font_path, int(s(pt)))
    l, t, r, b = d.textbbox((0, 0), TITLE, font=font, stroke_width=int(s(stroke)))
    pt *= TITLE_WIDTH * SS / (r - l)
    font = ImageFont.truetype(font_path, int(s(pt)))
    l, t, r, b = d.textbbox((0, 0), TITLE, font=font, stroke_width=int(s(stroke)))
    tx = (W - (r - l)) / 2 - l
    ty = s(TITLE_Y) - (t + b) / 2
    d.text((tx, ty + s(3)), TITLE, font=font, fill=INK, stroke_width=int(s(stroke)), stroke_fill=INK)  # drop shadow
    d.text((tx, ty), TITLE, font=font, fill=RED, stroke_width=int(s(stroke)), stroke_fill=INK)

    out = img.resize((SIZE, SIZE), Image.LANCZOS)
    path = Path(__file__).with_name("icon.png")
    out.save(path)
    print(f"wrote {path} {out.size}")


if __name__ == "__main__":
    main()
