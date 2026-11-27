"""Steppe boulders for Battle of Ages (docs/MODELS.md §4.4): four variants, high -> low baked into one shared texture set.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/Rocks.py -- [--res 2048] [--samples 64] [--no-export]
Writes textures/T_Boulder_*.png, Rocks.blend, Assets/Models/Props/Boulder<v>.fbx and Boulder_{BaseColor,Normal,ORM}.png.

Each variant grows out of the scene's own code-built boulder (source/FacetedBoulder_<v>.obj, dumped from SampleScene by
source/dump_scene_boulders.py), so it keeps that rock's size, silhouette and frame: origin inside the rock (it is sunk
0.15 m and scaled per boulder in the scene, the ground meets it about 0.1 above the origin), the scene's MeshCollider
(the old mesh) still fits it. The high model: the rounded old shape, fractured by planes into facets, conchoidal chips
on its edges, a little noise; its material lays crustose lichen on the sides, moss where it faces up, earth up from the
ground line, cracks, grain, lighter worn edges and dark hollows (Cycles AO / pointiness). The game meshes (near ~900
tris, far ~150) are decimated from it; all eight share one 2048 atlas (the far ones get a small corner of it, with
their own UVs: no smearing). Blender axes: up = +Z, Unity = (-x, z, -y).
"""
import math
import os
import random
import shutil
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers, skill paths)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
TEX = os.path.join(HERE, "textures")
MODELS = os.path.join(bt.PROJECT, "Assets", "Models", "Props")
VARIANTS = 4
SPACING = 4.0  # variants side by side for the bake (a unit rock is ~2.2 m wide)
NEAR_TRIS, FAR_TRIS = 900, 200
# per variant: moss, lichen, earth, seed, stone tone (four of the same grey read as one rock copied: author, 2026-11-27)
LOOKS = [(0.75, 1.0, 1.0, 11, (1.0, 1.0, 1.0)), (1.0, 0.7, 0.9, 23, (1.1, 1.0, 0.86)),
         (0.35, 1.25, 1.1, 37, (0.9, 0.96, 1.06)), (0.85, 0.9, 1.0, 51, (1.14, 1.11, 1.05))]


# ---------------------------------------------------------------- the high model
def load_old(v):
    """The scene's code-built boulder, in Blender axes (Unity (x, y, z) = Blender (-x, z, -y))."""
    verts, faces = [], []
    with open(os.path.join(HERE, "source", f"FacetedBoulder_{v}.obj")) as f:
        for line in f:
            p = line.split()
            if not p:
                continue
            if p[0] == "v":
                x, y, z = map(float, p[1:4])
                verts.append(Vector((-x, -z, y)))
            elif p[0] == "f":
                faces.append([int(t.split("/")[0]) - 1 for t in p[1:]])
    return verts, faces


def signed_volume(bm):
    return sum(f.verts[0].co.dot(f.verts[1].co.cross(f.verts[2].co)) for f in bm.faces if len(f.verts) == 3) / 6.0


