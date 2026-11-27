"""Worker's cottage for Battle of Ages (docs/MODELS.md §4.2): a detailed high model baked onto a light game mesh.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Buildings/WorkerHouse.py -- [--res 4096] [--samples 64] [--no-export]
Writes textures/T_WorkerHouse_*.png, WorkerHouse.blend and Assets/Models/Buildings/WorkerHouse.fbx (+ Socket_ChimneyTop).
The design and sizes of the code-built cottage it replaces (Utils/WorkerHouseBuilder): walls 3 x 3 m, sill 0.38 m, wall
plate 2.5 m, a 45-degree thatched roof with its ridge along X at 4 m, gables at x = +-1.5, the door in the front (-Y in
Blender, +Z in the game), a small window beside it, shuttered windows in both gables, a stone chimney outside the back
wall, a woodpile, a barrel and a door step. High: separate oak beams (grain along each), lime plaster panels, single
plinth stones, thatch courses with a ragged eave and a bound ridge, a plank door with strap hinges. Blender: up = +Z.
"""
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
for sub in ("blender-texture-baking", "blender-export-pipelines"):
    sys.path.insert(0, os.path.join(SKILLS, sub, "scripts"))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers: mnode, ramp, mix, ramp_value, wipe)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 4096
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
TEX = os.path.join(HERE, "textures")
rng = random.Random(4242)

W = D = 1.5                 # half width / depth of the walls
SILL, PLATE = 0.38, 2.5     # sill top, wall-plate top
RIDGE = PLATE + D           # 45-degree roof: underside ridge
EAVE, VERGE, THATCH = 0.45, 0.35, 0.3
COURSES = 7
COURSE = ((D + EAVE) / math.sqrt(0.5) + 0.12) / COURSES  # slope length of one thatch course (high and low agree)
CHIMNEY = Vector((-0.78, D + 0.27, 0.0))   # (game x 0.78, z -1.77)
CHIMNEY_TOP = RIDGE + 0.62


# ---------------------------------------------------------------- small helpers
def collection(name):
    c = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(c)
    return c


def obj_from_bm(name, bm, coll, mat, matrix=None, smooth=True):
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    if smooth:
        me.shade_smooth()
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    if matrix is not None:
        ob.matrix_world = matrix
    coll.objects.link(ob)
    return ob


def box_bm(sx, sy, sz, bevel=0.0, segs=1):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector((v.co.x * sx, v.co.y * sy, v.co.z * sz))
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=segs, profile=0.5, affect="EDGES", clamp_overlap=True)
    return bm


def frame(p0, p1, normal):
    """Matrix at the middle of p0-p1: local X along the beam, local Z along normal (out of the wall)."""
    x = (p1 - p0).normalized()
    z = (normal - x * normal.dot(x)).normalized()
    y = z.cross(x)
    m = Matrix((x, y, z)).transposed().to_4x4()
    m.translation = (p0 + p1) / 2
    return m


def roll_bm(p0, p1, radius, rings, segs, lump, seed):
    """A rolled bundle of thatch from p0 to p1 (local roof frame), capped, lumpy if lump > 0."""
    bm = bmesh.new()
    p0, p1 = Vector(p0), Vector(p1)
    ax = (p1 - p0).normalized()
    a = Vector((0, 0, 1)) if abs(ax.z) < 0.9 else Vector((1, 0, 0))
    u = ax.cross(a).normalized()
    w = ax.cross(u)
    loops = []
    for k in range(rings + 1):
        c = p0.lerp(p1, k / rings)
        ring = []
        for j in range(segs):
            ang = 2 * math.pi * j / segs
            d = u * math.cos(ang) + w * math.sin(ang)
            r = radius * (1 + lump * noise.noise(c * 5 + d * 1.5 + Vector((seed, 0, 0))))
            ring.append(bm.verts.new(c + d * r))
        loops.append(ring)
    for k in range(rings):
        for j in range(segs):
            bm.faces.new((loops[k][j], loops[k][(j + 1) % segs], loops[k + 1][(j + 1) % segs], loops[k + 1][j]))
    bm.faces.new(loops[0][::-1])
    bm.faces.new(loops[-1])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def ridge_cap_bm(nu, rows, extra, pointed):
    """The ridge's own layer over the top of a roof side, down to a pointed (scalloped) edge, in the side's frame."""
    bm = bmesh.new()
    grid = []
    for j in range(rows + 1):
        row = []
        for i in range(nu + 1):
            x = -(W + VERGE) + 2 * (W + VERGE) * i / nu
            tri = abs(((x / 0.34) % 1.0) - 0.5) * 2  # 0 at a point, 1 between
            edge = 0.62 - (0.16 * tri if pointed else 0.08)
            v = -0.06 + (edge + 0.06) * j / rows
            row.append(bm.verts.new((x, v, THATCH + extra * (1 - 0.4 * (j / rows) ** 2))))
        grid.append(row)
    for j in range(rows):
        for i in range(nu):
            bm.faces.new((grid[j][i], grid[j][i + 1], grid[j + 1][i + 1], grid[j + 1][i]))
    ext = bmesh.ops.extrude_face_region(bm, geom=list(bm.faces), use_keep_orig=True)
    for e in ext["geom"]:
        if isinstance(e, bmesh.types.BMVert):
            e.co.z = THATCH - 0.05
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


class Acc:
    def __init__(self):
        self.bm = bmesh.new()

    def add(self, piece, matrix=Matrix()):
        piece.transform(matrix)
        me = bpy.data.meshes.new("_t")
        piece.to_mesh(me)
        piece.free()
        self.bm.from_mesh(me)
        bpy.data.meshes.remove(me)

    def obj(self, name, coll, mat, smooth=True):
        return obj_from_bm(name, self.bm, coll, mat, smooth=smooth)


# ---------------------------------------------------------------- materials (Cycles procedurals, baked)
def new_mat(name):
    m = bpy.data.materials.new(name)
    nt = m.node_tree
    return m, nt, next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")


def noise_tex(nt, vec, scale, detail=4.0, rough=0.55):
    n = nt.nodes.new("ShaderNodeTexNoise")
    if vec is not None:
        nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail
    n.inputs["Roughness"].default_value = rough
    return n.outputs["Fac"]


