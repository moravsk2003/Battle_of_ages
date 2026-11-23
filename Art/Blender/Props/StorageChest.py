"""Storage chest for Battle of Ages (docs/MODELS.md): a detailed high model baked onto a light game mesh.

Run headless (Blender 5.3):
  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/StorageChest.py -- [--res 2048] [--samples 64]
Writes Art/Blender/Props/StorageChest.blend, Art/Blender/Props/textures/T_StorageChest_{BC,N,AO,R,M,ORM}.png.

High: separate oak planks (bevels, gaps, per-plank tint, grain rings), iron straps and corner irons with domed rivets,
a brass lock plate with a keyhole and a hasp, ring handles. Low: body + plinth + handles (StorageChest_Body), the lid
(StorageChest_Lid, pivot on the hinge line at the back) and a hand-made distant mesh (StorageChest_Far).
Blender axes: front = -Y, up = +Z, 1 unit = 1 m.
"""
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
sys.path.insert(0, os.path.join(SKILLS, "blender-texture-baking", "scripts"))

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
rng = random.Random(7)

# ---- dimensions (metres) ----
BW, BD = 1.30, 0.80          # body outer width (X) and depth (Y)
Z0, Z1 = 0.06, 0.64          # body walls from the plinth top to the lid
T = 0.03                     # board thickness
LW, LD = 1.34, 0.84          # lid outer width / depth (overhangs the body by 2 cm)
BAND = 0.06                  # lid band height
ZB = Z1 + BAND               # where the arch starts
RISE = 0.24
R = ((LD / 2) ** 2 + RISE ** 2) / (2 * RISE)   # outer radius of the arch
ZC = ZB + RISE - R                             # its centre height
HALF = math.asin((LD / 2) / R)                 # half angle of the arch
STRAP_X = (-0.40, 0.40)
HINGE = Vector((0.0, BD / 2, Z1))              # lid pivot (back top edge of the body)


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


# ---------------------------------------------------------------- geometry helpers
def bm_box(sx, sy, sz, bevel=0.0, segs=2):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector((v.co.x * sx, v.co.y * sy, v.co.z * sz))
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=segs, profile=0.5, affect="EDGES",
                        clamp_overlap=True)
    return bm


def bm_prism(points_uv, depth, bevel=0.0, segs=2):
    """Polygon in the local XZ plane (u = x, v = z) extruded along local Y by depth (centred)."""
    bm = bmesh.new()
    front = [bm.verts.new((u, -depth / 2, v)) for u, v in points_uv]
    back = [bm.verts.new((u, depth / 2, v)) for u, v in points_uv]
    n = len(points_uv)
    bm.faces.new(front[::-1])
    bm.faces.new(back)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((front[i], front[j], back[j], back[i]))
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=segs, profile=0.5, affect="EDGES",
                        clamp_overlap=True)
    return bm


def bm_cylinder(r, length, segs=12, bevel=0.0):
    """Along local X."""
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=segs, radius1=r, radius2=r, depth=length,
                          matrix=Matrix.Rotation(math.radians(90), 4, "Y"))
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=[e for e in bm.edges if not e.is_wire], offset=bevel, segments=1, profile=0.5,
                        affect="EDGES", clamp_overlap=True)
    return bm


def bm_torus(major, minor, seg_major=24, seg_minor=8):
    """In the local XY plane, around Z."""
    bm = bmesh.new()
    rings = []
    for i in range(seg_major):
        a = 2 * math.pi * i / seg_major
        ring = []
        for j in range(seg_minor):
            b = 2 * math.pi * j / seg_minor
            rr = major + minor * math.cos(b)
            ring.append(bm.verts.new((rr * math.cos(a), rr * math.sin(a), minor * math.sin(b))))
        rings.append(ring)
    for i in range(seg_major):
        for j in range(seg_minor):
            a, b = rings[i], rings[(i + 1) % seg_major]
            bm.faces.new((a[j], b[j], b[(j + 1) % seg_minor], a[(j + 1) % seg_minor]))
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def bm_dome(r, flat=0.55, u=10, v=4):
    """Rivet head: a flattened half sphere on the local XY plane, pointing +Z, closed underneath."""
    bm = bmesh.new()
    top = bm.verts.new((0, 0, r * flat))
    rings = []
    for k in range(1, v + 1):
        phi = (math.pi / 2) * k / v
        ring = [bm.verts.new((r * math.sin(phi) * math.cos(2 * math.pi * i / u),
                              r * math.sin(phi) * math.sin(2 * math.pi * i / u),
                              r * flat * math.cos(phi))) for i in range(u)]
        rings.append(ring)
    for i in range(u):
        bm.faces.new((top, rings[0][i], rings[0][(i + 1) % u]))
    for k in range(v - 1):
        for i in range(u):
            a, b = rings[k], rings[k + 1]
            bm.faces.new((a[i], b[i], b[(i + 1) % u], a[(i + 1) % u]))
    bm.faces.new(rings[-1][::-1])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    return bm


