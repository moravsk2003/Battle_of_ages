"""Shared helpers for the zone buildings' Blender scripts (Field.py, Sawmill.py, ...): node snippets, a field stone,
mesh assembly. Copied from WorkerHouse.py (which runs its build on import, so it is not imported here)."""
import math
import os

import bmesh
import bpy
from mathutils import Matrix, Vector, noise

import BroadleafTree as bt  # noqa: E402  (the caller puts Art/Blender/Plants on sys.path)


def collection(name):
    c = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(c)
    return c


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


def attr(nt, name):
    n = nt.nodes.new("ShaderNodeAttribute")
    n.attribute_name = name
    return n.outputs["Fac"]


def box_bm(sx, sy, sz, bevel=0.0, segs=1):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector((v.co.x * sx, v.co.y * sy, v.co.z * sz))
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=segs, profile=0.5, affect="EDGES", clamp_overlap=True)
    return bm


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


def stone_material(name="M_Stone"):
    """Field stones: a tint per stone (random per island), grit, lichen on top faces, mud low down."""
    m, nt, bsdf = new_mat(name)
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


class Geo:
    """Mesh assembly in plain lists (fast for many thousands of pieces): faces with a material index and optional
    per-corner UVs, per-vertex float attributes."""

    def __init__(self):
        self.v, self.f, self.mat, self.uv = [], [], [], []
        self.vattr = {}

    def vert(self, co, **attrs):
        self.v.append(tuple(co))
        for k, val in attrs.items():
            self.vattr.setdefault(k, []).append(val)
        return len(self.v) - 1

    def face(self, idx, mat=0, uv=None):
        self.f.append(tuple(idx))
        self.mat.append(mat)
        self.uv.append(uv)

    def add_bm(self, bm, matrix=None, mat=0):
        if matrix is not None:
            bm.transform(matrix)
        base = len(self.v)
        bm.verts.index_update()
        for v in bm.verts:
            self.vert(v.co)
        for f in bm.faces:
            self.face([base + v.index for v in f.verts], mat)
        bm.free()

    def obj(self, name, coll, mats, smooth=True):
        me = bpy.data.meshes.new(name)
        me.from_pydata(self.v, [], self.f)
        for m in mats:
            me.materials.append(m)
        me.polygons.foreach_set("material_index", self.mat)
        if any(u is not None for u in self.uv):
            lay = me.uv_layers.new(name="UVMap")
            flat = []
            for f, u in zip(self.f, self.uv):
                flat += [c for p in (u or [(0.0, 0.0)] * len(f)) for c in p]
            lay.data.foreach_set("uv", flat)
        for k, vals in self.vattr.items():
            if len(vals) == len(self.v):
                a = me.attributes.new(k, "FLOAT", "POINT")
                a.data.foreach_set("value", vals)
        if smooth:
            me.shade_smooth()
        me.update()
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        return ob


def preview(mat, tex_dir, name):
    """Swap a game material's nodes for the baked maps (so the .blend and review sheets show the result)."""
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
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    nt.links.new(sp.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sp.outputs["Blue"], bsdf.inputs["Metallic"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])


def tris(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def export(root, category, project):
    import export_asset
    r = export_asset.run(preset="unity", objects=[root], out=os.path.join(project, "Assets", "Models", category, f"{root}.fbx"),
                         set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
    print("EXPORT", r["ok"], r["warnings"])


__all__ = ["math", "Matrix"]
