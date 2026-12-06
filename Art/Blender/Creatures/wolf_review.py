"""Review sheet of the Blender wolf: the clay game mesh and the painted high model from many angles, at rest and in the
poses the game gives it (bite, snarl with the ears pinned, a trot stride).

  blender -b Art/Blender/Creatures/Wolf_geo.blend --python-exit-code 1 -P Art/Blender/Creatures/wolf_review.py -- \
      --out <abs sheet.png> [--set body|head|game] [--res 520] [--samples 20]
--set body (default): 16 views, the clay game mesh and the painted high model (from Wolf_geo.blend);
--set head: 16 close views of the face, closed and open;
--set game: the textured game mesh (from Wolf.blend), 16 views.
Poses go on the joints as PeacefulAnimalAI sets them (local rotation = rest * Euler), on the high model as well.
"""
import math
import os
import sys

import bpy
import numpy as np
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
argv = sys.argv[sys.argv.index("--") + 1:]


def arg(name, default=None):
    return argv[argv.index(name) + 1] if name in argv else default


OUT = arg("--out")
SET = arg("--set", "body")
RES = int(arg("--res", 520))
SAMPLES = int(arg("--samples", 20))

import creature_kit as ck  # noqa: E402
import Wolf  # noqa: E402
cr = Wolf.build()
C = np.array([[-1.0, 0, 0], [0, 0, -1.0], [0, 1.0, 0]])  # Blender = C @ Unity

sc = bpy.context.scene
sc.render.engine = "CYCLES"
sc.cycles.device = "GPU"
try:
    prefs = bpy.context.preferences.addons["cycles"].preferences
    prefs.compute_device_type = "OPTIX"
    prefs.get_devices()
    for d in prefs.devices:
        d.use = True
except Exception as e:  # noqa: BLE001
    print("gpu", e)
sc.cycles.samples = SAMPLES
sc.cycles.use_denoising = True
sc.render.resolution_x, sc.render.resolution_y = RES, int(RES * 0.75)
sc.view_settings.view_transform = "AgX"
world = bpy.data.worlds.new("w")
sc.world = world
world.use_nodes = True
world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.66, 0.85, 1)
world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.7
sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
sun.data.energy = 4.0
sun.data.angle = math.radians(3)
sun.rotation_euler = (math.radians(48), 0, math.radians(-35))
sc.collection.objects.link(sun)
ground_me = bpy.data.meshes.new("ground")
ground_me.from_pydata([(-40, -40, 0), (40, -40, 0), (40, 40, 0), (-40, 40, 0)], [], [(0, 1, 2, 3)])
ground = bpy.data.objects.new("ground", ground_me)
gm = bpy.data.materials.new("ground")
gm.use_nodes = True
next(n for n in gm.node_tree.nodes if n.type == "BSDF_PRINCIPLED").inputs["Base Color"].default_value = (0.13, 0.2, 0.08, 1)
ground_me.materials.append(gm)
sc.collection.objects.link(ground)
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
sc.collection.objects.link(cam)
sc.camera = cam

rig = bpy.data.objects["Rig"]
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o is not ground]
for o in meshes:
    o.hide_set(False)
low = [bpy.data.objects["Wolf_Body"]]
far = [o for o in meshes if o.name == "Wolf_Far"]
high = [o for o in meshes if o.name == "Wolf_High"]
for o in high:  # the high model with its painted coat (Col, fur, flow attributes)
    if not o.data.materials:
        o.data.materials.append(ck.high_material())


def show(objs):
    for o in meshes:
        o.hide_render = o not in objs


