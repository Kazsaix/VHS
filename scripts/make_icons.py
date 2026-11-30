#!/usr/bin/env python3
"""Generate the extension's PNG icons (standard library only).

A rounded blue square with a white play triangle and four "maximize" corner marks.
Run:  python3 scripts/make_icons.py   (writes static/icons/icon{16,32,48,128}.png)
"""
import os
import struct
import zlib

SIZES = [16, 32, 48, 128]
SS = 4  # supersampling per axis for anti-aliasing
BG = (37, 99, 235)
FG = (255, 255, 255)


def inside_rounded_rect(x, y, x0, y0, x1, y1, r):
    if x < x0 or x > x1 or y < y0 or y > y1:
        return False
    cx = min(max(x, x0 + r), x1 - r)
    cy = min(max(y, y0 + r), y1 - r)
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r


def inside_triangle(x, y):
    # Play triangle pointing right, centred (coordinates in 0..1 space).
    ax, ay, bx, by, cx, cy = 0.40, 0.32, 0.40, 0.68, 0.69, 0.50

    def sign(px, py, qx, qy, rx, ry):
        return (px - rx) * (qy - ry) - (qx - rx) * (py - ry)

    d1 = sign(x, y, ax, ay, bx, by)
    d2 = sign(x, y, bx, by, cx, cy)
    d3 = sign(x, y, cx, cy, ax, ay)
    neg = d1 < 0 or d2 < 0 or d3 < 0
    pos = d1 > 0 or d2 > 0 or d3 > 0
    return not (neg and pos)


def inside_corners(x, y):
    # Four L-shaped corner marks.
    t, lo, hi, arm = 0.07, 0.17, 0.83, 0.20
    for (cx, dx) in ((lo, 1), (hi, -1)):
        for (cy, dy) in ((lo, 1), (hi, -1)):
            # horizontal arm
            hx0, hx1 = sorted((cx, cx + dx * arm))
            if hx0 <= x <= hx1 and min(cy, cy + dy * t) <= y <= max(cy, cy + dy * t):
                return True
            # vertical arm
            vy0, vy1 = sorted((cy, cy + dy * arm))
            if vy0 <= y <= vy1 and min(cx, cx + dx * t) <= x <= max(cx, cx + dx * t):
                return True
    return False


def render(size):
    rows = []
    for py in range(size):
        row = bytearray([0])  # PNG filter type 0
        for px in range(size):
            bg = fg = 0
            for sy in range(SS):
                for sx in range(SS):
                    x = (px + (sx + 0.5) / SS) / size
                    y = (py + (sy + 0.5) / SS) / size
                    if inside_rounded_rect(x, y, 0.02, 0.02, 0.98, 0.98, 0.2):
                        if inside_triangle(x, y) or (size >= 32 and inside_corners(x, y)):
                            fg += 1
                        else:
                            bg += 1
            n = SS * SS
            alpha = (bg + fg) / n
            if alpha == 0:
                row += bytes(4)
                continue
            mix = fg / (bg + fg)
            rgb = [round(BG[i] * (1 - mix) + FG[i] * mix) for i in range(3)]
            row += bytes(rgb + [round(alpha * 255)])
        rows.append(bytes(row))
    return b"".join(rows)


def png(size, raw):
    def chunk(kind, data):
        c = struct.pack(">I", len(data)) + kind + data
        return c + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def main():
    out = os.path.join(os.path.dirname(__file__), "..", "static", "icons")
    os.makedirs(out, exist_ok=True)
    for s in SIZES:
        with open(os.path.join(out, f"icon{s}.png"), "wb") as f:
            f.write(png(s, render(s)))
    print("icons written to", os.path.normpath(out))


if __name__ == "__main__":
    main()
