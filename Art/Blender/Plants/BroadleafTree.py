"""Broadleaf steppe tree for Battle of Ages (docs/MODELS.md §4.2): four variants, wood + leaf-card crown.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Plants/BroadleafTree.py -- [--no-bark] [--no-export]
Needs textures/T_Leaves_*.png from leaf_atlas.py. Writes:
  textures/T_Bark_{BC,N,ORM}.png  seamless bark (1 m tile), baked from a periodic procedural
  BroadleafTree.blend             the four variants in a row (wood: BroadleafTree<v>, crown: BroadleafCrown<v>)
  Assets/Models/Plants/BroadleafTree<v>.fbx, BroadleafCrown<v>.fbx  (each root moved to the origin on export)
Wood: tubes with a root flare, limbs, branches; UV in metres (u around a whole number of tiles, v along). Crown: leaf
cards (a spray of the atlas each) around the branch ends, their normals pointing out of the crown so it is lit as one
soft mass; vertex colour = shade deep inside and underneath. Each part has a hand-made distant mesh (<root>_Far).
Blender axes: up = +Z, 1 unit = 1 m, trunk base at the origin.
"""
import math
import os
import random
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
sys.path.insert(0, os.path.join(SKILLS, "blender-texture-baking", "scripts"))
sys.path.insert(0, os.path.join(SKILLS, "blender-export-pipelines", "scripts"))
TEX = os.path.join(HERE, "textures")
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
VARIANTS = 4
TILE = 1.0  # metres per bark texture tile


