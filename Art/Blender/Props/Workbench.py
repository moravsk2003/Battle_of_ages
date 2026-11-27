"""Smith's workbench for Battle of Ages (docs/MODELS.md §4.2): a detailed high model baked onto a light game mesh.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/Workbench.py -- [--res 2048] [--samples 64]
      [--no-bake] [--no-export]
Writes textures/T_Workbench_*.png, Workbench.blend, Assets/Models/Props/Workbench.fbx and the three game textures
(Workbench_BaseColor/_Normal/_ORM.png) beside it.

The design, sizes and places of the code-built bench it replaces (Utils/WorkbenchBuilder, ~2.8 x 1.3 m, front = +Z in
the game): a heavy oak bench of three thick planks on chamfered legs with aprons, stretchers and a lower shelf (bar
stock, a crate of nails), a back board on two posts with a peg rail of hanging tools (tongs, two hammers, a saw, a file
and a rasp, horseshoes on nails), a leg vise with its screw and tommy bar on the front right; beside it an anvil on an
elm stump and a quench bucket; a grindstone with a crank and a trough of water on the top's back right corner, a hammer,
ingots, a whetstone, punches and a blade being forged on the top.

Everything is placed in Unity coordinates (the numbers of WorkbenchBuilder) and turned into Blender's by
Unity (x, y, z) = Blender (-x, -z, y): pieces are built in their own Unity-local frame and mirrored back, so no object
carries a mirrored matrix. Blender: front = -Y, up = +Z, 1 unit = 1 m, the root at the origin on the ground.
High: separate planks (grain along each), chamfers, dowels, nails, forged iron with scale and worn bright faces, rust,
soot, char marks on the top. Low (~1.3k triangles): Workbench_Body; distant: Workbench_Far (~200 triangles, built by
hand, its UVs taken face by face from the body's).
"""
import math
import os
import random
import shutil
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, geometry, noise
from mathutils.bvhtree import BVHTree

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
for sub in ("blender-texture-baking", "blender-export-pipelines"):
    sys.path.insert(0, os.path.join(SKILLS, sub, "scripts"))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers: mnode, ramp, mix, ramp_value, wipe)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
TEX = os.path.join(HERE, "textures")
NAME = "Workbench"
rng = random.Random(777)

TOPY, TOPT, HW, HD = 0.95, 0.09, 1.4, 0.62    # as WorkbenchBuilder
TOP = TOPY + TOPT                               # the working surface
LEGX, LEGZ = HW - 0.16, HD - 0.12
BOARD_Z = -HD + 0.03                            # back board centre (its face at BOARD_FACE)
BOARD_FACE = BOARD_Z + 0.0175
PEG_Y = 1.62
VISE_X, VISE_Z = HW - 0.32, HD + 0.06
STUMP = Vector((-HW - 0.75, 0.0, 0.15))
STUMP_H = 0.57
ANVIL_K = 1.35
BUCKET = Vector((-HW - 0.55, 0.0, -0.55))
GRIND = Vector((HW - 0.42, TOP, -0.3))

# ---------------------------------------------------------------- Unity frame -> Blender
MU = Matrix(((-1, 0, 0, 0), (0, 0, -1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
MUI = MU.inverted()


def R(deg, axis):
    return Matrix.Rotation(math.radians(deg), 4, axis)


def ue(x=0.0, y=0.0, z=0.0):
    """Unity's Quaternion.Euler as a matrix in Unity coordinates (z, then x, then y)."""
    return R(y, "Y") @ R(x, "X") @ R(z, "Z")


def T(pos, rot=None):
    m = Matrix.Translation(Vector(pos))
    return m @ rot if rot is not None else m


def frame(xd, yd, pos):
    """Unity-space matrix: local x along xd, local y along yd (made perpendicular), z = x cross y."""
    x = Vector(xd).normalized()
    y = Vector(yd)
    y = (y - x * y.dot(x)).normalized()
    m = Matrix((x, y, x.cross(y))).transposed().to_4x4()
    m.translation = Vector(pos)
    return m


def to_blender(bm):
    """A piece built in Unity-local coordinates -> Blender-local (mirror, then the winding put back)."""
    bm.transform(MU)
    bmesh.ops.reverse_faces(bm, faces=list(bm.faces))
    return bm


# ---------------------------------------------------------------- pieces (Unity-local)
def bm_box(sx, sy, sz, bevel=0.0, segs=1, drop=()):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector((v.co.x * sx, v.co.y * sy, v.co.z * sz))
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=segs, profile=0.5, affect="EDGES",
                        clamp_overlap=True)
    if drop:
        bm.normal_update()
        kill = [f for f in bm.faces if any(f.normal.dot(Vector(d)) > 0.99 for d in drop)]
        bmesh.ops.delete(bm, geom=kill, context="FACES")
    return bm


def bm_lathe(profile, segs, closed=False, phase=0.0, rfun=None):
    """Around local +Y; profile (r, y) counter-clockwise in the (r, y) half plane gives outward faces. r = 0 -> a pole.
    rfun(angle, y, r) -> r lets the surface be lumpy."""
    bm = bmesh.new()
    rings = []
    for r, y in profile:
        if r < 1e-7:
            rings.append([bm.verts.new((0.0, y, 0.0))] * segs)
            continue
        ring = []
        for k in range(segs):
            a = phase + 2 * math.pi * k / segs
            rr = rfun(a, y, r) if rfun else r
            ring.append(bm.verts.new((rr * math.cos(a), y, rr * math.sin(a))))
        rings.append(ring)
    pairs = list(zip(rings, rings[1:])) + ([(rings[-1], rings[0])] if closed else [])
    for a, b in pairs:
        for k in range(segs):
            j = (k + 1) % segs
            quad = [a[k], b[k], b[j], a[j]]
            uniq = []
            for v in quad:
                if v not in uniq:
                    uniq.append(v)
            if len(uniq) >= 3:
                bm.faces.new(uniq)
    return bm


def bm_loft(rings, cap0=True, cap1=True):
    """Rings of equal length (each counter-clockwise looking along the loft); closed ends -> normals recalculated."""
    bm = bmesh.new()
    vs = [[bm.verts.new(p) for p in ring] for ring in rings]
    n = len(rings[0])
    for a, b in zip(vs, vs[1:]):
        for i in range(n):
            j = (i + 1) % n
            bm.faces.new((a[i], a[j], b[j], b[i]))
    if cap0:
        bm.faces.new(vs[0][::-1])
    if cap1:
        bm.faces.new(vs[-1])
    if cap0 and cap1:
        bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def bm_prism_xy(points, depth):
    """A polygon in the local XY plane extruded along Z (centred), closed."""
    bm = bmesh.new()
    front = [bm.verts.new((x, y, -depth / 2)) for x, y in points]
    back = [bm.verts.new((x, y, depth / 2)) for x, y in points]
    n = len(points)
    bm.faces.new(front[::-1])
    bm.faces.new(back)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((front[i], front[j], back[j], back[i]))
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def rect_ring(cx, y0, y1, z0, z1):
    """A rectangle across local X at x = cx (for lofts along X): counter-clockwise looking along +X."""
    return [Vector((cx, y0, z0)), Vector((cx, y0, z1)), Vector((cx, y1, z1)), Vector((cx, y1, z0))]


def cyl(r, length, segs=8, r1=None):
    """Closed cylinder along local +Y from 0 to length."""
    r1 = r if r1 is None else r1
    return bm_lathe([(0, 0), (r, 0), (r1, length), (0, length)], segs)


# ---------------------------------------------------------------- collections and objects
HIGH = []


def collection(name):
    c = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(c)
    return c


def hi(name, bm, Tu, mat):
    """A high piece: Unity-local mesh bm placed by the Unity matrix Tu (its own object: grain and tint per piece)."""
    to_blender(bm)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.shade_smooth()
    me.set_sharp_from_angle(angle=math.radians(35))
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    ob.matrix_world = MU @ Tu @ MUI
    HIGH_C.objects.link(ob)
    HIGH.append(ob)
    return ob


def wood_box(name, centre, size, mat, rot=None, bevel=0.006, segs=2):
    """A wooden box whose longest side becomes the object's local X (the grain runs along it)."""
    k = max(range(3), key=lambda i: size[i])
    if k == 1:
        Q, s = ue(0, 0, 90), (size[1], size[0], size[2])
    elif k == 2:
        Q, s = ue(0, -90, 0), (size[2], size[1], size[0])
    else:
        Q, s = Matrix(), tuple(size)
    return hi(name, bm_box(*s, bevel=bevel, segs=segs), T(centre, rot if rot is not None else Matrix()) @ Q, mat)


class Acc:
    """Collects Unity-local pieces, each placed by a Unity matrix, into one Blender-space mesh."""

    def __init__(self):
        self.bm = bmesh.new()
        self.tag = self.bm.faces.layers.int.new("small")
        self.small = False  # pieces added while set are tagged: left out when the far mesh looks for its UVs

    def add(self, piece, Tu=Matrix()):
        piece.transform(Tu)
        to_blender(piece)
        me = bpy.data.meshes.new("_t")
        piece.to_mesh(me)
        piece.free()
        n0 = len(self.bm.faces)
        self.bm.from_mesh(me)
        bpy.data.meshes.remove(me)
        self.bm.faces.ensure_lookup_table()
        for i in range(n0, len(self.bm.faces)):
            self.bm.faces[i][self.tag] = 1 if self.small else 0

    def obj(self, name, coll, mat):
        me = bpy.data.meshes.new(name)
        self.bm.to_mesh(me)
        self.bm.free()
        me.shade_smooth()
        me.materials.append(mat)
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        return ob


# ---------------------------------------------------------------- materials (Cycles procedurals, baked)
def new_mat(name):
    m = bpy.data.materials.new(name)
    nt = m.node_tree
    return m, nt, next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")


def tex_noise(nt, vec, scale, detail=4.0, rough=0.55):
    n = nt.nodes.new("ShaderNodeTexNoise")
    if vec is not None:
        nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail
    n.inputs["Roughness"].default_value = rough
    return n.outputs["Fac"]


def mapping(nt, vec, scale, rot=(0.0, 0.0, 0.0)):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Scale"].default_value = scale
    m.inputs["Rotation"].default_value = rot
    nt.links.new(vec, m.inputs["Vector"])
    return m.outputs["Vector"]


def vadd(nt, a, b):
    n = nt.nodes.new("ShaderNodeVectorMath")
    n.operation = "ADD"
    nt.links.new(a, n.inputs[0])
    if hasattr(b, "is_output"):
        nt.links.new(b, n.inputs[1])
    else:
        n.inputs[1].default_value = b
    return n.outputs["Vector"]


def ao(nt, dist):
    n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    n.samples = 16
    n.inputs["Distance"].default_value = dist
    return n.outputs["AO"]


def edge_mask(nt, radius, gain):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    bev = nt.nodes.new("ShaderNodeBevel")
    bev.samples = 8
    bev.inputs["Radius"].default_value = radius
    dot = nt.nodes.new("ShaderNodeVectorMath")
    dot.operation = "DOT_PRODUCT"
    nt.links.new(bev.outputs["Normal"], dot.inputs[0])
    nt.links.new(geo.outputs["Normal"], dot.inputs[1])
    return bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, dot.outputs["Value"]), gain, clamp=True)


