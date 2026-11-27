"""Ore mine for Battle of Ages (docs/MODELS.md §4.2): a detailed high model baked onto a light game mesh.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Buildings/Mine.py -- [--res 4096] [--samples 32] [--no-export]
Writes textures/T_Mine_*.png, Mine.blend and Assets/Models/Buildings/Mine.fbx (+ Mine_BaseColor/_Normal/_ORM.png beside it).
The design and sizes of the code-built mine it replaces (Utils/MineBuilder, ~4 x 4 m): a craggy rock hill (a dome 2.1 m
round, 2.85 m high, centred 0.55 m behind the origin) with moss on top, outcrops on its slopes and boulders round its foot;
the adit in its front (1.5 m wide, 1.95 m high, its timber set at game z 1.1) - here a real throat 0.6 m deep with rock
walls, a lagging ceiling and a second timber set at game z 0.62, the unlit dark (MineBuilder.AttachDark) behind it at
Socket_AditDark; a rail track on sleepers out to the ore point (Socket_OreOut, 2.8 m in front: MineNode's output), an ore
cart on the rails, an ore heap with a pick and a lantern post. Blender: front = -Y, up = +Z; game (x, y, z) = Blender (-x, z, -y).
"""
import math
import os
import random
import shutil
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
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 32
TEX = os.path.join(HERE, "textures")
NAME = "Mine"

ADIT_Z, ADIT_HW, ADIT_H = 1.05, 0.75, 1.95   # game: the mouth's timber set, half width, height (MineBuilder)
FACE_Z = 1.0          # game z of the cliff face round the mouth
BACK_Z = 0.35         # game z the hill is pushed back to inside the mouth (behind the dark)
DARK_Z = 0.50         # game z of the unlit dark (Socket_AditDark)
WALL_X = 0.70         # inner face of the throat's rock walls
DEEP_Z = 0.62         # the second timber set
ORE_OUT_Z = 2.8       # MineNode.GetOutputDepositPosition
CART = (0.0, 2.05)    # game x, z
WHEEL_Y = 0.141 + 0.11  # the wheels' treads on the rail heads
HEAP = (1.55, 1.95)
LANTERN = (-1.3, 1.6)
HILL_V = 0.27                 # the hill's sides own v 0..HILL_V of the atlas
CAP_S, CAP_R = 10 / 13, 1.2   # the cap (from this far along the profile, its radius) ...
CAP_UV = (0.0, 0.275, 0.16)   # ... in this square (u, v, size); everything else packs above REST_V
REST_V = 0.44
PROFILE = [(2.1, -0.25), (2.05, 0.35), (1.85, 1.1), (1.45, 1.8), (0.9, 2.4), (0.35, 2.75), (0.0, 2.85)]  # (radius, height)
S1, S2, S3, S4 = (Vector((k * 17.3, k * 5.1, k * 11.7)) for k in (1, 2, 3, 4))


def G(x, y, z):
    """Game (x, y, z) -> Blender."""
    return Vector((-x, -z, y))


def smooth(a, b, x):
    t = min(1.0, max(0.0, (x - a) / (b - a)))
    return t * t * (3 - 2 * t)


# ---------------------------------------------------------------- small helpers
def collection(name):
    c = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(c)
    return c


def obj_from_bm(name, bm, coll, mats, matrix=None, smooth_shade=True):
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    if smooth_shade:
        me.shade_smooth()
    for m in (mats if isinstance(mats, (list, tuple)) else [mats]):
        me.materials.append(m)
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


def frame(p0, p1, up=Vector((0, 0, 1))):
    """Matrix at p0: local X along p0 -> p1, local Z as near `up` as it can be."""
    x = (p1 - p0).normalized()
    if abs(x.dot(up)) > 0.95:
        up = Vector((0, 1, 0))
    z = (up - x * up.dot(x)).normalized()
    y = z.cross(x)
    m = Matrix((x, y, z)).transposed().to_4x4()
    m.translation = p0
    return m


class Acc:
    """Pieces merged into one bmesh; `flags` holds a per-face int (1 = also goes into the far mesh)."""

    def __init__(self):
        self.bm = bmesh.new()
        self.flags = []

    def add(self, piece, matrix=Matrix(), far=0):
        piece.transform(matrix)
        n = len(piece.faces)
        me = bpy.data.meshes.new("_t")
        piece.to_mesh(me)
        piece.free()
        self.bm.from_mesh(me)
        bpy.data.meshes.remove(me)
        self.flags += [far] * n

    def obj(self, name, coll, mats, smooth_shade=True):
        flags = self.flags
        ob = obj_from_bm(name, self.bm, coll, mats, smooth_shade=smooth_shade)
        a = ob.data.attributes.new("far", "INT", "FACE")
        a.data.foreach_set("value", flags[:len(ob.data.polygons)] + [0] * max(0, len(ob.data.polygons) - len(flags)))
        return ob


def ico(level):
    bm = bmesh.new()
    bmesh.ops.create_icosphere(bm, subdivisions=level, radius=1.0)
    return bm


# ---------------------------------------------------------------- shapes
def profile_at(s):
    """(radius, height) at s in 0..1 along the hill's profile (Catmull-Rom through PROFILE)."""
    n = len(PROFILE) - 1
    f = min(max(s, 0.0), 1.0) * n
    i = min(int(f), n - 1)
    t = f - i
    p = [Vector(PROFILE[max(0, min(n, k))]) for k in (i - 1, i, i + 1, i + 2)]
    v = 0.5 * ((2 * p[1]) + (-p[0] + p[2]) * t + (2 * p[0] - 5 * p[1] + 4 * p[2] - p[3]) * t * t + (-p[0] + 3 * p[1] - 3 * p[2] + p[3]) * t ** 3)
    return max(0.0, v.x), v.y


def hill_point(a, s, fine):
    """The hill's surface at angle a (game: 0 = +x, pi/2 = front) and s along the profile; fine adds the strata."""
    r, h = profile_at(s)
    ca, sa = math.cos(a), math.sin(a)
    q = Vector((ca * r * 0.8, h * 0.8, sa * r * 0.8))  # by position: the columns meet smoothly at the top
    n1, n2 = noise.noise(q + S1), noise.noise(q * 2.2 + S2)
    rr = r * (0.94 + 0.2 * n1 + 0.07 * n2)
    gx, gz = ca * rr, sa * rr * 0.82 - 0.55
    gy = h + 0.09 * n2 * s
    if fine:  # bedding ledges and grit, from the 3D position (no creases where the columns meet at the top)
        P = Vector((gx, gy, gz))
        t = gy / 0.36 + 0.35 * noise.noise(P * 0.5 + S3)
        f = t - math.floor(t)
        off = (0.06 * f * f - 0.02 + 0.016 * noise.noise(P * 3.5 + S4)) * min(1.0, r * 2.0)
        rad = Vector((ca, sa * 0.82)).normalized()
        gx, gz = gx + rad.x * off, gz + rad.y * off
    # the face round the mouth: pulled out flat into a cliff
    w = smooth(0.30, 0.70, sa) * (1 - smooth(1.15, 1.9, abs(gx))) * (1 - smooth(2.2, 2.8, gy))
    face = FACE_Z + 0.03 * noise.noise(Vector((gx * 3, gy * 3, 0.0)) + S4) - (0.0 if abs(gx) > 1.0 else 0.0)
    gz += (face - gz) * w
    # the mouth: pushed back behind the dark (the walls and lagging hide the step)
    if sa > 0.5 and abs(gx) < 0.95 and gy < 2.05:
        gz = min(gz, BACK_Z)
    return G(gx, gy, gz)


