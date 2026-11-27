"""Shared helpers for the raider camp models (RaiderCampTent.py, later the barricade and the standard).

Not run on its own: the model scripts import it. Geometry (tubes along paths, twisted rope, sheets with a chosen
outward side), Cycles node helpers (from Plants/BroadleafTree.py), the camp's procedural materials (pole wood, pegs,
hemp rope, wool, leather, fur), the unwrap with per-group texel weights, the game-look preview, and the FBX export
with the texture copies next to it (docs/MODELS.md §4.2). Blender axes: front = -Y, up = +Z, 1 unit = 1 m.
"""
import math
import os
import shutil
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
for sub in ("blender-texture-baking", "blender-export-pipelines"):
    p = os.path.join(SKILLS, sub, "scripts")
    if p not in sys.path:
        sys.path.insert(0, p)
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers: mnode, ramp, mix, ramp_value, wipe)

TEX = os.path.join(HERE, "textures")
mnode, ramp, mix, ramp_value, wipe = bt.mnode, bt.ramp, bt.mix, bt.ramp_value, bt.wipe


def collection(name):
    c = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(c)
    return c


def tris_of(me):
    return sum(len(p.vertices) - 2 for p in me.polygons)


# ---------------------------------------------------------------- geometry
def frames(pts):
    """Tangents and parallel-transported normals along a polyline."""
    n = len(pts)
    tans = []
    for i in range(n):
        a, b = pts[max(i - 1, 0)], pts[min(i + 1, n - 1)]
        tans.append((b - a).normalized())
    t0 = tans[0]
    ref = Vector((0, 0, 1)) if abs(t0.z) < 0.9 else Vector((1, 0, 0))
    nrm = [t0.cross(ref).normalized()]
    for i in range(1, n):
        q = tans[i - 1].rotation_difference(tans[i])
        nrm.append((q @ nrm[-1]).normalized())
    return tans, nrm


def tube(bm, pts, radius, sides, caps=True, rfun=None, phase=0.0):
    """A closed tube along pts (Vectors). radius: float or per-point list; rfun(i, k) -> radius multiplier.
    Returns the new faces (normals outward)."""
    tans, nrms = frames(pts)
    rings = []
    for i, (p, t, nv) in enumerate(zip(pts, tans, nrms)):
        bv = t.cross(nv)
        r = radius[i] if isinstance(radius, (list, tuple)) else radius
        ring = []
        for k in range(sides):
            a = phase + 2 * math.pi * k / sides
            rr = r * (rfun(i, k) if rfun else 1.0)
            ring.append(bm.verts.new(p + (nv * math.cos(a) + bv * math.sin(a)) * rr))
        rings.append(ring)
    faces = []
    for i in range(len(rings) - 1):
        a, b = rings[i], rings[i + 1]
        for k in range(sides):
            faces.append(bm.faces.new((a[k], a[(k + 1) % sides], b[(k + 1) % sides], b[k])))
    if caps:
        faces.append(bm.faces.new(rings[0][::-1]))
        faces.append(bm.faces.new(rings[-1]))
    bmesh.ops.recalc_face_normals(bm, faces=faces)
    return faces


def polyline(a, b, n, sag=0.0, wobble=0.0, seed=0.0):
    """n+1 points from a to b, hanging by sag (m at the middle), with a little noise."""
    a, b = Vector(a), Vector(b)
    pts = []
    for i in range(n + 1):
        t = i / n
        p = a.lerp(b, t) - Vector((0, 0, 1)) * sag * 4 * t * (1 - t)
        if wobble:
            p += noise.noise_vector(Vector((t * 3.0, seed, 0.5))) * wobble * math.sin(math.pi * t)
        pts.append(p)
    return pts


def resample(pts, step):
    """The polyline resampled every `step` metres (dense paths for the twisted rope)."""
    out = [pts[0].copy()]
    seg = 0
    pos = pts[0].copy()
    left = step
    while seg < len(pts) - 1:
        d = pts[seg + 1] - pos
        L = d.length
        if L >= left:
            pos = pos + d.normalized() * left
            out.append(pos.copy())
            left = step
        else:
            left -= L
            seg += 1
            pos = pts[seg].copy()
    if (out[-1] - pts[-1]).length > step * 0.3:
        out.append(pts[-1].copy())
    else:
        out[-1] = pts[-1].copy()
    return out


