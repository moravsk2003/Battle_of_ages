"""Spruce for Battle of Ages (docs/MODELS.md §4.3): four variants, wood + needle-card crown.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Plants/SpruceTree.py -- [--no-bark] [--no-export]
Needs textures/T_Needles_*.png from needle_atlas.py. Writes:
  textures/T_SpruceBark_{BC,N,ORM}.png   scaly reddish-grey bark (1 m tile)
  SpruceTree.blend                        the four variants in a row (wood: SpruceTree<v>, crown: SpruceCrown<v>)
  Assets/Models/Plants/SpruceTree<v>.fbx, SpruceCrown<v>.fbx
A straight tapering trunk with dead stubs under the crown; whorls of branches that droop and turn up at the tip,
long below and short at the top. Each branch carries needle cards along it: a flat one (the tier seen from above) and
a steeper one (so the tiers read from the side too). Card normals point out of the crown's cone; vertex colour =
shade inside the cone and low down. Blender axes: up = +Z, trunk base at the origin.
"""
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import BroadleafTree as bt  # noqa: E402  (shared tree helpers: tubes, bark bake, materials)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
VARIANTS = 4
BARK = dict(edge_rv=0.42, edge_scale=7.5, cross_rv=0.55, cross_scale=13.0,
            col_lo=(0.098, 0.070, 0.055), col_hi=(0.175, 0.128, 0.098))


def build_structure(v):
    rnd = random.Random(5000 + v * 104729)
    height = 8.5 + v * 0.6
    r0 = 0.22 + v * 0.01
    top = height - 0.45
    trunk = bt.grow(rnd, (0, 0, -0.3), (0, 0, 1), top + 0.3 + 0.15, r0, 0.025, 14, 0.0, 0.012)  # ends inside the leader
    bottom = 1.7 + rnd.uniform(-0.2, 0.2)
    max_reach = 2.6 + v * 0.12
    stubs = []
    for _ in range(5):
        az = rnd.uniform(0, 2 * math.pi)
        stubs.append(bt.grow(rnd, (0, 0, rnd.uniform(0.9, bottom)), (math.cos(az), math.sin(az), -0.25),
                             rnd.uniform(0.25, 0.6), 0.03, 0.008, 3, 0.0, 0.15))
    branches = []  # (limb, h)
    y, whorl = bottom, 0
    while y < top:
        h = (y - bottom) / (top - bottom)
        reach = 0.35 + max_reach * (1 - h) ** 1.05
        n = 6 + whorl % 2
        az0 = whorl * 0.4 + rnd.uniform(0, 1)
        for k in range(n):
            az = az0 + k * 2 * math.pi / n + rnd.uniform(-0.25, 0.25)
            d = Vector((math.cos(az), math.sin(az), -rnd.uniform(0.15, 0.35))).normalized()
            length = reach * rnd.uniform(0.85, 1.1)
            limb = bt.grow(rnd, (0, 0, y), d, length, 0.06 + (0.025 - 0.06) * h, 0.008, 5, 0.10, 0.05)
            branches.append((limb, h))
        y += rnd.uniform(0.36, 0.5)
        whorl += 1
    return rnd, r0, trunk, stubs, branches, top


def build_wood(name, rnd, r0, trunk, stubs, branches, far=False):
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new("UVMap")
    phase = rnd.uniform(0, 6.28)

    def trunk_shape(i, a):
        flare = math.exp(-max(0.0, trunk.P[i].z + 0.1) / 0.3)
        return (1 + 0.5 * flare) * (1 + 0.25 * flare * max(0.0, math.cos(a * 4 + phase))) * (1 + 0.03 * math.sin(a * 9 + i))

    if far:
        bt.tube(bm, uvl, trunk, 5, trunk_shape, stride=3)
    else:
        bt.tube(bm, uvl, trunk, 10, trunk_shape)
        for s in stubs:
            bt.tube(bm, uvl, s, 4)
        for limb, h in branches:
            if h < 0.35:  # higher up the needles hide them
                short = bt.Limb()
                short.P, short.R = limb.P[:3], [r * 0.8 for r in limb.R[:3]]  # the inner part: the tips are needles
                bt.tube(bm, uvl, short, 4)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.shade_smooth()
    return me