def hill_mesh(na, nr, fine, v0=0.0, v1=HILL_V, step_a=1, step_r=1):
    """The hill as a lathe grid with a fan at the top. UVs: the sides as (angle, profile) in the band v0..v1 (the seam at
    the back), the cap from ring CAP_S * nr up projected from above into the square CAP_UV (no pinch at the pole).
    step_a / step_r take every n-th column / ring of the same grid (the far mesh shares the near one's UVs)."""
    bm = bmesh.new()
    uv = bm.loops.layers.uv.new("UVMap")
    cols = list(range(0, na, step_a))
    rows = list(range(0, nr, step_r))
    if rows[-1] != nr - 1:
        rows.append(nr - 1)
    grid = []
    a0 = -math.pi / 2  # start at the back
    for j in rows:
        s = j / nr
        grid.append([bm.verts.new(hill_point(a0 + 2 * math.pi * i / na, s, fine)) for i in cols])
    top = bm.verts.new(hill_point(0.0, 1.0, fine))
    nc = len(cols)
    jc = round(nr * CAP_S)
    assert jc in rows, "the cap ring must be in every subset"
    cu, cv, cs = CAP_UV

    def U(k):
        return cols[k] / na if k < nc else 1.0

    def V(jj):
        return v0 + (v1 - v0) * rows[jj] / jc

    def P(vert):
        return (cu + cs / 2 + vert.co.x / (2 * CAP_R) * cs, cv + cs / 2 + (vert.co.y - 0.55) / (2 * CAP_R) * cs)

    for jj in range(len(rows) - 1):
        for k in range(nc):
            k1 = (k + 1) % nc
            f = bm.faces.new((grid[jj][k], grid[jj][k1], grid[jj + 1][k1], grid[jj + 1][k]))
            if rows[jj] >= jc:
                uvs = [P(v) for v in f.verts]
            else:
                uvs = ((U(k), V(jj)), (U(k + 1), V(jj)), (U(k + 1), V(jj + 1)), (U(k), V(jj + 1)))
            for lp, t in zip(f.loops, uvs):
                lp[uv].uv = t
    for k in range(nc):
        k1 = (k + 1) % nc
        f = bm.faces.new((grid[-1][k], grid[-1][k1], top))
        for lp in f.loops:
            lp[uv].uv = P(lp.vert)
    bm.normal_update()
    # outward check: the face normals at the side should point away from the hill's axis
    c = G(0, 1.0, -0.55)
    out = sum(f.normal.dot(f.calc_center_median() - c) for f in bm.faces)
    print("hill outward", out > 0)
    return bm


def rock_shape(seed, half, level, fine, flat_bottom=True):
    """A faceted stone: a sphere pulled onto a soft convex polyhedron of random planes, scaled to half-size `half`."""
    rnd = random.Random(seed)
    planes = [(Vector(d), 1.0) for d in ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1))]
    planes.append((Vector((0, 0, -1)), 0.75 if flat_bottom else 1.0))
    for _ in range(13):
        d = Vector((rnd.gauss(0, 1), rnd.gauss(0, 1), rnd.gauss(0, 1) * 0.8)).normalized()
        planes.append((d, rnd.uniform(0.7, 0.92)))
    off = Vector((rnd.uniform(0, 50), rnd.uniform(0, 50), rnd.uniform(0, 50)))
    bm = ico(level)
    for v in bm.verts:
        d = v.co.normalized()
        acc = sum((max(0.0, d.dot(n)) / o) ** 16 for n, o in planes)
        r = acc ** (-1 / 16) if acc > 1e-9 else 1.0
        r *= 1 + 0.06 * noise.noise(d * 1.7 + off)
        if fine:
            r *= 1 + 0.018 * noise.noise(d * 7 + off) + 0.008 * noise.noise(d * 19 + off)
        p = d * r
        v.co = Vector((p.x * half[0], p.y * half[1], p.z * half[2]))
    return bm


def log_bm(length, r, segs, rings, fine, seed, taper=0.93):
    """A round log along local +X from 0 to length, bark (material 0) and two cut ends (material 1)."""
    bm = bmesh.new()
    off = Vector((seed * 3.1, seed * 1.7, 0))
    loops = []
    for k in range(rings + 1):
        x = length * k / rings
        rk = r * (1 - (1 - taper) * k / rings)
        ring = []
        for j in range(segs):
            th = 2 * math.pi * j / segs
            d = Vector((0, math.cos(th), math.sin(th)))
            rad = rk * (1 + 0.04 * noise.noise(Vector((x * 1.2, d.y * 1.5, d.z * 1.5)) + off))
            if fine:
                rad *= 1 + 0.035 * noise.noise(Vector((x * 0.6, d.y * 9, d.z * 9)) + off) + 0.015 * noise.noise(Vector((x * 6, d.y * 4, d.z * 4)) + off)
                if k in (0, rings):
                    rad *= 0.97
            ring.append(bm.verts.new((x, d.y * rad, d.z * rad)))
        loops.append(ring)
    for k in range(rings):
        for j in range(segs):
            bm.faces.new((loops[k][j], loops[k][(j + 1) % segs], loops[k + 1][(j + 1) % segs], loops[k + 1][j]))
    for ring, rev in ((loops[0], True), (loops[-1], False)):
        if fine:  # a slightly chamfered, sawn end: a smaller inner ring then a fan
            c = sum((v.co for v in ring), Vector()) / len(ring)
            c.x += 0.006 if rev else -0.006
            centre = bm.verts.new(c)
            for j in range(segs):
                vs = (ring[j], ring[(j + 1) % segs], centre)
                f = bm.faces.new(vs[::-1] if rev else vs)
                f.material_index = 1
        else:
            f = bm.faces.new(ring[::-1] if rev else ring)
            f.material_index = 1
    bm.normal_update()
    return bm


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


def world_xyz(nt):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Position"], sep.inputs[0])
    return sep.outputs["X"], sep.outputs["Y"], sep.outputs["Z"]


def normal_z(nt):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Normal"], sep.inputs[0])
    return sep.outputs["Z"]


def bump(nt, bsdf, h, strength, dist):
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = strength
    b.inputs["Distance"].default_value = dist
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def deep_shade(nt, col, amount=0.93):
    """Darker the deeper into the adit's throat (world position): nothing at the face, `amount` at the dark."""
    x, y, z = world_xyz(nt)
    gz = bt.mnode(nt, "MULTIPLY", y, -1.0)  # game z (colour-ramp stops can't be negative: they clamp to 0..1)
    inside = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, gz, 0.72, FACE_Z + 0.06))
    inside = bt.mnode(nt, "MULTIPLY", inside, bt.ramp_value(nt, gz, 0.2, 0.3))
    inside = bt.mnode(nt, "MULTIPLY", inside, bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, bt.mnode(nt, "ABSOLUTE", x), 1.0, 1.25)))
    inside = bt.mnode(nt, "MULTIPLY", inside, bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, z, 2.15, 2.4)))
    return bt.mix(nt, col, (0.006, 0.005, 0.004), bt.mnode(nt, "MULTIPLY", inside, amount, clamp=True))