def mapping(nt, vec, scale):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Scale"].default_value = scale
    nt.links.new(vec, m.inputs["Vector"])
    return m.outputs["Vector"]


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


def world_z(nt):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Position"], sep.inputs[0])
    return sep.outputs["Z"]


def bump(nt, bsdf, h, strength, dist):
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = strength
    b.inputs["Distance"].default_value = dist
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def oak_material(name="M_Oak", light=False):
    """Old oak beams: grain along local X, per-beam tint, silver-grey weathering, checks along the grain, worn edges."""
    m, nt, bsdf = new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    info = nt.nodes.new("ShaderNodeObjectInfo")
    p = tc.outputs["Object"]
    fib = noise_tex(nt, mapping(nt, p, (0.03, 1.0, 1.0)), 70.0, 6.0, 0.6)
    streak = noise_tex(nt, mapping(nt, p, (0.06, 1.0, 1.0)), 14.0, 3.0)
    chk = noise_tex(nt, mapping(nt, p, (0.05, 1.0, 1.0)), 9.0, 2.0)
    check = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, bt.mnode(nt, "ABSOLUTE", bt.mnode(nt, "SUBTRACT", chk, 0.5)), 0.0, 0.025))
    blot = noise_tex(nt, p, 3.0, 3.0)
    lo, hi = ((0.17, 0.095, 0.045), (0.28, 0.165, 0.08)) if light else ((0.070, 0.038, 0.017), (0.135, 0.075, 0.034))
    col = bt.ramp(nt, info.outputs["Random"], [(0.0, lo), (1.0, hi)])
    col = bt.mix(nt, col, bt.ramp(nt, fib, [(0.3, 0.8), (0.7, 1.12)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, streak, [(0.3, 0.85), (0.7, 1.1)]), 1.0, "MULTIPLY")
    grey = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, blot, 0.4, 0.7), 0.25)
    col = bt.mix(nt, col, (0.15, 0.12, 0.09), grey)
    wear = bt.mnode(nt, "MULTIPLY", edge_mask(nt, 0.008, 6.0), bt.ramp_value(nt, noise_tex(nt, p, 40.0), 0.45, 0.6), clamp=True)
    col = bt.mix(nt, col, (0.24, 0.20, 0.15), bt.mnode(nt, "MULTIPLY", wear, 0.5))
    col = bt.mix(nt, col, (0.015, 0.01, 0.007), bt.mnode(nt, "MULTIPLY", check, 0.9))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.05))
    col = bt.mix(nt, col, (0.02, 0.016, 0.012), bt.mnode(nt, "MULTIPLY", cav, 0.8, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", 0.72, bt.mnode(nt, "MULTIPLY", fib, 0.2)), bsdf.inputs["Roughness"])
    h = bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", fib, 0.6), bt.mnode(nt, "MULTIPLY", streak, 0.3)),
                 bt.mnode(nt, "MULTIPLY", check, 0.8))
    bump(nt, bsdf, h, 0.6, 0.004)
    return m


def plaster_material():
    """Lime-washed daub: warm white, blotchy, flaking to the brown daub in places, splashed dark at the foot."""
    m, nt, bsdf = new_mat("M_Plaster")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    p = tc.outputs["Object"]
    n1, n2 = noise_tex(nt, p, 3.0, 4.0), noise_tex(nt, p, 18.0, 5.0)
    flake = bt.ramp_value(nt, noise_tex(nt, p, 5.0, 6.0, 0.65), 0.66, 0.72)
    col = bt.ramp(nt, n1, [(0.3, (0.56, 0.47, 0.33)), (0.7, (0.69, 0.60, 0.44))])  # warm lime wash
    col = bt.mix(nt, col, bt.ramp(nt, n2, [(0.3, 0.92), (0.7, 1.04)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, (0.24, 0.17, 0.10), flake)
    z = world_z(nt)
    splash = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, z, 0.4, 1.1)),
                      bt.ramp_value(nt, noise_tex(nt, p, 6.0, 4.0), 0.3, 0.7))
    col = bt.mix(nt, col, (0.20, 0.16, 0.11), bt.mnode(nt, "MULTIPLY", splash, 0.75))
    streaks = bt.ramp_value(nt, noise_tex(nt, mapping(nt, p, (4.0, 4.0, 0.25)), 6.0, 3.0), 0.55, 0.75)  # rain runs down
    col = bt.mix(nt, col, (0.32, 0.29, 0.24), bt.mnode(nt, "MULTIPLY", streaks, 0.35))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.12))
    col = bt.mix(nt, col, (0.16, 0.13, 0.10), bt.mnode(nt, "MULTIPLY", cav, 0.9, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.92
    bump(nt, bsdf, bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "MULTIPLY", n2, 0.6), bt.mnode(nt, "MULTIPLY", flake, 0.5)), 0.5, 0.006)
    return m


