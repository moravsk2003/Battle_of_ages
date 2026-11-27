"""Siege ladder for Battle of Ages (docs/MODELS.md §4.2): a detailed high model baked onto a light game mesh.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/SiegeLadder.py -- [--res 2048] [--samples 64] [--no-export]
Writes Art/Blender/Props/textures/T_SiegeLadder_*.png, SiegeLadder.blend, Assets/Models/Props/SiegeLadder.fbx and the
texture copies SiegeLadder_BaseColor/_Normal/_ORM.png beside it.

Same size and frame as the code-built one it replaces (WallBuilder.BuildLadder, SiegeLadder.Raise): the foot at the
origin, the rails up +Z for LadderLength 4.7 m, 0.52 m apart (x = +-0.26), rungs every 0.36 m from 0.35 m.
High: two roughly hewn poles (adze flats with scallops, strips of bark left, knots, mud at the foot), rungs laid on the
climbers' side of the rails (+Y), each end resting on a wooden peg driven into the rail and lashed with crossed rope
turns; forged iron hooks strapped to the back of the rail tops, curling toward the wall (-Y) to bite over the
breastwork. Low: tubes with their own UV layout (each part a strip in metres, packed), so the hand-made far mesh
(fewer sides, same strips) samples the same texture. Blender axes: up = +Z; in Unity the wall side (-Y) is +Z.
"""
import math
import os
import random
import shutil
import sys

import bmesh
import bpy
from mathutils import Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
sys.path.insert(0, os.path.join(SKILLS, "blender-texture-baking", "scripts"))
sys.path.insert(0, os.path.join(SKILLS, "blender-export-pipelines", "scripts"))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
TEX = os.path.join(HERE, "textures")
NAME = "SiegeLadder"

# ---- dimensions (metres), as WallBuilder.BuildLadder ----
L = 4.7                    # WallBuilder.LadderLength
RAIL_X = 0.26
RAIL_TOP = 4.6             # the poles end here, the hooks go on to ~4.72
RUNG_Z = [0.35 + 0.36 * i for i in range(12)]
RUNG_R = 0.026
RUNG_HALF = 0.355          # rung ends stand 5 cm past the rails
ROPE_R = 0.0062
PEG_R = 0.011
HOOK_Z0 = 4.16             # the hook's strapped shank starts here on the back of the rail
SEG_V = [0.0, L / 3, 2 * L / 3, L]   # the rails' UV strips are cut here (each fits the atlas)


def rail_r(z):
    return 0.05 - 0.012 * min(max(z, 0.0), L) / L


def rail_c(side, z):
    """Centre line of a rail: a little crooked, as a cut pole is."""
    ph = 0.0 if side < 0 else 2.1
    return Vector((side * RAIL_X + 0.011 * math.sin(math.pi * z / L * 1.3 + ph),
                   0.006 * math.sin(math.pi * z / L * 2.0 + ph * 0.7), z))


def rung_y(z):
    return rail_r(z) + RUNG_R - 0.008  # sits in a shallow notch on the front of the rail


# ---------------------------------------------------------------- UV atlas (strips in metres, packed)
class Atlas:
    def __init__(self):
        self.islands = {}

    def get(self, key, w=None, h=None):
        isl = self.islands.get(key)
        if isl is None:
            assert w is not None, f"far mesh asks for an island the low one has not made: {key}"
            isl = self.islands[key] = {"w": w, "h": h, "recs": []}
        return isl

    def pack(self, gap):
        """Shelf packing, long sides horizontal; the scale (UV per metre) as large as fits in 0..1."""
        isl = sorted(self.islands.values(), key=lambda i: -min(i["w"], i["h"]))
        for i in isl:
            i["rot"] = i["h"] > i["w"]
        lo, hi = 0.05, 2.0
        for _ in range(40):
            s = (lo + hi) / 2
            if self._place(isl, s, gap, dry=True):
                lo = s
            else:
                hi = s
        self._place(isl, lo, gap, dry=False)
        return lo

    @staticmethod
    def _place(isl, s, gap, dry):
        x = y = shelf = gap
        y = gap
        shelf_h = 0.0
        for i in isl:
            w, h = (i["h"], i["w"]) if i["rot"] else (i["w"], i["h"])
            w, h = w * s, h * s
            if w + 2 * gap > 1:
                return False
            if x + w + gap > 1:
                x, y = gap, y + shelf_h + gap
                shelf_h = 0.0
            if y + h + gap > 1:
                return False
            if not dry:
                i["at"] = (x, y, s)
            x += w + gap
            shelf_h = max(shelf_h, h)
        return True

    def write(self, uvl_of):
        for i in self.islands.values():
            x0, y0, s = i["at"]
            for bm, loop, u, v in i["recs"]:
                if i["rot"]:
                    u, v = v, i["w"] - u
                loop[uvl_of[bm]].uv = (x0 + u * s, y0 + v * s)


# ---------------------------------------------------------------- tubes
def frames(pts, ref, closed):
    n = len(pts)
    out = []
    for i in range(n):
        if closed:
            t = pts[(i + 1) % n] - pts[i - 1]
        else:
            t = pts[min(i + 1, n - 1)] - pts[max(i - 1, 0)]
        t.normalize()
        s = ref - t * ref.dot(t)
        s.normalize()
        out.append((t, s, t.cross(s)))
    return out


