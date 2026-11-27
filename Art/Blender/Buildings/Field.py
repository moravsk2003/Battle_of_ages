"""Wheat field for Battle of Ages (docs/MODELS.md §4.2): baked tilled land + rows of wheat cards cut from rendered clumps.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Buildings/Field.py -- [--res 2048] [--samples 32]
      [--atlas-samples 64] [--no-export]
Writes textures/T_Field_*.png (the land, baked), textures/T_FieldCrop_BC.png (the wheat atlas, RGBA), Field.blend,
Assets/Models/Buildings/Field.fbx (Field_Body: the land, Field_Far) and FieldCrop.fbx (FieldCrop_Body: the cards,
FieldCrop_Far), with the textures copied beside them as Field_BaseColor/_Normal/_ORM.png and FieldCrop_BaseColor.png.

The design and sizes of the code-built field it replaces (Utils/ZoneBuildingBuilder.FieldMesh): ploughed land 13 x 13 m
lying on the relief (the game drapes every vertex, so the land is a 0.5 m grid), eight rows of ripe wheat along X,
1.6 m apart (y = 5.6 - 1.6 r), 12.2 m long, ~1.1-1.3 m high. Two models because the wheat is drawn by the foliage
shader (Custom/StylizedWindFoliage, _Textured: alpha-cut cards that sway in the wind, as the tree crowns) and the land
by the prop shader with its baked maps.
Land, high: furrowed earth (raised beds under the rows, plough lines, clods, pebbles, last year's straw, weeds in the
furrows, sod at the border), baked onto the 27 x 27 grid. Wheat: plants (stalk, a nodding ear in spikelets with awns,
dry leaves) grown in clumps and rendered orthographically into a 2 x 2 atlas - two clumps seen from the side, two ear
canopies seen from above; each row is ~100 cards: three lines of side cards along it, a few across it, a tilted
canopy of ear cards on top. Card normals lean up and out of the row (soft light over the mass), the vertex colour
shades the cards' feet.
"""
import math
import os
import random
import shutil
import sys

import bpy
import numpy as np
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
for sub in ("blender-texture-baking", "blender-export-pipelines"):
    sys.path.insert(0, os.path.join(SKILLS, sub, "scripts"))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
sys.path.insert(0, HERE)
import BroadleafTree as bt  # noqa: E402  (node helpers: mnode, ramp, mix, ramp_value, wipe)
import building_kit as wh  # noqa: E402  (node snippets, stone, Geo, preview, export)
from building_kit import Geo, attr  # noqa: E402

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []


def arg(name, default):
    return type(default)(argv[argv.index(name) + 1]) if name in argv else default


RES = arg("--res", 2048)
SAMPLES = arg("--samples", 32)
ATLAS_SAMPLES = arg("--atlas-samples", 64)
ATLAS = arg("--atlas", 2048)
TEX = os.path.join(HERE, "textures")
OUT = os.path.join(PROJECT, "Assets", "Models", "Buildings")

HALF = 6.5                                      # the land: +-6.5 m, its border jittered by up to 0.25 m
LAND_Z = 0.07                                   # the land's height over the ground ("no thicker than paint")
ROWS = [5.6 - 1.6 * r for r in range(8)]        # the rows' centre lines (Blender y = - game z; the set is symmetric)
SIDE = 1.3                                      # a side cell's frame: 1.3 m wide, from z = -0.03 up 1.3 m
TOP = 0.9                                       # a canopy cell's frame: 0.9 m square, seen from above


def land_uv(x, y):
    d = 0.98 / 13.6
    return (0.01 + (x + 6.8) * d, 0.01 + (y + 6.8) * d)


# ---------------------------------------------------------------- pieces
def tube(g, pts, radii, sides, mat, tint, along=None, ref=None):
    """A tube through pts (open ends), rings of `sides` vertices; per-vertex tint and along (0..1)."""
    d = (pts[-1] - pts[0]).normalized()
    ref = ref or (Vector((1, 0, 0)) if abs(d.z) > 0.8 else Vector((0, 0, 1)))
    rings = []
    n = len(pts)
    for i, (p, r) in enumerate(zip(pts, radii)):
        t = (pts[min(i + 1, n - 1)] - pts[max(i - 1, 0)]).normalized()
        u = t.cross(ref).normalized()
        w = t.cross(u)
        a = along[i] if along else i / (n - 1)
        rings.append([g.vert(p + (u * math.cos(2 * math.pi * j / sides) + w * math.sin(2 * math.pi * j / sides)) * r,
                             tint=tint, along=a) for j in range(sides)])
    for i in range(n - 1):
        for j in range(sides):
            g.face((rings[i][j], rings[i][(j + 1) % sides], rings[i + 1][(j + 1) % sides], rings[i + 1][j]), mat)
    return rings


