"""Trampled soil for the Battle of Ages ground (Custom/StylizedTerrain, docs/MODELS.md "Земля").

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Terrain/GroundSoil.py -- [--res 2048] [--no-bake]

A seamless 2 m tile of trampled steppe earth, baked from the top: real 3D gravel (thousands of small pebbles, a few
stones), flattened straw and dead blades lying on a periodic procedural soil (compacted earth, dust on the raised
parts, clods, dried cracks in patches, grain), and living grass rosettes for a mask only. Every scattered thing
crossing a tile edge is repeated one tile over, and every procedural is evaluated on a 4D torus (x, y -> two circles),
so the tile wraps both ways.
Writes Art/Blender/Terrain/textures/T_Ground_* (raw bakes, preview) and the game's set in Assets/Resources/Terrain/:
  Ground_BaseColor.png  sRGB albedo (a little cavity shade baked in), alpha = height (0 low .. 1 high, linear)
  Ground_Normal.png     tangent-space normal, OpenGL (+Y = +v = world +Z in the game)
  Ground_ORM.png        R occlusion (cavities from the height), G roughness, B grass mask (0 bare; else the
                        rosette's priority: the shader shows blades whose mask is above the local trampling)
Blender axes: tile [0, T] x [0, T] at z = 0, +Z up; u = x / T, v = y / T.
"""
import math
import os
import random
import struct
import sys
import zlib

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
sys.path.insert(0, os.path.join(SKILLS, "blender-texture-baking", "scripts"))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers: mnode, ramp, mix, ramp_value)

TEX = os.path.join(HERE, "textures")
GAME = os.path.join(PROJECT, "Assets", "Resources", "Terrain")
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
T = 2.0                     # metres per tile
H_LO, H_HI = -0.008, 0.030  # height range written to the emit bake (m)


