"""The campfire's body (docs/MODELS.md §4.2), high -> low baked; the flames, sparks and light stay in CampfireModel.cs.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/Campfire.py -- [--res 2048] [--samples 64] [--no-export]
Writes textures/T_Campfire_*.png, Campfire.blend and Assets/Models/Props/Campfire.fbx (copy the BC / N / ORM maps next to
it as Campfire_BaseColor / _Normal / _ORM.png).
The same design and sizes as the code-built one (CampfireModel.Build), origin on the ground at the fire's centre:
  - a low bed of ash, radius ~0.72 m with a torn edge, 7 cm high in the middle, black charcoal and glowing embers at its heart;
  - eleven rough field stones on a ring of 0.76 m (0.28-0.4 m long, 0.16-0.27 m high), sooted on the side facing the fire;
  - six round logs (r 5-7 cm, 0.82-1 m) leaning together from feet 0.46 m out, charred and eaten thin where the fire is,
    their tips grey with ash and glowing in the cracks; two more lying on the bed with their inner ends in the fire;
  - lumps of charcoal and embers on the bed.
The char follows the heat: distance to the fire's heart (0, 0, 0.25) in world space, more on the faces turned to it.
Blender axes: up = +Z (the fire is round, so its front does not matter).
"""
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers, bark tile, skills paths)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
NAME = "Campfire"
TEX = os.path.join(HERE, "textures")
HEART = Vector((0.0, 0.0, 0.25))  # where the fire is hottest
ASH_R = 0.72
BARK_UV = 2.5  # bark tile repeats per metre on these thin logs (the trunks' tile is 1 m)


# ---------------------------------------------------------------- layout (shared by high and low)
def ash_rim(a):
    return ASH_R * (1 + 0.09 * math.sin(a * 3 + 1.1) + 0.06 * math.sin(a * 7 + 2.3))


ASH_PROFILE = [(0.0, 0.07), (0.257, 0.066), (0.6, 0.05), (0.886, 0.022), (1.0, -0.012)]


def ash_height(x, y, fine=False):
    r, a = math.hypot(x, y), math.atan2(y, x)
    rel = r / ash_rim(a)
    z = ASH_PROFILE[-1][1]
    for (r0, z0), (r1, z1) in zip(ASH_PROFILE, ASH_PROFILE[1:]):
        if rel <= r1:
            t = (rel - r0) / (r1 - r0)
            z = z0 + (z1 - z0) * (t * t * (3 - 2 * t))
            break
    if fine:
        z += 0.007 * noise.noise(Vector((x * 9, y * 9, 0.4))) + 0.003 * noise.noise(Vector((x * 35, y * 35, 1.7)))
    return z


def heat_at(p):
    """1 in the fire's heart .. 0 out of its reach (as the log material's char mask, without its noise)."""
    d = (Vector(p) - HEART).length
    return max(0.0, min(1.0, (0.37 - d) / 0.27))


def layout():
    rnd = random.Random(31)
    U = rnd.uniform
    stones = []
    for i in range(11):
        a = i / 11 * 2 * math.pi + U(-0.08, 0.08)
        r = 0.76 + U(-0.03, 0.03)
        L, W, H = U(0.28, 0.4), U(0.22, 0.3), U(0.16, 0.27)  # radial, tangential, height (as the code's boxes)
        stones.append(dict(a=a, r=r, L=L, W=W, H=H, yaw=a + math.radians(U(-14, 14)), tilt=(math.radians(U(-6, 6)), math.radians(U(-6, 6))),
                           seed=i * 7.31 + 2.0))
    logs = []
    for i in range(6):
        phi = math.radians(i / 6 * 360 + U(-12, 12) + 15)
        L, tilt, R = U(0.82, 1.0), math.radians(U(46, 58)), U(0.045, 0.08)  # thin sticks to stout billets
        u = Vector((math.cos(phi), math.sin(phi), 0))
        foot = u * 0.46 + Vector((0, 0, 0.03))
        axis = (-u * math.sin(tilt) + Vector((0, 0, math.cos(tilt)))).normalized()
        logs.append(dict(frame=frame(foot, axis, phi + U(0, 6.28)), L=L, R=R, tip=True, seed=i * 3.7))
    # two lying on the bed, their inner ends in the fire, out through gaps in the ring
    for i, gap in enumerate((1, 7)):
        phi = (gap + 0.5) / 11 * 2 * math.pi
        u = Vector((math.cos(phi), math.sin(phi), 0))
        inner, outer = 0.13, 0.84
        R = U(0.052, 0.072)
        p0 = u * outer
        p0.z = ash_height(p0.x, p0.y) * 0.3 + R * 0.85
        p1 = u * inner
        p1.z = ash_height(p1.x, p1.y) + R * 0.8
        logs.append(dict(frame=frame(p0, (p1 - p0).normalized(), U(0, 6.28)), L=(p1 - p0).length, R=R, tip=False, seed=40 + i * 5.1))
    chunks = []
    lying = [(lg["frame"].translation.xy, (lg["frame"].col[2].xyz).xy.normalized(), lg["L"]) for lg in logs if not lg["tip"]]
    while len(chunks) < 15:
        a, r = U(0, 2 * math.pi), 0.4 * math.sqrt(U(0.0, 1.0))
        p = Vector((math.cos(a) * r, math.sin(a) * r))
        if any(abs((p - o).cross(d)) < 0.09 and -0.05 < (p - o).dot(d) < length + 0.05 for o, d, length in lying):
            continue
        if any((p - Vector((c["x"], c["y"]))).length < 0.07 for c in chunks):
            continue
        size = Vector((U(0.05, 0.11), U(0.035, 0.065), U(0.028, 0.05)))
        if U(0, 1) < 0.35:
            size.x *= 1.7  # a burnt-through bit of a log
        chunks.append(dict(x=p.x, y=p.y, size=size, yaw=U(0, 6.28), tilt=(U(-0.35, 0.35), U(-0.35, 0.35)), seed=100 + len(chunks) * 1.9))
    return stones, logs, chunks


