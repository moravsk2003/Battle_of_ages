"""Overlay of the wolf's side silhouette (orthographic, in the game's head carriage) on a side-view reference picture,
at the reference's scale, to check proportions against a real wolf.

  blender -b Art/Blender/Creatures/Wolf_geo.blend -P Art/Blender/Creatures/wolf_overlay.py -- --ref <side.png|jpg>
      --ground <px> --px-per-m <px> --paw-x <px> [--paw-z 0.29] [--out <png>] [--mesh Wolf_Body]
--ground: the ground line's pixel row; --px-per-m: the reference's scale; --paw-x: the pixel column of the front paw,
which stands at --paw-z in the game's VisualModel (z forward). The reference faces right.
"""
import os
import sys

import bpy
import numpy as np
from mathutils import Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
argv = sys.argv[sys.argv.index("--") + 1:]


def arg(name, default=None):
    return argv[argv.index(name) + 1] if name in argv else default


REF = arg("--ref")
GROUND, PPM, PAW_X = float(arg("--ground")), float(arg("--px-per-m")), float(arg("--paw-x"))
PAW_Z = float(arg("--paw-z", 0.29))
VIEW = arg("--view", "side")      # side: --paw-x / --paw-z place it; front: --center-x is the wolf's middle
CENTER_X = float(arg("--center-x", 0))
OUT = arg("--out", os.path.join(HERE, "review", "wolf", "overlay.png"))
MESH = arg("--mesh", "Wolf_Body")

import creature_kit as ck  # noqa: E402
import Wolf  # noqa: E402
cr = Wolf.build()
C = np.array([[-1.0, 0, 0], [0, 0, -1.0], [0, 1.0, 0]])
rig = bpy.data.objects["Rig"]


def pose(angles):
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


pose(Wolf.CARRIAGE)
ref = bpy.data.images.load(REF)
W, H = ref.size
sc = bpy.context.scene
sc.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y = W, H
sc.render.film_transparent = True
sc.view_settings.view_transform = "Standard"
flat = bpy.data.materials.new("flat")
flat.use_nodes = True
nt = flat.node_tree
for n in list(nt.nodes):
    nt.nodes.remove(n)
em = nt.nodes.new("ShaderNodeEmission")
em.inputs["Color"].default_value = (1, 0, 0, 1)
out = nt.nodes.new("ShaderNodeOutputMaterial")
nt.links.new(em.outputs[0], out.inputs[0])
for o in bpy.data.objects:
    if o.type == "MESH":
        o.hide_render = o.name != MESH
        if o.name == MESH:
            o.data.materials.clear()
            o.data.materials.append(flat)
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
sc.collection.objects.link(cam)
sc.camera = cam
cam.data.type = "ORTHO"
cam.data.ortho_scale = max(W, H) / PPM
# the image centre in game metres: z ahead of the front paw, y above the ground; the camera on the wolf's right
zc = PAW_Z + (W / 2 - PAW_X) / PPM
yc = (GROUND - H / 2) / PPM
if VIEW == "front":  # from ahead of the wolf (Blender -Y), its right side on the picture's left
    xc = (W / 2 - CENTER_X) / PPM  # the picture's right is the wolf's left (Unity -x = Blender +x)
    cam.location = (xc, -5.0, yc)
    cam.rotation_euler = (np.pi / 2, 0, 0)
else:
    cam.location = (-5.0, -zc, yc)
    cam.rotation_euler = (np.pi / 2, 0, -np.pi / 2)
sc.render.filepath = os.path.join(os.path.dirname(OUT), "_sil.png")
bpy.ops.render.render(write_still=True)
sil = bpy.data.images.load(sc.render.filepath)
a = np.array(sil.pixels[:], np.float32).reshape(H, W, 4)
r = np.array(ref.pixels[:], np.float32).reshape(H, W, ref.channels)[..., :3]
alpha = a[..., 3:4] * 0.45
comp = r * (1 - alpha) + np.array((0.85, 0.1, 0.1)) * alpha
img = bpy.data.images.new("ov", W, H)
img.pixels = np.concatenate([comp, np.ones((H, W, 1), np.float32)], axis=2).ravel()
img.filepath_raw = OUT
img.file_format = "PNG"
img.save()
os.remove(sc.render.filepath)
print("OVERLAY", OUT, "camera z", round(zc, 3), "y", round(yc, 3))