def tube(bm, pts, radii, sides, ref, vs=None, closed=False, caps=(False, False), disp=None, mask=None,
         atlas=None, key=None, seg_v=None, uvl=None, phase=0.0):
    """Rings of `sides` verts round the path (radii (rs, rn) along s / n of each frame), quads wound outward.
    UVs: the high mesh gets metres (u round, v along) on `uvl`; the game meshes record each loop for the atlas
    under `key` (one island per v segment, one per cap). disp(i, a, p) -> (radius factor, mask rgba)."""
    n = len(pts)
    fr = frames(pts, ref, closed)
    if vs is None:
        vs = [0.0]
        for i in range(1, n):
            vs.append(vs[-1] + (pts[i] - pts[i - 1]).length)
    rings = []
    angles = [phase + 2 * math.pi * j / sides for j in range(sides)]
    for i, (p, (t, s, nn), (rs, rn)) in enumerate(zip(pts, fr, radii)):
        ring = []
        for a in angles:
            off = s * (rs * math.cos(a)) + nn * (rn * math.sin(a))
            f, m = disp(i, a, p) if disp else (1.0, None)
            v = bm.verts.new(p + off * f)
            if m is not None and mask is not None:
                v[mask] = m
            ring.append(v)
        rings.append(ring)
    circ = 2 * math.pi * math.sqrt(sum((rs * rs + rn * rn) / 2 for rs, rn in radii) / n)
    faces = []
    rows = n if closed else n - 1
    for i in range(rows):
        a, b = rings[i], rings[(i + 1) % n]
        for j in range(sides):
            f = bm.faces.new((a[j], a[(j + 1) % sides], b[(j + 1) % sides], b[j]))
            faces.append(f)
            v0, v1 = vs[i], (vs[i + 1] if i + 1 < n else vs[-1] + (pts[0] - pts[-1]).length)
            uv = ((j, v0), (j + 1, v0), (j + 1, v1), (j, v1))
            if atlas is not None:
                k = 0
                if seg_v:
                    while k + 2 < len(seg_v) and (v0 + v1) / 2 > seg_v[k + 1]:
                        k += 1
                    base, top = seg_v[k], seg_v[k + 1]
                else:
                    base, top = vs[0], vs[-1]
                isl = atlas.get(f"{key}/s{k}", circ, top - base)
                for loop, (jj, vv) in zip(f.loops, uv):
                    isl["recs"].append((bm, loop, isl["w"] * jj / sides, vv - base))
            elif uvl is not None:
                for loop, (jj, vv) in zip(f.loops, uv):
                    loop[uvl].uv = (circ * jj / sides, vv)
    for end, on in enumerate(caps):
        if not on:
            continue
        ring = rings[-1] if end else rings[0]
        f = bm.faces.new(ring if end else ring[::-1])
        faces.append(f)
        rs, rn = radii[-1] if end else radii[0]
        if atlas is not None:
            isl = atlas.get(f"{key}/cap{end}", 2 * rs, 2 * rn)
            for loop in f.loops:
                j = ring.index(loop.vert)
                a = angles[j]
                isl["recs"].append((bm, loop, rs + rs * math.cos(a), rn + rn * math.sin(a) * (1 if end else -1)))
        elif uvl is not None:
            for loop in f.loops:
                a = angles[ring.index(loop.vert)]
                loop[uvl].uv = (rs * math.cos(a), rn * math.sin(a))
    return faces


def catmull(ctrl, per_seg):
    """Points along a Catmull-Rom curve through ctrl."""
    pts = []
    c = [ctrl[0]] + list(ctrl) + [ctrl[-1]]
    for k in range(1, len(c) - 2):
        p0, p1, p2, p3 = c[k - 1], c[k], c[k + 1], c[k + 2]
        for s in range(per_seg):
            t = s / per_seg
            t2, t3 = t * t, t * t * t
            pts.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3))
    pts.append(ctrl[-1].copy())
    return pts


def hook_path(side, dense):
    """Shank up the back of the rail top, then over and down toward the wall (-Y), ending in a point."""
    def c(z):
        return rail_c(side, z)
    y0 = lambda z: c(z).y - rail_r(z) - 0.009  # noqa: E731
    x = c(RAIL_TOP).x
    ctrl = [Vector((c(HOOK_Z0).x, y0(HOOK_Z0), HOOK_Z0)), Vector((c(4.4).x, y0(4.4), 4.4)),
            Vector((x, y0(RAIL_TOP), RAIL_TOP + 0.02)), Vector((x, y0(RAIL_TOP) - 0.04, RAIL_TOP + 0.10)),
            Vector((x, y0(RAIL_TOP) - 0.14, RAIL_TOP + 0.125)), Vector((x, y0(RAIL_TOP) - 0.22, RAIL_TOP + 0.06)),
            Vector((x, y0(RAIL_TOP) - 0.235, RAIL_TOP - 0.06)), Vector((x, y0(RAIL_TOP) - 0.215, RAIL_TOP - 0.14))]
    pts = catmull(ctrl, 14 if dense else 2)
    vs = [0.0]
    for i in range(1, len(pts)):
        vs.append(vs[-1] + (pts[i] - pts[i - 1]).length)
    total = vs[-1]

    def radii(v):
        t = v / total
        if t < 0.42:
            return (0.019, 0.0085)     # flat bar along the rail
        if t < 0.55:
            k = (t - 0.42) / 0.13
            return (0.019 - 0.004 * k, 0.0085 + 0.0065 * k)
        k = (t - 0.55) / 0.45
        return (0.015 * (1 - 0.75 * k ** 1.8), 0.015 * (1 - 0.75 * k ** 1.8))  # round, drawn out to the point
    return pts, vs, [radii(v) for v in vs]


