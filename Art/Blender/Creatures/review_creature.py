"""Many-angle review sheet of a Blender animal (game mesh with its baked maps), in rest and in the game's poses.

  blender -b Art/Blender/Creatures/<Animal>.blend --python-exit-code 1 -P Art/Blender/Creatures/review_creature.py -- \
      --module Deer --out <abs sheet.png> [--res 560] [--samples 24]
16 views on a 4x4 sheet: rest pose from both front three-quarters, both sides, front, back, rear three-quarter, top and
below; head three-quarter and profile; legs and hooves; grazing (neck down 85 deg, head 22 deg, as PeacefulAnimalAI)
from the side and the front; mid-stride; the distant mesh. The poses are applied to the game joints exactly as the AI
does (local rotation = rest * Euler), so the skin weights are checked before the game.
"""
import importlib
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


MODULE = arg("--module", "Deer")
OUT = arg("--out")
RES = int(arg("--res", 560))
SAMPLES = int(arg("--samples", 24))
FOCUS = arg("--focus", "body")  # body: the 16 views below; head: 12 close views of the face

import creature_kit as ck  # noqa: E402
mod = importlib.import_module(MODULE)
cr = mod.build()
NAME = MODULE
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
gm.diffuse_color = (0.16, 0.24, 0.1, 1)
gm.use_nodes = True
next(n for n in gm.node_tree.nodes if n.type == "BSDF_PRINCIPLED").inputs["Base Color"].default_value = (0.13, 0.2, 0.08, 1)
ground_me.materials.append(gm)
sc.collection.objects.link(ground)
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
sc.collection.objects.link(cam)
sc.camera = cam
cam.data.lens = 50

rig = bpy.data.objects["Rig"]
meshes = [o for o in bpy.data.objects if o.type == "MESH" and o not in (ground,)]
near = [o for o in meshes if o.parent == rig and not o.name.endswith("Far")]
far = [o for o in meshes if o.parent == rig and o.name.endswith("Far")]
high = [o for o in meshes if o.users_collection and o.users_collection[0].name == "High"]


def show(objs):
    for o in meshes:
        o.hide_render = o not in objs


def pose(angles):
    """angles: joint -> Unity Euler on top of its rest (as PeacefulAnimalAI sets localRotation = rest * Euler)."""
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


def shoot(path, target, direction, dist, lens=50):
    d = Vector(direction).normalized()
    cam.data.lens = lens
    cam.location = Vector(target) + d * dist
    cam.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)


c = (0, -0.1, 1.0)
head = tuple(ck.u2b(cr.bones["Head"][0]) + np.array((0, -0.08, 0)))
legs = (0, -0.1, 0.28)
graze_c = (0, -0.3, 0.8)
GRAZE = {"NeckPivot": (85, 0, 0), "Head": (22, 0, 0)}
ph = math.pi / 4
STRIDE = {}
for i in range(4):
    off = 0 if i in (0, 3) else math.pi
    STRIDE[f"LegPivot_{i}"] = (math.sin(ph + off) * 28, 0, 0)
    STRIDE[f"Knee_{i}"] = (max(0.0, math.cos(ph + off)) * 45, 0, 0)

views = [  # (label, pose, objects, target, direction, distance)
    ("front 3/4 L", {}, near, c, (1, -1, 0.3), 3.8), ("front 3/4 R", {}, near, c, (-1, -1, 0.3), 3.8),
    ("side L", {}, near, c, (1, 0, 0.06), 3.6), ("side R", {}, near, c, (-1, 0, 0.06), 3.6),
    ("front", {}, near, c, (0, -1, 0.12), 3.4), ("back", {}, near, c, (0, 1, 0.15), 3.4),
    ("rear 3/4", {}, near, c, (0.9, 1, 0.35), 3.6), ("top", {}, near, c, (0.001, -0.25, 1), 3.6),
    ("below", {}, near, c, (-0.9, -0.7, -0.25), 3.4), ("head 3/4", {}, near, head, (0.8, -1, 0.25), 0.95),
    ("head profile", {}, near, head, (1, 0, 0.05), 0.85), ("legs", {}, near, legs, (-1, -0.9, 0.15), 1.8),
    ("graze side", GRAZE, near, graze_c, (1, -0.15, 0.12), 3.4), ("graze front 3/4", GRAZE, near, graze_c, (-0.9, -1, 0.4), 3.2),
    ("stride side", STRIDE, near, c, (-1, 0, 0.06), 3.6), ("far mesh", {}, far, c, (1, -1, 0.3), 3.8),
]
if FOCUS == "head":
    def hp(p):
        return tuple(ck.u2b(cr.to_root("Head", p)))
    face = hp((0, -0.02, 0.11))
    eye_l = hp((-0.06, 0.022, 0.079))
    nose = hp((0, -0.06, 0.25))
    ear_l = tuple(ck.u2b(cr.to_root("Ear_L", (0, 0.09, 0))))
    views = [
        ("front", {}, near, face, (0, -1, 0.06), 0.62), ("3/4 L", {}, near, face, (1, -1, 0.15), 0.62),
        ("3/4 R", {}, near, face, (-1, -1, 0.15), 0.62), ("profile L", {}, near, face, (1, 0, 0.03), 0.6),
        ("profile R", {}, near, face, (-1, 0, 0.03), 0.6), ("top", {}, near, face, (0.02, -0.35, 1), 0.62),
        ("chin", {}, near, face, (0.35, -0.8, -0.55), 0.55), ("back 3/4", {}, near, face, (1, 0.9, 0.45), 0.75),
        ("eye", {}, near, eye_l, (1, -0.45, 0.12), 0.2), ("nose", {}, near, nose, (0.5, -1, 0.25), 0.22),
        ("ear", {}, near, ear_l, (0.55, -1, 0.15), 0.4), ("high 3/4 L", {}, high, face, (1, -1, 0.15), 0.62),
    ]
tmp = os.path.join(os.path.dirname(OUT), "_views")
os.makedirs(tmp, exist_ok=True)
shots = []
for i, (label, p, objs, t, d, dist) in enumerate(views):
    pose(p)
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