def crown_cards(rnd, branches, top, far=False):
    """(base, growth dir, side dir, length, width, cell, flip) for every needle card."""
    cards = []
    up = Vector((0, 0, 1))
    for bi, (limb, h) in enumerate(branches):
        length = sum((limb.P[i + 1] - limb.P[i]).length for i in range(len(limb.P) - 1))
        count = 1 if far else 1 + int(length / 0.45)
        for c in range(count):
            u0 = 0.12 + 0.88 * c / count
            seg = length * (1 - u0) / max(count - c, 1) * 1.25 + 0.25
            size = min(seg, 1.45) * (1.35 if far else 1.0)
            base = limb.at(u0)
            g = limb.dir(min(u0 + 0.2, 1.0))
            g = (g + Vector((0, 0, -rnd.uniform(0.05, 0.2)))).normalized()
            flat = g.cross(up)
            flat = flat.normalized() if flat.length > 1e-3 else Vector((1, 0, 0))
            for steep in ((False, True) if not far or bi % 2 == 0 else (False,)):  # far: the steep card on every other branch
                if steep and size < 0.5:
                    continue
                roll = math.radians(rnd.uniform(55, 80) if steep else rnd.uniform(-25, 25)) * rnd.choice((-1, 1))
                side = (Matrix.Rotation(roll, 3, g) @ flat).normalized()
                s = size * (0.75 if steep else 1.0)
                cards.append((base - g * s * 0.05, g, side, s, s * 1.0, rnd.randrange(4), rnd.random() < 0.5))
    # the heart of the crown: short cards close to the trunk between the whorls, so it does not see through
    if not far:
        zs = sorted({round(l.P[0].z, 2) for l, _ in branches})
        for z in zs[::2]:
            h = (z - zs[0]) / max(zs[-1] - zs[0], 1e-3)
            for k in range(3):
                a = rnd.uniform(0, 2 * math.pi)
                g = Vector((math.cos(a), math.sin(a), -0.25)).normalized()
                flat = g.cross(up).normalized()
                side = (Matrix.Rotation(math.radians(rnd.uniform(-60, 60)), 3, g) @ flat).normalized()
                s = (0.6 + 0.7 * (1 - h)) * rnd.uniform(0.85, 1.1)
                cards.append((Vector((0, 0, z + 0.15)), g, side, s, s * 0.9, rnd.randrange(4), rnd.random() < 0.5))
    # the leader: crossed upright cards at the very top
    for k in range(3 if not far else 2):
        a = k * math.pi / (3 if not far else 2) + rnd.uniform(-0.2, 0.2)
        side = Vector((math.cos(a), math.sin(a), 0))
        s = rnd.uniform(0.9, 1.15)
        cards.append((Vector((0, 0, top - 0.25)), Vector((rnd.uniform(-0.05, 0.05), rnd.uniform(-0.05, 0.05), 1)).normalized(),
                      side, s, s * 0.75, rnd.randrange(4), rnd.random() < 0.5))
    return cards