def wipe():
    for ob in list(bpy.data.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    for coll in (bpy.data.meshes, bpy.data.materials, bpy.data.images):
        for d in list(coll):
            coll.remove(d)


# ---------------------------------------------------------------- node helpers
def mnode(nt, op, a, b=None, clamp=False):
    n = nt.nodes.new("ShaderNodeMath")
    n.operation, n.use_clamp = op, clamp
    for i, v in enumerate((a, b)):
        if v is None:
            continue
        if hasattr(v, "is_output"):
            nt.links.new(v, n.inputs[i])
        else:
            n.inputs[i].default_value = v
    return n.outputs[0]


def ramp(nt, fac, stops):
    n = nt.nodes.new("ShaderNodeValToRGB")
    els = n.color_ramp.elements

    def rgba(c):
        return (c, c, c, 1.0) if isinstance(c, (int, float)) else tuple(c) + (1.0,)
    els[0].position, els[0].color = stops[0][0], rgba(stops[0][1])
    els[1].position, els[1].color = stops[-1][0], rgba(stops[-1][1])
    for pos, col in stops[1:-1]:
        els.new(pos).color = rgba(col)
    nt.links.new(fac, n.inputs["Fac"])
    return n.outputs["Color"]


def mix(nt, a, b, fac, blend="MIX"):
    n = nt.nodes.new("ShaderNodeMix")
    n.data_type, n.blend_type, n.clamp_result = "RGBA", blend, True
    socks = {s.identifier: s for s in n.inputs}
    for key, v in (("Factor_Float", fac), ("A_Color", a), ("B_Color", b)):
        s = socks[key]
        if hasattr(v, "is_output"):
            nt.links.new(v, s)
        else:
            s.default_value = (tuple(v) + (1.0,)) if isinstance(v, tuple) else v
    return next(s for s in n.outputs if s.identifier == "Result_Color")


# ---------------------------------------------------------------- seamless bark
def bark_material(edge_rv=0.11, edge_scale=4.6, cross_rv=0.35, cross_scale=9.0,
                  col_lo=(0.105, 0.088, 0.070), col_hi=(0.165, 0.145, 0.120)):
    """Furrowed bark on a periodic 4D domain: (u, v) in [0,1]^2 -> two circles, so the tile wraps both ways."""
    m = bpy.data.materials.new("M_BarkBake")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tc.outputs["UV"], sep.inputs[0])

    def torus(ru, rv):
        au = mnode(nt, "MULTIPLY", sep.outputs["X"], 2 * math.pi)
        av = mnode(nt, "MULTIPLY", sep.outputs["Y"], 2 * math.pi)
        c = nt.nodes.new("ShaderNodeCombineXYZ")
        nt.links.new(mnode(nt, "MULTIPLY", mnode(nt, "COSINE", au), ru), c.inputs["X"])
        nt.links.new(mnode(nt, "MULTIPLY", mnode(nt, "SINE", au), ru), c.inputs["Y"])
        nt.links.new(mnode(nt, "MULTIPLY", mnode(nt, "COSINE", av), rv), c.inputs["Z"])
        return c.outputs["Vector"], mnode(nt, "MULTIPLY", mnode(nt, "SINE", av), rv)

    def voronoi(ru, rv, scale, feature="DISTANCE_TO_EDGE", rnd=1.0, warp=None):
        v, w = torus(ru, rv)
        if warp is not None:
            add = nt.nodes.new("ShaderNodeVectorMath")
            add.operation = "ADD"
            nt.links.new(v, add.inputs[0])
            nt.links.new(warp, add.inputs[1])
            v = add.outputs["Vector"]
        n = nt.nodes.new("ShaderNodeTexVoronoi")
        n.voronoi_dimensions, n.feature = "4D", feature
        nt.links.new(v, n.inputs["Vector"])
        nt.links.new(w, n.inputs["W"])
        n.inputs["Scale"].default_value = scale
        n.inputs["Randomness"].default_value = rnd
        return n.outputs["Distance"]

    def noise(ru, rv, scale, detail=4.0, rough=0.55):
        v, w = torus(ru, rv)
        n = nt.nodes.new("ShaderNodeTexNoise")
        n.noise_dimensions = "4D"
        nt.links.new(v, n.inputs["Vector"])
        nt.links.new(w, n.inputs["W"])
        n.inputs["Scale"].default_value = scale
        n.inputs["Detail"].default_value = detail
        n.inputs["Roughness"].default_value = rough
        return n.outputs["Fac"]

    # plates: long vertical cells (fewer features along v), cracks between them, finer cracks across plates
    wv, ww = torus(1.0, 0.5)
    wn = nt.nodes.new("ShaderNodeTexNoise")
    wn.noise_dimensions = "4D"
    nt.links.new(wv, wn.inputs["Vector"])
    nt.links.new(ww, wn.inputs["W"])
    wn.inputs["Scale"].default_value = 2.5
    wn.inputs["Detail"].default_value = 2.0
    warp = nt.nodes.new("ShaderNodeVectorMath")
    warp.operation = "SCALE"
    sub = nt.nodes.new("ShaderNodeVectorMath")
    sub.operation = "SUBTRACT"
    nt.links.new(wn.outputs["Color"], sub.inputs[0])
    sub.inputs[1].default_value = (0.5, 0.5, 0.5)
    nt.links.new(sub.outputs["Vector"], warp.inputs[0])
    warp.inputs["Scale"].default_value = 0.22
    edge = voronoi(1.0, edge_rv, edge_scale, warp=warp.outputs["Vector"])
    warp_edge = voronoi(1.0, cross_rv, cross_scale)
    furrow = ramp(nt, edge, [(0.0, 1.0), (0.07, 0.35), (0.16, 0.0)])
    cross = ramp(nt, warp_edge, [(0.0, 0.45), (0.035, 0.0)])
    fine = noise(1.0, 1.0, 9.0, 6.0, 0.6)
    big = noise(1.0, 1.0, 2.2, 3.0, 0.5)
    lichen_n = noise(1.0, 1.0, 3.5, 5.0, 0.6)
    fsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(furrow, fsep.inputs["Color"])
    csep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(cross, csep.inputs["Color"])
    fur = mnode(nt, "MAXIMUM", fsep.outputs["Red"], csep.outputs["Red"])
    plate = mnode(nt, "SUBTRACT", 1.0, fur)
    height = mnode(nt, "ADD", mnode(nt, "MULTIPLY", plate, mnode(nt, "ADD", 0.7, mnode(nt, "MULTIPLY", fine, 0.3))),
                   mnode(nt, "MULTIPLY", big, 0.15), clamp=True)
    col = ramp(nt, big, [(0.3, col_lo), (0.7, col_hi)])
    col = mix(nt, col, ramp(nt, fine, [(0.3, 0.8), (0.7, 1.12)]), 1.0, "MULTIPLY")
    lichen = mnode(nt, "MULTIPLY", ramp_value(nt, lichen_n, 0.58, 0.68), plate)
    col = mix(nt, col, (0.20, 0.215, 0.15), mnode(nt, "MULTIPLY", lichen, 0.65))
    col = mix(nt, col, (0.022, 0.017, 0.013), fur)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(mnode(nt, "ADD", 0.80, mnode(nt, "MULTIPLY", fur, 0.15)), bsdf.inputs["Roughness"])
    bsdf.inputs["Metallic"].default_value = 0.0
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = 1.0
    b.inputs["Distance"].default_value = 0.012
    nt.links.new(height, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])
    em = next(s for s in bsdf.inputs if s.name == "Emission Color")
    hc = nt.nodes.new("ShaderNodeCombineColor")
    for k in ("Red", "Green", "Blue"):
        nt.links.new(height, hc.inputs[k])
    nt.links.new(hc.outputs["Color"], em)
    bsdf.inputs["Emission Strength"].default_value = 1.0
    return m


