"""
Draws the four games' icons and writes, for each game, <Game>/Icon/icon.ico (the .exe's icon, 16 to 256 pixels)
and icon-NN.rgba files (raw RGBA, NN pixels square) that the game embeds and gives its window at run time.

    python Shared/Icons/make_icons.py            # writes the icons
    python Shared/Icons/make_icons.py --preview  # also writes Shared/Icons/preview.png

Needs Pillow. Each icon is drawn at four times its size and scaled down, and small sizes thicken their lines.
"""
import math, os, sys
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
WINDOW_SIZES = [16, 32, 48, 64]
SS = 4

def hexc(v, a=255): return ((v >> 16) & 255, (v >> 8) & 255, v & 255, a)

BG, EDGE = hexc(0x0E1016), hexc(0x2B3242)
ON, ON_DIM = hexc(0x4ADE80), hexc(0x4ADE80, 70)
ACCENT = hexc(0x7AA2F7)

def tile(d, s):
    """The shared backdrop: a dark rounded square with a thin edge."""
    m = s * 0.03
    d.rounded_rectangle([m, m, s - m, s - m], radius=s * 0.2, fill=BG, outline=EDGE, width=max(1, round(s * 0.02)))

def line(d, pts, w, col):
    d.line(pts, fill=col, width=round(w), joint="curve")
    for x, y in (pts[0], pts[-1]):
        d.ellipse([x - w / 2, y - w / 2, x + w / 2, y + w / 2], fill=col)

def dot(d, x, y, r, col): d.ellipse([x - r, y - r, x + r, y + r], fill=col)

def gate(d, s, small):
    """GATE: a square gate on a board of cells, a lit wire turning through it to the output."""
    if not small:
        c = s / 8
        for i in range(1, 7):
            for j in range(1, 7):
                d.rounded_rectangle([i * c + c * 0.12, j * c + c * 0.12, (i + 1) * c - c * 0.12, (j + 1) * c - c * 0.12],
                                    radius=c * 0.15, fill=hexc(0x141821))
    g0, g1 = s * 0.2, s * 0.66
    gs = g1 - g0
    d.rounded_rectangle([g0, g0 + s * 0.06, g1, g1 + s * 0.06], radius=gs * 0.17, fill=hexc(0x252C3B),
                        outline=hexc(0x3A4459 if not small else 0x56627D), width=max(1, round(s * (0.035 if small else 0.025))))
    oy = g0 + s * 0.06 + gs / 2
    w = s * (0.1 if small else 0.065)
    if not small:
        for px, py in [(0, 0.3), (0, 0.7), (0.7, 0), (0.3, 1), (0.7, 1)]:
            dot(d, g0 + px * gs, g0 + s * 0.06 + py * gs, s * 0.035, hexc(0x3D475C))
    line(d, [(g0 + gs * 0.3, g0 + s * 0.06 - s * 0.02), (g0 + gs * 0.3, oy), (s * 0.88, oy)], w, ON)
    dot(d, g1, oy, w * (0.95 if small else 0.9), ON)
    dot(d, g0 + gs * 0.3, g0 + s * 0.04, w * 0.9, ON)

def hexpts(cx, cy, r):
    return [(cx + r * math.cos(math.radians(60 * k)), cy + r * math.sin(math.radians(60 * k))) for k in range(6)]

def gates(d, s, small):
    """GATES: a hex gate on a hex board, with a lit wire running in and out of it."""
    cx, cy = s / 2, s / 2
    if not small:
        hr = s * 0.13
        for col in range(-3, 4):
            for row in range(-3, 4):
                x = cx + col * 1.5 * hr
                y = cy + (row + (0.5 if col % 2 else 0)) * math.sqrt(3) * hr
                if 0.12 * s < x < 0.88 * s and 0.12 * s < y < 0.88 * s:
                    d.polygon(hexpts(x, y, hr * 0.9), fill=hexc(0x161B25))
    r = s * (0.3 if small else 0.26)
    w = s * (0.1 if small else 0.065)
    # the wire comes in from the lower left, through the gate, and out to the right
    line(d, [(s * 0.14, s * 0.74), (cx - r * 0.5, cy + r * 0.87 * 0.55)], w, ON)
    line(d, [(cx + r * 0.95, cy), (s * 0.88, cy)], w, ON)
    d.polygon(hexpts(cx, cy, r), fill=hexc(0x2A3245), outline=hexc(0x56627D))
    d.line(hexpts(cx, cy, r) + [hexpts(cx, cy, r)[0]], fill=hexc(0x56627D), width=max(1, round(s * (0.035 if small else 0.022))))
    # the selector inside: a lit stroke from the input side to the output pin
    line(d, [(cx - r * 0.45, cy + r * 0.45), (cx + r * 0.62, cy)], w * 0.85, ON)
    dot(d, cx + r * 0.95, cy, w * 0.75, ON)
    if not small:
        dot(d, cx - r * 0.45, cy - r * 0.45, s * 0.03, hexc(0x4A5570))