def rock_material(name="M_Rock"):
    """Weathered grey-brown rock: a tint per stone, bedding bands, grit, cracks, lichen, moss on what faces up, dirt at the
    foot, lighter worn edges, dark hollows."""
    m, nt, bsdf = new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    p = tc.outputs["Object"]
    _, _, z = world_xyz(nt)
    col = bt.ramp(nt, geo.outputs["Random Per Island"],
                  [(0.0, (0.125, 0.115, 0.100)), (0.35, (0.175, 0.160, 0.138)), (0.7, (0.150, 0.142, 0.135)), (1.0, (0.200, 0.180, 0.150))])
    bands = noise_tex(nt, mapping(nt, p, (0.5, 0.5, 5.0)), 1.6, 3.0)
    col = bt.mix(nt, col, bt.ramp(nt, bands, [(0.35, 0.82), (0.5, 1.0), (0.65, 1.12)]), 1.0, "MULTIPLY")
    big = noise_tex(nt, p, 1.2, 3.0)
    col = bt.mix(nt, col, bt.ramp(nt, big, [(0.35, (0.85, 0.88, 0.92)), (0.65, (1.1, 1.02, 0.92))]), 1.0, "MULTIPLY")
    grit = noise_tex(nt, p, 38.0, 6.0, 0.7)
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    vor.feature = "DISTANCE_TO_EDGE"
    nt.links.new(mapping(nt, p, (1.0, 1.0, 1.6)), vor.inputs["Vector"])
    vor.inputs["Scale"].default_value = 2.4
    vor.inputs["Randomness"].default_value = 1.0
    crack = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, vor.outputs["Distance"], 0.0, 0.02))
    crack = bt.mnode(nt, "MULTIPLY", crack, bt.ramp_value(nt, noise_tex(nt, p, 1.6, 2.0), 0.52, 0.62))
    col = bt.mix(nt, col, (0.02, 0.018, 0.016), bt.mnode(nt, "MULTIPLY", crack, 0.85))
    lich = bt.ramp_value(nt, noise_tex(nt, p, 11.0, 4.0, 0.6), 0.66, 0.72)
    col = bt.mix(nt, col, (0.30, 0.28, 0.19), bt.mnode(nt, "MULTIPLY", lich, 0.75))
    lich2 = bt.ramp_value(nt, noise_tex(nt, bt_offset(nt, p, (7.0, 3.0, 1.0)), 14.0, 4.0, 0.6), 0.71, 0.75)
    col = bt.mix(nt, col, (0.36, 0.16, 0.04), bt.mnode(nt, "MULTIPLY", lich2, 0.6))
    edge = bt.mnode(nt, "MULTIPLY", edge_mask(nt, 0.03, 3.0), bt.ramp_value(nt, noise_tex(nt, p, 6.0), 0.35, 0.6), clamp=True)
    col = bt.mix(nt, col, (0.30, 0.28, 0.25), bt.mnode(nt, "MULTIPLY", edge, 0.45))
    # moss: on what faces up, more of it high on the hill, in soft patches with ragged edges
    up = bt.ramp_value(nt, normal_z(nt), 0.35, 0.8)
    patch = bt.ramp_value(nt, bt.mnode(nt, "ADD", noise_tex(nt, p, 2.2, 5.0, 0.62), bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, z, 0.4, 2.4), 0.22)), 0.56, 0.66)
    moss = bt.mnode(nt, "MULTIPLY", up, patch, clamp=True)
    moss_col = bt.ramp(nt, noise_tex(nt, p, 9.0, 4.0), [(0.3, (0.055, 0.068, 0.022)), (0.7, (0.105, 0.125, 0.042))])
    col = bt.mix(nt, col, moss_col, moss)
    # dirt splashed up the foot
    dirt = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, z, 0.02, 0.5)), bt.ramp_value(nt, noise_tex(nt, p, 5.0), 0.3, 0.6))
    col = bt.mix(nt, col, (0.10, 0.075, 0.05), bt.mnode(nt, "MULTIPLY", dirt, 0.8))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.3))
    col = bt.mix(nt, col, (0.02, 0.018, 0.015), bt.mnode(nt, "MULTIPLY", cav, 1.1, clamp=True))
    col = deep_shade(nt, col)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", 0.8, bt.mnode(nt, "MULTIPLY", moss, 0.15)), bsdf.inputs["Roughness"])
    h = bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", grit, 0.35), bt.mnode(nt, "MULTIPLY", bands, 0.6)),
                 bt.mnode(nt, "MULTIPLY", crack, 0.5))
    h = bt.mnode(nt, "ADD", h, bt.mnode(nt, "MULTIPLY", moss, 0.25))
    bump(nt, bsdf, h, 0.7, 0.02)
    return m


def bt_offset(nt, vec, offset):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Location"].default_value = offset
    nt.links.new(vec, m.inputs["Vector"])
    return m.outputs["Vector"]


def ore_material():
    """Iron ore: rust-orange and dark red-brown lumps, black veins, a few metallic glints."""
    m, nt, bsdf = new_mat("M_Ore")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    p = tc.outputs["Object"]
    isl = geo.outputs["Random Per Island"]
    col = bt.ramp(nt, isl, [(0.0, (0.26, 0.09, 0.025)), (0.3, (0.38, 0.14, 0.03)), (0.6, (0.33, 0.17, 0.06)), (0.8, (0.40, 0.20, 0.06)), (1.0, (0.11, 0.07, 0.05))])
    mott = noise_tex(nt, p, 14.0, 5.0, 0.6)
    col = bt.mix(nt, col, bt.ramp(nt, mott, [(0.3, (0.75, 0.75, 0.8)), (0.5, (1.0, 1.0, 1.0)), (0.7, (1.2, 1.1, 0.9))]), 1.0, "MULTIPLY")
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    vor.feature = "DISTANCE_TO_EDGE"
    nt.links.new(p, vor.inputs["Vector"])
    vor.inputs["Scale"].default_value = 9.0
    vein = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, vor.outputs["Distance"], 0.0, 0.04))
    col = bt.mix(nt, col, (0.025, 0.02, 0.02), bt.mnode(nt, "MULTIPLY", vein, 0.7))
    glint = bt.ramp_value(nt, noise_tex(nt, p, 60.0, 2.0, 0.5), 0.70, 0.74)
    col = bt.mix(nt, col, (0.55, 0.50, 0.45), glint)
    edge = edge_mask(nt, 0.012, 4.0)
    col = bt.mix(nt, col, (0.55, 0.30, 0.12), bt.mnode(nt, "MULTIPLY", edge, 0.35))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.12))
    col = bt.mix(nt, col, (0.02, 0.012, 0.008), bt.mnode(nt, "MULTIPLY", cav, 1.1, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "SUBTRACT", 0.8, bt.mnode(nt, "MULTIPLY", glint, 0.45)), bsdf.inputs["Roughness"])
    nt.links.new(bt.mnode(nt, "MULTIPLY", glint, 0.8), bsdf.inputs["Metallic"])
    bump(nt, bsdf, bt.mnode(nt, "SUBTRACT", mott, bt.mnode(nt, "MULTIPLY", vein, 0.6)), 0.5, 0.01)
    return m


def bark_material():
    """Pine bark on round props (local X along the log): long furrows, grey weathered plates, darker low down."""
    m, nt, bsdf = new_mat("M_Bark")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    info = nt.nodes.new("ShaderNodeObjectInfo")
    p = tc.outputs["Object"]
    fur = noise_tex(nt, mapping(nt, p, (0.12, 1.0, 1.0)), 22.0, 5.0, 0.6)
    plates = noise_tex(nt, mapping(nt, p, (0.4, 1.0, 1.0)), 9.0, 3.0)
    col = bt.ramp(nt, info.outputs["Random"], [(0.0, (0.055, 0.036, 0.020)), (1.0, (0.095, 0.062, 0.034))])
    col = bt.mix(nt, col, bt.ramp(nt, fur, [(0.3, 0.45), (0.5, 1.0), (0.7, 1.3)]), 1.0, "MULTIPLY")
    grey = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, plates, 0.5, 0.7), 0.45)
    col = bt.mix(nt, col, (0.16, 0.145, 0.125), grey)
    edge = edge_mask(nt, 0.02, 3.0)
    col = bt.mix(nt, col, (0.20, 0.16, 0.11), bt.mnode(nt, "MULTIPLY", edge, 0.4))
    _, _, z = world_xyz(nt)
    low = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, z, 0.0, 0.4))
    col = bt.mix(nt, col, (0.05, 0.038, 0.026), bt.mnode(nt, "MULTIPLY", low, 0.6))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.08))
    col = bt.mix(nt, col, (0.012, 0.009, 0.006), bt.mnode(nt, "MULTIPLY", cav, 0.9, clamp=True))
    col = deep_shade(nt, col)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.9
    bump(nt, bsdf, bt.mnode(nt, "ADD", fur, bt.mnode(nt, "MULTIPLY", plates, 0.4)), 0.9, 0.01)
    return m