def lash_loop(rr, ry, rung_r, n=40):
    """Outline (s along the diagonal in the XZ plane, y) hugging the rail's and the rung's sections cut by the plane
    across the diagonal, inflated by the rope: the convex hull of the two ellipses."""
    pts = []
    for k in range(96):
        a = 2 * math.pi * k / 96
        pts.append((math.cos(a) * (rr * math.sqrt(2) + ROPE_R), math.sin(a) * (rr + ROPE_R)))
        pts.append((math.cos(a) * (rung_r * math.sqrt(2) + ROPE_R), ry + math.sin(a) * (rung_r + ROPE_R)))
    pts = sorted(set(pts))

    def cross(o, a, b):
        return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])
    lower, upper = [], []
    for p in pts:
        while len(lower) >= 2 and cross(lower[-2], lower[-1], p) <= 0:
            lower.pop()
        lower.append(p)
    for p in reversed(pts):
        while len(upper) >= 2 and cross(upper[-2], upper[-1], p) <= 0:
            upper.pop()
        upper.append(p)
    hull = lower[:-1] + upper[:-1]
    # resample evenly by length
    segs = [(hull[i], hull[(i + 1) % len(hull)]) for i in range(len(hull))]
    lens = [math.dist(a, b) for a, b in segs]
    total = sum(lens)
    out, acc, k = [], 0.0, 0
    for i in range(n):
        d = total * i / n
        while acc + lens[k] < d:
            acc += lens[k]
            k += 1
        a, b = segs[k]
        t = (d - acc) / lens[k]
        out.append((a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t))
    return out


# ---------------------------------------------------------------- high model
def pole_disp(seed, base_r, facets, knots, scallop=0.085, scallop_depth=0.045):
    """Hewn pole: lumpy round, adze flats (plane at depth d_k cutting off the round) with scallops along them, knots.
    Mask: R hewn, G piece tint, B knot, A 0."""
    rnd = random.Random(seed)
    tint = rnd.random()

    def f(i, a, p, axis_z):
        r = 1 + 0.035 * noise.noise(Vector((math.cos(a) * 1.4, math.sin(a) * 1.4, axis_z * 2.2 + seed))) \
            + 0.012 * noise.noise(Vector((math.cos(a) * 5, math.sin(a) * 5, axis_z * 14 + seed)))
        kn = 0.0
        for kz, ka in knots:
            da = math.atan2(math.sin(a - ka), math.cos(a - ka)) * base_r
            d2 = (da * da + (axis_z - kz) ** 2) / 0.016 ** 2
            if d2 < 9:
                r += 0.11 * math.exp(-d2)
                kn = max(kn, math.exp(-d2 * 0.35))
        r_round = r
        for phi, dep, ph in facets:
            c = math.cos(a - phi)
            if c <= 0.05:
                continue
            d = dep + 0.035 * noise.noise(Vector((axis_z * 0.9 + ph, ph, seed))) \
                + scallop_depth * abs(math.sin(math.pi * axis_z / scallop + 2 * noise.noise(Vector((axis_z * 3, ph, 1.0)))))
            r = min(r, d / c)
        hewn = min(1.0, max(0.0, (r_round - r) / 0.025))
        return r, (hewn, tint, kn, 0.0)
    return f


