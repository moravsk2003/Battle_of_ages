"""The ore rock (OrePebbleNode, docs/MODELS.md §4.4): a lump of ore-bearing stone with gold in it, high -> low baked.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/OreRock.py -- [--res 2048] [--samples 64] [--no-export]
Writes textures/T_OreRock_*.png, OreRock.blend, Assets/Models/Props/OreRock.fbx and OreRock_{BaseColor,Normal,ORM}.png.

The same frame as the code-built rock it replaces (OrePebbleNode.RockAt / RockSize): origin on the ground at its centre,
~1.25 m wide, ~1.1 m deep, its top ~0.56 m up, the foot 8 cm in the ground. What makes it ore and not a field stone:
  - a dark, iron-rich host rock (blue-grey, warm where it weathers), not the steppe boulders' pale granite;
  - two quartz veins cutting across it, milky white and standing a little proud (quartz weathers slower), flecked with gold;
  - rust (gossan) round the veins and running down the sides below them;
  - gold nuggets grown out of the veins where they cross the top: three big lumps and a few small ones, metallic in the
    ORM's blue channel, with dirt in their creases;
  - a second, smaller lump fused to its side, so it reads as an outcrop and not as an egg.
One mesh (rock + nuggets) per LOD: near ~1 200 tris, far ~230 (the big nuggets kept: gold is what tells it apart far off).
Blender axes: up = +Z, front = -Y; Unity = (-x, z, -y).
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
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers, skill paths)
import Rocks as rk  # noqa: E402  (mesh and bake helpers of the boulders)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
NAME = "OreRock"
TEX = rk.TEX
MODELS = rk.MODELS
BOX_LO, BOX_HI = Vector((-0.62, -0.55, -0.08)), Vector((0.62, 0.55, 0.56))  # the old rock's box (Blender axes)
ROCK_NEAR, ROCK_FAR = 900, 170
GOLD = (0.93, 0.6, 0.17)  # linear: native gold, a little dulled
SEED = Vector((3.7, 1.9, 5.3))
# The baked relief, softened: at full strength its steep folds read as black stripes under the game's sun and dark ground
NORMAL_SOFT = 0.65
BAKE_OFF = [(0.0, 0.0), (0.0, 3.0), (3.0, 0.0), (3.0, 3.0)]  # per bake part (near rock, near nuggets, far rock, far nuggets)

# veins: plane normal, offset, half-width (m); the second one shorter (a region noise ends it)
VEINS = [((0.62, 0.3, 0.72), 0.06, 0.02), ((-0.45, 0.8, 0.4), -0.05, 0.012)]


# ---------------------------------------------------------------- the rock
def lump(name, centre, radii, seed, subdiv=6):
    bm = bmesh.new()
    bmesh.ops.create_icosphere(bm, subdivisions=subdiv, radius=1.0)
    off = Vector((seed * 2.3, seed * 1.1, seed * 0.7))
    for v in bm.verts:
        d = v.co.normalized()
        f = 1.0 + 0.22 * noise.fractal(d * 1.4 + off, 0.5, 2.0, 3) + 0.03 * noise.noise(d * 4.0 + off)
        v.co = Vector((d.x * radii[0], d.y * radii[1], d.z * radii[2])) * f + Vector(centre)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


def vein_distance(p):
    """Signed distance (m) to each vein's warped plane at p (Blender object space), and its half-width there."""
    out = []
    for k, (n, c, w) in enumerate(VEINS):
        n = Vector(n).normalized()
        q = p + SEED * (k + 1)
        d = n.dot(p) - c + 0.07 * noise.noise(q * 1.8) + 0.018 * noise.noise(q * 7.0) + 0.004 * noise.noise(q * 30.0)
        # pinching and swelling along its run, broken off in places (a stripe of even width read as tape)
        width = w * max(0.0, 0.35 + 1.3 * (0.5 + 0.5 * noise.fractal(q * 5.0 + Vector((5.0, 0.0, 0.0)), 0.6, 2.0, 3)) - 0.3)
        if k == 1:  # the second vein peters out across the rock
            width *= max(0.0, min(1.0, (0.5 + noise.noise(q * 1.3 + Vector((0.0, 7.0, 0.0)))) * 1.6))
        out.append((d, width))
    return out