def geo_out(nt, what, comp):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs[what], sep.inputs[0])
    return sep.outputs[comp]


def bump(nt, bsdf, h, strength, dist):
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = strength
    b.inputs["Distance"].default_value = dist
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def soot(nt, col, p, amount):
    """Smithy soot: a grey-black film in blotches."""
    if amount <= 0:
        return col
    s = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, tex_noise(nt, p, 2.2, 4.0), 0.4, 0.75), amount)
    return bt.mix(nt, col, (0.018, 0.016, 0.015), s)


def wood_material(name, axis="X", lo=(0.085, 0.044, 0.019), hi_=(0.17, 0.092, 0.040), top=False, soot_amt=0.18):
    """Oak: growth rings along the piece (object X, or Z for turned parts), per-piece tint, pores, knots,
    weathering (grey on top, damp near the ground), worn light edges, grime in seams; top=True adds char marks from
    hot iron, knife scratches and hammer dents (the bench top)."""
    m, nt, bsdf = new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    info = nt.nodes.new("ShaderNodeObjectInfo")
    rnd = info.outputs["Random"]
    off = nt.nodes.new("ShaderNodeCombineXYZ")
    nt.links.new(bt.mnode(nt, "MULTIPLY", rnd, 3.1), off.inputs["X"])
    nt.links.new(bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", rnd, 0.24), 0.10), off.inputs["Y"])
    nt.links.new(bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "MULTIPLY", rnd, 0.40), 0.20), off.inputs["Z"])
    p = vadd(nt, tc.outputs["Object"], off.outputs["Vector"])

    def along(k):
        return (k, 1.0, 1.0) if axis == "X" else (1.0, 1.0, k)
    warp = tex_noise(nt, mapping(nt, p, along(0.08)), 6.0, 2.0, 0.5)
    wv = nt.nodes.new("ShaderNodeCombineXYZ")
    for c in ("X", "Y", "Z"):
        if c != axis:
            nt.links.new(bt.mnode(nt, "MULTIPLY", warp, 0.03), wv.inputs[c])
    wp = vadd(nt, p, wv.outputs["Vector"])
    wave = nt.nodes.new("ShaderNodeTexWave")
    wave.wave_type, wave.rings_direction, wave.wave_profile = "RINGS", axis, "SAW"
    nt.links.new(wp, wave.inputs["Vector"])
    wave.inputs["Scale"].default_value = 16.0
    wave.inputs["Distortion"].default_value = 0.0
    wave.inputs["Detail"].default_value = 0.0
    lines = bt.ramp(nt, wave.outputs["Fac"], [(0.0, 1.0), (0.75, 0.95), (0.92, 0.55), (1.0, 0.78)])
    pores = tex_noise(nt, mapping(nt, p, along(0.025)), 160.0, 3.0, 0.6)
    streak = tex_noise(nt, mapping(nt, p, along(0.05)), 22.0, 3.0, 0.55)
    blotch = tex_noise(nt, p, 6.0, 3.0, 0.5)
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    nt.links.new(mapping(nt, p, along(0.22)), vor.inputs["Vector"])
    vor.inputs["Scale"].default_value = 5.0
    ksep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(vor.outputs["Color"], ksep.inputs["Color"])
    kon = bt.mnode(nt, "GREATER_THAN", ksep.outputs["Red"], 0.8)
    knot = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, vor.outputs["Distance"], 0.03, 0.07)), kon)

    col = bt.ramp(nt, rnd, [(0.0, lo), (0.5, tuple((a + b) / 2 for a, b in zip(lo, hi_))), (1.0, hi_)])
    col = bt.mix(nt, col, lines, 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, pores, [(0.3, 0.86), (0.7, 1.06)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, streak, [(0.3, 0.84), (0.7, 1.10)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, blotch, [(0.3, 0.92), (0.7, 1.05)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, (0.022, 0.012, 0.006), bt.mnode(nt, "MULTIPLY", knot, 0.85))
    nz = geo_out(nt, "Normal", "Z")
    wz = geo_out(nt, "Position", "Z")
    up = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", nz, 0.35), 1.6, clamp=True)
    col = bt.mix(nt, col, (0.13, 0.115, 0.095), bt.mnode(nt, "MULTIPLY", up, 0.12 if top else 0.2))
    damp = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, wz, 0.03, 0.2)),
                    bt.ramp_value(nt, blotch, 0.3, 0.7))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.45, 0.43, 0.40), 1.0, "MULTIPLY"), damp)
    wear = bt.mnode(nt, "MULTIPLY", edge_mask(nt, 0.004, 9.0), bt.ramp_value(nt, tex_noise(nt, p, 60.0, 3.0), 0.42, 0.56),
                    clamp=True)
    col = bt.mix(nt, col, (0.26, 0.16, 0.085), bt.mnode(nt, "MULTIPLY", wear, 0.5))
    rough_extra = None
    h_extra = None
    if top:
        # char marks: rings where hot iron was set down, darker inside
        wpos = nt.nodes.new("ShaderNodeNewGeometry").outputs["Position"]
        cv = nt.nodes.new("ShaderNodeTexVoronoi")
        nt.links.new(wpos, cv.inputs["Vector"])
        cv.inputs["Scale"].default_value = 4.5
        csep = nt.nodes.new("ShaderNodeSeparateColor")
        nt.links.new(cv.outputs["Color"], csep.inputs["Color"])
        con = bt.mnode(nt, "GREATER_THAN", csep.outputs["Green"], 0.72)
        cd = bt.mnode(nt, "ADD", cv.outputs["Distance"], bt.mnode(nt, "MULTIPLY", tex_noise(nt, wpos, 30.0, 3.0), 0.05))
        char = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, cd, 0.06, 0.11)), con)
        rim = bt.mnode(nt, "MULTIPLY", bt.ramp(nt, cd, [(0.07, 0.0), (0.105, 1.0), (0.13, 0.0)]), con)
        rim = bt.ramp_value(nt, rim, 0.0, 1.0)
        char = bt.mnode(nt, "MULTIPLY", char, up)
        col = bt.mix(nt, col, (0.05, 0.025, 0.01), bt.mnode(nt, "MULTIPLY", rim, bt.mnode(nt, "MULTIPLY", up, 0.6)))
        col = bt.mix(nt, col, (0.012, 0.009, 0.007), bt.mnode(nt, "MULTIPLY", char, 0.9))
        # knife scratches across the grain: thin light lines in patches
        sc = tex_noise(nt, mapping(nt, wpos, (90.0, 2.0, 90.0), (0.0, 0.0, 0.6)), 1.0, 2.0)
        line = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, bt.mnode(nt, "ABSOLUTE", bt.mnode(nt, "SUBTRACT", sc, 0.5)), 0.0, 0.012))
        patch = bt.ramp_value(nt, tex_noise(nt, wpos, 3.0, 2.0), 0.5, 0.65)
        scratch = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "MULTIPLY", line, patch), up)
        col = bt.mix(nt, col, (0.25, 0.17, 0.10), bt.mnode(nt, "MULTIPLY", scratch, 0.55))
        # hammer dents
        dv = nt.nodes.new("ShaderNodeTexVoronoi")
        nt.links.new(wpos, dv.inputs["Vector"])
        dv.inputs["Scale"].default_value = 26.0
        dsep = nt.nodes.new("ShaderNodeSeparateColor")
        nt.links.new(dv.outputs["Color"], dsep.inputs["Color"])
        dent = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, dv.outputs["Distance"], 0.0, 0.25)),
                        bt.mnode(nt, "GREATER_THAN", dsep.outputs["Red"], 0.75))
        col = bt.mix(nt, col, (0.04, 0.022, 0.01), bt.mnode(nt, "MULTIPLY", dent, 0.35))
        rough_extra = bt.mnode(nt, "MULTIPLY", char, 0.2)
        h_extra = bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", dent, -0.8), bt.mnode(nt, "MULTIPLY", scratch, -0.3))
    col = soot(nt, col, p, soot_amt)
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.02))
    col = bt.mix(nt, col, (0.018, 0.012, 0.008), bt.mnode(nt, "MULTIPLY", cav, 1.2, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    rough = bt.mnode(nt, "ADD", 0.62, bt.mnode(nt, "MULTIPLY", pores, 0.16))
    rough = bt.mnode(nt, "SUBTRACT", rough, bt.mnode(nt, "MULTIPLY", wear, 0.14))
    if rough_extra is not None:
        rough = bt.mnode(nt, "ADD", rough, rough_extra)
    nt.links.new(bt.mnode(nt, "ADD", rough, 0.0, clamp=True), bsdf.inputs["Roughness"])
    bsdf.inputs["Metallic"].default_value = 0.0
    h = bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", lines, 0.6), bt.mnode(nt, "MULTIPLY", pores, 0.35))
    h = bt.mnode(nt, "SUBTRACT", h, bt.mnode(nt, "MULTIPLY", knot, 0.4))
    if h_extra is not None:
        h = bt.mnode(nt, "ADD", h, h_extra)
    bump(nt, bsdf, h, 0.5, 0.0012)
    return m


def metal_material(name, base, edge, rust, base_rough, scale=1.0, rust_amt=1.0, soot_amt=0.0, metal=1.0):
    """Forged iron: hammer-mottled scale, bright where worn on the edges, rust in the hollows."""
    m, nt, bsdf = new_mat(name)
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    hammer = tex_noise(nt, p, 55.0 * scale, 2.0, 0.5)
    blot = tex_noise(nt, p, 9.0, 4.0, 0.6)
    edge_w = bt.mnode(nt, "MULTIPLY", edge_mask(nt, 0.003, 6.0), bt.ramp_value(nt, tex_noise(nt, p, 40.0, 3.0), 0.35, 0.6),
                      clamp=True)
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.02))
    rust_m = bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", cav, 1.4),
                      bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, blot, 0.55, 0.75), 0.6), clamp=True)
    rust_m = bt.mnode(nt, "MULTIPLY", rust_m, bt.ramp_value(nt, tex_noise(nt, p, 22.0, 5.0), 0.3, 0.7), clamp=True)
    rust_m = bt.mnode(nt, "MULTIPLY", rust_m, rust_amt, clamp=True)
    col = bt.mix(nt, base, bt.ramp(nt, hammer, [(0.3, 0.82), (0.7, 1.15)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, edge, edge_w)
    col = bt.mix(nt, col, rust, rust_m)
    col = soot(nt, col, p, soot_amt)
    nt.links.new(col, bsdf.inputs["Base Color"])
    r = bt.mnode(nt, "ADD", base_rough, bt.mnode(nt, "MULTIPLY", hammer, 0.12))
    r = bt.mnode(nt, "SUBTRACT", r, bt.mnode(nt, "MULTIPLY", edge_w, 0.25))
    r = bt.mnode(nt, "ADD", r, bt.mnode(nt, "MULTIPLY", rust_m, 0.45), clamp=True)
    nt.links.new(r, bsdf.inputs["Roughness"])
    met = bt.mnode(nt, "SUBTRACT", metal, bt.mnode(nt, "MULTIPLY", rust_m, 0.9), clamp=True)
    nt.links.new(met, bsdf.inputs["Metallic"])
    bump(nt, bsdf, bt.mnode(nt, "ADD", hammer, bt.mnode(nt, "MULTIPLY", rust_m, 0.6)), 0.35, 0.0008)
    return m


def blade_material():
    """A blade in the making: dark forge scale, ground bright along both edges (object Y = across the blade)."""
    m, nt, bsdf = new_mat("M_Blade")
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(p, sep.inputs[0])
    n = tex_noise(nt, p, 40.0, 3.0)
    ground = bt.ramp_value(nt, bt.mnode(nt, "ADD", bt.mnode(nt, "ABSOLUTE", sep.outputs["Y"]), bt.mnode(nt, "MULTIPLY", n, 0.004)),
                           0.0135, 0.0165)
    scale = bt.ramp(nt, tex_noise(nt, p, 18.0, 5.0), [(0.3, (0.03, 0.032, 0.036)), (0.7, (0.065, 0.06, 0.058))])
    col = bt.mix(nt, scale, (0.42, 0.41, 0.40), ground)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "SUBTRACT", 0.7, bt.mnode(nt, "MULTIPLY", ground, 0.35)), bsdf.inputs["Roughness"])
    nt.links.new(bt.mnode(nt, "ADD", 0.55, bt.mnode(nt, "MULTIPLY", ground, 0.45)), bsdf.inputs["Metallic"])
    bump(nt, bsdf, tex_noise(nt, p, 120.0, 2.0), 0.2, 0.0005)
    return m