def rope_high(bm, pts, r, pitch=None, step=0.004, sides=7):
    """Three-strand twisted rope of radius r along pts (one tube per strand)."""
    pitch = pitch or r * 7.0
    path = resample(pts, step)
    tans, nrms = frames(path)
    dist = [0.0]
    for i in range(1, len(path)):
        dist.append(dist[-1] + (path[i] - path[i - 1]).length)
    faces = []
    for s in range(3):
        strand = []
        for p, t, nv, d in zip(path, tans, nrms, dist):
            a = 2 * math.pi * (s / 3 + d / pitch)
            bv = t.cross(nv)
            strand.append(p + (nv * math.cos(a) + bv * math.sin(a)) * r * 0.5)
        faces += tube(bm, strand, r * 0.56, sides)
    return faces


def lathe(bm, matrix, profile, sides, phase=0.0):
    """Profile [(r, z)] (first and last r may be 0) turned around local Z, then transformed. Faces outward."""
    rings = []
    for r, z in profile:
        if r < 1e-6:
            rings.append([bm.verts.new(matrix @ Vector((0, 0, z)))])
        else:
            rings.append([bm.verts.new(matrix @ Vector((r * math.cos(phase + 2 * math.pi * k / sides),
                                                         r * math.sin(phase + 2 * math.pi * k / sides), z)))
                          for k in range(sides)])
    faces = []
    for a, b in zip(rings, rings[1:]):
        if len(a) == 1 and len(b) == 1:
            continue
        if len(a) == 1:
            faces += [bm.faces.new((a[0], b[(k + 1) % sides], b[k])) for k in range(sides)]
        elif len(b) == 1:
            faces += [bm.faces.new((a[k], a[(k + 1) % sides], b[0])) for k in range(sides)]
        else:
            faces += [bm.faces.new((a[k], a[(k + 1) % sides], b[(k + 1) % sides], b[k])) for k in range(sides)]
    if len(rings[0]) > 1:
        faces.append(bm.faces.new(rings[0][::-1]))
    if len(rings[-1]) > 1:
        faces.append(bm.faces.new(rings[-1]))
    bmesh.ops.recalc_face_normals(bm, faces=faces)
    return faces


def torus(bm, matrix, R, r, seg_major, seg_minor):
    """Ring around local Z (radius R, tube r), transformed. Faces outward."""
    rings = []
    for i in range(seg_major):
        a = 2 * math.pi * i / seg_major
        rings.append([bm.verts.new(matrix @ Vector(((R + r * math.cos(b)) * math.cos(a), (R + r * math.cos(b)) * math.sin(a),
                                                     r * math.sin(b))))
                      for b in (2 * math.pi * j / seg_minor for j in range(seg_minor))])
    faces = []
    for i in range(seg_major):
        a, b = rings[i], rings[(i + 1) % seg_major]
        for j in range(seg_minor):
            faces.append(bm.faces.new((a[j], b[j], b[(j + 1) % seg_minor], a[(j + 1) % seg_minor])))
    bmesh.ops.recalc_face_normals(bm, faces=faces)
    return faces


def flip_to(faces, want):
    """Flip the whole sheet if its summed normal points away from want (a sheet's winding is consistent)."""
    tot = Vector((0, 0, 0))
    for f in faces:
        f.normal_update()
        tot += f.normal * f.calc_area()
    if tot.dot(want) < 0:
        for f in faces:
            f.normal_flip()
    return faces


def orient(faces, want):
    """Flip each face whose normal points away from want(face centre) (sheets: no inside to recalc from)."""
    flip = []
    for f in faces:
        f.normal_update()
        if f.normal.dot(want(f.calc_center_median())) < 0:
            flip.append(f)
    for f in flip:
        f.normal_flip()
    return faces