def high_mesh(v):
    rnd = random.Random(100 + v)
    seed = Vector((v * 7.3, v * 3.1, v * 5.7))
    verts, faces = load_old(v)
    bm = bmesh.new()
    bv = [bm.verts.new(p) for p in verts]
    for f in faces:
        bm.faces.new([bv[i] for i in f])
    if signed_volume(bm) < 0:  # (outward winding after the mirror of the axis change)
        bmesh.ops.reverse_faces(bm, faces=list(bm.faces))
    lo0 = Vector((min(p.x for p in verts), min(p.y for p in verts), min(p.z for p in verts)))
    hi0 = Vector((max(p.x for p in verts), max(p.y for p in verts), max(p.z for p in verts)))
    # the old facets softened, not rounded away: they give it its steep sides and volume (rounded, it read as a pancake)
    for _ in range(3):
        bmesh.ops.subdivide_edges(bm, edges=list(bm.edges), cuts=1, use_grid_fill=True)
    for _ in range(2):
        bmesh.ops.smooth_vert(bm, verts=list(bm.verts), factor=0.5, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    co = np.array([vv.co[:] for vv in bm.verts])
    lo, hi = co.min(0), co.max(0)
    c0, c1 = (np.array(lo0) + np.array(hi0)) / 2, (lo + hi) / 2
    co = (co - c1) * ((np.array(hi0) - np.array(lo0)) / (hi - lo)) * 1.06 + c0  # a little over: the cuts take some off
    for vv, p in zip(bm.verts, co):
        vv.co = p
    me = bpy.data.meshes.new(f"BoulderHigh{v}")
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(me.name, me)
    bpy.context.scene.collection.objects.link(ob)
    rm = ob.modifiers.new("remesh", "REMESH")
    rm.mode, rm.voxel_size = "VOXEL", 0.011
    apply_mods(ob)

    co = np.array([vv.co[:] for vv in ob.data.vertices])
    centre = (co.min(0) + co.max(0)) / 2
    size = float((co.max(0) - co.min(0)).max())
    # fracture planes: whole facets sheared off, mostly on the sides and top (the foot is in the ground)
    for _ in range(40):
        z = rnd.uniform(-0.25, 0.92)
        a = rnd.uniform(0, 2 * math.pi)
        n = np.array((math.cos(a) * math.sqrt(1 - z * z), math.sin(a) * math.sqrt(1 - z * z), z))
        d = co @ n
        h = d.max() - rnd.uniform(0.05, 0.2) * size * 0.5
        over = np.maximum(0.0, d - h)
        co -= over[:, None] * n[None, :]
    # soften the fracture edges a little (a boulder has weathered for centuries)
    write_co(ob, co)
    sm = ob.modifiers.new("smooth", "SMOOTH")
    sm.factor, sm.iterations = 0.3, 1
    apply_mods(ob)
    co = np.array([vv.co[:] for vv in ob.data.vertices])
    nrm = np.array([vv.normal[:] for vv in ob.data.vertices])
    # conchoidal chips: shallow scoops out of the edges
    bmp = vertex_pointiness(ob)
    edge_ids = np.where((bmp > np.percentile(bmp, 93)) & (co[:, 2] > 0.05))[0]
    for _ in range(16):
        if len(edge_ids) == 0:
            break
        i = edge_ids[rnd.randrange(len(edge_ids))]
        r = rnd.uniform(0.07, 0.17)
        depth = rnd.uniform(0.15, 0.25) * r  # (shallower than the bake cage reaches: deeper ones baked black)
        dist = np.linalg.norm(co - co[i], axis=1)
        w = np.clip(1 - (dist / r) ** 2, 0, None) ** 1.5
        co -= (nrm * (w * depth)[:, None])
    # (a scoop pushed in across a thin ridge folded the surface into a slit that baked black: smooth them out)
    write_co(ob, co)
    sm = ob.modifiers.new("smooth", "SMOOTH")
    sm.factor, sm.iterations = 0.3, 1
    apply_mods(ob)
    co = np.array([vv.co[:] for vv in ob.data.vertices])
    # back into the old rock's box on every axis (the cuts took up to a quarter off one side): the collider fits it
    lo1, hi1 = co.min(0), co.max(0)
    co = (co - (lo1 + hi1) / 2) * ((np.array(hi0) - np.array(lo0)) / (hi1 - lo1)) + c0
    write_co(ob, co)
    nrm = np.array([vv.normal[:] for vv in ob.data.vertices])
    # weathering: a low, broad unevenness and a finer pitting
    disp = np.empty(len(co))
    for j, p in enumerate(co):
        q = Vector(p) + seed
        disp[j] = 0.018 * noise.fractal(q * 2.2, 0.55, 2.0, 4) + 0.004 * noise.noise(q * 18.0)
    co += nrm * disp[:, None]
    write_co(ob, co)
    ob.data.shade_smooth()
    return ob, centre, size


def write_co(ob, co):
    ob.data.vertices.foreach_set("co", co.astype(np.float32).ravel())
    ob.data.update()


def apply_mods(ob):
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(ob.evaluated_get(dg))
    old = ob.data
    ob.modifiers.clear()
    ob.data = me
    me.name = old.name
    bpy.data.meshes.remove(old)


def vertex_pointiness(ob):
    """Convexity per vertex: how far it stands out of the mean of its neighbours, along its normal."""
    me = ob.data
    n = len(me.vertices)
    co = np.array([v.co[:] for v in me.vertices])
    nrm = np.array([v.normal[:] for v in me.vertices])
    e = np.array([ed.vertices[:] for ed in me.edges])
    acc = np.zeros((n, 3))
    cnt = np.zeros(n)
    np.add.at(acc, e[:, 0], co[e[:, 1]])
    np.add.at(acc, e[:, 1], co[e[:, 0]])
    np.add.at(cnt, e[:, 0], 1)
    np.add.at(cnt, e[:, 1], 1)
    mean = acc / np.maximum(cnt, 1)[:, None]
    return np.einsum("ij,ij->i", co - mean, nrm)


# ---------------------------------------------------------------- the high material (baked)
def tex_noise(nt, vec, scale, detail=3.0, rough=0.55, dims="3D"):
    n = nt.nodes.new("ShaderNodeTexNoise")
    n.noise_dimensions = dims
    nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail
    n.inputs["Roughness"].default_value = rough
    return n


def tex_voronoi(nt, vec, scale, feature="F1", rnd=1.0):
    n = nt.nodes.new("ShaderNodeTexVoronoi")
    n.feature = feature
    nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    n.inputs["Randomness"].default_value = rnd
    return n


def vmath(nt, op, a, b):
    n = nt.nodes.new("ShaderNodeVectorMath")
    n.operation = op
    for i, x in enumerate((a, b)):
        if hasattr(x, "is_output"):
            nt.links.new(x, n.inputs[i])
        else:
            n.inputs[i].default_value = x
    return n.outputs["Vector"]


def inv(nt, x):
    return bt.mnode(nt, "SUBTRACT", 1.0, x)


def mul(nt, a, b):
    return bt.mnode(nt, "MULTIPLY", a, b)


def rock_material(v, moss_amt, lichen_amt, earth_amt, seed, tone=(1.0, 1.0, 1.0)):
    m = bpy.data.materials.new(f"M_RockHigh{v}")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    P = vmath(nt, "ADD", tc.outputs["Object"], (seed * 1.7, seed * 0.9, 0.0))
    z = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tc.outputs["Object"], z.inputs[0])
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    nsep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Normal"], nsep.inputs[0])
    nz = nsep.outputs["Z"]
    ao = nt.nodes.new("ShaderNodeAmbientOcclusion")
    ao.inputs["Distance"].default_value = 0.18
    ao.samples = 16
    ao.only_local = True  # (the game mesh lies over the high one in the bake: it shaded the stone in blotches)
    cavity = inv(nt, bt.ramp_value(nt, ao.outputs["AO"], 0.35, 0.95))  # 1 deep in a hollow
    edge = bt.ramp_value(nt, geo.outputs["Pointiness"], 0.515, 0.585)  # 1 on a worn ridge

    # stone: two greys in broad clouds, granite grain, rain streaks down the sides
    clouds = tex_noise(nt, P, 1.3, 4.0, 0.6).outputs["Fac"]
    col = bt.mix(nt, (0.215, 0.205, 0.19), (0.16, 0.16, 0.155), bt.ramp_value(nt, clouds, 0.38, 0.66))
    col = bt.mix(nt, col, tone, 1.0, "MULTIPLY")
    warm = tex_noise(nt, P, 3.5, 2.0).outputs["Fac"]
    col = bt.mix(nt, col, (0.25, 0.215, 0.17), mul(nt, bt.ramp_value(nt, warm, 0.55, 0.75), 0.3))
    grain = tex_voronoi(nt, P, 160.0)
    gsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(grain.outputs["Color"], gsep.inputs["Color"])
    col = bt.mix(nt, col, bt.ramp(nt, gsep.outputs["Red"], [(0.0, 0.55), (0.5, 1.0), (0.85, 1.0), (1.0, 1.55)]), 1.0, "MULTIPLY")
    smap = nt.nodes.new("ShaderNodeMapping")
    smap.inputs["Scale"].default_value = (7.0, 7.0, 0.6)
    nt.links.new(P, smap.inputs["Vector"])
    streak = tex_noise(nt, smap.outputs["Vector"], 2.5, 3.0).outputs["Fac"]
    side = inv(nt, bt.ramp_value(nt, bt.mnode(nt, "ABSOLUTE", nz), 0.55, 0.9))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.55, 0.55, 0.55), 1.0, "MULTIPLY"), mul(nt, mul(nt, bt.ramp_value(nt, streak, 0.5, 0.7), side), 0.4))
    # cracks: a network of thin dark lines in a few places
    wn = tex_noise(nt, P, 2.0, 2.0)
    wv = vmath(nt, "SUBTRACT", wn.outputs["Color"], (0.5, 0.5, 0.5))
    sc = nt.nodes.new("ShaderNodeVectorMath")
    sc.operation = "SCALE"
    nt.links.new(wv, sc.inputs[0])
    sc.inputs["Scale"].default_value = 0.35
    warp = vmath(nt, "ADD", P, sc.outputs["Vector"])
    cv = tex_voronoi(nt, warp, 2.6, "DISTANCE_TO_EDGE")
    crack = mul(nt, inv(nt, bt.ramp_value(nt, cv.outputs["Distance"], 0.0, 0.014)),
                bt.ramp_value(nt, tex_noise(nt, P, 1.1, 2.0).outputs["Fac"], 0.48, 0.58))
    # worn ridges lighter and warmer, hollows dark with old dirt
    col = bt.mix(nt, col, bt.mix(nt, col, (1.22, 1.18, 1.12), 1.0, "MULTIPLY"), mul(nt, edge, 0.7))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.38, 0.36, 0.34), 1.0, "MULTIPLY"), mul(nt, crack, 0.75))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.55, 0.5, 0.45), 1.0, "MULTIPLY"), mul(nt, cavity, 0.6))

    # crustose lichen: round pale grey-green rosettes and a few orange ones, on the sides and the top
    lv = tex_voronoi(nt, P, 9.0, "F1", 0.9)
    lsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(lv.outputs["Color"], lsep.inputs["Color"])
    rim = tex_noise(nt, P, 38.0, 3.0, 0.6).outputs["Fac"]
    rosette = inv(nt, bt.ramp_value(nt, bt.mnode(nt, "ADD", lv.outputs["Distance"], mul(nt, rim, 0.12)), 0.16, 0.26))
    keep = bt.ramp_value(nt, lsep.outputs["Red"], 1.0 - 0.45 * lichen_amt, 1.03 - 0.45 * lichen_amt)  # which cells grow one
    region = bt.ramp_value(nt, tex_noise(nt, P, 1.6, 3.0).outputs["Fac"], 0.4, 0.55)
    lichen = mul(nt, mul(nt, mul(nt, rosette, keep), region), mul(nt, bt.ramp_value(nt, nz, -0.35, 0.1), inv(nt, mul(nt, cavity, 0.8))))
    lcol = bt.mix(nt, (0.34, 0.36, 0.24), (0.5, 0.32, 0.07), bt.ramp_value(nt, lsep.outputs["Green"], 0.86, 0.9))
    lcol = bt.mix(nt, lcol, bt.mix(nt, lcol, (0.7, 0.7, 0.7), 1.0, "MULTIPLY"), bt.ramp_value(nt, rim, 0.45, 0.65))
    col = bt.mix(nt, col, lcol, mul(nt, lichen, 0.8))

    # moss where it faces up, thicker into the hollows of the top, broken into cushions
    mn = tex_noise(nt, P, 2.4, 5.0, 0.6).outputs["Fac"]
    fuzz = tex_noise(nt, P, 24.0, 6.0, 0.7).outputs["Fac"]
    up = bt.ramp_value(nt, nz, 0.45, 0.8)
    seat = bt.mnode(nt, "ADD", mul(nt, mn, 0.8), mul(nt, cavity, 0.9))  # hollows first, then the cushions
    seat = bt.mnode(nt, "ADD", seat, mul(nt, bt.mnode(nt, "SUBTRACT", fuzz, 0.5), 0.5))
    moss = mul(nt, up, bt.ramp_value(nt, seat, 0.44 - 0.08 * moss_amt, 0.58 - 0.08 * moss_amt))
    moss = mul(nt, moss, bt.ramp_value(nt, z.outputs["Z"], 0.05, 0.25))  # (not on the earth at the foot)
    fluff = tex_noise(nt, P, 55.0, 4.0, 0.7).outputs["Fac"]
    mcol = bt.mix(nt, (0.035, 0.05, 0.016), (0.085, 0.115, 0.035), bt.ramp_value(nt, fluff, 0.35, 0.7))
    mcol = bt.mix(nt, mcol, (0.20, 0.20, 0.06), mul(nt, bt.ramp_value(nt, tex_noise(nt, P, 6.0, 2.0).outputs["Fac"], 0.55, 0.7), 0.6))  # dry tips
    moss_edge = bt.ramp_value(nt, moss, 0.0, 0.7)
    col = bt.mix(nt, col, mcol, moss_edge)

    # earth up from the ground line (it meets the rock ~0.1 above the origin), splashed higher in places
    splash = tex_noise(nt, P, 5.0, 4.0, 0.65).outputs["Fac"]
    gz = bt.mnode(nt, "ADD", z.outputs["Z"], mul(nt, bt.mnode(nt, "SUBTRACT", splash, 0.5), 0.12))
    earth = mul(nt, inv(nt, bt.ramp_value(nt, gz, 0.05 + 0.03 * earth_amt, 0.17 + 0.04 * earth_amt)), 1.0)
    ecol = bt.mix(nt, (0.12, 0.092, 0.062), (0.2, 0.165, 0.118), bt.ramp_value(nt, tex_noise(nt, P, 14.0, 3.0).outputs["Fac"], 0.4, 0.65))
    dust = mul(nt, mul(nt, bt.ramp_value(nt, nz, 0.3, 0.8), inv(nt, moss_edge)), 0.35)  # steppe dust settled on top
    col = bt.mix(nt, col, (0.34, 0.31, 0.25), dust)
    col = bt.mix(nt, col, ecol, earth)
    nt.links.new(col, bsdf.inputs["Base Color"])

    # roughness: stone, worn ridges a little smoother, lichen, moss and earth dull
    rough = bt.mnode(nt, "ADD", 0.8, mul(nt, edge, -0.12))
    rough = bt.mnode(nt, "ADD", rough, mul(nt, lichen, 0.06))
    rough = bt.mnode(nt, "MAXIMUM", rough, mul(nt, bt.mnode(nt, "MAXIMUM", moss_edge, earth), 0.96))
    nt.links.new(rough, bsdf.inputs["Roughness"])

    # relief: grain, cracks cut in, lichen crust and moss cushions standing up
    h = mul(nt, gsep.outputs["Red"], 0.25)
    h = bt.mnode(nt, "SUBTRACT", h, mul(nt, crack, 1.2))
    h = bt.mnode(nt, "ADD", h, mul(nt, lichen, 0.3))
    h = bt.mnode(nt, "ADD", h, mul(nt, moss_edge, bt.mnode(nt, "ADD", 0.6, mul(nt, fluff, 1.4))))
    bump = nt.nodes.new("ShaderNodeBump")
    bump.inputs["Strength"].default_value = 0.55
    bump.inputs["Distance"].default_value = 0.006
    nt.links.new(h, bump.inputs["Height"])
    nt.links.new(bump.outputs["Normal"], bsdf.inputs["Normal"])
    return m