def build_high(coll, mats):
    def mesh_obj(name, bm, mat_list):
        me = bpy.data.meshes.new(name)  # (wound outward as built: no recalc on these open tubes)
        bm.to_mesh(me)
        bm.free()
        for m in mat_list:
            me.materials.append(m)
        me.shade_smooth()
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        return ob

    def new_bm():
        bm = bmesh.new()
        return bm, bm.loops.layers.uv.new("UVMap"), bm.verts.layers.float_color.new("mask")

    obs = []
    # rails
    bm, uvl, mask = new_bm()
    for side, seed in ((-1, 11), (1, 23)):
        rnd = random.Random(seed)
        zs = [i * 0.01 for i in range(int(RAIL_TOP / 0.01) + 1)]
        facets = [(math.pi / 2 + rnd.uniform(-0.2, 0.2), 0.86, 0.3), (-math.pi / 2 + rnd.uniform(-0.2, 0.2), 0.88, 1.7)]
        for k in range(3):
            facets.append((rnd.uniform(0, 2 * math.pi), rnd.uniform(0.86, 0.93), rnd.uniform(0, 9)))
        knots = [(rnd.uniform(0.3, 4.3), rnd.uniform(0, 2 * math.pi)) for _ in range(5)]
        d = pole_disp(seed, 0.045, facets, knots)

        def disp(i, a, p, d=d):
            r, m = d(i, a, p, p.z)
            if p.z < 0.03:  # chopped foot: a small chamfer
                r *= 0.82 + 0.18 * p.z / 0.03
            if p.z > RAIL_TOP - 0.025:
                r *= 0.85 + 0.15 * (RAIL_TOP - p.z) / 0.025
            return r, m
        pts = [rail_c(side, z) for z in zs]
        faces = tube(bm, pts, [(rail_r(z), rail_r(z)) for z in zs], 40, Vector((1, 0, 0)), vs=zs, caps=(True, True),
                     disp=disp, mask=mask, uvl=uvl)
        for f in faces[-2:]:
            f.material_index = 1
    obs.append(mesh_obj("RailsHigh", bm, [mats["rail"], mats["end"]]))

    # rungs
    bm, uvl, mask = new_bm()
    for k, z in enumerate(RUNG_Z):
        rnd = random.Random(100 + k)
        xs = [-RUNG_HALF + i * 0.01 for i in range(int(2 * RUNG_HALF / 0.01) + 1)]
        facets = [(math.pi / 2 + rnd.uniform(-0.3, 0.3), 0.84, 0.5), (-math.pi / 2, 0.9, 2.0), (rnd.uniform(0, 6.28), 0.9, 3.3)]
        knots = [(rnd.uniform(-0.3, 0.3), rnd.uniform(0, 6.28))]
        d = pole_disp(200 + k, RUNG_R, facets, knots, scallop=0.09, scallop_depth=0.015)
        y = rung_y(z)
        sag = rnd.uniform(-0.006, 0.006)

        def disp(i, a, p, d=d):
            r, m = d(i, a, p, p.x * 1.7)
            if abs(p.x) > RUNG_HALF - 0.012:
                r *= 0.9
            return r, m
        pts = [Vector((x, y, z + sag * (1 - (x / RUNG_HALF) ** 2))) for x in xs]
        faces = tube(bm, pts, [(RUNG_R, RUNG_R)] * len(pts), 24, Vector((0, 0, 1)), vs=xs, caps=(True, True),
                     disp=disp, mask=mask, uvl=uvl, phase=rnd.uniform(0, 6.28))
        for f in faces[-2:]:
            f.material_index = 1
    obs.append(mesh_obj("RungsHigh", bm, [mats["rung"], mats["end"]]))

    # pegs under the rung ends (into the front of the rail), with a split, battered head
    bm, uvl, mask = new_bm()
    for k, z in enumerate(RUNG_Z):
        for side in (-1, 1):
            c = rail_c(side, z)
            zp = z - RUNG_R - PEG_R + 0.003
            y1 = rung_y(z) + 0.035
            ys = [0.0 + i * 0.004 for i in range(int(y1 / 0.004) + 1)]
            rnd = random.Random(k * 3 + side)

            def disp(i, a, p, y1=y1, rnd=rnd):
                r = 1 + 0.06 * noise.noise(Vector((math.cos(a) * 3, math.sin(a) * 3, p.y * 30 + k)))
                if p.y > y1 - 0.008:
                    r *= 1.18  # mushroomed head
                return r, (1.0, 0.5, 0.0, 0.0)
            pts = [Vector((c.x + 0.012 * side * 0, y, zp)) for y in ys]
            faces = tube(bm, pts, [(PEG_R, PEG_R)] * len(pts), 14, Vector((0, 0, 1)), vs=ys, caps=(False, True),
                         disp=disp, mask=mask, uvl=uvl)
            faces[-1].material_index = 1
    obs.append(mesh_obj("PegsHigh", bm, [mats["peg"], mats["end"]]))

    # rope: crossed diagonal turns round each rail-rung joint
    bm, uvl, mask = new_bm()
    for k, z in enumerate(RUNG_Z):
        for side in (-1, 1):
            c = rail_c(side, z)
            rr, ry = rail_r(z) * 1.02, rung_y(z)
            outline = lash_loop(rr, ry, RUNG_R * 1.04, 48)
            for diag in (Vector((1, 0, 1)).normalized(), Vector((-1, 0, 1)).normalized()):
                e = Vector((0, 1, 0)).cross(diag).normalized()  # in the XZ plane, across the diagonal
                for turn in range(3):
                    off = diag * ((turn - 1) * 2.3 * ROPE_R)
                    pts = [c + off + e * s + Vector((0, y, 0)) for s, y in outline]
                    tube(bm, pts, [(ROPE_R, ROPE_R)] * len(pts), 10, diag, closed=True, uvl=uvl)
    # the same rope without the turns over the rungs: what the rails and lashings bake from (see main)
    off = bm.copy()
    clear = RUNG_R + 0.016
    drop = []
    for f in off.faces:
        c = f.calc_center_median()
        for zr in RUNG_Z:
            if (c.y - rung_y(zr)) ** 2 + (c.z - zr) ** 2 < clear * clear:
                drop.append(f)
                break
    bmesh.ops.delete(off, geom=drop, context="FACES")
    obs.append(mesh_obj("RopeHigh", bm, [mats["rope"]]))
    obs.append(mesh_obj("RopeOffRungsHigh", off, [mats["rope"]]))

    # iron: hooks, straps, nail heads
    bm, uvl, mask = new_bm()
    for side in (-1, 1):
        pts, vs, radii = hook_path(side, True)

        def disp(i, a, p):
            return 1 + 0.05 * noise.noise(p * 60), None
        tube(bm, pts, radii, 16, Vector((1, 0, 0)), vs=vs, caps=(True, True), disp=disp, uvl=uvl)
        for zb in (4.27, 4.49):
            c = rail_c(side, zb)
            rx, ryy = rail_r(zb) + 0.006, rail_r(zb) + 0.012
            cy = c.y - 0.009
            zs = [zb - 0.019 + i * 0.0095 for i in range(5)]
            tube(bm, [Vector((c.x, cy, zz)) for zz in zs], [(rx, ryy)] * 5, 32, Vector((1, 0, 0)), vs=zs,
                 caps=(True, True), uvl=uvl)
            for nx in (-0.5, 0.5):
                a = math.pi / 2 + nx
                pos = Vector((c.x + rx * math.cos(a), cy + ryy * math.sin(a), zb))
                res = bmesh.ops.create_uvsphere(bm, u_segments=10, v_segments=6, radius=0.0075)
                for v in res["verts"]:
                    v.co = pos + Vector((v.co.x, v.co.y * 0.6, v.co.z))
    obs.append(mesh_obj("IronHigh", bm, [mats["iron"]]))
    return obs


