"""Caravan cart for Battle of Ages (docs/MODELS.md §4.2): a detailed high model baked onto a light game mesh.

Run headless (Blender 5.3):
  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/CaravanCart.py -- [--res 2048] [--samples 64] [--no-export]
Writes textures/T_CaravanCart_*.png, CaravanCart.blend, Assets/Models/Props/CaravanCart.fbx and the texture copies
Assets/Models/Props/CaravanCart_{BaseColor,Normal,ORM}.png.

The sizes of the code-built cart it replaces (Building/Caravans.cs, Caravan.Create): a two-wheeled cart, bed 1.3 x 2.2 m
from 0.72 to 1.125 m, wheels 0.9 m across at x = +-0.75 on one axle, the load up to ~1.45 m. Pivot: the ground under the
middle of the axle (the game puts it 0.8 m behind the caravan's origin, the mule in front). Front (-Y) = where the shafts go.
High: weathered planks (floor, two boards a side, head and tail boards), stakes, joists, bolsters and the axle-tree, two
shafts rising to the mule's flanks with iron ferrules, iron corner plates, nails and axle straps; spoked wheels (ten spokes,
five felloes, an iron tyre with nails, a turned hub with iron bands and an axle cap); the load: eight burlap sacks (some
stamped) lashed by two ropes, two oak barrels with iron hoops.
Low: CaravanCart_Body, CaravanCart_WheelL / _WheelR (pivot on the axle, they turn about X), CaravanCart_Far (own UVs in the
same atlas, its islands at a lower density). Blender axes: front = -Y, up = +Z, 1 unit = 1 m.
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

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
TEX = os.path.join(HERE, "textures")
NAME = "CaravanCart"
rng = random.Random(1907)
TAU = 2 * math.pi

# ---- dimensions (metres) ----
AXZ = 0.45                  # axle height = wheel radius
WX = 0.75                   # wheel centre |x|
R_TYRE, R_TYRE_IN, W_TYRE = 0.45, 0.437, 0.07
R_FEL_IN, W_FEL = 0.37, 0.06
SPOKES = 10
BX, BY = 0.665, 1.10        # bed outer half width / half length
BED_Z0, FLOOR_Z, BED_Z1 = 0.72, 0.835, 1.125
BOARD = 0.03
SHAFT_X = 0.36
SHAFT_TIP = -2.42
STAKE_Y = (-0.92, -0.55, 0.55, 0.92)
BARRELS = ((-0.30, 0.81), (0.30, 0.81))
BARREL_H, BARREL_RH, BARREL_RB = 0.60, 0.185, 0.22
ROPE_X = (-0.22, 0.22)


def shaft_z(y):
    """Centre height of a shaft: level under the bed, rising toward the mule's flanks."""
    if y >= -BY:
        return 0.67
    return 0.67 + 0.24 * ((-BY - y) / (-BY - SHAFT_TIP)) ** 1.5


def shaft_wh(y):
    t = 0.0 if y >= -BY else (-BY - y) / (-BY - SHAFT_TIP)
    return 0.085 - 0.023 * t, 0.10 - 0.03 * t


def wipe():
    for ob in list(bpy.data.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    for coll in (bpy.data.meshes, bpy.data.materials, bpy.data.images):
        for d in list(coll):
            coll.remove(d)


def collection(name):
    c = bpy.data.collections.get(name) or bpy.data.collections.new(name)
    if c.name not in bpy.context.scene.collection.children:
        bpy.context.scene.collection.children.link(c)
    return c


def tris_of(me):
    return sum(len(p.vertices) - 2 for p in me.polygons)


# ---------------------------------------------------------------- geometry helpers
def bevel_sharp(bm, offset, segs=1, angle=25):
    edges = [e for e in bm.edges if e.is_manifold and e.calc_face_angle(0) > math.radians(angle)]
    if edges and offset > 0:
        bmesh.ops.bevel(bm, geom=edges, offset=offset, segments=segs, profile=0.5, affect="EDGES", clamp_overlap=True)
    return bm


def bm_box(sx, sy, sz, bevel=0.0, segs=2, drop=()):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector((v.co.x * sx, v.co.y * sy, v.co.z * sz))
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=segs, profile=0.5, affect="EDGES",
                        clamp_overlap=True)
    if drop:
        bm.normal_update()
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if any(f.normal.dot(Vector(d)) > 0.99 for d in drop)],
                         context="FACES")
    return bm


def solid(outer, inner, nu, nv, closed_u=False):
    """A closed solid between two parametric surfaces outer(u, v) / inner(u, v), u, v in 0..1."""
    bm = bmesh.new()
    iu = range(nu) if closed_u else range(nu + 1)
    O = [[bm.verts.new(outer(i / nu, j / nv)) for j in range(nv + 1)] for i in iu]
    I = [[bm.verts.new(inner(i / nu, j / nv)) for j in range(nv + 1)] for i in iu]
    n = len(O)
    for i in (range(n) if closed_u else range(n - 1)):
        k = (i + 1) % n
        for j in range(nv):
            bm.faces.new((O[i][j], O[k][j], O[k][j + 1], O[i][j + 1]))
            bm.faces.new((I[i][j + 1], I[k][j + 1], I[k][j], I[i][j]))
        bm.faces.new((O[i][0], I[i][0], I[k][0], O[k][0]))
        bm.faces.new((O[k][nv], I[k][nv], I[i][nv], O[i][nv]))
    if not closed_u:
        for i in (0, n - 1):
            for j in range(nv):
                bm.faces.new((O[i][j], O[i][j + 1], I[i][j + 1], I[i][j]))
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def lathe(profile, segs, phase=0.0):
    """Surface of revolution about Z. profile = [(r, z), ...] going up the outside and over the top (r = 0: a pole);
    faces wind outward for that direction (a section going down faces the axis, as a recess should)."""
    bm = bmesh.new()
    rings = []
    for r, z in profile:
        if r < 1e-7:
            rings.append([bm.verts.new((0.0, 0.0, z))])
        else:
            rings.append([bm.verts.new((r * math.cos(phase + TAU * i / segs), r * math.sin(phase + TAU * i / segs), z))
                          for i in range(segs)])
    for a, b in zip(rings, rings[1:]):
        for i in range(segs):
            j = (i + 1) % segs
            if len(a) == 1 and len(b) == 1:
                continue
            if len(a) == 1:
                bm.faces.new((a[0], b[j], b[i]))
            elif len(b) == 1:
                bm.faces.new((a[i], a[j], b[0]))
            else:
                bm.faces.new((a[i], a[j], b[j], b[i]))
    return bm


def sweep(points, sizes, side=Vector((1, 0, 0))):
    """Rectangular section along a polyline; sizes = [(w along side, h), ...]. Closed (end caps)."""
    bm = bmesh.new()
    rings = []
    for k, p in enumerate(points):
        t = (points[min(k + 1, len(points) - 1)] - points[max(k - 1, 0)]).normalized()
        up = t.cross(side).normalized()
        w, h = sizes[k]
        rings.append([bm.verts.new(p + side * sx * w / 2 + up * sz * h / 2)
                      for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))])
    for a, b in zip(rings, rings[1:]):
        for i in range(4):
            j = (i + 1) % 4
            bm.faces.new((a[i], a[j], b[j], b[i]))
    bm.faces.new(rings[0])
    bm.faces.new(rings[-1][::-1])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def tapered_bar(p0, p1, side, s0, s1, ends=True):
    """Box from p0 to p1, section (along side, the other) s0 at p0 and s1 at p1."""
    d = (p1 - p0).normalized()
    other = d.cross(side).normalized()
    bm = bmesh.new()
    rings = [[bm.verts.new(p + side * a * s[0] / 2 + other * b * s[1] / 2)
              for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))] for p, s in ((p0, s0), (p1, s1))]
    for i in range(4):
        j = (i + 1) % 4
        bm.faces.new((rings[0][i], rings[0][j], rings[1][j], rings[1][i]))
    bm.faces.new(rings[0])
    bm.faces.new(rings[1][::-1])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    if not ends:
        bm.normal_update()
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if abs(f.normal.dot(d)) > 0.9], context="FACES")
    return bm