# ---------------------------------------------------------------- the game meshes
def decimated(src, name, tris):
    ob = bpy.data.objects.new(name, src.data.copy())
    bpy.context.scene.collection.objects.link(ob)
    have = sum(len(p.vertices) - 2 for p in ob.data.polygons)
    d = ob.modifiers.new("dec", "DECIMATE")
    d.decimate_type, d.ratio, d.use_collapse_triangulate = "COLLAPSE", min(1.0, tris / have), True
    apply_mods(ob)
    bm = bmesh.new()  # (collapse flipped a few faces: they drew as black slits; the mesh is closed, so recalc is safe)
    bm.from_mesh(ob.data)
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    bm.to_mesh(ob.data)
    bm.free()
    ob.data.materials.clear()
    ob.data.shade_smooth()
    return ob


def atlas_mesh(parts):
    """All game meshes as one (face attribute 'part'), so they unwrap and bake into one texture set."""
    bm = bmesh.new()
    layer = bm.faces.layers.int.new("part")
    for idx, ob in enumerate(parts):
        src = bmesh.new()
        src.from_mesh(ob.data)
        src.transform(ob.matrix_world)
        vmap = {v: bm.verts.new(v.co) for v in src.verts}
        for f in src.faces:
            nf = bm.faces.new([vmap[v] for v in f.verts])
            nf[layer] = idx
            nf.smooth = True
        src.free()
    me = bpy.data.meshes.new("BoulderAtlas")
    bm.to_mesh(me)
    bm.free()
    me.set_sharp_from_angle(angle=math.radians(38))  # the facets stay crisp at any distance (smooth, it read as a lump)
    ob = bpy.data.objects.new(me.name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


def unwrap_atlas(ob, far_parts):
    for o in bpy.context.view_layer.objects:
        if o is not None:
            o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(62), island_margin=0.004, area_weight=0.0, correct_aspect=True,
                                 scale_to_bounds=False)
        bpy.ops.object.mode_set(mode="OBJECT")
    # the far meshes are only seen small: a third of the texel density
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    uv = bm.loops.layers.uv.active
    part = bm.faces.layers.int["part"]
    for f in bm.faces:
        if f[part] in far_parts or max(v.co.z for v in f.verts) < -0.05:  # far meshes and the buried foot: seen small or never
            for lp in f.loops:
                lp[uv].uv *= 0.35
    bm.to_mesh(ob.data)
    bm.free()
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.pack_islands(rotate=True, margin=0.008)
        bpy.ops.object.mode_set(mode="OBJECT")