# ---------------------------------------------------------------- game meshes (near and far)
def build_game(bm, atlas, far):
    """The same parts as tubes with few sides, every loop recorded into the shared atlas."""
    x_ref, z_ref = Vector((1, 0, 0)), Vector((0, 0, 1))
    # rails: rows at the UV cuts (and every L/9 near)
    zs = [0.0, L / 3, 2 * L / 3, RAIL_TOP] if far else [i * L / 9 for i in range(9)] + [RAIL_TOP]
    zs = sorted(set(min(z, RAIL_TOP) for z in zs))
    for side in (-1, 1):
        r_scale = 0.93
        tube(bm, [rail_c(side, z) for z in zs], [(rail_r(z) * r_scale, rail_r(z) * r_scale) for z in zs],
             4 if far else 7, x_ref, vs=zs, caps=(not far, True), atlas=atlas, key=f"rail{side}", seg_v=SEG_V)
    # rungs
    for k, z in enumerate(RUNG_Z):
        y = rung_y(z)
        xs = [-RUNG_HALF, RUNG_HALF]
        faces = tube(bm, [Vector((x, y, z)) for x in xs], [(RUNG_R, RUNG_R)] * 2, 3 if far else 6, z_ref, vs=xs,
                     caps=(not far, not far), atlas=atlas, key=f"rung{k}")
        tag = bm.faces.layers.int.get("rung")
        for f in faces:
            f[tag] = 1
    # hooks
    for side in (-1, 1):
        pts, vs, radii = hook_path(side, False)
        tube(bm, pts, radii, 3 if far else 5, x_ref, vs=vs, caps=(not far, False), atlas=atlas, key=f"hook{side}")
    if far:
        return
    # lashing: a swelling round the rail at each joint, its ends sunk in the rail (nothing open to look into)
    for k, z in enumerate(RUNG_Z):
        for side in (-1, 1):
            c = rail_c(side, z)
            r = rail_r(z)
            zz = [z - 0.06, z, z + 0.055]
            rad = [r * 0.9, r + 0.013, r * 0.9]
            tube(bm, [Vector((c.x, c.y, q)) for q in zz], [(q, q) for q in rad], 6, x_ref, vs=zz, atlas=atlas,
                 key=f"lash{k}{side}")
            # peg: a square stick out of the rail front, its head capped
            zp = z - RUNG_R - PEG_R + 0.003
            ys = [r * 0.5, rung_y(z) + 0.035]
            tube(bm, [Vector((c.x, y, zp)) for y in ys], [(PEG_R * 1.05, PEG_R * 1.05)] * 2, 4, z_ref, vs=ys,
                 caps=(False, True), atlas=atlas, key=f"peg{k}{side}", phase=math.pi / 4)
    # iron straps round the rail and the shank
    for side in (-1, 1):
        for b, zb in enumerate((4.27, 4.49)):
            c = rail_c(side, zb)
            rx, ryy = rail_r(zb) + 0.006, rail_r(zb) + 0.012
            zs2 = [zb - 0.019, zb + 0.019]
            tube(bm, [Vector((c.x, c.y - 0.009, q)) for q in zs2], [(rx, ryy)] * 2, 8, x_ref, vs=zs2, caps=(True, True),
                 atlas=atlas, key=f"strap{side}{b}")


# ---------------------------------------------------------------- materials (procedural, baked)
def attr(nt, name="mask"):
    a = nt.nodes.new("ShaderNodeAttribute")
    a.attribute_name = name
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(a.outputs["Color"], sp.inputs["Color"])
    return sp.outputs["Red"], sp.outputs["Green"], sp.outputs["Blue"], a.outputs["Alpha"]


def obj_noise(nt, scale_vec, scale, detail=6.0, rough=0.55, distortion=0.0):
    tc = nt.nodes.new("ShaderNodeTexCoord")
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.inputs["Scale"].default_value = scale_vec
    nt.links.new(tc.outputs["Object"], mp.inputs["Vector"])
    n = nt.nodes.new("ShaderNodeTexNoise")
    n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail
    n.inputs["Roughness"].default_value = rough
    n.inputs["Distortion"].default_value = distortion
    nt.links.new(mp.outputs["Vector"], n.inputs["Vector"])
    return n.outputs["Fac"]


def ao_node(nt, dist):
    ao = nt.nodes.new("ShaderNodeAmbientOcclusion")
    ao.samples = 16
    ao.inputs["Distance"].default_value = dist
    return ao.outputs["AO"]


def obj_z(nt):
    tc = nt.nodes.new("ShaderNodeTexCoord")
    sp = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tc.outputs["Object"], sp.inputs[0])
    return sp.outputs["X"], sp.outputs["Y"], sp.outputs["Z"]


