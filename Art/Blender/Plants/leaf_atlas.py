"""Leaf spray atlas for the broadleaf trees: 2x2 sprays (a twig with alternate leaves) on transparent ground.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Plants/leaf_atlas.py -- [--res 2048] [--out DIR]
Writes T_Leaves_BC.png (RGBA, colour in sRGB, alpha = leaf) and T_Leaves_N.png (OpenGL tangent normal) and
T_Leaves_ORM.png. Each cell: the twig grows from the cell's bottom centre (UV v = 0) upward, so a card's base sits on its
branch. Drawn supersampled 2x for clean edges.
"""
import math
import os
import random
import sys

import bpy
import numpy as np

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(args[args.index("--res") + 1]) if "--res" in args else 2048
OUT = args[args.index("--out") + 1] if "--out" in args else os.path.join(os.path.dirname(os.path.abspath(__file__)), "textures")
SS = 2
CELL = RES // 2 * SS


def srgb(c):
    return np.array(c, dtype=np.float32) / 255.0


GREENS = [srgb((88, 120, 42)), srgb((74, 108, 38)), srgb((104, 128, 46)), srgb((66, 98, 40)), srgb((96, 116, 52))]


def draw_cell(seed):
    rnd = random.Random(seed)
    H = W = CELL
    col = np.zeros((H, W, 3), np.float32)
    alpha = np.zeros((H, W), np.float32)
    height = np.zeros((H, W), np.float32)
    ys, xs = np.mgrid[0:H, 0:W].astype(np.float32)
    # cell coordinates: x in [-0.5, 0.5], y in [0, 1] from the bottom
    Xf = xs / W - 0.5
    Yf = 1.0 - ys / H
    colf, alphaf, heightf = col, alpha, height

    def box(cx0, cy0, cx1, cy1):
        """Pixel window (rows, cols) over cell coordinates x0..x1, y0..y1."""
        c0, c1 = max(0, int((cx0 + 0.5) * W) - 2), min(W, int((cx1 + 0.5) * W) + 3)
        r0, r1 = max(0, int((1.0 - cy1) * H) - 2), min(H, int((1.0 - cy0) * H) + 3)
        return (slice(r0, r1), slice(c0, c1))

    def stamp_line(p0, p1, r, colour, h):
        sl = box(min(p0[0], p1[0]) - r, min(p0[1], p1[1]) - r, max(p0[0], p1[0]) + r, max(p0[1], p1[1]) + r)
        X, Y = Xf[sl], Yf[sl]
        col, alpha, height = colf[sl], alphaf[sl], heightf[sl]
        d = p1 - p0
        L2 = float(d @ d)
        t = np.clip(((X - p0[0]) * d[0] + (Y - p0[1]) * d[1]) / max(L2, 1e-9), 0, 1)
        dist = np.hypot(X - (p0[0] + t * d[0]), Y - (p0[1] + t * d[1]))
        m = np.clip((r - dist) * W * 0.7, 0, 1)
        sel = m > 0
        col[sel] = col[sel] * (1 - m[sel, None]) + colour * m[sel, None]
        alpha[sel] = np.maximum(alpha[sel], m[sel])
        height[sel] = np.maximum(height[sel], h * m[sel])

    def make_twig(start, angle, length, bend):
        ca, sa = math.cos(angle), math.sin(angle)

        def f(t):
            lx, ly = bend * math.sin(t * math.pi * 0.8) * t, t * length
            return np.array([start[0] + lx * sa + ly * ca, start[1] - lx * ca + ly * sa])
        return f

    # a main twig from the bottom centre and four side twigs: a dense spray of small leaves that fills its cell
    # (a card is 1.3-1.9 m: leaves of 0.11-0.15 of it are 15-25 cm, not the 40 cm of the first sprays)
    main = make_twig(np.array([0.0, 0.02]), math.radians(90 + rnd.uniform(-5, 5)), rnd.uniform(0.78, 0.82), rnd.uniform(-0.08, 0.08))
    twigs = [(main, 1.0, rnd.randint(14, 16), 0.0075)]
    for k, t0 in enumerate((0.12, 0.26, 0.40, 0.55)):
        side = 1 if k % 2 == 0 else -1
        ang = math.radians(90 + side * rnd.uniform(40, 55))
        twigs.append((make_twig(main(t0 + rnd.uniform(-0.03, 0.03)), ang, rnd.uniform(0.34, 0.42) * (1 - 0.3 * t0),
                                rnd.uniform(-0.05, 0.05)), 0.9, rnd.randint(7, 9), 0.0055))
    for f, _, _, w in twigs:
        prev = f(0.0)
        for k in range(1, 17):
            cur = f(k / 16)
            stamp_line(prev, cur, w * (1.15 - k / 24), srgb((78, 58, 38)), 0.25)
            prev = cur

    leaves = []
    for f, scale, n, _ in twigs:
        for i in range(n):
            t = 0.14 + 0.82 * i / (n - 1)
            side = -1 if i % 2 else 1
            if i == n - 1:
                side = 0
            base = f(min(t, 1.0))
            tang = f(min(t + 0.01, 1.0)) - f(max(t - 0.01, 0.0))
            tang /= np.linalg.norm(tang)
            ang = math.atan2(tang[1], tang[0]) + side * math.radians(rnd.uniform(42, 66))
            L = rnd.uniform(0.12, 0.155) * scale * (1.0 - 0.22 * abs(t - 0.6))
            leaves.append((base[1], base, ang, L, rnd.uniform(0.40, 0.50), rnd.choice(GREENS) * rnd.uniform(0.85, 1.12),
                           rnd.uniform(-0.04, 0.04)))
    leaves.sort(key=lambda l: l[0])
    n = len(leaves)
    # lower leaves first, the upper ones overlap them; leaves drawn early are a touch darker (they lie underneath)
    for order, (t, base, ang, L, wr, leaf_col, curl) in enumerate(leaves):
        ca, sa = math.cos(ang), math.sin(ang)
        sl = box(base[0] - L, base[1] - L, base[0] + L, base[1] + L)
        X, Y = Xf[sl], Yf[sl]
        col, alpha, height = colf[sl], alphaf[sl], heightf[sl]
        px, py = X - base[0], Y - base[1]
        s = px * ca + py * sa          # along the leaf
        d = -px * sa + py * ca         # across
        u = s / L
        d = d - curl * np.sin(np.clip(u, 0, 1) * math.pi)  # a slight sideways curve
        hw = L * wr * 0.5 * np.power(np.clip(np.sin(np.clip(u, 0, 1) * math.pi), 0, 1), 0.72) * (1.0 - 0.28 * np.clip(u, 0, 1))
        # serrated edge: tiny teeth
        hw = hw * (1.0 - 0.035 * (np.sin(u * 46.0) * 0.5 + 0.5))
        inside = (u > 0) & (u < 1) & (np.abs(d) < hw)
        m = np.clip((hw - np.abs(d)) * W * 0.6, 0, 1) * inside
        sel = m > 0
        if not sel.any():
            continue
        rel = np.where(hw > 1e-6, np.abs(d) / np.maximum(hw, 1e-6), 1.0)
        shade = 0.82 + 0.18 * order / max(n - 1, 1)
        c = leaf_col * shade * (0.88 + 0.22 * u[..., None])                       # lighter to the tip
        c = c * (1.0 - 0.18 * np.power(rel, 3)[..., None])                         # darker rim
        rib = np.clip(1.0 - np.abs(d) / (0.006 + 0.004 * (1 - u)), 0, 1)
        c = c * (1 - 0.35 * rib[..., None]) + srgb((176, 190, 108)) * 0.35 * rib[..., None]
        vein_phase = (u - rel * 0.32) * 9.0
        vein = np.clip(1.0 - np.abs(vein_phase - np.round(vein_phase)) / 0.07, 0, 1) * (rel > 0.08) * (rel < 0.85)
        c = c * (1.0 + 0.10 * vein[..., None])
        blot = np.sin(px * 91.0 + seed) * np.sin(py * 77.0 + order) * 0.5 + 0.5
        c = c * (0.94 + 0.10 * blot[..., None])
        h = (0.55 + order * 0.04) + 0.35 * np.sqrt(np.clip(1 - rel ** 2, 0, 1)) - 0.12 * rib + 0.03 * vein
        col[sel] = col[sel] * (1 - m[sel, None]) + c[sel] * m[sel, None]
        alpha[sel] = np.maximum(alpha[sel], m[sel])
        height[sel] = height[sel] * (1 - m[sel]) + h[sel] * m[sel]
    return colf, alphaf, heightf