def frame(origin, z_axis, spin):
    """A frame whose +Z runs along z_axis from origin, turned by spin around it."""
    z = Vector(z_axis).normalized()
    ref = Vector((0, 0, 1)) if abs(z.z) < 0.95 else Vector((1, 0, 0))
    x = ref.cross(z).normalized()
    y = z.cross(x)
    rot = Matrix((x, y, z)).transposed()
    rot = rot @ Matrix.Rotation(spin, 3, "Z")
    m = rot.to_4x4()
    m.translation = origin
    return m


# ---------------------------------------------------------------- node helpers
def node(nt, kind, **inputs):
    n = nt.nodes.new(kind)
    for k, v in inputs.items():
        if hasattr(v, "is_output"):
            nt.links.new(v, n.inputs[k])
        else:
            n.inputs[k].default_value = v
    return n


def vmath(nt, op, a, b=None):
    n = nt.nodes.new("ShaderNodeVectorMath")
    n.operation = op
    for i, v in enumerate((a, b)):
        if v is None:
            continue
        if hasattr(v, "is_output"):
            nt.links.new(v, n.inputs[i])
        else:
            n.inputs[i].default_value = v
    return n


def tex_noise(nt, vec, scale, detail=4.0, rough=0.55):
    n = node(nt, "ShaderNodeTexNoise", Vector=vec, Scale=scale, Detail=detail, Roughness=rough)
    return n.outputs["Fac"]


def voronoi(nt, vec, scale, feature="F1"):
    n = nt.nodes.new("ShaderNodeTexVoronoi")
    n.feature = feature
    nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    return n


def inv(nt, x):
    return bt.mnode(nt, "SUBTRACT", 1.0, x)


def mul(nt, a, b):
    return bt.mnode(nt, "MULTIPLY", a, b)


def add(nt, a, b):
    return bt.mnode(nt, "ADD", a, b)


def rv(nt, x, a, b):
    """0 below a .. 1 above b (rising only: a falling ramp came out flat; use inv)."""
    return bt.ramp_value(nt, x, a, b)


def gray(nt, col):
    s = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(col, s.inputs["Color"])
    return s.outputs["Red"]


def edge_mask(nt, radius, gain):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    bev = nt.nodes.new("ShaderNodeBevel")
    bev.samples = 8
    bev.inputs["Radius"].default_value = radius
    d = vmath(nt, "DOT_PRODUCT", bev.outputs["Normal"], geo.outputs["Normal"])
    return bt.mnode(nt, "MULTIPLY", inv(nt, d.outputs["Value"]), gain, clamp=True)


def ao(nt, dist, only_local=False):
    n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    n.samples, n.only_local = 16, only_local
    n.inputs["Distance"].default_value = dist
    return n.outputs["AO"]