def wipe():
    for ob in list(bpy.data.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    for coll in (bpy.data.meshes, bpy.data.materials, bpy.data.images):
        for d in list(coll):
            coll.remove(d)


# ---------------------------------------------------------------- periodic helpers (Python side)
class Periodic:
    """A smooth periodic field on the tile: a few integer-frequency waves (0..1)."""

    def __init__(self, rnd, kmax=3, n=6):
        self.w = [(rnd.randint(-kmax, kmax), rnd.randint(-kmax, kmax), rnd.uniform(0, 2 * math.pi), rnd.uniform(0.5, 1))
                  for _ in range(n)]
        self.w = [w for w in self.w if w[0] or w[1]] or [(1, 0, 0.0, 1.0)]
        self.norm = sum(w[3] for w in self.w)

    def __call__(self, x, y):
        s = sum(a * math.cos(2 * math.pi * (kx * x + ky * y) / T + ph) for kx, ky, ph, a in self.w)
        return 0.5 + 0.5 * s / self.norm


def wrapped(x, y, reach):
    """Copies of a thing at (x, y) that touch the tile (itself and the ones a tile over)."""
    for dx in (-T, 0.0, T):
        for dy in (-T, 0.0, T):
            px, py = x + dx, y + dy
            if -reach <= px <= T + reach and -reach <= py <= T + reach:
                yield px, py


# ---------------------------------------------------------------- shader-node helpers (4D torus)
class Torus:
    """Node-tree helpers: procedural textures on the world (x, y) wrapped onto a 4D torus with period T."""

    def __init__(self, nt, z_into_w=0.0):
        self.nt = nt
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        sep = nt.nodes.new("ShaderNodeSeparateXYZ")
        nt.links.new(geo.outputs["Position"], sep.inputs[0])
        self.x, self.y, self.z = sep.outputs["X"], sep.outputs["Y"], sep.outputs["Z"]
        self.z_into_w = z_into_w

    def coords(self, r=1.0, warp=None, warp_amt=0.0):
        nt, m = self.nt, bt.mnode
        au = m(nt, "MULTIPLY", self.x, 2 * math.pi / T)
        av = m(nt, "MULTIPLY", self.y, 2 * math.pi / T)
        if warp is not None:
            au = m(nt, "ADD", au, m(nt, "MULTIPLY", m(nt, "SUBTRACT", warp[0], 0.5), warp_amt))
            av = m(nt, "ADD", av, m(nt, "MULTIPLY", m(nt, "SUBTRACT", warp[1], 0.5), warp_amt))
        c = nt.nodes.new("ShaderNodeCombineXYZ")
        nt.links.new(m(nt, "MULTIPLY", m(nt, "COSINE", au), r), c.inputs["X"])
        nt.links.new(m(nt, "MULTIPLY", m(nt, "SINE", au), r), c.inputs["Y"])
        nt.links.new(m(nt, "MULTIPLY", m(nt, "COSINE", av), r), c.inputs["Z"])
        w = m(nt, "MULTIPLY", m(nt, "SINE", av), r)
        if self.z_into_w:
            w = m(nt, "ADD", w, m(nt, "MULTIPLY", self.z, self.z_into_w))
        return c.outputs["Vector"], w

    @staticmethod
    def scale_for(size_m):
        """Noise scale for features of about size_m metres on the unit torus."""
        return T / (2 * math.pi * size_m)

    def noise(self, size_m, detail=3.0, rough=0.55, offset=0.0, warp=None, warp_amt=0.0, color=False):
        v, w = self.coords(warp=warp, warp_amt=warp_amt)
        n = self.nt.nodes.new("ShaderNodeTexNoise")
        n.noise_dimensions = "4D"
        self.nt.links.new(v, n.inputs["Vector"])
        self.nt.links.new(bt.mnode(self.nt, "ADD", w, offset) if offset else w, n.inputs["W"])
        n.inputs["Scale"].default_value = self.scale_for(size_m)
        n.inputs["Detail"].default_value = detail
        n.inputs["Roughness"].default_value = rough
        return n.outputs["Color"] if color else n.outputs["Fac"]

    def voronoi(self, size_m, feature="F1", rnd=1.0, offset=0.0, warp=None, warp_amt=0.0, out="Distance"):
        v, w = self.coords(warp=warp, warp_amt=warp_amt)
        n = self.nt.nodes.new("ShaderNodeTexVoronoi")
        n.voronoi_dimensions, n.feature = "4D", feature
        self.nt.links.new(v, n.inputs["Vector"])
        self.nt.links.new(bt.mnode(self.nt, "ADD", w, offset) if offset else w, n.inputs["W"])
        n.inputs["Scale"].default_value = self.scale_for(size_m)
        n.inputs["Randomness"].default_value = rnd
        return n.outputs[out]


def lin(c):
    """sRGB triple -> linear (Blender's colour inputs are scene-linear)."""
    return tuple(((x + 0.055) / 1.055) ** 2.4 if x > 0.04045 else x / 12.92 for x in c)


def principled(m):
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bsdf.inputs["Metallic"].default_value = 0.0
    return nt, bsdf


def emit_height(nt, bsdf, h_m):
    """Emission = height (H_LO..H_HI -> 0..1): the emit bake is the height map."""
    m = bt.mnode
    v = m(nt, "DIVIDE", m(nt, "SUBTRACT", h_m, H_LO), H_HI - H_LO, clamp=True)
    cc = nt.nodes.new("ShaderNodeCombineColor")
    for k in ("Red", "Green", "Blue"):
        nt.links.new(v, cc.inputs[k])
    nt.links.new(cc.outputs["Color"], next(s for s in bsdf.inputs if s.name == "Emission Color"))
    bsdf.inputs["Emission Strength"].default_value = 1.0


def soil_material():
    m = bpy.data.materials.new("M_Soil")
    nt, bsdf = principled(m)
    t, mn = Torus(nt), bt.mnode
    # height (mm): trampled hollows, clods, grain, dried cracks in patches
    hollow = t.noise(0.30, 3.0, 0.5)
    scuff = t.noise(0.08, 2.0, 0.5, offset=3.1)
    clod_d = t.voronoi(0.014, offset=5.7)
    clod_mask = bt.ramp_value(nt, t.noise(0.25, 2.0, 0.5, offset=8.2), 0.45, 0.65)
    clods = mn(nt, "MULTIPLY", bt.ramp_value(nt, mn(nt, "SUBTRACT", 1.0, clod_d), 0.62, 0.82), clod_mask)
    grain = t.noise(0.0025, 2.0, 0.6, offset=1.3)
    warp_c = t.noise(0.12, 2.0, 0.5, offset=11.0, color=True)
    wsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(warp_c, wsep.inputs[0])
    crack_edge = t.voronoi(0.16, "DISTANCE_TO_EDGE", offset=13.0, warp=(wsep.outputs["Red"], wsep.outputs["Green"]),
                           warp_amt=0.25)
    crack_fine = t.voronoi(0.05, "DISTANCE_TO_EDGE", offset=17.0, warp=(wsep.outputs["Green"], wsep.outputs["Blue"]),
                           warp_amt=0.12)
    crack_zone = bt.ramp_value(nt, t.noise(0.45, 2.0, 0.5, offset=21.0), 0.50, 0.62)
    crack = mn(nt, "MAXIMUM", mn(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, crack_edge, 0.0, 0.035)),
               mn(nt, "MULTIPLY", mn(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, crack_fine, 0.0, 0.045)), 0.55))
    crack = mn(nt, "MULTIPLY", crack, crack_zone)
    h_mm = mn(nt, "ADD", mn(nt, "MULTIPLY", hollow, 7.0), mn(nt, "MULTIPLY", scuff, 2.0))
    h_mm = mn(nt, "ADD", h_mm, mn(nt, "MULTIPLY", clods, 2.2))
    h_mm = mn(nt, "ADD", h_mm, mn(nt, "MULTIPLY", grain, 0.7))
    h_mm = mn(nt, "SUBTRACT", h_mm, mn(nt, "MULTIPLY", crack, 4.5))
    h_mm = mn(nt, "SUBTRACT", h_mm, 5.0)  # mean about 0
    bump = nt.nodes.new("ShaderNodeBump")
    bump.inputs["Strength"].default_value = 1.0
    bump.inputs["Distance"].default_value = 0.001
    nt.links.new(h_mm, bump.inputs["Height"])
    nt.links.new(bump.outputs["Normal"], bsdf.inputs["Normal"])
    emit_height(nt, bsdf, mn(nt, "MULTIPLY", h_mm, 0.001))
    # colour: compacted earth with dusty raised parts, darker moister hollows, clods a little redder, specks, cracks
    big = t.noise(0.55, 2.0, 0.5, offset=25.0)
    col = bt.ramp(nt, big, [(0.30, lin((0.33, 0.27, 0.20))), (0.70, lin((0.44, 0.37, 0.28)))])
    dust = bt.ramp_value(nt, hollow, 0.45, 0.72)
    col = bt.mix(nt, col, lin((0.56, 0.50, 0.41)), mn(nt, "MULTIPLY", dust, 0.55))
    damp = mn(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, hollow, 0.22, 0.45))
    col = bt.mix(nt, col, lin((0.25, 0.20, 0.15)), mn(nt, "MULTIPLY", damp, 0.6))
    col = bt.mix(nt, col, lin((0.40, 0.29, 0.20)), mn(nt, "MULTIPLY", clods, 0.5))
    fine = t.noise(0.006, 3.0, 0.6, offset=29.0)
    col = bt.mix(nt, col, bt.ramp(nt, fine, [(0.3, 0.82), (0.7, 1.12)]), 1.0, "MULTIPLY")
    speck_d = t.voronoi(0.02, offset=33.0)
    speck = mn(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, speck_d, 0.06, 0.12))
    col = bt.mix(nt, col, lin((0.12, 0.09, 0.06)), mn(nt, "MULTIPLY", speck, 0.8))
    light_speck = mn(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, t.voronoi(0.012, offset=37.0), 0.05, 0.10))
    col = bt.mix(nt, col, lin((0.66, 0.62, 0.55)), mn(nt, "MULTIPLY", light_speck, 0.6))
    col = bt.mix(nt, col, lin((0.15, 0.115, 0.085)), mn(nt, "MULTIPLY", crack, 0.9))
    nt.links.new(col, bsdf.inputs["Base Color"])
    rough = mn(nt, "ADD", 0.86, mn(nt, "MULTIPLY", crack, 0.1))
    nt.links.new(mn(nt, "SUBTRACT", rough, mn(nt, "MULTIPLY", dust, 0.06)), bsdf.inputs["Roughness"])
    return m