def ore_masks(co):
    """Per vertex: R = in a vein (0..1), G = rust halo round the veins and the stain running down below them."""
    vein = np.zeros(len(co))
    halo = np.zeros(len(co))
    for j, p in enumerate(co):
        pv = Vector(p)
        for d, w in vein_distance(pv):
            if w <= 1e-4:
                continue
            vein[j] = max(vein[j], float(np.clip((w - abs(d)) / (0.35 * w), 0.0, 1.0)))
            halo[j] = max(halo[j], float(np.clip(1.0 - abs(d) / (w + 0.1), 0.0, 1.0)) ** 1.5)
    return vein, halo


def run_down(co, src, falloff=0.22):
    """A stain carried down the sides: each vertex takes the strongest source above it within a narrow column."""
    out = src.copy()
    order = np.argsort(-co[:, 2])
    xy = co[:, :2]
    hot = np.where(src > 0.3)[0]
    if len(hot) == 0:
        return out
    hx, hz, hv = xy[hot], co[hot, 2], src[hot]
    for j in order:
        if co[j, 2] < -0.02:
            continue
        dx = np.linalg.norm(hx - xy[j], axis=1)
        above = (hz > co[j, 2]) & (dx < 0.03 + 0.08 * (hz - co[j, 2]))
        if np.any(above):
            drop = hz[above] - co[j, 2]
            out[j] = max(out[j], float(np.max(hv[above] * np.exp(-drop / falloff))) * 0.8)
    return out


def rock_high():
    rnd = random.Random(7)
    a = lump("OreRockHigh", (0.0, 0.03, 0.12), (0.56, 0.47, 0.4), 1)
    b = lump("OreRockSide", (0.43, -0.24, 0.02), (0.3, 0.27, 0.27), 2)
    c = lump("OreRockBack", (-0.3, 0.3, 0.0), (0.28, 0.24, 0.2), 3, 5)
    parts = (a, b, c)
    a = joined(parts, "OreRockHigh")
    for o in parts:
        bpy.data.objects.remove(o, do_unlink=True)
    a.name = "OreRockHigh"
    rm = a.modifiers.new("remesh", "REMESH")
    rm.mode, rm.voxel_size = "VOXEL", 0.0065
    # the lumps fused smoothly: deep folds between them baked into the normal map as black bands in the game's light
    sm = a.modifiers.new("fuse", "SMOOTH")
    sm.factor, sm.iterations = 0.8, 8
    rk.apply_mods(a)
    co = np.array([v.co[:] for v in a.data.vertices])
    co[:, 2] = np.maximum(co[:, 2], -0.12)  # a flat foot in the ground
    rk.write_co(a, co)
    size = float((co.max(0) - co.min(0)).max())
    # fracture planes: facets broken off the top and sides
    for _ in range(15):  # (26 small ones crumpled it like paper once decimated)
        z = rnd.uniform(-0.15, 0.95)
        ang = rnd.uniform(0, 2 * math.pi)
        n = np.array((math.cos(ang) * math.sqrt(1 - z * z), math.sin(ang) * math.sqrt(1 - z * z), z))
        d = co @ n
        h = d.max() - rnd.uniform(0.06, 0.18) * size * 0.5
        co -= np.maximum(0.0, d - h)[:, None] * n[None, :]
    rk.write_co(a, co)
    sm = a.modifiers.new("smooth", "SMOOTH")
    sm.factor, sm.iterations = 0.5, 2
    rk.apply_mods(a)
    co = np.array([v.co[:] for v in a.data.vertices])
    nrm = np.array([v.normal[:] for v in a.data.vertices])
    # chips out of the ridges
    pt = rk.vertex_pointiness(a)
    ridge = np.where((pt > np.percentile(pt, 94)) & (co[:, 2] > 0.05))[0]
    for _ in range(8):
        if len(ridge) == 0:
            break
        i = ridge[rnd.randrange(len(ridge))]
        r = rnd.uniform(0.04, 0.1)
        dist = np.linalg.norm(co - co[i], axis=1)
        co -= nrm * ((np.clip(1 - (dist / r) ** 2, 0, None) ** 1.5) * rnd.uniform(0.15, 0.25) * r)[:, None]
    rk.write_co(a, co)
    sm = a.modifiers.new("smooth", "SMOOTH")
    sm.factor, sm.iterations = 0.3, 1
    rk.apply_mods(a)
    # into the old rock's box
    co = np.array([v.co[:] for v in a.data.vertices])
    lo, hi = co.min(0), co.max(0)
    co = (co - lo) / (hi - lo) * (np.array(BOX_HI) - np.array(BOX_LO)) + np.array(BOX_LO)
    rk.write_co(a, co)
    nrm = np.array([v.normal[:] for v in a.data.vertices])
    # weathering, and the quartz standing proud of the stone
    vein, halo = ore_masks(co)
    disp = np.empty(len(co))
    for j, p in enumerate(co):
        q = Vector(p) + SEED
        disp[j] = 0.01 * noise.fractal(q * 4.0, 0.55, 2.0, 4) + 0.0025 * noise.noise(q * 30.0)
    disp += 0.006 * vein
    co += nrm * disp[:, None]
    rk.write_co(a, co)
    stain = run_down(co, halo)
    attr = a.data.color_attributes.new("ore", "FLOAT_COLOR", "POINT")
    cols = np.zeros((len(co), 4), np.float32)
    cols[:, 0], cols[:, 1], cols[:, 2], cols[:, 3] = vein, np.maximum(halo, stain), stain, 1.0
    attr.data.foreach_set("color", cols.ravel())
    a.data.shade_smooth()
    return a, vein


