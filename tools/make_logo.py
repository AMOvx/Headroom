"""Renders the Headroom logo (an ear drawn only with wave lines, on black) to SVG, PNG and ICO.

No image libraries needed: cubic Beziers are sampled, strokes are rasterised with an
anti-aliased distance field (numpy), PNG/ICO are written by hand. Run: python tools/make_logo.py
"""
import struct
import zlib
from pathlib import Path

import numpy as np

OUT = Path(__file__).resolve().parent.parent / "assets"
FOCUS = (300.0, 262.0)                    # ear canal - every wave scales around it
SCALES = [1.0, 0.75, 0.51, 0.28]
SHIFT = (-70.0, -6.0)                     # centres the ear on the tile
WIDTH = 13.0
# Outer helix, open toward the face (left) like a mirrored 'C', curling into the lobe. 512x512 space.
EAR = [((214, 168), (236, 92), (362, 66), (404, 150)),
       ((404, 150), (440, 222), (404, 282), (364, 322)),
       ((364, 322), (334, 352), (340, 404), (304, 434)),
       ((304, 434), (272, 460), (230, 446), (226, 412))]
EAR_D = "M214 168 C236 92 362 66 404 150 C440 222 404 282 364 322 C334 352 340 404 304 434 C272 460 230 446 226 412"


def svg(size=512):
    copies = "".join(
        f'<path d="{EAR_D}" transform="translate({FOCUS[0]} {FOCUS[1]}) scale({s}) translate({-FOCUS[0]} {-FOCUS[1]})" '
        f'stroke-width="{WIDTH / s:.1f}" opacity="{1 - i * 0.2:.2f}"/>'
        for i, s in enumerate(SCALES))
    return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" width="{size}" height="{size}">'
            f'<rect width="512" height="512" rx="112" fill="#000"/>'
            f'<rect x="3" y="3" width="506" height="506" rx="109" fill="none" stroke="#1d2127" stroke-width="6"/>'
            f'<g fill="none" stroke="#fff" stroke-linecap="round" transform="translate({SHIFT[0]} {SHIFT[1]})">{copies}'
            f'<circle cx="{FOCUS[0]}" cy="{FOCUS[1]}" r="10" fill="#fff" stroke="none"/></g></svg>')


def bez(p0, p1, p2, p3, n=40):
    t = np.linspace(0, 1, n)[:, None]
    p0, p1, p2, p3 = map(np.array, (p0, p1, p2, p3))
    return (1 - t) ** 3 * p0 + 3 * (1 - t) ** 2 * t * p1 + 3 * (1 - t) * t ** 2 * p2 + t ** 3 * p3


def raster(size):
    k = size / 512
    yy, xx = np.mgrid[0:size, 0:size] + 0.5
    img = np.zeros((size, size, 4))
    # rounded black tile
    r = 112 * k
    cx = np.clip(xx, r, size - r)
    cy = np.clip(yy, r, size - r)
    d = np.hypot(xx - cx, yy - cy)
    tile = np.clip(r - d + 0.5, 0, 1)
    img[..., 3] = tile
    border = np.clip(1.2 * max(k * 6, 1) / 2 - np.abs(d - (r - 3 * k)) + .5, 0, 1) * tile
    img[..., :3] += border[..., None] * (29 / 255)
    scales = SCALES if size > 40 else SCALES[:3]
    pts = np.array([xx.ravel(), yy.ravel()]).T
    for i, s in enumerate(scales):
        poly = np.vstack([bez(*seg) for seg in EAR])
        poly = (poly - FOCUS) * s + FOCUS + SHIFT
        poly *= k
        w = max(WIDTH * k * (1.25 if size <= 48 else 1), 1.4 if size <= 32 else 1.0)
        a, b = poly[:-1], poly[1:]
        best = np.full(len(pts), 1e9)
        for j in range(0, len(a), 32):
            aa, bb = a[j:j + 32], b[j:j + 32]
            ab = bb - aa
            ap = pts[:, None, :] - aa[None]
            t = np.clip((ap * ab[None]).sum(-1) / ((ab * ab).sum(-1)[None] + 1e-9), 0, 1)
            dd = np.linalg.norm(ap - t[..., None] * ab[None], axis=-1).min(1)
            best = np.minimum(best, dd)
        alpha = np.clip(w / 2 - best + 0.5, 0, 1).reshape(size, size) * (1 - i * 0.2) * tile
        img[..., :3] = img[..., :3] * (1 - alpha[..., None]) + alpha[..., None]
    dot = np.clip(10 * k - np.hypot(xx - (FOCUS[0] + SHIFT[0]) * k, yy - (FOCUS[1] + SHIFT[1]) * k) + .5, 0, 1) * tile
    img[..., :3] = np.maximum(img[..., :3], dot[..., None])
    return (np.clip(img, 0, 1) * 255).astype(np.uint8)


def png(rgba):
    h, w, _ = rgba.shape
    raw = b"".join(b"\x00" + rgba[y].tobytes() for y in range(h))
    chunk = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) + \
        chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def ico(sizes):
    imgs = [png(raster(s)) for s in sizes]
    head = struct.pack("<HHH", 0, 1, len(imgs))
    off = 6 + 16 * len(imgs)
    dirs = b""
    for s, data in zip(sizes, imgs):
        dirs += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(data), off)
        off += len(data)
    return head + dirs + b"".join(imgs)


if __name__ == "__main__":
    OUT.mkdir(exist_ok=True)
    (OUT / "logo.svg").write_text(svg(), encoding="utf-8")
    (OUT / "logo.png").write_bytes(png(raster(512)))
    (OUT / "headroom.ico").write_bytes(ico([16, 24, 32, 48, 64, 128, 256]))
    print("assets written to", OUT)