def stone_material():
    """Field stones: a tint per stone (random per island), grit, lichen on top faces, mud low down; dark mortar."""
    m, nt, bsdf = new_mat("M_Stone")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    p = tc.outputs["Object"]
    isl = geo.outputs["Random Per Island"]
    col = bt.ramp(nt, isl, [(0.0, (0.085, 0.082, 0.078)), (0.4, (0.15, 0.14, 0.125)), (0.7, (0.12, 0.10, 0.08)), (1.0, (0.17, 0.15, 0.12))])
    grit = noise_tex(nt, p, 40.0, 6.0, 0.7)
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.82), (0.7, 1.12)]), 1.0, "MULTIPLY")
    nz = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Normal"], nz.inputs[0])
    lichen = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, nz.outputs["Z"], 0.3, 0.8),
                      bt.ramp_value(nt, noise_tex(nt, p, 9.0, 4.0), 0.55, 0.7))
    col = bt.mix(nt, col, (0.22, 0.24, 0.13), bt.mnode(nt, "MULTIPLY", lichen, 0.7))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.06))
    col = bt.mix(nt, col, (0.04, 0.035, 0.03), bt.mnode(nt, "MULTIPLY", cav, 1.1, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.85
    bump(nt, bsdf, grit, 0.4, 0.004)
    return m


def flat_material(name, colour, rough=0.9, metal=0.0):
    m, nt, bsdf = new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    n = noise_tex(nt, tc.outputs["Object"], 30.0, 4.0)
    col = bt.mix(nt, colour, bt.ramp(nt, n, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.04))
    col = bt.mix(nt, col, (0.01, 0.01, 0.01), bt.mnode(nt, "MULTIPLY", cav, 0.8, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = metal
    bump(nt, bsdf, n, 0.3, 0.002)
    return m


def thatch_material():
    """Straw laid down the slope (local Y of each roof side): long strands, darker old courses low down, moss patches."""
    m, nt, bsdf = new_mat("M_Thatch")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    p = tc.outputs["Object"]
    strands = noise_tex(nt, mapping(nt, p, (1.0, 0.025, 1.0)), 260.0, 5.0, 0.65)
    fine = noise_tex(nt, mapping(nt, p, (1.0, 0.05, 1.0)), 700.0, 2.0, 0.5)
    clumps = noise_tex(nt, mapping(nt, p, (1.0, 0.12, 1.0)), 26.0, 3.0)
    big = noise_tex(nt, p, 1.4, 3.0)
    col = bt.ramp(nt, big, [(0.25, (0.20, 0.15, 0.075)), (0.6, (0.33, 0.25, 0.12)), (0.85, (0.44, 0.33, 0.16))])
    grey = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, noise_tex(nt, p, 0.9, 3.0), 0.45, 0.7), 0.4)
    col = bt.mix(nt, col, (0.17, 0.15, 0.12), grey)
    col = bt.mix(nt, col, bt.ramp(nt, strands, [(0.2, 0.42), (0.55, 1.0), (0.8, 1.35)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, fine, [(0.3, 0.75), (0.7, 1.2)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, clumps, [(0.3, 0.75), (0.7, 1.12)]), 1.0, "MULTIPLY")
    moss = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, noise_tex(nt, p, 2.8, 5.0, 0.6), 0.6, 0.72),
                    bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, world_z(nt), 2.6, 3.6)))
    col = bt.mix(nt, col, (0.09, 0.11, 0.045), bt.mnode(nt, "MULTIPLY", moss, 0.8))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.15))
    col = bt.mix(nt, col, (0.03, 0.022, 0.014), bt.mnode(nt, "MULTIPLY", cav, 1.0, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", 0.75, bt.mnode(nt, "MULTIPLY", strands, 0.2)), bsdf.inputs["Roughness"])
    bump(nt, bsdf, bt.mnode(nt, "ADD", bt.mnode(nt, "ADD", strands, bt.mnode(nt, "MULTIPLY", fine, 0.5)),
                             bt.mnode(nt, "MULTIPLY", clumps, 0.6)), 1.0, 0.015)
    return m


# ---------------------------------------------------------------- high model
def stone(rnd, size):
    """A rounded field stone: a subdivided box pulled toward an ellipsoid, then dented."""
    bm = box_bm(*size)
    bmesh.ops.subdivide_edges(bm, edges=list(bm.edges), cuts=3, use_grid_fill=True)
    seed = Vector((rnd.uniform(0, 100), rnd.uniform(0, 100), rnd.uniform(0, 100)))
    half = Vector(size) / 2
    for v in bm.verts:
        n = Vector((v.co.x / half.x, v.co.y / half.y, v.co.z / half.z))
        sph = n.normalized() if n.length > 1e-6 else n
        r = Vector((sph.x * half.x, sph.y * half.y, sph.z * half.z))
        v.co = v.co.lerp(r, 0.45)
        v.co += v.co.normalized() * 0.012 * noise.noise(v.co * 18 + seed) if v.co.length > 1e-6 else Vector()
    return bm


def build_high(coll, mats):
    oak, door_oak, plaster, stone_m, thatch, iron, void = (mats[k] for k in ("oak", "plank", "plaster", "stone", "thatch", "iron", "void"))
    rnd = random.Random(7)
    highs = []

    # plinth: two courses of field stones round the walls, dark mortar behind
    stones = Acc()
    for course, (z0, h) in enumerate(((-0.30, 0.26), (-0.05, 0.24))):
        for side in range(4):
            length = 2 * (W + 0.12)
            x = -length / 2 + (course * 0.12)
            while x < length / 2 - 0.05:
                w = rnd.uniform(0.22, 0.38)
                w = min(w, length / 2 - x)
                if w < 0.08:
                    break
                st = stone(rnd, (w - 0.02, rnd.uniform(0.2, 0.28), h - rnd.uniform(0.0, 0.04)))
                c = Vector((x + w / 2, -(D + 0.04), z0 + h / 2))
                rot = Matrix.Rotation(side * math.pi / 2, 4, "Z")
                stones.add(st, rot @ Matrix.Translation(c) @ Matrix.Rotation(rnd.uniform(-0.06, 0.06), 4, "Y"))
                x += w
    highs.append(stones.obj("hi_stones", coll, stone_m))
    mortar = box_bm(2 * W + 0.12, 2 * D + 0.12, 0.5)
    highs.append(obj_from_bm("hi_mortar", mortar, coll, mats["mortar"], Matrix.Translation((0, 0, -0.06))))

    # walls: plaster faces (the panels between the beams)
    walls = box_bm(2 * W, 2 * D, PLATE - SILL + 0.18)
    highs.append(obj_from_bm("hi_walls", walls, coll, plaster, Matrix.Translation((0, 0, (SILL - 0.18 + PLATE) / 2))))
    gab = Acc()
    for sx in (-1, 1):
        g = bmesh.new()
        vs = [g.verts.new(v) for v in ((0, -D, PLATE), (0, D, PLATE), (0, 0, RIDGE))]
        g.faces.new(vs if sx > 0 else vs[::-1])
        bmesh.ops.solidify(g, geom=list(g.faces), thickness=0.04)
        gab.add(g, Matrix.Translation((sx * W, 0, 0)))
    highs.append(gab.obj("hi_gables", coll, plaster))

    # timber frame (each beam its own object: grain along it, its own tint)
    beams = []
    out = 0.03

    def beam(p0, p1, wdt, normal, dep=0.12, mat=oak):
        p0, p1 = Vector(p0), Vector(p1)
        L = (p1 - p0).length
        bm = box_bm(L, wdt, dep, 0.01, 1)
        for v in bm.verts:  # a little hand-hewn unevenness
            v.co += Vector((0, 0.006 * noise.noise(v.co * 3 + p0), 0.006 * noise.noise(v.co * 3 + p1)))
        n = Vector(normal)
        m = frame(p0, p1, n)
        m.translation += n * (out - dep / 2 + 0.0)
        ob = obj_from_bm(f"beam{len(beams)}", bm, coll, mat, m)
        beams.append(ob)
        return ob

    sides = [  # (normal, point at u along the wall from outside, z)
        (Vector((0, -1, 0)), lambda u, z: Vector((u, -D, z))),
        (Vector((1, 0, 0)), lambda u, z: Vector((W, u, z))),
        (Vector((0, 1, 0)), lambda u, z: Vector((-u, D, z))),
        (Vector((-1, 0, 0)), lambda u, z: Vector((-W, -u, z))),
    ]
    for si, (n, P) in enumerate(sides):
        beam(P(-W - 0.1, SILL - 0.1), P(W + 0.1, SILL - 0.1), 0.2, n)        # sill
        beam(P(-W - 0.1, PLATE - 0.08), P(W + 0.1, PLATE - 0.08), 0.16, n)  # wall plate
        for u in (-W + 0.02, W - 0.02):                                       # corner posts
            beam(P(u, SILL), P(u, PLATE - 0.16), 0.18, n, 0.16)
        if si == 0:  # front: door posts, lintel, rails beside, braces, the small window's frame
            for u in (-0.5, 0.5):
                beam(P(u, SILL), P(u, PLATE - 0.16), 0.15, n)
            beam(P(-0.5, 2.19), P(0.5, 2.19), 0.12, n)
            beam(P(0.5, 1.10), P(W, 1.10), 0.11, n)
            beam(P(-W, 1.30), P(-0.5, 1.30), 0.11, n)
            beam(P(-W + 0.1, SILL), P(-0.55, 1.25), 0.11, n)
            beam(P(W - 0.1, 2.40), P(1.25, 1.75), 0.1, n)
            for u in (0.79, 1.15):
                beam(P(u, 1.10), P(u, 1.74), 0.07, n)
            beam(P(0.79, 1.74), P(1.15, 1.74), 0.07, n)
        elif si in (1, 3):  # gables: window posts, sill and head rails, braces, king post above
            for u in (-0.33, 0.33):
                beam(P(u, SILL), P(u, PLATE - 0.16), 0.12, n)
            beam(P(-W, 1.06), P(W, 1.06), 0.1, n)
            beam(P(-0.33, 1.73), P(0.33, 1.73), 0.1, n)
            beam(P(-W + 0.1, SILL), P(-0.38, 1.0), 0.1, n)
            beam(P(W - 0.1, SILL), P(0.38, 1.0), 0.1, n)
            beam(P(0, PLATE), P(0, RIDGE - 0.1), 0.14, n)                       # king post
            beam(P(-1.1, PLATE + 0.35), P(1.1, PLATE + 0.35), 0.1, n)           # collar
            beam(P(-D - 0.05, PLATE - 0.02), P(0, RIDGE + 0.02), 0.16, n, 0.1)  # bargeboards under the verge
            beam(P(D + 0.05, PLATE - 0.02), P(0, RIDGE + 0.02), 0.16, n, 0.1)
        else:  # back: rails and a cross brace
            beam(P(-W, 1.3), P(W, 1.3), 0.11, n)
            beam(P(-W + 0.1, SILL), P(-0.2, 1.25), 0.1, n)
            beam(P(W - 0.1, SILL), P(0.2, 1.25), 0.1, n)
            beam(P(-0.2, 1.35), P(-W + 0.15, PLATE - 0.18), 0.1, n)
            beam(P(0.2, 1.35), P(W - 0.15, PLATE - 0.18), 0.1, n)
    highs += beams

    # windows: a dark hole, a cross mullion; gable windows get shutters swung open against the wall
    win = Acc()
    hole = Acc()
    for si, u0, z0, z1, wdt, shut in ((0, 0.97, 1.155, 1.685, 0.32, False), (1, 0.0, 1.105, 1.685, 0.5, True),
                                      (3, 0.0, 1.105, 1.685, 0.5, True)):
        n, P = sides[si]
        c = P(u0, (z0 + z1) / 2)
        m = frame(P(u0 - 1, 0), P(u0 + 1, 0), n)
        m.translation = c
        hole.add(box_bm(wdt, z1 - z0, 0.06), m @ Matrix.Translation((0, 0, -0.026)))  # face 4 mm proud of the plaster
        win.add(box_bm(wdt, 0.035, 0.04), m @ Matrix.Translation((0, 0, 0.02)))
        win.add(box_bm(0.035, z1 - z0, 0.04), m @ Matrix.Translation((0, 0, 0.02)))
        win.add(box_bm(wdt + 0.12, 0.05, 0.08, 0.008), m @ Matrix.Translation((0, -(z1 - z0) / 2 - 0.03, 0.04)))  # sill board
        if shut:
            for s in (-1, 1):
                sh = Acc()
                for k in range(3):
                    sh.add(box_bm(wdt / 2 / 3 - 0.004, z1 - z0 + 0.04, 0.025, 0.004), Matrix.Translation(((k - 1) * wdt / 6, 0, 0)))
                for zz in (-0.18, 0.18):
                    sh.add(box_bm(wdt / 2 - 0.02, 0.06, 0.02, 0.004), Matrix.Translation((0, zz, 0.02)))
                win.add(sh.bm.copy(), m @ Matrix.Translation((s * (wdt / 2 + wdt / 4 + 0.03), 0, 0.03)))
                sh.bm.free()
    highs.append(win.obj("hi_windows", coll, door_oak))
    highs.append(hole.obj("hi_holes", coll, void))

    # door: five planks, two ledges and a brace, strap hinges with nails, a ring; a dark gap round it; a step stone.
    # Built across (X) / up (Y) / out of the front wall (Z), in front of the plaster like the beams.
    door_m = Matrix.Translation(sides[0][1](0, 0)) @ Matrix(((1, 0, 0, 0), (0, 0, -1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
    door = Acc()
    pw = 0.86 / 5
    for k in range(5):
        door.add(box_bm(pw - 0.008, 2.14 - SILL - 0.02, 0.045, 0.006, 1),
                 Matrix.Translation((-0.43 + pw * (k + 0.5), (SILL + 2.14) / 2, 0.025 + rnd.uniform(-0.004, 0.004))))
    for zz in (0.75, 1.85):
        door.add(box_bm(0.8, 0.12, 0.03, 0.006), Matrix.Translation((0, zz, 0.055)))
    door.add(box_bm(1.2, 0.1, 0.03, 0.006), Matrix.Translation((0, 1.3, 0.055)) @ Matrix.Rotation(math.atan2(1.0, 0.7), 4, "Z"))
    highs.append(door.obj("hi_door", coll, door_oak))
    highs[-1].matrix_world = door_m
    hw = Acc()
    for zz in (0.75, 1.85):
        hw.add(box_bm(0.55, 0.05, 0.008, 0.002), Matrix.Translation((-0.15, zz, 0.075)))
        for k in range(4):
            dome = bmesh.new()
            bmesh.ops.create_uvsphere(dome, u_segments=8, v_segments=4, radius=0.009)
            hw.add(dome, Matrix.Translation((-0.38 + k * 0.13, zz, 0.08)))
    for i in range(16):
        a = 2 * math.pi * i / 16
        bead = bmesh.new()
        bmesh.ops.create_uvsphere(bead, u_segments=6, v_segments=4, radius=0.009)
        hw.add(bead, Matrix.Translation((0.3 + 0.05 * math.sin(a), 1.15 - 0.05 * math.cos(a), 0.085)))
    highs.append(hw.obj("hi_doorIron", coll, iron))
    highs[-1].matrix_world = door_m
    gap = box_bm(0.92, 2.14 - SILL + 0.04, 0.01)
    highs.append(obj_from_bm("hi_doorGap", gap, coll, void, door_m @ Matrix.Translation((0, (SILL + 2.14) / 2, 0.003))))
    step = stone(rnd, (1.0, 0.42, 0.2))
    highs.append(obj_from_bm("hi_step", step, coll, stone_m, Matrix.Translation((0, -D - 0.32, 0.06))))

    # roof: two thatch slabs laid in courses, the eave ragged, rounded over the verges; a bound ridge roll
    c45 = math.sqrt(0.5)
    U = (D + EAVE) / c45  # slope length from the ridge to the eave
    for s in (-1, 1):
        nu, nv = 70, 48
        g = bmesh.new()
        grid = []
        for j in range(nv + 1):
            v = j / nv * (U + 0.12) - 0.06
            row = []
            for i in range(nu + 1):
                x = -(W + VERGE) + 2 * (W + VERGE) * i / nu
                t = THATCH
                course = ((v + 0.06) % COURSE) / COURSE
                t += 0.03 * course ** 1.5 - 0.01                      # each course steps out (a soft shadow line below)
                if j == nv or (v + 0.06) > COURSE * (COURSES - 1):
                    t += 0.05 * ((v + 0.06) - COURSE * (COURSES - 1)) / COURSE  # the eave course swells into a lip
                t += 0.025 * noise.noise(Vector((x * 3, v * 3, s)))  # lumpy
                edge = min(x + W + VERGE, W + VERGE - x)
                if edge < 0.25:                                       # rolled over the verge
                    t *= 0.35 + 0.65 * math.sqrt(max(0.0, edge / 0.25))
                vv = v
                if j == nv:                                           # ragged eave
                    vv += 0.06 * noise.noise(Vector((x * 6, 0.3, s))) + 0.03
                row.append(g.verts.new((x, vv, t)))
            grid.append(row)
        for j in range(nv):
            for i in range(nu):
                g.faces.new((grid[j][i], grid[j][i + 1], grid[j + 1][i + 1], grid[j + 1][i]))
        # bottom face (flat, the underside of the thatch) by extruding down to z = 0
        top = list(g.faces)
        ext = bmesh.ops.extrude_face_region(g, geom=top, use_keep_orig=True)
        newv = [e for e in ext["geom"] if isinstance(e, bmesh.types.BMVert)]
        for v in newv:
            v.co.z = 0.0
        bmesh.ops.recalc_face_normals(g, faces=list(g.faces))
        # local Y down the slope, Z out of it: place at the ridge
        down = Vector((0, s * c45, -c45))
        outn = Vector((0, s * c45, c45))
        m = Matrix((Vector((s, 0, 0)), down, outn)).transposed().to_4x4()  # (X follows s: no mirrored frame)
        m.translation = Vector((0, 0, RIDGE))
        side = Acc()
        side.add(g)
        for sx in (-1, 1):  # the verges: a rolled bundle down each gable edge hides the course ends
            side.add(roll_bm((sx * (W + VERGE - 0.1), -0.06, THATCH * 0.62), (sx * (W + VERGE - 0.1), U + 0.04, THATCH * 0.62),
                             0.17, 48, 16, 0.07, 3 + sx))
        side.add(roll_bm((-(W + VERGE - 0.04), U - 0.02, THATCH * 0.55), (W + VERGE - 0.04, U - 0.02, THATCH * 0.55),
                         0.18, 64, 16, 0.08, 7))  # the eave: a thick rounded lip
        side.add(ridge_cap_bm(120, 8, 0.07, True))
        highs.append(side.obj(f"hi_thatch{s}", coll, thatch))
        highs[-1].matrix_world = m
    ridge = Acc()
    rc = bmesh.new()
    bmesh.ops.create_cone(rc, cap_ends=True, segments=20, radius1=0.2, radius2=0.2, depth=2 * (W + VERGE) - 0.1,
                          matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
    ridge.add(rc, Matrix.Translation((0, 0, RIDGE + THATCH * 0.95)))
    highs.append(ridge.obj("hi_ridge", coll, thatch))
    spars = Acc()
    for s in (-1, 1):
        lig = bmesh.new()
        bmesh.ops.create_cone(lig, cap_ends=True, segments=6, radius1=0.012, radius2=0.012, depth=2 * (W + VERGE) - 0.2,
                              matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
        spars.add(lig, Matrix.Translation((0, s * 0.17, RIDGE + THATCH * 0.95 + 0.05)))
    xs = -(W + VERGE) + 0.2
    while xs < W + VERGE - 0.2:
        for tilt in (0.6, -0.6):
            sp = bmesh.new()
            bmesh.ops.create_cone(sp, cap_ends=True, segments=5, radius1=0.008, radius2=0.008, depth=0.42,
                                  matrix=Matrix.Rotation(math.pi / 2, 4, "X"))
            spars.add(sp, Matrix.Translation((xs, 0, RIDGE + THATCH * 0.95 + 0.17)) @ Matrix.Rotation(tilt, 4, "Z"))
        xs += 0.3
    highs.append(spars.obj("hi_spars", coll, mats["plank"]))

    # chimney: courses of stones with a slab cap, outside the back wall
    ch = Acc()
    z = -0.3
    while z < CHIMNEY_TOP - 0.15:
        h = rnd.uniform(0.14, 0.2)
        for (sx, sy, w, d) in ((0, -0.21, 0.62, 0.1), (0, 0.21, 0.62, 0.1), (-0.27, 0, 0.1, 0.36), (0.27, 0, 0.1, 0.36)):
            ch.add(stone(rnd, (w * rnd.uniform(0.92, 1.0), d + 0.03, h - 0.02)),
                   Matrix.Translation(CHIMNEY + Vector((sx, sy, z + h / 2))) @ Matrix.Rotation(rnd.uniform(-0.03, 0.03), 4, "Z"))
        z += h
    ch.add(stone(rnd, (0.74, 0.6, 0.08)), Matrix.Translation(CHIMNEY + Vector((0, 0, CHIMNEY_TOP))))
    highs.append(ch.obj("hi_chimney", coll, stone_m))
    core = box_bm(0.56, 0.42, CHIMNEY_TOP + 0.3)
    highs.append(obj_from_bm("hi_chimneyCore", core, coll, mats["mortar"], Matrix.Translation(CHIMNEY + Vector((0, 0, (CHIMNEY_TOP - 0.3) / 2)))))
    flue = box_bm(0.3, 0.2, 0.05)
    highs.append(obj_from_bm("hi_flue", flue, coll, void, Matrix.Translation(CHIMNEY + Vector((0, 0, CHIMNEY_TOP + 0.03)))))

    # flower boxes under the windows: soil, leaves and a crowd of small blooms (colour against the white walls)
    fl = {k: Acc() for k in ("box", "soil", "leaf", "red", "yellow", "white")}
    for (cx, cy, cz, turned) in ((0.97, -D - 0.11, 1.0, False), (W + 0.11, 0.0, 0.95, True), (-W - 0.11, 0.0, 0.95, True)):
        base = Matrix.Translation((cx, cy, cz)) @ (Matrix.Rotation(math.pi / 2, 4, "Z") if turned else Matrix())
        fl["box"].add(box_bm(0.54, 0.17, 0.14, 0.008), base)
        fl["soil"].add(box_bm(0.5, 0.13, 0.02), base @ Matrix.Translation((0, 0, 0.065)))
        for k in range(26):
            x, y = rnd.uniform(-0.24, 0.24), rnd.uniform(-0.06, 0.06)
            lf = bmesh.new()
            bmesh.ops.create_uvsphere(lf, u_segments=8, v_segments=5, radius=rnd.uniform(0.03, 0.05))
            fl["leaf"].add(lf, base @ Matrix.Translation((x, y, 0.1 + rnd.uniform(0, 0.05))) @ Matrix.Diagonal((1, 1, 0.6, 1)))
        for k in range(22):
            x, y = rnd.uniform(-0.25, 0.25), rnd.uniform(-0.07, 0.07)
            bl = bmesh.new()
            bmesh.ops.create_uvsphere(bl, u_segments=8, v_segments=5, radius=rnd.uniform(0.018, 0.03))
            fl[rnd.choice(("red", "red", "yellow", "white"))].add(bl, base @ Matrix.Translation((x, y, 0.14 + rnd.uniform(0, 0.08))))
    for k, mk in (("box", "plank"), ("soil", "mortar"), ("leaf", "leaf"), ("red", "red"), ("yellow", "yellow"), ("white", "white")):
        highs.append(fl[k].obj(f"hi_flowers_{k}", coll, mats[mk]))
    bench = Acc()
    bench.add(box_bm(0.82, 0.3, 0.05, 0.01), Matrix.Translation((0.95, -D - 0.32, 0.43)))
    for bx in (0.66, 1.24):
        bench.add(box_bm(0.07, 0.26, 0.41, 0.008), Matrix.Translation((bx, -D - 0.32, 0.205)))
    highs.append(bench.obj("hi_bench", coll, mats["plank"]))

    # woodpile against the right gable (game left), a barrel by the door
    pile = Acc()
    for row in range(5):
        for k in range(6 - (row % 2)):
            seg = bmesh.new()
            bmesh.ops.create_cone(seg, cap_ends=True, segments=7, radius1=0.075, radius2=0.075, depth=0.55,
                                  matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
            pile.add(seg, Matrix.Translation((W + 0.38 + rnd.uniform(-0.02, 0.02), -1.25 + k * 0.155 + (row % 2) * 0.078,
                                              0.08 + row * 0.135)) @ Matrix.Rotation(rnd.uniform(0, 6.28), 4, "X"))
    highs.append(pile.obj("hi_woodpile", coll, mats["plank"]))
    bar = Acc()
    for k in range(14):
        st = box_bm(0.13, 0.03, 0.78, 0.005)
        bmesh.ops.subdivide_edges(st, edges=[e for e in st.edges if abs(e.verts[0].co.z - e.verts[1].co.z) > 0.1], cuts=6)
        for v in st.verts:
            v.co.y += 0.03 * (1 - (2 * v.co.z / 0.78) ** 2)  # the barrel's belly
        bar.add(st, Matrix.Translation((-1.05, -D - 0.42, 0.39)) @ Matrix.Rotation(2 * math.pi * k / 14, 4, "Z") @ Matrix.Translation((0, 0.25, 0)))
    highs.append(bar.obj("hi_barrel", coll, mats["plank"]))
    hoops = Acc()
    for zz, r in ((0.12, 0.285), (0.39, 0.3), (0.66, 0.285)):
        h = bmesh.new()
        bmesh.ops.create_cone(h, cap_ends=False, segments=20, radius1=r, radius2=r, depth=0.04)
        hoops.add(h, Matrix.Translation((-1.05, -D - 0.42, zz)))
    highs.append(hoops.obj("hi_hoops", coll, iron))
    lid = bmesh.new()
    bmesh.ops.create_cone(lid, cap_ends=True, segments=20, radius1=0.255, radius2=0.255, depth=0.02)
    highs.append(obj_from_bm("hi_lid", lid, coll, mats["plank"], Matrix.Translation((-1.05, -D - 0.42, 0.74))))
    return [h for h in highs if h is not None]


# ---------------------------------------------------------------- low model
def build_low(coll, mat):
    acc = Acc()
    small = Acc()  # shutters, flower boxes, bench, barrel: tagged "small", left out of the distant mesh
    pl = box_bm(2 * W + 0.3, 2 * D + 0.3, 0.52, 0.04, 1)
    bmesh.ops.delete(pl, geom=[f for f in pl.faces if f.normal.z < -0.9], context="FACES")
    acc.add(pl, Matrix.Translation((0, 0, -0.05)))
    wall = box_bm(2 * W + 0.06, 2 * D + 0.06, PLATE - 0.2 + 0.02)
    bmesh.ops.delete(wall, geom=[f for f in wall.faces if abs(f.normal.z) > 0.9], context="FACES")
    acc.add(wall, Matrix.Translation((0, 0, (0.2 + PLATE) / 2)))
    for sx in (-1, 1):
        for sy in (-1, 1):
            acc.add(box_bm(0.2, 0.2, PLATE - SILL + 0.1), Matrix.Translation((sx * (W - 0.0), sy * (D - 0.0), (SILL + PLATE) / 2)))
        g = bmesh.new()
        vs = [g.verts.new(v) for v in ((0, -D - 0.06, PLATE), (0, D + 0.06, PLATE), (0, 0, RIDGE + 0.06))]
        g.faces.new(vs if sx > 0 else vs[::-1])
        bmesh.ops.solidify(g, geom=list(g.faces), thickness=0.06)
        acc.add(g, Matrix.Translation((sx * (W + 0.03), 0, 0)))
    # shutters standing off the gables
    for sx in (-1, 1):
        for s in (-1, 1):
            small.add(box_bm(0.07, 0.25, 0.62), Matrix.Translation((sx * (W + 0.07), s * 0.415, 1.395)))
    # roof slabs: a few courses so the verge shows the steps; ridge roll
    c45 = math.sqrt(0.5)
    U = (D + EAVE) / c45
    for s in (-1, 1):
        for c in range(COURSES):  # each course a wedge whose lower edge stands out over the next: steps that cast lines
            v0 = -0.06 + c * COURSE - (0.1 if c else 0.0)
            v1 = -0.06 + (c + 1) * COURSE + (0.06 if c == COURSES - 1 else 0.0)
            t0, t1 = THATCH - 0.01, THATCH + (0.10 if c == COURSES - 1 else 0.03)
            g = bmesh.new()
            cols = []
            nx = 8
            for i in range(nx + 1):
                x = -(W + VERGE + 0.02) + 2 * (W + VERGE + 0.02) * i / nx
                k = 0.6 if i in (0, nx) else 1.0  # thinner where it rolls over the verge
                cols.append([g.verts.new((x, v0, -0.02)), g.verts.new((x, v0, t0 * k)),
                             g.verts.new((x, v1, t1 * k)), g.verts.new((x, v1, -0.02))])
            for i in range(nx):
                a0, a1 = cols[i], cols[i + 1]
                for q in range(4):
                    g.faces.new((a0[q], a1[q], a1[(q + 1) % 4], a0[(q + 1) % 4]))
            g.faces.new(cols[0])
            g.faces.new(cols[-1][::-1])
            bmesh.ops.recalc_face_normals(g, faces=list(g.faces))
            down = Vector((0, s * c45, -c45))
            outn = Vector((0, s * c45, c45))
            m = Matrix((Vector((s, 0, 0)), down, outn)).transposed().to_4x4()  # (X follows s: no mirrored frame)
            m.translation = Vector((0, 0, RIDGE))
            acc.add(g, m)
        for sx in (-1, 1):
            acc.add(roll_bm((sx * (W + VERGE - 0.1), -0.06, THATCH * 0.62), (sx * (W + VERGE - 0.1), U + 0.04, THATCH * 0.62),
                            0.19, 3, 6, 0.0, 0), m)
        acc.add(roll_bm((-(W + VERGE - 0.04), U - 0.02, THATCH * 0.55), (W + VERGE - 0.04, U - 0.02, THATCH * 0.55),
                        0.2, 4, 6, 0.0, 0), m)
        acc.add(ridge_cap_bm(8, 1, 0.09, False), m)
    rc = bmesh.new()
    bmesh.ops.create_cone(rc, cap_ends=True, segments=10, radius1=0.23, radius2=0.23, depth=2 * (W + VERGE),
                          matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
    acc.add(rc, Matrix.Translation((0, 0, RIDGE + THATCH * 0.95)))
    acc.add(box_bm(0.66, 0.5, CHIMNEY_TOP + 0.3), Matrix.Translation(CHIMNEY + Vector((0, 0, (CHIMNEY_TOP - 0.3) / 2))))
    acc.add(box_bm(0.78, 0.64, 0.1), Matrix.Translation(CHIMNEY + Vector((0, 0, CHIMNEY_TOP + 0.01))))
    acc.add(box_bm(1.04, 0.46, 0.22), Matrix.Translation((0, -D - 0.32, 0.06)))
    for (cx, cy, cz, turned) in ((0.97, -D - 0.11, 1.0, False), (W + 0.11, 0.0, 0.95, True), (-W - 0.11, 0.0, 0.95, True)):
        base = Matrix.Translation((cx, cy, cz)) @ (Matrix.Rotation(math.pi / 2, 4, "Z") if turned else Matrix())
        small.add(box_bm(0.56, 0.19, 0.15), base)                                     # a flower box ...
        small.add(roll_bm((-0.27, 0, 0.09), (0.27, 0, 0.09), 0.1, 2, 6, 0.0, 0), base)  # ... and the mound of its blooms
    small.add(box_bm(0.84, 0.32, 0.06), Matrix.Translation((0.95, -D - 0.32, 0.43)))  # the bench: seat and legs
    for bx in (0.66, 1.24):
        small.add(box_bm(0.09, 0.28, 0.41), Matrix.Translation((bx, -D - 0.32, 0.205)))
    acc.add(box_bm(0.58, 0.95, 0.72), Matrix.Translation((W + 0.38, -0.86, 0.36)))
    br = bmesh.new()
    bmesh.ops.create_cone(br, cap_ends=True, segments=12, radius1=0.29, radius2=0.29, depth=0.78)
    small.add(br, Matrix.Translation((-1.05, -D - 0.42, 0.39)))
    me_ob = acc.obj("WorkerHouse_low", coll, mat, smooth=True)
    small_ob = small.obj("WorkerHouse_small", coll, mat, smooth=True)
    for ob, flag in ((me_ob, 0), (small_ob, 1)):
        a = ob.data.attributes.new("small", "INT", "FACE")
        a.data.foreach_set("value", [flag] * len(ob.data.polygons))
    with bpy.context.temp_override(active_object=me_ob, object=me_ob, selected_objects=[me_ob, small_ob],
                                   selected_editable_objects=[me_ob, small_ob]):
        bpy.ops.object.join()
    me_ob.data.set_sharp_from_angle(angle=math.radians(40))
    return me_ob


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
        bpy.ops.uv.pack_islands(rotate=True, margin=0.004)
        bpy.ops.object.mode_set(mode="OBJECT")


def preview(mat, name):
    nt = mat.node_tree
    for n in list(nt.nodes):
        if n.type not in ("BSDF_PRINCIPLED", "OUTPUT_MATERIAL"):
            nt.nodes.remove(n)
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")

    def img(suffix, data):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = bpy.data.images.load(os.path.join(TEX, f"T_{name}_{suffix}.png"), check_existing=True)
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


def main():
    bt.wipe()
    high_c, game_c = collection("High"), collection("Game")
    mats = {"oak": oak_material(), "plank": oak_material("M_Plank", light=True), "plaster": plaster_material(),
            "stone": stone_material(), "thatch": thatch_material(),
            "iron": flat_material("M_Iron", (0.04, 0.04, 0.042), 0.55, 1.0), "void": flat_material("M_Void", (0.008, 0.007, 0.006), 1.0),
            "mortar": flat_material("M_Mortar", (0.10, 0.09, 0.075), 0.95),
            "leaf": flat_material("M_Leaf", (0.05, 0.11, 0.025), 0.7), "red": flat_material("M_Red", (0.55, 0.04, 0.03), 0.6),
            "yellow": flat_material("M_Yellow", (0.7, 0.45, 0.04), 0.6), "white": flat_material("M_White", (0.75, 0.72, 0.66), 0.6)}
    highs = build_high(high_c, mats)
    low_mat = bpy.data.materials.new("S_Plaster")
    low = build_low(game_c, low_mat)
    unwrap(low)
    bpy.context.view_layer.update()
    import bake_maps
    res = bake_maps.run(low=low.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.09, out=TEX, name="WorkerHouse", pack_orm=True)
    print("BAKE", res["ok"], res.get("device"))
    preview(low_mat, "WorkerHouse")
    root = bpy.data.objects.new("WorkerHouse", None)
    game_c.objects.link(root)
    low.name = low.data.name = "WorkerHouse_Body"
    low.parent = root
    far = low.copy()
    far.data = low.data.copy()
    game_c.objects.link(far)
    fbm = bmesh.new()
    fbm.from_mesh(far.data)
    tag = fbm.faces.layers.int.get("small")
    bmesh.ops.delete(fbm, geom=[f for f in fbm.faces if f[tag]], context="FACES")
    fbm.to_mesh(far.data)
    fbm.free()
    tris = sum(len(p.vertices) - 2 for p in low.data.polygons)
    mod = far.modifiers.new("dec", "DECIMATE")  # planar: flat faces and UVs stay (collapse tore the roof)
    mod.decimate_type, mod.angle_limit, mod.delimit = "DISSOLVE", math.radians(8), {"UV"}
    bpy.context.view_layer.update()
    me = bpy.data.meshes.new_from_object(far.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    old = far.data
    far.modifiers.clear()
    far.data = me
    bpy.data.meshes.remove(old)
    far.name = me.name = "WorkerHouse_Far"
    far.parent = root
    far.hide_render = True
    sock = bpy.data.objects.new("Socket_ChimneyTop", None)
    sock.location = CHIMNEY + Vector((0, 0, CHIMNEY_TOP + 0.13))
    game_c.objects.link(sock)
    sock.parent = root
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    print("STATS near", tris, "far", sum(len(p.vertices) - 2 for p in me.polygons), "high objects", len(highs),
          "high tris", sum(sum(len(p.vertices) - 2 for p in h.data.polygons) for h in highs))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "WorkerHouse.blend"))
    if "--no-export" not in argv:
        import export_asset
        r = export_asset.run(preset="unity", objects=["WorkerHouse"], out=os.path.join(PROJECT, "Assets", "Models", "Buildings", "WorkerHouse.fbx"),
                             set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", r["ok"], r["warnings"])


main()
