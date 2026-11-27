"""What a felled tree leaves (docs/MODELS.md §4.3): an axe-cut stump and a chopped log, each high -> low baked.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Plants/FelledTree.py -- [--res 1024] [--samples 64] [--no-export]
Writes textures/T_TreeStump_*.png, T_TreeLog_*.png, FelledTree.blend and Assets/Models/Plants/TreeStump.fbx, TreeLog.fbx.
Sizes match the code-built ones they replace (ResourceNodeTree scales the stump by the tree's trunk):
  stump: cut radius 0.36 at 0.44 m, root lobes to 0.62 just under the ground (z -0.15), origin on the ground at its axis;
  log:   1.6 m along X, radius 0.17, origin at its middle; both ends chopped to a blunt wedge as an axe leaves them.
The cut wood shows growth rings, darker heartwood, radial checks and a thin bark rim; the stump's top keeps the ragged
hinge of splinters where the trunk broke over. Blender axes: up = +Z.
"""
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import BroadleafTree as bt  # noqa: E402  (node helpers, export paths)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 1024
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
CUT_R, CUT_Z = 0.36, 0.44
LOG_HALF, LOG_R = 0.8, 0.17


# ---------------------------------------------------------------- materials (procedural, baked)
def bark_material(axis):
    """The broadleaf trunks' bark tile (textures/T_Bark_*), through the high mesh's UVs in metres."""
    m = bpy.data.materials.new(f"M_Bark{axis}")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bc, orm, nrm = bt.tex_node(nt, "T_Bark_BC.png", False), bt.tex_node(nt, "T_Bark_ORM.png", True), bt.tex_node(nt, "T_Bark_N.png", True)
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    nt.links.new(sp.outputs["Green"], bsdf.inputs["Roughness"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def inv(nt, x):
    return bt.mnode(nt, "SUBTRACT", 1.0, x)


def cut_material(axis, radius, weathered):
    """End grain: rings round the stem axis, darker heart, radial checks, a dark bark rim, grey where weathered."""
    m = bpy.data.materials.new(f"M_Cut{axis}")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tc.outputs["Object"], sep.inputs[0])
    u, v = (sep.outputs["Y"], sep.outputs["Z"]) if axis == "X" else (sep.outputs["X"], sep.outputs["Y"])
    r = bt.mnode(nt, "SQRT", bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", u, u), bt.mnode(nt, "MULTIPLY", v, v)))
    ang = bt.mnode(nt, "ARCTAN2", v, u)
    # rings: a little wobble so they are not compass circles
    wob = nt.nodes.new("ShaderNodeTexNoise")
    wob.inputs["Scale"].default_value = 7.0
    nt.links.new(tc.outputs["Object"], wob.inputs["Vector"])
    rr = bt.mnode(nt, "ADD", r, bt.mnode(nt, "MULTIPLY", wob.outputs["Fac"], 0.025))
    ring = bt.mnode(nt, "FRACT", bt.mnode(nt, "MULTIPLY", rr, 95.0))
    late = bt.ramp_value(nt, ring, 0.72, 0.92)  # the dark latewood band of each ring
    rel = bt.mnode(nt, "DIVIDE", r, radius)
    heart = bt.ramp_value(nt, rel, 0.45, 0.62)  # 0 heartwood .. 1 sapwood
    col = bt.mix(nt, (0.24, 0.12, 0.045), (0.46, 0.29, 0.14), heart)
    col = bt.mix(nt, col, bt.mix(nt, col, (0.5, 0.5, 0.5), 1.0, "MULTIPLY"), bt.mnode(nt, "MULTIPLY", late, 0.55))
    # radial checks: thin dark lines from the pith outward
    cn = nt.nodes.new("ShaderNodeTexNoise")
    cn.noise_dimensions = "1D"
    cn.inputs["Scale"].default_value = 1.6
    cn.inputs["Detail"].default_value = 1.0
    nt.links.new(bt.mnode(nt, "ADD", ang, bt.mnode(nt, "MULTIPLY", wob.outputs["Fac"], 0.08)), cn.inputs["W"])  # straight from the pith
    check = bt.mnode(nt, "MULTIPLY", inv(nt, bt.ramp_value(nt, bt.mnode(nt, "ABSOLUTE", bt.mnode(nt, "SUBTRACT", cn.outputs["Fac"], 0.5)), 0.0, 0.012)),
                     bt.ramp_value(nt, rel, 0.08, 0.2))
    col = bt.mix(nt, col, (0.03, 0.02, 0.013), bt.mnode(nt, "MULTIPLY", check, 0.75))
    pith = inv(nt, bt.ramp_value(nt, rel, 0.0, 0.04))
    col = bt.mix(nt, col, (0.08, 0.04, 0.02), pith)
    # bark rim and the grey of an old cut
    rim = bt.ramp_value(nt, rel, 0.9, 0.94)
    col = bt.mix(nt, col, (0.05, 0.04, 0.03), rim)
    if weathered:
        gn = nt.nodes.new("ShaderNodeTexNoise")
        gn.inputs["Scale"].default_value = 4.0
        nt.links.new(tc.outputs["Object"], gn.inputs["Vector"])
        grey = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, gn.outputs["Fac"], 0.35, 0.65), 0.45)
        col = bt.mix(nt, col, (0.27, 0.25, 0.22), grey)
    chop = nt.nodes.new("ShaderNodeTexNoise")  # axe strokes: faint bands across the face
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.inputs["Scale"].default_value = (1.0, 22.0, 1.0) if axis == "Z" else (1.0, 1.0, 22.0)
    nt.links.new(tc.outputs["Object"], mp.inputs["Vector"])
    nt.links.new(mp.outputs["Vector"], chop.inputs["Vector"])
    chop.inputs["Scale"].default_value = 3.0
    col = bt.mix(nt, col, bt.ramp(nt, chop.outputs["Fac"], [(0.35, 0.86), (0.65, 1.08)]), 1.0, "MULTIPLY")
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.78
    h = bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "MULTIPLY", late, -0.3), bt.mnode(nt, "MULTIPLY", check, 1.0))
    h = bt.mnode(nt, "ADD", h, bt.mnode(nt, "MULTIPLY", chop.outputs["Fac"], 0.5))
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = 0.6
    b.inputs["Distance"].default_value = 0.004
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])
    return m


