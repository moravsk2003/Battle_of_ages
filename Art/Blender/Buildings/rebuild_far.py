"""Rebuild a model's distant mesh from its _Body (planar dissolve keeps flat faces and UVs; collapse tore the roof) and
export the FBX, without baking again.
  blender -b Art/Blender/<Cat>/<Model>.blend -P Art/Blender/Buildings/rebuild_far.py -- --root <Model> --angle 8 --out <fbx>
"""
import math
import os
import sys

import bpy

argv = sys.argv[sys.argv.index("--") + 1:]
root = argv[argv.index("--root") + 1]
angle = float(argv[argv.index("--angle") + 1]) if "--angle" in argv else 8.0
out = argv[argv.index("--out") + 1]
body, old = bpy.data.objects[f"{root}_Body"], bpy.data.objects.get(f"{root}_Far")
far = body.copy()
far.data = body.data.copy()
body.users_collection[0].objects.link(far)
mod = far.modifiers.new("dec", "DECIMATE")
mod.decimate_type = "DISSOLVE"
mod.angle_limit = math.radians(angle)
mod.delimit = {"UV"}
bpy.context.view_layer.update()
me = bpy.data.meshes.new_from_object(far.evaluated_get(bpy.context.evaluated_depsgraph_get()))
far.modifiers.clear()
far.data = me
if old is not None:
    bpy.data.objects.remove(old, do_unlink=True)
far.name = me.name = f"{root}_Far"
far.parent = bpy.data.objects[root]
far.hide_render = True
print("FAR tris", sum(len(p.vertices) - 2 for p in me.polygons), "body", sum(len(p.vertices) - 2 for p in body.data.polygons))
bpy.ops.wm.save_mainfile()
sys.path.insert(0, os.path.join(os.path.expanduser("~"), ".claude", "skills", "blender-export-pipelines", "scripts"))
import export_asset  # noqa: E402
r = export_asset.run(preset="unity", objects=[root], out=out, set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
print("EXPORT", r["ok"], [f["objects"] for f in r["files"]])