def split_part(atlas, idx, name):
    bm = bmesh.new()
    bm.from_mesh(atlas.data)
    part = bm.faces.layers.int["part"]
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[part] != idx], context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    bm.faces.layers.int.remove(part)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    return ob


def tex_image(nt, name, data):
    n = nt.nodes.new("ShaderNodeTexImage")
    n.image = bpy.data.images.load(os.path.join(TEX, name), check_existing=True)
    n.image.colorspace_settings.name = "Non-Color" if data else "sRGB"
    return n


def preview_material():
    m = bpy.data.materials.new("S_Stone")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bc, orm, nrm = (tex_image(nt, f"T_Boulder_{s}.png", d) for s, d in (("BC", False), ("ORM", True), ("N", True)))
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    nt.links.new(sp.outputs["Green"], bsdf.inputs["Roughness"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def bake_ao(highs, kw):
    """AO from each high's own occlusion through an emission, packed with the roughness into T_Boulder_ORM (R occlusion,
    G roughness, B metal 0). Cycles' AO bake, high to low, came out as hard black-and-white blotches here."""
    import bake_maps
    undo = []
    for h in highs:
        nt = h.active_material.node_tree
        out = next(n for n in nt.nodes if n.type == "OUTPUT_MATERIAL")
        prev = out.inputs["Surface"].links[0].from_socket
        ao = nt.nodes.new("ShaderNodeAmbientOcclusion")
        ao.only_local, ao.samples = True, 32
        ao.inputs["Distance"].default_value = 0.3
        em = nt.nodes.new("ShaderNodeEmission")
        nt.links.new(ao.outputs["AO"], em.inputs["Color"])
        nt.links.new(em.outputs["Emission"], out.inputs["Surface"])
        undo.append((nt, out, prev, ao, em))
    bake_maps.run(maps=["emit"], **kw)
    for nt, out, prev, ao, em in undo:
        nt.nodes.remove(ao)
        nt.nodes.remove(em)
        nt.links.new(prev, out.inputs["Surface"])
    occ = bpy.data.images.load(os.path.join(TEX, "T_Boulder_E.png"))
    rough = bpy.data.images.load(os.path.join(TEX, "T_Boulder_R.png"))
    n = occ.size[0] * occ.size[1]
    a, b = np.empty(n * 4, dtype=np.float32), np.empty(n * 4, dtype=np.float32)
    occ.pixels.foreach_get(a)
    rough.pixels.foreach_get(b)
    r = a.reshape(-1, 4)[:, 0]
    r = np.where(r > 0.0, 0.25 + 0.75 * r, 1.0)  # (a lighter occlusion: the hollows are dark in the colour already)
    orm = np.stack([r, b.reshape(-1, 4)[:, 0], np.zeros(n, np.float32), np.ones(n, np.float32)], -1).ravel()
    img = bpy.data.images.new("T_Boulder_ORM", occ.size[0], occ.size[1], alpha=False, is_data=True)
    img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(orm)
    img.filepath_raw, img.file_format = os.path.join(TEX, "T_Boulder_ORM.png"), "PNG"
    img.save()
    shutil.copyfile(os.path.join(TEX, "T_Boulder_E.png"), os.path.join(TEX, "T_Boulder_AO.png"))


def pushpull(px, mask):
    """Gaps of an atlas filled from the islands round them (pull down a pyramid, push back up): the far mips no longer
    mix the black between islands into the stone (it darkened the boulders from afar)."""
    pyr = []
    c, m = px * mask[..., None], mask.astype(np.float32)
    while c.shape[0] > 1:
        pyr.append((c, m))
        h, w = c.shape[0] // 2, c.shape[1] // 2
        c = c.reshape(h, 2, w, 2, -1).sum((1, 3))
        m = m.reshape(h, 2, w, 2).sum((1, 3))
    col = c / np.maximum(m, 1e-8)[..., None]
    for c, m in reversed(pyr):
        up = np.repeat(np.repeat(col, 2, 0), 2, 1)
        w = np.clip(m, 0.0, 1.0)[..., None]
        col = c / np.maximum(m, 1e-8)[..., None] * w + up * (1.0 - w)
    return col


def fill_gaps():
    imgs = {s: bpy.data.images.load(os.path.join(TEX, f"T_Boulder_{s}.png"), check_existing=False) for s in ("BC", "N", "ORM")}
    size = imgs["BC"].size[0]
    px = {}
    for s, im in imgs.items():
        a = np.empty(size * size * 4, dtype=np.float32)
        im.pixels.foreach_get(a)
        px[s] = a.reshape(size, size, 4)
    mask = (px["BC"][..., :3].max(-1) > 1.5 / 255).astype(np.float32)
    for s, im in imgs.items():
        rgb = pushpull(px[s][..., :3], mask)
        if s == "N":
            v = rgb * 2 - 1
            rgb = v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-6) * 0.5 + 0.5
        out = np.concatenate([rgb, np.ones((size, size, 1), np.float32)], -1)
        im.pixels.foreach_set(out.ravel())
        im.filepath_raw, im.file_format = os.path.join(TEX, f"T_Boulder_{s}.png"), "PNG"
        im.save()
        bpy.data.images.remove(im)
    print("FILLED", round(float(1 - mask.mean()), 3), "of the atlas was gaps")


def tris(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def main():
    import bake_maps
    bt.wipe()
    os.makedirs(TEX, exist_ok=True)
    highs, game = [], []
    for v in range(VARIANTS):
        moss, lichen, earth, seed, tone = LOOKS[v]
        hi, centre, size = high_mesh(v)
        hi.data.materials.append(rock_material(v, moss, lichen, earth, seed, tone))
        near = decimated(hi, f"Boulder{v}_Body", NEAR_TRIS)
        far = decimated(hi, f"Boulder{v}_Far", FAR_TRIS)
        for ob in (hi, near, far):
            ob.location.x = v * SPACING
        highs.append(hi)
        game += [near, far]
        print("HIGH", v, len(hi.data.polygons), "faces, size", round(size, 3))
    bpy.context.view_layer.update()
    atlas = atlas_mesh(game)
    unwrap_atlas(atlas, {2 * v + 1 for v in range(VARIANTS)})
    bake_mat = bpy.data.materials.new("S_Stone_Bake")
    atlas.data.materials.append(bake_mat)
    # The low mesh crosses the high one: seen by the AO rays it darkened the AO map in blotches. Only the camera sees it.
    for flag in ("visible_diffuse", "visible_glossy", "visible_transmission", "visible_volume_scatter", "visible_shadow"):
        setattr(atlas, flag, False)
    kw = dict(low=atlas.name, high=[h.name for h in highs], res=RES, samples=SAMPLES, margin_px=16, extrusion=0.1, out=TEX,
              name="Boulder")
    res = bake_maps.run(maps=["normal", "basecolor", "roughness"], **kw)
    print("BAKE", res["ok"], res.get("device"))
    bake_ao(highs, kw)
    fill_gaps()

    # back into a model each, at the origin
    for ob in game:
        bpy.data.objects.remove(ob, do_unlink=True)
    mat = preview_material()
    coll = bpy.data.collections.new("Game")
    bpy.context.scene.collection.children.link(coll)
    roots = []
    for v in range(VARIANTS):
        root = bpy.data.objects.new(f"Boulder{v}", None)
        coll.objects.link(root)
        for idx, suffix in ((2 * v, "Body"), (2 * v + 1, "Far")):
            ob = split_part(atlas, idx, f"Boulder{v}_{suffix}")
            ob.data.transform(Matrix.Translation((-v * SPACING, 0, 0)))
            ob.data.materials.append(mat)
            coll.objects.link(ob)
            ob.parent = root
            if suffix == "Far":
                ob.hide_render = True
            print("STATS", ob.name, tris(ob))
        root.location.x = v * SPACING  # side by side in the file; moved to the origin on export
        roots.append(root)
    bpy.data.objects.remove(atlas, do_unlink=True)
    hc = bpy.data.collections.new("High")
    bpy.context.scene.collection.children.link(hc)
    for h in highs:
        bpy.context.scene.collection.objects.unlink(h)
        hc.objects.link(h)
        h.hide_set(True)
        h.hide_render = True
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "Rocks.blend"))
    if "--no-export" not in argv:
        import export_asset
        for root in roots:
            root.location.x = 0.0
        bpy.context.view_layer.update()
        res = export_asset.run(preset="unity", objects=[r.name for r in roots], out=os.path.join(MODELS, "x.fbx"), batch=True,
                               set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", [(os.path.basename(f["file"]), f["ok"]) for f in res["files"]], res["warnings"])
        for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
            shutil.copyfile(os.path.join(TEX, f"T_Boulder_{src}.png"), os.path.join(MODELS, f"Boulder_{dst}.png"))
        for i, root in enumerate(roots):
            root.location.x = i * SPACING


if __name__ == "__main__":
    main()