def grid_faces(bm, verts, tri_rows=False):
    """Faces of a rows x cols vertex grid (list of lists), or of a triangle grid (row k has k+1 vertices)."""
    faces = []
    if tri_rows:
        for k in range(len(verts) - 1):
            a, b = verts[k], verts[k + 1]          # k + 1 and k + 2 vertices
            for t in range(len(a)):
                faces.append(bm.faces.new((a[t], b[t], b[t + 1])))
                if t < len(a) - 1:
                    faces.append(bm.faces.new((a[t], b[t + 1], a[t + 1])))
        return faces
    for i in range(len(verts) - 1):
        for j in range(len(verts[0]) - 1):
            faces.append(bm.faces.new((verts[i][j], verts[i + 1][j], verts[i + 1][j + 1], verts[i][j + 1])))
    return faces


class Acc:
    """Collects bmesh pieces into one object."""

    def __init__(self, bm=None):
        self.bm = bm or bmesh.new()

    def obj(self, name, coll, mat, smooth=True, matrix=None):
        me = bpy.data.meshes.new(name)
        self.bm.to_mesh(me)
        self.bm.free()
        if smooth:
            me.shade_smooth()
        me.materials.append(mat)
        ob = bpy.data.objects.new(name, me)
        if matrix is not None:
            ob.matrix_world = matrix
        coll.objects.link(ob)
        return ob


def axis_matrix(a, b):
    """Matrix putting local Z along a -> b with the origin at a (grain of a pole along its object Z)."""
    a, b = Vector(a), Vector(b)
    q = Vector((0, 0, 1)).rotation_difference((b - a).normalized())
    return Matrix.Translation(a) @ q.to_matrix().to_4x4()


# ---------------------------------------------------------------- node helpers
def new_mat(name):
    m = bpy.data.materials.new(name)
    nt = m.node_tree
    return m, nt, next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")


def noise_tex(nt, vec, scale, detail=4.0, rough=0.55, dims="3D"):
    n = nt.nodes.new("ShaderNodeTexNoise")
    n.noise_dimensions = dims
    if vec is not None:
        nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail
    n.inputs["Roughness"].default_value = rough
    return n.outputs["Fac"]


def mapping(nt, vec, scale, loc=(0, 0, 0)):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Scale"].default_value = scale
    m.inputs["Location"].default_value = loc
    nt.links.new(vec, m.inputs["Vector"])
    return m.outputs["Vector"]


def ao(nt, dist, only_local=False):
    n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    n.samples, n.only_local = 16, only_local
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
    return mnode(nt, "MULTIPLY", mnode(nt, "SUBTRACT", 1.0, dot.outputs["Value"]), gain, clamp=True)


def sep_xyz(nt, vec):
    s = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(vec, s.inputs[0])
    return s.outputs["X"], s.outputs["Y"], s.outputs["Z"]


def geometry(nt):
    g = nt.nodes.new("ShaderNodeNewGeometry")
    return g.outputs["Position"], g.outputs["Normal"]


def world_z(nt):
    return sep_xyz(nt, geometry(nt)[0])[2]


def normal_z(nt):
    return sep_xyz(nt, geometry(nt)[1])[2]


def bump(nt, bsdf, h, strength, dist):
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = strength
    b.inputs["Distance"].default_value = dist
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def obj_random(nt):
    return nt.nodes.new("ShaderNodeObjectInfo").outputs["Random"]


def obj_coords(nt):
    return nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]


def ground_dirt(nt, col, height, mud=(0.06, 0.042, 0.026), amount=0.85, scale=6.0):
    """Mud splashed up from the ground: strongest at z = 0, gone by `height` (ragged with noise)."""
    z = world_z(nt)
    n = noise_tex(nt, geometry(nt)[0], scale, 4.0, 0.6)
    zz = mnode(nt, "ADD", z, mnode(nt, "MULTIPLY", mnode(nt, "SUBTRACT", n, 0.5), height * 0.6))
    m = mnode(nt, "SUBTRACT", 1.0, ramp_value(nt, zz, 0.0, height))
    m = mnode(nt, "MULTIPLY", m, amount, clamp=True)
    return mix(nt, col, mud, m), m