def bump(nt, bsdf, height, strength, distance, normal=None):
    b = node(nt, "ShaderNodeBump", Strength=strength, Distance=distance, Height=height)
    if normal is not None:
        nt.links.new(normal, b.inputs["Normal"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def new_mat(name):
    m = bpy.data.materials.new(name)
    nt = m.node_tree
    return m, nt, next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")


def world_terms(nt):
    """Geometry position / normal, the radial direction out from the fire and how much the face turns to it."""
    g = nt.nodes.new("ShaderNodeNewGeometry")
    off = nt.nodes.new("ShaderNodeAttribute")  # where the piece stands apart for the bake (main: bake_apart)
    off.attribute_type, off.attribute_name = "OBJECT", "bake_off"
    P, N = vmath(nt, "SUBTRACT", g.outputs["Position"], off.outputs["Vector"]).outputs["Vector"], g.outputs["Normal"]
    sp = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(P, sp.inputs[0])
    flat = node(nt, "ShaderNodeCombineXYZ", X=sp.outputs["X"], Y=sp.outputs["Y"], Z=0.0)
    radial = vmath(nt, "NORMALIZE", flat.outputs[0]).outputs["Vector"]
    outward = vmath(nt, "DOT_PRODUCT", N, radial).outputs["Value"]
    sn = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(N, sn.inputs[0])
    to_heart = vmath(nt, "NORMALIZE", vmath(nt, "SUBTRACT", tuple(HEART), P).outputs["Vector"]).outputs["Vector"]
    facing = vmath(nt, "DOT_PRODUCT", N, to_heart).outputs["Value"]
    dist = vmath(nt, "DISTANCE", P, tuple(HEART)).outputs["Value"]
    return dict(P=P, N=N, z=sp.outputs["Z"], nz=sn.outputs["Z"], outward=outward, facing=facing, dist=dist)


EMBER_DEEP, EMBER_HOT = (1.0, 0.16, 0.012), (1.0, 0.46, 0.07)


# ---------------------------------------------------------------- materials
def stone_material():
    m, nt, bsdf = new_mat("M_Stone")
    obj = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    rnd = nt.nodes.new("ShaderNodeObjectInfo").outputs["Random"]
    w = world_terms(nt)
    base = bt.mix(nt, (0.13, 0.12, 0.105), (0.23, 0.195, 0.15), rnd)  # cool grey .. warm sandstone, stone by stone
    n1 = tex_noise(nt, obj, 5.0, 5.0, 0.6)
    base = bt.mix(nt, base, bt.ramp(nt, n1, [(0.3, 0.72), (0.5, 1.0), (0.72, 1.22)]), 1.0, "MULTIPLY")
    vg = voronoi(nt, obj, 110.0)  # mineral grains
    grain = gray(nt, vg.outputs["Color"])
    base = bt.mix(nt, base, bt.ramp(nt, grain, [(0.0, 0.82), (0.85, 1.0), (1.0, 1.35)]), 1.0, "MULTIPLY")
    veins = voronoi(nt, obj, 6.0, "DISTANCE_TO_EDGE")  # a few pale veins
    vein = mul(nt, inv(nt, rv(nt, veins.outputs["Distance"], 0.0, 0.025)), rv(nt, tex_noise(nt, obj, 3.0), 0.5, 0.6))
    col = bt.mix(nt, base, (0.36, 0.34, 0.31), mul(nt, vein, 0.6))
    # weathering out of the fire's reach: lichen on the outer faces, earth at the foot
    lichen = mul(nt, mul(nt, rv(nt, tex_noise(nt, obj, 9.0, 3.0), 0.6, 0.66), rv(nt, w["outward"], 0.25, 0.7)), rv(nt, w["nz"], -0.3, 0.4))
    col = bt.mix(nt, col, (0.2, 0.19, 0.06), mul(nt, lichen, 0.75))
    edge = edge_mask(nt, 0.012, 2.5)
    col = bt.mix(nt, col, bt.mix(nt, col, (1.4, 1.38, 1.32), 1.0, "MULTIPLY"), mul(nt, edge, 0.6))
    crev = inv(nt, ao(nt, 0.04, True))  # its own hollows only
    col = bt.mix(nt, col, bt.mix(nt, col, (0.4, 0.38, 0.36), 1.0, "MULTIPLY"), crev)
    earth = inv(nt, rv(nt, w["z"], -0.02, 0.07))
    col = bt.mix(nt, col, (0.075, 0.06, 0.045), mul(nt, earth, 0.75))
    # soot on the side turned to the fire, thickest low down, broken by the stone's relief
    inward = bt.mnode(nt, "MULTIPLY", w["outward"], -1.0)
    soot = rv(nt, add(nt, inward, mul(nt, add(nt, tex_noise(nt, obj, 7.0), -0.5), 0.45)), 0.12, 0.5)
    soot = mul(nt, soot, inv(nt, mul(nt, rv(nt, w["z"], 0.08, 0.3), 0.35)))
    col = bt.mix(nt, col, (0.026, 0.023, 0.02), mul(nt, soot, 0.93))
    dust = mul(nt, mul(nt, rv(nt, w["nz"], 0.55, 0.85), rv(nt, tex_noise(nt, obj, 14.0), 0.45, 0.6)), 0.55)  # ash settled on top
    col = bt.mix(nt, col, (0.33, 0.32, 0.3), dust)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(add(nt, 0.8, mul(nt, soot, 0.12)), bsdf.inputs["Roughness"])
    h = add(nt, mul(nt, n1, 0.5), mul(nt, tex_noise(nt, obj, 38.0, 4.0), 0.45))
    h = add(nt, h, mul(nt, grain, 0.12))
    bump(nt, bsdf, h, 0.45, 0.012)
    return m


def ash_material():
    m, nt, bsdf = new_mat("M_Ash")
    obj = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    sp = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(obj, sp.inputs[0])
    r = bt.mnode(nt, "SQRT", add(nt, mul(nt, sp.outputs["X"], sp.outputs["X"]), mul(nt, sp.outputs["Y"], sp.outputs["Y"])))
    rel = bt.mnode(nt, "DIVIDE", r, ASH_R)
    big, fine = tex_noise(nt, obj, 5.0, 4.0), tex_noise(nt, obj, 32.0, 3.0)
    # mid-grey ash with paler burnt-out patches (white read as snow), dark charcoal toward the heart
    col = bt.mix(nt, (0.06, 0.058, 0.055), (0.16, 0.155, 0.148), rv(nt, big, 0.42, 0.68))
    col = bt.mix(nt, col, bt.ramp(nt, fine, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
    wob = mul(nt, add(nt, big, -0.5), 0.35)
    coal = inv(nt, rv(nt, add(nt, rel, wob), 0.32, 0.66))
    col = bt.mix(nt, col, (0.022, 0.02, 0.018), mul(nt, coal, 0.92))
    sv = voronoi(nt, obj, 48.0)  # specks of charcoal everywhere
    speck = mul(nt, rv(nt, gray(nt, sv.outputs["Color"]), 0.8, 0.81), inv(nt, rv(nt, sv.outputs["Distance"], 0.22, 0.3)))
    col = bt.mix(nt, col, (0.015, 0.014, 0.012), mul(nt, speck, 0.9))
    # embers: single coals glowing in the heart of the bed (a web of glowing cracks read as lava)
    cv = voronoi(nt, obj, 22.0, "DISTANCE_TO_EDGE")  # the cracks between coals stay dark
    crack = inv(nt, rv(nt, cv.outputs["Distance"], 0.015, 0.06))
    hot = inv(nt, rv(nt, add(nt, rel, wob), 0.08, 0.36))
    blob = tex_noise(nt, obj, 14.0, 4.0, 0.6)
    lit = rv(nt, add(nt, blob, mul(nt, hot, 0.12)), 0.6, 0.68)
    glow = mul(nt, mul(nt, lit, rv(nt, hot, 0.0, 0.4)), inv(nt, crack))
    line = inv(nt, crack)
    ember = bt.mix(nt, EMBER_DEEP, EMBER_HOT, rv(nt, blob, 0.66, 0.76))
    col = bt.mix(nt, col, ember, glow)
    rim = rv(nt, add(nt, rel, mul(nt, add(nt, fine, -0.5), 0.2)), 0.78, 0.98)  # ash trodden into the earth at the edge
    col = bt.mix(nt, col, (0.075, 0.058, 0.042), mul(nt, rim, 0.85))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.45, 0.43, 0.4), 1.0, "MULTIPLY"), inv(nt, ao(nt, 0.06)))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(add(nt, 0.95, mul(nt, glow, -0.25)), bsdf.inputs["Roughness"])
    h = add(nt, mul(nt, fine, 0.6), mul(nt, mul(nt, line, coal), 0.5))
    bump(nt, bsdf, h, 0.5, 0.006)
    return m


def char_terms(nt, obj, scale):
    """Alligator char: square-ish blocks parted by deep cracks."""
    stretch = node(nt, "ShaderNodeMapping", Vector=obj)
    stretch.inputs["Scale"].default_value = (1.0, 1.0, 0.7)
    cv = voronoi(nt, stretch.outputs["Vector"], scale, "DISTANCE_TO_EDGE")
    crack = inv(nt, rv(nt, cv.outputs["Distance"], 0.02, 0.085))
    sheen = tex_noise(nt, obj, 30.0, 3.0)
    char = bt.mix(nt, (0.016, 0.015, 0.014), (0.045, 0.042, 0.04), rv(nt, sheen, 0.35, 0.7))
    char = bt.mix(nt, char, (0.008, 0.007, 0.006), crack)
    return char, crack


def log_material():
    m, nt, bsdf = new_mat("M_Log")
    obj = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    w = world_terms(nt)
    bc, orm, nrm = bt.tex_node(nt, "T_Bark_BC.png", False), bt.tex_node(nt, "T_Bark_ORM.png", True), bt.tex_node(nt, "T_Bark_N.png", True)
    bark = bt.mix(nt, bc.outputs["Color"], (0.58, 0.48, 0.4), 1.0, "MULTIPLY")  # dry firewood, dark: the fire's light right above lifts it a lot in the game
    bark = bt.mix(nt, bark, bt.mix(nt, bark, bc.outputs["Color"], 1.0, "MULTIPLY"), 0.65)  # deeper crevices
    bark = bt.mix(nt, bark, bt.mix(nt, bark, (2.0, 1.85, 1.7), 1.0, "MULTIPLY"), mul(nt, gray(nt, bc.outputs["Color"]), 0.6))
    rnd = nt.nodes.new("ShaderNodeObjectInfo").outputs["Random"]
    bark = bt.mix(nt, bark, bt.ramp(nt, rnd, [(0.0, (0.82, 0.78, 0.74)), (0.5, (1.0, 0.92, 0.84)), (1.0, (1.12, 0.9, 0.7))]), 1.0, "MULTIPLY")
    n = tex_noise(nt, obj, 6.0, 3.0)
    # heat: near the fire's heart, more on the faces turned to it; the feet stay bark
    d = add(nt, add(nt, w["dist"], mul(nt, w["facing"], -0.06)), mul(nt, add(nt, n, -0.5), 0.12))
    heat = inv(nt, rv(nt, d, 0.1, 0.37))
    # and along the log: the end in the fire burns (object props: L = length, c0 = where the char starts, 0..1)
    sp = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(obj, sp.inputs[0])
    at = []
    for key in ("L", "c0"):
        a = nt.nodes.new("ShaderNodeAttribute")
        a.attribute_type, a.attribute_name = "OBJECT", key
        at.append(a.outputs["Fac"])
    along = bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "DIVIDE", sp.outputs["Z"], at[0]), at[1])
    along = add(nt, along, mul(nt, add(nt, n, -0.5), 0.16))
    heat = bt.mnode(nt, "MAXIMUM", heat, mul(nt, rv(nt, along, -0.12, 0.3), 0.82))
    scorch = rv(nt, add(nt, heat, mul(nt, add(nt, tex_noise(nt, obj, 14.0, 3.0), -0.5), 0.25)), 0.02, 0.4)  # soot streaks up the log
    charm = rv(nt, heat, 0.38, 0.55)
    col = bt.mix(nt, bark, bt.mix(nt, bark, (0.22, 0.19, 0.17), 1.0, "MULTIPLY"), scorch)
    char, crack = char_terms(nt, obj, 26.0)  # blocks big enough to read in the game
    col = bt.mix(nt, col, char, charm)
    gm = node(nt, "ShaderNodeMapping", Vector=obj)  # the same cells as the char, their cracks drawn wider where they glow
    gm.inputs["Scale"].default_value = (1.0, 1.0, 0.7)
    wide = inv(nt, rv(nt, voronoi(nt, gm.outputs["Vector"], 26.0, "DISTANCE_TO_EDGE").outputs["Distance"], 0.01, 0.09))
    glow = mul(nt, mul(nt, mul(nt, wide, charm), rv(nt, heat, 0.72, 0.9)), rv(nt, tex_noise(nt, obj, 9.0), 0.5, 0.6))
    col = bt.mix(nt, col, bt.mix(nt, EMBER_DEEP, EMBER_HOT, rv(nt, n, 0.45, 0.7)), mul(nt, glow, 0.95))
    ash = mul(nt, mul(nt, rv(nt, heat, 0.72, 0.95), rv(nt, tex_noise(nt, obj, 11.0), 0.48, 0.6)), rv(nt, w["nz"], -0.3, 0.5))
    col = bt.mix(nt, col, (0.38, 0.37, 0.35), mul(nt, ash, inv(nt, crack)))  # white ash on the burnt tips
    col = bt.mix(nt, col, bt.mix(nt, col, (0.5, 0.48, 0.45), 1.0, "MULTIPLY"), inv(nt, ao(nt, 0.05)))
    nt.links.new(col, bsdf.inputs["Base Color"])
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    rough = bt.mnode(nt, "MAXIMUM", sp.outputs["Green"], 0.75)
    rough = bt.mix(nt, gray_to_col(nt, rough), (0.72, 0.72, 0.72), charm)
    nt.links.new(gray(nt, rough), bsdf.inputs["Roughness"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nm.inputs["Strength"].default_value = 1.6  # the bark's ridges must survive the bake to a thin log
    bump(nt, bsdf, mul(nt, mul(nt, crack, charm), -1.0), 0.8, 0.004, nm.outputs["Normal"])
    return m


def gray_to_col(nt, v):
    c = nt.nodes.new("ShaderNodeCombineColor")
    for s in ("Red", "Green", "Blue"):
        nt.links.new(v, c.inputs[s])
    return c.outputs["Color"]


def end_material():
    """A log's sawn foot: end grain in rings, weathered grey, sooted where the fire reaches it."""
    m, nt, bsdf = new_mat("M_LogEnd")
    obj = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    w = world_terms(nt)
    sp = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(obj, sp.inputs[0])
    r = bt.mnode(nt, "SQRT", add(nt, mul(nt, sp.outputs["X"], sp.outputs["X"]), mul(nt, sp.outputs["Y"], sp.outputs["Y"])))
    wob = tex_noise(nt, obj, 40.0)
    ring = bt.mnode(nt, "FRACT", mul(nt, add(nt, r, mul(nt, wob, 0.006)), 160.0))
    col = bt.mix(nt, (0.27, 0.2, 0.13), (0.4, 0.33, 0.24), rv(nt, r, 0.01, 0.04))
    col = bt.mix(nt, col, bt.mix(nt, col, (0.55, 0.52, 0.5), 1.0, "MULTIPLY"), mul(nt, rv(nt, ring, 0.7, 0.9), 0.6))
    col = bt.mix(nt, col, (0.06, 0.045, 0.035), rv(nt, r, 0.044, 0.05))  # the bark rim
    heat = inv(nt, rv(nt, w["dist"], 0.1, 0.37))
    char, crack = char_terms(nt, obj, 60.0)
    col = bt.mix(nt, col, char, rv(nt, heat, 0.38, 0.55))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.8
    bump(nt, bsdf, add(nt, mul(nt, rv(nt, ring, 0.7, 0.9), 0.4), mul(nt, crack, -0.6)), 0.4, 0.003)
    return m


def coal_material():
    m, nt, bsdf = new_mat("M_Coal")
    obj = nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]
    rnd = nt.nodes.new("ShaderNodeObjectInfo").outputs["Random"]
    w = world_terms(nt)
    char, crack = char_terms(nt, obj, 45.0)
    n = tex_noise(nt, obj, 12.0, 3.0)
    ember = bt.mix(nt, EMBER_DEEP, EMBER_HOT, rv(nt, n, 0.4, 0.65))
    some = rv(nt, rnd, 0.25, 0.55)  # how much each lump still glows
    col = bt.mix(nt, char, ember, mul(nt, crack, some))
    whole = mul(nt, rv(nt, rnd, 0.86, 0.92), rv(nt, n, 0.4, 0.55))  # a few glow all over under a dark crust
    col = bt.mix(nt, col, ember, whole)
    ash = mul(nt, mul(nt, rv(nt, w["nz"], 0.3, 0.8), rv(nt, tex_noise(nt, obj, 22.0), 0.5, 0.6)), inv(nt, some))
    col = bt.mix(nt, col, (0.34, 0.33, 0.31), mul(nt, ash, 0.8))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(add(nt, 0.62, mul(nt, whole, 0.1)), bsdf.inputs["Roughness"])
    bump(nt, bsdf, mul(nt, crack, -1.0), 0.7, 0.003)
    return m


# ---------------------------------------------------------------- geometry
def to_mesh(bm, name, mats, smooth_angle=None):
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    for mt in mats:
        me.materials.append(mt)
    me.shade_smooth()
    if smooth_angle is not None:
        me.set_sharp_from_angle(angle=math.radians(smooth_angle))
    return me


def link(me, coll, matrix=None):
    ob = bpy.data.objects.new(me.name, me)
    coll.objects.link(ob)
    if matrix is not None:
        ob.matrix_world = matrix
    return ob


def lump(bm, size, seed, subdiv, roundness, amp, cuts):
    """A rough lump on a rounded box (size = full extents), noise-dented, with a few flat broken faces."""
    res = bmesh.ops.create_icosphere(bm, subdivisions=subdiv, radius=1.0)
    verts = res["verts"]
    off = Vector((seed, seed * 1.7, seed * 0.3))
    for v in verts:
        d = v.co.normalized()
        n4 = (d.x ** 4 + d.y ** 4 + d.z ** 4) ** 0.25
        p = d.lerp(d / n4, roundness)
        p = Vector((p.x * size.x / 2, p.y * size.y / 2, p.z * size.z / 2))
        s = min(size) / 2
        k = (amp * s * noise.noise(d * 1.2 + off) + 0.3 * amp * s * noise.noise(d * 3.5 + off)
             + 0.07 * amp * s * noise.noise(d * 11.0 + off))
        v.co = p + d * k
    rnd = random.Random(int(seed * 1000))
    for _ in range(cuts):
        nrm = Vector((rnd.uniform(-1, 1), rnd.uniform(-1, 1), rnd.uniform(-0.2, 1))).normalized()
        reach = max(v.co.dot(nrm) for v in bm.verts)
        co = nrm * reach * rnd.uniform(0.72, 0.86)
        geom = list(bm.verts) + list(bm.edges) + list(bm.faces)
        bmesh.ops.bisect_plane(bm, geom=geom, plane_co=co, plane_no=nrm, clear_outer=True)
        new = bmesh.ops.holes_fill(bm, edges=[e for e in bm.edges if e.is_boundary], sides=0)
        bmesh.ops.triangulate(bm, faces=new["faces"])
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))  # a closed lump: safe