def nand(d, s, small):
    """NAND: a hex gate with pins on every other side, painted hexes on them instead of wires."""
    R = s * (0.2 if small else 0.15)
    D = math.sqrt(3) * R                      # from one hex's middle to its neighbour's
    cx, cy = s * 0.47, s * 0.5
    def nb(x, y, deg, k=1): return (x + k * D * math.cos(math.radians(deg)), y + k * D * math.sin(math.radians(deg)))
    off, on, edge = hexc(0x37415A), hexc(0x2E8B57), hexc(0x56627D)
    if not small:
        for q in range(-3, 4):
            for r in range(-3, 4):
                x = cx + 1.5 * R * q
                y = cy + D * (r + q / 2)
                if 0.08 * s < x < 0.92 * s and 0.08 * s < y < 0.92 * s:
                    d.polygon(hexpts(x, y, R * 0.92), fill=hexc(0x161B25))
    # paint: A on (N), B off (SW), so Q is on (SE), and its paint runs on
    a, b, q = nb(cx, cy, -90), nb(cx, cy, 150), nb(cx, cy, 30)
    paint = [(a, on), (b, off), (q, on)] + ([] if small else [(nb(*a, -30), on), (nb(*q, 30), on), (nb(*b, 90), off)])
    for (x, y), col in paint:
        d.polygon(hexpts(x, y, R * 1.004), fill=col)
    gp = hexpts(cx, cy, R * 0.97)
    d.polygon(gp, fill=hexc(0x2A3245))
    d.line(gp + [gp[0]], fill=edge, width=max(1, round(s * (0.03 if small else 0.02))))
    w = s * (0.075 if small else 0.045)
    for deg, lit in ((-90, True), (150, False), (30, True)):
        px, py = cx + R * 0.87 * math.cos(math.radians(deg)), cy + R * 0.87 * math.sin(math.radians(deg))
        line(d, [(cx, cy), (px, py)], w, ON if lit else hexc(0x56627D))
        dot(d, px, py, w * 0.95, ON if lit else hexc(0x56627D))
    dot(d, cx, cy, w * 0.9, ON)

def shade(c, k): return (min(255, round(c[0] * k)), min(255, round(c[1] * k)), min(255, round(c[2] * k)), c[3])