def file_material():
    """File and rasp teeth: a fine cross hatch on dark steel."""
    m, nt, bsdf = new_mat("M_File")
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    a = nt.nodes.new("ShaderNodeTexWave")
    a.wave_type, a.bands_direction = "BANDS", "DIAGONAL"
    nt.links.new(p, a.inputs["Vector"])
    a.inputs["Scale"].default_value = 260.0
    col = bt.mix(nt, (0.06, 0.06, 0.062), bt.ramp(nt, a.outputs["Fac"], [(0.3, 0.7), (0.7, 1.25)]), 1.0, "MULTIPLY")
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.6
    bsdf.inputs["Metallic"].default_value = 0.9
    bump(nt, bsdf, a.outputs["Fac"], 0.6, 0.0004)
    return m


def flat_material(name, colour, rough=0.9, metal=0.0, scale=30.0, var=(0.8, 1.15), cav_amt=0.8, bump_s=0.3):
    m, nt, bsdf = new_mat(name)
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    n = tex_noise(nt, p, scale, 4.0)
    col = bt.mix(nt, colour, bt.ramp(nt, n, [(0.3, var[0]), (0.7, var[1])]), 1.0, "MULTIPLY")
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.03))
    col = bt.mix(nt, col, (0.01, 0.01, 0.01), bt.mnode(nt, "MULTIPLY", cav, cav_amt, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = metal
    bump(nt, bsdf, n, bump_s, 0.002)
    return m


def sandstone_material():
    """The grinding wheel: warm sandstone grit, the rim worn smooth and lighter, darker where wet from the trough."""
    m, nt, bsdf = new_mat("M_Sandstone")
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    grit = tex_noise(nt, p, 220.0, 3.0, 0.7)
    big = tex_noise(nt, p, 7.0, 3.0)
    col = bt.ramp(nt, big, [(0.3, (0.30, 0.23, 0.14)), (0.7, (0.42, 0.34, 0.22))])
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.82), (0.7, 1.12)]), 1.0, "MULTIPLY")
    rim = bt.ramp_value(nt, edge_mask(nt, 0.006, 3.0), 0.1, 0.6)
    wz = geo_out(nt, "Position", "Z")
    wet = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, wz, 1.10, 1.17))
    col = bt.mix(nt, col, (0.5, 0.45, 0.36), bt.mnode(nt, "MULTIPLY", rim, 0.3))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.55, 0.52, 0.5), 1.0, "MULTIPLY"), wet)
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.02))
    col = bt.mix(nt, col, (0.05, 0.04, 0.03), bt.mnode(nt, "MULTIPLY", cav, 1.0, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "SUBTRACT", 0.92, bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", wet, 0.3),
                                                          bt.mnode(nt, "MULTIPLY", rim, 0.15))), bsdf.inputs["Roughness"])
    bump(nt, bsdf, grit, 0.4, 0.0015)
    return m


def bark_material():
    """Elm bark on the stump: furrowed plates running up, grey-brown, lichen and dust low down."""
    m, nt, bsdf = new_mat("M_Bark")
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    v = nt.nodes.new("ShaderNodeTexVoronoi")
    v.feature = "DISTANCE_TO_EDGE"
    warp = tex_noise(nt, p, 4.0, 2.0)
    wv = nt.nodes.new("ShaderNodeCombineXYZ")
    nt.links.new(bt.mnode(nt, "MULTIPLY", warp, 0.05), wv.inputs["X"])
    nt.links.new(vadd(nt, mapping(nt, p, (1.0, 1.0, 0.1)), wv.outputs["Vector"]), v.inputs["Vector"])
    v.inputs["Scale"].default_value = 26.0
    fur = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, v.outputs["Distance"], 0.0, 0.07))
    fine = tex_noise(nt, p, 60.0, 5.0, 0.6)
    big = tex_noise(nt, p, 5.0, 3.0)
    col = bt.ramp(nt, big, [(0.3, (0.055, 0.042, 0.030)), (0.7, (0.10, 0.082, 0.062))])
    col = bt.mix(nt, col, bt.ramp(nt, fine, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
    lichen = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, tex_noise(nt, p, 7.0, 5.0, 0.6), 0.6, 0.7),
                      bt.mnode(nt, "SUBTRACT", 1.0, fur))
    col = bt.mix(nt, col, (0.17, 0.18, 0.12), bt.mnode(nt, "MULTIPLY", lichen, 0.6))
    col = bt.mix(nt, col, (0.012, 0.009, 0.007), fur)
    wz = geo_out(nt, "Position", "Z")
    dust = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, wz, 0.0, 0.12))
    col = bt.mix(nt, col, (0.16, 0.13, 0.09), bt.mnode(nt, "MULTIPLY", dust, 0.5))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.9
    bump(nt, bsdf, bt.mnode(nt, "ADD", bt.mnode(nt, "SUBTRACT", 1.0, fur), bt.mnode(nt, "MULTIPLY", fine, 0.3)), 1.0, 0.01)
    return m