def ribbon(g, base, direction, length, width, droop, mat, tint, segs=4, twist=0.0):
    """A narrow drooping leaf from base along direction, a one-sided strip (Cycles draws both faces)."""
    side = direction.cross(Vector((0, 0, 1)))
    side = side.normalized() if side.length > 1e-5 else Vector((1, 0, 0))
    up = side.cross(direction).normalized()
    prev = None
    for k in range(segs + 1):
        s = k / segs
        c = base + direction * (length * s) - Vector((0, 0, droop * length * s * s))
        wdt = width * (1 - s ** 1.6) + 0.0008
        sd = side * math.cos(twist * s) + up * math.sin(twist * s)
        pair = (g.vert(c - sd * wdt, tint=tint, along=s), g.vert(c + sd * wdt, tint=tint, along=s))
        if prev:
            g.face((prev[0], prev[1], pair[1], pair[0]), mat)
        prev = pair


def plant(g, rnd, foot, tip, out, leaves=True):
    """One wheat plant: a stalk from foot (mat 0), a nodding ear ending at tip with awns (1), two dry leaves (2)."""
    tint = rnd.random()
    d = (tip - foot).normalized()
    nod = math.radians(rnd.uniform(4.0, 35.0))
    ed = (d * math.cos(nod) + out * math.sin(nod)).normalized()
    le = rnd.uniform(0.075, 0.11)
    ebase = tip - ed * le
    mid = foot.lerp(ebase, 0.55) + out * rnd.uniform(0.0, 0.03)
    tube(g, [foot, mid, ebase], [0.004, 0.0034, 0.0027], 4, 0, tint)
    pts, radii, al = [], [], []
    R = rnd.uniform(0.012, 0.016)
    for k in range(11):
        a = k / 10
        pts.append(ebase + ed * (le * a))
        r = R * math.sin(math.pi * min(1.0, 0.12 + a * 0.95)) ** 0.55
        if 0 < k < 10:
            r *= 1.0 + (0.18 if k % 2 else -0.14)     # the spikelets
        radii.append(max(r, 0.0015))
        al.append(a)
    tube(g, pts, radii, 6, 1, tint, al)
    for k in range(7):                                  # awns: long slivers up off the ear
        a = 0.25 + 0.75 * k / 6
        p = ebase + ed * (le * a)
        ad = (ed + Vector((rnd.uniform(-0.6, 0.6), rnd.uniform(-0.6, 0.6), 0.3))).normalized()
        s = ad.cross(Vector((0, 0, 1)))
        s = s.normalized() * 0.0012 if s.length > 1e-4 else Vector((0.0012, 0, 0))
        L = rnd.uniform(0.04, 0.09)
        g.face((g.vert(p - s, tint=tint, along=1.0), g.vert(p + s, tint=tint, along=1.0), g.vert(p + ad * L, tint=tint, along=1.0)), 1)
    for k in range(2 if leaves and rnd.random() < 0.8 else 0):
        h = rnd.uniform(0.1, 0.6)
        base = foot.lerp(mid, min(1.0, h / 0.55))
        ang = rnd.uniform(0, 2 * math.pi)
        dirn = Vector((math.cos(ang), math.sin(ang), rnd.uniform(0.2, 0.8))).normalized()
        ribbon(g, base, dirn, rnd.uniform(0.18, 0.32), rnd.uniform(0.007, 0.011), rnd.uniform(0.5, 1.1), 2,
               rnd.random(), twist=rnd.uniform(-1.2, 1.2))