def dirt_and_mud(nt, col, rough):
    """Grime in the joints (AO) and dried mud splashed up the foot."""
    ao = ao_node(nt, 0.06)
    grime = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, ao, 0.25, 0.95))
    # A bake ray that starts inside a rung (the cage of the rail and its lashing passes through it) hits the rung from
    # within, where AO is black: that showed as black patches beside the joints. Inside hits get no grime.
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    grime = bt.mnode(nt, "MULTIPLY", grime, bt.mnode(nt, "SUBTRACT", 1.0, geo.outputs["Backfacing"]))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.42, 0.34, 0.26), 1.0, "MULTIPLY"), bt.mnode(nt, "MULTIPLY", grime, 0.6))
    _, _, z = obj_z(nt)
    splash = obj_noise(nt, (1, 1, 1), 9.0, 4.0, 0.6)
    edge = bt.mnode(nt, "ADD", z, bt.mnode(nt, "MULTIPLY", splash, 0.35))
    mud = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, edge, 0.38, 0.52))
    mud_col = bt.mix(nt, (0.085, 0.052, 0.026), (0.15, 0.1, 0.05), obj_noise(nt, (1, 1, 1), 30.0, 3.0))
    col = bt.mix(nt, col, mud_col, bt.mnode(nt, "MULTIPLY", mud, 0.9))
    rough = bt.mnode(nt, "ADD", rough, bt.mnode(nt, "MULTIPLY", mud, 0.15), clamp=True)
    return col, rough


def wood_material(name, axis, hewn_col, bark_col, rub=False):
    """Hewn wood with the grain along `axis` (object coordinates), bark where the adze did not reach (mask R)."""
    m = bpy.data.materials.new(name)
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    hewn, tint, knot, _ = attr(nt)
    stretch = {"Z": (14, 14, 0.5), "X": (0.5, 14, 14), "Y": (14, 0.5, 14)}[axis]
    grain = obj_noise(nt, stretch, 9.0, 8.0, 0.62, 0.4)
    fine = obj_noise(nt, tuple(s * 4 for s in stretch), 14.0, 4.0, 0.5)
    streak = bt.ramp(nt, grain, [(0.3, 0.7), (0.5, 1.0), (0.72, 1.16)])
    wood = bt.mix(nt, hewn_col, streak, 1.0, "MULTIPLY")
    wood = bt.mix(nt, wood, bt.ramp(nt, fine, [(0.35, 0.9), (0.65, 1.06)]), 1.0, "MULTIPLY")
    # bark: long fissures (voronoi edges stretched along the stem), grey lichen-free brown
    tc = nt.nodes.new("ShaderNodeTexCoord")
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.inputs["Scale"].default_value = tuple(s * 1.6 for s in stretch)
    nt.links.new(tc.outputs["Object"], mp.inputs["Vector"])
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    vor.feature = "DISTANCE_TO_EDGE"
    vor.inputs["Scale"].default_value = 7.0
    nt.links.new(mp.outputs["Vector"], vor.inputs["Vector"])
    fiss = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, vor.outputs["Distance"], 0.0, 0.09))
    bark = bt.mix(nt, bark_col, (0.035, 0.025, 0.018), bt.mnode(nt, "MULTIPLY", fiss, 0.75))
    bark = bt.mix(nt, bark, bt.ramp(nt, fine, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, bark, wood, hewn)
    # the adze's edges: a darker seam where a flat meets the bark or the next flat
    seam = bt.mnode(nt, "SUBTRACT", 1.0, bt.mnode(nt, "ABSOLUTE", bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "MULTIPLY", hewn, 2.0), 1.0)))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.55, 0.5, 0.45), 1.0, "MULTIPLY"), bt.mnode(nt, "MULTIPLY", seam, 0.8))
    col = bt.mix(nt, col, bt.ramp(nt, tint, [(0.0, (0.86, 0.88, 0.9)), (1.0, (1.1, 1.05, 1.0))]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, (0.06, 0.035, 0.02), bt.mnode(nt, "MULTIPLY", knot, 0.85))
    rough = bt.mnode(nt, "ADD", 0.9, bt.mnode(nt, "MULTIPLY", hewn, -0.16))
    if rub:  # boots wore the middle of the rung tops pale and smooth
        x, _, _ = obj_z(nt)
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        spn = nt.nodes.new("ShaderNodeSeparateXYZ")
        nt.links.new(geo.outputs["Normal"], spn.inputs[0])
        top = bt.ramp_value(nt, spn.outputs["Z"], 0.1, 0.7)
        mid = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, bt.mnode(nt, "ABSOLUTE", x), 0.12, 0.24))
        worn = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "MULTIPLY", top, mid), 0.7)
        col = bt.mix(nt, col, bt.mix(nt, hewn_col, (1.25, 1.2, 1.12), 1.0, "MULTIPLY"), worn)
        rough = bt.mnode(nt, "SUBTRACT", rough, bt.mnode(nt, "MULTIPLY", worn, 0.3))
    col, rough = dirt_and_mud(nt, col, rough)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(rough, bsdf.inputs["Roughness"])
    h = bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", grain, 0.6), bt.mnode(nt, "MULTIPLY", fine, 0.3))
    h = bt.mnode(nt, "SUBTRACT", h, bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "MULTIPLY", fiss, bt.mnode(nt, "SUBTRACT", 1.0, hewn)), 1.2))
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = 0.55
    b.inputs["Distance"].default_value = 0.003
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def end_material():
    m = bpy.data.materials.new("M_EndGrain")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    chop = obj_noise(nt, (1, 1, 1), 60.0, 3.0)
    col = bt.mix(nt, (0.2, 0.12, 0.06), (0.3, 0.19, 0.1), chop)
    col, rough = dirt_and_mud(nt, col, 0.85)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(rough, bsdf.inputs["Roughness"])
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = 0.5
    b.inputs["Distance"].default_value = 0.003
    nt.links.new(chop, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def rope_material():
    """Three-strand hemp: strands spiral along the rope (its UVs in metres: u round, v along)."""
    m = bpy.data.materials.new("M_Rope")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    sp = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tc.outputs["UV"], sp.inputs[0])
    circ = 2 * math.pi * ROPE_R
    phase = bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", sp.outputs["Y"], 1 / 0.011), bt.mnode(nt, "MULTIPLY", sp.outputs["X"], 3 / circ))
    tri = bt.mnode(nt, "ABSOLUTE", bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "FRACT", phase), 0.5))  # 0 groove .. 0.5 crown
    crown = bt.ramp_value(nt, tri, 0.05, 0.42)
    fib = nt.nodes.new("ShaderNodeTexNoise")
    fib.inputs["Scale"].default_value = 900.0
    fib.inputs["Detail"].default_value = 3.0
    nt.links.new(tc.outputs["Object"], fib.inputs["Vector"])
    col = bt.mix(nt, (0.17, 0.12, 0.055), (0.42, 0.32, 0.16), crown)
    col = bt.mix(nt, col, bt.ramp(nt, fib.outputs["Fac"], [(0.3, 0.82), (0.7, 1.15)]), 1.0, "MULTIPLY")
    var = obj_noise(nt, (1, 1, 1), 6.0, 2.0)
    col = bt.mix(nt, col, bt.ramp(nt, var, [(0.3, (0.85, 0.85, 0.85)), (0.7, (1.08, 1.05, 1.0))]), 1.0, "MULTIPLY")
    col, rough = dirt_and_mud(nt, col, 0.92)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(rough, bsdf.inputs["Roughness"])
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = 0.8
    b.inputs["Distance"].default_value = 0.002
    nt.links.new(bt.mnode(nt, "ADD", crown, bt.mnode(nt, "MULTIPLY", fib.outputs["Fac"], 0.25)), b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def iron_material():
    m = bpy.data.materials.new("M_Iron")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    rust_n = obj_noise(nt, (1, 1, 1), 22.0, 6.0, 0.6)
    ao = ao_node(nt, 0.03)
    rust = bt.ramp_value(nt, bt.mnode(nt, "ADD", rust_n, bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, ao), 0.35)), 0.5, 0.66)
    rust_col = bt.mix(nt, (0.14, 0.05, 0.018), (0.24, 0.1, 0.035), obj_noise(nt, (1, 1, 1), 80.0, 3.0))
    col = bt.mix(nt, (0.05, 0.048, 0.05), rust_col, rust)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", 0.48, bt.mnode(nt, "MULTIPLY", rust, 0.38)), bsdf.inputs["Roughness"])
    nt.links.new(bt.mnode(nt, "SUBTRACT", 0.8, bt.mnode(nt, "MULTIPLY", rust, 0.8)), bsdf.inputs["Metallic"])
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = 0.6
    b.inputs["Distance"].default_value = 0.002
    nt.links.new(bt.mnode(nt, "ADD", obj_noise(nt, (1, 1, 1), 45.0, 4.0), bt.mnode(nt, "MULTIPLY", rust, 0.5)), b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def preview_material(mat):
    nt = mat.node_tree
    for n in list(nt.nodes):
        if n.type not in ("BSDF_PRINCIPLED", "OUTPUT_MATERIAL"):
            nt.nodes.remove(n)
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")

    def img(suffix, data):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = bpy.data.images.load(os.path.join(TEX, f"T_{NAME}_{suffix}.png"), check_existing=True)
        n.image.colorspace_settings.name = "Non-Color" if data else "sRGB"
        return n
    bc, orm, nrm = img("BC", False), img("ORM", True), img("N", True)
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    nt.links.new(sp.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sp.outputs["Blue"], bsdf.inputs["Metallic"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])


def split_by_rung(low, coll):
    """Two bake targets from the game mesh: its rungs, and everything else (UVs as they are)."""
    out = []
    for keep in (1, 0):
        me = low.data.copy()
        me.name = "SiegeLadder_bake_" + ("rungs" if keep else "rest")
        bm = bmesh.new()
        bm.from_mesh(me)
        tag = bm.faces.layers.int.get("rung")
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[tag] != keep], context="FACES")
        bm.to_mesh(me)
        bm.free()
        ob = bpy.data.objects.new(me.name, me)
        coll.objects.link(ob)
        out.append(ob)
    return out