# ---------------------------------------------------------------- materials
def pole_material(name="M_Pole", dark=True):
    """Rough debarked poles, grain along object Z: dark weathered wood, strips of bark left, worn ends, mud below."""
    m, nt, bsdf = new_mat(name)
    p = obj_coords(nt)
    rnd = obj_random(nt)
    fib = noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.03)), 90.0, 6.0, 0.6)
    streak = noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.05)), 18.0, 3.0)
    chk = noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.04)), 11.0, 2.0)
    check = mnode(nt, "SUBTRACT", 1.0, ramp_value(nt, mnode(nt, "ABSOLUTE", mnode(nt, "SUBTRACT", chk, 0.5)), 0.0, 0.02))
    barkn = noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.25)), 7.0, 3.0, 0.6)
    bark = ramp_value(nt, barkn, 0.6, 0.64)
    lo, hi = ((0.052, 0.030, 0.016), (0.085, 0.052, 0.027)) if dark else ((0.13, 0.075, 0.035), (0.19, 0.115, 0.055))
    col = ramp(nt, rnd, [(0.0, lo), (1.0, hi)])
    col = mix(nt, col, ramp(nt, fib, [(0.3, 0.78), (0.7, 1.15)]), 1.0, "MULTIPLY")
    col = mix(nt, col, ramp(nt, streak, [(0.3, 0.85), (0.7, 1.12)]), 1.0, "MULTIPLY")
    grey = mnode(nt, "MULTIPLY", ramp_value(nt, noise_tex(nt, p, 2.5, 3.0), 0.45, 0.7), 0.35)
    col = mix(nt, col, (0.13, 0.115, 0.095), grey)
    barkc = mix(nt, (0.035, 0.028, 0.022), (0.07, 0.058, 0.045), noise_tex(nt, p, 40.0, 4.0))
    col = mix(nt, col, barkc, bark)
    wear = mnode(nt, "MULTIPLY", edge_mask(nt, 0.006, 6.0), ramp_value(nt, noise_tex(nt, p, 30.0), 0.45, 0.6), clamp=True)
    col = mix(nt, col, (0.20, 0.15, 0.10), mnode(nt, "MULTIPLY", wear, 0.5))
    col = mix(nt, col, (0.012, 0.008, 0.006), mnode(nt, "MULTIPLY", check, 0.9))
    cav = mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.03))
    col = mix(nt, col, (0.015, 0.012, 0.009), mnode(nt, "MULTIPLY", cav, 0.9, clamp=True))
    col, mud = ground_dirt(nt, col, 0.35)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(mnode(nt, "ADD", 0.74, mnode(nt, "MULTIPLY", fib, 0.18)), bsdf.inputs["Roughness"])
    h = mnode(nt, "ADD", mnode(nt, "MULTIPLY", fib, 0.5), mnode(nt, "MULTIPLY", streak, 0.3))
    h = mnode(nt, "SUBTRACT", h, mnode(nt, "MULTIPLY", check, 0.9))
    h = mnode(nt, "ADD", h, mnode(nt, "MULTIPLY", bark, mnode(nt, "ADD", 0.6, noise_tex(nt, p, 60.0, 3.0))))
    bump(nt, bsdf, h, 0.7, 0.003)
    return m


def rope_material(name="M_Rope"):
    """Hemp rope: fibres along each strand, grime, a lighter sun-dried top."""
    m, nt, bsdf = new_mat(name)
    p = obj_coords(nt)
    fib = noise_tex(nt, p, 260.0, 4.0, 0.7)
    blot = noise_tex(nt, p, 5.0, 3.0)
    col = ramp(nt, blot, [(0.3, (0.16, 0.115, 0.06)), (0.7, (0.24, 0.18, 0.10))])
    col = mix(nt, col, ramp(nt, fib, [(0.3, 0.7), (0.7, 1.15)]), 1.0, "MULTIPLY")
    cav = mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.006))
    col = mix(nt, col, (0.03, 0.022, 0.014), mnode(nt, "MULTIPLY", cav, 1.4, clamp=True))
    col, _ = ground_dirt(nt, col, 0.25, amount=0.7)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.9
    bump(nt, bsdf, fib, 0.5, 0.0008)
    return m