def attr(nt, name, out="Color"):
    a = nt.nodes.new("ShaderNodeAttribute")
    a.attribute_type, a.attribute_name = "GEOMETRY", name
    return a.outputs[out]


def pebble_material():
    m = bpy.data.materials.new("M_Pebble")
    nt, bsdf = principled(m)
    t, mn = Torus(nt, z_into_w=40.0), bt.mnode
    col = attr(nt, "pcol")
    mottle = t.noise(0.004, 4.0, 0.6, offset=41.0)
    col = bt.mix(nt, col, bt.ramp(nt, mottle, [(0.3, 0.78), (0.7, 1.15)]), 1.0, "MULTIPLY")
    vein = mn(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, t.voronoi(0.006, "DISTANCE_TO_EDGE", offset=43.0), 0.0, 0.03))
    col = bt.mix(nt, col, lin((0.62, 0.60, 0.56)), mn(nt, "MULTIPLY", vein, 0.25))
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    nsep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Normal"], nsep.inputs[0])
    top = bt.ramp_value(nt, nsep.outputs["Z"], 0.55, 0.95)
    col = bt.mix(nt, col, lin((0.52, 0.46, 0.38)), mn(nt, "MULTIPLY", top, 0.28))  # dust on top
    low = mn(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, t.z, 0.0, 0.004))
    col = bt.mix(nt, col, lin((0.30, 0.24, 0.18)), mn(nt, "MULTIPLY", low, 0.7))   # soil round the foot
    nt.links.new(col, bsdf.inputs["Base Color"])
    rsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(attr(nt, "pcol"), rsep.inputs[0])
    a = attr(nt, "pcol", "Alpha")
    nt.links.new(mn(nt, "ADD", 0.50, mn(nt, "MULTIPLY", a, 0.25)), bsdf.inputs["Roughness"])
    emit_height(nt, bsdf, t.z)
    return m