def bm_arc_strap(x, width, r_in, r_out, a0, a1, segs=28, bevel=0.0015):
    """Iron strap following the lid arch (angles from vertical, +towards +Y), at lid centre height ZC."""
    bm = bmesh.new()
    rings = []
    for i in range(segs + 1):
        a = a0 + (a1 - a0) * i / segs
        s, c = math.sin(a), math.cos(a)
        ring = [bm.verts.new((x + dx, rr * s, ZC + rr * c)) for dx, rr in
                ((-width / 2, r_in), (width / 2, r_in), (width / 2, r_out), (-width / 2, r_out))]
        rings.append(ring)
    for i in range(segs):
        a, b = rings[i], rings[i + 1]
        for k in range(4):
            bm.faces.new((a[k], a[(k + 1) % 4], b[(k + 1) % 4], b[k]))
    bm.faces.new(rings[0][::-1])
    bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    if bevel > 0:
        long_edges = [e for e in bm.edges if abs(e.verts[0].co.x - e.verts[1].co.x) < 1e-6
                      and (e.verts[0].co - e.verts[1].co).length > 0.012 and not _is_rib(e)]
        bmesh.ops.bevel(bm, geom=long_edges, offset=bevel, segments=1, profile=0.5, affect="EDGES",
                        clamp_overlap=True)
    return bm


def _is_rib(e):
    a, b = e.verts
    return abs(a.co.y - b.co.y) < 1e-6 and abs(a.co.z - b.co.z) < 1e-6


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


def piece_object(name, piece, coll, mat, loc=(0, 0, 0), rot=(0, 0, 0)):
    me = bpy.data.meshes.new(name)
    piece.to_mesh(me)
    piece.free()
    me.shade_smooth()
    ob = bpy.data.objects.new(name, me)
    ob.location = loc
    ob.rotation_euler = rot
    me.materials.append(mat)
    coll.objects.link(ob)
    return ob


def M(loc=(0, 0, 0), rot=(0, 0, 0)):
    from mathutils import Euler
    return Matrix.Translation(Vector(loc)) @ Euler(rot).to_matrix().to_4x4()


# ---------------------------------------------------------------- materials (Cycles procedurals, baked)
def sock(node, ident, out=False):
    for s in (node.outputs if out else node.inputs):
        if s.identifier == ident or s.name == ident:
            if s.enabled:
                return s
    raise KeyError(f"{node.bl_idname}: no socket {ident}")


def mix(nt, a, b, fac, blend="MIX"):
    n = nt.nodes.new("ShaderNodeMix")
    n.data_type, n.blend_type, n.clamp_result = "RGBA", blend, True
    _feed(nt, sock(n, "Factor_Float"), fac)
    _feed(nt, sock(n, "A_Color"), a)
    _feed(nt, sock(n, "B_Color"), b)
    return sock(n, "Result_Color", out=True)


def math_node(nt, op, a, b=None, clamp=False):
    n = nt.nodes.new("ShaderNodeMath")
    n.operation, n.use_clamp = op, clamp
    _feed(nt, n.inputs[0], a)
    if b is not None:
        _feed(nt, n.inputs[1], b)
    return n.outputs[0]


def _feed(nt, socket, value):
    if hasattr(value, "is_output"):
        nt.links.new(value, socket)
    elif isinstance(value, (tuple, list)):
        socket.default_value = tuple(value) + ((1.0,) if len(value) == 3 and len(socket.default_value) == 4 else ())
    else:
        socket.default_value = value


def ramp(nt, fac, stops):
    n = nt.nodes.new("ShaderNodeValToRGB")
    els = n.color_ramp.elements
    els[0].position, els[0].color = stops[0][0], _rgba(stops[0][1])
    els[1].position, els[1].color = stops[-1][0], _rgba(stops[-1][1])
    for pos, col in stops[1:-1]:
        e = els.new(pos)
        e.color = _rgba(col)
    _feed(nt, n.inputs["Fac"], fac)
    return n.outputs["Color"]


def _rgba(c):
    return (c, c, c, 1.0) if isinstance(c, (int, float)) else tuple(c) + (1.0,)


def edge_mask(nt, radius, gain):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    bev = nt.nodes.new("ShaderNodeBevel")
    bev.samples = 8
    bev.inputs["Radius"].default_value = radius
    dot = nt.nodes.new("ShaderNodeVectorMath")
    dot.operation = "DOT_PRODUCT"
    nt.links.new(bev.outputs["Normal"], dot.inputs[0])
    nt.links.new(geo.outputs["Normal"], dot.inputs[1])
    return math_node(nt, "MULTIPLY", math_node(nt, "SUBTRACT", 1.0, dot.outputs["Value"]), gain, clamp=True)


