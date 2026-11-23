"""Review sheet of a game model in Blender (Cycles, sunny steppe light), as in docs/MODELS.md §6.

  blender -b Art/Blender/<Cat>/<Model>.blend --python-exit-code 1 -P Art/Blender/review_render.py -- \
      --root <Model> --out <sheet.png> [--res 640] [--samples 48] [--close x,y,z]
Renders front 3/4, back 3/4, side, top-front and a close-up (looking at --close, default the model's front centre),
plus the far mesh (<Model>_Far) alone, into one 3x2 sheet. Hidden-for-render objects stay hidden.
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


ROOT = arg("--root")
OUT = arg("--out")
RES = int(arg("--res", 640))
SAMPLES = int(arg("--samples", 48))

sc = bpy.context.scene
roots = [bpy.data.objects[r] for r in ROOT.split(",")]  # several roots: one model in pieces (a tree's wood and crown)
parts = [o for root in roots for o in root.children_recursive if o.type == "MESH"]
fars = [o for o in parts if o.name.endswith("_Far")]
far = fars[0] if fars else None
near = [o for o in parts if o not in fars]

bpy.context.view_layer.update()
pts = [o.matrix_world @ Vector(c) for o in near for c in o.bound_box]
lo = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
hi = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
centre, size = (lo + hi) / 2, (hi - lo).length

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
sc.render.film_transparent = False
sc.view_settings.view_transform = "AgX"
try:
    sc.view_settings.look = "AgX - Medium High Contrast"
except TypeError:
    pass

# light: warm sun, blue-ish sky, grass-coloured ground
world = bpy.data.worlds.new("Review")
sc.world = world
bg = next(n for n in world.node_tree.nodes if n.type == "BACKGROUND")
grad = world.node_tree.nodes.new("ShaderNodeTexGradient")
tc = world.node_tree.nodes.new("ShaderNodeTexCoord")
sep = world.node_tree.nodes.new("ShaderNodeSeparateXYZ")
world.node_tree.links.new(tc.outputs["Generated"], sep.inputs[0])
rampn = world.node_tree.nodes.new("ShaderNodeValToRGB")
world.node_tree.links.new(sep.outputs["Z"], rampn.inputs["Fac"])
rampn.color_ramp.elements[0].color = (0.16, 0.18, 0.11, 1)
rampn.color_ramp.elements[0].position = 0.49
rampn.color_ramp.elements[1].color = (0.42, 0.6, 0.95, 1)
rampn.color_ramp.elements[1].position = 0.56
world.node_tree.links.new(rampn.outputs["Color"], bg.inputs["Color"])
bg.inputs["Strength"].default_value = 0.9
sun_data = bpy.data.lights.new("Sun", "SUN")
sun_data.energy, sun_data.angle, sun_data.color = 4.2, math.radians(2.0), (1.0, 0.93, 0.82)
sun = bpy.data.objects.new("Sun", sun_data)
sc.collection.objects.link(sun)
sun.rotation_euler = (math.radians(50), 0, math.radians(-35))
ground_me = bpy.data.meshes.new("Ground")
s = size * 6
ground_me.from_pydata([(-s, -s, 0), (s, -s, 0), (s, s, 0), (-s, s, 0)], [], [(0, 1, 2, 3)])
ground = bpy.data.objects.new("Ground", ground_me)
sc.collection.objects.link(ground)
gm = bpy.data.materials.new("GroundMat")
gb = next(n for n in gm.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
gb.inputs["Base Color"].default_value = (0.11, 0.13, 0.06, 1)
gb.inputs["Roughness"].default_value = 0.95
ground_me.materials.append(gm)
ground.location.z = lo.z

cam_data = bpy.data.cameras.new("Cam")
cam = bpy.data.objects.new("Cam", cam_data)
sc.collection.objects.link(cam)
sc.camera = cam


def shot(direction, dist, target, lens=50, label=""):
    d = Vector(direction).normalized()
    cam.location = target + d * dist
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    cam_data.lens = lens
    path = os.path.join(os.path.dirname(OUT), f"_shot_{label}.png")
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    img = bpy.data.images.load(path)
    a = np.array(img.pixels[:], dtype=np.float32).reshape(RES, RES, 4)
    bpy.data.images.remove(img)
    os.remove(path)
    return a


close = Vector([float(v) for v in arg("--close").split(",")]) if arg("--close") else \
    Vector((centre.x, lo.y, centre.z))
d = size * 1.25
tiles = []
for o in near:
    o.hide_render = False
for f in fars:
    f.hide_render = True
for o in bpy.data.objects:  # everything else in the file stays out of the shots
    if o.type == "MESH" and o not in parts:
        o.hide_render = True
tiles.append(shot((-0.75, -1.0, 0.55), d, centre, 50, "front34"))
tiles.append(shot((0.9, 0.8, 0.6), d, centre, 50, "back34"))
tiles.append(shot((1.0, -0.05, 0.25), d, centre, 50, "side"))
tiles.append(shot((-0.2, -0.6, 1.0), d, centre, 50, "top"))
tiles.append(shot((-0.35, -1.0, 0.35), size * 0.42, close, 50, "close"))
if far:
    for o in near:
        o.hide_render = True
    for f in fars:
        f.hide_render = False
    tiles.append(shot((-0.75, -1.0, 0.55), d, centre, 50, "far"))
while len(tiles) < 6:
    tiles.append(np.ones((RES, RES, 4), dtype=np.float32) * 0.8)
row0 = np.concatenate(tiles[3:6], axis=1)  # Blender images are bottom-up: the first row goes last
row1 = np.concatenate(tiles[0:3], axis=1)
sheet = np.concatenate([row0, row1], axis=0)
img = bpy.data.images.new("Sheet", RES * 3, RES * 2, alpha=False)
img.pixels.foreach_set(sheet.ravel())
img.filepath_raw, img.file_format = OUT, "PNG"
img.save()
print("SHEET", OUT)