def endgrain_material():
    """Sawn ends of the logs (local X = the log's axis): pale wood, growth rings round the axis, checks from the pith."""
    m, nt, bsdf = new_mat("M_EndGrain")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tc.outputs["Object"], sep.inputs[0])
    rr = bt.mnode(nt, "SQRT", bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", sep.outputs["Y"], sep.outputs["Y"]),
                                      bt.mnode(nt, "MULTIPLY", sep.outputs["Z"], sep.outputs["Z"])))
    wob = noise_tex(nt, tc.outputs["Object"], 12.0, 2.0)
    rings = bt.mnode(nt, "SINE", bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", rr, 160.0), bt.mnode(nt, "MULTIPLY", wob, 3.0)))
    rings = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "ADD", rings, 1.0), 0.5)
    col = bt.ramp(nt, rings, [(0.0, (0.30, 0.19, 0.09)), (0.7, (0.48, 0.33, 0.16)), (1.0, (0.52, 0.37, 0.19))])
    heart = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, rr, 0.01, 0.05))
    col = bt.mix(nt, col, (0.25, 0.14, 0.06), bt.mnode(nt, "MULTIPLY", heart, 0.6))
    grey = bt.ramp_value(nt, noise_tex(nt, tc.outputs["Object"], 4.0, 3.0), 0.4, 0.7)
    col = bt.mix(nt, col, (0.22, 0.19, 0.15), bt.mnode(nt, "MULTIPLY", grey, 0.45))
    col = deep_shade(nt, col)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.85
    bump(nt, bsdf, rings, 0.2, 0.002)
    return m


def plank_material(name, axis):
    """Rough sawn pine boards, grain along `axis` (0 = X, 1 = Y): per-board tint, grey weathering, worn edges, dirt."""
    m, nt, bsdf = new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    p = tc.outputs["Object"]
    s = (0.03, 1.0, 1.0) if axis == 0 else (1.0, 0.03, 1.0)
    s2 = (0.06, 1.0, 1.0) if axis == 0 else (1.0, 0.06, 1.0)
    fib = noise_tex(nt, mapping(nt, p, s), 70.0, 6.0, 0.6)
    streak = noise_tex(nt, mapping(nt, p, s2), 14.0, 3.0)
    col = bt.ramp(nt, geo.outputs["Random Per Island"], [(0.0, (0.13, 0.075, 0.035)), (1.0, (0.24, 0.145, 0.07))])
    col = bt.mix(nt, col, bt.ramp(nt, fib, [(0.3, 0.8), (0.7, 1.12)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, streak, [(0.3, 0.85), (0.7, 1.1)]), 1.0, "MULTIPLY")
    grey = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, noise_tex(nt, p, 3.0, 3.0), 0.4, 0.7), 0.35)
    col = bt.mix(nt, col, (0.15, 0.13, 0.10), grey)
    wear = bt.mnode(nt, "MULTIPLY", edge_mask(nt, 0.008, 6.0), bt.ramp_value(nt, noise_tex(nt, p, 40.0), 0.45, 0.6), clamp=True)
    col = bt.mix(nt, col, (0.26, 0.21, 0.15), bt.mnode(nt, "MULTIPLY", wear, 0.5))
    _, _, z = world_xyz(nt)
    low = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, z, 0.0, 0.25))
    col = bt.mix(nt, col, (0.07, 0.05, 0.035), bt.mnode(nt, "MULTIPLY", low, 0.5))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.05))
    col = bt.mix(nt, col, (0.02, 0.016, 0.012), bt.mnode(nt, "MULTIPLY", cav, 0.8, clamp=True))
    col = deep_shade(nt, col)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", 0.72, bt.mnode(nt, "MULTIPLY", fib, 0.2)), bsdf.inputs["Roughness"])
    bump(nt, bsdf, bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", fib, 0.6), bt.mnode(nt, "MULTIPLY", streak, 0.3)), 0.6, 0.004)
    return m


def iron_material():
    """Wrought iron: near-black metal, rust in blotches and where it sits low, rubbed bright on edges."""
    m, nt, bsdf = new_mat("M_Iron")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    p = tc.outputs["Object"]
    rust = bt.ramp_value(nt, noise_tex(nt, p, 9.0, 6.0, 0.65), 0.48, 0.62)
    col = bt.mix(nt, (0.035, 0.034, 0.034), bt.ramp(nt, noise_tex(nt, p, 30.0), [(0.3, (0.16, 0.06, 0.02)), (0.7, (0.26, 0.11, 0.035))]), rust)
    edge = edge_mask(nt, 0.006, 5.0)
    col = bt.mix(nt, col, (0.30, 0.29, 0.28), bt.mnode(nt, "MULTIPLY", edge, 0.5))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.05))
    col = bt.mix(nt, col, (0.01, 0.008, 0.006), bt.mnode(nt, "MULTIPLY", cav, 0.8, clamp=True))
    col = deep_shade(nt, col)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", 0.5, bt.mnode(nt, "MULTIPLY", rust, 0.4)), bsdf.inputs["Roughness"])
    nt.links.new(bt.mnode(nt, "SUBTRACT", 0.85, bt.mnode(nt, "MULTIPLY", rust, 0.75)), bsdf.inputs["Metallic"])
    bump(nt, bsdf, noise_tex(nt, p, 50.0, 4.0), 0.3, 0.002)
    return m


def dirt_material():
    """Trodden earth and grit on the throat's floor and under the heap."""
    m, nt, bsdf = new_mat("M_Dirt")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    p = tc.outputs["Object"]
    col = bt.ramp(nt, noise_tex(nt, p, 4.0, 4.0), [(0.3, (0.07, 0.052, 0.035)), (0.7, (0.12, 0.09, 0.06))])
    grit = noise_tex(nt, p, 60.0, 3.0)
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.7), (0.7, 1.25)]), 1.0, "MULTIPLY")
    rust = bt.ramp_value(nt, noise_tex(nt, p, 7.0, 3.0), 0.55, 0.7)
    col = bt.mix(nt, col, (0.16, 0.07, 0.025), bt.mnode(nt, "MULTIPLY", rust, 0.6))
    col = deep_shade(nt, col)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.95
    bump(nt, bsdf, grit, 0.4, 0.004)
    return m


def flat_material(name, colour, rough=0.9, metal=0.0):
    m, nt, bsdf = new_mat(name)
    bsdf.inputs["Base Color"].default_value = tuple(colour) + (1.0,)
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = metal
    return m