def stone_matrix(s):
    rot = Matrix.Rotation(s["yaw"], 4, "Z") @ Matrix.Rotation(s["tilt"][0], 4, "X") @ Matrix.Rotation(s["tilt"][1], 4, "Y")
    m = rot
    m.translation = Vector((math.cos(s["a"]) * s["r"], math.sin(s["a"]) * s["r"], s["H"] * 0.42))
    return m


def build_stones(stones, mat, coll):
    out = []
    for i, s in enumerate(stones):
        bm = bmesh.new()
        lump(bm, Vector((s["L"], s["W"], s["H"])), s["seed"], 5, 0.6, 0.32, 3)
        for v in bm.verts:  # a flatter underside, settled into the ground
            if v.co.z < -0.3 * s["H"]:
                v.co.z = -0.3 * s["H"] + (v.co.z + 0.3 * s["H"]) * 0.35
        out.append(link(to_mesh(bm, f"StoneHigh{i:02}", [mat]), coll, stone_matrix(s)))
    return out


def build_chunks(chunks, mat, coll):
    out = []
    for i, c in enumerate(chunks):
        bm = bmesh.new()
        lump(bm, c["size"], c["seed"], 3, 0.45, 0.35, 2)
        z = ash_height(c["x"], c["y"]) + c["size"].z * 0.18
        m = Matrix.Translation((c["x"], c["y"], z)) @ Matrix.Rotation(c["yaw"], 4, "Z") @ Matrix.Rotation(c["tilt"][0], 4, "X") \
            @ Matrix.Rotation(c["tilt"][1], 4, "Y")
        out.append(link(to_mesh(bm, f"CoalHigh{i:02}", [mat]), coll, m))
    return out