def ramp_value(nt, fac, a, b):
    r = ramp(nt, fac, [(a, 0.0), (b, 1.0)])
    s = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(r, s.inputs["Color"])
    return s.outputs["Red"]


def bake_bark(res=1024, name="Bark", **look):
    """T_<name>_{BC,N,ORM}.png: the seamless bark tile (look = bark_material's parameters)."""
    import bake_maps
    me = bpy.data.meshes.new("BarkTile")
    me.from_pydata([(0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)], [], [(0, 1, 2, 3)])
    uv = me.uv_layers.new(name="UVMap")
    for li, (u, v) in zip(range(4), ((0, 0), (1, 0), (1, 1), (0, 1))):
        uv.data[li].uv = (u, v)
    ob = bpy.data.objects.new("BarkTile", me)
    bpy.context.scene.collection.objects.link(ob)
    me.materials.append(bark_material(**look))
    r = bake_maps.run(low="BarkTile", maps=["basecolor", "roughness", "normal", "emit"], res=res, samples=16,
                      margin_px=0, out=TEX, name=name)
    print("BARK", r)
    # ORM: occlusion from the height (deep furrows dark), roughness as baked
    def px(path):
        im = bpy.data.images.load(path)
        a = np.array(im.pixels[:], np.float32).reshape(res, res, 4)
        bpy.data.images.remove(im)
        return a
    h = px(r["maps"]["emit"])[..., 0]
    rough = px(r["maps"]["roughness"])[..., 0]
    orm = np.stack([np.clip(0.35 + 0.65 * h, 0, 1), rough, np.zeros_like(h), np.ones_like(h)], -1)
    img = bpy.data.images.new(f"T_{name}_ORM", res, res, alpha=False, is_data=True)
    img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(orm.ravel())
    img.filepath_raw, img.file_format = os.path.join(TEX, f"T_{name}_ORM.png"), "PNG"
    img.save()
    bpy.data.objects.remove(ob, do_unlink=True)


# ---------------------------------------------------------------- tree structure
class Limb:
    def __init__(self):
        self.P, self.R = [], []

    def at(self, u):
        f = u * (len(self.P) - 1)
        i = min(int(f), len(self.P) - 2)
        return self.P[i].lerp(self.P[i + 1], f - i)

    def radius(self, u):
        f = u * (len(self.R) - 1)
        i = min(int(f), len(self.R) - 2)
        return self.R[i] + (self.R[i + 1] - self.R[i]) * (f - i)

    def dir(self, u):
        f = u * (len(self.P) - 1)
        i = min(int(f), len(self.P) - 2)
        return (self.P[i + 1] - self.P[i]).normalized()


def rand_dir(rnd):
    while True:
        v = Vector((rnd.uniform(-1, 1), rnd.uniform(-1, 1), rnd.uniform(-1, 1)))
        if 0.01 < v.length <= 1:
            return v.normalized()


def grow(rnd, start, direction, length, r0, r1, rows, bend_up, wobble):
    l = Limb()
    p, d = Vector(start), Vector(direction).normalized()
    step = length / (rows - 1)
    for i in range(rows):
        u = i / (rows - 1)
        l.P.append(p.copy())
        l.R.append(r0 + (r1 - r0) * u ** 0.8)
        d = (d + Vector((0, 0, bend_up)) + rand_dir(rnd) * wobble).normalized()
        p = p + d * step
    return l