def pose(angles):
    """angles on top of the wolf's head carriage (Wolf.CARRIAGE, as the game adds it), unless --rest."""
    if "--rest" not in argv:
        angles = {k: tuple(np.add(Wolf.CARRIAGE.get(k, (0, 0, 0)), angles.get(k, (0, 0, 0))))
                  for k in set(angles) | set(Wolf.CARRIAGE)}
    posed = {}
    for n in cr.order:
        pos, R, parent = cr.bones[n]
        if parent is None:
            posed[n] = (pos, R)
            continue
        pp, pR, _ = cr.bones[parent]
        lpos, lR = pR.T @ (pos - pp), pR.T @ R
        qp, qR = posed[parent]
        posed[n] = (qp + qR @ lpos, qR @ lR @ ck.euler(angles.get(n, (0, 0, 0))))
    for n in cr.order:
        pos, R, _ = cr.bones[n]
        p2, R2 = posed[n]
        D = R2 @ R.T
        M = np.eye(4)
        M[:3, :3] = C @ D @ C.T
        M[:3, 3] = C @ (p2 - D @ pos)
        rig.pose.bones[n].matrix = Matrix(M.tolist()) @ rig.data.bones[n].matrix_local
        bpy.context.view_layer.update()
    return posed


def shoot(path, target, direction, dist, lens=50):
    d = Vector(direction).normalized()
    cam.data.lens = lens
    cam.location = Vector(target) + d * dist
    cam.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)


def hp(p):
    """A point on the head (head-local), found after the pose is set."""
    return ("Head", p)


c = (0, -0.05, 0.55)
head = hp((0, 0.0, 0.08))
face = hp((0, -0.01, 0.12))
legs = (0, -0.05, 0.15)
ph = math.pi / 4
STRIDE = {}
for i in range(4):
    off = 0 if i in (0, 3) else math.pi
    STRIDE[f"LegPivot_{i}"] = (math.sin(ph + off) * 28, 0, 0)
    STRIDE[f"Knee_{i}"] = (max(0.0, math.cos(ph + off)) * 45, 0, 0)
BITE = {"NeckPivot": (-22, 0, 0), "Head": (14, 0, 0), "Jaw": (26, 0, 0)}
SNARL = {"NeckPivot": (8, 0, 0), "Jaw": (10, 0, 0), "Ear_L": (-45, 0, 0), "Ear_R": (-45, 0, 0)}
OPEN = {"Jaw": (26, 0, 0)}

if SET == "body":
    views = [
        ("side L", {}, low, c, (1, 0, 0.06), 2.6), ("front 3/4 L", {}, low, c, (1, -1, 0.3), 2.7),
        ("front", {}, low, c, (0, -1, 0.1), 2.4), ("rear 3/4", {}, low, c, (-0.9, 1, 0.35), 2.7),
        ("top", {}, low, c, (0.001, -0.25, 1), 2.6), ("below", {}, low, c, (-0.9, -0.7, -0.25), 2.4),
        ("legs", {}, low, legs, (-1, -0.9, 0.15), 1.3), ("stride side", STRIDE, low, c, (-1, 0, 0.06), 2.6),
        ("head 3/4", {}, low, head, (0.8, -1, 0.2), 0.8), ("head front", {}, low, head, (0, -1, 0.08), 0.75),
        ("snarl 3/4", SNARL, low, hp((0, -0.03, 0.06)), (0.8, -1, 0.2), 0.85), ("bite profile", BITE, low, hp((0, -0.04, 0.06)), (1, -0.1, 0.05), 0.85),
        ("high side", {}, high, c, (1, 0, 0.06), 2.6), ("high 3/4", {}, high, c, (1, -1, 0.3), 2.7),
        ("high head 3/4", {}, high, head, (0.8, -1, 0.2), 0.8), ("high head front", {}, high, head, (0, -1, 0.08), 0.75),
    ]
elif SET == "head":
    eye_l = hp((-0.042, 0.023, 0.094))
    nose = hp((0, -0.01, 0.24))
    views = [
        ("front", {}, low, face, (0, -1, 0.06), 0.55), ("3/4 L", {}, low, face, (1, -1, 0.15), 0.55),
        ("profile L", {}, low, face, (1, 0, 0.03), 0.55), ("top", {}, low, face, (0.02, -0.35, 1), 0.58),
        ("chin", {}, low, face, (0.35, -0.8, -0.55), 0.5), ("back 3/4", {}, low, face, (1, 0.9, 0.45), 0.7),
        ("open 3/4", OPEN, low, face, (1, -1, 0.15), 0.55), ("open front", OPEN, low, face, (0, -1, 0.1), 0.55),
        ("open profile", OPEN, low, face, (1, 0, 0.0), 0.55), ("snarl front", SNARL, low, hp((0, -0.03, 0.12)), (0, -1, 0.15), 0.6),
        ("eye", {}, low, eye_l, (1, -0.6, 0.12), 0.18), ("nose", {}, low, nose, (0.5, -1, 0.25), 0.2),
        ("high front", {}, high, face, (0, -1, 0.06), 0.55), ("high 3/4", {}, high, face, (1, -1, 0.15), 0.55),
        ("high open 3/4", OPEN, high, face, (1, -1, 0.15), 0.55), ("high eye", {}, high, eye_l, (1, -0.6, 0.12), 0.18),
    ]