# ---------------------------------------------------------------- geometry
def stump_radius(z, a, phase, bumps=True):
    prof = [(-0.15, 0.62), (0.02, 0.52), (0.14, 0.43), (0.28, 0.38), (CUT_Z, CUT_R)]
    for (z0, r0), (z1, r1) in zip(prof, prof[1:]):
        if z <= z1:
            t = max(0.0, (z - z0) / (z1 - z0))
            base = r0 + (r1 - r0) * t
            break
    else:
        base = CUT_R
    flare = math.exp(-max(0.0, z + 0.12) / 0.16)
    lobes = 1 + 0.32 * flare * max(0.0, math.cos(a * 5 + phase)) ** 2
    detail = 1 + (0.03 * noise.noise(Vector((math.cos(a) * 3, math.sin(a) * 3, z * 8))) if bumps else 0)
    return base * lobes * detail


def stump_mesh(name, sides, rows, hinge, mat_bark, mat_cut, high):
    """Lathe of the stump profile, the cut top as a fan (z jittered, with a raised splintered hinge strip)."""
    rnd = random.Random(3)
    phase = 0.7
    bm = bmesh.new()
    zs = [-0.15 + (CUT_Z + 0.15) * i / (rows - 1) for i in range(rows)]
    rings = []
    for z in zs:
        rings.append([bm.verts.new((stump_radius(z, a, phase, high) * math.cos(a), stump_radius(z, a, phase, high) * math.sin(a), z))
                      for a in (2 * math.pi * j / sides for j in range(sides))])
    uvl = bm.loops.layers.uv.new("UVMap")
    tiles = 3  # whole tiles round (circumference ~2.6 m at the roots)
    for k in range(rows - 1):
        for j in range(sides):
            f = bm.faces.new((rings[k][j], rings[k][(j + 1) % sides], rings[k + 1][(j + 1) % sides], rings[k + 1][j]))
            f.material_index = 0
            for loop, (jj, kk) in zip(f.loops, ((j, k), (j + 1, k), (j + 1, k + 1), (j, k + 1))):
                loop[uvl].uv = (jj / sides * tiles, zs[kk] * 1.6)

    def top_z(x, y):
        z = CUT_Z + 0.02 * x / CUT_R  # the cut leans a little
        if hinge:
            d = abs(y - 0.03)
            if d < 0.05:  # the hinge: where the trunk tore over, ragged splinters standing up
                spike = (0.5 + 0.5 * noise.noise(Vector((x * 40, y * 40, 0.3)))) * (1 - d / 0.05)
                z += 0.012 + 0.07 * spike ** 2
        return z

    # top: rings of the fan inward, so the hinge can rise
    top_rings = [rings[-1]]
    steps = 10 if high else 3
    for s in range(1, steps):
        f = 1 - s / steps
        ring = []
        for j, v0 in enumerate(rings[-1]):
            x, y = v0.co.x * f, v0.co.y * f
            ring.append(bm.verts.new((x, y, top_z(x, y))))
        top_rings.append(ring)
    for v0 in rings[-1]:
        v0.co.z = top_z(v0.co.x, v0.co.y) if hinge else v0.co.z
    centre = bm.verts.new((0, 0, top_z(0, 0)))
    for k in range(len(top_rings) - 1):
        for j in range(sides):
            f = bm.faces.new((top_rings[k][j], top_rings[k][(j + 1) % sides], top_rings[k + 1][(j + 1) % sides], top_rings[k + 1][j]))
            f.material_index = 1
    for j in range(sides):
        f = bm.faces.new((top_rings[-1][j], top_rings[-1][(j + 1) % sides], centre))
        f.material_index = 1
    me = bpy.data.meshes.new(name)  # (faces wound outward as built: a recalc on this open mesh flipped some)
    bm.to_mesh(me)
    bm.free()
    me.materials.append(mat_bark)
    me.materials.append(mat_cut)
    me.shade_smooth()
    me.set_sharp_from_angle(angle=math.radians(50))
    return me


