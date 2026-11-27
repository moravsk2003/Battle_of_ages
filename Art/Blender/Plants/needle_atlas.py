"""Needle spray atlas for the spruces: 2x2 flat spruce sprays (an axis with side twigs, all covered in short needles).

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Plants/needle_atlas.py -- [--res 2048] [--out DIR]
Writes T_Needles_BC.png (RGBA, colour sRGB, alpha = needles), T_Needles_N.png (OpenGL normal), T_Needles_ORM.png.
Each cell: the spray grows from the cell's bottom centre (UV v = 0) upward, side twigs long at the base and short at
the tip (the fern-like outline of a spruce branch seen from above); the last part of every twig is this year's light
green growth. Drawn supersampled 2x.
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


OLD = [srgb((38, 64, 44)), srgb((34, 58, 42)), srgb((46, 70, 46)), srgb((40, 62, 50))]
FRESH = srgb((104, 140, 66))
TWIG = srgb((92, 62, 40))


def draw_cell(seed):
    rnd = random.Random(seed)
    H = W = CELL
    col = np.zeros((H, W, 3), np.float32)
    alpha = np.zeros((H, W), np.float32)
    height = np.zeros((H, W), np.float32)
    ys, xs = np.mgrid[0:H, 0:W].astype(np.float32)
    Xf = xs / W - 0.5
    Yf = 1.0 - ys / H

    def box(x0, y0, x1, y1):
        c0, c1 = max(0, int((x0 + 0.5) * W) - 2), min(W, int((x1 + 0.5) * W) + 3)
        r0, r1 = max(0, int((1.0 - y1) * H) - 2), min(H, int((1.0 - y0) * H) + 3)
        return (slice(r0, r1), slice(c0, c1))

    def stamp(p0, p1, r0, r1, colour, h):
        """A tapered stroke p0 (radius r0) -> p1 (r1), rounded across: needles and twigs."""
        r = max(r0, r1)
        sl = box(min(p0[0], p1[0]) - r, min(p0[1], p1[1]) - r, max(p0[0], p1[0]) + r, max(p0[1], p1[1]) + r)
        X, Y = Xf[sl], Yf[sl]
        if X.size == 0:
            return
        d = p1 - p0
        L2 = float(d @ d)
        t = np.clip(((X - p0[0]) * d[0] + (Y - p0[1]) * d[1]) / max(L2, 1e-12), 0, 1)
        dist = np.hypot(X - (p0[0] + t * d[0]), Y - (p0[1] + t * d[1]))
        rad = r0 + (r1 - r0) * t
        m = np.clip((rad - dist) * W * 0.8, 0, 1)
        sel = m > 0
        if not sel.any():
            return
        across = np.sqrt(np.clip(1 - (dist / np.maximum(rad, 1e-6)) ** 2, 0, 1))
        c = colour * (0.72 + 0.28 * across)[..., None]
        cv, av, hv = col[sl], alpha[sl], height[sl]
        cv[sel] = cv[sel] * (1 - m[sel, None]) + c[sel] * m[sel, None]
        av[sel] = np.maximum(av[sel], m[sel])
        hv[sel] = hv[sel] * (1 - m[sel]) + (h + 0.3 * across[sel]) * m[sel]

    def curve(start, angle, length, bend):
        ca, sa = math.cos(angle), math.sin(angle)

        def f(t):
            lx, ly = bend * math.sin(t * math.pi) * 0.5, t * length
            return np.array([start[0] + lx * sa + ly * ca, start[1] - lx * ca + ly * sa])
        return f

    axis = curve(np.array([0.0, 0.02]), math.radians(90 + rnd.uniform(-4, 4)), rnd.uniform(0.9, 0.94), rnd.uniform(-0.05, 0.05))
    twigs = [(axis, rnd.uniform(0.9, 0.94), 0.0055)]
    t, side = 0.07, rnd.choice((-1, 1))
    while t < 0.86:
        length = (0.47 * (1 - t) ** 0.8 + 0.06) * rnd.uniform(0.88, 1.05)
        ang = math.radians(90 + side * rnd.uniform(48, 62))
        twigs.append((curve(axis(t), ang, length, rnd.uniform(-0.04, 0.04)), length, 0.0035))
        if rnd.random() < 0.35:  # now and then a pair at the same node
            side = -side
            twigs.append((curve(axis(t + 0.01), math.radians(90 + side * rnd.uniform(48, 62)), length * 0.8,
                                rnd.uniform(-0.04, 0.04)), length * 0.8, 0.0032))
        side = -side
        t += rnd.uniform(0.042, 0.056)

    for f, length, w in twigs:  # the twigs first, the needles over them
        prev = f(0.0)
        for k in range(1, 13):
            cur = f(k / 12)
            stamp(prev, cur, w * (1.05 - (k - 1) / 18), w * (1.05 - k / 18), TWIG, 0.2)
            prev = cur
    base_col = rnd.choice(OLD)
    for f, length, _ in twigs:
        n = max(6, int(length / 0.0058))
        for i in range(n):
            u = (i + rnd.random() * 0.5) / n
            p = f(u)
            tang = f(min(u + 0.01, 1.0)) - f(max(u - 0.01, 0.0))
            tang /= max(np.linalg.norm(tang), 1e-9)
            a0 = math.atan2(tang[1], tang[0])
            fresh = np.clip((u - 0.72) / 0.18, 0, 1)
            for s in (-1, 1):
                ang = a0 + s * math.radians(rnd.uniform(48, 72))
                nl = rnd.uniform(0.033, 0.045) * (1 - 0.3 * u ** 2)
                q = p + np.array([math.cos(ang), math.sin(ang)]) * nl
                c = base_col * rnd.uniform(0.82, 1.14)
                c = c * (1 - fresh) + FRESH * rnd.uniform(0.9, 1.1) * fresh
                stamp(p, q, 0.0032, 0.0013, c, 0.45 + 0.2 * u)
        tip = f(1.0)
        stamp(tip - (f(1.0) - f(0.97)) * 0.2, tip, 0.003, 0.001, FRESH, 0.6)
    return col, alpha, height


def down(a):
    s = a.shape
    return a.reshape(s[0] // SS, SS, s[1] // SS, SS, *s[2:]).mean(axis=(1, 3))


def save(rgba, name, alpha=False):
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
    for k, seed in enumerate((101, 202, 303, 404)):
        col, alpha, height = draw_cell(seed)
        a = down(alpha)
        c = down(col * alpha[..., None]) / np.maximum(a[..., None], 1e-4)
        r0, c0 = (k // 2) * half, (k % 2) * half
        bc[r0:r0 + half, c0:c0 + half, :3] = c
        bc[r0:r0 + half, c0:c0 + half, 3] = a
        hgt[r0:r0 + half, c0:c0 + half] = down(height)
    k = 5.0
    dx = (np.roll(hgt, -1, 1) - np.roll(hgt, 1, 1)) * 0.5
    drow = (np.roll(hgt, -1, 0) - np.roll(hgt, 1, 0)) * 0.5
    nx, ny, nz = -dx * k, drow * k, np.ones_like(hgt)
    ln = np.sqrt(nx * nx + ny * ny + nz * nz)
    nrm = np.stack([nx / ln, ny / ln, nz / ln], -1) * 0.5 + 0.5
    nrm[bc[..., 3] < 0.02] = (0.5, 0.5, 1.0)
    orm = np.stack([np.clip(0.5 + 0.5 * hgt, 0, 1), np.full_like(hgt, 0.8), np.zeros_like(hgt)], -1)
    one = np.ones_like(hgt)[..., None]
    save(np.clip(bc, 0, 1), "T_Needles_BC", alpha=True)
    save(np.concatenate([nrm, one], -1), "T_Needles_N")
    save(np.concatenate([orm, one], -1), "T_Needles_ORM")
    print("needle atlas", RES, OUT)


main()