def bm_dome(r, flat=0.55, u=10, v=4):
    """Rivet / nail head: a flattened half sphere on the local XY plane, pointing +Z, closed underneath."""
    bm = bmesh.new()
    top = bm.verts.new((0, 0, r * flat))
    rings = []
    for k in range(1, v + 1):
        phi = (math.pi / 2) * k / v
        rings.append([bm.verts.new((r * math.sin(phi) * math.cos(TAU * i / u), r * math.sin(phi) * math.sin(TAU * i / u),
                                    r * flat * math.cos(phi))) for i in range(u)])
    for i in range(u):
        bm.faces.new((top, rings[0][i], rings[0][(i + 1) % u]))
    for k in range(v - 1):
        for i in range(u):
            a, b = rings[k], rings[k + 1]
            bm.faces.new((a[i], b[i], b[(i + 1) % u], a[(i + 1) % u]))
    bm.faces.new(rings[-1][::-1])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def bm_torus(major, minor, seg_major=16, seg_minor=6):
    bm = bmesh.new()
    rings = []
    for i in range(seg_major):
        a = TAU * i / seg_major
        rings.append([bm.verts.new(((major + minor * math.cos(TAU * j / seg_minor)) * math.cos(a),
                                    (major + minor * math.cos(TAU * j / seg_minor)) * math.sin(a),
                                    minor * math.sin(TAU * j / seg_minor))) for j in range(seg_minor)])
    for i in range(seg_major):
        for j in range(seg_minor):
            a, b = rings[i], rings[(i + 1) % seg_major]
            bm.faces.new((a[j], b[j], b[(j + 1) % seg_minor], a[(j + 1) % seg_minor]))
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def frame(origin, xdir, ydir):
    x = Vector(xdir).normalized()
    y = (Vector(ydir) - x * x.dot(Vector(ydir))).normalized()
    z = x.cross(y)
    m = Matrix((x, y, z)).transposed().to_4x4()
    m.translation = Vector(origin)
    return m


def M(loc=(0, 0, 0), rot=(0, 0, 0)):
    from mathutils import Euler
    return Matrix.Translation(Vector(loc)) @ Euler(rot).to_matrix().to_4x4()


class Acc:
    """Collects bmesh pieces (transformed) into one object."""

    def __init__(self):
        self.bm = bmesh.new()

    def add(self, piece, matrix=Matrix()):
        piece.transform(matrix)
        me = bpy.data.meshes.new("_tmp")
        piece.to_mesh(me)
        piece.free()
        self.bm.from_mesh(me)
        bpy.data.meshes.remove(me)

    def object(self, name, coll, mat=None, smooth=True):
        me = bpy.data.meshes.new(name)
        self.bm.to_mesh(me)
        self.bm.free()
        if smooth:
            me.shade_smooth()
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        if mat:
            me.materials.append(mat)
        return ob


def piece(name, bm, F, coll, mat, highs):
    """A high piece: bm given in world space, stored in its own frame F (local X = the grain)."""
    bm.transform(F.inverted())
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.shade_smooth()
    ob = bpy.data.objects.new(name, me)
    ob.matrix_world = F
    me.materials.append(mat)
    coll.objects.link(ob)
    highs.append(ob)
    return ob


def local_piece(name, bm_local, F, coll, mat, highs):
    """A high piece built in its own frame F already."""
    bm_local.transform(F)
    return piece(name, bm_local, F, coll, mat, highs)


# ---------------------------------------------------------------- materials (Cycles procedurals, baked)
def sock(node, ident, out=False):
    for s in (node.outputs if out else node.inputs):
        if (s.identifier == ident or s.name == ident) and s.enabled:
            return s
    raise KeyError(f"{node.bl_idname}: no socket {ident}")


def _feed(nt, socket, value):
    if hasattr(value, "is_output"):
        nt.links.new(value, socket)
    elif isinstance(value, (tuple, list)):
        socket.default_value = tuple(value) + ((1.0,) if len(value) == 3 and len(socket.default_value) == 4 else ())
    else:
        socket.default_value = value


def mix(nt, a, b, fac, blend="MIX"):
    n = nt.nodes.new("ShaderNodeMix")
    n.data_type, n.blend_type, n.clamp_result = "RGBA", blend, True
    _feed(nt, sock(n, "Factor_Float"), fac)
    _feed(nt, sock(n, "A_Color"), a)
    _feed(nt, sock(n, "B_Color"), b)
    return sock(n, "Result_Color", out=True)


def mnode(nt, op, a, b=None, clamp=False):
    n = nt.nodes.new("ShaderNodeMath")
    n.operation, n.use_clamp = op, clamp
    _feed(nt, n.inputs[0], a)
    if b is not None:
        _feed(nt, n.inputs[1], b)
    return n.outputs[0]


def _rgba(c):
    return (c, c, c, 1.0) if isinstance(c, (int, float)) else tuple(c) + (1.0,)


def ramp(nt, fac, stops):
    """stops: [(position, value)] with ascending positions (Blender re-sorts them as they are added)."""
    assert all(a[0] < b[0] for a, b in zip(stops, stops[1:])), stops
    n = nt.nodes.new("ShaderNodeValToRGB")
    els = n.color_ramp.elements
    els[0].position, els[0].color = stops[0][0], _rgba(stops[0][1])
    els[1].position, els[1].color = stops[-1][0], _rgba(stops[-1][1])
    for pos, col in stops[1:-1]:
        e = els.new(pos)
        e.color = _rgba(col)
    _feed(nt, n.inputs["Fac"], fac)
    return n.outputs["Color"]


def bw(nt, color):
    """Colour -> float (the red channel of a grey ramp)."""
    s = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(color, s.inputs["Color"])
    return s.outputs["Red"]


def edge_mask(nt, radius, gain):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    bev = nt.nodes.new("ShaderNodeBevel")
    bev.samples = 8
    bev.inputs["Radius"].default_value = radius
    dot = nt.nodes.new("ShaderNodeVectorMath")
    dot.operation = "DOT_PRODUCT"
    nt.links.new(bev.outputs["Normal"], dot.inputs[0])
    nt.links.new(geo.outputs["Normal"], dot.inputs[1])
    return mnode(nt, "MULTIPLY", mnode(nt, "SUBTRACT", 1.0, dot.outputs["Value"]), gain, clamp=True)


def ao(nt, dist):
    n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    n.samples = 16
    n.inputs["Distance"].default_value = dist
    return n.outputs["AO"]


def noise_t(nt, vec, scale, detail=4.0, rough=0.55):
    n = nt.nodes.new("ShaderNodeTexNoise")
    if vec is not None:
        nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail
    n.inputs["Roughness"].default_value = rough
    return n.outputs["Fac"]


def new_material(name):
    m = bpy.data.materials.new(name)
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    return m, nt, bsdf