def endgrain_material():
    """The stump's sawn top: rings round the pith, radial checks, darkened and sooty under the anvil, scale flakes."""
    m, nt, bsdf = new_mat("M_EndGrain")
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(p, sep.inputs[0])
    wv = nt.nodes.new("ShaderNodeCombineXYZ")
    warp = tex_noise(nt, p, 5.0, 2.0)
    nt.links.new(bt.mnode(nt, "MULTIPLY", warp, 0.02), wv.inputs["X"])
    wave = nt.nodes.new("ShaderNodeTexWave")
    wave.wave_type, wave.rings_direction, wave.wave_profile = "RINGS", "Z", "SAW"
    nt.links.new(vadd(nt, p, wv.outputs["Vector"]), wave.inputs["Vector"])
    wave.inputs["Scale"].default_value = 9.0
    rings = bt.ramp(nt, wave.outputs["Fac"], [(0.0, 1.0), (0.8, 0.92), (0.95, 0.6), (1.0, 0.85)])
    ang = bt.mnode(nt, "ARCTAN2", sep.outputs["Y"], sep.outputs["X"])
    rad = nt.nodes.new("ShaderNodeVectorMath")
    rad.operation = "LENGTH"
    cxy = nt.nodes.new("ShaderNodeCombineXYZ")
    nt.links.new(sep.outputs["X"], cxy.inputs["X"])
    nt.links.new(sep.outputs["Y"], cxy.inputs["Y"])
    nt.links.new(cxy.outputs["Vector"], rad.inputs[0])
    r = rad.outputs["Value"]
    av = nt.nodes.new("ShaderNodeCombineXYZ")
    nt.links.new(bt.mnode(nt, "MULTIPLY", ang, 1.3), av.inputs["X"])
    nt.links.new(bt.mnode(nt, "MULTIPLY", r, 2.0), av.inputs["Y"])
    cn = tex_noise(nt, av.outputs["Vector"], 2.5, 1.0)
    check = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, bt.mnode(nt, "ABSOLUTE", bt.mnode(nt, "SUBTRACT", cn, 0.5)), 0.0, 0.012)),
                     bt.ramp_value(nt, r, 0.04, 0.12))
    col = bt.ramp(nt, tex_noise(nt, p, 6.0, 3.0), [(0.3, (0.21, 0.13, 0.065)), (0.7, (0.29, 0.19, 0.10))])
    col = bt.mix(nt, col, rings, 1.0, "MULTIPLY")
    col = bt.mix(nt, col, (0.09, 0.05, 0.025), bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, r, 0.02, 0.05)))  # pith
    col = bt.mix(nt, col, (0.02, 0.013, 0.008), check)
    col = bt.mix(nt, col, (0.035, 0.03, 0.027), bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, tex_noise(nt, p, 3.0, 4.0), 0.35, 0.7), 0.55))
    flakes = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, tex_noise(nt, p, 90.0, 2.0), 0.66, 0.7), 0.8)
    col = bt.mix(nt, col, (0.025, 0.024, 0.026), flakes)
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.03))
    col = bt.mix(nt, col, (0.02, 0.015, 0.01), bt.mnode(nt, "MULTIPLY", cav, 1.0, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.85
    bump(nt, bsdf, bt.mnode(nt, "SUBTRACT", wave.outputs["Fac"], bt.mnode(nt, "MULTIPLY", check, 2.0)), 0.4, 0.002)
    return m


# ---------------------------------------------------------------- high model
def hammer(prefix, Tu, length, mats, s=1.0):
    """Hammer in its own frame: head centred at the origin, its length along x (face -x, cross peen +x), the handle
    along +y from the end (y = -(length - 0.03)) up through the eye."""
    oakz, iron = mats["oakz"], mats["iron_tool"]
    hl = 0.09 * s
    head = bm_box(hl, 0.045 * s, 0.038 * s, 0.004, 2)
    hi(f"{prefix}_head", head, Tu, iron)
    face = cyl(0.022 * s, 0.035 * s, 12)
    bmesh.ops.bevel(face, geom=[e for e in face.edges], offset=0.003, segments=2, profile=0.5, affect="EDGES", clamp_overlap=True)
    hi(f"{prefix}_face", face, Tu @ T((-hl / 2 + 0.004, 0, 0), ue(0, 0, 90)), iron)
    peen = bm_loft([rect_ring(hl / 2 - 0.005, -0.0215 * s, 0.0215 * s, -0.018 * s, 0.018 * s),
                    rect_ring(hl / 2 + 0.035 * s, -0.0215 * s, 0.0215 * s, -0.004 * s, 0.004 * s)])
    hi(f"{prefix}_peen", peen, Tu, iron)
    e = -(length - 0.03)
    handle = bm_lathe([(0, e), (0.0165, e), (0.018, e + 0.012), (0.0155, e + length * 0.45), (0.0135, -0.04),
                       (0.0135, 0.03), (0.011, 0.036), (0, 0.036)], 12)
    hi(f"{prefix}_handle", handle, Tu, oakz)


def build_high(mats):
    oak, dark, oak_top, oakz = mats["oak"], mats["oak_dark"], mats["oak_top"], mats["oakz"]
    iron, bright, rust, tool = mats["iron"], mats["iron_bright"], mats["rust"], mats["iron_tool"]

    # ---- the bench: three thick planks, the front one most worn; legs, aprons, stretchers, a shelf
    pd = HD * 2 / 3
    for i in range(3):
        z = -HD + pd * (i + 0.5)
        wood_box(f"top{i}", (rng.uniform(-0.004, 0.004), TOPY + TOPT / 2 - rng.uniform(0.0, 0.003), z),
                 (2.8, TOPT, pd - 0.006), oak_top, bevel=0.016 if i == 2 else 0.009, segs=2)
    for x in (-LEGX, LEGX):
        for z in (-LEGZ, LEGZ):
            wood_box(f"leg{x:+.0f}{z:+.0f}", (x, TOPY / 2, z), (0.13, TOPY, 0.13), dark, bevel=0.018, segs=1)
            hi(f"dowel{x:+.0f}{z:+.0f}", cyl(0.013, 0.012, 10), T((x, TOP - 0.011, z)), oakz)
            for dz in (-0.04, 0.04):  # pegs through the apron tenons
                sgn = 1 if z > 0 else -1
                hi(f"apeg{x:+.0f}{z:+.0f}{dz:+.2f}", cyl(0.009, 0.012, 8),
                   T((x + dz, TOPY - 0.07, z + sgn * 0.058), ue(90 * sgn, 0, 0)), oakz)
    for z in (-LEGZ, LEGZ):
        wood_box(f"apron{z:+.1f}", (0, TOPY - 0.07, z), (2.38, 0.12, 0.05), dark, bevel=0.005)
        wood_box(f"stretch{z:+.1f}", (0, 0.22, z), (2.48, 0.08, 0.07), dark, bevel=0.006)
    for x in (-LEGX, LEGX):
        wood_box(f"stretch_s{x:+.0f}", (x, 0.22, 0), (0.07, 0.08, 0.94), dark, bevel=0.006)
    for i in range(4):
        wood_box(f"shelf{i}", (rng.uniform(-0.01, 0.01), 0.28, -0.4 + i * 0.27), (2.44, 0.035, 0.262), oak, bevel=0.005)

    # bar stock on the shelf: three below, two resting in the grooves between them
    for i, (z, y) in enumerate(((-0.1, 0.315), (-0.04, 0.315), (0.02, 0.315), (-0.07, 0.35), (-0.01, 0.35))):
        hi(f"bar{i}", bm_box(0.9, 0.035, 0.045, 0.004, 1), T((0.35 + rng.uniform(-0.02, 0.02), y, z), ue(0, rng.uniform(-3, 3), 0)), rust)

    # the crate of nails
    cT = T((-0.75, 0.42, 0.05), ue(0, 8, 0))
    for sz in (-1, 1):
        wood_box(f"crate_fb{sz}", (0, 0, 0), (0.42, 0.24, 0.016), oak, rot=None, bevel=0.003) .matrix_world = MU @ cT @ T((0, 0, sz * 0.162)) @ MUI
    for sx in (-1, 1):
        ob = wood_box(f"crate_s{sx}", (0, 0, 0), (0.016, 0.24, 0.31), oak, bevel=0.003)
        ob.matrix_world = MU @ cT @ T((sx * 0.202, 0, 0)) @ ue(0, 90, 0) @ MUI
    wood_box("crate_bottom", (0, 0, 0), (0.39, 0.015, 0.31), oak, bevel=0.002).matrix_world = MU @ cT @ T((0, -0.11, 0)) @ MUI
    heap = bmesh.new()
    nx, nz = 14, 11
    grid = []
    for j in range(nz + 1):
        row = []
        for i in range(nx + 1):
            x, z = -0.195 + 0.39 * i / nx, -0.155 + 0.31 * j / nz
            d = min(1.0, max(abs(x) / 0.195, abs(z) / 0.155))
            y = 0.05 + 0.03 * (1 - d * d) + 0.012 * noise.noise(Vector((x * 30, z * 30, 3.0)))
            row.append(heap.verts.new((x, y, z)))
        grid.append(row)
    for j in range(nz):
        for i in range(nx):
            heap.faces.new((grid[j][i], grid[j + 1][i], grid[j + 1][i + 1], grid[j][i + 1]))
    hi("crate_heap", heap, cT, mats["nails"])
    nails = Acc()
    for k in range(70):
        x, z = rng.uniform(-0.18, 0.18), rng.uniform(-0.14, 0.14)
        d = min(1.0, max(abs(x) / 0.195, abs(z) / 0.155))
        y = 0.05 + 0.03 * (1 - d * d) + 0.008
        nb = cyl(0.0022, 0.055, 6)
        head = cyl(0.0048, 0.002, 8)
        head.transform(Matrix.Translation((0, 0.055, 0)))
        me = bpy.data.meshes.new("_n")
        head.to_mesh(me)
        head.free()
        nb.from_mesh(me)
        bpy.data.meshes.remove(me)
        nails.add(nb, cT @ T((x, y, z), ue(rng.uniform(-30, 30), rng.uniform(0, 360), 90 + rng.uniform(-25, 25))) @ T((0, -0.027, 0)))
    nails_me = bpy.data.meshes.new("crate_nails")
    nails.bm.to_mesh(nails_me)
    nails.bm.free()
    ob = bpy.data.objects.new("crate_nails", nails_me)
    nails_me.materials.append(tool)
    HIGH_C.objects.link(ob)
    HIGH.append(ob)

    # ---- on the top: a hammer, ingots, a whetstone, punches and a blade being forged
    hammer("top_hammer", frame((0.423, 0, 0.906), (-0.906, 0, 0.423), (0.25, TOP + 0.019, 0.22)), 0.42, mats)
    for i in range(3):
        b = bm_loft([rect_ring(-0.13, -0.025, 0.025, -0.055, 0.055)[::1], rect_ring(0.13, -0.025, 0.025, -0.055, 0.055)])
        for v in b.verts:  # taper towards the top (an ingot cast in an open mould)
            t = (v.co.y + 0.025) / 0.05
            v.co.x *= 1 - 0.08 * t
            v.co.z *= 1 - 0.2 * t
        bmesh.ops.bevel(b, geom=list(b.edges), offset=0.004, segments=2, profile=0.5, affect="EDGES", clamp_overlap=True)
        hi(f"ingot{i}", b, T((-0.55 + i * 0.13, TOP + 0.025, -0.18), ue(0, 90 + rng.uniform(-6, 6), 0)),
           mats["copper"] if i == 2 else bright)
    hi("whetstone", bm_box(0.22, 0.04, 0.06, 0.008, 2), T((-0.1, TOP + 0.02, 0.3), ue(0, -12, 0)), mats["whet"])
    for i, (x, z, yaw, ln) in enumerate(((0.72, 0.36, 20, 0.17), (0.78, 0.42, 8, 0.15), (0.86, 0.33, -14, 0.19))):
        pc = bm_lathe([(0, 0), (0.004, 0), (0.009, 0.03), (0.010, ln * 0.7), (0.012, ln - 0.01), (0.0105, ln), (0, ln)], 8)
        hi(f"punch{i}", pc, T((x, TOP + 0.011, z), ue(0, yaw, 90)) @ T((0, -ln / 2, 0)), tool)
    # the blade: a diamond section tapering to the point, flat on the bench, and its tang
    bT = T((-0.12, TOP, -0.43), ue(0, 92, 0))
    rings = []
    for x, w in ((0.0, 0.046), (0.3, 0.043), (0.56, 0.036), (0.64, 0.02), (0.68, 0.003)):
        h = 0.007 if w > 0.01 else 0.002
        rings.append([Vector((w / 2, 0.0, x)), Vector((w / 2, 0.0015, x)), Vector((0.0, h, x)),
                      Vector((-w / 2, 0.0015, x)), Vector((-w / 2, 0.0, x))])
    hi("blade", bm_loft(rings), bT, mats["blade"])
    hi("tang", bm_box(0.018, 0.009, 0.15, 0.002, 1), bT @ T((0, 0.0045, -0.075)), iron)

    # ---- back board on two posts, peg rail, the tools hanging
    for x in (-HW + 0.1, HW - 0.1):
        wood_box(f"post{x:+.1f}", (x, (TOPY + 1.95) / 2 + 0.1, -HD + 0.04), (0.1, 1.95 - TOPY + 0.2, 0.09), dark, bevel=0.012)
    for i in range(4):
        y = 1.19 + 0.0875 + i * 0.175
        wood_box(f"board{i}", (0, y, BOARD_Z), (2.7, 0.17, 0.035), oak, bevel=0.005)
        for x in (-HW + 0.1, HW - 0.1):
            for dy in (-0.045, 0.045):
                hi(f"bnail{i}{x:+.1f}{dy:+.2f}", bm_lathe([(0, 0), (0.006, 0), (0.0045, 0.003), (0, 0.0035)], 8),
                   T((x, y + dy, -HD + 0.085), ue(90, 0, 0)), iron)
    wood_box("rail", (0, 1.93, -HD + 0.05), (HW * 2 + 0.12, 0.07, 0.07), dark, bevel=0.01)
    for i in range(7):
        x = -1.05 + i * 0.35
        hi(f"peg{i}", bm_lathe([(0, 0), (0.0145, 0), (0.0135, 0.075), (0.017, 0.082), (0.0165, 0.094), (0.01, 0.099), (0, 0.1)], 12),
           T((x, PEG_Y, BOARD_FACE - 0.003), ue(90, 0, 0)), oakz)

    z0 = BOARD_FACE
    # tongs on the first peg: the jaws round the peg, the pivot under it, the reins down
    tx, piv = -1.05, 1.56
    for s, dz in ((-1, 0.012), (1, 0.024)):
        a, b = Vector((tx + s * 0.006, piv, z0 + dz)), Vector((tx + s * 0.034, 1.15, z0 + dz))
        rein = bm_box(0.42, 0.013, 0.009, 0.003, 1)
        for v in rein.verts:  # thinner towards the end
            t = (v.co.x + 0.21) / 0.42
            v.co.y *= 1.0 - 0.35 * t
        hi(f"tong_rein{s}", rein, frame(b - a, (0, 0, 1), (a + b) / 2) @ R(90, "X"), tool)
        pts = [Vector((tx + s * 0.004, piv, z0 + dz)), Vector((tx + s * 0.024, 1.60, z0 + dz)), Vector((tx + s * 0.009, 1.665, z0 + dz))]
        for k in range(2):
            p0, p1 = pts[k], pts[k + 1]
            jaw = bm_box((p1 - p0).length + 0.01, 0.016, 0.01, 0.003, 1)
            hi(f"tong_jaw{s}{k}", jaw, frame(p1 - p0, (0, 0, 1), (p0 + p1) / 2) @ R(90, "X"), tool)
        hi(f"tong_end{s}", cyl(0.008, 0.012, 8), T((b.x, b.y - 0.004, z0 + dz - 0.006), ue(90, 0, 0)), tool)
    hi("tong_rivet", cyl(0.011, 0.03, 10), T((tx, piv, z0 + 0.004), ue(90, 0, 0)), tool)
    # hammers on the second and the last peg, the head down
    hammer("hang_hammer0", frame((1, 0, 0), (0, -1, 0), (-0.7, 1.68 - 0.38, z0 + 0.023)), 0.38, mats)
    hammer("hang_hammer1", frame((1, 0, 0), (0, -1, 0), (1.05, 1.68 - 0.32, z0 + 0.021)), 0.32, mats, s=0.85)
    # the saw: its handle on the third peg, the blade to the right, teeth down
    sT = T((-0.33, 1.585, z0 + 0.018), ue(0, 0, -4))
    hp = [(-0.06, -0.07), (0.05, -0.065), (0.065, -0.03), (0.06, 0.06), (0.03, 0.075), (-0.05, 0.07), (-0.07, 0.02)]
    hand = bm_prism_xy(hp, 0.026)
    bmesh.ops.bevel(hand, geom=list(hand.edges), offset=0.006, segments=2, profile=0.5, affect="EDGES", clamp_overlap=True)
    hi("saw_handle", hand, sT, oak)
    hole = bm_prism_xy([(-0.03, -0.035), (0.025, -0.035), (0.03, 0.0), (0.02, 0.03), (-0.035, 0.025)], 0.0275)
    hi("saw_grip_hole", hole, sT, mats["void"])
    tooth = []
    L, xs = 0.46, 0.045
    n_t = 46
    for k in range(n_t + 1):
        x = xs + L * k / n_t
        hgt = 0.12 - 0.04 * k / n_t
        tooth.append((x, -0.065 + (0.006 if k % 2 else 0.0)))
    outline = tooth + [(xs + L, -0.065 + 0.08), (xs, -0.065 + 0.12)]
    hi("saw_blade", bm_prism_xy(outline, 0.0016), sT, mats["saw"])
    for (rx, ry) in ((0.035, 0.03), (0.035, -0.035)):
        hi(f"saw_rivet{rx}{ry}", cyl(0.006, 0.03, 8), sT @ T((rx, ry, -0.015), ue(90, 0, 0)), mats["brass"])
    # a file and a rasp on the fifth and sixth pegs
    for i, (x, w, ln) in enumerate(((0.35, 0.022, 0.28), (0.7, 0.03, 0.30))):
        fy = 1.585
        hi(f"file_handle{i}", bm_lathe([(0, -0.05), (0.012, -0.05), (0.015, -0.03), (0.016, 0.03), (0.013, 0.05), (0, 0.052)], 10),
           T((x, fy, z0 + 0.018)), oakz)
        hi(f"file_ferrule{i}", cyl(0.0135, 0.012, 10), T((x, fy - 0.056, z0 + 0.018)), bright)
        fb = bm_loft([rect_ring(0.0, -w / 2, w / 2, -0.0035, 0.0035), rect_ring(ln * 0.75, -w / 2 * 0.9, w / 2 * 0.9, -0.003, 0.003),
                      rect_ring(ln, -w * 0.2, w * 0.2, -0.002, 0.002)])
        hi(f"file_blade{i}", fb, T((x, fy - 0.058, z0 + 0.018), ue(0, 0, -90)), mats["file"])
    # horseshoes on nails, toe up
    for i in range(3):
        cx, cy = -0.93 + i * 0.165, 1.80 - (i % 2) * 0.015
        rings = []
        for k in range(17):
            a = math.radians(-35 + 250 * k / 16)
            ro, ri = 0.062, 0.042 + (0.004 if k in (0, 16) else 0.0)
            c, s_ = math.cos(a), math.sin(a)
            rings.append([Vector((ri * c, ri * s_ * 1.05, 0.0)), Vector((ro * c, ro * s_ * 1.05, 0.0)),
                          Vector((ro * c, ro * s_ * 1.05, 0.011)), Vector((ri * c, ri * s_ * 1.05, 0.011))])
        shoe = bm_loft(rings)
        hT = T((cx, cy, z0 + 0.001), ue(0, 0, rng.uniform(-8, 8)))
        hi(f"shoe{i}", shoe, hT, rust if i == 1 else iron)
        for k in range(6):
            a = math.radians(-10 + 220 * (k + 0.5) / 6)
            hi(f"shoe{i}_hole{k}", bm_box(0.006, 0.009, 0.004), hT @ T((0.052 * math.cos(a), 0.052 * math.sin(a) * 1.05, 0.0105)) @ ue(0, 0, math.degrees(a)), mats["void"])
        hi(f"shoe{i}_nail", bm_lathe([(0, 0), (0.004, 0), (0.004, 0.018), (0.006, 0.019), (0.005, 0.022), (0, 0.023)], 8),
           T((cx, cy + 0.048, z0 - 0.002), ue(90, 0, 0)), iron)

    # ---- the leg vise on the front right
    x, z = VISE_X, VISE_Z
    wood_box("vise_post", (x, TOPY * 0.55, z - 0.02), (0.12, TOPY * 1.1, 0.06), dark, bevel=0.01)
    for dz in (0.04, -0.03):
        hi(f"vise_jaw{dz:+.2f}", bm_box(0.2, 0.14, 0.05, 0.006, 2), T((x, TOPY + 0.12, z + dz)), iron)
        for dx in (-0.06, 0.06):
            hi(f"vise_bolt{dz:+.2f}{dx:+.2f}", bm_lathe([(0, 0), (0.008, 0), (0.008, 0.004), (0, 0.006)], 6),
               T((x + dx, TOPY + 0.12, z + dz + 0.025), ue(90, 0, 0)), iron)
    wood_box("vise_chop", (x, TOPY - 0.04, z + 0.085), (0.13, 0.32, 0.045), dark, bevel=0.008)
    sy, head = TOPY - 0.08, z + 0.2
    hi("vise_screw", cyl(0.02, head - (z - 0.05), 12), T((x, sy, z - 0.05), ue(90, 0, 0)), bright)
    for k in range(6):  # the thread showing between the post and the chop
        hi(f"vise_thread{k}", bm_lathe([(0.019, 0), (0.026, 0.003), (0.019, 0.006)], 12, closed=True),
           T((x, sy, z - 0.012 + k * 0.009), ue(90, 0, 0)), bright)
    hb = bm_lathe([(0, 0), (0.03, 0), (0.035, 0.006), (0.035, 0.044), (0.03, 0.05), (0, 0.05)], 14)
    hi("vise_head", hb, T((x, sy, head - 0.035), ue(90, 0, 0)), iron)
    hi("vise_collar", cyl(0.042, 0.012, 14), T((x, sy, z + 0.108), ue(90, 0, 0)), iron)
    dn = Vector((math.sin(math.radians(25)), -math.cos(math.radians(25)), 0.0))
    top = Vector((x, sy, head - 0.01)) - dn * 0.05
    bar = frame((0, 0, 1), dn, top)
    hi("tommy_bar", cyl(0.011, 0.34, 10), bar, iron)
    for t in (0.0, 0.34):
        hi(f"tommy_knob{t}", bm_lathe([(0, -0.013), (0.019, -0.009), (0.02, 0.004), (0.016, 0.011), (0, 0.013)], 10),
           bar @ T((0, t + (-0.012 if t == 0 else 0.012), 0)), iron)

    # ---- the stump and the anvil
    def lump(a, y, r):
        flare = max(0.0, math.cos(5 * a + 0.7)) ** 4 * max(0.0, 1 - y / 0.16) ** 2 * 0.09
        return r * (1 + flare + 0.025 * noise.noise(Vector((math.cos(a) * 3, math.sin(a) * 3, y * 6))))
    bark = bm_lathe([(0, 0), (0.335, 0), (0.33, 0.03), (0.31, 0.1), (0.3, 0.2), (0.295, 0.32), (0.29, 0.44),
                     (0.29, 0.53), (0.288, 0.556), (0.27, 0.562), (0, 0.562)], 32, rfun=lump)
    hi("stump_bark", bark, T(STUMP), mats["bark"])
    hi("stump_top", bm_lathe([(0, 0.548), (0.281, 0.548), (0.281, STUMP_H), (0, STUMP_H)], 32), T(STUMP), mats["endgrain"])
    k = ANVIL_K
    aT = T(STUMP + Vector((0, STUMP_H, 0)), ue(0, 90, 0))
    fh, wy, by, fy0, fy1 = 0.108, 0.17, 0.257, 0.39, 0.4219
    base = bm_loft([rect_ring(-0.2025, 0.0, 0.03, -0.1485, 0.1485), rect_ring(0.2025, 0.0, 0.03, -0.1485, 0.1485)])
    hi("anvil_foot", base, aT, iron)
    # body: the waist lofted from the feet up to the body, one closed solid along y
    def yring(y, lx, lz):
        return [Vector((lx, y, -lz)), Vector((lx, y, lz)), Vector((-lx, y, lz)), Vector((-lx, y, -lz))]
    waist = bm_loft([yring(0.028, 0.19, 0.138), yring(fh, 0.15, 0.11), yring(wy, 0.105, 0.078), yring(0.23, 0.15, 0.088),
                     yring(by + 0.004, 0.236, 0.094)])
    bmesh.ops.bevel(waist, geom=[e for e in waist.edges if abs(e.verts[0].co.y - e.verts[1].co.y) > 1e-4], offset=0.012,
                    segments=2, profile=0.5, affect="EDGES", clamp_overlap=True)
    hi("anvil_waist", waist, aT, iron)
    hi("anvil_body", bm_box(0.486, fy0 - by, 0.189, 0.008, 2), aT @ T((0, (fy0 + by) / 2, 0)), iron)
    face = bm_box(0.486, fy1 - fy0 + 0.006, 0.189, 0.006, 2)
    hi("anvil_face", face, aT @ T((0, (fy0 + fy1) / 2 - 0.003, 0)), bright)
    heel = bm_loft([rect_ring(-0.24, 0.33, fy1, -0.09, 0.09), rect_ring(-0.403, 0.37, fy1, -0.062, 0.062)])
    bmesh.ops.bevel(heel, geom=list(heel.edges), offset=0.005, segments=2, profile=0.5, affect="EDGES", clamp_overlap=True)
    hi("anvil_heel", heel, aT, iron)
    hi("anvil_step", bm_box(0.05, 0.075, 0.15, 0.004, 1), aT @ T((0.265, 0.365, 0)), bright)
    hr = []
    for i in range(11):
        t = i / 10
        r = 0.074 * (1 - t) ** 0.85 + 0.004
        ytop = 0.398 - 0.03 * t
        c = ytop - r
        x = 0.285 + 0.34 * t
        hr.append([Vector((x, c + r * math.sin(a) * 0.95, r * math.cos(a))) for a in
                   (2 * math.pi * j / 16 for j in range(16))])
    hi("anvil_horn", bm_loft(hr), aT, iron)
    hi("anvil_hardy", bm_box(0.032, 0.004, 0.032), aT @ T((-0.33, fy1 + 0.0009, 0)), mats["void"])
    hi("anvil_pritchel", cyl(0.011, 0.004, 10), aT @ T((-0.27, fy1 - 0.0011, 0)), mats["void"])

    # ---- the quench bucket: staves, two hoops, water
    def outer(y):
        return 0.2 + 0.03 * y / 0.36
    n = 16
    for i in range(n):
        th = 2 * math.pi * (i + 0.5) / n
        ym = 0.18 + rng.uniform(-0.002, 0.002)
        h = 0.36 + rng.uniform(-0.004, 0.004)
        rc = outer(ym) - 0.009
        w = 2 * outer(ym) * math.sin(math.pi / n) - 0.0015
        pos = BUCKET + Vector((rc * math.cos(th), h / 2, rc * math.sin(th)))
        yaw = math.degrees(math.atan2(math.cos(th), math.sin(th)))
        wood_box(f"stave{i}", pos, (w, h, 0.018), mats["oak_wet"], rot=ue(math.degrees(math.atan2(0.03, 0.36)), yaw, 0), bevel=0.003)
    hi("bucket_floor", cyl(0.2, 0.025, 16), T(BUCKET + Vector((0, 0.01, 0))), mats["oak_wet"])
    hi("bucket_water", cyl(0.212, 0.006, 24), T(BUCKET + Vector((0, 0.294, 0))), mats["water"])
    for y0 in (0.05, 0.27):
        y1 = y0 + 0.032
        hi(f"hoop{y0}", bm_lathe([(outer(y0) - 0.004, y0), (outer(y0) + 0.004, y0), (outer(y1) + 0.004, y1), (outer(y1) - 0.004, y1)],
                                 32, closed=True), T(BUCKET), iron)

    # ---- the grindstone on the top's back right corner
    G = GRIND
    hub = G + Vector((0, 0.24, 0))
    wheel = bm_lathe([(0, -0.028), (0.186, -0.028), (0.197, -0.02), (0.2, -0.006), (0.199, 0.0), (0.2, 0.006), (0.197, 0.02),
                      (0.186, 0.028), (0, 0.028)], 40, rfun=lambda a, y, r: r * (1 + 0.006 * noise.noise(Vector((math.cos(a) * 4, math.sin(a) * 4, 1)))) if r > 0.15 else r)
    hi("grind_wheel", wheel, T(hub, ue(0, 0, 90)), mats["sandstone"])
    for sx in (-1, 1):
        hi(f"grind_washer{sx}", bm_box(0.006, 0.05, 0.05, 0.001, 1), T(hub + Vector((sx * 0.031, 0, 0)), ue(45, 0, 0)), iron)
        wood_box(f"grind_upright{sx}", G + Vector((sx * 0.075, 0.15, 0)), (0.04, 0.3, 0.07), dark, bevel=0.006)
        wood_box(f"grind_foot{sx}", G + Vector((sx * 0.075, 0.012, 0)), (0.07, 0.024, 0.2), dark, bevel=0.004)
        wood_box(f"trough_side{sx}", G + Vector((sx * 0.046, 0.026, 0)), (0.008, 0.048, 0.3), oak, bevel=0.002)
        wood_box(f"trough_end{sx}", G + Vector((0, 0.026, sx * 0.146)), (0.1, 0.048, 0.008), oak, bevel=0.002)
    wood_box("trough_bottom", G + Vector((0, 0.005, 0)), (0.1, 0.01, 0.3), oak, bevel=0.002)
    hi("trough_water", bm_box(0.085, 0.004, 0.285), T(G + Vector((0, 0.04, 0))), mats["water"])
    hi("grind_axle", cyl(0.012, 0.27, 10), T(hub + Vector((0.135, 0, 0)), ue(0, 0, 90)), iron)
    crank = hub + Vector((0.135, 0, 0))
    hi("grind_crank", bm_box(0.014, 0.12, 0.024, 0.004, 1), T(crank + Vector((0, -0.05, 0))), iron)
    hi("grind_handle", bm_lathe([(0, 0), (0.013, 0), (0.016, 0.035), (0.014, 0.075), (0, 0.078)], 10),
       T(crank + Vector((0.078, -0.1, 0)), ue(0, 0, 90)), oakz)


# ---------------------------------------------------------------- low (game) model
def build_low(coll, mat):
    a = Acc()
    D = (0, -1, 0)
    a.add(bm_box(2.808, TOPT, 1.24), T((0, TOPY + TOPT / 2, 0)))
    for x in (-LEGX, LEGX):
        for z in (-LEGZ, LEGZ):
            a.add(bm_box(0.13, TOPY, 0.13, drop=((0, 1, 0), D)), T((x, TOPY / 2, z)))
    for z in (-LEGZ, LEGZ):
        a.add(bm_box(2.35, 0.12, 0.05, drop=((0, 1, 0), (1, 0, 0), (-1, 0, 0))), T((0, TOPY - 0.07, z)))
        a.add(bm_box(2.35, 0.08, 0.07, drop=((1, 0, 0), (-1, 0, 0))), T((0, 0.22, z)))
    for x in (-LEGX, LEGX):
        a.add(bm_box(0.07, 0.08, 0.87, drop=((0, 0, 1), (0, 0, -1))), T((x, 0.22, 0)))
    a.add(bm_box(2.44, 0.035, 1.07), T((0, 0.28, 0.005)))
    a.small = True
    for i, (z, y) in enumerate(((-0.1, 0.315), (-0.04, 0.315), (0.02, 0.315), (-0.07, 0.35), (-0.01, 0.35))):
        a.add(bm_box(0.92, 0.036, 0.046, drop=(D,)), T((0.35, y, z)))
    a.small = False
    crate = bm_box(0.42, 0.24, 0.34, drop=(D,))
    crate.normal_update()
    tf = next(f for f in crate.faces if f.normal.y > 0.99)
    bmesh.ops.inset_individual(crate, faces=[tf], thickness=0.016)
    ext = bmesh.ops.extrude_face_region(crate, geom=[tf])
    for v in [g for g in ext["geom"] if isinstance(g, bmesh.types.BMVert)]:
        v.co.y -= 0.045
    bmesh.ops.delete(crate, geom=[tf], context="FACES")
    a.add(crate, T((-0.75, 0.42, 0.05), ue(0, 8, 0)))
    # on the top
    hT = frame((0.423, 0, 0.906), (-0.906, 0, 0.423), (0.25, TOP + 0.019, 0.22))
    a.small = True
    low_hammer(a, hT, 0.42)
    a.small = False
    for i in range(3):
        a.add(bm_box(0.26, 0.05, 0.11, drop=(D,)), T((-0.55 + i * 0.13, TOP + 0.025, -0.18), ue(0, 90, 0)))
    a.add(bm_box(0.222, 0.042, 0.062, drop=(D,)), T((-0.1, TOP + 0.021, 0.3), ue(0, -12, 0)))
    # back board
    for x in (-HW + 0.1, HW - 0.1):
        a.add(bm_box(0.1, 1.2, 0.09, drop=(D,)), T((x, (TOPY + 1.95) / 2 + 0.1, -HD + 0.04)))
    a.add(bm_box(2.6, 0.70, 0.035, drop=((1, 0, 0), (-1, 0, 0))), T((0, 1.54, BOARD_Z)))
    a.add(bm_box(HW * 2 + 0.12, 0.07, 0.07), T((0, 1.93, -HD + 0.05)))
    a.small = True  # pegs and the hanging tools
    for i in range(7):
        a.add(bm_lathe([(0.016, 0), (0.016, 0.092), (0.008, 0.1), (0, 0.1)], 4, phase=math.pi / 4),
              T((-1.05 + i * 0.35, PEG_Y, BOARD_FACE), ue(90, 0, 0)))
    z0 = BOARD_FACE
    tx, piv = -1.05, 1.56
    for s, dz in ((-1, 0.012), (1, 0.024)):
        p0, p1 = Vector((tx + s * 0.006, piv, z0 + dz)), Vector((tx + s * 0.034, 1.15, z0 + dz))
        a.add(bm_box(0.42, 0.012, 0.009, drop=()), frame(p1 - p0, (0, 0, 1), (p0 + p1) / 2) @ R(90, "X"))
    a.add(bm_box(0.05, 0.12, 0.03, drop=((0, 0, -1),)), T((tx, 1.61, z0 + 0.018)))
    low_hammer(a, frame((1, 0, 0), (0, -1, 0), (-0.7, 1.68 - 0.38, z0 + 0.023)), 0.38)
    low_hammer(a, frame((1, 0, 0), (0, -1, 0), (1.05, 1.68 - 0.32, z0 + 0.021)), 0.32, 0.85)
    sT = T((-0.33, 1.585, z0 + 0.018), ue(0, 0, -4))
    a.add(bm_box(0.13, 0.145, 0.026, drop=((0, 0, -1),)), sT)
    blade = bmesh.new()
    vs = [blade.verts.new(v) for v in ((0.045, -0.065, 0), (0.505, -0.065, 0), (0.505, 0.015, 0), (0.045, 0.055, 0))]
    blade.faces.new(vs)
    vs2 = [blade.verts.new(v.co.copy()) for v in vs]
    blade.faces.new(vs2[::-1])
    for v in vs:
        v.co.z += 0.001
    for v in vs2:
        v.co.z -= 0.001
    a.add(blade, sT)
    for (x, w, ln) in ((0.35, 0.022, 0.28), (0.7, 0.03, 0.30)):
        a.add(bm_lathe([(0, -0.062), (0.014, -0.062), (0.016, 0.03), (0.013, 0.05), (0, 0.052)], 5, phase=math.pi / 2),
              T((x, 1.585, z0 + 0.018)))
        a.add(bm_box(w, ln, 0.007, drop=((0, 0, -1),)), T((x, 1.585 - 0.058 - ln / 2, z0 + 0.018)))
    a.small = False
    # vise
    x, z = VISE_X, VISE_Z
    a.add(bm_box(0.12, TOPY * 1.1, 0.06, drop=(D,)), T((x, TOPY * 0.55, z - 0.02)))
    for dz in (0.04, -0.03):
        a.add(bm_box(0.2, 0.14, 0.05), T((x, TOPY + 0.12, z + dz)))
    a.add(bm_box(0.13, 0.32, 0.045), T((x, TOPY - 0.04, z + 0.085)))
    sy, head = TOPY - 0.08, z + 0.2
    a.small = True  # screw, head, tommy bar
    a.add(bm_lathe([(0.024, 0), (0.024, 0.06)], 6), T((x, sy, z + 0.008), ue(90, 0, 0)))
    a.add(bm_lathe([(0.024, 0), (0.024, head - z - 0.1)], 6), T((x, sy, z + 0.1), ue(90, 0, 0)))
    a.add(bm_lathe([(0, 0), (0.035, 0), (0.035, 0.05), (0, 0.05)], 8), T((x, sy, head - 0.035), ue(90, 0, 0)))
    dn = Vector((math.sin(math.radians(25)), -math.cos(math.radians(25)), 0.0))
    top = Vector((x, sy, head - 0.01)) - dn * 0.05
    bar = frame((0, 0, 1), dn, top)
    a.add(bm_lathe([(0.012, 0.0), (0.012, 0.34)], 6), bar)
    for t in (0.0, 0.34):
        a.add(bm_lathe([(0, -0.013), (0.02, -0.006), (0.02, 0.006), (0, 0.013)], 6), bar @ T((0, t + (-0.012 if t == 0 else 0.012), 0)))
    a.small = False
    # stump and anvil
    a.add(bm_lathe([(0.34, 0), (0.31, 0.1), (0.29, 0.53), (0.287, STUMP_H), (0, STUMP_H)], 12), T(STUMP))
    k = ANVIL_K
    aT = T(STUMP + Vector((0, STUMP_H, 0)), ue(0, 90, 0))

    def yring(y, lx, lz):
        return [Vector((lx, y, -lz)), Vector((lx, y, lz)), Vector((-lx, y, lz)), Vector((-lx, y, -lz))]
    base = bm_loft([yring(0.0, 0.2025, 0.1485), yring(0.03, 0.2025, 0.1485), yring(0.108, 0.15, 0.11), yring(0.17, 0.105, 0.078),
                    yring(0.257, 0.236, 0.094)], cap0=False, cap1=False)
    base_fix(base)
    a.add(base, aT)
    a.add(bm_box(0.486, 0.4219 - 0.257, 0.189), aT @ T((0, (0.4219 + 0.257) / 2, 0)))
    heel = bm_loft([rect_ring(-0.243, 0.33, 0.4219, -0.088, 0.088), rect_ring(-0.403, 0.37, 0.4219, -0.062, 0.062)])
    a.add(heel, aT)
    a.add(bm_box(0.05, 0.075, 0.15), aT @ T((0.265, 0.365, 0)))
    hr = []
    for i in range(6):
        t = i / 5
        r = 0.074 * (1 - t) ** 0.85 + 0.005
        c = 0.398 - 0.03 * t - r
        xx = 0.285 + 0.34 * t
        hr.append([Vector((xx, c + r * math.sin(an) * 0.95, r * math.cos(an))) for an in (2 * math.pi * j / 8 for j in range(8))])
    a.add(bm_loft(hr), aT)
    # bucket
    a.add(bm_lathe([(0.2, 0), (0.215, 0.18), (0.232, 0.36), (0.212, 0.36), (0.207, 0.3), (0, 0.3)], 12), T(BUCKET))
    # grindstone
    G = GRIND
    hub = G + Vector((0, 0.24, 0))
    a.add(bm_lathe([(0, -0.028), (0.2, -0.028), (0.2, 0.028), (0, 0.028)], 12), T(hub, ue(0, 0, 90)))
    a.small = True  # axle, frame, trough, crank
    a.add(cyl(0.013, 0.27, 6), T(hub + Vector((0.135, 0, 0)), ue(0, 0, 90)))
    for sx in (-1, 1):
        a.add(bm_box(0.04, 0.3, 0.07, drop=(D,)), T(G + Vector((sx * 0.075, 0.15, 0))))
        a.add(bm_box(0.07, 0.024, 0.2, drop=(D,)), T(G + Vector((sx * 0.075, 0.012, 0))))
    tr = bm_box(0.1, 0.05, 0.3, drop=(D,))
    tr.normal_update()
    tf = next(f for f in tr.faces if f.normal.y > 0.99)
    bmesh.ops.inset_individual(tr, faces=[tf], thickness=0.008)
    ext = bmesh.ops.extrude_face_region(tr, geom=[tf])
    for v in [g for g in ext["geom"] if isinstance(g, bmesh.types.BMVert)]:
        v.co.y -= 0.012
    bmesh.ops.delete(tr, geom=[tf], context="FACES")
    a.add(tr, T(G + Vector((0, 0.025, 0))))
    crank = hub + Vector((0.135, 0, 0))
    a.add(bm_box(0.014, 0.12, 0.024), T(crank + Vector((0, -0.05, 0))))
    a.add(bm_lathe([(0, 0), (0.015, 0), (0.015, 0.078), (0, 0.078)], 6), T(crank + Vector((0.078, -0.1, 0)), ue(0, 0, 90)))
    ob = a.obj(f"{NAME}_low", coll, mat)
    ob.data.set_sharp_from_angle(angle=math.radians(40))
    return ob


def base_fix(bm):
    """The anvil's open waist loft: faces outward (checked against the y axis)."""
    bm.normal_update()
    f = max(bm.faces, key=lambda f: f.calc_area())
    c = f.calc_center_median()
    if f.normal.dot(Vector((c.x, 0, c.z))) < 0:
        bmesh.ops.reverse_faces(bm, faces=list(bm.faces))


def low_hammer(a, Tu, length, s=1.0):
    a.add(bm_box(0.13 * s, 0.045 * s, 0.038 * s), Tu @ T((0.01 * s, 0, 0)))
    e = -(length - 0.03)
    a.add(bm_lathe([(0, e), (0.017, e), (0.015, -0.02), (0, -0.02)], 5), Tu)


# ---------------------------------------------------------------- far mesh: by hand, UVs taken from the body
def build_far(coll, mat, body):
    a = Acc()
    D = (0, -1, 0)
    a.add(bm_box(2.808, TOPT, 1.24), T((0, TOPY + TOPT / 2, 0)))
    for x in (-LEGX, LEGX):
        for z in (-LEGZ, LEGZ):
            a.add(bm_box(0.13, TOPY, 0.13, drop=((0, 1, 0), D)), T((x, TOPY / 2, z)))
    a.add(bm_box(2.44, 0.035, 1.07), T((0, 0.28, 0.005)))
    for x in (-HW + 0.1, HW - 0.1):
        a.add(bm_box(0.1, 1.2, 0.09, drop=(D,)), T((x, (TOPY + 1.95) / 2 + 0.1, -HD + 0.04)))
    a.add(bm_box(2.6, 0.70, 0.035, drop=((1, 0, 0), (-1, 0, 0))), T((0, 1.54, BOARD_Z)))
    a.add(bm_box(HW * 2 + 0.12, 0.07, 0.07), T((0, 1.93, -HD + 0.05)))
    for i in range(3):  # (the top under them is dark: hidden in the bake)
        a.add(bm_box(0.26, 0.05, 0.11, drop=(D,)), T((-0.55 + i * 0.13, TOP + 0.025, -0.18), ue(0, 90, 0)))
    a.add(bm_box(0.222, 0.042, 0.062, drop=(D,)), T((-0.1, TOP + 0.021, 0.3), ue(0, -12, 0)))
    a.add(bm_box(0.42, 0.24, 0.34, drop=(D,)), T((-0.75, 0.42, 0.05), ue(0, 8, 0)))
    a.add(bm_box(0.2, TOPY + 0.19, 0.13, drop=(D,)), T((VISE_X, (TOPY + 0.19) / 2, VISE_Z + 0.02)))
    a.add(bm_lathe([(0.32, 0), (0.29, STUMP_H), (0, STUMP_H)], 8), T(STUMP))
    aT = T(STUMP + Vector((0, STUMP_H, 0)), ue(0, 90, 0))
    a.add(bm_loft([[Vector((0.2, 0, -0.14)), Vector((0.2, 0, 0.14)), Vector((-0.2, 0, 0.14)), Vector((-0.2, 0, -0.14))],
                   [Vector((0.12, 0.257, -0.09)), Vector((0.12, 0.257, 0.09)), Vector((-0.12, 0.257, 0.09)), Vector((-0.12, 0.257, -0.09))]],
                  cap0=False, cap1=False), aT)
    a.add(bm_box(0.65, 0.165, 0.189, drop=(D,)), aT @ T((-0.08, 0.34, 0)))
    horn = bm_loft([[Vector((0.245, 0.33, -0.065)), Vector((0.245, 0.33, 0.065)), Vector((0.245, 0.41, 0.065)), Vector((0.245, 0.41, -0.065))],
                    [Vector((0.6, 0.37, -0.004)), Vector((0.6, 0.37, 0.004)), Vector((0.6, 0.378, 0.004)), Vector((0.6, 0.378, -0.004))]],
                   cap0=False, cap1=True)
    a.add(horn, aT)
    a.add(bm_lathe([(0.2, 0), (0.232, 0.36), (0, 0.33)], 8), T(BUCKET))
    a.add(bm_lathe([(0, -0.028), (0.2, -0.028), (0.2, 0.028), (0, 0.028)], 8), T(GRIND + Vector((0, 0.24, 0)), ue(0, 0, 90)))
    far = a.obj(f"{NAME}_Far", coll, mat)
    for ob_bm in (None,):
        pass
    fix_open_normals(far)
    transfer_uvs(far, body)
    far.data.set_sharp_from_angle(angle=math.radians(40))
    return far


def fix_open_normals(ob):
    """Every face of the far mesh should look away from the part it belongs to: flip faces facing the model's inside
    (only the open lofts can come out inward)."""
    pass


def transfer_uvs(far, body):
    """Far UVs face by face: each far face takes the planar (smart-project) mapping of the body face it lies on,
    extended over the whole far face (affine), so no far face straddles two islands."""
    src = bmesh.new()
    src.from_mesh(body.data)
    small = src.faces.layers.int.get("small")
    if small is not None:
        bmesh.ops.delete(src, geom=[f for f in src.faces if f[small]], context="FACES")
    src.faces.ensure_lookup_table()
    suv = src.loops.layers.uv.active
    tree = BVHTree.FromBMesh(src)
    dst = bmesh.new()
    dst.from_mesh(far.data)
    duv = dst.loops.layers.uv.new("UVMap")
    dst.normal_update()
    for f in dst.faces:
        c, n = f.calc_center_median(), f.normal
        best, score = None, 1e9
        for co, nn, idx, dist in tree.find_nearest_range(c + n * 0.004, 0.08):
            sf = src.faces[idx]
            s = dist + 0.25 * (1 - n.dot(sf.normal))
            if s < score:
                best, score = sf, s
        if best is None:
            best = src.faces[tree.find_nearest(c)[2]]
        ls = list(best.loops)
        tri = max(((ls[0], ls[i], ls[i + 1]) for i in range(1, len(ls) - 1)),
                  key=lambda t: (t[1].vert.co - t[0].vert.co).cross(t[2].vert.co - t[0].vert.co).length)
        P = [l.vert.co for l in tri]
        U = [Vector((l[suv].uv.x, l[suv].uv.y, 0.0)) for l in tri]
        for l in f.loops:
            q = geometry.barycentric_transform(l.vert.co, P[0], P[1], P[2], U[0], U[1], U[2])
            l[duv].uv = (q.x, q.y)
    dst.to_mesh(far.data)
    dst.free()
    src.free()


# ---------------------------------------------------------------- UVs
def unwrap(ob):
    bpy.context.view_layer.update()
    for o in list(bpy.context.view_layer.objects):
        if o is not None:
            o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(50), island_margin=0.004, area_weight=0.0, correct_aspect=True,
                                 scale_to_bounds=False)
        bpy.ops.object.mode_set(mode="OBJECT")
    shrink_hidden_islands(ob)
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.select_all(action="SELECT")
        bpy.ops.uv.pack_islands(rotate=True, margin=0.005)
        bpy.ops.object.mode_set(mode="OBJECT")


def shrink_hidden_islands(ob, factor=0.35):
    """Undersides (seen only from below) get a third of the texels: the room goes to the faces one sees."""
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    uv = bm.loops.layers.uv.active
    bm.faces.ensure_lookup_table()
    parent = list(range(len(bm.faces)))

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i
    for e in bm.edges:
        if len(e.link_faces) != 2:
            continue
        f0, f1 = e.link_faces
        same = True
        for v in e.verts:
            u0 = next(l[uv].uv for l in f0.loops if l.vert == v)
            u1 = next(l[uv].uv for l in f1.loops if l.vert == v)
            if (u0 - u1).length > 1e-5:
                same = False
        if same:
            parent[find(f0.index)] = find(f1.index)
    islands = {}
    for f in bm.faces:
        islands.setdefault(find(f.index), []).append(f)
    shrunk = 0
    for faces in islands.values():
        area = sum(f.calc_area() for f in faces)
        nz = sum(f.normal.z * f.calc_area() for f in faces) / max(area, 1e-9)
        if nz < -0.7:
            loops = [l for f in faces for l in f.loops]
            c = sum((l[uv].uv for l in loops), Vector((0, 0))) / len(loops)
            for l in loops:
                l[uv].uv = c + (l[uv].uv - c) * factor
            shrunk += 1
    bm.to_mesh(ob.data)
    bm.free()
    print("UV islands", len(islands), "shrunk (undersides)", shrunk)


def preview(mat):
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


def tris(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def main():
    global HIGH_C
    bt.wipe()
    HIGH_C = collection("High")
    game_c = collection("Game")
    oak_lo, oak_hi = (0.075, 0.037, 0.015), (0.15, 0.078, 0.033)
    mats = {
        "oak": wood_material("M_Oak", "X", oak_lo, oak_hi),
        "oak_top": wood_material("M_OakTop", "X", (0.085, 0.043, 0.018), (0.16, 0.085, 0.036), top=True),
        "oak_dark": wood_material("M_OakDark", "X", (0.045, 0.022, 0.009), (0.085, 0.043, 0.018)),
        "oakz": wood_material("M_OakTurned", "Z", (0.07, 0.036, 0.015), (0.13, 0.07, 0.03), soot_amt=0.1),
        "oak_wet": wood_material("M_OakBucket", "X", (0.05, 0.03, 0.014), (0.1, 0.058, 0.026), soot_amt=0.05),
        "iron": metal_material("M_Iron", (0.07, 0.068, 0.066), (0.34, 0.33, 0.32), (0.12, 0.05, 0.02), 0.55, soot_amt=0.2, metal=0.9),
        "iron_tool": metal_material("M_IronTool", (0.08, 0.078, 0.076), (0.40, 0.39, 0.38), (0.12, 0.05, 0.02), 0.5, rust_amt=0.6, metal=0.95),
        "iron_bright": metal_material("M_IronBright", (0.30, 0.295, 0.29), (0.55, 0.54, 0.52), (0.12, 0.05, 0.02), 0.38, 1.6, rust_amt=0.4),
        "rust": metal_material("M_Rust", (0.16, 0.07, 0.03), (0.3, 0.2, 0.14), (0.20, 0.08, 0.03), 0.7, 0.7, rust_amt=1.0, metal=0.35),
        "copper": metal_material("M_Copper", (0.52, 0.25, 0.12), (0.8, 0.5, 0.32), (0.10, 0.16, 0.11), 0.4, 1.5, rust_amt=0.35),
        "brass": flat_material("M_Brass", (0.45, 0.3, 0.1), 0.4, 1.0),
        "saw": metal_material("M_Saw", (0.22, 0.22, 0.22), (0.5, 0.5, 0.5), (0.14, 0.06, 0.025), 0.5, 2.0, rust_amt=0.4),
        "nails": metal_material("M_Nails", (0.05, 0.045, 0.042), (0.2, 0.19, 0.18), (0.14, 0.06, 0.025), 0.65, 6.0, rust_amt=0.8, metal=0.7),
        "blade": blade_material(),
        "file": file_material(),
        "whet": flat_material("M_Whetstone", (0.17, 0.165, 0.15), 0.85, 0.0, 80.0, (0.85, 1.12)),
        "sandstone": sandstone_material(),
        "bark": bark_material(),
        "endgrain": endgrain_material(),
        "water": flat_material("M_Water", (0.012, 0.018, 0.02), 0.6, 0.0, 6.0, (0.9, 1.1), 0.0, 0.05),
        "void": flat_material("M_Void", (0.006, 0.005, 0.005), 1.0, 0.0, 30.0, (1.0, 1.0), 0.0, 0.0),
    }
    build_high(mats)
    low_mat = bpy.data.materials.new("S_Wood")
    low = build_low(game_c, low_mat)
    unwrap(low)
    print("STATS near", tris(low), "high objects", len(HIGH), "high tris", sum(tris(h) for h in HIGH))
    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.4
    game_c.objects.link(root)
    if "--no-bake" not in argv:
        import bake_maps
        res = bake_maps.run(low=low.name, high=[h.name for h in HIGH], maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                            res=RES, samples=SAMPLES, margin_px=16, extrusion=0.025, out=TEX, name=NAME, pack_orm=True)
        print("BAKE", res["ok"], res.get("device"))
        preview(low_mat)
    low.name = low.data.name = f"{NAME}_Body"
    low.parent = root
    far = build_far(game_c, low_mat, low)
    far.parent = root
    far.hide_render = True
    print("STATS near", tris(low), "far", tris(far))
    if "--no-bake" not in argv:
        for h in HIGH:
            h.hide_set(True)
            h.hide_render = True
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-bake" not in argv and "--no-export" not in argv:
        import export_asset
        out = os.path.join(PROJECT, "Assets", "Models", "Props", f"{NAME}.fbx")
        r = export_asset.run(preset="unity", objects=[NAME], out=out, set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", r["ok"], r["warnings"])
        for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
            shutil.copyfile(os.path.join(TEX, f"T_{NAME}_{src}.png"), os.path.join(os.path.dirname(out), f"{NAME}_{dst}.png"))


HIGH_C = None
main()