def straw_material():
    m = bpy.data.materials.new("M_Straw")
    nt, bsdf = principled(m)
    t, mn = Torus(nt), bt.mnode
    col = attr(nt, "scol")
    streak = t.noise(0.003, 2.0, 0.5, offset=51.0)
    col = bt.mix(nt, col, bt.ramp(nt, streak, [(0.3, 0.85), (0.7, 1.1)]), 1.0, "MULTIPLY")
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.72
    emit_height(nt, bsdf, t.z)
    return m


def flat_emit_material(name, value_attr=None, value=0.0):
    m = bpy.data.materials.new(name)
    nt, bsdf = principled(m)
    bsdf.inputs["Base Color"].default_value = (0, 0, 0, 1)
    em = next(s for s in bsdf.inputs if s.name == "Emission Color")
    if value_attr:
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        nt.links.new(attr(nt, value_attr), sep.inputs[0])
        cc = nt.nodes.new("ShaderNodeCombineColor")
        for k in ("Red", "Green", "Blue"):
            nt.links.new(sep.outputs["Red"], cc.inputs[k])
        nt.links.new(cc.outputs["Color"], em)
    else:
        em.default_value = (value, value, value, 1)
    bsdf.inputs["Emission Strength"].default_value = 1.0
    return m


# ---------------------------------------------------------------- geometry
PEBBLE_COLS = [  # (sRGB, weight): granite greys, limestone, sandstone, iron-red, dark basalt, quartz
    ((0.47, 0.46, 0.44), 3.0), ((0.58, 0.56, 0.51), 2.0), ((0.55, 0.47, 0.36), 2.0),
    ((0.50, 0.37, 0.28), 1.2), ((0.27, 0.26, 0.25), 1.2), ((0.72, 0.70, 0.66), 0.5),
]