def tube(bm, uv_layer, limb, sides, shape=None, v0=0.0, stride=1):
    """Ring per point (parallel-transported frame), a seam column for the UV wrap; u = whole tiles round, v in metres."""
    rows = list(range(0, len(limb.P), stride))
    if rows[-1] != len(limb.P) - 1:
        rows.append(len(limb.P) - 1)
    tiles_u = max(1, round(2 * math.pi * limb.R[0] / TILE))
    d0 = limb.dir(0.0)
    n = d0.cross(Vector((1, 0, 0)))
    if n.length < 1e-3:
        n = d0.cross(Vector((0, 1, 0)))
    n.normalize()
    rings, vs = [], []
    v = v0
    prev = None
    for ri, i in enumerate(rows):
        d = limb.dir(min(i / (len(limb.P) - 1), 1.0))
        n = (n - d * n.dot(d)).normalized()
        b = d.cross(n)
        if prev is not None:
            v += (limb.P[i] - limb.P[prev]).length / TILE
        prev = i
        ring = []
        for j in range(sides + 1):
            a = 2 * math.pi * (j % sides) / sides
            r = limb.R[i] * (shape(i, a) if shape else 1.0)
            ring.append(bm.verts.new(limb.P[i] + (n * math.cos(a) + b * math.sin(a)) * r))
        rings.append(ring)
        vs.append(v)
    for k in range(len(rings) - 1):
        for j in range(sides):
            f = bm.faces.new((rings[k][j], rings[k][j + 1], rings[k + 1][j + 1], rings[k + 1][j]))
            for loop, (uu, vv) in zip(f.loops, ((j / sides, vs[k]), ((j + 1) / sides, vs[k]),
                                                 ((j + 1) / sides, vs[k + 1]), (j / sides, vs[k + 1]))):
                loop[uv_layer].uv = (uu * tiles_u, vv)
    return v


def build_structure(v):
    rnd = random.Random(1000 + v * 7919)
    r0 = 0.30 + v * 0.015
    fork = rnd.uniform(1.75, 2.15)
    lean = Vector((rnd.uniform(-0.1, 0.1), rnd.uniform(-0.1, 0.1), 1.0))
    trunk = grow(rnd, (0, 0, -0.35), lean, fork + 0.35 + 0.6, r0, r0 * 0.5, 12, 0.0, 0.035)
    fork_pt = trunk.at((fork + 0.35) / (fork + 0.95))
    limbs, branches = [], []
    count = 3 + v % 2
    az0 = rnd.uniform(0, 2 * math.pi)
    for k in range(count):
        az = az0 + k * 2 * math.pi / count + rnd.uniform(-0.3, 0.3)
        tilt = math.radians(rnd.uniform(46, 64))
        d = Vector((math.cos(az) * math.sin(tilt), math.sin(az) * math.sin(tilt), math.cos(tilt)))
        limb = grow(rnd, fork_pt - Vector((0, 0, 0.3)), d, rnd.uniform(3.0, 3.8), r0 * 0.55, 0.03, 9, 0.045, 0.07)
        limbs.append(limb)
        for j, u in enumerate((0.32, 0.5, 0.68, 0.84)):
            side = limb.dir(u).cross(Vector((0, 0, 1)))
            side = (side if side.length > 1e-3 else Vector((1, 0, 0))).normalized() * (1 if j % 2 == 0 else -1)
            bd = (limb.dir(u) * 0.55 + side * 0.75 + Vector((0, 0, 0.35))).normalized()
            branches.append(grow(rnd, limb.at(u), bd, rnd.uniform(1.3, 2.0) * (1.1 - u * 0.3), limb.radius(u) * 0.6,
                                 0.014, 6, 0.08, 0.12))
    leader = grow(rnd, trunk.P[-1] - Vector((0, 0, 0.35)), Vector((rnd.uniform(-0.2, 0.2), rnd.uniform(-0.2, 0.2), 1)),
                  rnd.uniform(1.3, 1.7), r0 * 0.42, 0.03, 6, 0.0, 0.08)
    limbs.append(leader)
    for u in (0.45, 0.75):
        side = rand_dir(rnd)
        side.z = abs(side.z) * 0.5
        branches.append(grow(rnd, leader.at(u), (side + Vector((0, 0, 0.6))).normalized(), rnd.uniform(0.8, 1.1),
                             leader.radius(u) * 0.6, 0.014, 5, 0.08, 0.1))
    return rnd, r0, trunk, limbs, branches