def flat_material(name, colour, rough=0.85, metal=0.0, bump_scale=0.0):
    m, nt, bsdf = new_mat(name)
    col = colour
    if bump_scale:
        n = noise_tex(nt, obj_coords(nt), bump_scale, 4.0)
        col = mix(nt, colour, ramp(nt, n, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
        bump(nt, bsdf, n, 0.4, 0.001)
    if isinstance(col, tuple):
        bsdf.inputs["Base Color"].default_value = col + (1.0,)
    else:
        nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = metal
    return m


# ---------------------------------------------------------------- unwrap
def unwrap(ob, conformal_pieces, weights, piece_attr="piece"):
    """UVs: faces whose piece id is in conformal_pieces get a conformal unwrap (one island per sheet), the rest a
    smart project; then every piece is scaled to weights.get(piece, 1.0) x the common texel density and all are packed
    (16 px margin at 2048)."""
    bpy.context.view_layer.update()
    for o in list(bpy.context.view_layer.objects):
        if o is not None:
            o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        def select(pred):
            bm = bmesh.from_edit_mesh(ob.data)
            bm.select_mode = {"FACE"}
            layer = bm.faces.layers.int.get(piece_attr)
            for f in bm.faces:
                f.select_set(False)
            for f in bm.faces:
                if pred(f, layer):
                    f.select_set(True)
            bmesh.update_edit_mesh(ob.data)

        select(lambda f, ly: f[ly] in conformal_pieces)
        bpy.ops.uv.unwrap(method="CONFORMAL", margin=0.01)
        select(lambda f, ly: f[ly] not in conformal_pieces)
        bpy.ops.uv.smart_project(angle_limit=math.radians(50), island_margin=0.004, area_weight=0.0,
                                 correct_aspect=True, scale_to_bounds=False)
        bm = bmesh.from_edit_mesh(ob.data)
        layer = bm.faces.layers.int.get(piece_attr)
        uv = bm.loops.layers.uv.active
        groups = {}
        for f in bm.faces:
            groups.setdefault(f[layer], []).append(f)
        for pid, faces in groups.items():
            a3 = sum(f.calc_area() for f in faces)
            auv = 0.0
            cen = Vector((0.0, 0.0))
            cnt = 0
            for f in faces:
                pts = [l[uv].uv for l in f.loops]
                for i in range(1, len(pts) - 1):
                    auv += abs((pts[i] - pts[0]).cross(pts[i + 1] - pts[0])) * 0.5
                for q in pts:
                    cen += q
                    cnt += 1
            if a3 <= 0 or auv <= 0:
                continue
            cen /= cnt
            k = weights.get(pid, 1.0) / math.sqrt(auv / a3)
            for f in faces:
                for l in f.loops:
                    l[uv].uv = cen + (l[uv].uv - cen) * k
        bmesh.update_edit_mesh(ob.data)
        select(lambda f, ly: True)
        bpy.ops.uv.pack_islands(rotate=True, margin=0.008)
        bpy.ops.object.mode_set(mode="OBJECT")


# ---------------------------------------------------------------- preview, export
def preview(mat, name):
    """The game look in Blender: the baked maps on the low mesh."""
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


def export(root, category="Props"):
    """FBX of the root's hierarchy into Assets/Models/<category>/ and the texture set copied next to it."""
    import export_asset
    out_dir = os.path.join(PROJECT, "Assets", "Models", category)
    r = export_asset.run(preset="unity", objects=[root], out=os.path.join(out_dir, f"{root}.fbx"),
                         set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
    print("EXPORT", r["ok"], r["warnings"])
    for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
        shutil.copyfile(os.path.join(TEX, f"T_{root}_{src}.png"), os.path.join(out_dir, f"{root}_{dst}.png"))
    return r