def build_crown(name, cards, top, rnd):
    verts, faces, uvs, cols, nrms = [], [], [], [], []
    for base, g, side, length, width, cell, flip in cards:
        u0, v0 = (cell % 2) * 0.5, 0.5 - (cell // 2) * 0.5
        corners = [(base - side * width / 2, (0, 0)), (base + side * width / 2, (1, 0)),
                   (base + side * width / 2 + g * length, (1, 1)), (base - side * width / 2 + g * length, (0, 1))]
        h = max(0.0, min(1.0, base.z / max(top, 1e-3)))
        reach_here = 0.35 + 2.8 * (1 - h)
        k = len(verts)
        tint = rnd.uniform(0.92, 1.08)
        for p, (cu, cv) in corners:
            verts.append(p)
            uu = 1 - cu if flip else cu
            uvs.append((u0 + 0.5 * (0.02 + 0.96 * uu), v0 + 0.5 * (0.02 + 0.96 * cv)))
            radial = Vector((p.x, p.y, 0))
            out = radial.normalized() if radial.length > 1e-3 else Vector((0, 0, 0))
            nrms.append((out + Vector((0, 0, 0.6))).normalized())
            depth = min(1.0, radial.length / reach_here)
            shade = (0.42 + 0.58 * min(1.0, max(0.0, (depth - 0.08) / 0.85))) * (0.78 + 0.22 * h) * tint
            if cv == 0:
                shade *= 0.85
            cols.append((min(1, shade), min(1, shade), min(1, shade * 1.02), 1.0))
        faces.append((k, k + 1, k + 2, k + 3))
    me = bpy.data.meshes.new(name)
    me.from_pydata([tuple(v) for v in verts], [], faces)
    uvl = me.uv_layers.new(name="UVMap")
    for poly in me.polygons:
        for li in poly.loop_indices:
            uvl.data[li].uv = uvs[me.loops[li].vertex_index]
    ca = me.color_attributes.new("Col", "BYTE_COLOR", "CORNER")
    for poly in me.polygons:
        for li in poly.loop_indices:
            ca.data[li].color_srgb = cols[me.loops[li].vertex_index]
    me.shade_smooth()
    me.normals_split_custom_set_from_vertices([tuple(n) for n in nrms])
    return me


def needles_preview():
    m = bpy.data.materials.new("S_Leaves")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bc = bt.tex_node(nt, "T_Needles_BC.png", False)
    bc.image.alpha_mode = "STRAIGHT"
    vc = nt.nodes.new("ShaderNodeVertexColor")
    vc.layer_name = "Col"
    nt.links.new(bt.mix(nt, bc.outputs["Color"], vc.outputs["Color"], 1.0, "MULTIPLY"), bsdf.inputs["Base Color"])
    nt.links.new(bc.outputs["Alpha"], bsdf.inputs["Alpha"])
    bsdf.inputs["Roughness"].default_value = 0.7
    return m


def main():
    bt.wipe()
    if "--no-bark" not in argv:
        bt.bake_bark(name="SpruceBark", **BARK)
    bark, needles = bt.bark_preview("SpruceBark"), needles_preview()
    coll = bpy.data.collections.new("Spruces")
    bpy.context.scene.collection.children.link(coll)
    stats, roots = [], []
    for v in range(VARIANTS):
        rnd, r0, trunk, stubs, branches, top = build_structure(v)
        for kind in ("Tree", "Crown"):
            root = bpy.data.objects.new(f"Spruce{kind}{v}", None)
            root.location = (v * 8.0, 0, 0)
            coll.objects.link(root)
            roots.append(root)
            if kind == "Tree":
                near = build_wood(f"Spruce{kind}{v}_Body", rnd, r0, trunk, stubs, branches)
                far = build_wood(f"Spruce{kind}{v}_Far", rnd, r0, trunk, stubs, branches, far=True)
                mat = bark
            else:
                crng = random.Random(500 + v)
                near = build_crown(f"Spruce{kind}{v}_Body", crown_cards(crng, branches, top), top, crng)
                frng = random.Random(900 + v)
                far = build_crown(f"Spruce{kind}{v}_Far", crown_cards(frng, branches, top, far=True), top, frng)
                mat = needles
            for me in (near, far):
                me.materials.append(mat)
                ob = bpy.data.objects.new(me.name, me)
                coll.objects.link(ob)
                ob.parent = root
                if me is far:
                    ob.hide_render = True
            stats.append(f"{root.name}: near {sum(len(p.vertices) - 2 for p in near.polygons)} far "
                         f"{sum(len(p.vertices) - 2 for p in far.polygons)} tris")
    print("STATS", "; ".join(stats))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "SpruceTree.blend"))
    if "--no-export" not in argv:
        import export_asset
        out = os.path.join(bt.PROJECT, "Assets", "Models", "Plants", "x.fbx")
        res = export_asset.run(preset="unity", objects=[r.name for r in roots], out=out, batch=True,
                               set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", [(os.path.basename(f["file"]), f["ok"]) for f in res["files"]], res["warnings"])


main()