def bump(nt, bsdf, height, strength, distance):
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = strength
    b.inputs["Distance"].default_value = distance
    nt.links.new(height, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def stretched(nt, p, sx, sy=1.0, sz=1.0):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Scale"].default_value = (sx, sy, sz)
    nt.links.new(p, m.inputs["Vector"])
    return m.outputs["Vector"]


def world_xyz(nt):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    s = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Position"], s.inputs[0])
    return s.outputs["X"], s.outputs["Y"], s.outputs["Z"]


def normal_z(nt):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    s = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Normal"], s.inputs[0])
    return s.outputs["Z"]


def wheel_radius(nt):
    """Distance from the axle line (both wheels share it): a wheel's dirt must not depend on where it has turned."""
    _, y, z = world_xyz(nt)
    dz = mnode(nt, "SUBTRACT", z, AXZ)
    return mnode(nt, "SQRT", mnode(nt, "ADD", mnode(nt, "MULTIPLY", y, y), mnode(nt, "MULTIPLY", dz, dz)))


DUST = (0.2, 0.172, 0.13)


def dust_mask(nt, p, mode, amount):
    """Steppe dust: low on the bed and shafts, round the rim of a wheel (by radius, so it turns with the wheel)."""
    splotch = ramp(nt, noise_t(nt, p, 7.0, 4.0, 0.6), [(0.32, 0.15), (0.62, 1.0)])
    if mode == "wheel":
        where = ramp(nt, wheel_radius(nt), [(0.24, 0.0), (0.445, 1.0)])
    else:
        _, _, z = world_xyz(nt)
        where = ramp(nt, z, [(0.5, 1.0), (1.0, 0.0)])
    return mnode(nt, "MULTIPLY", mnode(nt, "MULTIPLY", bw(nt, where), bw(nt, splotch)), amount, clamp=True)


def wood_material(name, tints, grey=0.3, dust="body", dust_amount=0.6, grease=False):
    m, nt, bsdf = new_material(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    rnd = nt.nodes.new("ShaderNodeObjectInfo").outputs["Random"]
    off = nt.nodes.new("ShaderNodeCombineXYZ")
    _feed(nt, off.inputs["X"], mnode(nt, "MULTIPLY", rnd, 3.1))
    _feed(nt, off.inputs["Y"], mnode(nt, "ADD", mnode(nt, "MULTIPLY", rnd, 0.24), 0.10))
    _feed(nt, off.inputs["Z"], mnode(nt, "SUBTRACT", mnode(nt, "MULTIPLY", rnd, 0.40), 0.20))
    vec = nt.nodes.new("ShaderNodeVectorMath")
    vec.operation = "ADD"
    nt.links.new(tc.outputs["Object"], vec.inputs[0])
    nt.links.new(off.outputs["Vector"], vec.inputs[1])
    p = vec.outputs["Vector"]
    warp = noise_t(nt, stretched(nt, p, 0.08), 6.0, 2.0, 0.5)
    wp = nt.nodes.new("ShaderNodeVectorMath")
    wp.operation = "ADD"
    nt.links.new(p, wp.inputs[0])
    wv = nt.nodes.new("ShaderNodeCombineXYZ")
    _feed(nt, wv.inputs["Y"], mnode(nt, "MULTIPLY", warp, 0.03))
    _feed(nt, wv.inputs["Z"], mnode(nt, "MULTIPLY", warp, 0.03))
    nt.links.new(wv.outputs["Vector"], wp.inputs[1])
    wave = nt.nodes.new("ShaderNodeTexWave")
    wave.wave_type, wave.rings_direction, wave.wave_profile = "RINGS", "X", "SAW"
    nt.links.new(wp.outputs["Vector"], wave.inputs["Vector"])
    wave.inputs["Scale"].default_value = 16.0
    wave.inputs["Distortion"].default_value = 0.0
    wave.inputs["Detail"].default_value = 0.0
    lines = ramp(nt, wave.outputs["Fac"], [(0.0, 1.0), (0.75, 0.95), (0.92, 0.55), (1.0, 0.78)])
    pores = noise_t(nt, stretched(nt, p, 0.025), 160.0, 3.0, 0.6)
    streak = noise_t(nt, stretched(nt, p, 0.05), 22.0, 3.0, 0.55)
    blotch = noise_t(nt, p, 6.0, 3.0, 0.5)
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    vor.feature = "F1"
    nt.links.new(stretched(nt, p, 0.22), vor.inputs["Vector"])
    vor.inputs["Scale"].default_value = 5.0
    kon = mnode(nt, "GREATER_THAN", bw(nt, vor.outputs["Color"]), 0.8)
    kd = vor.outputs["Distance"]
    knot = mnode(nt, "MULTIPLY", bw(nt, ramp(nt, kd, [(0.035, 1.0), (0.075, 0.0)])), kon)
    halo = mnode(nt, "MULTIPLY", bw(nt, ramp(nt, kd, [(0.05, 0.0), (0.08, 1.0), (0.14, 0.0)])), kon)

    col = mix(nt, ramp(nt, rnd, tints), lines, 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, pores, [(0.3, 0.86), (0.7, 1.06)]), 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, streak, [(0.3, 0.84), (0.7, 1.10)]), 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, blotch, [(0.3, 0.9), (0.7, 1.06)]), 1.0, "MULTIPLY")
    col = mix(nt, col, (0.025, 0.014, 0.008), mnode(nt, "MULTIPLY", knot, 0.85))
    col = mix(nt, col, (0.05, 0.028, 0.014), mnode(nt, "MULTIPLY", halo, 0.35))
    # weather: sun-greyed on top, light worn edges, grime in seams, dust
    up = mnode(nt, "MULTIPLY", mnode(nt, "SUBTRACT", normal_z(nt), 0.3), 1.5, clamp=True)
    col = mix(nt, col, (0.125, 0.115, 0.1), mnode(nt, "ADD", mnode(nt, "MULTIPLY", up, grey), grey * 0.35))
    wear = mnode(nt, "MULTIPLY", edge_mask(nt, 0.004, 8.0),
                 bw(nt, ramp(nt, noise_t(nt, p, 60.0, 3.0), [(0.42, 0.0), (0.56, 1.0)])), clamp=True)
    col = mix(nt, col, (0.2, 0.135, 0.08), mnode(nt, "MULTIPLY", wear, 0.5))
    cavity = mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.02))
    col = mix(nt, col, (0.018, 0.013, 0.009), mnode(nt, "MULTIPLY", cavity, 1.3, clamp=True))
    rough = mnode(nt, "ADD", mnode(nt, "ADD", 0.66, mnode(nt, "MULTIPLY", pores, 0.14)), mnode(nt, "MULTIPLY", rnd, 0.08))
    if grease:
        g = bw(nt, ramp(nt, wheel_radius(nt), [(0.075, 1.0), (0.135, 0.0)]))
        col = mix(nt, col, (0.014, 0.011, 0.008), mnode(nt, "MULTIPLY", g, 0.75))
        rough = mnode(nt, "SUBTRACT", rough, mnode(nt, "MULTIPLY", g, 0.3))
    if dust:
        d = dust_mask(nt, p, dust, dust_amount)
        col = mix(nt, col, DUST, d)
        rough = mnode(nt, "ADD", rough, mnode(nt, "MULTIPLY", d, 0.25))
    nt.links.new(col, bsdf.inputs["Base Color"])
    rough = mnode(nt, "SUBTRACT", rough, mnode(nt, "MULTIPLY", wear, 0.1), clamp=True)
    nt.links.new(rough, bsdf.inputs["Roughness"])
    bsdf.inputs["Metallic"].default_value = 0.0
    h = mnode(nt, "ADD", mnode(nt, "MULTIPLY", bw(nt, lines), 0.6), mnode(nt, "MULTIPLY", pores, 0.35))
    h = mnode(nt, "SUBTRACT", h, mnode(nt, "MULTIPLY", knot, 0.4))
    bump(nt, bsdf, h, 0.5, 0.001)
    return m


def metal_material(name, base, edge, rust, base_rough, dust=None, dust_amount=0.6):
    m, nt, bsdf = new_material(name)
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    hammer = noise_t(nt, p, 55.0, 2.0, 0.5)
    blot = noise_t(nt, p, 9.0, 4.0, 0.6)
    edge_w = mnode(nt, "MULTIPLY", edge_mask(nt, 0.004, 6.0),
                   bw(nt, ramp(nt, noise_t(nt, p, 40.0, 3.0), [(0.35, 0.0), (0.6, 1.0)])), clamp=True)
    cav = mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.02))
    rust_m = mnode(nt, "ADD", mnode(nt, "MULTIPLY", cav, 1.4),
                   mnode(nt, "MULTIPLY", bw(nt, ramp(nt, blot, [(0.55, 0.0), (0.75, 1.0)])), 0.6), clamp=True)
    rust_m = mnode(nt, "MULTIPLY", rust_m, bw(nt, ramp(nt, noise_t(nt, p, 22.0, 5.0), [(0.3, 0.3), (0.7, 1.0)])),
                   clamp=True)
    col = mix(nt, base, ramp(nt, hammer, [(0.3, 0.85), (0.7, 1.12)]), 1.0, "MULTIPLY")
    col = mix(nt, col, edge, edge_w)
    col = mix(nt, col, rust, rust_m)
    r = mnode(nt, "ADD", base_rough, mnode(nt, "MULTIPLY", hammer, 0.12))
    r = mnode(nt, "SUBTRACT", r, mnode(nt, "MULTIPLY", edge_w, 0.25))
    r = mnode(nt, "ADD", r, mnode(nt, "MULTIPLY", rust_m, 0.45))
    met = mnode(nt, "SUBTRACT", 1.0, mnode(nt, "MULTIPLY", rust_m, 0.9), clamp=True)
    if dust:
        d = dust_mask(nt, p, dust, dust_amount)
        col = mix(nt, col, DUST, d)
        r = mnode(nt, "ADD", r, mnode(nt, "MULTIPLY", d, 0.4))
        met = mnode(nt, "SUBTRACT", met, d, clamp=True)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(mnode(nt, "ADD", r, 0.0, clamp=True), bsdf.inputs["Roughness"])
    nt.links.new(met, bsdf.inputs["Metallic"])
    bump(nt, bsdf, mnode(nt, "ADD", hammer, mnode(nt, "MULTIPLY", rust_m, 0.6)), 0.35, 0.0008)
    return m


