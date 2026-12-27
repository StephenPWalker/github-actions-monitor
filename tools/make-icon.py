#!/usr/bin/env python3
"""Regenerates src/RunnerWatch.App/Assets/icon.png and icon.ico (pure Python, no dependencies).

The mark is a white up-right arrow (the app's "open on GitHub" symbol) on a green rounded square.
Run from the repository root:  python3 tools/make-icon.py
"""
import math, struct, zlib, pathlib

SIZES = [16, 32, 48, 64, 128, 256]
TOP, BOTTOM = (63, 143, 99), (38, 98, 68)        # gradient behind the arrow
OUT = pathlib.Path(__file__).resolve().parent.parent / "src/RunnerWatch.App/Assets"


def seg_dist(px, py, ax, ay, bx, by):
    dx, dy = bx - ax, by - ay
    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy)))
    return math.hypot(px - (ax + t * dx), py - (ay + t * dy))


def in_triangle(px, py, a, b, c):
    def s(p, q, r): return (p[0] - r[0]) * (q[1] - r[1]) - (q[0] - r[0]) * (p[1] - r[1])
    d1, d2, d3 = s((px, py), a, b), s((px, py), b, c), s((px, py), c, a)
    return not ((d1 < 0 or d2 < 0 or d3 < 0) and (d1 > 0 or d2 > 0 or d3 > 0))


def in_rounded_square(px, py, r=0.22):
    x, y = abs(px - 0.5), abs(py - 0.5)
    half = 0.5 - r
    return (x <= 0.5 and y <= half) or (y <= 0.5 and x <= half) or math.hypot(x - half, y - half) <= r


def is_arrow(px, py):
    if seg_dist(px, py, 0.31, 0.69, 0.66, 0.34) <= 0.06: return True
    return in_triangle(px, py, (0.43, 0.25), (0.75, 0.25), (0.75, 0.57))


def render(size):
    ss = 4 if size <= 64 else 3
    rows = []
    for y in range(size):
        row = bytearray([0])
        for x in range(size):
            cov = arrow = 0
            for sy in range(ss):
                for sx in range(ss):
                    px, py = (x + (sx + .5) / ss) / size, (y + (sy + .5) / ss) / size
                    if in_rounded_square(px, py):
                        cov += 1
                        if is_arrow(px, py): arrow += 1
            n = ss * ss
            t = (y + .5) / size
            base = [TOP[i] + (BOTTOM[i] - TOP[i]) * t for i in range(3)]
            mix = arrow / cov if cov else 0
            rgb = [round(base[i] * (1 - mix) + 255 * mix) for i in range(3)]
            row += bytes([*rgb, round(255 * cov / n)])
        rows.append(bytes(row))
    return rows


def png(size):
    raw = b"".join(render(size))
    def chunk(tag, data): return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def ico(images):
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries, blobs = b"", b""
    for size, data in images:
        entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset + len(blobs))
        blobs += data
    return header + entries + blobs


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    pngs = {s: png(s) for s in SIZES}
    (OUT / "icon.png").write_bytes(pngs[256])
    (OUT / "icon.ico").write_bytes(ico([(s, pngs[s]) for s in SIZES]))
    print("wrote", OUT / "icon.png", len(pngs[256]), "bytes and", OUT / "icon.ico")