def log_profile(lg, t):
    """Radius factor along a log (t = 0 at the foot .. 1 at the tip)."""
    if lg["tip"]:
        if t < 0.012:
            return 0.9 + 0.1 * t / 0.012
        if t < 0.6:
            return 1.0
        if t < 0.94:
            return 1.0 - 0.22 * (t - 0.6) / 0.34
        return 0.78 * math.sqrt(max(0.0, (1.0 - t) / 0.06))  # burnt off blunt, not sharpened
    return 0.9 + 0.1 * min(t / 0.012, (1 - t) / 0.012, 1.0)


def log_bm(lg, sides, ts, high):
    """A round log along local +Z; foot cap (and the inner end's cap for a lying log), tip closed to a point."""
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new("UVMap")
    L, R, fm = lg["L"], lg["R"], lg["frame"]
    rings = []
    seed = Vector((lg["seed"], 0.5, 1.3))
    for t in ts:
        ring = []
        for j in range(sides):
            a = 2 * math.pi * j / sides
            local = Vector((math.cos(a), math.sin(a), 0))
            r = R * log_profile(lg, t) * (1 + 0.1 * noise.noise(Vector((lg["seed"] * 1.3, 0.2, t * L * 2.5))))
            bend = Vector((0.018 * noise.noise(Vector((lg["seed"], 3.1, t * L * 1.4))), 0.018 * noise.noise(Vector((lg["seed"], 7.7, t * L * 1.4))), 0))
            world = fm @ Vector((bend.x + local.x * r, bend.y + local.y * r, t * L))
            h = max(heat_at(world), 0.85 * min(1.0, max(0.0, (t - (0.5 if lg["tip"] else 0.72) + 0.12) / 0.42)))
            if high:
                nz = noise.noise(seed + Vector((local.x * 2, local.y * 2, t * L * 8)))
                r *= 1 + 0.035 * nz - h * (0.1 + 0.12 * noise.noise(seed * 2 + Vector((local.x * 6, local.y * 6, t * L * 20))))
            else:
                r *= 1 - 0.1 * h
            ring.append(bm.verts.new((bend.x + local.x * r, bend.y + local.y * r, t * L)))
        rings.append(ring)
    for k in range(len(ts) - 1):
        last = lg["tip"] and k == len(ts) - 2
        for j in range(sides):
            j1 = (j + 1) % sides
            if last:  # closing to the tip
                f = bm.faces.new((rings[k][j], rings[k][j1], rings[k + 1][0]))
                uvs = ((j, k), (j + 1, k), (j + 0.5, k + 1))
            else:
                f = bm.faces.new((rings[k][j], rings[k][j1], rings[k + 1][j1], rings[k + 1][j]))
                uvs = ((j, k), (j + 1, k), (j + 1, k + 1), (j, k + 1))
            f.material_index = 0
            circ = 2 * math.pi * R
            for loop, (jj, kk) in zip(f.loops, uvs):
                loop[uvl].uv = (jj / sides * circ * BARK_UV, ts[kk] * L * BARK_UV)
    if lg["tip"]:  # the tip ring is one point
        bmesh.ops.remove_doubles(bm, verts=rings[-1], dist=1e-4)
    caps = [rings[0]] + ([] if lg["tip"] else [rings[-1]])
    for ci, ring in enumerate(caps):
        vs = ring if ci == 1 else list(reversed(ring))
        f = bm.faces.new(vs)
        f.material_index = 1
        if high:
            bmesh.ops.triangulate(bm, faces=[f])
    return bm