def burlap_material():
    m, nt, bsdf = new_material("M_Burlap")
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    rnd = nt.nodes.new("ShaderNodeObjectInfo").outputs["Random"]

    def bands(direction, scale):
        w = nt.nodes.new("ShaderNodeTexWave")
        w.wave_type, w.bands_direction, w.wave_profile = "BANDS", direction, "SIN"
        nt.links.new(p, w.inputs["Vector"])
        w.inputs["Scale"].default_value = scale
        w.inputs["Distortion"].default_value = 1.5
        w.inputs["Detail"].default_value = 1.0
        return w.outputs["Fac"]
    weft = bands("X", 95.0)
    warp = mnode(nt, "MAXIMUM", bands("Y", 95.0), bands("Z", 95.0))
    weave = mnode(nt, "MULTIPLY", mnode(nt, "ADD", weft, warp), 0.5)
    fiber = noise_t(nt, stretched(nt, p, 0.3), 70.0, 6.0, 0.65)
    blotch = noise_t(nt, p, 4.0, 3.0, 0.55)
    tint = ramp(nt, rnd, [(0.0, (0.16, 0.112, 0.058)), (0.5, (0.205, 0.148, 0.08)), (1.0, (0.235, 0.18, 0.105))])
    col = mix(nt, tint, ramp(nt, weave, [(0.2, 0.8), (0.8, 1.08)]), 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, fiber, [(0.3, 0.82), (0.7, 1.12)]), 1.0, "MULTIPLY")
    stain = bw(nt, ramp(nt, blotch, [(0.58, 0.0), (0.72, 1.0)]))
    col = mix(nt, col, mix(nt, col, (0.55, 0.5, 0.45), 1.0, "MULTIPLY"), mnode(nt, "MULTIPLY", stain, 0.6))
    # a merchant's stamp on top of some sacks: a ring with a cross, the ink worn
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(p, sep.inputs[0])
    sx = mnode(nt, "SUBTRACT", sep.outputs["X"], -0.08)
    d = mnode(nt, "SQRT", mnode(nt, "ADD", mnode(nt, "MULTIPLY", sx, sx),
                                mnode(nt, "MULTIPLY", sep.outputs["Y"], sep.outputs["Y"])))
    ring = bw(nt, ramp(nt, d, [(0.044, 0.0), (0.049, 1.0), (0.061, 1.0), (0.066, 0.0)]))
    inside = bw(nt, ramp(nt, d, [(0.04, 1.0), (0.045, 0.0)]))
    bar1 = bw(nt, ramp(nt, mnode(nt, "ABSOLUTE", sx), [(0.005, 1.0), (0.009, 0.0)]))
    bar2 = bw(nt, ramp(nt, mnode(nt, "ABSOLUTE", sep.outputs["Y"]), [(0.005, 1.0), (0.009, 0.0)]))
    mark = mnode(nt, "ADD", ring, mnode(nt, "MULTIPLY", inside, mnode(nt, "MAXIMUM", bar1, bar2)), clamp=True)
    mark = mnode(nt, "MULTIPLY", mark, bw(nt, ramp(nt, sep.outputs["Z"], [(0.02, 0.0), (0.06, 1.0)])))
    mark = mnode(nt, "MULTIPLY", mark, mnode(nt, "GREATER_THAN", rnd, 0.45))
    mark = mnode(nt, "MULTIPLY", mark, bw(nt, ramp(nt, noise_t(nt, p, 90.0, 3.0), [(0.35, 0.3), (0.6, 0.9)])))
    col = mix(nt, col, (0.07, 0.022, 0.014), mark)
    cav = mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.05))
    col = mix(nt, col, (0.025, 0.018, 0.011), mnode(nt, "MULTIPLY", cav, 1.4, clamp=True))
    up = mnode(nt, "MULTIPLY", mnode(nt, "SUBTRACT", normal_z(nt), 0.4), 1.6, clamp=True)
    col = mix(nt, col, DUST, mnode(nt, "MULTIPLY", up, 0.22))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(mnode(nt, "ADD", 0.84, mnode(nt, "MULTIPLY", fiber, 0.12)), bsdf.inputs["Roughness"])
    bsdf.inputs["Metallic"].default_value = 0.0
    bump(nt, bsdf, mnode(nt, "ADD", mnode(nt, "MULTIPLY", weave, 0.7), mnode(nt, "MULTIPLY", fiber, 0.3)), 0.55, 0.0015)
    return m