def pick_col(rnd):
    tot = sum(w for _, w in PEBBLE_COLS)
    r = rnd.uniform(0, tot)
    for c, w in PEBBLE_COLS:
        r -= w
        if r <= 0:
            break
    k = rnd.uniform(0.82, 1.12)
    return tuple(min(1.0, x * k) for x in lin(c))


def build_pebbles(rnd, gravel_field):
    bm = bmesh.new()
    pcol = bm.verts.layers.float_color.new("pcol")
    placed = []  # (x, y, r) of medium+ stones, for spacing

    def free(x, y, r):
        for px, py, pr in placed:
            dx = (x - px + T / 2) % T - T / 2
            dy = (y - py + T / 2) % T - T / 2
            if dx * dx + dy * dy < (r + pr) ** 2:
                return False
        return True

    count = 0
    # (how many, radius range m, flatness, subdivisions, how strongly clustered)
    for n, (r0, r1), (f0, f1), sub, clump in ((5, (0.025, 0.045), (0.40, 0.55), 4, 0.0),
                                                (45, (0.010, 0.022), (0.45, 0.65), 3, 0.5),
                                                (520, (0.005, 0.010), (0.50, 0.75), 3, 1.0),
                                                (2600, (0.0022, 0.005), (0.55, 0.85), 2, 1.5)):
        made = 0
        tries = 0
        while made < n and tries < n * 40:
            tries += 1
            x, y = rnd.uniform(0, T), rnd.uniform(0, T)
            if rnd.random() > gravel_field(x, y) ** (1 + clump * 1.5) * 1.4:
                continue
            r = rnd.uniform(r0, r1) * (1 if rnd.random() > 0.1 else 0.7)
            if sub >= 3 and not free(x, y, r * 0.9):
                continue
            if sub >= 3:
                placed.append((x, y, r))
            made += 1
            col = pick_col(rnd) + (rnd.random(),)
            flat = rnd.uniform(f0, f1)
            ax = rnd.uniform(0.7, 1.0)
            rot = Matrix.Rotation(rnd.uniform(0, 2 * math.pi), 4, "Z") @ Matrix.Rotation(rnd.uniform(-0.25, 0.25), 4, "X")
            sink = rnd.uniform(-0.55, 0.05) * r * flat
            seed = Vector((rnd.uniform(-99, 99), rnd.uniform(-99, 99), rnd.uniform(-99, 99)))
            for px, py in wrapped(x, y, r * 1.3):
                ret = bmesh.ops.create_icosphere(bm, subdivisions=sub, radius=1.0, matrix=Matrix(), calc_uvs=False)
                for v in ret["verts"]:
                    p = v.co.copy()
                    d = 1.0 + 0.16 * noise.noise(p * 1.3 + seed) + 0.05 * noise.noise(p * 3.7 + seed)
                    p = p * d
                    p = Vector((p.x * r, p.y * r * ax, p.z * r * flat))
                    p = rot @ p
                    v.co = Vector((px + p.x, py + p.y, sink + p.z))
                    v[pcol] = col
                count += 1
    me = bpy.data.meshes.new("Pebbles")
    bm.to_mesh(me)
    bm.free()
    for p in me.polygons:
        p.use_smooth = True
    ob = bpy.data.objects.new("Pebbles", me)
    bpy.context.scene.collection.objects.link(ob)
    print("PEBBLES", count, "copies,", len(me.polygons), "faces")
    return ob


def strip(bm, layer, value, pts, widths, lifts):
    """A flat ribbon along pts (2D) with the given half-widths and heights; faces up."""
    left, right = [], []
    for i, (p, w, z) in enumerate(zip(pts, widths, lifts)):
        a = pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]
        a.normalize()
        s = Vector((-a.y, a.x))
        left.append(bm.verts.new((p.x + s.x * w, p.y + s.y * w, z)))
        right.append(bm.verts.new((p.x - s.x * w, p.y - s.y * w, z)))
    for v in left + right:
        v[layer] = value
    for i in range(len(pts) - 1):
        f = bm.faces.new((left[i], right[i], right[i + 1], left[i + 1]))
        f.normal_update()
        if f.normal.z < 0:
            f.normal_flip()
        f.smooth = True