def build_logs(logs, mats, coll, high):
    out = []
    for i, lg in enumerate(logs):
        if high:
            ts = [0.0, 0.012] + [0.012 + (1 - 0.012) * k / 90 for k in range(1, 91)]
            sides = 40
        elif lg["tip"]:
            ts = [0.0, 0.012, 0.3, 0.55, 0.8, 0.95, 0.985, 1.0]
            sides = 8
        else:
            ts = [0.0, 0.012, 0.35, 0.65, 0.988, 1.0]
            sides = 8
        bm = log_bm(lg, sides, ts, high)
        me = to_mesh(bm, f"Log{'High' if high else 'Low'}{i:02}", mats, None if high else 50)
        ob = link(me, coll, lg["frame"])
        ob["L"], ob["c0"] = lg["L"], (0.5 if lg["tip"] else 0.72)
        out.append(ob)
    return out


def ash_bm(sides, rels, fine):
    bm = bmesh.new()
    centre = bm.verts.new((0, 0, ash_height(0, 0, fine)))
    rings = []
    for rel in rels:
        ring = []
        for j in range(sides):
            a = 2 * math.pi * j / sides
            r = rel * ash_rim(a)
            x, y = math.cos(a) * r, math.sin(a) * r
            ring.append(bm.verts.new((x, y, ash_height(x, y, fine))))
        rings.append(ring)
    for j in range(sides):
        bm.faces.new((centre, rings[0][j], rings[0][(j + 1) % sides]))
    for k in range(len(rings) - 1):
        for j in range(sides):
            j1 = (j + 1) % sides
            bm.faces.new((rings[k][j], rings[k + 1][j], rings[k + 1][j1], rings[k][j1]))
    return bm