def rope_material():
    m, nt, bsdf = new_material("M_Rope")
    p = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    fiber = noise_t(nt, p, 120.0, 5.0, 0.6)
    col = mix(nt, (0.2, 0.152, 0.09), ramp(nt, fiber, [(0.3, 0.8), (0.7, 1.12)]), 1.0, "MULTIPLY")
    cav = mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.015))
    col = mix(nt, col, (0.03, 0.022, 0.013), mnode(nt, "MULTIPLY", cav, 1.5, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.88
    bump(nt, bsdf, fiber, 0.4, 0.001)
    return m


# ---------------------------------------------------------------- shapes shared by the high and the low model
def ring_pt(a, r, x):
    return Vector((x, r * math.cos(a), r * math.sin(a)))


def wheel_matrix(side):
    """Wheel frame: +x of the wheel points out of the cart. side = +1 (Blender +X, the game's left) or -1."""
    m = Matrix.Translation((side * WX, 0.0, AXZ))
    return m if side > 0 else m @ Matrix.Rotation(math.pi, 4, "Z")


def shaft_points(ys):
    return [Vector((0.0, y, shaft_z(y))) for y in ys]


def barrel_r(z):
    t = z / BARREL_H
    return BARREL_RH + (BARREL_RB - BARREL_RH) * (1.0 - (2.0 * t - 1.0) ** 2)


# Sacks lying across the bed (long axis along X): (x, y, z of the centre, length, ry, top, bottom, yaw, neck +1/-1)
SACKS = []


def layout_sacks():
    SACKS.clear()
    # a pile 4 / 3 / 2 / 1, each row in the grooves of the one below
    for row, (ys, lift) in enumerate((((-0.88, -0.56, -0.24, 0.08), 0.07), ((-0.72, -0.40, -0.08), 0.235),
                                      ((-0.56, -0.24), 0.40), ((-0.40,), 0.565))):
        for y in ys:
            SACKS.append(dict(x=rng.uniform(-0.05, 0.05), y=y, z=FLOOR_Z + lift, L=rng.uniform(0.76, 0.86) - 0.03 * row,
                              ry=0.165, rt=0.135 - 0.004 * row, rb=0.07 + 0.003 * row, yaw=rng.uniform(-6, 6),
                              neck=rng.choice((-1, 1)), up=False))
    # two tall sacks standing between the pile and the barrels
    SACKS.append(dict(x=-0.26, y=0.42, z=FLOOR_Z + 0.31, L=0.62, ry=0.15, rt=0.15, rb=0.15, yaw=20.0, neck=1, up=True))
    SACKS.append(dict(x=0.27, y=0.42, z=FLOOR_Z + 0.27, L=0.54, ry=0.14, rt=0.14, rb=0.14, yaw=-35.0, neck=1, up=True))


def sack_profile(u, standing):
    if u < 0:
        return (1.0 - abs(u) ** (6.0 if standing else 4.0)) ** 0.25
    return max(0.0, 1.0 - u ** 1.6) ** 0.7


def sack_point(s, u, th, lumps, fine, folds, seed):
    k = sack_profile(u, s["up"])
    c, sn = math.cos(th), math.sin(th)
    y = s["ry"] * k * math.copysign(abs(c) ** 0.75, c)
    z = (s["rt"] if sn > 0 else s["rb"]) * k * math.copysign(abs(sn) ** 0.85, sn)
    x = u * s["L"] / 2
    p = Vector((x, y, z))
    radial = Vector((0.0, y, z))
    if radial.length > 1e-6:
        radial.normalize()
        q = Vector((x, y, z)) * 5.0 + Vector((seed, seed * 0.7, seed * 1.3))
        n = noise.noise(q) * lumps + noise.noise(q * 4.0) * fine
        if folds and u > 0.45:
            n += folds * ((u - 0.45) / 0.55) * math.sin(7.0 * th + seed)
        p += radial * n * k
    return p


def sack_matrix(s):
    m = Matrix.Translation((s["x"], s["y"], s["z"])) @ Matrix.Rotation(math.radians(s["yaw"]), 4, "Z")
    if s["up"]:
        m = m @ Matrix.Rotation(math.radians(-90), 4, "Y")      # neck (+X) up
    elif s["neck"] < 0:
        m = m @ Matrix.Rotation(math.pi, 4, "Z")
    return m


def sack_bm(s, us, nv, th0, lumps, fine, folds, seed):
    """Closed sack in its own frame (neck at +X): rings at the given u, poles at u = -1 and +1."""
    bm = bmesh.new()
    rings = [[bm.verts.new(sack_point(s, u, th0 + TAU * j / nv, lumps, fine, folds, seed)) for j in range(nv)] for u in us]
    p0 = bm.verts.new((-s["L"] / 2, 0, 0))
    p1 = bm.verts.new((s["L"] / 2 * 0.985, 0, 0))
    for a, b in zip(rings, rings[1:]):
        for j in range(nv):
            k = (j + 1) % nv
            bm.faces.new((a[j], a[k], b[k], b[j]))
    for j in range(nv):
        k = (j + 1) % nv
        bm.faces.new((p0, rings[0][k], rings[0][j]))
        bm.faces.new((rings[-1][j], rings[-1][k], p1))
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def sack_top(y, x):
    """Highest load surface at (x, y) from the lying sacks (ellipse approximation) - for the ropes."""
    best = FLOOR_Z
    for s in SACKS:
        if s["up"] or abs(s["yaw"]) > 45:
            continue
        if abs(x - s["x"]) > s["L"] / 2 * 0.8:
            continue
        t = (y - s["y"]) / s["ry"]
        if abs(t) < 1:
            best = max(best, s["z"] + s["rt"] * math.sqrt(1 - t * t))
    return best


def rope_path(x):
    pts = [(-BY - 0.03, 0.98), (-BY - 0.025, BED_Z1 - 0.02), (-BY + 0.02, BED_Z1 + 0.016)]
    ys = [-1.05 + 0.02 * i for i in range(65)]           # to y = 0.23
    pts += [(y, sack_top(y, x) + 0.016) for y in ys]
    # upper hull: a taut rope only touches the crests
    hull = []
    for p in pts:
        while len(hull) >= 2:
            (x1, y1), (x2, y2) = hull[-2], hull[-1]
            if (x2 - x1) * (p[1] - y1) - (y2 - y1) * (p[0] - x1) >= 0:
                hull.pop()
            else:
                break
        hull.append(p)
    hull += [(0.262, 0.98), (0.272, FLOOR_Z + 0.04)]    # down into the gap behind the pile, tied to the floor
    out = []
    for (a, b) in zip(hull, hull[1:]):
        n = max(1, int(math.hypot(b[0] - a[0], b[1] - a[1]) / 0.008))
        for i in range(n):
            t = i / n
            out.append(Vector((x, a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t)))
    out.append(Vector((x, hull[-1][0], hull[-1][1])))
    # smooth the corners a little
    for _ in range(3):
        out = [out[0]] + [(out[i - 1] + out[i] * 2 + out[i + 1]) / 4 for i in range(1, len(out) - 1)] + [out[-1]]
    return out


def rope_bm(path, r=0.011, segs=12, pitch=0.034):
    bm = bmesh.new()
    rings, s = [], 0.0
    side = Vector((1, 0, 0))
    for k, p in enumerate(path):
        if k:
            s += (p - path[k - 1]).length
        t = (path[min(k + 1, len(path) - 1)] - path[max(k - 1, 0)]).normalized()
        up = t.cross(side).normalized()
        ring = []
        for j in range(segs):
            th = TAU * j / segs
            rr = r * (1.0 + 0.16 * math.cos(3 * th - TAU * s / pitch))
            ring.append(bm.verts.new(p + (side * math.cos(th) + up * math.sin(th)) * rr))
        rings.append(ring)
    for a, b in zip(rings, rings[1:]):
        for j in range(segs):
            k = (j + 1) % segs
            bm.faces.new((a[j], a[k], b[k], b[j]))
    bm.faces.new(rings[0])
    bm.faces.new(rings[-1][::-1])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def tray_bm():
    """The bed as one tray: outer walls, the rim, inner walls down to the floor, the floor and the underside."""
    bm = bm_box(2 * BX, 2 * BY, BED_Z1 - BED_Z0)
    bm.transform(Matrix.Translation((0, 0, (BED_Z0 + BED_Z1) / 2)))
    bm.normal_update()
    top = next(f for f in bm.faces if f.normal.z > 0.99)
    bmesh.ops.inset_individual(bm, faces=[top], thickness=BOARD)
    ret = bmesh.ops.extrude_face_region(bm, geom=[top])
    verts = [v for v in ret["geom"] if isinstance(v, bmesh.types.BMVert)]
    bmesh.ops.translate(bm, verts=verts, vec=(0, 0, FLOOR_Z - BED_Z1))
    bm.normal_update()
    for f in bm.faces:   # the cavity's walls must face into it, the floor up
        c = f.calc_center_median()
        if abs(c.x) < BX - BOARD + 1e-4 and abs(c.y) < BY - BOARD + 1e-4 and c.z > FLOOR_Z + 1e-3 and c.z < BED_Z1 - 1e-3:
            assert f.normal.dot(Vector((-c.x, -c.y, 0)).normalized()) > 0.9, ("tray wall", c, f.normal)
        if abs(c.z - FLOOR_Z) < 1e-4:
            assert f.normal.z > 0.99, ("tray floor", f.normal)
    return bm


LOW_SACK_U = (-0.96, -0.72, -0.2, 0.3, 0.72, 0.9)


# ---------------------------------------------------------------- high model
def build_high(coll, mats):
    highs = []
    wood, wheel_wood, barrel_wood = mats["wood"], mats["wheel_wood"], mats["barrel_wood"]
    iron_body, iron_wheel, iron_hoop = Acc(), Acc(), Acc()
    RZ = Matrix.Rotation(math.radians(90), 4, "Z")
    RY = Matrix.Rotation(math.radians(-90), 4, "Y")      # local X -> world Z

    def nail(acc, pos, normal, r=0.0085):
        q = Vector(normal).to_track_quat("Z", "Y").to_matrix().to_4x4()
        acc.add(bm_dome(r), Matrix.Translation(Vector(pos)) @ q)

    # floor planks (along Y), joists, sides and ends
    n, gap = 5, 0.004
    pw = (2 * (BX - BOARD) - gap * (n - 1)) / n
    for i in range(n):
        x = -(BX - BOARD) + pw / 2 + i * (pw + gap)
        local_piece(f"hi_floor{i}", bm_box(2 * (BY - BOARD), pw, 0.035, 0.004),
                    Matrix.Translation((x, 0, FLOOR_Z - 0.0175)) @ RZ, coll, wood, highs)
    for i, y in enumerate((-0.85, 0.0, 0.85)):
        local_piece(f"hi_joist{i}", bm_box(2 * (BX - BOARD) - 0.01, 0.08, 0.08, 0.006),
                    M((0, y, 0.76)), coll, wood, highs)
    boards = ((BED_Z0, 0.915), (0.925, BED_Z1))
    for k, (z0, z1) in enumerate(boards):
        for sx in (-1, 1):
            t = BOARD + rng.uniform(-0.003, 0.002)
            local_piece(f"hi_side{sx}_{k}", bm_box(2 * BY, t, z1 - z0, 0.005),
                        Matrix.Translation((sx * (BX - t / 2), rng.uniform(-0.004, 0.004), (z0 + z1) / 2)) @ RZ,
                        coll, wood, highs)
        for sy in (-1, 1):
            local_piece(f"hi_end{sy}_{k}", bm_box(2 * (BX - BOARD) - 0.004, BOARD, z1 - z0, 0.005),
                        M((0, sy * (BY - BOARD / 2), (z0 + z1) / 2)), coll, wood, highs)
    # stakes outside the sides, nailed through to the boards
    for sx in (-1, 1):
        for i, y in enumerate(STAKE_Y):
            local_piece(f"hi_stake{sx}_{i}", bm_box(1.19 - 0.66, 0.06, 0.04, 0.007, 2),
                        Matrix.Translation((sx * (BX + 0.02), y, (1.19 + 0.66) / 2)) @ RY, coll, wood, highs)
            for z in (0.82, 1.02):
                nail(iron_body, (sx * (BX + 0.04), y + rng.uniform(-0.008, 0.008), z), (sx, 0, 0), 0.008)
    # iron corner plates
    for sx in (-1, 1):
        for sy in (-1, 1):
            iron_body.add(bm_box(0.005, 0.13, 0.24, 0.0015, 1), M((sx * (BX + 0.0025), sy * (BY - 0.065), 1.0)))
            iron_body.add(bm_box(0.13, 0.005, 0.24, 0.0015, 1), M((sx * (BX - 0.065), sy * (BY + 0.0025), 1.0)))
            for z in (0.92, 1.08):
                nail(iron_body, (sx * (BX + 0.005), sy * (BY - 0.045), z), (sx, 0, 0), 0.007)
                nail(iron_body, (sx * (BX - 0.045), sy * (BY + 0.005), z), (0, sy, 0), 0.007)
    # shafts (also the frame under the bed), ferrules and eyes at the tips, the crossbar
    ys = [BY - 0.002] + [-BY + (SHAFT_TIP + BY) * (i / 20) for i in range(21)]
    for sx in (-1, 1):
        pts = shaft_points(ys)
        for p in pts:
            p.x = sx * SHAFT_X
        bm = bevel_sharp(sweep(pts, [shaft_wh(p.y) for p in pts]), 0.008, 2)
        piece(f"hi_shaft{sx}", bm, frame((sx * SHAFT_X, 0, 0.7), (0, -1, 0), (1, 0, 0)), coll, wood, highs)
        fy = [SHAFT_TIP + 0.02, SHAFT_TIP + 0.06]
        fp = shaft_points(fy)
        for p in fp:
            p.x = sx * SHAFT_X
        iron_body.add(bevel_sharp(sweep(fp, [(shaft_wh(y)[0] + 0.012, shaft_wh(y)[1] + 0.012) for y in fy]), 0.002))
        tip = Vector((sx * SHAFT_X, SHAFT_TIP + 0.04, shaft_z(SHAFT_TIP + 0.04) + shaft_wh(SHAFT_TIP)[1] / 2 + 0.024))
        iron_body.add(bm_torus(0.022, 0.0055, 16, 6), Matrix.Translation(tip) @ Matrix.Rotation(math.pi / 2, 4, "Y"))
    yc = -1.32
    local_piece("hi_crossbar", bm_box(0.82, 0.06, 0.06, 0.008),
                M((0, yc, shaft_z(yc) + shaft_wh(yc)[1] / 2 + 0.03)), coll, wood, highs)
    # bolsters on the axle-tree, the axle-tree, iron straps round it
    for sx in (-1, 1):
        local_piece(f"hi_bolster{sx}", bm_box(0.16, 0.12, 0.115, 0.008),
                    Matrix.Translation((sx * SHAFT_X, 0, 0.5625)) @ RZ, coll, wood, highs)
        for dx in (-0.078, 0.078):
            iron_body.add(bm_box(0.026, 0.128, 0.245, 0.002, 1), M((sx * SHAFT_X + dx, 0, 0.513)))
    local_piece("hi_axle", bm_box(2 * 0.66, 0.10, 0.11, 0.008), M((0, 0, AXZ)), coll, wood, highs)

    # ---- wheels
    for side in (1, -1):
        W = wheel_matrix(side)
        phase = 0.13 if side > 0 else 0.41
        for s in range(5):
            g = 0.004 / R_FEL_IN
            a0, a1 = phase + TAU * s / 5 + g, phase + TAU * (s + 1) / 5 - g
            bm = solid(lambda u, v: ring_pt(a0 + (a1 - a0) * u, R_TYRE_IN + 0.001, (v - 0.5) * W_FEL),
                       lambda u, v: ring_pt(a0 + (a1 - a0) * u, R_FEL_IN, (v - 0.5) * W_FEL), 16, 1)
            bevel_sharp(bm, 0.004, 2)
            am = (a0 + a1) / 2
            bm.transform(W)
            F = W @ frame(ring_pt(am, (R_FEL_IN + R_TYRE_IN) / 2, 0), (0, -math.sin(am), math.cos(am)),
                          (0, math.cos(am), math.sin(am)))
            piece(f"hi_felloe{side}_{s}", bm, F, coll, wheel_wood, highs)
        for k in range(SPOKES):
            a = phase + TAU * (k + 0.5) / SPOKES
            rad, tan = Vector((0, math.cos(a), math.sin(a))), Vector((0, -math.sin(a), math.cos(a)))
            bm = tapered_bar(rad * 0.07, rad * (R_FEL_IN + 0.015), Vector((1, 0, 0)), (0.046, 0.036), (0.032, 0.03))
            bevel_sharp(bm, 0.007, 2)
            bm.transform(W)
            piece(f"hi_spoke{side}_{k}", bm, W @ frame(rad * 0.22, rad, tan), coll, wheel_wood, highs)
        hub = [(0.0, -0.10), (0.056, -0.10), (0.063, -0.093), (0.071, -0.06), (0.087, -0.02), (0.092, 0.0),
               (0.088, 0.03), (0.075, 0.065), (0.064, 0.09), (0.057, 0.098), (0.0, 0.098)]
        bm = lathe(hub, 28)
        bm.transform(Matrix.Rotation(math.radians(90), 4, "Y"))
        bm.transform(W)
        piece(f"hi_hub{side}", bm, W @ frame((0, 0, 0), (1, 0, 0), (0, 1, 0)), coll, wheel_wood, highs)
        # tyre, its nails, hub bands, the axle cap and linchpin
        tyre = solid(lambda u, v: ring_pt(TAU * u, R_TYRE, (v - 0.5) * W_TYRE),
                     lambda u, v: ring_pt(TAU * u, R_TYRE_IN, (v - 0.5) * W_TYRE), 96, 1, closed_u=True)
        bevel_sharp(tyre, 0.0025, 1, 30)
        iron_wheel.add(tyre, W)
        for k in range(15):
            a = phase + TAU * k / 15
            nail(iron_wheel, W @ ring_pt(a, R_TYRE, 0), (W.to_3x3() @ ring_pt(a, 1.0, 0)), 0.0075)
        for (x0, x1, r) in ((-0.094, -0.078, 0.065), (0.062, 0.078, 0.069)):
            band = lathe([(r - 0.003, x0), (r + 0.005, x0), (r + 0.005, x1), (r - 0.003, x1)], 28)
            band.transform(Matrix.Rotation(math.radians(90), 4, "Y"))
            iron_wheel.add(band, W)
        cap = lathe([(0.0, 0.094), (0.038, 0.094), (0.04, 0.128), (0.032, 0.138), (0.0, 0.138)], 20)
        cap.transform(Matrix.Rotation(math.radians(90), 4, "Y"))
        iron_wheel.add(cap, W)
        iron_wheel.add(bm_box(0.012, 0.014, 0.1, 0.002, 1), W @ M((0.115, 0, 0.0)))
        iron_wheel.add(bm_torus(0.012, 0.003, 12, 5), W @ M((0.115, 0, 0.056), (math.pi / 2, 0, 0)))

    # ---- load: barrels
    for i, (bx, by) in enumerate(BARRELS):
        B = Matrix.Translation((bx, by, FLOOR_Z))
        staves = 18
        g = 0.0035 / BARREL_RB
        for k in range(staves):
            a0, a1 = TAU * k / staves + g / 2, TAU * (k + 1) / staves - g / 2

            def outer(u, v, a0=a0, a1=a1):
                a, z = a0 + (a1 - a0) * u, BARREL_H * v
                return Vector((barrel_r(z) * math.cos(a), barrel_r(z) * math.sin(a), z))

            def inner(u, v, a0=a0, a1=a1):
                a, z = a0 + (a1 - a0) * u, BARREL_H * v
                return Vector(((barrel_r(z) - 0.02) * math.cos(a), (barrel_r(z) - 0.02) * math.sin(a), z))
            bm = bevel_sharp(solid(outer, inner, 3, 14), 0.002, 1, 30)
            bm.transform(B)
            am = (a0 + a1) / 2
            piece(f"hi_stave{i}_{k}", bm, B @ frame((math.cos(am) * 0.2, math.sin(am) * 0.2, BARREL_H / 2), (0, 0, 1),
                                                    (-math.sin(am), math.cos(am), 0)), coll, barrel_wood, highs)
        for (z0, z1) in ((0.025, 0.06), (0.13, 0.165), (BARREL_H - 0.165, BARREL_H - 0.13), (BARREL_H - 0.06, BARREL_H - 0.025)):
            hoop = solid(lambda u, v, z0=z0, z1=z1: Vector(((barrel_r(z0 + (z1 - z0) * v) + 0.005) * math.cos(TAU * u),
                                                             (barrel_r(z0 + (z1 - z0) * v) + 0.005) * math.sin(TAU * u),
                                                             z0 + (z1 - z0) * v)),
                         lambda u, v, z0=z0, z1=z1: Vector(((barrel_r(z0 + (z1 - z0) * v) - 0.002) * math.cos(TAU * u),
                                                             (barrel_r(z0 + (z1 - z0) * v) - 0.002) * math.sin(TAU * u),
                                                             z0 + (z1 - z0) * v)), 48, 2, closed_u=True)
            iron_hoop.add(bevel_sharp(hoop, 0.0015, 1, 30), B)
        # the head, recessed below the chime: four planks
        zh = BARREL_H - 0.035
        rh = barrel_r(zh) - 0.016
        for k in range(4):
            x0, x1 = -rh + 2 * rh * k / 4 + 0.002, -rh + 2 * rh * (k + 1) / 4 - 0.002
            poly = []
            for j in range(9):
                x = x0 + (x1 - x0) * j / 8
                poly.append((x, -math.sqrt(max(rh * rh - x * x, 0.0))))
            for j in range(9):
                x = x1 - (x1 - x0) * j / 8
                poly.append((x, math.sqrt(max(rh * rh - x * x, 0.0))))
            hb = bmesh.new()
            bot = [hb.verts.new((x, y, zh - 0.02)) for x, y in poly]
            top = [hb.verts.new((x, y, zh)) for x, y in poly]
            hb.faces.new(bot[::-1])
            hb.faces.new(top)
            for j in range(len(poly)):
                m = (j + 1) % len(poly)
                hb.faces.new((bot[j], bot[m], top[m], top[j]))
            bmesh.ops.remove_doubles(hb, verts=list(hb.verts), dist=1e-5)
            bmesh.ops.recalc_face_normals(hb, faces=list(hb.faces))
            hb.transform(B)
            piece(f"hi_head{i}_{k}", hb, B @ frame(((x0 + x1) / 2, 0, zh), (0, 1, 0), (1, 0, 0)), coll, barrel_wood, highs)

    # ---- load: sacks and ropes
    burlap = mats["burlap"]
    load = []
    for i, s in enumerate(SACKS):
        seed = 3.7 * i + 1.1
        us = [-1 + 2 * (k + 1) / 48 for k in range(47)]
        bm = sack_bm(s, us, 36, 0.0, 0.016, 0.004, 0.006, seed)
        load.append(local_piece(f"hi_sack{i}", bm, sack_matrix(s), coll, burlap, highs))
        # the tie round the neck and the gathered tuft above it
        un = 0.9
        kr = sack_profile(un, s["up"]) * min(s["ry"], s["rt"]) * 0.9
        tie = bm_torus(max(kr, 0.012), 0.0065, 18, 6)
        tie.transform(Matrix.Translation((un * s["L"] / 2, 0, 0)) @ Matrix.Rotation(math.pi / 2, 4, "Y"))
        load.append(local_piece(f"hi_tie{i}", tie, sack_matrix(s), coll, mats["rope"], highs))
        tuft = lathe([(0.0, 0.0), (0.02, 0.0), (0.03, 0.02), (0.05, 0.045), (0.058, 0.055), (0.03, 0.05), (0.0, 0.045)], 14)
        for v in tuft.verts:
            v.co += v.co.normalized() * 0.008 * noise.noise(v.co * 60 + Vector((seed, 0, 0))) if v.co.length > 1e-6 else Vector()
        tuft.transform(Matrix.Translation((s["L"] / 2 * 0.95, 0, 0)) @ Matrix.Rotation(math.radians(90), 4, "Y"))
        load.append(local_piece(f"hi_tuft{i}", tuft, sack_matrix(s), coll, burlap, highs))
    for j, x in enumerate(ROPE_X):
        bm = rope_bm(rope_path(x))
        load.append(piece(f"hi_rope{j}", bm, frame((x, -0.5, 1.2), (0, 1, 0), (1, 0, 0)), coll, mats["rope"], highs))
    load += [o for o in highs if o.name.startswith(("hi_stave", "hi_head"))]

    highs += [iron_body.object("hi_iron", coll, mats["iron"]), iron_wheel.object("hi_iron_wheel", coll, mats["iron_wheel"]),
              iron_hoop.object("hi_hoops", coll, mats["iron_hoop"])]
    load.append(highs[-1])
    return highs, load


# ---------------------------------------------------------------- low model
def low_wheel():
    """One wheel in its own frame (axle along X, outside +X)."""
    acc = Acc()
    ring = solid(lambda u, v: ring_pt(TAU * u, R_TYRE, (v - 0.5) * W_TYRE),
                 lambda u, v: ring_pt(TAU * u, R_FEL_IN, (v - 0.5) * W_TYRE), 16, 1, closed_u=True)
    acc.add(ring)
    hub = lathe([(0.0, -0.10), (0.064, -0.10), (0.092, 0.0), (0.064, 0.094), (0.04, 0.10), (0.037, 0.138), (0.0, 0.138)], 8)
    hub.transform(Matrix.Rotation(math.radians(90), 4, "Y"))
    acc.add(hub)
    return acc


def low_spokes(acc, phase):
    for k in range(SPOKES):
        a = phase + TAU * (k + 0.5) / SPOKES
        rad = Vector((0, math.cos(a), math.sin(a)))
        acc.add(tapered_bar(rad * 0.07, rad * (R_FEL_IN + 0.012), Vector((1, 0, 0)), (0.046, 0.036), (0.032, 0.03),
                            ends=False))


def build_low(coll, mat, load_highs):
    body, far = Acc(), Acc()
    body.add(tray_bm())
    for sx in (-1, 1):
        for y in STAKE_Y:
            body.add(bm_box(0.04, 0.06, 1.19 - 0.66, drop=((-sx, 0, 0),)), M((sx * (BX + 0.02), y, (1.19 + 0.66) / 2)))
        ys = [BY, -BY, -1.5, -1.85, -2.15, SHAFT_TIP]
        pts = shaft_points(ys)
        for p in pts:
            p.x = sx * SHAFT_X
        body.add(sweep(pts, [shaft_wh(p.y) for p in pts]))
        body.add(bm_box(0.12, 0.16, 0.115, drop=((0, 0, 1), (0, 0, -1))), M((sx * SHAFT_X, 0, 0.5625)))
        # far: the shafts in front of the bed
        fys = [-BY + 0.25, -1.85, SHAFT_TIP]
        fpts = shaft_points(fys)
        for p in fpts:
            p.x = sx * SHAFT_X
        far.add(sweep(fpts, [shaft_wh(p.y) for p in fpts]))
    yc = -1.32
    body.add(bm_box(0.82, 0.06, 0.06, drop=((1, 0, 0), (-1, 0, 0))), M((0, yc, shaft_z(yc) + shaft_wh(yc)[1] / 2 + 0.03)))
    body.add(bm_box(2 * 0.66, 0.10, 0.11, drop=((1, 0, 0), (-1, 0, 0))), M((0, 0, AXZ)))
    # load: barrels and sacks
    for (bx, by) in BARRELS:
        zh = BARREL_H - 0.035
        prof = [(barrel_r(z) + 0.004, z) for z in (0.0, 0.15, 0.30, 0.45, BARREL_H)]
        prof += [(barrel_r(zh) - 0.02, BARREL_H), (barrel_r(zh) - 0.02, zh), (0.0, zh)]
        body.add(lathe(prof, 10), M((bx, by, FLOOR_Z)))
        far.add(lathe([(BARREL_RB, 0.0), (BARREL_RB, BARREL_H - 0.01), (0.0, BARREL_H - 0.02)], 6), M((bx, by, FLOOR_Z)))
    for i, s in enumerate(SACKS):
        seed = 3.7 * i + 1.1
        body.add(sack_bm(s, LOW_SACK_U, 6, math.radians(30), 0.016, 0.0, 0.0, seed), sack_matrix(s))
    # far: the tray, the wheels as rims, the load as one sheet laid over the sacks
    far.add(tray_bm())
    for side in (1, -1):
        fr = solid(lambda u, v: ring_pt(TAU * u, R_TYRE, (v - 0.5) * W_TYRE),
                   lambda u, v: ring_pt(TAU * u, R_FEL_IN, (v - 0.5) * W_TYRE), 8, 1, closed_u=True)
        fr.normal_update()
        bmesh.ops.delete(fr, geom=[f for f in fr.faces if f.normal.dot(
            Vector((0, f.calc_center_median().y, f.calc_center_median().z)).normalized()) < -0.7], context="FACES")
        far.add(fr, wheel_matrix(side))
    far.add(load_sheet(load_highs))

    parts = []
    for acc, tag in ((body, 0), (far, 3)):
        parts.append((acc.object(f"_low{tag}", coll, smooth=True), tag))
    for side, tag in ((1, 1), (-1, 2)):
        acc = low_wheel()
        low_spokes(acc, 0.13 if side > 0 else 0.41)
        ob = acc.object(f"_low{tag}", coll, smooth=True)
        ob.data.transform(wheel_matrix(side))
        parts.append((ob, tag))
    for ob, tag in parts:
        a = ob.data.attributes.new("part", "INT", "FACE")
        a.data.foreach_set("value", [tag] * len(ob.data.polygons))
        ob.data.set_sharp_from_angle(angle=math.radians(40))
    obs = [o for o, _ in parts]
    with bpy.context.temp_override(active_object=obs[0], object=obs[0], selected_objects=obs, selected_editable_objects=obs):
        bpy.ops.object.join()
    low = obs[0]
    low.name = low.data.name = f"{NAME}_low"
    low.data.materials.clear()
    low.data.materials.append(mat)
    unwrap(low)
    return low


def load_sheet(load_highs):
    """Distant mesh of the sacks: a 5 x 6 grid whose heights are read off the high load by rays from above."""
    xs = [-0.6 + 0.24 * i for i in range(6)]
    ys = [-1.07 + 0.273 * j for j in range(7)]          # to the barrels
    bm = bmesh.new()
    grid = []
    for x in xs:
        col = []
        for y in ys:
            best = FLOOR_Z + 0.02
            for ob in load_highs:
                mi = ob.matrix_world.inverted()
                o = mi @ Vector((x, y, 3.0))
                d = (mi.to_3x3() @ Vector((0, 0, -1))).normalized()
                hit, loc, _, _ = ob.ray_cast(o, d)
                if hit:
                    best = max(best, (ob.matrix_world @ loc).z)
            col.append(bm.verts.new((x, y, best + 0.006)))
        grid.append(col)
    for i in range(len(xs) - 1):
        for j in range(len(ys) - 1):
            bm.faces.new((grid[i][j], grid[i + 1][j], grid[i + 1][j + 1], grid[i][j + 1]))
    return bm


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
    # the distant mesh gets a third of the texel density (a ninth of the area): it is only seen small
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    uv = bm.loops.layers.uv.active
    part = bm.faces.layers.int.get("part")
    for f in bm.faces:
        if f[part] == 3:
            for loop in f.loops:
                loop[uv].uv *= 0.34
    bm.to_mesh(ob.data)
    bm.free()
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.pack_islands(rotate=True, margin=0.006)
        bpy.ops.object.mode_set(mode="OBJECT")


def make_cage(low, coll, near=0.028, far=0.07):
    me = low.data.copy()
    me.name = f"{NAME}_cage"
    bm = bmesh.new()
    bm.from_mesh(me)
    part = bm.faces.layers.int.get("part")
    amount = {}
    for f in bm.faces:
        d = far if f[part] == 3 else near
        for v in f.verts:
            amount[v.index] = max(amount.get(v.index, 0.0), d)
    bm.normal_update()
    for v in bm.verts:
        v.co += v.normal * amount.get(v.index, near)
    bm.to_mesh(me)
    bm.free()
    cage = bpy.data.objects.new(me.name, me)
    coll.objects.link(cage)
    for attr in ("visible_camera", "visible_diffuse", "visible_glossy", "visible_transmission", "visible_volume_scatter",
                 "visible_shadow"):
        setattr(cage, attr, False)
    return cage


def split_low(low, coll):
    out = {}
    names = {0: f"{NAME}_Body", 1: f"{NAME}_WheelL", 2: f"{NAME}_WheelR", 3: f"{NAME}_Far"}
    for tag, name in names.items():
        me = low.data.copy()
        me.name = name
        bm = bmesh.new()
        bm.from_mesh(me)
        layer = bm.faces.layers.int.get("part")
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[layer] != tag], context="FACES")
        bm.to_mesh(me)
        bm.free()
        me.attributes.remove(me.attributes["part"])
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        if tag in (1, 2):
            c = Vector(((1 if tag == 1 else -1) * WX, 0.0, AXZ))
            me.transform(Matrix.Translation(-c))
            ob.location = c
        out[tag] = ob
    return out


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


