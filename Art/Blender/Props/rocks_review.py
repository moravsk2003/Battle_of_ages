"""Review sheet of the rocks in Blender (Cycles, sunny steppe light), as they stand in the game.

  blender -b Art/Blender/Props/Rocks.blend --python-exit-code 1 -P Art/Blender/Props/rocks_review.py -- \
      --roots Boulder0,Boulder1,Boulder2,Boulder3 --out <sheet.png> [--scale 1.8,2.0,1.35] [--sink 0.15] [--res 640]
Each root is scaled as the scene scales it (Blender axes) and sunk into the ground as the scatter sinks it. Six views:
the row from the front 3/4 and from behind, top-down, two close-ups, and the far meshes in a row. A 1.8 m post for scale.
"""
import math
import os
import sys

import bpy
import numpy as np
from mathutils import Vector

argv = sys.argv[sys.argv.index("--") + 1:]


def arg(name, default=None):
    return argv[argv.index(name) + 1] if name in argv else default


ROOTS = arg("--roots").split(",")
OUT = arg("--out")
RES = int(arg("--res", 640))
SAMPLES = int(arg("--samples", 48))
SCALE = Vector([float(x) for x in arg("--scale", "1.8,2.0,1.35").split(",")])
SINK = float(arg("--sink", 0.15))
GAP = float(arg("--gap", 4.6))

sc = bpy.context.scene
roots = [bpy.data.objects[r] for r in ROOTS]
for i, r in enumerate(roots):
    r.location = ((i - (len(roots) - 1) / 2) * GAP * SCALE.x / 1.8, 0, -SINK)
    r.rotation_euler = (0, 0, math.radians(20 * i))
    r.scale = SCALE
for o in bpy.data.objects:
    if o.type == "MESH":
        o.hide_render = True
near = [c for r in roots for c in r.children if c.type == "MESH" and not c.name.endswith("_Far")]
fars = [c for r in roots for c in r.children if c.type == "MESH" and c.name.endswith("_Far")]

sc.render.engine = "CYCLES"
try:
    prefs = bpy.context.preferences.addons["cycles"].preferences
    prefs.compute_device_type = "OPTIX"
    prefs.refresh_devices()
    for d in prefs.devices:
        d.use = d.type != "CPU"
    sc.cycles.device = "GPU"
except Exception:
    pass
sc.cycles.samples = SAMPLES
sc.cycles.use_denoising = True
sc.render.resolution_x = sc.render.resolution_y = RES
sc.view_settings.view_transform = "AgX"
try:
    sc.view_settings.look = "AgX - Medium High Contrast"
except TypeError:
    pass

world = bpy.data.worlds.new("Review")
sc.world = world
bg = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
bg.inputs["Color"].default_value = (0.42, 0.6, 0.95, 1)
bg.inputs["Strength"].default_value = 0.9
sun_data = bpy.data.lights.new("Sun", "SUN")
sun_data.energy, sun_data.angle, sun_data.color = 4.2, math.radians(2.0), (1.0, 0.93, 0.82)
sun = bpy.data.objects.new("Sun", sun_data)
sc.collection.objects.link(sun)
sun.rotation_euler = (math.radians(50), 0, math.radians(-35))
s = 60
gme = bpy.data.meshes.new("Ground")
gme.from_pydata([(-s, -s, 0), (s, -s, 0), (s, s, 0), (-s, s, 0)], [], [(0, 1, 2, 3)])
ground = bpy.data.objects.new("Ground", gme)
sc.collection.objects.link(ground)
gm = bpy.data.materials.new("GroundMat")
gb = next(n for n in gm.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
gb.inputs["Base Color"].default_value = (0.11, 0.13, 0.06, 1)
gb.inputs["Roughness"].default_value = 0.95
gme.materials.append(gm)
bpy.ops.mesh.primitive_cylinder_add(radius=0.12, depth=1.8, location=(roots[-1].location.x + 2.6, 0.6, 0.9))
post = bpy.context.active_object
pm = bpy.data.materials.new("Post")
next(n for n in pm.node_tree.nodes if n.type == "BSDF_PRINCIPLED").inputs["Base Color"].default_value = (0.5, 0.06, 0.04, 1)
post.data.materials.append(pm)

cam_data = bpy.data.cameras.new("Cam")
cam = bpy.data.objects.new("Cam", cam_data)
sc.collection.objects.link(cam)
sc.camera = cam


def shot(pos, target, lens, label):
    cam.location = Vector(pos)
    cam.rotation_euler = (Vector(target) - cam.location).to_track_quat("-Z", "Y").to_euler()
    cam_data.lens = lens
    path = os.path.join(os.path.dirname(OUT), f"_shot_{label}.png")
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    img = bpy.data.images.load(path)
    a = np.array(img.pixels[:], dtype=np.float32).reshape(RES, RES, 4)
    bpy.data.images.remove(img)
    os.remove(path)
    return a


def show(objs):
    for o in near + fars:
        o.hide_render = o not in objs


width = GAP * SCALE.x / 1.8 * len(roots)
tiles = []
show(near)
tiles.append(shot((-width * 0.35, -width * 0.95, width * 0.32), (0, 0, 0.5), 40, "row"))
tiles.append(shot((width * 0.3, width * 0.95, width * 0.3), (0, 0, 0.5), 40, "back"))
tiles.append(shot((0, -width * 0.25, width * 1.05), (0, 0, 0), 40, "top"))
r0, r2 = roots[0].location, roots[2].location
tiles.append(shot(r0 + Vector((-1.6, -3.4, 1.6)), r0 + Vector((0, 0, 0.6)), 45, "close0"))
tiles.append(shot(r2 + Vector((2.2, 3.0, 1.3)), r2 + Vector((0, 0, 0.6)), 45, "close2"))
show(fars)
tiles.append(shot((-width * 0.35, -width * 0.95, width * 0.32), (0, 0, 0.5), 40, "far"))
row0 = np.concatenate(tiles[3:6], axis=1)  # Blender images are bottom-up: the first row goes last
row1 = np.concatenate(tiles[0:3], axis=1)
sheet = np.concatenate([row0, row1], axis=0)
img = bpy.data.images.new("Sheet", RES * 3, RES * 2, alpha=False)
img.pixels.foreach_set(sheet.ravel())
img.filepath_raw, img.file_format = OUT, "PNG"
img.save()
print("SHEET", OUT)