def build_wood(name, rnd, r0, trunk, limbs, branches, far=False):
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new("UVMap")
    phase = rnd.uniform(0, 6.28)

    def trunk_shape(i, a):
        z = trunk.P[i].z
        flare = math.exp(-max(0.0, z + 0.15) / 0.28)
        lobes = 1 + 0.32 * flare * max(0.0, math.cos(a * 5 + phase)) ** 2
        return (1 + 0.42 * flare) * lobes * (1 + 0.04 * math.sin(a * 11 + i * 0.7))

    if far:
        tube(bm, uvl, trunk, 6, trunk_shape, stride=2)
        for l in limbs:
            tube(bm, uvl, l, 4, stride=2)
    else:
        tube(bm, uvl, trunk, 18, trunk_shape)
        for l in limbs:
            tube(bm, uvl, l, 9)
        for l in branches:
            tube(bm, uvl, l, 5)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.shade_smooth()
    return me


def crown_cards(rnd, limbs, branches, far=False):
    """Leaf cards: (centre, growth dir, side dir, size, atlas cell, flip)."""
    anchors = []
    for l in limbs:
        for u, r in ((0.42, 0.9), (0.6, 1.0), (0.8, 1.05), (1.0, 1.1)):
            anchors.append((l.at(u), r, True))
    for l in branches:
        anchors.append((l.at(0.55), 0.75, False))
        anchors.append((l.P[-1], 0.85, True))
    pts = [a[0] for a in anchors]
    centre = sum(pts, Vector()) / len(pts)
    radii = Vector((max(abs(p.x - centre.x) for p in pts) + 0.9, max(abs(p.y - centre.y) for p in pts) + 0.9,
                    max(abs(p.z - centre.z) for p in pts) + 0.8))
    # round the silhouette: a shell of clumps over the upper crown (it was a fan of limbs with a hollow top) and a few inside
    centre = centre + Vector((0, 0, 0.35))
    radii = Vector((radii.x * 0.92, radii.y * 0.92, max(radii.z, 0.62 * max(radii.x, radii.y))))
    golden = math.pi * (3 - math.sqrt(5))
    shell = 13 if far else 20
    for i in range(shell):
        z = 1 - 1.3 * (i + 0.5) / shell          # from the top down to below the equator
        rr = math.sqrt(max(0.0, 1 - z * z))
        d = Vector((math.cos(i * golden) * rr, math.sin(i * golden) * rr, z))
        anchors.append((centre + Vector((d.x * radii.x, d.y * radii.y, d.z * radii.z)) * rnd.uniform(0.62, 0.8), 1.0, True))
    for _ in range(6):
        d = rand_dir(rnd)
        anchors.append((centre + Vector((d.x * radii.x, d.y * radii.y, d.z * radii.z)) * 0.35, 1.0, False))
    cards = []
    for p, r, outer in anchors:
        n = (3 if outer else 2) if far else (7 if outer else 5)
        for _ in range(n):
            c = p + rand_dir(rnd) * r * rnd.uniform(0.0, 0.65)
            rel = c - centre
            o = Vector((rel.x / radii.x, rel.y / radii.y, rel.z / radii.z))
            o = o.normalized() if o.length > 1e-3 else Vector((0, 0, 1))
            g = (o * 0.7 + rand_dir(rnd) * 0.5 + Vector((0, 0, 0.3))).normalized()
            q = (rand_dir(rnd) + o * 0.3).normalized()
            side = g.cross(q)
            if side.length < 1e-3:
                continue
            side.normalize()
            size = rnd.uniform(1.3, 1.85) * r * (1.5 if far else 1.0)
            cards.append((c, g, side, size, rnd.randrange(4), rnd.random() < 0.5))
    return cards, centre, radii