def blade_pts(rnd, x, y, ang, length, segs, bend):
    pts = []
    for k in range(segs + 1):
        t = k / segs
        a = ang + bend * t * t
        pts.append(Vector((x + math.cos(a) * length * t, y + math.sin(a) * length * t)))
    # (a bent blade: integrate the turning direction instead of a straight ray)
    p = Vector((x, y))
    pts = [p.copy()]
    for k in range(segs):
        t = (k + 0.5) / segs
        a = ang + bend * t
        p = p + Vector((math.cos(a), math.sin(a))) * length / segs
        pts.append(p.copy())
    return pts


def build_straw(rnd, tuft_field):
    bm = bmesh.new()
    scol = bm.verts.layers.float_color.new("scol")
    straw_cols = [lin(c) for c in ((0.66, 0.57, 0.36), (0.58, 0.52, 0.40), (0.48, 0.42, 0.33), (0.36, 0.30, 0.22),
                                   (0.70, 0.64, 0.48))]
    n = 0
    while n < 420:
        x, y = rnd.uniform(0, T), rnd.uniform(0, T)
        if rnd.random() > 0.25 + 0.75 * tuft_field(x, y):
            continue
        n += 1
        length = rnd.uniform(0.02, 0.075) * (0.5 if rnd.random() < 0.3 else 1.0)
        ang = rnd.uniform(0, 2 * math.pi)
        segs = 6
        c = rnd.choice(straw_cols)
        k = rnd.uniform(0.85, 1.1)
        col = tuple(min(1.0, v * k) for v in c) + (1.0,)
        w = rnd.uniform(0.0008, 0.0016)
        z0 = rnd.uniform(0.0003, 0.0015)
        arch = rnd.uniform(0.0, 0.003)
        for px, py in wrapped(x, y, length + 0.01):
            pts = blade_pts(rnd, px, py, ang, length, segs, rnd.uniform(-0.5, 0.5))
            widths = [w * (1.0 if i < segs else 0.6) for i in range(segs + 1)]
            lifts = [z0 + arch * math.sin(math.pi * i / segs) for i in range(segs + 1)]
            strip(bm, scol, col, pts, widths, lifts)
    me = bpy.data.meshes.new("Straw")
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new("Straw", me)
    bpy.context.scene.collection.objects.link(ob)
    print("STRAW", len(me.polygons), "faces")
    return ob


def build_blades(rnd, tuft_field):
    """Living grass rosettes (mask only): a tuft of blades radiating from a centre, priority per tuft."""
    bm = bmesh.new()
    prio = bm.verts.layers.float_color.new("prio")
    tufts = 0
    while tufts < 170:
        x, y = rnd.uniform(0, T), rnd.uniform(0, T)
        f = tuft_field(x, y)
        if rnd.random() > 0.15 + 0.85 * f:
            continue
        tufts += 1
        # high priority (shown even where the ground is fairly trampled) for big tufts in grassy parts
        p = min(1.0, max(0.04, 0.25 * rnd.random() + 0.75 * f * rnd.uniform(0.6, 1.0)))
        nblades = int(8 + 26 * p * rnd.uniform(0.6, 1.0))
        reach = 0.03 + 0.07 * p
        for _ in range(nblades):
            ang = rnd.uniform(0, 2 * math.pi)
            length = reach * rnd.uniform(0.45, 1.0)
            r0 = rnd.uniform(0.0, 0.012)
            sx, sy = x + math.cos(ang) * r0, y + math.sin(ang) * r0
            w = rnd.uniform(0.0012, 0.0024)
            val = (p * rnd.uniform(0.9, 1.0),) * 3 + (1.0,)
            bend = rnd.uniform(-0.6, 0.6)
            for px, py in wrapped(sx, sy, length + 0.01):
                pts = blade_pts(rnd, px, py, ang, length, 5, bend)
                widths = [w * (1.0 - 0.85 * (i / 5) ** 1.5) for i in range(6)]
                lifts = [0.004 + 0.003 * (1 - i / 5) for i in range(6)]
                strip(bm, prio, val, pts, widths, lifts)
    me = bpy.data.meshes.new("Blades")
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new("Blades", me)
    bpy.context.scene.collection.objects.link(ob)
    print("BLADES", tufts, "tufts,", len(me.polygons), "faces")
    return ob