def decimated(ob, tris, name, coll):
    """A copy of ob collapsed to about tris triangles, applied."""
    cp = ob.copy()
    cp.data = ob.data.copy()
    coll.objects.link(cp)
    have = sum(len(p.vertices) - 2 for p in cp.data.polygons)
    mod = cp.modifiers.new("dec", "DECIMATE")
    mod.ratio = min(1.0, tris / max(have, 1))
    mod.use_collapse_triangulate = True
    bpy.context.view_layer.update()
    me = bpy.data.meshes.new_from_object(cp.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    old = cp.data
    cp.modifiers.clear()
    cp.data = me
    bpy.data.meshes.remove(old)
    cp.name = me.name = name
    return cp


def drop_underground(ob, below=-0.025):
    """Faces wholly under the ground (stone bottoms) cost triangles and texture for nothing."""
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    mw = ob.matrix_world
    gone = [f for f in bm.faces if all((mw @ v.co).z < below for v in f.verts)]
    bmesh.ops.delete(bm, geom=gone, context="FACES")
    bm.to_mesh(ob.data)
    bm.free()


def mark(ob, small):
    a = ob.data.attributes.new("small", "INT", "FACE")
    a.data.foreach_set("value", [1 if small else 0] * len(ob.data.polygons))


def mark_group(ob, g):
    a = ob.data.attributes.new("grp", "INT", "FACE")
    a.data.foreach_set("value", [g] * len(ob.data.polygons))


def bake_apart(body, groups, sign):
    """Stand each piece (its low faces and its high objects) 3 m apart for the bake, or back (sign -1).
    Baked together, the rays from a stone's foot hit the ash under it and the logs hit each other: the normal map got
    wide bands turned toward the fire (dark to the sun in the game). The materials subtract bake_off, so the soot and
    the heat still follow where each piece really stands."""
    def off(g):
        return Vector((3.0 * g, 0.0, 0.0)) * sign
    for g, hs in enumerate(groups):
        for h in hs:
            h.location += off(g)
            h["bake_off"] = (3.0 * g, 0.0, 0.0) if sign > 0 else (0.0, 0.0, 0.0)
    me = body.data
    grp = [0] * len(me.polygons)
    me.attributes["grp"].data.foreach_get("value", grp)
    moved = set()
    for p in me.polygons:
        for vi in p.vertices:
            if vi not in moved:
                moved.add(vi)
                me.vertices[vi].co += off(grp[p.index])
    me.update()
    bpy.context.view_layer.update()


def unwrap(ob, scales=None):
    """Smart project and pack, each piece (face attribute grp) grown by scales[grp] meanwhile so its islands get that much
    more texture: the logs' thin strips had ~100 px/m against the stones' ~400 and their bark and char cracks blurred to a
    smooth brown in the game. (Scaling the UVs after the projection and packing again left the islands overlapping.)"""
    for o in bpy.context.view_layer.objects:
        if o is not None:
            o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    me = ob.data
    keep = [v.co.copy() for v in me.vertices]
    if scales:  # each piece grown about its centre for the unwrap only: its islands come out that much bigger
        grp = [0] * len(me.polygons)
        me.attributes["grp"].data.foreach_get("value", grp)
        vg = {}
        for p in me.polygons:
            for vi in p.vertices:
                vg[vi] = grp[p.index]
        cents = {}
        for vi, g in vg.items():
            c = cents.setdefault(g, [Vector(), 0])
            c[0] += keep[vi]
            c[1] += 1
        for vi, g in vg.items():
            k = scales.get(g, 1.0)
            c = cents[g][0] / cents[g][1]
            me.vertices[vi].co = c + (keep[vi] - c) * k
        me.update()
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(55), island_margin=0.008, area_weight=0.0, correct_aspect=True,
                                 scale_to_bounds=False)
        bpy.ops.uv.pack_islands(rotate=True, margin=0.008)
        bpy.ops.object.mode_set(mode="OBJECT")
    for v, co in zip(me.vertices, keep):
        v.co = co
    me.update()