def main():
    wipe()
    layout_sacks()
    high_c, game_c = collection("High"), collection("Game")
    cart_tints = [(0.0, (0.08, 0.054, 0.034)), (0.35, (0.104, 0.07, 0.043)), (0.7, (0.128, 0.088, 0.055)),
                  (1.0, (0.112, 0.09, 0.068))]
    mats = {
        "wood": wood_material("M_CartWood", cart_tints, grey=0.3, dust="body", dust_amount=0.55),
        "wheel_wood": wood_material("M_WheelWood", cart_tints, grey=0.3, dust="wheel", dust_amount=0.85, grease=True),
        "barrel_wood": wood_material("M_BarrelOak", [(0.0, (0.07, 0.04, 0.02)), (0.35, (0.1, 0.058, 0.029)),
                                                     (0.7, (0.128, 0.078, 0.04)), (1.0, (0.11, 0.08, 0.055))],
                                     grey=0.12, dust="body", dust_amount=0.35),
        "iron": metal_material("M_Iron", (0.042, 0.041, 0.043), (0.36, 0.35, 0.34), (0.12, 0.048, 0.018), 0.5,
                               dust="body", dust_amount=0.4),
        "iron_wheel": metal_material("M_IronTyre", (0.045, 0.044, 0.045), (0.42, 0.41, 0.4), (0.12, 0.05, 0.02), 0.45,
                                     dust="wheel", dust_amount=0.45),
        "iron_hoop": metal_material("M_Hoop", (0.038, 0.037, 0.038), (0.3, 0.29, 0.28), (0.11, 0.045, 0.017), 0.55),
        "burlap": burlap_material(),
        "rope": rope_material(),
    }
    highs, load = build_high(high_c, mats)
    bpy.context.view_layer.update()
    low_mat = bpy.data.materials.new("S_Wood")
    low = build_low(game_c, low_mat, load)
    cage = make_cage(low, game_c)
    bpy.context.view_layer.update()
    print("PRE-BAKE near+far tris", tris_of(low.data), "high objects", len(highs),
          "high tris", sum(tris_of(h.data) for h in highs))
    if "--no-bake" not in argv:
        import bake_maps
        # the game mesh must not shade the high one: its far load sheet over the sacks blacked out the AO (and the
        # materials' cavity AO) of the whole bed
        for attr in ("visible_camera", "visible_diffuse", "visible_glossy", "visible_transmission",
                     "visible_volume_scatter", "visible_shadow"):
            setattr(low, attr, False)
        res = bake_maps.run(low=low.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness",
                                                                             "metallic"],
                            res=RES, samples=SAMPLES, margin_px=16, extrusion=0.1, cage=cage.name, out=TEX, name=NAME,
                            pack_orm=True)
        print("BAKE", res["ok"], res.get("device"))
        preview_material(low_mat)
    bpy.data.objects.remove(cage, do_unlink=True)

    parts = split_low(low, game_c)
    bpy.data.objects.remove(low, do_unlink=True)
    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.4
    game_c.objects.link(root)
    for ob in parts.values():
        ob.parent = root
    parts[3].hide_render = True
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    print("STATS body", tris_of(parts[0].data), "wheels", tris_of(parts[1].data), tris_of(parts[2].data),
          "near", sum(tris_of(parts[k].data) for k in (0, 1, 2)), "far", tris_of(parts[3].data))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv and "--no-bake" not in argv:
        import export_asset
        out_dir = os.path.join(PROJECT, "Assets", "Models", "Props")
        r = export_asset.run(preset="unity", objects=[NAME], out=os.path.join(out_dir, f"{NAME}.fbx"),
                             set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", r["ok"], r["warnings"])
        for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
            shutil.copyfile(os.path.join(TEX, f"T_{NAME}_{src}.png"), os.path.join(out_dir, f"{NAME}_{dst}.png"))


main()