def plane(name, lo, hi, z=0.0, uv=False):
    me = bpy.data.meshes.new(name)
    me.from_pydata([(lo, lo, z), (hi, lo, z), (hi, hi, z), (lo, hi, z)], [], [(0, 1, 2, 3)])
    if uv:
        layer = me.uv_layers.new(name="UVMap")
        for li, (u, v) in zip(range(4), ((0, 0), (1, 0), (1, 1), (0, 1))):
            layer.data[li].uv = (u, v)
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


# ---------------------------------------------------------------- post-processing (numpy, periodic)
def load_px(path):
    im = bpy.data.images.load(path)
    im.colorspace_settings.name = "Non-Color"  # raw stored values
    a = np.array(im.pixels[:], np.float32).reshape(im.size[1], im.size[0], 4)
    bpy.data.images.remove(im)
    return a


def to_lin(x):
    return np.where(x <= 0.04045, x / 12.92, ((x + 0.055) / 1.055) ** 2.4)


def to_srgb(x):
    x = np.clip(x, 0, 1)
    return np.where(x <= 0.0031308, x * 12.92, 1.055 * x ** (1 / 2.4) - 0.055)


def blur(h, sigma_px):
    """Periodic gaussian blur (FFT: the tile wraps)."""
    n = h.shape[0]
    f = np.fft.fftfreq(n)
    g = np.exp(-2 * (math.pi * sigma_px) ** 2 * (f[:, None] ** 2 + f[None, :] ** 2))
    return np.real(np.fft.ifft2(np.fft.fft2(h) * g))


def write_png(path, rgba8):
    """8-bit RGB(A) PNG writer (rows top first): exact values, no colour management on the way out."""
    h, w, c = rgba8.shape
    raw = b"".join(b"\x00" + rgba8[y].tobytes() for y in range(h))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    color_type = 6 if c == 4 else 2
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, color_type, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b"")
    with open(path, "wb") as f:
        f.write(png)


def q8(x):
    return (np.clip(x, 0, 1) * 255 + 0.5).astype(np.uint8)