def clump(rnd, n, half_x, half_y, ztop, canopy=False):
    """n plants on a patch (+-half_x, +-half_y) whose ears reach about ztop; a canopy is the ears and the tops of
    their stalks alone (what the eye meets from above)."""
    g = Geo()
    for _ in range(n):
        x, y = rnd.uniform(-half_x, half_x), rnd.uniform(-half_y, half_y)
        foot = Vector((x, y, ztop - 0.45 if canopy else -0.03))
        zt = ztop - rnd.uniform(0.0, 0.14) - (rnd.uniform(0.1, 0.35) if rnd.random() < 0.15 else 0.0)
        tip = Vector((x + rnd.uniform(-0.08, 0.08), y + rnd.uniform(-0.05, 0.05), zt))
        a = rnd.uniform(0, 2 * math.pi)
        plant(g, rnd, foot, tip, Vector((math.cos(a), math.sin(a), 0.0)), leaves=not canopy)
    return g


# ---------------------------------------------------------------- materials (Cycles procedurals)
def ear_material():
    """Ripe ears: gold, a few still greenish, some bleached; darker at the base, between the spikelets."""
    m, nt, bsdf = wh.new_mat("M_Ear")
    tint, along = attr(nt, "tint"), attr(nt, "along")
    col = bt.ramp(nt, tint, [(0.0, (0.36, 0.31, 0.09)), (0.25, (0.56, 0.39, 0.11)), (0.75, (0.68, 0.48, 0.15)), (1.0, (0.74, 0.60, 0.30))])
    col = bt.mix(nt, col, bt.ramp(nt, along, [(0.0, 0.6), (0.35, 1.0), (1.0, 1.08)]), 1.0, "MULTIPLY")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    grit = wh.noise_tex(nt, tc.outputs["Object"], 220.0, 3.0)
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.85), (0.7, 1.1)]), 1.0, "MULTIPLY")
    cav = bt.mnode(nt, "SUBTRACT", 1.0, wh.ao(nt, 0.1))
    col = bt.mix(nt, col, (0.05, 0.035, 0.01), bt.mnode(nt, "MULTIPLY", cav, 0.75, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.62
    return m


def stalk_material():
    """Straw: green-gold low down, pale gold up top, a tint per plant."""
    m, nt, bsdf = wh.new_mat("M_Stalk")
    tint = attr(nt, "tint")
    z = wh.world_z(nt)
    col = bt.ramp(nt, z, [(0.0, (0.17, 0.19, 0.05)), (0.45, (0.42, 0.33, 0.10)), (0.9, (0.62, 0.47, 0.17))])
    col = bt.mix(nt, col, bt.ramp(nt, tint, [(0.0, 0.8), (1.0, 1.15)]), 1.0, "MULTIPLY")
    cav = bt.mnode(nt, "SUBTRACT", 1.0, wh.ao(nt, 0.1))
    col = bt.mix(nt, col, (0.04, 0.03, 0.01), bt.mnode(nt, "MULTIPLY", cav, 0.75, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.55
    return m


def leaf_material():
    """Dry leaves: olive to straw, browned at the tips."""
    m, nt, bsdf = wh.new_mat("M_Leaf")
    tint, along = attr(nt, "tint"), attr(nt, "along")
    col = bt.ramp(nt, tint, [(0.0, (0.16, 0.18, 0.05)), (0.5, (0.34, 0.29, 0.10)), (1.0, (0.50, 0.40, 0.16))])
    col = bt.mix(nt, col, (0.22, 0.13, 0.05), bt.ramp_value(nt, along, 0.6, 1.0))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, wh.ao(nt, 0.1))
    col = bt.mix(nt, col, (0.03, 0.025, 0.01), bt.mnode(nt, "MULTIPLY", cav, 0.75, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.7
    return m


def soil_material():
    """Tilled earth: dry crumbly tops of the beds, moist dark furrows, plough lines along the rows, clods, a greener
    sod border."""
    m, nt, bsdf = wh.new_mat("M_Soil")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    p = tc.outputs["Object"]
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(p, sep.inputs[0])
    yph = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", sep.outputs["Y"], 5.6), 2 * math.pi / 1.6)
    bed = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "ADD", bt.mnode(nt, "COSINE", yph), 1.0), 0.5)   # 0 furrow .. 1 bed
    lines = wh.noise_tex(nt, wh.mapping(nt, p, (0.04, 1.0, 1.0)), 60.0, 3.0)
    clods = wh.noise_tex(nt, p, 14.0, 5.0, 0.62)
    fine = wh.noise_tex(nt, p, 70.0, 3.0)
    big = wh.noise_tex(nt, p, 0.6, 2.0)
    col = bt.ramp(nt, bed, [(0.0, (0.050, 0.033, 0.019)), (0.55, (0.105, 0.068, 0.037)), (1.0, (0.15, 0.10, 0.056))])
    col = bt.mix(nt, col, bt.ramp(nt, big, [(0.3, 0.85), (0.7, 1.12)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, clods, [(0.3, 0.72), (0.5, 1.0), (0.72, 1.3)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, lines, [(0.3, 0.85), (0.7, 1.12)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, fine, [(0.3, 0.85), (0.7, 1.1)]), 1.0, "MULTIPLY")
    rad = nt.nodes.new("ShaderNodeVectorMath")
    rad.operation = "ABSOLUTE"
    nt.links.new(p, rad.inputs[0])
    rs = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(rad.outputs["Vector"], rs.inputs[0])
    edge = bt.mnode(nt, "MAXIMUM", rs.outputs["X"], rs.outputs["Y"])
    sod = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, bt.mnode(nt, "ADD", edge, bt.mnode(nt, "MULTIPLY", wh.noise_tex(nt, p, 1.8, 3.0), 0.8)), 6.55, 7.0),
                   bt.ramp_value(nt, wh.noise_tex(nt, p, 9.0, 4.0), 0.35, 0.6))
    col = bt.mix(nt, col, (0.055, 0.075, 0.025), bt.mnode(nt, "MULTIPLY", sod, 0.85))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, wh.ao(nt, 0.25))
    col = bt.mix(nt, col, (0.015, 0.011, 0.007), bt.mnode(nt, "MULTIPLY", cav, 0.9, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", 0.78, bt.mnode(nt, "MULTIPLY", bed, 0.15)), bsdf.inputs["Roughness"])
    h = bt.mnode(nt, "ADD", clods, bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", lines, 0.6), bt.mnode(nt, "MULTIPLY", fine, 0.4)))
    wh.bump(nt, bsdf, h, 0.8, 0.02)
    return m


def flat(name, colour, rough=0.85, grit=30.0):
    m, nt, bsdf = wh.new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    n = wh.noise_tex(nt, tc.outputs["Object"], grit, 4.0)
    col = bt.mix(nt, colour, bt.ramp(nt, n, [(0.3, 0.75), (0.7, 1.15)]), 1.0, "MULTIPLY")
    cav = bt.mnode(nt, "SUBTRACT", 1.0, wh.ao(nt, 0.05))
    col = bt.mix(nt, col, (0.01, 0.01, 0.008), bt.mnode(nt, "MULTIPLY", cav, 0.8, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = rough
    wh.bump(nt, bsdf, n, 0.3, 0.003)
    return m


def emissive(mat):
    """A copy that shows its base colour flat (for the atlas: albedo, cavities darkened, no light)."""
    m = mat.copy()
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    out = next(n for n in nt.nodes if n.type == "OUTPUT_MATERIAL")
    em = nt.nodes.new("ShaderNodeEmission")
    links = [l for l in nt.links if l.to_socket == bsdf.inputs["Base Color"]]
    if links:
        nt.links.new(links[0].from_socket, em.inputs["Color"])
    else:
        em.inputs["Color"].default_value = bsdf.inputs["Base Color"].default_value
    nt.links.new(em.outputs["Emission"], out.inputs["Surface"])
    return m


# ---------------------------------------------------------------- the wheat atlas
def render_cell(ob, cam_loc, cam_rot, scale, res, path):
    sc = bpy.context.scene
    cam = bpy.data.objects.get("AtlasCam")
    if cam is None:
        cd = bpy.data.cameras.new("AtlasCam")
        cd.type = "ORTHO"
        cam = bpy.data.objects.new("AtlasCam", cd)
        sc.collection.objects.link(cam)
    cam.data.ortho_scale = scale
    cam.data.clip_start, cam.data.clip_end = 0.01, 20.0
    cam.location, cam.rotation_euler = cam_loc, cam_rot
    sc.camera = cam
    sc.render.engine = "CYCLES"
    try:
        prefs = bpy.context.preferences.addons["cycles"].preferences
        prefs.compute_device_type = "OPTIX"
        prefs.get_devices()
        for d in prefs.devices:
            d.use = True
        sc.cycles.device = "GPU"
    except Exception:  # noqa: BLE001
        pass
    sc.cycles.samples = ATLAS_SAMPLES
    sc.cycles.use_denoising = False
    sc.render.film_transparent = True
    sc.render.resolution_x = sc.render.resolution_y = res
    sc.render.resolution_percentage = 100
    sc.view_settings.view_transform = "Standard"
    sc.view_settings.look = "None"
    sc.render.image_settings.file_format = "PNG"
    sc.render.image_settings.color_mode = "RGBA"
    if sc.world is None:
        sc.world = bpy.data.worlds.new("W")
    sc.world.color = (0, 0, 0)
    sc.render.filepath = path
    for o in sc.objects:
        if o.type == "MESH":
            o.hide_render = o is not ob
    bpy.ops.render.render(write_still=True)
    img = bpy.data.images.load(path)
    a = np.array(img.pixels[:], dtype=np.float32).reshape(res, res, 4)
    bpy.data.images.remove(img)
    return a


def build_atlas(mats):
    """T_FieldCrop_BC.png: cells 0, 1 (bottom row) clumps from the side; 2, 3 (top row) ear canopies from above.
    A card's UV (0..1 in its cell) is the cell's frame: side frames 1.3 m wide from z = -0.03; canopies 0.9 m."""
    emat = [emissive(mats[k]) for k in ("stalk", "ear", "leaf")]
    coll = wh.collection("Atlas")
    cell = ATLAS // 2
    atlas = np.zeros((ATLAS, ATLAS, 4), np.float32)
    tmp = os.path.join(TEX, "_atlas_cell.png")
    for c in range(4):
        rnd = random.Random(900 + c)
        if c < 2:
            g = clump(rnd, 70, SIDE / 2 - 0.08, 0.1, 1.2)
            loc, rot, scale = (0, -5.0, -0.03 + SIDE / 2), (math.pi / 2, 0, 0), SIDE
        else:
            # the canopy as the player's camera meets it: from 55 degrees up, ears lying across the view
            g = clump(rnd, 150, TOP / 2 + 0.15, TOP / 2 + 0.35, 1.15, canopy=True)
            el = math.radians(55)
            loc = (0, -5.0 * math.cos(el), 1.0 + 5.0 * math.sin(el))
            rot, scale = (math.pi / 2 - el, 0, 0), TOP
        ob = g.obj(f"atlas_clump{c}", coll, emat)
        px = render_cell(ob, loc, rot, scale, cell, tmp)
        y0, x0 = (c // 2) * cell, (c % 2) * cell       # image rows from the bottom: cells 0, 1 low, 2, 3 high
        atlas[y0:y0 + cell, x0:x0 + cell] = px
        bpy.data.objects.remove(ob, do_unlink=True)
    os.remove(tmp)
    img = bpy.data.images.new("T_FieldCrop_BC", ATLAS, ATLAS, alpha=True)
    img.pixels.foreach_set(atlas.ravel())
    path = os.path.join(TEX, "T_FieldCrop_BC.png")
    img.filepath_raw, img.file_format = path, "PNG"
    img.save()
    print("ATLAS", path, "coverage", round(float((atlas[..., 3] > 0.5).mean()), 3))
    return path


# ---------------------------------------------------------------- the land
def soil_height(x, y):
    bed = 0.035 * math.cos(2 * math.pi * (y - 5.6) / 1.6)
    c = 0.012 * noise.noise(Vector((x * 6, y * 6, 0.3))) + 0.006 * noise.noise(Vector((x * 18, y * 18, 2.1)))
    return LAND_Z + bed + c


def land_high(coll, mats):
    rnd = random.Random(4217)
    highs = []
    n = 272
    g = Geo()
    grid = [[g.vert((-6.8 + 13.6 * i / n, -6.8 + 13.6 * j / n, soil_height(-6.8 + 13.6 * i / n, -6.8 + 13.6 * j / n)))
             for j in range(n + 1)] for i in range(n + 1)]
    for i in range(n):
        for j in range(n):
            g.face((grid[i][j], grid[i + 1][j], grid[i + 1][j + 1], grid[i][j + 1]))
    highs.append(g.obj("hi_soil", coll, [mats["soil"]]))
    pg = Geo()
    for _ in range(140):
        x, y = rnd.uniform(-6.6, 6.6), rnd.uniform(-6.6, 6.6)
        sz = rnd.uniform(0.03, 0.09)
        pg.add_bm(wh.stone(rnd, (sz, sz * rnd.uniform(0.6, 1.0), sz * 0.6)),
                  Matrix.Translation((x, y, soil_height(x, y))) @ Matrix.Rotation(rnd.uniform(0, 6.28), 4, "Z"))
    highs.append(pg.obj("hi_pebbles", coll, [mats["pebble"]]))
    sg = Geo()
    for _ in range(900):
        x, y = rnd.uniform(-6.6, 6.6), rnd.uniform(-6.6, 6.6)
        a = rnd.uniform(0, math.pi)
        d = Vector((math.cos(a), math.sin(a), 0.0)) * rnd.uniform(0.04, 0.12)
        p = Vector((x, y, soil_height(x, y) + 0.004))
        tube(sg, [p - d, p + d], [0.0025, 0.002], 3, 0, rnd.random(), ref=Vector((0, 0, 1)))
    highs.append(sg.obj("hi_straw", coll, [mats["straw"]]))
    wg = Geo()
    for _ in range(70):
        r = rnd.randrange(8)
        x = rnd.uniform(-6.2, 6.2) if rnd.random() < 0.7 else rnd.choice((-1, 1)) * rnd.uniform(6.3, 6.7)
        y = ROWS[r] - 0.8 + rnd.uniform(-0.15, 0.15)
        base = Vector((x, y, soil_height(x, y)))
        for k in range(rnd.randint(5, 9)):
            ang = rnd.uniform(0, 2 * math.pi)
            ribbon(wg, base, Vector((math.cos(ang), math.sin(ang), rnd.uniform(0.6, 1.4))).normalized(), rnd.uniform(0.07, 0.16),
                   0.006, 0.8, 0, rnd.random(), segs=3)
    highs.append(wg.obj("hi_weeds", coll, [mats["weed"]]))
    return highs


def land_low(coll, mat):
    """The land: a 27 x 27 grid (0.5 m, draped in the game), the border jittered as in the code, a touch lower."""
    n = 27
    rnd = random.Random(77)
    g = Geo()
    p = {}
    for i in range(n):
        for j in range(n):
            edge = i in (0, n - 1) or j in (0, n - 1)
            jx = rnd.uniform(-0.25, 0.25) if edge else 0.0
            jy = rnd.uniform(-0.25, 0.25) if edge else 0.0
            x, y = -HALF + 2 * HALF * i / (n - 1) + jx, -HALF + 2 * HALF * j / (n - 1) + jy
            p[i, j] = (g.vert((x, y, LAND_Z - (0.02 if edge else 0.0))), (x, y))
    for i in range(n - 1):
        for j in range(n - 1):
            q = (p[i, j], p[i + 1, j], p[i + 1, j + 1], p[i, j + 1])
            g.face([a for a, _ in q], 0, [land_uv(*c) for _, c in q])
    return g.obj("Field_Body", coll, [mat])


def land_far(coll, mat):
    g = Geo()
    c = [(-6.6, -6.6), (6.6, -6.6), (6.6, 6.6), (-6.6, 6.6)]
    g.face([g.vert((x, y, LAND_Z)) for x, y in c], 0, [land_uv(x, y) for x, y in c])
    return g.obj("Field_Far", coll, [mat])


# ---------------------------------------------------------------- the wheat cards
def crest(x, r):
    """The row's ear level at x (lumpy along it, lower at the ends)."""
    t = 1.12 + 0.06 * noise.noise(Vector((x * 0.8, r * 3.1, 0.5))) + 0.03 * noise.noise(Vector((x * 2.7, r * 3.1 + 5, 1.5)))
    return t - 0.25 * max(0.0, abs(x) - 5.6)


def cards_for_row(r, far):
    """(corners [4 Vector], cell, shade at the foot) of one row's cards, row along X at y = 0."""
    rnd = random.Random(500 + r + (50 if far else 0))
    out = []

    def side_card(x, y, yaw, w, lean):
        h = SIDE * (crest(x, r) + 0.08) / 1.2           # the clump's ears (~1.2 in its frame) at the row's crest
        right = Vector((math.cos(yaw), math.sin(yaw), 0.0))
        normal = Vector((-right.y, right.x, 0.0))
        up = (Vector((0, 0, 1)) + normal * lean).normalized()
        b = Vector((x, y, -0.03))
        k = h / SIDE
        sx = min(1.0, w / SIDE)                         # a narrower card shows the middle of the frame (a wider one stretches it)
        c = [b - right * (w / 2), b + right * (w / 2), b + right * (w / 2) + up * h, b - right * (w / 2) + up * h]
        cell = rnd.randrange(2)
        flip = rnd.random() < 0.5
        uv = [(0, 0), (1, 0), (1, 1), (0, 1)]
        if flip:
            uv = [(1 - u, v) for u, v in uv]
        out.append((c, cell, uv, 0.5, (sx, k)))

    def top_card(x, y, s):
        a = rnd.uniform(0, 2 * math.pi)
        tilt = math.radians(rnd.uniform(10, 35))
        right = Vector((math.cos(a), math.sin(a), 0.0))
        fwd = Vector((-right.y, right.x, 0.0)) * math.cos(tilt) + Vector((0, 0, 1)) * math.sin(tilt)
        z = crest(x, r) - 0.14
        cen = Vector((x, y, z))
        c = [cen - right * s / 2 - fwd * s / 2, cen + right * s / 2 - fwd * s / 2, cen + right * s / 2 + fwd * s / 2, cen - right * s / 2 + fwd * s / 2]
        out.append((c, 2 + rnd.randrange(2), [(0, 0), (1, 0), (1, 1), (0, 1)], 0.9, (1, 1)))

    if far:
        x = -6.1
        while x < 6.1:
            side_card(x + 1.1, rnd.uniform(-0.05, 0.05), rnd.uniform(-0.1, 0.1), 2.2, 0.0)
            x += 1.75
        x = -5.6
        while x <= 5.7:
            top_card(x, 0.0, 1.5)
            x += 1.4
        return out
    for line in (-0.2, 0.0, 0.2):
        x = -6.15 + rnd.uniform(0.0, 0.3)
        while x < 6.15:
            w = SIDE * rnd.uniform(0.9, 1.0)
            side_card(x + w / 2 - 0.1, line + rnd.uniform(-0.05, 0.05), math.radians(rnd.uniform(-22, 22)), w,
                      rnd.uniform(0.0, 0.12) * (1 if line > 0 else -1 if line < 0 else rnd.choice((-1, 1))))
            x += w * rnd.uniform(0.4, 0.55)
    for _ in range(14):
        side_card(rnd.uniform(-5.6, 5.6), rnd.uniform(-0.1, 0.1), math.radians(rnd.uniform(65, 115)), 0.85, 0.0)
    x = -5.9
    while x < 5.95:
        for y in (-0.14, 0.14):
            top_card(x + rnd.uniform(-0.15, 0.15), y + rnd.uniform(-0.05, 0.05), TOP * rnd.uniform(0.75, 0.9))
        x += 0.62
    return out


def crop_mesh(name, coll, mat, far):
    """All eight rows' cards: UVs in their atlas cells, normals up and out of each row, vertex colour = shade."""
    verts, faces, uvs, cols, nrms = [], [], [], [], []
    for r, y0 in enumerate(ROWS):
        rnd = random.Random(700 + r)
        for corners, cell, uv, foot, (su, sv) in cards_for_row(r, far):
            u0, v0 = (cell % 2) * 0.5, (cell // 2) * 0.5
            tint = Vector((rnd.uniform(0.94, 1.05), rnd.uniform(0.97, 1.03), rnd.uniform(0.88, 1.04)))
            k = len(verts)
            for p, (cu, cv) in zip(corners, uv):
                w = p + Vector((0, y0, 0))
                verts.append(w)
                # side cards show the cell up to their height (a lower crest crops the frame's empty top)
                if cell < 2:
                    cu, cv = 0.5 + (cu - 0.5) * su, min(1.0, cv * sv)
                uvs.append((u0 + 0.5 * (0.004 + 0.992 * cu), v0 + 0.5 * (0.004 + 0.992 * cv)))
                nn = Vector((0, (p.y) * 2.2, 1.0 + max(0.0, p.z - 0.3))).normalized()
                nrms.append(nn)
                s = foot + (1 - foot) * min(1.0, max(0.0, p.z / 1.05)) if cell < 2 else foot + rnd.uniform(-0.05, 0.08)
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
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    return ob


def crop_preview_material():
    m = bpy.data.materials.new("S_Leaves")
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tx = nt.nodes.new("ShaderNodeTexImage")
    tx.image = bpy.data.images.load(os.path.join(TEX, "T_FieldCrop_BC.png"), check_existing=True)
    tx.image.alpha_mode = "STRAIGHT"
    vc = nt.nodes.new("ShaderNodeVertexColor")
    vc.layer_name = "Col"
    nt.links.new(bt.mix(nt, tx.outputs["Color"], vc.outputs["Color"], 1.0, "MULTIPLY"), bsdf.inputs["Base Color"])
    mth = nt.nodes.new("ShaderNodeMath")
    mth.operation = "GREATER_THAN"
    mth.inputs[1].default_value = 0.5
    nt.links.new(tx.outputs["Alpha"], mth.inputs[0])
    nt.links.new(mth.outputs[0], bsdf.inputs["Alpha"])
    bsdf.inputs["Roughness"].default_value = 0.7
    return m


def main():
    bt.wipe()
    os.makedirs(TEX, exist_ok=True)
    high_c, game_c = wh.collection("High"), wh.collection("Game")
    mats = {"soil": soil_material(), "ear": ear_material(), "stalk": stalk_material(), "leaf": leaf_material(),
            "pebble": wh.stone_material(), "straw": flat("M_Straw", (0.30, 0.22, 0.09), 0.8, 120.0),
            "weed": flat("M_Weed", (0.06, 0.12, 0.025), 0.7)}
    if "--no-atlas" not in argv:
        build_atlas(mats)
    highs = land_high(high_c, mats)
    land_mat = bpy.data.materials.new("S_Plaster")
    body = land_low(game_c, land_mat)
    bpy.context.view_layer.update()
    if "--no-bake" not in argv:
        import bake_maps
        res = bake_maps.run(low=body.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness"],
                            res=RES, samples=SAMPLES, margin_px=12, extrusion=0.08, out=TEX, name="Field", pack_orm=True)
        print("BAKE", res["ok"], res.get("device"))
    wh.preview(land_mat, TEX, "Field")
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    root = bpy.data.objects.new("Field", None)
    game_c.objects.link(root)
    body.parent = root
    far = land_far(game_c, land_mat)
    far.parent = root
    far.hide_render = True
    crop_mat = crop_preview_material()
    croot = bpy.data.objects.new("FieldCrop", None)
    game_c.objects.link(croot)
    crop = crop_mesh("FieldCrop_Body", game_c, crop_mat, far=False)
    crop.parent = croot
    cfar = crop_mesh("FieldCrop_Far", game_c, crop_mat, far=True)
    cfar.parent = croot
    cfar.hide_render = True
    print("STATS land", wh.tris(body), "far", wh.tris(far), "| crop", wh.tris(crop), "far", wh.tris(cfar))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "Field.blend"))
    if "--no-export" not in argv:
        wh.export("Field", "Buildings", PROJECT)
        wh.export("FieldCrop", "Buildings", PROJECT)
        for src, dst in (("T_Field_BC", "Field_BaseColor"), ("T_Field_N", "Field_Normal"), ("T_Field_ORM", "Field_ORM"),
                         ("T_FieldCrop_BC", "FieldCrop_BaseColor")):
            shutil.copyfile(os.path.join(TEX, src + ".png"), os.path.join(OUT, dst + ".png"))
        # the foliage shader reads the atlas alone; flat normal and ORM complete the set (as the crowns', no warning)
        for dst, rgb in (("FieldCrop_Normal", (0.5, 0.5, 1.0)), ("FieldCrop_ORM", (1.0, 0.8, 0.0))):
            img = bpy.data.images.new(dst, 64, 64, alpha=False, is_data=True)
            img.pixels.foreach_set(np.tile(np.array(rgb + (1.0,), np.float32), 64 * 64))
            img.filepath_raw, img.file_format = os.path.join(OUT, dst + ".png"), "PNG"
            img.save()
        print("COPIED textures to", OUT)


main()