# ---------------------------------------------------------------- the layout (shared by high and low)
def rock_layout():
    """Every stone: (kind, game centre, game size, yaw degrees, seed). kind: outcrop / boulder / jamb / brow."""
    rnd = random.Random(5151)
    out = []
    for k in range(9):  # boulders fallen round the foot (front kept clear for the track)
        a = rnd.uniform(0, 2 * math.pi)
        if math.sin(a) > 0.45:
            a += math.pi * 0.5
        r = rnd.uniform(1.95, 2.4)
        s = (rnd.uniform(0.45, 0.9), rnd.uniform(0.32, 0.6), rnd.uniform(0.45, 0.8))
        c = (math.cos(a) * r, s[1] * 0.3, math.sin(a) * r * 0.85 - 0.5)
        out.append(("boulder", c, s, rnd.uniform(0, 360), rnd.randrange(10000)))
    for k in range(17):  # outcrops half out of the slopes, so the hill reads as rock and not as a dome
        a = rnd.uniform(0, 2 * math.pi)
        if math.sin(a) > 0.4:
            a = math.pi * 1.5 + rnd.uniform(-1.25, 1.25)
        s_prof = rnd.uniform(0.1, 0.72)
        p = hill_point(a, s_prof, False)
        g = Vector((-p.x, p.z, -p.y))  # back to game
        radial = Vector((math.cos(a), 0, math.sin(a) * 0.82)).normalized()
        size = rnd.uniform(0.7, 1.2) * (1 - s_prof * 0.4)
        sz = (size, size * rnd.uniform(0.55, 0.85), size * rnd.uniform(0.7, 1.0))
        c = g - radial * sz[2] * 0.12
        out.append(("outcrop", (c.x, c.y, c.z), sz, math.degrees(-a) + 90 + rnd.uniform(-25, 25), rnd.randrange(10000)))
    for s in (-1, 1):  # the cheeks of the mouth
        out.append(("jamb", (s * (ADIT_HW + 0.5), 0.74, FACE_Z - 0.1), (0.86, 1.6, 0.86), s * 8 + rnd.uniform(-5, 5), rnd.randrange(10000)))
        out.append(("jamb", (s * (ADIT_HW + 0.95), 0.25, FACE_Z - 0.05), (0.6, 0.55, 0.65), rnd.uniform(0, 360), rnd.randrange(10000)))
    for i in range(3):  # the brow over the mouth
        out.append(("brow", (-0.78 + i * 0.78 + rnd.uniform(-0.06, 0.06), ADIT_H + 0.42 + rnd.uniform(-0.04, 0.08), FACE_Z - 0.28),
                    (rnd.uniform(0.85, 1.0), rnd.uniform(0.45, 0.58), rnd.uniform(0.8, 0.95)), rnd.uniform(-20, 20), rnd.randrange(10000)))
    return out


def rock_matrix(c, yaw, seed):
    rnd = random.Random(seed + 1)
    return (Matrix.Translation(G(*c)) @ Matrix.Rotation(math.radians(-yaw), 4, "Z")
            @ Matrix.Rotation(math.radians(rnd.uniform(-10, 10)), 4, "X") @ Matrix.Rotation(math.radians(rnd.uniform(-10, 10)), 4, "Y"))


def half_of(size):
    return (size[0] / 2, size[2] / 2, size[1] / 2)  # game (x, y, z) size -> Blender half extents


def logs_layout():
    """Every round log: (game a, game b, radius, far?). The mouth's set, its knee braces, the deep set, the lantern post."""
    out = []
    for z, sc, far in ((ADIT_Z + 0.05, 1.0, 1), (DEEP_Z, 0.92, 0)):
        hw, h = ADIT_HW * sc, ADIT_H * sc
        r = 0.11 * (1 if sc == 1.0 else 0.9)
        out.append(((-hw - 0.02, -0.05, z), (-hw + 0.08, h, z), r, far))
        out.append(((hw + 0.02, -0.05, z), (hw - 0.08, h, z), r, far))
        out.append(((-hw - 0.32, h + 0.08, z), (hw + 0.32, h + 0.06, z), r + 0.01, far))
        if sc == 1.0:
            out.append(((-hw + 0.06, h - 0.42, z + 0.05), (-hw + 0.44, h + 0.02, z + 0.05), 0.05, 0))
            out.append(((hw - 0.06, h - 0.42, z + 0.05), (hw - 0.44, h + 0.02, z + 0.05), 0.05, 0))
    lx, lz = LANTERN
    out.append(((lx, -0.1, lz), (lx, 1.72, lz), 0.06, 0))
    return out


def lagging_boards():
    """The ceiling boards over both caps, running back into the hill: (game centre, along-z length, tilt)."""
    out = []
    y_front, y_back = ADIT_H + 0.08 + 0.13, ADIT_H * 0.92 + 0.08 + 0.11
    z_front, z_back = ADIT_Z + 0.2, DEEP_Z - 0.2
    tilt = math.atan2(y_front - y_back, z_front - z_back)
    rnd = random.Random(77)
    for i in range(6):
        x = -0.65 + i * 0.26
        out.append(((x + rnd.uniform(-0.01, 0.01), (y_front + y_back) / 2 + 0.02, (z_front + z_back) / 2), z_front - z_back, tilt + rnd.uniform(-0.02, 0.02)))
    return out


def sleepers():
    rnd = random.Random(31)
    out = []
    z = DARK_Z + 0.08
    while z < 3.35:
        out.append((rnd.uniform(-0.03, 0.03), z, rnd.uniform(-4, 4)))
        z += 0.42
    return out