# ---------------------------------------------------------------- the nuggets
def nugget(name, centre, radius, up, seed):
    rnd = random.Random(seed)
    bm = bmesh.new()
    bmesh.ops.create_icosphere(bm, subdivisions=4, radius=1.0)
    off = Vector((seed * 1.7, seed * 0.3, seed * 2.9))
    stretch = Vector((1.0, rnd.uniform(0.7, 0.9), rnd.uniform(0.55, 0.7)))
    for v in bm.verts:
        d = v.co.normalized()
        f = 1.0 + 0.3 * noise.fractal(d * 1.6 + off, 0.55, 2.0, 3) + 0.07 * noise.noise(d * 6.0 + off)
        v.co = Vector((d.x * stretch.x, d.y * stretch.y, d.z * stretch.z)) * f
    # a few facets: hackly, not a pebble
    for _ in range(5):
        z = rnd.uniform(-0.2, 0.9)
        ang = rnd.uniform(0, 2 * math.pi)
        n = Vector((math.cos(ang) * math.sqrt(1 - z * z), math.sin(ang) * math.sqrt(1 - z * z), z))
        h = max(v.co.dot(n) for v in bm.verts) - rnd.uniform(0.12, 0.3)
        for v in bm.verts:
            over = v.co.dot(n) - h
            if over > 0:
                v.co -= n * over
    bmesh.ops.smooth_vert(bm, verts=list(bm.verts), factor=0.3, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    for v in bm.verts:  # pitting
        v.co += v.co.normalized() * 0.012 * noise.noise(v.co * 9.0 + off)
    # its flat side down onto the rock (local Z to the surface normal), turned at random about it
    turn = Vector((0, 0, 1)).rotation_difference(Vector(up)).to_matrix().to_4x4() @ Matrix.Rotation(rnd.uniform(0, 6.3), 4, "Z")
    bm.transform(Matrix.Translation(Vector(centre)) @ turn @ Matrix.Scale(radius, 4))
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.shade_smooth()
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


def place_nuggets(rock, vein):
    """Where the veins come out on the upper faces: the big ones well apart, the small ones beside them."""
    co = np.array([v.co[:] for v in rock.data.vertices])
    nrm = np.array([v.normal[:] for v in rock.data.vertices])
    ok = np.where((vein > 0.5) & (nrm[:, 2] > 0.25) & (co[:, 2] > 0.12))[0]
    rnd = random.Random(19)
    sizes = [0.1, 0.082, 0.07, 0.045, 0.04, 0.034, 0.03]
    picked = []
    for k, r in enumerate(sizes):
        best, best_score = None, -1e9
        for _ in range(400):
            i = ok[rnd.randrange(len(ok))]
            gap = min((np.linalg.norm(co[i] - co[j]) - (r + rs) * (1.6 if k < 3 else 1.1) for j, rs in picked), default=1.0)
            if gap < 0:
                continue
            # the big ones high and apart, the small ones close to a big one
            near_big = min((np.linalg.norm(co[i] - co[j]) for j, _ in picked[:3]), default=0.0)
            score = co[i, 2] * (2.0 if k < 3 else 0.5) + (gap if k < 3 else -near_big)
            if score > best_score:
                best, best_score = i, score
        if best is None:
            continue
        picked.append((best, r))
    obs = []
    for k, (i, r) in enumerate(picked):
        centre = Vector(co[i]) + Vector(nrm[i]) * (r * 0.05)  # sunk half into the stone (higher, its foot baked the quartz under it)
        obs.append(nugget(f"OreNuggetHigh{k}", centre, r, nrm[i], 40 + k))
    return obs


# ---------------------------------------------------------------- materials (baked)
def attr_node(nt):
    n = nt.nodes.new("ShaderNodeAttribute")
    n.attribute_name = "ore"
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(n.outputs["Color"], sep.inputs["Color"])
    return sep.outputs["Red"], sep.outputs["Green"], sep.outputs["Blue"]


def rock_material():
    m = bpy.data.materials.new("M_OreRockHigh")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    P = rk.vmath(nt, "ADD", tc.outputs["Object"], tuple(SEED))
    zsep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(tc.outputs["Object"], zsep.inputs[0])
    Z = zsep.outputs["Z"]
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    nsep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(geo.outputs["Normal"], nsep.inputs[0])
    nz = nsep.outputs["Z"]
    ao = nt.nodes.new("ShaderNodeAmbientOcclusion")
    ao.inputs["Distance"].default_value = 0.08
    ao.samples = 16
    ao.only_local = True
    cavity = rk.inv(nt, bt.ramp_value(nt, ao.outputs["AO"], 0.35, 0.95))
    edge = bt.ramp_value(nt, geo.outputs["Pointiness"], 0.515, 0.6)
    vein, halo, stain = attr_node(nt)
    mul, inv, mix, rv = rk.mul, rk.inv, bt.mix, bt.ramp_value

    # host rock: dark blue-grey, warm brown where it weathers, fine dark grain with glinting mica
    clouds = rk.tex_noise(nt, P, 2.6, 4.0, 0.6).outputs["Fac"]
    col = mix(nt, (0.085, 0.088, 0.095), (0.15, 0.145, 0.14), rv(nt, clouds, 0.36, 0.66))
    warm = rk.tex_noise(nt, P, 5.0, 3.0).outputs["Fac"]
    col = mix(nt, col, (0.2, 0.15, 0.1), mul(nt, rv(nt, warm, 0.52, 0.72), 0.45))
    grain = rk.tex_voronoi(nt, P, 220.0)
    gsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(grain.outputs["Color"], gsep.inputs["Color"])
    col = mix(nt, col, bt.ramp(nt, gsep.outputs["Red"], [(0.0, 0.6), (0.5, 1.0), (0.9, 1.0), (1.0, 1.7)]), 1.0, "MULTIPLY")
    # layering: faint bands (it is a metamorphic rock), a few thin dark cracks
    bmap = nt.nodes.new("ShaderNodeMapping")
    bmap.inputs["Rotation"].default_value = (0.5, 0.9, 0.2)
    bmap.inputs["Scale"].default_value = (0.4, 0.4, 9.0)
    nt.links.new(P, bmap.inputs["Vector"])
    bands = rk.tex_noise(nt, bmap.outputs["Vector"], 1.5, 2.0).outputs["Fac"]
    col = mix(nt, col, mix(nt, col, (1.25, 1.22, 1.18), 1.0, "MULTIPLY"), mul(nt, rv(nt, bands, 0.55, 0.65), 0.6))
    wn = rk.tex_noise(nt, P, 3.0, 2.0)
    wv = rk.vmath(nt, "SUBTRACT", wn.outputs["Color"], (0.5, 0.5, 0.5))
    sc = nt.nodes.new("ShaderNodeVectorMath")
    sc.operation = "SCALE"
    nt.links.new(wv, sc.inputs[0])
    sc.inputs["Scale"].default_value = 0.25
    cv = rk.tex_voronoi(nt, rk.vmath(nt, "ADD", P, sc.outputs["Vector"]), 4.5, "DISTANCE_TO_EDGE")
    crack = mul(nt, inv(nt, rv(nt, cv.outputs["Distance"], 0.0, 0.012)), rv(nt, rk.tex_noise(nt, P, 2.0, 2.0).outputs["Fac"], 0.45, 0.58))
    col = mix(nt, col, mix(nt, col, (1.35, 1.3, 1.22), 1.0, "MULTIPLY"), mul(nt, edge, 0.75))  # worn ridges
    col = mix(nt, col, mix(nt, col, (0.35, 0.33, 0.32), 1.0, "MULTIPLY"), mul(nt, crack, 0.8))
    col = mix(nt, col, mix(nt, col, (0.5, 0.46, 0.42), 1.0, "MULTIPLY"), mul(nt, cavity, 0.35))  # (the ORM AO darkens them too)

    # gossan: the iron in the rock rusted out round the veins, orange to dark brown, blotchy, running down below them
    blot = rk.tex_noise(nt, P, 7.0, 4.0, 0.65).outputs["Fac"]
    rust_amt = mul(nt, bt.mnode(nt, "ADD", mul(nt, halo, 1.0), mul(nt, bt.mnode(nt, "SUBTRACT", blot, 0.5), 0.9)), 1.0)
    rust_amt = rv(nt, rust_amt, 0.25, 0.75)
    rcol = mix(nt, (0.2, 0.075, 0.025), (0.42, 0.17, 0.045), rv(nt, rk.tex_noise(nt, P, 18.0, 3.0).outputs["Fac"], 0.4, 0.65))
    rcol = mix(nt, rcol, (0.09, 0.045, 0.025), mul(nt, rv(nt, stain, 0.1, 0.6), 0.5))  # older, darker down the streaks
    smap = nt.nodes.new("ShaderNodeMapping")
    smap.inputs["Scale"].default_value = (14.0, 14.0, 0.8)
    nt.links.new(P, smap.inputs["Vector"])
    streak = rv(nt, rk.tex_noise(nt, smap.outputs["Vector"], 2.0, 3.0).outputs["Fac"], 0.45, 0.62)
    rust_amt = bt.mnode(nt, "MAXIMUM", rust_amt, mul(nt, mul(nt, stain, streak), 0.85))
    col = mix(nt, col, rcol, mul(nt, rust_amt, 0.85))

    # quartz veins: milky white, a little grey and rust-stained at their edges, gold specks in them
    qn = rk.tex_noise(nt, P, 30.0, 3.0).outputs["Fac"]
    qcol = mix(nt, (0.46, 0.46, 0.44), (0.68, 0.66, 0.61), rv(nt, qn, 0.35, 0.7))  # milky, greyish: not paint
    qcol = mix(nt, qcol, (0.5, 0.3, 0.14), mul(nt, rv(nt, rk.tex_noise(nt, P, 12.0, 3.0).outputs["Fac"], 0.55, 0.72), 0.6))
    vmask = mul(nt, rv(nt, vein, 0.05, 0.75), bt.mnode(nt, "ADD", 0.7, mul(nt, rv(nt, rk.tex_noise(nt, P, 14.0, 3.0).outputs["Fac"], 0.4, 0.6), 0.3)))
    col = mix(nt, col, qcol, vmask)
    fv = rk.tex_voronoi(nt, P, 70.0, "F1", 1.0)
    fsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(fv.outputs["Color"], fsep.inputs["Color"])
    speck = mul(nt, inv(nt, rv(nt, fv.outputs["Distance"], 0.12, 0.2)), rv(nt, fsep.outputs["Red"], 0.55, 0.6))
    speck = mul(nt, speck, rv(nt, vein, 0.4, 0.8))
    col = mix(nt, col, GOLD, speck)

    # a little lichen on the upper faces away from the rust, earth up from the ground line, dust on top
    lv = rk.tex_voronoi(nt, P, 16.0, "F1", 0.9)
    lsep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(lv.outputs["Color"], lsep.inputs["Color"])
    rosette = inv(nt, rv(nt, bt.mnode(nt, "ADD", lv.outputs["Distance"], mul(nt, rk.tex_noise(nt, P, 60.0, 3.0).outputs["Fac"], 0.12)), 0.15, 0.25))
    lichen = mul(nt, mul(nt, rosette, rv(nt, lsep.outputs["Red"], 0.75, 0.78)), mul(nt, rv(nt, nz, 0.0, 0.5), inv(nt, bt.mnode(nt, "MAXIMUM", rust_amt, vmask))))
    col = mix(nt, col, (0.36, 0.37, 0.27), mul(nt, lichen, 0.75))
    splash = rk.tex_noise(nt, P, 9.0, 4.0, 0.65).outputs["Fac"]
    gz = bt.mnode(nt, "ADD", Z, mul(nt, bt.mnode(nt, "SUBTRACT", splash, 0.5), 0.08))
    earth = inv(nt, rv(nt, gz, 0.0, 0.09))
    ecol = mix(nt, (0.12, 0.092, 0.062), (0.2, 0.165, 0.118), rv(nt, rk.tex_noise(nt, P, 20.0, 3.0).outputs["Fac"], 0.4, 0.65))
    col = mix(nt, col, (0.3, 0.27, 0.22), mul(nt, mul(nt, rv(nt, nz, 0.4, 0.85), inv(nt, vmask)), 0.25))
    col = mix(nt, col, ecol, earth)
    nt.links.new(col, bsdf.inputs["Base Color"])

    # roughness: stone matt, quartz glassy, rust and earth duller; metal only in the specks
    rough = bt.mnode(nt, "ADD", 0.78, mul(nt, edge, -0.1))
    rough = mix(nt, rough, (0.4, 0.4, 0.4), vmask)
    rough = mix(nt, rough, (0.35, 0.35, 0.35), speck)
    rough = bt.mnode(nt, "MAXIMUM", rough, mul(nt, bt.mnode(nt, "MAXIMUM", earth, rust_amt), 0.88))
    nt.links.new(rough, bsdf.inputs["Roughness"])
    nt.links.new(speck, bsdf.inputs["Metallic"])

    # relief: grain, cracks cut in, rust crust, the quartz's sugary surface
    h = mul(nt, gsep.outputs["Red"], 0.22)
    h = bt.mnode(nt, "SUBTRACT", h, mul(nt, crack, 1.2))
    h = bt.mnode(nt, "ADD", h, mul(nt, mul(nt, rust_amt, blot), 0.4))
    h = bt.mnode(nt, "ADD", h, mul(nt, vmask, mul(nt, qn, 0.5)))
    h = bt.mnode(nt, "ADD", h, mul(nt, speck, 0.4))
    bump = nt.nodes.new("ShaderNodeBump")
    bump.inputs["Strength"].default_value = 0.5
    bump.inputs["Distance"].default_value = 0.004
    nt.links.new(h, bump.inputs["Height"])
    nt.links.new(bump.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def gold_material():
    m = bpy.data.materials.new("M_GoldHigh")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    P = rk.vmath(nt, "ADD", tc.outputs["Object"], (1.3, 7.1, 2.2))
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    ao = nt.nodes.new("ShaderNodeAmbientOcclusion")
    ao.inputs["Distance"].default_value = 0.03
    ao.samples = 16
    crease = rk.inv(nt, bt.ramp_value(nt, ao.outputs["AO"], 0.4, 0.95))  # 1 deep in a crease (or where it meets the stone)
    edge = bt.ramp_value(nt, geo.outputs["Pointiness"], 0.52, 0.6)
    mul, inv, mix, rv = rk.mul, rk.inv, bt.mix, bt.ramp_value
    tone = rk.tex_noise(nt, P, 7.0, 2.0).outputs["Fac"]
    col = mix(nt, (0.78, 0.46, 0.1), (1.0, 0.7, 0.24), rv(nt, tone, 0.3, 0.7))
    col = mix(nt, col, (1.0, 0.82, 0.42), mul(nt, edge, 0.8))  # rubbed bright on the bumps
    # dirt only deep in the creases (an AO-and-noise dirt mottled it like camouflage foil; the ORM's AO darkens the rest)
    dirt = mul(nt, rv(nt, crease, 0.6, 0.95), 0.7)
    col = mix(nt, col, (0.12, 0.075, 0.035), dirt)
    nt.links.new(col, bsdf.inputs["Base Color"])
    # Not fully metallic: the game has no reflection probe, and pure metal mirrored the olive ground in camouflage patches
    nt.links.new(mul(nt, inv(nt, mul(nt, dirt, 0.85)), 0.6), bsdf.inputs["Metallic"])
    pits = rk.tex_voronoi(nt, P, 90.0)
    rough = bt.mnode(nt, "ADD", mul(nt, tone, 0.2), 0.2)
    rough = mix(nt, rough, (0.15, 0.15, 0.15), edge)
    rough = mix(nt, rough, (0.85, 0.85, 0.85), dirt)
    nt.links.new(rough, bsdf.inputs["Roughness"])
    h = bt.mnode(nt, "ADD", mul(nt, pits.outputs["Distance"], 0.6), mul(nt, tone, 0.3))
    bump = nt.nodes.new("ShaderNodeBump")
    bump.inputs["Strength"].default_value = 0.25
    bump.inputs["Distance"].default_value = 0.002
    nt.links.new(h, bump.inputs["Height"])
    nt.links.new(bump.outputs["Normal"], bsdf.inputs["Normal"])
    return m


# ---------------------------------------------------------------- bake helpers
def bake_ao(highs, kw):
    """AO of the high models (all of them: the nuggets darken the stone at their feet) through an emission, then packed with
    the baked roughness and metallic into T_OreRock_ORM."""
    import bake_maps
    undo, seen = [], set()
    for h in highs:
        mat = h.active_material
        if mat.name in seen:
            continue
        seen.add(mat.name)
        nt = mat.node_tree
        out = next(n for n in nt.nodes if n.type == "OUTPUT_MATERIAL")
        prev = out.inputs["Surface"].links[0].from_socket
        ao = nt.nodes.new("ShaderNodeAmbientOcclusion")
        ao.only_local, ao.samples = False, 32
        ao.inputs["Distance"].default_value = 0.12
        em = nt.nodes.new("ShaderNodeEmission")
        nt.links.new(ao.outputs["AO"], em.inputs["Color"])
        nt.links.new(em.outputs["Emission"], out.inputs["Surface"])
        undo.append((nt, out, prev, ao, em))
    bake_maps.run(maps=["emit"], **kw)
    for nt, out, prev, ao, em in undo:
        nt.nodes.remove(ao)
        nt.nodes.remove(em)
        nt.links.new(prev, out.inputs["Surface"])
    imgs = [bpy.data.images.load(os.path.join(TEX, f"T_{NAME}_{s}.png")) for s in ("E", "R", "M")]
    n = imgs[0].size[0] * imgs[0].size[1]
    ch = []
    for im in imgs:
        a = np.empty(n * 4, dtype=np.float32)
        im.pixels.foreach_get(a)
        ch.append(a.reshape(-1, 4)[:, 0])
    occ = np.where(ch[0] > 0.0, 0.5 + 0.5 * ch[0], 1.0)  # (0.3 + 0.7 left black smears in the game)
    orm = np.stack([occ, ch[1], ch[2], np.ones(n, np.float32)], -1).ravel()
    img = bpy.data.images.new(f"T_{NAME}_ORM", imgs[0].size[0], imgs[0].size[1], alpha=False, is_data=True)
    img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(orm)
    img.filepath_raw, img.file_format = os.path.join(TEX, f"T_{NAME}_ORM.png"), "PNG"
    img.save()


def fill_gaps():
    imgs = {s: bpy.data.images.load(os.path.join(TEX, f"T_{NAME}_{s}.png"), check_existing=False) for s in ("BC", "N", "ORM")}
    size = imgs["BC"].size[0]
    px = {}
    for s, im in imgs.items():
        a = np.empty(size * size * 4, dtype=np.float32)
        im.pixels.foreach_get(a)
        px[s] = a.reshape(size, size, 4)
    mask = (px["BC"][..., :3].max(-1) > 1.5 / 255).astype(np.float32)
    for s, im in imgs.items():
        rgb = rk.pushpull(px[s][..., :3], mask)
        if s == "N":
            v = rgb * 2 - 1
            v[..., :2] *= NORMAL_SOFT
            rgb = v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-6) * 0.5 + 0.5
        im.pixels.foreach_set(np.concatenate([rgb, np.ones((size, size, 1), np.float32)], -1).ravel())
        im.filepath_raw, im.file_format = os.path.join(TEX, f"T_{NAME}_{s}.png"), "PNG"
        im.save()
        bpy.data.images.remove(im)
    print("FILLED", round(float(1 - mask.mean()), 3), "of the atlas was gaps")


def preview_material():
    m = bpy.data.materials.new("S_Stone")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    bc, orm, nrm = (rk.tex_image(nt, f"T_{NAME}_{s}.png", d) for s, d in (("BC", False), ("ORM", True), ("N", True)))
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    nt.links.new(sp.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sp.outputs["Blue"], bsdf.inputs["Metallic"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def joined(obs, name):
    bm = bmesh.new()
    for ob in obs:
        bm.from_mesh(ob.data)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(ob)
    return ob


# ---------------------------------------------------------------- main
def main():
    import bake_maps
    bt.wipe()
    os.makedirs(TEX, exist_ok=True)
    rock, vein = rock_high()
    rock.data.materials.append(rock_material())
    nuggets = place_nuggets(rock, vein)
    gold = gold_material()
    for ob in nuggets:
        ob.data.materials.append(gold)
    print("HIGH rock", len(rock.data.polygons), "faces;", len(nuggets), "nuggets")

    # game meshes: rock + every nugget near; rock + the three big nuggets far
    near_parts = [rk.decimated(rock, "RockNear", ROCK_NEAR)] + [rk.decimated(n, f"N{k}", 90 if k < 3 else 40) for k, n in enumerate(nuggets)]
    far_parts = [rk.decimated(rock, "RockFar", ROCK_FAR)] + [rk.decimated(n, f"F{k}", 18) for k, n in enumerate(nuggets[:3])]
    # Four parts baked apart (near rock, near nuggets, far rock, far nuggets), each over its own copy of its highs: in
    # place, the stone round a nugget's foot caught the gold (a gold skirt on the rock) and the nuggets' feet the quartz.
    groups = [(near_parts[:1], [rock]), (near_parts[1:], nuggets), (far_parts[:1], [rock]), (far_parts[1:], nuggets[:3])]
    lows, highs, copies = [], [], []
    for idx, (lo_obs, hi_obs) in enumerate(groups):
        off = Vector((BAKE_OFF[idx][0], BAKE_OFF[idx][1], 0.0))
        lo = joined(lo_obs, f"Part{idx}")
        lo.location = off
        lows.append(lo)
        for h in hi_obs:
            c = h.copy()
            c.data = h.data
            c.location = off
            bpy.context.scene.collection.objects.link(c)
            highs.append(c)
            copies.append(c)
    for ob in near_parts + far_parts:
        bpy.data.objects.remove(ob, do_unlink=True)
    for h in [rock] + nuggets:
        h.location.z = -50.0  # (the originals out of the way of the bake rays: their copies stand in)
    bpy.context.view_layer.update()
    atlas = rk.atlas_mesh(lows)
    atlas.data.set_sharp_from_angle(angle=math.radians(60))  # (38 deg, as the boulders, cut this lumpy rock into jags)
    rk.unwrap_atlas(atlas, {2, 3})
    atlas.data.materials.append(bpy.data.materials.new("S_OreRock_Bake"))
    for flag in ("visible_diffuse", "visible_glossy", "visible_transmission", "visible_volume_scatter", "visible_shadow"):
        setattr(atlas, flag, False)
    kw = dict(low=atlas.name, high=[h.name for h in highs], res=RES, samples=SAMPLES, margin_px=16, extrusion=0.06, out=TEX, name=NAME)
    res = bake_maps.run(maps=["normal", "basecolor", "roughness", "metallic"], **kw)
    print("BAKE", res["ok"], res.get("device"))
    bake_ao(highs, kw)
    fill_gaps()
    for h in [rock] + nuggets:
        h.location.z = 0.0
    for c in copies:
        bpy.data.objects.remove(c, do_unlink=True)
    for ob in lows:
        bpy.data.objects.remove(ob, do_unlink=True)
    # parts back together at the origin: 0 + 1 the body, 2 + 3 the far mesh
    bm = bmesh.new()
    bm.from_mesh(atlas.data)
    part = bm.faces.layers.int["part"]
    moved = set()
    for f in bm.faces:
        for v in f.verts:
            if v not in moved:
                moved.add(v)
                v.co.x -= BAKE_OFF[f[part]][0]
                v.co.y -= BAKE_OFF[f[part]][1]
        f[part] = f[part] // 2
    bm.to_mesh(atlas.data)
    bm.free()

    # the model: root at the origin, body and far mesh under it
    mat = preview_material()
    coll = bpy.data.collections.new("Game")
    bpy.context.scene.collection.children.link(coll)
    root = bpy.data.objects.new(NAME, None)
    coll.objects.link(root)
    for idx, suffix in ((0, "Body"), (1, "Far")):
        ob = rk.split_part(atlas, idx, f"{NAME}_{suffix}")
        if suffix == "Far":
            ob.hide_render = True
        ob.data.materials.append(mat)
        coll.objects.link(ob)
        ob.parent = root
        print("STATS", ob.name, rk.tris(ob))
    bpy.data.objects.remove(atlas, do_unlink=True)
    hc = bpy.data.collections.new("High")
    bpy.context.scene.collection.children.link(hc)
    for h in [rock] + nuggets:
        bpy.context.scene.collection.objects.unlink(h)
        hc.objects.link(h)
        h.hide_set(True)
        h.hide_render = True
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv:
        import export_asset
        res = export_asset.run(preset="unity", objects=[root.name], out=os.path.join(MODELS, "x.fbx"), batch=True,
                               set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", [(os.path.basename(f["file"]), f["ok"]) for f in res["files"]], res["warnings"])
        for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
            shutil.copyfile(os.path.join(TEX, f"T_{NAME}_{src}.png"), os.path.join(MODELS, f"{NAME}_{dst}.png"))


if __name__ == "__main__":
    main()