def down(a):
    s = a.shape
    return a.reshape(s[0] // SS, SS, s[1] // SS, SS, *s[2:]).mean(axis=(1, 3))


def save(rgba, name, alpha=False):
    """rgba: rows from the top of the image; Blender images start at the bottom. Values are stored as given."""
    h, w = rgba.shape[:2]
    img = bpy.data.images.new(name, w, h, alpha=alpha)
    img.colorspace_settings.name = "Non-Color"  # write the numbers as they are
    img.pixels.foreach_set(np.ascontiguousarray(rgba[::-1]).astype(np.float32).ravel())
    img.filepath_raw = os.path.join(OUT, name + ".png")
    img.file_format = "PNG"
    img.save()


def main():
    os.makedirs(OUT, exist_ok=True)
    half = RES // 2
    bc = np.zeros((RES, RES, 4), np.float32)
    hgt = np.zeros((RES, RES), np.float32)
    for k, seed in enumerate((11, 23, 37, 53)):
        col, alpha, height = draw_cell(seed)
        a = down(alpha)
        c = down(col * alpha[..., None]) / np.maximum(a[..., None], 1e-4)
        h = down(height)
        r0, c0 = (k // 2) * half, (k % 2) * half
        bc[r0:r0 + half, c0:c0 + half, :3] = c
        bc[r0:r0 + half, c0:c0 + half, 3] = a
        hgt[r0:r0 + half, c0:c0 + half] = h
    # normal from the height (rows go down the image, so up = -row)
    k = 6.0
    dx = (np.roll(hgt, -1, 1) - np.roll(hgt, 1, 1)) * 0.5
    drow = (np.roll(hgt, -1, 0) - np.roll(hgt, 1, 0)) * 0.5
    nx, ny = -dx * k, drow * k
    nz = np.ones_like(nx)
    ln = np.sqrt(nx * nx + ny * ny + nz * nz)
    nrm = np.stack([nx / ln, ny / ln, nz / ln], -1) * 0.5 + 0.5
    nrm[bc[..., 3] < 0.02] = (0.5, 0.5, 1.0)
    orm = np.stack([np.clip(0.55 + 0.45 * hgt, 0, 1), np.full_like(hgt, 0.72), np.zeros_like(hgt)], -1)
    save(np.clip(bc, 0, 1), "T_Leaves_BC", alpha=True)
    save(np.concatenate([nrm, np.ones_like(hgt)[..., None]], -1), "T_Leaves_N")
    save(np.concatenate([orm, np.ones_like(hgt)[..., None]], -1), "T_Leaves_ORM")
    print("leaf atlas", RES, OUT)


main()