def build_crown(name, cards, centre, radii, rnd):
    verts, faces, uvs, cols, nrms = [], [], [], [], []
    zs = [c[0].z for c in cards]
    zmin, zmax = min(zs), max(zs)
    for c, g, side, size, cell, flip in cards:
        base = c - g * size * 0.42
        u0, v0 = (cell % 2) * 0.5, 0.5 - (cell // 2) * 0.5
        corners = [(base - side * size / 2, (0, 0)), (base + side * size / 2, (1, 0)),
                   (base + side * size / 2 + g * size, (1, 1)), (base - side * size / 2 + g * size, (0, 1))]
        rel = c - centre
        depth = Vector((rel.x / radii.x, rel.y / radii.y, rel.z / radii.z)).length
        shade = (0.45 + 0.55 * min(1.0, max(0.0, (depth - 0.15) / 0.8))) * (0.84 + 0.16 * (c.z - zmin) / max(zmax - zmin, 1e-3))
        shade *= rnd.uniform(0.92, 1.08)
        tint = Vector((rnd.uniform(0.96, 1.04), 1.0, rnd.uniform(0.94, 1.04)))
        k = len(verts)
        for p, (cu, cv) in corners:
            verts.append(p)
            if flip:
                cu = 1 - cu
            uvs.append((u0 + 0.5 * (0.02 + 0.96 * cu), v0 + 0.5 * (0.02 + 0.96 * cv)))
            pr = p - centre
            nn = Vector((pr.x / radii.x, pr.y / radii.y, pr.z / radii.z)).normalized() + Vector((0, 0, 0.3))
            nrms.append(nn.normalized())
            s = shade * (0.82 if cv == 0 else 1.0)  # the twig end lies deeper in the crown
            cols.append((min(1, s * tint.x), min(1, s * tint.y), min(1, s * tint.z), 1.0))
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


# ---------------------------------------------------------------- materials for the look in Blender
def tex_node(nt, name, data):
    n = nt.nodes.new("ShaderNodeTexImage")
    n.image = bpy.data.images.load(os.path.join(TEX, name), check_existing=True)
    n.image.colorspace_settings.name = "Non-Color" if data else "sRGB"
    return n


def bark_preview(name="Bark"):
    m = bpy.data.materials.new("S_Bark")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bc, orm, nrm = tex_node(nt, f"T_{name}_BC.png", False), tex_node(nt, f"T_{name}_ORM.png", True), tex_node(nt, f"T_{name}_N.png", True)
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sep.inputs["Color"])
    nt.links.new(sep.outputs["Green"], bsdf.inputs["Roughness"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def leaves_preview():
    m = bpy.data.materials.new("S_Leaves")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bc = tex_node(nt, "T_Leaves_BC.png", False)
    bc.image.alpha_mode = "STRAIGHT"
    vc = nt.nodes.new("ShaderNodeVertexColor")
    vc.layer_name = "Col"
    nt.links.new(mix(nt, bc.outputs["Color"], vc.outputs["Color"], 1.0, "MULTIPLY"), bsdf.inputs["Base Color"])
    nt.links.new(bc.outputs["Alpha"], bsdf.inputs["Alpha"])
    bsdf.inputs["Roughness"].default_value = 0.6
    tr = next((s for s in bsdf.inputs if s.name == "Transmission Weight"), None)
    if tr is not None:
        tr.default_value = 0.15
    return m


def main():
    wipe()
    if "--no-bark" not in argv:
        bake_bark()
    bark, leaves = bark_preview(), leaves_preview()
    coll = bpy.data.collections.new("Trees")
    bpy.context.scene.collection.children.link(coll)
    stats = []
    roots = []
    for v in range(VARIANTS):
        rnd, r0, trunk, limbs, branches = build_structure(v)
        x = v * 9.0
        for kind in ("Tree", "Crown"):
            root = bpy.data.objects.new(f"Broadleaf{kind}{v}", None)
            root.location = (x, 0, 0)
            coll.objects.link(root)
            roots.append(root)
            if kind == "Tree":
                near = build_wood(f"Broadleaf{kind}{v}_Body", rnd, r0, trunk, limbs, branches)
                far = build_wood(f"Broadleaf{kind}{v}_Far", rnd, r0, trunk, limbs, branches, far=True)
                mat = bark
            else:
                crng = random.Random(77 + v)
                cards, centre, radii = crown_cards(crng, limbs, branches)
                near = build_crown(f"Broadleaf{kind}{v}_Body", cards, centre, radii, crng)
                fcards, _, _ = crown_cards(random.Random(99 + v), limbs, branches, far=True)
                far = build_crown(f"Broadleaf{kind}{v}_Far", fcards, centre, radii, crng)
                mat = leaves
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
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "BroadleafTree.blend"))
    if "--no-export" not in argv:
        import export_asset
        out = os.path.join(PROJECT, "Assets", "Models", "Plants", "x.fbx")
        res = export_asset.run(preset="unity", objects=[r.name for r in roots], out=out, batch=True,
                               set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", [(os.path.basename(f["file"]), f["ok"]) for f in res["files"]], res["warnings"])


if __name__ == "__main__":  # (SpruceTree.py imports the helpers)
    main()