def log_mesh(name, sides, rows, mat_bark, mat_cut, high, stubs=()):
    """Cylinder along X, each end chopped by two planes into a blunt wedge (the axe's two strokes)."""
    bm = bmesh.new()
    rings = []
    for i in range(rows):
        x = -LOG_HALF - 0.1 + (2 * LOG_HALF + 0.2) * i / (rows - 1)
        ring = []
        for j in range(sides):
            a = 2 * math.pi * j / sides
            r = LOG_R * (1 + (0.035 * noise.noise(Vector((x * 3, math.cos(a) * 2, math.sin(a) * 2))) if high else 0)
                         - 0.04 * (x + LOG_HALF) / (2 * LOG_HALF))  # thinner toward the top end
            ring.append(bm.verts.new((x, r * math.cos(a), r * math.sin(a))))
        rings.append(ring)
    uvl = bm.loops.layers.uv.new("UVMap")
    xs = [-LOG_HALF - 0.1 + (2 * LOG_HALF + 0.2) * i / (rows - 1) for i in range(rows)]
    for k in range(rows - 1):
        for j in range(sides):
            f = bm.faces.new((rings[k][j], rings[k][(j + 1) % sides], rings[k + 1][(j + 1) % sides], rings[k + 1][j]))
            for loop, (jj, kk) in zip(f.loops, ((j, k), (j + 1, k), (j + 1, k + 1), (j, k + 1))):
                loop[uvl].uv = (jj / sides, xs[kk] * 1.6)
    bmesh.ops.holes_fill(bm, edges=list(bm.edges), sides=0)
    for f in bm.faces:
        f.material_index = 0
    for s in (-1, 1):
        for tilt in (math.radians(34), math.radians(-30)):
            n = Vector((s * math.cos(tilt), 0, math.sin(tilt) * s)).normalized()
            co = Vector((s * (LOG_HALF - 0.05), 0, 0)) + n * 0.03
            geom = list(bm.verts) + list(bm.edges) + list(bm.faces)
            res = bmesh.ops.bisect_plane(bm, geom=geom, plane_co=co, plane_no=n, clear_outer=True)
            cut_edges = [e for e in res["geom_cut"] if isinstance(e, bmesh.types.BMEdge)]
            boundary = [e for e in bm.edges if e.is_boundary]
            new = bmesh.ops.holes_fill(bm, edges=boundary, sides=0)
            for f in new["faces"]:
                f.material_index = 1
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 4 and f.material_index == 1])
    for f in bm.faces:  # faces lying in a cut plane are end grain
        if abs(f.normal.x) > 0.6:
            f.material_index = 1
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.materials.append(mat_bark)
    me.materials.append(mat_cut)
    me.shade_smooth()
    me.set_sharp_from_angle(angle=math.radians(40))
    return me


def branch_stubs(mat_bark, mat_cut):
    """Two lopped branch stubs on the log: short cones with a pale cut face."""
    bm = bmesh.new()
    bm.loops.layers.uv.new("UVMap")
    for x, a, r in ((-0.35, 1.1, 0.045), (0.42, 3.9, 0.035)):
        d = Vector((0, math.cos(a), math.sin(a)))
        base = Vector((x, 0, 0)) + d * LOG_R * 0.85
        m = Matrix.Translation(base + d * 0.04) @ d.to_track_quat("Z", "Y").to_matrix().to_4x4()
        res = bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=10, radius1=r * 1.35, radius2=r, depth=0.08, matrix=m, calc_uvs=True)
        for f in {f for v in res["verts"] for f in v.link_faces}:
            f.material_index = 1 if (f.calc_center_median() - base).dot(d) > 0.075 and abs(f.normal.dot(d)) > 0.9 else 0
    me = bpy.data.meshes.new("LogStubs")
    bm.to_mesh(me)
    bm.free()
    me.materials.append(mat_bark)
    me.materials.append(mat_cut)
    me.shade_smooth()
    return me