def join(obs, name):
    for o in bpy.context.view_layer.objects:
        if o is not None:
            o.select_set(False)
    for o in obs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = obs[0]
    with bpy.context.temp_override(active_object=obs[0], selected_editable_objects=obs, selected_objects=obs):
        bpy.ops.object.join()
    ob = obs[0]
    with bpy.context.temp_override(active_object=ob, selected_editable_objects=[ob], selected_objects=[ob]):
        bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    ob.name = ob.data.name = name
    return ob


def preview(mat):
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
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])


def tri_count(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def main():
    bt.wipe()
    high_c, game_c = bpy.data.collections.new("High"), bpy.data.collections.new("Game")
    bpy.context.scene.collection.children.link(high_c)
    bpy.context.scene.collection.children.link(game_c)
    stones, logs, chunks = layout()
    m_stone, m_ash, m_log, m_end, m_coal = stone_material(), ash_material(), log_material(), end_material(), coal_material()

    # high
    highs = [link(to_mesh(ash_bm(160, [k / 48 for k in range(1, 49)], True), "AshHigh", [m_ash]), high_c)]
    stones_hi = build_stones(stones, m_stone, high_c)
    coal_hi = build_chunks(chunks, m_coal, high_c)
    logs_hi = build_logs(logs, [m_log, m_end], high_c, True)
    highs += stones_hi + coal_hi + logs_hi

    # low: the same pieces, light
    low = [link(to_mesh(ash_bm(16, [0.35, 0.65, 0.88, 1.0], False), "AshLow", [m_ash], 60), game_c)]
    groups = [[highs[0]]]  # each low piece bakes from its own high pieces only (see bake_apart)
    for i, s in enumerate(stones_hi):
        lo = decimated(s, 66, f"StoneLow{i:02}", game_c)
        lo.data.set_sharp_from_angle(angle=math.radians(48))
        drop_underground(lo)
        low.append(lo)
        groups.append([s])
    for o in low:
        mark(o, False)
    lows_logs = build_logs(logs, [m_log, m_end], game_c, False)
    for o, h in zip(lows_logs, logs_hi):
        mark(o, False)
        groups.append([h])
    coal_lo = []
    for i, c in enumerate(coal_hi):
        lo = decimated(c, 18, f"CoalLow{i:02}", game_c)
        mark(lo, True)
        coal_lo.append(lo)
    groups.append(list(coal_hi))
    for g, o in enumerate(low + lows_logs):
        mark_group(o, g)
    for o in coal_lo:
        mark_group(o, len(groups) - 1)
    body = join(low + lows_logs + coal_lo, f"{NAME}_Body")
    mat = bpy.data.materials.new("S_Stone")
    body.data.materials.clear()
    body.data.materials.append(mat)
    for p in body.data.polygons:
        p.material_index = 0
    bpy.context.view_layer.update()
    unwrap(body, {0: 0.7, **{12 + j: 2.2 for j in range(len(logs))}})

    # The low mesh lies over the high in its hollows: the high's AO nodes saw it and baked black blotches
    for attr in ("visible_diffuse", "visible_glossy", "visible_shadow", "visible_transmission", "visible_volume_scatter"):
        setattr(body, attr, False)
    import bake_maps
    bake_apart(body, groups, 1)
    res = bake_maps.run(low=body.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.03, out=TEX, name=NAME, pack_orm=True)
    bake_apart(body, groups, -1)
    body.data.attributes.remove(body.data.attributes["grp"])
    print("BAKE", res)
    preview(mat)
    for attr in ("visible_diffuse", "visible_glossy", "visible_shadow", "visible_transmission", "visible_volume_scatter"):
        setattr(body, attr, True)

    # far: no lumps of coal, collapsed
    far = body.copy()
    far.data = body.data.copy()
    game_c.objects.link(far)
    bm = bmesh.new()
    bm.from_mesh(far.data)
    lay = bm.faces.layers.int.get("small")
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[lay] == 1], context="FACES")
    bm.to_mesh(far.data)
    bm.free()
    far2 = decimated(far, 270, f"{NAME}_Far", game_c)
    bpy.data.objects.remove(far, do_unlink=True)
    for ob in (body, far2):
        ob.data.attributes.remove(ob.data.attributes["small"])

    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.4
    game_c.objects.link(root)
    for ob in (body, far2):
        ob.parent = root
    far2.hide_render = True
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    print(f"STATS near_tris={tri_count(body)} far_tris={tri_count(far2)} high_objects={len(highs)} "
          f"high_tris={sum(tri_count(h) for h in highs)} dims={tuple(round(v, 3) for v in body.dimensions)}")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv:
        import export_asset
        out = os.path.join(bt.PROJECT, "Assets", "Models", "Props", "x.fbx")
        r = export_asset.run(preset="unity", objects=[NAME], out=out, batch=True,
                             set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", [(os.path.basename(f["file"]), f["ok"]) for f in r["files"]], r["warnings"])


main()