def uv_mask(me, res, grow):
    """Texels covered by the mesh's UV triangles, grown by `grow` px (rows from v = 0)."""
    import numpy as np
    m = np.zeros((res, res), bool)
    uv = me.uv_layers.active.data
    for poly in me.polygons:
        t = np.array([tuple(uv[li].uv) for li in poly.loop_indices]) * res - 0.5
        x0, y0 = np.floor(t.min(0)).astype(int)
        x1, y1 = np.ceil(t.max(0)).astype(int)
        x0, y0, x1, y1 = max(x0, 0), max(y0, 0), min(x1, res - 1), min(y1, res - 1)
        xs, ys = np.meshgrid(np.arange(x0, x1 + 1), np.arange(y0, y1 + 1))
        (ax, ay), (bx, by), (cx, cy) = t[:3]
        d = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
        if abs(d) < 1e-12:
            continue
        l1 = ((by - cy) * (xs - cx) + (cx - bx) * (ys - cy)) / d
        l2 = ((cy - ay) * (xs - cx) + (ax - cx) * (ys - cy)) / d
        inside = (l1 >= -0.02) & (l2 >= -0.02) & (1 - l1 - l2 >= -0.02)
        m[y0:y1 + 1, x0:x1 + 1] |= inside
    for _ in range(grow):
        g = m.copy()
        g[1:] |= m[:-1]
        g[:-1] |= m[1:]
        g[:, 1:] |= m[:, :-1]
        g[:, :-1] |= m[:, 1:]
        m = g
    return m