elif SET == "mouth":
    m = hp((0, -0.03, 0.17))
    views = [("closed 3/4", {}, low, m, (1, -1, 0.1), 0.3), ("closed profile", {}, low, m, (1, 0, 0.0), 0.3),
             ("closed front", {}, low, m, (0, -1, 0.0), 0.3), ("closed below", {}, low, m, (0.6, -0.5, -0.6), 0.3)]
elif SET == "jawdbg":
    views = [
        ("closed profile", {}, low, face, (1, 0, 0.0), 0.75), ("open profile", OPEN, low, face, (1, 0, 0.0), 0.75),
        ("open below", OPEN, low, face, (0.8, -0.6, -0.6), 0.75), ("open front", OPEN, low, face, (0.2, -1, 0.1), 0.75),
    ]
else:  # game: the textured game mesh
    views = [
        ("side L", {}, low, c, (1, 0, 0.06), 2.6), ("front 3/4 L", {}, low, c, (1, -1, 0.3), 2.7),
        ("front 3/4 R", {}, low, c, (-1, -1, 0.3), 2.7), ("front", {}, low, c, (0, -1, 0.1), 2.4),
        ("rear 3/4", {}, low, c, (-0.9, 1, 0.35), 2.7), ("back", {}, low, c, (0, 1, 0.15), 2.4),
        ("top", {}, low, c, (0.001, -0.25, 1), 2.6), ("legs", {}, low, legs, (-1, -0.9, 0.15), 1.3),
        ("head 3/4", {}, low, head, (0.8, -1, 0.2), 0.8), ("head front", {}, low, head, (0, -1, 0.08), 0.75),
        ("head profile", {}, low, head, (1, 0, 0.05), 0.75), ("snarl 3/4", SNARL, low, hp((0, -0.03, 0.06)), (0.8, -1, 0.2), 0.85),
        ("bite profile", BITE, low, hp((0, -0.04, 0.06)), (1, -0.1, 0.05), 0.85), ("open front", OPEN, low, face, (0, -1, 0.1), 0.6),
        ("stride side", STRIDE, low, c, (-1, 0, 0.06), 2.6), ("far mesh", {}, far, c, (1, -1, 0.3), 2.7),
    ]

tmp = os.path.join(os.path.dirname(OUT), "_views")
os.makedirs(tmp, exist_ok=True)
shots = []
for i, (label, p, objs, t, d, dist) in enumerate(views):
    posed = pose(p)
    if isinstance(t[0], str):
        bp, bR = posed[t[0]]
        t = tuple(ck.u2b(bp + bR @ np.asarray(t[1], float)))
    show(objs + [ground])
    path = os.path.join(tmp, f"{i:02d}.png")
    shoot(path, t, d, dist)
    shots.append(path)
pose({})

imgs = [bpy.data.images.load(s) for s in shots]
w, h = imgs[0].size
cols = 4
rows = (len(imgs) + cols - 1) // cols
sheet = np.zeros((rows * h, cols * w, 4), np.float32)
for i, im in enumerate(imgs):
    px = np.array(im.pixels[:], np.float32).reshape(h, w, 4)
    r, cc = i // cols, i % cols
    sheet[(rows - 1 - r) * h:(rows - r) * h, cc * w:(cc + 1) * w] = px
out = bpy.data.images.new("sheet", cols * w, rows * h, alpha=True)
out.pixels = sheet.ravel()
out.filepath_raw = OUT
out.file_format = "PNG"
out.save()
for s in shots:
    os.remove(s)
os.rmdir(tmp)
print("SHEET", OUT, [v[0] for v in views])
