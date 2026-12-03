"""Generate the tool icon set (Icons/*.png).

Tool icons share one grid so they read as a family:

    +--------------------------+  128 x 128 canvas, transparent
    |  PAD                     |  content box 20..108
    |    +----------------+    |  stroke 9 px (~3 px at 40 px)
    |    |  glyph         |    |  ink = slate, accent = laser orange
    |    +----------------+    |
    +--------------------------+

Drawn at 4x and downsampled for anti-aliasing.

Usage: python scripts/generate_icons.py
"""

import math
import os

from PIL import Image, ImageDraw

SIZE = 128
SCALE = 4
STROKE = 9
LO = 20
HI = 108
MID = (LO + HI) / 2
INK = (43, 47, 54, 255)
ACCENT = (232, 89, 12, 255)

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ICON_DIR = os.path.join(ROOT, "Icons")


class Pen:
    """Supersampled canvas with round-cap strokes."""

    def __init__(self):
        self.img = Image.new("RGBA", (SIZE * SCALE, SIZE * SCALE), (0, 0, 0, 0))
        self.d = ImageDraw.Draw(self.img)

    def _p(self, pts):
        return [(x * SCALE, y * SCALE) for x, y in pts]

    def dot(self, x, y, r, color=INK):
        s = SCALE
        self.d.ellipse([(x - r) * s, (y - r) * s, (x + r) * s, (y + r) * s], fill=color)

    def poly(self, pts, width=STROKE, color=INK, closed=False):
        # Round joins/caps: segment lines plus a disc at every vertex.
        if closed:
            pts = list(pts) + [pts[0]]
        self.d.line(self._p(pts), fill=color, width=width * SCALE)
        for x, y in pts:
            self.dot(x, y, width / 2, color)

    def fill(self, pts, color=INK):
        self.d.polygon(self._p(pts), fill=color)

    def ring(self, cx, cy, r, width=STROKE, color=INK):
        s = SCALE
        self.d.ellipse([(cx - r) * s, (cy - r) * s, (cx + r) * s, (cy + r) * s],
                       outline=color, width=width * s)

    def square(self, cx, cy, half, color=INK):
        self.fill([(cx - half, cy - half), (cx + half, cy - half),
                   (cx + half, cy + half), (cx - half, cy + half)], color)

    def save(self, name):
        out = self.img.resize((SIZE, SIZE), Image.LANCZOS)
        out.save(os.path.join(ICON_DIR, name))


def arc(cx, cy, r, a0, a1, steps=64):
    """Points on a circular arc, angles in degrees (0 = east, CCW positive, y down)."""
    pts = []
    for i in range(steps + 1):
        a = math.radians(a0 + (a1 - a0) * i / steps)
        pts.append((cx + r * math.cos(a), cy - r * math.sin(a)))
    return pts


def cubic(p0, p1, p2, p3, steps=64):
    pts = []
    for i in range(steps + 1):
        t = i / steps
        u = 1 - t
        x = u ** 3 * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t ** 3 * p3[0]
        y = u ** 3 * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t ** 3 * p3[1]
        pts.append((x, y))
    return pts


def select():
    # Classic pointer, filled ink.
    p = Pen()
    tip = (38, 22)
    pts = [tip, (38, 96), (56, 79), (69, 106), (82, 100), (69, 74), (94, 74)]
    p.fill(pts)
    p.poly(pts, width=4, closed=True)
    p.save("tool_select.png")


def line():
    # Diagonal segment with accent end handles.
    p = Pen()
    a, b = (LO + 6, HI - 6), (HI - 6, LO + 6)
    p.poly([a, b])
    p.square(*a, 8, ACCENT)
    p.square(*b, 8, ACCENT)
    p.save("tool_line.png")


def box():
    p = Pen()
    p.poly([(LO + 6, LO + 14), (HI - 6, LO + 14), (HI - 6, HI - 14), (LO + 6, HI - 14)], closed=True)
    p.save("tool_box.png")


def circle():
    p = Pen()
    p.ring(MID, MID, (HI - LO) / 2 - 4)
    p.save("tool_circle.png")


def bezier():
    # S-curve with tangent handles (thin, accent).
    p = Pen()
    p0, p1, p2, p3 = (LO, 92), (40, 22), (88, 106), (HI, 36)
    p.poly([p0, p1], width=3, color=ACCENT)
    p.poly([p3, p2], width=3, color=ACCENT)
    p.poly(cubic(p0, p1, p2, p3))
    p.dot(*p1, 7, ACCENT)
    p.dot(*p2, 7, ACCENT)
    p.square(*p0, 7)
    p.square(*p3, 7)
    p.save("tool_bezier.png")


def text():
    # Sans-serif "T" built from strokes.
    p = Pen()
    w = 14
    p.poly([(LO + 8, LO + 8), (HI - 8, LO + 8)], width=w)
    p.poly([(MID, LO + 8), (MID, HI - 4)], width=w)
    p.save("tool_text.png")


def rotate():
    # 290-degree CCW arc; arrowhead follows the arc tangent at its end.
    p = Pen()
    r = 36
    a_end = 70
    p.poly(arc(MID, MID, r, a_end - 290, a_end))

    a = math.radians(a_end)
    ex, ey = MID + r * math.cos(a), MID - r * math.sin(a)
    dx, dy = -math.sin(a), -math.cos(a)
    nx, ny = math.cos(a), -math.sin(a)
    tip = (ex + dx * 16, ey + dy * 16)
    left = (ex - dx * 4 + nx * 16, ey - dy * 4 + ny * 16)
    right = (ex - dx * 4 - nx * 16, ey - dy * 4 - ny * 16)
    p.fill([tip, left, right])
    p.save("tool_rotate.png")


def ruler():
    # Diagonal ruler body with ticks.
    p = Pen()
    ang = math.radians(-35)
    cx, cy, half_l, half_w = MID, MID, 50, 16
    ux, uy = math.cos(ang), math.sin(ang)
    vx, vy = -uy, ux

    def at(s, t):
        return (cx + ux * s + vx * t, cy + uy * s + vy * t)

    p.poly([at(-half_l, -half_w), at(half_l, -half_w), at(half_l, half_w), at(-half_l, half_w)], closed=True)
    for i, s in enumerate(range(-36, 40, 12)):
        depth = 12 if i % 2 == 0 else 5
        p.poly([at(s, -half_w), at(s, -half_w + depth)], width=4)
    p.save("tool_ruler.png")


def move_laser():
    # Crosshair target with laser-dot centre.
    p = Pen()
    r = 30
    p.ring(MID, MID, r)
    gap = 12
    p.poly([(MID, LO), (MID, MID - gap)])
    p.poly([(MID, MID + gap), (MID, HI)])
    p.poly([(LO, MID), (MID - gap, MID)])
    p.poly([(MID + gap, MID), (HI, MID)])
    p.dot(MID, MID, 8, ACCENT)
    p.save("tool_move.png")


def main():
    for f in (select, line, box, circle, bezier, text, rotate, ruler, move_laser):
        f()


if __name__ == "__main__":
    main()