def composite(mask, parts, suffixes):
    """T_SiegeLadder_<s>.png = the rungs' bake where mask, the rest's elsewhere."""
    import numpy as np
    res = mask.shape[0]
    for suf in suffixes:
        imgs = [bpy.data.images.load(os.path.join(TEX, f"T_{NAME}_{p}_{suf}.png")) for p in parts]
        a, b = (np.array(im.pixels[:], dtype=np.float32).reshape(res, res, 4) for im in imgs)
        out = np.where(mask[..., None], a, b)
        im = imgs[1]
        im.pixels.foreach_set(out.ravel())
        im.filepath_raw = os.path.join(TEX, f"T_{NAME}_{suf}.png")
        im.file_format = "PNG"
        im.save()
        for p in parts:
            os.remove(os.path.join(TEX, f"T_{NAME}_{p}_{suf}.png"))
        for i in imgs:
            bpy.data.images.remove(i)


def tris(me):
    return sum(len(p.vertices) - 2 for p in me.polygons)


def main():
    bt.wipe()
    high_c, game_c = bpy.data.collections.new("High"), bpy.data.collections.new("Game")
    bpy.context.scene.collection.children.link(high_c)
    bpy.context.scene.collection.children.link(game_c)
    mats = {
        "rail": wood_material("M_Rail", "Z", (0.27, 0.155, 0.068), (0.05, 0.036, 0.026)),
        "rung": wood_material("M_Rung", "X", (0.3, 0.18, 0.08), (0.06, 0.042, 0.03), rub=True),
        "peg": wood_material("M_Peg", "Y", (0.32, 0.2, 0.09), (0.1, 0.07, 0.045)),
        "end": end_material(), "rope": rope_material(), "iron": iron_material(),
    }
    highs = build_high(high_c, mats)

    atlas = Atlas()
    bm_low, bm_far = bmesh.new(), bmesh.new()
    uvl_of = {bm_low: bm_low.loops.layers.uv.new("UVMap"), bm_far: bm_far.loops.layers.uv.new("UVMap")}
    for bm in (bm_low, bm_far):
        bm.faces.layers.int.new("rung")
    build_game(bm_low, atlas, False)
    build_game(bm_far, atlas, True)
    scale = atlas.pack(gap=16 / RES)
    atlas.write(uvl_of)
    print(f"ATLAS {len(atlas.islands)} islands, {scale * RES:.0f} px/m")
    low_mat = bpy.data.materials.new("S_Wood")
    obs = {}
    for name, bm in (("SiegeLadder_Body", bm_low), ("SiegeLadder_Far", bm_far)):
        bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 4])
        me = bpy.data.meshes.new(name)
        bm.to_mesh(me)
        bm.free()
        me.materials.append(low_mat)
        me.shade_smooth()
        me.set_sharp_from_angle(angle=math.radians(66))  # 7- and 6-sided tubes stay smooth, caps sharp
        ob = bpy.data.objects.new(name, me)
        game_c.objects.link(ob)
        obs[name] = ob
    low, far = obs["SiegeLadder_Body"], obs["SiegeLadder_Far"]
    far.hide_render = True
    bpy.context.view_layer.update()

    import bake_maps
    # Rungs and the rest bake apart: the rail and its lashing run behind each rung (in its notch), so their bake rays
    # began inside the high rung and baked it from within (black, inverted patches beside every joint). The rest bakes
    # without the high rungs (behind a rung it sees the rail and the rope, as it is); the rungs with everything.
    rungs, rest = split_by_rung(low, game_c)
    for_rungs = [h for h in highs if h.name != "RopeOffRungsHigh"]
    for_rest = [h for h in highs if h.name not in ("RungsHigh", "RopeHigh")]  # (the rope's turns over the rungs left out)
    for target, his in ((rungs, for_rungs), (rest, for_rest)):
        res = bake_maps.run(low=target.name, high=[h.name for h in his], maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                            res=RES, samples=SAMPLES, margin_px=8, extrusion=0.022, out=TEX,
                            name=f"{NAME}_{target.name.rsplit('_', 1)[1]}", pack_orm=True)
        print("BAKE", target.name, res["ok"])
    composite(uv_mask(rungs.data, RES, 7), ["rungs", "rest"], ["BC", "N", "ORM", "AO"])
    for ob in (rungs, rest):
        me = ob.data
        bpy.data.objects.remove(ob, do_unlink=True)
        bpy.data.meshes.remove(me)
    for f in os.listdir(TEX):
        if f.startswith(f"T_{NAME}_") and f.endswith(("_R.png", "_M.png")):  # (packed into the ORM)
            os.remove(os.path.join(TEX, f))
    for ob in (low, far):
        ob.data.attributes.remove(ob.data.attributes["rung"])
    preview_material(low_mat)

    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.4
    game_c.objects.link(root)
    for ob in (low, far):
        ob.parent = root
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    print(f"STATS near_tris={tris(low.data)} far_tris={tris(far.data)} high_tris={sum(tris(h.data) for h in highs)}")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv:
        import export_asset
        out_dir = os.path.join(PROJECT, "Assets", "Models", "Props")
        r = export_asset.run(preset="unity", objects=[NAME], out=os.path.join(out_dir, f"{NAME}.fbx"),
                             set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", r.get("ok"), r.get("warnings"))
        for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
            shutil.copyfile(os.path.join(TEX, f"T_{NAME}_{src}.png"), os.path.join(out_dir, f"{NAME}_{dst}.png"))


main()