def ao(nt, dist, only_local=False):
    n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    n.samples, n.only_local = 16, only_local
    n.inputs["Distance"].default_value = dist
    return n.outputs["AO"]


def noise(nt, vec, scale, detail=4.0, rough=0.55, dims="3D"):
    n = nt.nodes.new("ShaderNodeTexNoise")
    n.noise_dimensions = dims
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


def voronoi(nt, vec, scale):
    n = nt.nodes.new("ShaderNodeTexVoronoi")
    n.feature = "F1"
    nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    return n.outputs["Distance"], n.outputs["Color"]


def stretched(nt, p, sx):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Scale"].default_value = (sx, 1.0, 1.0)
    nt.links.new(p, m.inputs["Vector"])
    return m.outputs["Vector"]


def wood_material():
    m, nt, bsdf = new_material("M_Oak")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    info = nt.nodes.new("ShaderNodeObjectInfo")
    rnd = info.outputs["Random"]
    # Each plank's rings sit off its long axis (flat-sawn boards), shifted per plank
    off = nt.nodes.new("ShaderNodeCombineXYZ")
    _feed(nt, off.inputs["X"], math_node(nt, "MULTIPLY", rnd, 3.1))
    _feed(nt, off.inputs["Y"], math_node(nt, "ADD", math_node(nt, "MULTIPLY", rnd, 0.24), 0.10))
    _feed(nt, off.inputs["Z"], math_node(nt, "SUBTRACT", math_node(nt, "MULTIPLY", rnd, 0.40), 0.20))
    vec = nt.nodes.new("ShaderNodeVectorMath")
    vec.operation = "ADD"
    nt.links.new(tc.outputs["Object"], vec.inputs[0])
    nt.links.new(off.outputs["Vector"], vec.inputs[1])
    p = vec.outputs["Vector"]
    # growth rings: long lines along the board, thin dark latewood at each ring
    warp = noise(nt, stretched(nt, p, 0.08), 6.0, 2.0, 0.5)
    wp = nt.nodes.new("ShaderNodeVectorMath")
    wp.operation = "ADD"
    nt.links.new(p, wp.inputs[0])
    wv = nt.nodes.new("ShaderNodeCombineXYZ")
    _feed(nt, wv.inputs["Y"], math_node(nt, "MULTIPLY", warp, 0.03))
    _feed(nt, wv.inputs["Z"], math_node(nt, "MULTIPLY", warp, 0.03))
    nt.links.new(wv.outputs["Vector"], wp.inputs[1])
    wave = nt.nodes.new("ShaderNodeTexWave")
    wave.wave_type, wave.rings_direction, wave.wave_profile = "RINGS", "X", "SAW"
    nt.links.new(wp.outputs["Vector"], wave.inputs["Vector"])
    wave.inputs["Scale"].default_value = 16.0
    wave.inputs["Distortion"].default_value = 0.0
    wave.inputs["Detail"].default_value = 0.0
    rings = wave.outputs["Fac"]
    lines = ramp(nt, rings, [(0.0, 1.0), (0.75, 0.95), (0.92, 0.52), (1.0, 0.75)])
    pores = noise(nt, stretched(nt, p, 0.025), 160.0, 3.0, 0.6)
    streak = noise(nt, stretched(nt, p, 0.05), 22.0, 3.0, 0.55)
    blotch = noise(nt, p, 6.0, 3.0, 0.5)
    # a few knots: dark ovals with a ring of compressed grain
    kd, kc = voronoi(nt, stretched(nt, p, 0.22), 5.0)
    ksep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(kc, ksep.inputs["Color"])
    kon = math_node(nt, "GREATER_THAN", ksep.outputs["Red"], 0.78)
    knot = math_node(nt, "MULTIPLY", ramp(nt, kd, [(0.035, 1.0), (0.075, 0.0)]), kon)
    halo = math_node(nt, "MULTIPLY", ramp(nt, kd, [(0.05, 0.0), (0.08, 1.0), (0.14, 0.0)]), kon)

    tint = ramp(nt, rnd, [(0.0, (0.058, 0.031, 0.015)), (0.35, (0.092, 0.050, 0.023)),
                          (0.7, (0.125, 0.071, 0.034)), (1.0, (0.105, 0.075, 0.050))])
    col = mix(nt, tint, lines, 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, pores, [(0.3, 0.86), (0.7, 1.06)]), 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, streak, [(0.3, 0.84), (0.7, 1.10)]), 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, blotch, [(0.3, 0.92), (0.7, 1.05)]), 1.0, "MULTIPLY")
    col = mix(nt, col, (0.025, 0.013, 0.007), math_node(nt, "MULTIPLY", knot, 0.85))
    col = mix(nt, col, (0.05, 0.026, 0.012), math_node(nt, "MULTIPLY", halo, 0.35))
    # weather: sun-greyed on top, damp and darker near the ground, light fresh wood on worn edges, grime in seams
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Normal"], sep.inputs[0])
    psep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Position"], psep.inputs[0])
    up = math_node(nt, "MULTIPLY", math_node(nt, "SUBTRACT", sep.outputs["Z"], 0.35), 1.6, clamp=True)
    col = mix(nt, col, (0.125, 0.112, 0.094), math_node(nt, "MULTIPLY", up, 0.28))
    damp = math_node(nt, "MULTIPLY", ramp(nt, psep.outputs["Z"], [(0.02, 1.0), (0.16, 0.0)]),
                     ramp(nt, blotch, [(0.3, 0.5), (0.7, 1.0)]))
    col = mix(nt, col, mix(nt, col, (0.5, 0.48, 0.45), 1.0, "MULTIPLY"), damp)
    wear = math_node(nt, "MULTIPLY", edge_mask(nt, 0.0035, 9.0),
                     ramp(nt, noise(nt, p, 70.0, 3.0), [(0.42, 0.0), (0.56, 1.0)]), clamp=True)
    col = mix(nt, col, (0.24, 0.15, 0.08), math_node(nt, "MULTIPLY", wear, 0.45))
    cavity = math_node(nt, "SUBTRACT", 1.0, ao(nt, 0.014))
    col = mix(nt, col, (0.02, 0.014, 0.009), math_node(nt, "MULTIPLY", cavity, 1.2, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    rough = math_node(nt, "ADD", math_node(nt, "ADD", 0.60, math_node(nt, "MULTIPLY", pores, 0.16)),
                      math_node(nt, "MULTIPLY", rnd, 0.1))
    rough = math_node(nt, "SUBTRACT", rough, math_node(nt, "MULTIPLY", wear, 0.12))
    rough = math_node(nt, "SUBTRACT", rough, math_node(nt, "MULTIPLY", damp, 0.12), clamp=True)
    nt.links.new(rough, bsdf.inputs["Roughness"])
    bsdf.inputs["Metallic"].default_value = 0.0
    h = math_node(nt, "ADD", math_node(nt, "MULTIPLY", lines, 0.6), math_node(nt, "MULTIPLY", pores, 0.35))
    h = math_node(nt, "SUBTRACT", h, math_node(nt, "MULTIPLY", knot, 0.4))
    bump(nt, bsdf, h, 0.5, 0.001)
    return m


def metal_material(name, base, edge, rust, base_rough, metal_scale=1.0):
    m, nt, bsdf = new_material(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    p = tc.outputs["Object"]
    hammer = noise(nt, p, 55.0 * metal_scale, 2.0, 0.5)
    blot = noise(nt, p, 9.0, 4.0, 0.6)
    edge_w = math_node(nt, "MULTIPLY", edge_mask(nt, 0.004, 6.0),
                       ramp(nt, noise(nt, p, 40.0, 3.0), [(0.35, 0.0), (0.6, 1.0)]), clamp=True)
    cav = math_node(nt, "SUBTRACT", 1.0, ao(nt, 0.02))
    rust_m = math_node(nt, "ADD", math_node(nt, "MULTIPLY", cav, 1.4),
                       math_node(nt, "MULTIPLY", ramp(nt, blot, [(0.55, 0.0), (0.75, 1.0)]), 0.6), clamp=True)
    rust_m = math_node(nt, "MULTIPLY", rust_m, ramp(nt, noise(nt, p, 22.0, 5.0), [(0.3, 0.3), (0.7, 1.0)]), clamp=True)
    col = mix(nt, base, ramp(nt, hammer, [(0.3, 0.85), (0.7, 1.12)]), 1.0, "MULTIPLY")
    col = mix(nt, col, edge, edge_w)
    col = mix(nt, col, rust, rust_m)
    nt.links.new(col, bsdf.inputs["Base Color"])
    r = math_node(nt, "ADD", base_rough, math_node(nt, "MULTIPLY", hammer, 0.12))
    r = math_node(nt, "SUBTRACT", r, math_node(nt, "MULTIPLY", edge_w, 0.25))
    r = math_node(nt, "ADD", r, math_node(nt, "MULTIPLY", rust_m, 0.45), clamp=True)
    nt.links.new(r, bsdf.inputs["Roughness"])
    met = math_node(nt, "SUBTRACT", 1.0, math_node(nt, "MULTIPLY", rust_m, 0.9), clamp=True)
    nt.links.new(met, bsdf.inputs["Metallic"])
    bump(nt, bsdf, math_node(nt, "ADD", hammer, math_node(nt, "MULTIPLY", rust_m, 0.6)), 0.35, 0.0008)
    return m


# ---------------------------------------------------------------- high model
def build_high(coll, oak, iron, brass):
    highs = []
    # plinth: four boards around the foot
    PH, PT = Z0, 0.035
    for sy in (-1, 1):
        highs.append(piece_object(f"hi_plinth_fb{sy}", bm_box(BW + 0.04, PT, PH, 0.005), coll, oak,
                                  (0, sy * (BD / 2 + 0.02 - PT / 2), PH / 2)))
    for sx in (-1, 1):
        highs.append(piece_object(f"hi_plinth_s{sx}", bm_box(BD + 0.04 - 2 * PT, PT, PH, 0.005), coll, oak,
                                  (sx * (BW / 2 + 0.02 - PT / 2), 0, PH / 2), (0, 0, math.radians(90))))
    # walls: four planks per side, small gaps, each a little uneven
    n, gap = 4, 0.004
    ph = (Z1 - Z0 - gap * (n - 1)) / n
    for i in range(n):
        zc = Z0 + ph / 2 + i * (ph + gap)
        for sy in (-1, 1):
            t = T + rng.uniform(-0.002, 0.002)
            highs.append(piece_object(f"hi_wall_fb{sy}_{i}", bm_box(BW, t, ph, 0.004), coll, oak,
                                      (rng.uniform(-0.002, 0.002), sy * (BD / 2 - t / 2), zc),
                                      (math.radians(rng.uniform(-0.25, 0.25)), 0, 0)))
        for sx in (-1, 1):
            t = T + rng.uniform(-0.002, 0.002)
            highs.append(piece_object(f"hi_wall_s{sx}_{i}", bm_box(BD - 2 * T, t, ph, 0.004), coll, oak,
                                      (sx * (BW / 2 - t / 2), 0, zc),
                                      (math.radians(rng.uniform(-0.25, 0.25)), 0, math.radians(90))))
    # lid band (front/back boards) and the end caps
    for sy in (-1, 1):
        highs.append(piece_object(f"lid_band{sy}", bm_box(LW, T, BAND, 0.004), coll, oak,
                                  (0, sy * (LD / 2 - T / 2), Z1 + BAND / 2)))
    ri = R - T
    cap = [(-LD / 2 + T, Z1), (LD / 2 - T, Z1)]
    for k in range(17):
        a = HALF - 2 * HALF * k / 16
        cap.append((ri * math.sin(a), ZC + ri * math.cos(a)))
    cap = [cap[0], cap[1]] + [(min(max(u, -LD / 2 + T), LD / 2 - T), max(v, ZB)) for u, v in cap[2:]]
    for sx in (-1, 1):
        # local X = across the chest (world Y), local Y = thickness (world X)
        highs.append(piece_object(f"lid_cap{sx}", bm_prism(cap, T, 0.004), coll, oak,
                                  (sx * (LW / 2 - T / 2), 0, 0), (0, 0, math.radians(90))))
    # arched lid planks
    planks, pgap = 7, 0.004
    step = 2 * HALF / planks
    for i in range(planks):
        a = -HALF + step * (i + 0.5)
        w = 2 * R * math.sin(step / 2) - pgap
        rm = R - T / 2
        highs.append(piece_object(f"lid_plank{i}", bm_box(LW, w, T + rng.uniform(-0.002, 0.001), 0.004), coll, oak,
                                  (0, rm * math.sin(a), ZC + rm * math.cos(a)), (-a, 0, 0)))

    body_iron, lid_iron, body_brass, lid_brass, rivets_body, rivets_lid = Acc(), Acc(), Acc(), Acc(), Acc(), Acc()
    ST, SW = 0.006, 0.065   # strap thickness / width
    RIV = 0.0085

    def rivet(acc, pos, normal):
        q = Vector(normal).to_track_quat("Z", "Y").to_matrix().to_4x4()
        acc.add(bm_dome(RIV), Matrix.Translation(Vector(pos)) @ q)

    for x in STRAP_X:
        for sy in (-1, 1):
            # vertical strap on the body front/back
            body_iron.add(bm_box(SW, ST, Z1 - Z0 - 0.01, 0.0015, 1), M((x, sy * (BD / 2 + ST / 2), (Z0 + Z1) / 2)))
            for k in range(6):
                rivet(rivets_body, (x, sy * (BD / 2 + ST), Z0 + 0.05 + k * 0.096), (0, sy, 0))
            # on the lid band
            lid_iron.add(bm_box(SW, ST, BAND, 0.0015, 1), M((x, sy * (LD / 2 + ST / 2), Z1 + BAND / 2)))
            rivet(rivets_lid, (x, sy * (LD / 2 + ST), Z1 + BAND / 2), (0, sy, 0))
        # over the arch
        lid_iron.add(bm_arc_strap(x, SW, R, R + ST, -HALF, HALF))
        for k in range(11):
            a = -HALF + 2 * HALF * (k + 0.5) / 11
            rivet(rivets_lid, (x, (R + ST) * math.sin(a), ZC + (R + ST) * math.cos(a)), (0, math.sin(a), math.cos(a)))
    # corner irons (L section) on the body's vertical edges and the lid band's
    CL, CT = 0.055, 0.005
    for sx in (-1, 1):
        for sy in (-1, 1):
            for (z0, z1, w, d, acc, racc) in ((Z0, Z1, BW, BD, body_iron, rivets_body),
                                              (Z1, ZB, LW, LD, lid_iron, rivets_lid)):
                h = z1 - z0 - 0.006
                zc = (z0 + z1) / 2
                acc.add(bm_box(CL, CT, h, 0.0012, 1), M((sx * (w / 2 - CL / 2 + CT), sy * (d / 2 + CT / 2), zc)))
                acc.add(bm_box(CT, CL, h, 0.0012, 1), M((sx * (w / 2 + CT / 2), sy * (d / 2 - CL / 2 + CT), zc)))
                count = 4 if acc is body_iron else 1
                for k in range(count):
                    z = z0 + (k + 0.5) * (z1 - z0) / count
                    rivet(racc, (sx * (w / 2 - CL / 2 + 0.006), sy * (d / 2 + CT), z), (0, sy, 0))
                    rivet(racc, (sx * (w / 2 + CT), sy * (d / 2 - CL / 2 + 0.006), z), (sx, 0, 0))
    # back hinges: knuckles on the hinge line
    for x in STRAP_X:
        body_iron.add(bm_cylinder(0.013, 0.075, 14, 0.001), M((x, BD / 2 + 0.014, Z1)))
    # ring handles on the sides
    for sx in (-1, 1):
        xw = sx * (BW / 2)
        body_iron.add(bm_box(0.005, 0.15, 0.085, 0.0012, 1), M((xw + sx * 0.0025, 0, 0.47)))
        for dy in (-0.05, 0.05):
            rivet(rivets_body, (xw + sx * 0.005, dy, 0.47), (sx, 0, 0))
        body_iron.add(bm_box(0.018, 0.03, 0.022, 0.003, 2), M((xw + sx * 0.012, 0, 0.495)))  # lug
        body_iron.add(bm_torus(0.055, 0.0085, 28, 10),
                      M((xw + sx * 0.026, 0, 0.495 - 0.055), (math.radians(90) + sx * math.radians(-14), 0,
                                                             math.radians(90))))
    # brass lock plate with a keyhole (body), hasp with its knuckle (lid)
    plate = [(-0.07, Z1 - 0.012), (0.07, Z1 - 0.012), (0.07, Z1 - 0.13), (0.0, Z1 - 0.185), (-0.07, Z1 - 0.13)]
    lock = bm_prism(plate, 0.009, 0.002, 2)
    cutter = bm_box(0.012, 0.04, 0.03)
    me_l, me_c = bpy.data.meshes.new("_lock"), bpy.data.meshes.new("_cut")
    lock.to_mesh(me_l); lock.free()
    cyl = bm_cylinder(0.0105, 0.04, 16)
    cyl.transform(M((0, 0, 0.012), (0, 0, math.radians(90))))
    cutter.transform(M((0, 0, -0.008)))
    cut_me = bpy.data.meshes.new("_cut2")
    cyl.to_mesh(cut_me); cyl.free()
    cutter.to_mesh(me_c); cutter.free()
    ob_l = bpy.data.objects.new("_lock", me_l); coll.objects.link(ob_l)
    ob_c = bpy.data.objects.new("_cut", me_c); coll.objects.link(ob_c)
    ob_c2 = bpy.data.objects.new("_cut2", cut_me); coll.objects.link(ob_c2)
    keyhole_z = Z1 - 0.115
    ob_l.location = (0, -BD / 2 - 0.0045, 0)
    ob_c.location = ob_c2.location = (0, -BD / 2 - 0.0045, keyhole_z)
    for c in (ob_c, ob_c2):
        mod = ob_l.modifiers.new("cut", "BOOLEAN")
        mod.operation, mod.solver, mod.object = "DIFFERENCE", "EXACT", c
    bpy.context.view_layer.update()
    dg = bpy.context.evaluated_depsgraph_get()
    lock_me = bpy.data.meshes.new_from_object(ob_l.evaluated_get(dg))
    lock_me.transform(Matrix.Translation(ob_l.location))
    for o in (ob_l, ob_c, ob_c2):
        bpy.data.objects.remove(o, do_unlink=True)
    for mname in ("_lock", "_cut", "_cut2"):
        if mname in bpy.data.meshes:
            bpy.data.meshes.remove(bpy.data.meshes[mname])
    bm_lock = bmesh.new(); bm_lock.from_mesh(lock_me); bpy.data.meshes.remove(lock_me)
    body_brass.add(bm_lock)
    for (dx, dz) in ((-0.05, -0.03), (0.05, -0.03), (-0.05, -0.105), (0.05, -0.105)):
        rivet(rivets_body, (dx, -BD / 2 - 0.009, Z1 + dz), (0, -1, 0))
    hy = -LD / 2 - ST - 0.004
    lid_brass.add(bm_box(0.05, 0.006, 0.15, 0.0015, 1), M((0, hy, Z1 + BAND - 0.075 - 0.005)))
    lid_brass.add(bm_cylinder(0.011, 0.07, 14, 0.001), M((0, hy, ZB - 0.004)))
    lid_brass.add(bm_box(0.034, 0.012, 0.026, 0.003, 2), M((0, hy - 0.006, Z1 - 0.07)))  # hasp's end over the staple
    rivet(rivets_lid, (0, hy - 0.003, Z1 + 0.03), (0, -1, 0))

    highs += [body_iron.object("hi_iron", coll, iron), lid_iron.object("lid_iron", coll, iron),
              body_brass.object("hi_brass", coll, brass), lid_brass.object("lid_brass", coll, brass),
              rivets_body.object("hi_rivets", coll, iron), rivets_lid.object("lid_rivets", coll, iron)]
    return highs


# ---------------------------------------------------------------- low model
def low_body():
    acc = Acc()
    body = bm_box(BW + 0.012, BD + 0.012, Z1 - Z0, 0.008, 2)
    bmesh.ops.delete(body, geom=[f for f in body.faces if f.normal.z < -0.999], context="FACES")
    # the top is under the lid: keep a 5 cm rim so no line of sight slips past the lid's rim into the empty box
    top = next(f for f in body.faces if f.normal.z > 0.999)
    bmesh.ops.inset_individual(body, faces=[top], thickness=0.05)
    bmesh.ops.delete(body, geom=[top], context="FACES")
    acc.add(body, M((0, 0, (Z0 + Z1) / 2)))
    pl = bm_box(BW + 0.04, BD + 0.04, Z0, 0.005, 1)
    bmesh.ops.delete(pl, geom=[f for f in pl.faces if f.normal.z < -0.9], context="FACES")
    top = max(pl.faces, key=lambda f: f.calc_area())  # under the body except a rim: keep the rim only
    bmesh.ops.inset_individual(pl, faces=[top], thickness=0.026)
    bmesh.ops.delete(pl, geom=[top], context="FACES")
    acc.add(pl, M((0, 0, Z0 / 2)))
    for sx in (-1, 1):
        xw = sx * (BW / 2)
        acc.add(bm_box(0.018, 0.03, 0.022, 0.0), M((xw + sx * 0.012, 0, 0.495)))
        acc.add(bm_torus(0.055, 0.0095, 12, 5),
                M((xw + sx * 0.026, 0, 0.495 - 0.055), (math.radians(90) + sx * math.radians(-14), 0, math.radians(90))))
    for x in STRAP_X:
        acc.add(bm_cylinder(0.014, 0.075, 8), M((x, BD / 2 + 0.014, Z1)))
    return acc


def low_lid():
    pts = [(-LD / 2 - 0.006, Z1)]
    segs = 21
    for k in range(segs + 1):
        a = -HALF + 2 * HALF * k / segs
        pts.append(((R + 0.006) * math.sin(a), ZC + (R + 0.006) * math.cos(a)))
    pts[1] = (-LD / 2 - 0.006, ZB)
    pts[-1] = (LD / 2 + 0.006, ZB)
    pts.append((LD / 2 + 0.006, Z1))
    # the profile lies in the YZ plane: build in local XZ (u -> local x) and turn so local x = world Y
    bm = bm_prism(pts, LW + 0.012)
    # the underside: only the rim that overhangs the body (an open bottom showed the sky through the overhang)
    bottom = next(f for f in bm.faces if f.normal.z < -0.9)
    bmesh.ops.inset_individual(bm, faces=[bottom], thickness=0.05)
    bmesh.ops.delete(bm, geom=[bottom], context="FACES")
    acc = Acc()
    acc.add(bm, M((0, 0, 0), (0, 0, math.radians(90))))
    hy = -LD / 2 - 0.006 - 0.004
    acc.add(bm_box(0.054, 0.016, 0.16, 0.002, 1), M((0, hy, Z1 + BAND - 0.08)))
    acc.add(bm_box(0.036, 0.024, 0.028, 0.0), M((0, hy - 0.004, Z1 - 0.07)))
    return acc


def build_low(coll, mat):
    lid = low_lid().object("_lid", coll, smooth=True)
    body = low_body().object("_body", coll, smooth=True)
    for ob in (lid, body):
        ob.data.set_sharp_from_angle(angle=math.radians(40))
    # one object for the unwrap and the bake; the lid's faces are remembered in an attribute
    attr = lid.data.attributes.new("is_lid", "INT", "FACE")
    attr.data.foreach_set("value", [1] * len(lid.data.polygons))
    battr = body.data.attributes.new("is_lid", "INT", "FACE")
    battr.data.foreach_set("value", [0] * len(body.data.polygons))
    with bpy.context.temp_override(active_object=body, object=body, selected_objects=[body, lid],
                                   selected_editable_objects=[body, lid]):
        bpy.ops.object.join()
    low = body
    low.name = low.data.name = "StorageChest_low"
    low.data.materials.clear()
    low.data.materials.append(mat)
    # UVs: smart project, then pack with margin
    bpy.context.view_layer.objects.active = low
    low.select_set(True)
    with bpy.context.temp_override(active_object=low, object=low, selected_objects=[low],
                                   selected_editable_objects=[low]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(50), island_margin=0.006, area_weight=0.0,
                                 correct_aspect=True, scale_to_bounds=False)
        bpy.ops.uv.pack_islands(rotate=True, margin=0.006)
        bpy.ops.object.mode_set(mode="OBJECT")
    return low


def split_low(low, coll):
    """StorageChest_low -> StorageChest_Body + StorageChest_Lid (pivot on the hinge)."""
    out = {}
    for name, keep in (("StorageChest_Body", 0), ("StorageChest_Lid", 1)):
        me = low.data.copy()
        me.name = name
        bm = bmesh.new()
        bm.from_mesh(me)
        layer = bm.faces.layers.int.get("is_lid")
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[layer] != keep], context="FACES")
        bm.to_mesh(me)
        bm.free()
        me.attributes.remove(me.attributes["is_lid"])
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        if keep:
            me.transform(Matrix.Translation(-HINGE))
            ob.location = HINGE
        out[keep] = ob
    return out[0], out[1]


def build_far(low, coll, target=280):
    tris = sum(len(p.vertices) - 2 for p in low.data.polygons)
    far = low.copy()
    far.data = low.data.copy()
    coll.objects.link(far)
    mod = far.modifiers.new("dec", "DECIMATE")
    mod.ratio = min(1.0, target / max(tris, 1))
    mod.use_collapse_triangulate = True
    bpy.context.view_layer.update()
    me = bpy.data.meshes.new_from_object(far.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    old = far.data
    far.modifiers.clear()
    far.data = me
    bpy.data.meshes.remove(old)
    if "is_lid" in me.attributes:
        me.attributes.remove(me.attributes["is_lid"])
    far.name = me.name = "StorageChest_Far"
    return far, tris


def preview_material(mat, tex_dir, name):
    """Game look in Blender: the baked maps on the low mesh."""
    nt = mat.node_tree
    for n in list(nt.nodes):
        if n.type not in ("BSDF_PRINCIPLED", "OUTPUT_MATERIAL"):
            nt.nodes.remove(n)
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")

    def img(suffix, data):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = bpy.data.images.load(os.path.join(tex_dir, f"T_{name}_{suffix}.png"), check_existing=True)
        n.image.colorspace_settings.name = "Non-Color" if data else "sRGB"
        return n

    bc, orm, nrm = img("BC", False), img("ORM", True), img("N", True)
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sep.inputs["Color"])
    nt.links.new(sep.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sep.outputs["Blue"], bsdf.inputs["Metallic"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])


def main():
    wipe()
    high_c, game_c = collection("High"), collection("Game")
    oak = wood_material()
    iron = metal_material("M_Iron", (0.042, 0.041, 0.043), (0.36, 0.35, 0.34), (0.12, 0.048, 0.018), 0.5)
    brass = metal_material("M_Brass", (0.22, 0.135, 0.05), (0.62, 0.45, 0.2), (0.045, 0.06, 0.035), 0.5, 1.3)
    highs = build_high(high_c, oak, iron, brass)
    low_mat = bpy.data.materials.new("S_Wood")
    low = build_low(game_c, low_mat)
    bpy.context.view_layer.update()

    import bake_maps
    tex_dir = os.path.join(HERE, "textures")
    res = bake_maps.run(low=low.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness",
                                                                         "metallic"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.028, out=tex_dir, name="StorageChest",
                        pack_orm=True)
    print("BAKE", res)
    preview_material(low_mat, tex_dir, "StorageChest")

    far, near_tris = build_far(low, game_c)
    body, lid = split_low(low, game_c)
    bpy.data.objects.remove(low, do_unlink=True)
    root = bpy.data.objects.new("StorageChest", None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.3
    game_c.objects.link(root)
    for ob in (body, lid, far):
        ob.parent = root
    far.hide_render = True
    high_c.hide_render = False
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    far_tris = sum(len(p.vertices) - 2 for p in far.data.polygons)
    print(f"STATS near_tris={near_tris} far_tris={far_tris} high_objects={len(highs)} "
          f"high_tris={sum(sum(len(p.vertices) - 2 for p in h.data.polygons) for h in highs)}")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "StorageChest.blend"))


main()
