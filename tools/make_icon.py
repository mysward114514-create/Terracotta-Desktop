#!/usr/bin/env python3
"""Generate the application icon (PNG + multi-size ICO) programmatically.

Design: a terracotta "block face" — rounded square with a 3x3 pixel-tile grid,
one highlight tile, subtle gradient. No external dependencies.
"""
import os
import struct
import zlib

OUT_DIR = os.path.dirname(os.path.abspath(__file__))


def lerp(a, b, t):
    return a + (b - a) * t


def mix(c1, c2, t):
    return tuple(lerp(c1[i], c2[i], t) for i in range(3))


def rounded_rect_cov(x, y, x0, y0, x1, y1, r):
    """coverage (0..1) of pixel centre (x,y) for a rounded rect, antialiased"""
    cx = min(max(x, x0 + r), x1 - r)
    cy = min(max(y, y0 + r), y1 - r)
    d = ((x - cx) ** 2 + (y - cy) ** 2) ** 0.5
    return max(0.0, min(1.0, r - d + 0.5)) if r > 0 else (
        1.0 if x0 <= x <= x1 and y0 <= y <= y1 else 0.0)


def render(size):
    s = float(size)
    pixels = [[(0, 0, 0, 0)] * size for _ in range(size)]

    top = (0xF0, 0x8A, 0x5B)
    bottom = (0xB5, 0x4E, 0x2B)
    cream = (0xFF, 0xF3, 0xE6)

    m = s * 0.06           # outer margin
    rad = s * 0.22         # corner radius
    x0, y0, x1, y1 = m, m, s - m, s - m

    inner = s * 0.17
    gx0, gy0, gx1, gy1 = x0 + inner, y0 + inner, x1 - inner, y1 - inner
    gap = s * 0.035
    cell = ((gx1 - gx0) - gap * 2) / 3.0
    cell_r = cell * 0.24

    # deterministic per-tile shading
    shades = [0.10, -0.06, 0.02, -0.02, 0.14, -0.10, 0.06, -0.04, 0.0]
    highlight = (0, 0)

    for py in range(size):
        for px in range(size):
            x = px + 0.5
            y = py + 0.5
            cov = rounded_rect_cov(x, y, x0, y0, x1, y1, rad)
            if cov <= 0:
                continue
            t = (y - y0) / max(1.0, (y1 - y0))
            base = mix(top, bottom, t)
            # soft diagonal light
            base = mix(base, (255, 255, 255), 0.10 * max(0.0, 1.0 - (x - x0 + (y - y0)) / (s * 0.9)))
            col = base
            alpha = cov

            # tiles
            for i in range(3):
                for j in range(3):
                    cx0 = gx0 + i * (cell + gap)
                    cy0 = gy0 + j * (cell + gap)
                    c = rounded_rect_cov(x, y, cx0, cy0, cx0 + cell, cy0 + cell, cell_r)
                    if c <= 0:
                        continue
                    idx = j * 3 + i
                    if (i, j) == highlight:
                        tile = cream
                    else:
                        sh = shades[idx]
                        if sh >= 0:
                            tile = mix(base, (255, 255, 255), sh)
                        else:
                            tile = mix(base, (0, 0, 0), -sh)
                    col = mix(col, tile, c)
                    alpha = max(alpha, c * cov)

            # inner top highlight line
            edge = rounded_rect_cov(x, y, x0, y0, x1, y1, rad) - rounded_rect_cov(
                x, y, x0 + 1.2, y0 + 1.2, x1 - 1.2, y1 - 1.2, max(0.0, rad - 1.2))
            if edge > 0:
                col = mix(col, (255, 255, 255), 0.22 * edge)

            pixels[py][px] = (int(col[0]), int(col[1]), int(col[2]), int(255 * min(1.0, alpha)))

    return pixels


def png_encode(pixels):
    size = len(pixels)
    raw = bytearray()
    for row in pixels:
        raw.append(0)
        for (r, g, b, a) in row:
            raw += bytes((r, g, b, a))

    def chunk(tag, data):
        c = struct.pack(">I", len(data)) + tag + data
        return c + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) +
            chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b""))


def write_ico(path, sizes):
    entries = []
    data = b""
    for s in sizes:
        png = png_encode(render(s))
        entries.append((s, len(png), len(data)))
        data += png
    header = struct.pack("<HHH", 0, 1, len(entries))
    out = header
    for (s, length, offset) in entries:
        out += struct.pack("<BBBBHHII", s if s < 256 else 0, s if s < 256 else 0,
                           0, 0, 1, 32, length, offset + 6 + 16 * len(entries))
    with open(path, "wb") as f:
        f.write(out + data)


def main():
    assets = os.path.join(OUT_DIR, "..", "src", "TerracottaClient", "Assets")
    assets = os.path.abspath(assets)
    os.makedirs(assets, exist_ok=True)
    png = png_encode(render(256))
    with open(os.path.join(assets, "app.png"), "wb") as f:
        f.write(png)
    write_ico(os.path.join(assets, "app.ico"), [256, 128, 64, 48, 32, 16])
    print("icon written:", os.listdir(assets))


if __name__ == "__main__":
    main()