def notcube(d, s, small):
    """NOT: a NOT cube seen from above a corner, a lit wire going in and a dim one coming out, its arrow on top."""
    cx, cy, e = s * 0.5, s * 0.53, s * (0.26 if small else 0.245)
    # isometric corners: top face, then left and right faces
    t = (cx, cy - e)
    l, r, b = (cx - e * 0.87, cy - e * 0.5), (cx + e * 0.87, cy - e * 0.5), (cx, cy)
    ld, rd, bd = (l[0], l[1] + e), (r[0], r[1] + e), (b[0], b[1] + e)
    w = s * (0.1 if small else 0.06)
    lit, off = hexc(0xFFC857), hexc(0x8C9CC8)
    # wires: into the left face, out of the right face
    line(d, [(s * 0.1, cy + e * 0.75), ((l[0] + b[0]) / 2, (ld[1] + b[1]) / 2 + e * 0.02)], w, lit)
    line(d, [((r[0] + b[0]) / 2, (rd[1] + b[1]) / 2 + e * 0.02), (s * 0.9, cy + e * 0.75)], w, off)
    body = hexc(0x9A3B52)
    d.polygon([t, r, b, l], fill=shade(body, 1.45))
    d.polygon([l, b, bd, ld], fill=shade(body, 1.0))
    d.polygon([b, r, rd, bd], fill=shade(body, 0.7))
    edge = hexc(0x1A0F14)
    ew = max(1, round(s * (0.02 if small else 0.012)))
    for p, q in [(t, r), (r, b), (b, l), (l, t), (b, bd), (l, ld), (r, rd), (ld, bd), (bd, rd)]:
        d.line([p, q], fill=edge, width=ew)
    # the arrow on top, from the input side to the output side
    a0 = ((l[0] + t[0]) / 2 * 0.55 + b[0] * 0.45, (l[1] + t[1]) / 2 * 0.55 + b[1] * 0.45)
    a1 = ((r[0] + b[0]) / 2 * 0.55 + t[0] * 0.45, (r[1] + b[1]) / 2 * 0.55 + t[1] * 0.45)
    aw = s * (0.07 if small else 0.045)
    d.line([a0, a1], fill=hexc(0xF3E9EC), width=round(aw))
    ux, uy = a1[0] - a0[0], a1[1] - a0[1]
    n = math.hypot(ux, uy); ux, uy = ux / n, uy / n
    hl = s * (0.11 if small else 0.08)
    tip = (a1[0] + ux * hl * 0.6, a1[1] + uy * hl * 0.6)
    d.polygon([tip, (a1[0] - ux * hl * 0.4 - uy * hl * 0.7, a1[1] - uy * hl * 0.4 + ux * hl * 0.7 * 0.6),
               (a1[0] - ux * hl * 0.4 + uy * hl * 0.7, a1[1] - uy * hl * 0.4 - ux * hl * 0.7 * 0.6)], fill=hexc(0xF3E9EC))

GAMES = {"Gate": gate, "Gates": gates, "Nand": nand, "Not": notcube}

# how much bigger the picture is drawn than its tile at each size, so small icons keep their detail readable
ZOOM = {16: 1.4, 20: 1.35, 24: 1.3, 32: 1.15, 40: 1.08}

def render(fn, size):
    big = size * SS
    im = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    tile(ImageDraw.Draw(im), big)
    # the picture, drawn larger and cut to the tile's inside
    z = ZOOM.get(size, 1.0)
    zb = round(big * z)
    art = Image.new("RGBA", (zb, zb), (0, 0, 0, 0))
    fn(ImageDraw.Draw(art), zb, size <= 32)
    off = (zb - big) // 2
    art = art.crop((off, off, off + big, off + big))
    mask = Image.new("L", (big, big), 0)
    m = big * 0.03 + max(1, round(big * 0.02))
    ImageDraw.Draw(mask).rounded_rectangle([m, m, big - m, big - m], radius=big * 0.2 - m * 0.5, fill=255)
    im.paste(art, (0, 0), Image.composite(art, Image.new("RGBA", (big, big)), mask).getchannel("A"))
    return im.resize((size, size), Image.LANCZOS)

def main():
    previews = []
    for game, fn in GAMES.items():
        out = os.path.join(ROOT, game, "Icon")
        os.makedirs(out, exist_ok=True)
        imgs = {n: render(fn, n) for n in SIZES}
        imgs[256].save(os.path.join(out, "icon.ico"), format="ICO", sizes=[(n, n) for n in SIZES],
                       append_images=[imgs[n] for n in SIZES if n != 256])
        for n in WINDOW_SIZES:
            with open(os.path.join(out, f"icon-{n}.rgba"), "wb") as f:
                f.write(imgs[n].tobytes())
        previews.append(imgs)
        print(f"wrote {game}/Icon")
    if "--preview" in sys.argv:
        show = [256, 64, 48, 32, 16]
        w = sum(show) + 20 * len(show) + 20
        sheet = Image.new("RGBA", (w * 2, (256 + 40) * len(previews)), (255, 255, 255, 255))
        for gi, imgs in enumerate(previews):
            for half, bg in enumerate([(240, 240, 240, 255), (32, 32, 32, 255)]):
                x = half * w + 20
                sheet.paste(bg, (half * w, gi * 296, (half + 1) * w, (gi + 1) * 296))
                for n in show:
                    sheet.alpha_composite(imgs[n], (x, gi * 296 + 20 + (256 - n) // 2))
                    x += n + 20
        sheet.save(os.path.join(ROOT, "Shared", "Icons", "preview.png"))

if __name__ == "__main__":
    main()