def unwrap(ob):
    # Only this object: the stump stayed selected after its bake, went into edit mode with the log and had its UVs
    # unwrapped again after they were baked (the texture no longer fitted the mesh)
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(55), island_margin=0.01, area_weight=0.0, correct_aspect=True,
                                 scale_to_bounds=False)
        bpy.ops.uv.pack_islands(rotate=True, margin=0.01)
        bpy.ops.object.mode_set(mode="OBJECT")


def preview(name, mat):
    nt = mat.node_tree
    for n in list(nt.nodes):
        if n.type not in ("BSDF_PRINCIPLED", "OUTPUT_MATERIAL"):
            nt.nodes.remove(n)
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bc, orm, nrm = (bt.tex_node(nt, f"T_{name}_{s}.png", d) for s, d in (("BC", False), ("ORM", True), ("N", True)))
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    nt.links.new(sp.outputs["Green"], bsdf.inputs["Roughness"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])


def make(name, high_obs, low_ob, coll_game, far_tris):
    import bake_maps
    unwrap(low_ob)
    low_mat = bpy.data.materials.new("S_Bark")
    low_ob.data.materials.clear()
    low_ob.data.materials.append(low_mat)
    res = bake_maps.run(low=low_ob.name, high=[h.name for h in high_obs], maps=["normal", "ao", "basecolor", "roughness"],
                        res=RES, samples=SAMPLES, margin_px=12, extrusion=0.035, out=bt.TEX, name=name, pack_orm=True)
    print("BAKE", name, res["ok"])
    preview(name, low_mat)
    root = bpy.data.objects.new(name, None)
    coll_game.objects.link(root)
    low_ob.name = low_ob.data.name = f"{name}_Body"
    low_ob.parent = root
    far = low_ob.copy()
    far.data = low_ob.data.copy()
    coll_game.objects.link(far)
    mod = far.modifiers.new("dec", "DECIMATE")
    tris = sum(len(p.vertices) - 2 for p in low_ob.data.polygons)
    mod.ratio = min(1.0, far_tris / max(tris, 1))
    bpy.context.view_layer.update()
    me = bpy.data.meshes.new_from_object(far.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    old = far.data
    far.modifiers.clear()
    far.data = me
    bpy.data.meshes.remove(old)
    far.name = me.name = f"{name}_Far"
    far.parent = root
    far.hide_render = True
    for h in high_obs:
        h.hide_set(True)
        h.hide_render = True
    print("STATS", name, "near", tris, "far", sum(len(p.vertices) - 2 for p in me.polygons))
    return root


def main():
    bt.wipe()
    high_c, game_c = bpy.data.collections.new("High"), bpy.data.collections.new("Game")
    bpy.context.scene.collection.children.link(high_c)
    bpy.context.scene.collection.children.link(game_c)

    def obj(me, coll):
        ob = bpy.data.objects.new(me.name, me)
        coll.objects.link(ob)
        return ob

    bark_z, cut_z = bark_material("Z"), cut_material("Z", CUT_R, True)
    stump_hi = obj(stump_mesh("StumpHigh", 96, 40, True, bark_z, cut_z, True), high_c)
    stump_lo = obj(stump_mesh("StumpLow", 24, 8, True, bark_z, cut_z, False), game_c)
    bark_x, cut_x = bark_material("X"), cut_material("X", LOG_R, False)
    log_hi = obj(log_mesh("LogHigh", 48, 40, bark_x, cut_x, True), high_c)
    stubs = obj(branch_stubs(bark_x, cut_x), high_c)
    log_lo = obj(log_mesh("LogLow", 14, 6, bark_x, cut_x, False), game_c)
    log_lo.location.y = stubs.location.y = log_hi.location.y = 2.0  # apart from the stump for the bakes
    bpy.context.view_layer.update()
    roots = [make("TreeStump", [stump_hi], stump_lo, game_c, 120), make("TreeLog", [log_hi, stubs], log_lo, game_c, 60)]
    for ob in (log_lo, log_hi, stubs, bpy.data.objects["TreeLog_Far"]):
        ob.location.y = 0.0  # back on its root at the origin (it stood apart only for the bake)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "FelledTree.blend"))
    if "--no-export" not in argv:
        import export_asset
        out = os.path.join(bt.PROJECT, "Assets", "Models", "Plants", "x.fbx")
        res = export_asset.run(preset="unity", objects=[r.name for r in roots], out=out, batch=True,
                               set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", [(os.path.basename(f["file"]), f["ok"]) for f in res["files"]], res["warnings"])


main()