def finish(maps, mask_path):
    bc = load_px(maps["basecolor"])[..., :3]            # sRGB-encoded
    nrm = load_px(maps["normal"])[..., :3]
    rough = load_px(maps["roughness"])[..., 0]
    h = to_lin(load_px(maps["emit"])[..., 0])           # the emit image was sRGB: decode to the linear height
    mask = to_lin(load_px(mask_path)[..., 0])
    res = h.shape[0]
    px_m = res / T                                       # pixels per metre
    hm = H_LO + h * (H_HI - H_LO)                        # metres
    # cavities: how far below its surroundings each pixel lies, at three scales (pebble feet, cracks, hollows)
    cav = (np.clip((blur(hm, 0.002 * px_m) - hm) / 0.0015, 0, 1) * 0.35
           + np.clip((blur(hm, 0.008 * px_m) - hm) / 0.004, 0, 1) * 0.40
           + np.clip((blur(hm, 0.04 * px_m) - hm) / 0.006, 0, 1) * 0.25)
    ao = np.clip(1.0 - cav, 0.3, 1.0)
    # a little of the shade into the albedo too (direct sun ignores the occlusion map)
    bc_l = to_lin(bc) * (0.55 + 0.45 * ao[..., None])
    # a dustier, greyer brown (fully saturated it read terracotta under the warm sun)
    luma = (bc_l * np.array([0.2126, 0.7152, 0.0722])).sum(-1, keepdims=True)
    bc_l = luma + (bc_l - luma) * 0.78
    hn = (h - np.percentile(h, 0.5)) / max(1e-4, np.percentile(h, 99.5) - np.percentile(h, 0.5))
    os.makedirs(GAME, exist_ok=True)
    flip = slice(None, None, -1)  # Blender rows start at the bottom
    write_png(os.path.join(GAME, "Ground_BaseColor.png"),
              q8(np.dstack([to_srgb(bc_l), np.clip(hn, 0, 1)]))[flip])
    write_png(os.path.join(GAME, "Ground_Normal.png"), q8(nrm)[flip])
    write_png(os.path.join(GAME, "Ground_ORM.png"), q8(np.dstack([ao, rough, np.clip(mask, 0, 1)]))[flip])
    # preview: 2 x 2 tiles lit from the low sun (seams would show as lines)
    n = nrm * 2 - 1
    sun = np.array([-0.55, 0.35, 0.76])
    lit = np.clip((n * sun).sum(-1), 0, 1)[..., None] * 0.85 + 0.25 * ao[..., None]
    green = np.array(lin((0.36, 0.50, 0.20)))
    grass = (mask[..., None] > 0.55) * 1.0
    prev = to_srgb((bc_l * (1 - grass) + green * grass) * lit * 2.2)
    prev = np.tile(prev, (2, 2, 1))[::2, ::2]
    write_png(os.path.join(TEX, "T_Ground_preview.png"), q8(prev)[flip])
    print("STATS height mm", float(hm.min() * 1000), float(hm.max() * 1000), "ao mean", float(ao.mean()),
          "albedo mean (lin)", bc_l.reshape(-1, 3).mean(0).round(3).tolist(), "mask>0", float((mask > 0.02).mean()))


def main():
    import bake_maps
    wipe()
    os.makedirs(TEX, exist_ok=True)
    rnd = random.Random(20261127)
    gravel = Periodic(rnd, kmax=3, n=7)
    tuft = Periodic(rnd, kmax=2, n=5)
    low = plane("GroundTile", 0.0, T, 0.0, uv=True)
    soil = plane("Soil", -0.2, T + 0.2, 0.0)
    soil.data.materials.append(soil_material())
    peb = build_pebbles(rnd, gravel)
    peb.data.materials.append(pebble_material())
    straw = build_straw(rnd, tuft)
    straw.data.materials.append(straw_material())
    blades = build_blades(rnd, tuft)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "GroundSoil.blend"))
    if "--no-bake" in argv:
        return
    if "--finish-only" in argv:  # post-processing of the bakes already on disk
        maps = {k: os.path.join(TEX, f"T_Ground_{v}.png") for k, v in
                (("basecolor", "BC"), ("roughness", "R"), ("normal", "N"), ("emit", "E"))}
        finish(maps, os.path.join(TEX, "T_GroundMask_E.png"))
        return
    blades.hide_render = True
    r = bake_maps.run(low="GroundTile", high=["Soil", "Pebbles", "Straw"],
                      maps=["basecolor", "roughness", "normal", "emit"], res=RES, samples=16, margin_px=0,
                      extrusion=0.06, out=TEX, name="Ground")
    print("BAKE", r)
    # mask pass: the rosettes emit their priority, everything else black
    blades.hide_render = False
    black = flat_emit_material("M_Black")
    keep = {o.name: list(o.data.materials) for o in (soil, peb, straw)}
    for o in (soil, peb, straw):
        o.data.materials.clear()
        o.data.materials.append(black)
    blades.data.materials.append(flat_emit_material("M_BladeMask", value_attr="prio"))
    rm = bake_maps.run(low="GroundTile", high=["Soil", "Pebbles", "Straw", "Blades"], maps=["emit"], res=RES,
                       samples=4, margin_px=0, extrusion=0.06, out=TEX, name="GroundMask")
    print("BAKE MASK", rm)
    for o in (soil, peb, straw):
        o.data.materials.clear()
        for mat in keep[o.name]:
            o.data.materials.append(mat)
    finish(r["maps"], rm["maps"]["emit"])
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "GroundSoil.blend"))


if __name__ == "__main__":
    main()