# ---------------------------------------------------------------- high model
def build_high(coll, mats):
    rock, ore, bark, endg = mats["rock"], mats["ore"], mats["bark"], mats["end"]
    highs = []
    highs.append(obj_from_bm("hi_hill", hill_mesh(288, 120, True, 0, 1), coll, rock))
    rocks = Acc()
    for kind, c, size, yaw, seed in rock_layout():
        big = max(size) > 0.7
        rocks.add(rock_shape(seed, half_of(size), 6 if big else 5, True), rock_matrix(c, yaw, seed))
    highs.append(rocks.obj("hi_rocks", coll, rock))

    # the throat: rough rock walls each side, a rock ceiling over the lagging, a trodden floor
    walls = Acc()
    for s in (-1, 1):
        for k in range(3):
            zc = FACE_Z - 0.1 - k * 0.23
            yc = 0.95 + random.Random(k + s).uniform(-0.05, 0.05)
            st = rock_shape(900 + k * 7 + s, (0.22, 0.16, 1.1), 5, True, flat_bottom=False)
            walls.add(st, Matrix.Translation(G(s * (WALL_X + 0.2), yc, zc)))
    for k in range(2):
        walls.add(rock_shape(950 + k, (1.05, 0.45, 0.2), 5, True, flat_bottom=False), Matrix.Translation(G(0, ADIT_H + 0.38, FACE_Z - 0.25 - k * 0.4)))
    highs.append(walls.obj("hi_throat", coll, rock))
    floor = box_bm(2 * WALL_X + 0.3, FACE_Z - DARK_Z + 0.5, 0.04, 0.01)
    highs.append(obj_from_bm("hi_floor", floor, coll, mats["dirt"], Matrix.Translation(G(0, 0.0, (FACE_Z + DARK_Z) / 2 + 0.1))))

    # timber: each log its own object (bark furrows along it)
    for i, (a, b, r, _) in enumerate(logs_layout()):
        pa, pb = G(*a), G(*b)
        L = (pb - pa).length
        highs.append(obj_from_bm(f"hi_log{i}", log_bm(L, r, 20, max(4, int(L * 8)), True, i), coll, [bark, endg], frame(pa, pb)))
    lag = Acc()
    rnd = random.Random(9)
    for c, L, tilt in lagging_boards():
        lag.add(box_bm(0.24, L, 0.045, 0.008), Matrix.Translation(G(*c)) @ Matrix.Rotation(-tilt, 4, "X") @ Matrix.Rotation(rnd.uniform(-0.03, 0.03), 4, "Z"))
    highs.append(lag.obj("hi_lagging", coll, mats["plank_y"]))

    # track: sleepers on the ground, two iron rails (head, web, foot) spiked down, a stop block at the end
    sl = Acc()
    for x, z, yaw in sleepers():
        sl.add(box_bm(0.95, 0.16, 0.075, 0.012), Matrix.Translation(G(x, 0.03, z)) @ Matrix.Rotation(math.radians(yaw), 4, "Z"))
    sl.add(box_bm(0.9, 0.14, 0.14, 0.012), Matrix.Translation(G(0, 0.1, 3.36)))
    highs.append(sl.obj("hi_sleepers", coll, mats["plank_x"]))
    rails = Acc()
    z0, z1 = DARK_Z - 0.04, 3.32
    for x in (-0.3, 0.3):
        for w, h, y in ((0.055, 0.012, 0.074), (0.014, 0.04, 0.1), (0.05, 0.022, 0.13)):
            rails.add(box_bm(w, z1 - z0, h, 0.003), Matrix.Translation(G(x, y, (z0 + z1) / 2)))
        for _, z, _ in sleepers():
            for sx in (-0.04, 0.04):
                sp = bmesh.new()
                bmesh.ops.create_cone(sp, cap_ends=True, segments=6, radius1=0.012, radius2=0.012, depth=0.02)
                rails.add(sp, Matrix.Translation(G(x + sx, 0.078, z)))
    highs.append(rails.obj("hi_rails", coll, mats["iron"]))

    # the ore cart: a tapered tub of planks with iron bands and corners on four flanged wheels, heaped with ore
    cx, cz = CART
    w, l, h, y0 = 0.66, 0.95, 0.5, 0.37
    tub_y, tub_x, iron = Acc(), Acc(), Acc()
    for k in range(5):  # the floor, boards along the cart
        tub_y.add(box_bm(w * 0.85 / 5 - 0.006, l * 0.85, 0.05, 0.006), Matrix.Translation(G(cx - w * 0.425 + w * 0.85 / 5 * (k + 0.5), y0 + 0.03, cz)))
    for s in (-1, 1):
        for k in range(4):  # side boards (along the cart), leaning out 8 degrees
            yy = y0 + 0.07 + k * (h - 0.04) / 4
            yy += (h - 0.04) / 8
            m = Matrix.Translation(G(cx + s * (w * 0.46 + (yy - y0) * 0.14), yy, cz)) @ Matrix.Rotation(math.radians(-s * 8), 4, "Y")
            tub_y.add(box_bm(0.04, l, (h - 0.04) / 4 - 0.008, 0.006), m)
            m = Matrix.Translation(G(cx, yy, cz + s * (l * 0.48 + (yy - y0) * 0.14))) @ Matrix.Rotation(math.radians(s * 8), 4, "X")
            tub_x.add(box_bm(w + (yy - y0) * 0.28, 0.04, (h - 0.04) / 4 - 0.008, 0.006), m)
        for y in (y0 + 0.08, y0 + h - 0.06):  # bands round the sides
            m = Matrix.Translation(G(cx + s * (w * 0.47 + (y - y0) * 0.14 + 0.012), y, cz)) @ Matrix.Rotation(math.radians(-s * 8), 4, "Y")
            iron.add(box_bm(0.012, l + 0.03, 0.05, 0.003), m)
            m = Matrix.Translation(G(cx, y, cz + s * (l * 0.49 + (y - y0) * 0.14 + 0.012))) @ Matrix.Rotation(math.radians(s * 8), 4, "X")
            iron.add(box_bm(w + (y - y0) * 0.28 + 0.03, 0.012, 0.05, 0.003), m)
    for z in (-0.28, 0.28):  # axles and wheels sitting on the rails
        ax = bmesh.new()
        bmesh.ops.create_cone(ax, cap_ends=True, segments=10, radius1=0.022, radius2=0.022, depth=0.72, matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
        iron.add(ax, Matrix.Translation(G(cx, WHEEL_Y, cz + z)))
        for x in (-0.3, 0.3):
            for rr, d, dx in ((0.11, 0.045, 0.0), (0.13, 0.014, -0.03), (0.04, 0.075, 0.0)):  # tread, flange (inside), hub
                wh = bmesh.new()
                bmesh.ops.create_cone(wh, cap_ends=True, segments=28, radius1=rr, radius2=rr, depth=d, matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
                iron.add(wh, Matrix.Translation(G(cx + x + math.copysign(dx, x), WHEEL_Y, cz + z)))
    iron.add(box_bm(0.08, 0.12, 0.03, 0.004), Matrix.Translation(G(cx, 0.36, cz + l * 0.5 + 0.06)))  # the coupling
    highs.append(tub_y.obj("hi_cart_y", coll, mats["plank_y"]))
    highs.append(tub_x.obj("hi_cart_x", coll, mats["plank_x"]))
    highs.append(iron.obj("hi_cart_iron", coll, mats["iron"]))
    lumps = Acc()
    rnd = random.Random(12)
    cells = [((i + 0.5) / 5 * 2 - 1, (j + 0.5) / 7 * 2 - 1) for i in range(5) for j in range(7)]
    cells += [(rnd.uniform(-0.6, 0.6), rnd.uniform(-0.6, 0.6)) for _ in range(14)]
    for k, (u, v) in enumerate(cells):
        u, v = u + rnd.uniform(-0.12, 0.12), v + rnd.uniform(-0.1, 0.1)
        hgt = y0 + h - 0.07 + 0.13 * (1 - 0.6 * (u * u + v * v)) + (0.05 if k >= 35 else 0.0) + rnd.uniform(-0.02, 0.02)
        s = rnd.uniform(0.12, 0.19)
        lumps.add(rock_shape(4000 + k, (s / 2, s / 2, s * 0.45), 3, True), Matrix.Translation(G(cx + u * 0.25, hgt, cz + v * 0.36)) @ Matrix.Rotation(rnd.uniform(0, 6.3), 4, "Z"))
    fill = ico(4)
    for v in fill.verts:
        v.co = Vector((v.co.x * (w / 2 + 0.02), v.co.y * (l / 2 + 0.02), max(-0.02, v.co.z) * 0.12))
    highs.append(obj_from_bm("hi_cart_fill", fill, coll, mats["dirt"], Matrix.Translation(G(cx, y0 + h - 0.1, cz))))
    # the heap beside the track: a mound of small stuff, chunks on it
    hx, hz = HEAP
    for k in range(48):
        a, r = rnd.uniform(0, 2 * math.pi), math.sqrt(rnd.uniform(0, 1)) * 0.58
        s = rnd.uniform(0.14, 0.27) * (1 - r * 0.6)
        y = (0.5 - r * 0.8) * 0.85 + s * 0.12
        lumps.add(rock_shape(4100 + k, (s / 2, s / 2, s * 0.42), 3, True), Matrix.Translation(G(hx + math.cos(a) * r, max(s * 0.15, y), hz + math.sin(a) * r)) @ Matrix.Rotation(rnd.uniform(0, 6.3), 4, "Z"))
    highs.append(lumps.obj("hi_ore", coll, ore))
    mound = ico(5)
    for v in mound.verts:
        v.co = Vector((v.co.x * 0.56, v.co.y * 0.52, v.co.z * 0.34 - 0.08))
        v.co.z += 0.03 * noise.noise(v.co * 6)
    highs.append(obj_from_bm("hi_mound", mound, coll, mats["dirt"], Matrix.Translation(G(hx, 0, hz))))

    # a pick leaning on the heap: an ash handle and a curved iron head
    foot, top = G(hx - 0.6, 0.0, hz + 0.6), G(hx - 0.22, 0.86, hz + 0.3)
    d = (top - foot).normalized()
    hdl = bmesh.new()
    bmesh.ops.create_cone(hdl, cap_ends=True, segments=10, radius1=0.02, radius2=0.017, depth=0.98, matrix=Matrix.Rotation(math.pi / 2, 4, "Y") @ Matrix.Translation((0, 0, 0.49)))
    highs.append(obj_from_bm("hi_pick_handle", hdl, coll, mats["plank_x"], frame(foot, top)))
    head = Acc()
    hm = frame(foot, top) @ Matrix.Translation((0.93, 0, 0))
    for k in range(9):
        t = (k - 4) / 4
        seg = box_bm(0.05 - 0.02 * abs(t), 0.075, 0.045 - 0.015 * abs(t), 0.004)
        head.add(seg, hm @ Matrix.Translation((-0.06 * t * t, t * 0.27, 0)) @ Matrix.Rotation(-t * 0.35, 4, "Z"))
    head.add(box_bm(0.07, 0.06, 0.06, 0.006), hm)
    highs.append(head.obj("hi_pick_head", coll, mats["iron"]))

    # the lantern: an arm off the post, an iron hood and base, four bars, warm glass
    lx, lz = LANTERN
    lamp = Acc()
    lamp.add(box_bm(0.045, 0.32, 0.045, 0.006), Matrix.Translation(G(lx, 1.62, lz + 0.16)))
    lamp.add(box_bm(0.03, 0.03, 0.14, 0.004), Matrix.Translation(G(lx, 1.62 - 0.07, lz + 0.3)))
    c = G(lx, 1.38, lz + 0.3)
    hood = bmesh.new()
    bmesh.ops.create_cone(hood, cap_ends=True, segments=4, radius1=0.12, radius2=0.03, depth=0.07, matrix=Matrix.Rotation(math.pi / 4, 4, "Z"))
    lamp.add(hood, Matrix.Translation(c + Vector((0, 0, 0.14))))
    lamp.add(box_bm(0.15, 0.15, 0.03, 0.005), Matrix.Translation(c - Vector((0, 0, 0.12))))
    for x in (-0.065, 0.065):
        for y in (-0.065, 0.065):
            lamp.add(box_bm(0.014, 0.014, 0.24, 0.003), Matrix.Translation(c + Vector((x, y, 0))))
    lamp.add(box_bm(0.135, 0.135, 0.012, 0.002), Matrix.Translation(c + Vector((0, 0, 0.105))))
    highs.append(lamp.obj("hi_lamp_iron", coll, mats["iron"]))
    glass = box_bm(0.115, 0.115, 0.2, 0.01)
    highs.append(obj_from_bm("hi_lamp_glass", glass, coll, mats["glass"], Matrix.Translation(c)))
    return highs


# ---------------------------------------------------------------- low model
def build_low(coll, mat):
    """The game mesh: the hill (its own UVs, v 0..0.335) and everything else (smart UVs packed above it), and the far mesh."""
    hill = obj_from_bm("Mine_hill", hill_mesh(56, 13, False), coll, mat)
    far_hill = obj_from_bm("Mine_farhill", hill_mesh(56, 13, False, step_a=4, step_r=2), coll, mat)
    rest = Acc()
    for kind, c, size, yaw, seed in rock_layout():
        rest.add(rock_shape(seed, half_of(size), 2, False), rock_matrix(c, yaw, seed), far=1 if (kind == "jamb" and max(size) > 0.7) or (kind == "brow" and abs(c[0]) < 0.3) else 0)
    for s in (-1, 1):  # the throat walls and ceiling (boxes with only the faces that show)
        # (fronts only 3 cm proud of the cliff face, so their outer sides hardly show)
        wl = box_bm(0.3, FACE_Z - BACK_Z + 0.05, 2.17)
        bmesh.ops.delete(wl, geom=[f for f in wl.faces if f.normal.z < -0.9], context="FACES")
        rest.add(wl, Matrix.Translation(G(s * (WALL_X + 0.15), 1.035, (FACE_Z + 0.03 + BACK_Z - 0.02) / 2)), far=1)
    ceil = box_bm(2 * WALL_X + 0.6, FACE_Z - BACK_Z + 0.05, 0.26)
    rest.add(ceil, Matrix.Translation(G(0, ADIT_H + 0.3, (FACE_Z + 0.03 + BACK_Z - 0.02) / 2)), far=1)
    fl = box_bm(2 * WALL_X + 0.1, FACE_Z - DARK_Z + 0.5, 0.04)
    bmesh.ops.delete(fl, geom=[f for f in fl.faces if f.normal.z < -0.9], context="FACES")
    rest.add(fl, Matrix.Translation(G(0, 0.0, (FACE_Z + DARK_Z) / 2 + 0.1)))
    for i, (a, b, r, far) in enumerate(logs_layout()):
        pa, pb = G(*a), G(*b)
        rest.add(log_bm((pb - pa).length, r, 7 if r > 0.08 else 5, 1, False, i), frame(pa, pb), far=far)
    for c, L, tilt in lagging_boards():
        bd = box_bm(0.25, L, 0.045)
        rest.add(bd, Matrix.Translation(G(*c)) @ Matrix.Rotation(-tilt, 4, "X"))
    for x, z, yaw in sleepers():
        sb = box_bm(0.95, 0.16, 0.075)
        bmesh.ops.delete(sb, geom=[f for f in sb.faces if f.normal.z < -0.9], context="FACES")
        rest.add(sb, Matrix.Translation(G(x, 0.03, z)) @ Matrix.Rotation(math.radians(yaw), 4, "Z"))
    rest.add(box_bm(0.9, 0.14, 0.14), Matrix.Translation(G(0, 0.1, 3.36)))
    z0, z1 = DARK_Z - 0.04, 3.32
    for x in (-0.3, 0.3):
        rb = box_bm(0.055, z1 - z0, 0.07)
        bmesh.ops.delete(rb, geom=[f for f in rb.faces if f.normal.z < -0.9], context="FACES")
        rest.add(rb, Matrix.Translation(G(x, 0.103, (z0 + z1) / 2)))
    # the cart: a tapered open tub (outside, rim and the ore heaped in it), axles, four wheels
    cx, cz = CART
    w, l, h, y0 = 0.66, 0.95, 0.5, 0.37
    tub = bmesh.new()
    lo_ring = [tub.verts.new(G(cx + sx * (w / 2 + 0.01), y0, cz + sz * (l / 2 + 0.01))) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    hi_ring = [tub.verts.new(G(cx + sx * (w / 2 + 0.08), y0 + h, cz + sz * (l / 2 + 0.08))) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    in_ring = [tub.verts.new(G(cx + sx * (w / 2 + 0.03), y0 + h, cz + sz * (l / 2 + 0.03))) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    in_lo = [tub.verts.new(G(cx + sx * (w / 2 - 0.02), y0 + h - 0.1, cz + sz * (l / 2 - 0.02))) for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    for k in range(4):
        k1 = (k + 1) % 4
        tub.faces.new((lo_ring[k], lo_ring[k1], hi_ring[k1], hi_ring[k]))
        tub.faces.new((hi_ring[k], hi_ring[k1], in_ring[k1], in_ring[k]))
        tub.faces.new((in_ring[k], in_ring[k1], in_lo[k1], in_lo[k]))
    tub.faces.new(lo_ring[::-1])
    bmesh.ops.recalc_face_normals(tub, faces=list(tub.faces))
    rest.add(tub, far=1)
    lump = ico(2)
    for v in lump.verts:
        v.co = Vector((v.co.x * (w / 2 + 0.01), v.co.y * (l / 2 + 0.01), max(-0.02, v.co.z) * 0.19))
        v.co.z += 0.04 * noise.noise(v.co * 11)
    bmesh.ops.delete(lump, geom=[f for f in lump.faces if f.calc_center_median().z < -0.015], context="FACES")
    rest.add(lump, Matrix.Translation(G(cx, y0 + h - 0.1, cz)), far=1)
    for z in (-0.28, 0.28):
        ax = bmesh.new()
        bmesh.ops.create_cone(ax, cap_ends=False, segments=4, radius1=0.025, radius2=0.025, depth=0.7, matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
        rest.add(ax, Matrix.Translation(G(cx, WHEEL_Y, cz + z)))
        for x in (-0.3, 0.3):
            wh = bmesh.new()
            bmesh.ops.create_cone(wh, cap_ends=True, segments=10, radius1=0.12, radius2=0.12, depth=0.06, matrix=Matrix.Rotation(math.pi / 2, 4, "Y"))
            rest.add(wh, Matrix.Translation(G(cx + x - math.copysign(0.01, x), WHEEL_Y, cz + z)))
    # the heap: a low lumpy mound and a few chunks on it
    hx, hz = HEAP
    md = ico(2)
    for v in md.verts:
        v.co = Vector((v.co.x * 0.66, v.co.y * 0.62, v.co.z * 0.47 - 0.08))
        v.co += v.co.normalized() * 0.04 * noise.noise(v.co * 7)
    bmesh.ops.delete(md, geom=[f for f in md.faces if f.calc_center_median().z < -0.05], context="FACES")
    rest.add(md, Matrix.Translation(G(hx, 0, hz)), far=1)
    rnd = random.Random(12)
    for k in range(5):
        a, r = rnd.uniform(0, 2 * math.pi), rnd.uniform(0.15, 0.45)
        s = rnd.uniform(0.16, 0.24)
        rest.add(rock_shape(4200 + k, (s / 2, s / 2, s * 0.4), 1, False), Matrix.Translation(G(hx + math.cos(a) * r, 0.42 - r * 0.55, hz + math.sin(a) * r)))
    # the pick
    foot, top = G(hx - 0.6, 0.0, hz + 0.6), G(hx - 0.22, 0.86, hz + 0.3)
    hd = bmesh.new()
    bmesh.ops.create_cone(hd, cap_ends=False, segments=4, radius1=0.022, radius2=0.02, depth=0.98, matrix=Matrix.Rotation(math.pi / 2, 4, "Y") @ Matrix.Translation((0, 0, 0.49)))
    rest.add(hd, frame(foot, top))
    hm = frame(foot, top) @ Matrix.Translation((0.93, 0, 0))
    for t in (-0.5, 0.5):
        rest.add(box_bm(0.045, 0.3, 0.04), hm @ Matrix.Translation((-0.02, t * 0.28, 0)) @ Matrix.Rotation(-t * 0.5, 4, "Z"))
    # the lantern: arm, hood, glass box and base
    lx, lz = LANTERN
    rest.add(box_bm(0.045, 0.32, 0.045), Matrix.Translation(G(lx, 1.62, lz + 0.16)))
    c = G(lx, 1.38, lz + 0.3)
    hood = bmesh.new()
    bmesh.ops.create_cone(hood, cap_ends=True, segments=4, radius1=0.12, radius2=0.03, depth=0.07, matrix=Matrix.Rotation(math.pi / 4, 4, "Z"))
    rest.add(hood, Matrix.Translation(c + Vector((0, 0, 0.14))))
    rest.add(box_bm(0.15, 0.15, 0.27), Matrix.Translation(c - Vector((0, 0, 0.02))))
    rest_ob = rest.obj("Mine_rest", coll, mat)
    return hill, far_hill, rest_ob


def unwrap(ob, v0):
    """Smart UVs for `ob`, packed into the band v0..1 of the atlas (the hill owns 0..v0)."""
    bpy.context.view_layer.update()
    for o in list(bpy.context.view_layer.objects):
        if o is not None:
            o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(55), island_margin=0.004, area_weight=0.0, correct_aspect=True,
                                 scale_to_bounds=False)
        bpy.ops.uv.pack_islands(rotate=True, margin=0.004, shape_method="CONCAVE")
        bpy.ops.object.mode_set(mode="OBJECT")
    # squeeze the packed 0..1 square into the band (keeping proportions: scale both axes, then centre)
    k = 1.0 - v0 - 0.004
    for d in ob.data.uv_layers.active.data:
        d.uv = (d.uv.x * k + (1 - k) / 2 * 0.0, v0 + 0.004 + d.uv.y * k)


def join(objs, name):
    target = objs[0]
    with bpy.context.temp_override(active_object=target, object=target, selected_objects=objs, selected_editable_objects=objs):
        bpy.ops.object.join()
    target.name = target.data.name = name
    return target


def keep_faces(ob, attr):
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    tag = bm.faces.layers.int.get(attr)
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if not f[tag]], context="FACES")
    bm.to_mesh(ob.data)
    bm.free()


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


def tris(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def main():
    bt.wipe()
    high_c, game_c = collection("High"), collection("Game")
    mats = {"rock": rock_material(), "ore": ore_material(), "bark": bark_material(), "end": endgrain_material(),
            "plank_x": plank_material("M_PlankX", 0), "plank_y": plank_material("M_PlankY", 1), "iron": iron_material(),
            "dirt": dirt_material(), "glass": flat_material("M_Glass", (0.95, 0.62, 0.22), 0.25)}
    highs = build_high(high_c, mats)
    low_mat = bpy.data.materials.new("S_Stone")
    hill, far_hill, rest = build_low(game_c, low_mat)
    unwrap(rest, REST_V)
    far_rest = rest.copy()
    far_rest.data = rest.data.copy()
    game_c.objects.link(far_rest)
    keep_faces(far_rest, "far")
    for o in (hill, far_hill):
        a = o.data.attributes.new("far", "INT", "FACE")
    low = join([hill, rest], "Mine_low")
    far = join([far_hill, far_rest], "Mine_Far")
    for ob in (low, far):
        ob.data.set_sharp_from_angle(angle=math.radians(62))
    bpy.context.view_layer.update()
    import bake_maps
    far.hide_render = True
    rays = ("visible_diffuse", "visible_glossy", "visible_transmission", "visible_volume_scatter", "visible_shadow")
    for attr in rays:  # the game mesh must not shade the high one (its AO rays would hit it)
        setattr(low, attr, False)
    res = bake_maps.run(low=low.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.15, out=TEX, name=NAME, pack_orm=True)
    for attr in rays:
        setattr(low, attr, True)
    print("BAKE", res["ok"], res.get("device"))
    preview(low_mat, NAME)
    root = bpy.data.objects.new(NAME, None)
    game_c.objects.link(root)
    low.name = low.data.name = "Mine_Body"
    low.parent = root
    far.parent = root
    far.hide_render = True
    for sname, pos in (("Socket_OreOut", G(0, 0, ORE_OUT_Z)), ("Socket_AditDark", G(0, 0, DARK_Z))):
        sock = bpy.data.objects.new(sname, None)
        sock.location = pos
        game_c.objects.link(sock)
        sock.parent = root
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    print("STATS near", tris(low), "far", tris(far), "high objects", len(highs), "high tris", sum(tris(h) for h in highs))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv and "--fast" not in argv:
        import export_asset
        dst = os.path.join(PROJECT, "Assets", "Models", "Buildings")
        r = export_asset.run(preset="unity", objects=[NAME], out=os.path.join(dst, f"{NAME}.fbx"),
                             set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", r["ok"], r["warnings"])
        for src, suffix in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
            shutil.copyfile(os.path.join(TEX, f"T_{NAME}_{src}.png"), os.path.join(dst, f"{NAME}_{suffix}.png"))


main()
