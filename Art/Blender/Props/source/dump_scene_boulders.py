"""Dumps the four FacetedBoulder_k meshes embedded in SampleScene.unity to OBJ (welded positions, Unity axes)."""
import re, struct, sys, os

scene, out = sys.argv[1], sys.argv[2]
text = open(scene, encoding="utf-8").read()
os.makedirs(out, exist_ok=True)
for m in re.finditer(r"m_Name: (FacetedBoulder_\d)\n", text):
    name = m.group(1)
    chunk = text[m.end():m.end() + 400000]
    ib = re.search(r"m_IndexBuffer: ([0-9a-f]+)", chunk).group(1)
    vc = int(re.search(r"m_VertexCount: (\d+)", chunk).group(1))
    vd = re.search(r"_typelessdata: ([0-9a-f]+)", chunk).group(1)
    data = bytes.fromhex(vd)
    stride = len(data) // vc
    idx = struct.unpack("<%dH" % (len(ib) // 4), bytes.fromhex(ib))
    pos = [struct.unpack_from("<3f", data, i * stride) for i in range(vc)]
    # weld
    key, verts, remap = {}, [], []
    for p in pos:
        k = tuple(round(c, 5) for c in p)
        if k not in key:
            key[k] = len(verts); verts.append(p)
        remap.append(key[k])
    with open(os.path.join(out, name + ".obj"), "w") as f:
        for v in verts:
            f.write("v %.6f %.6f %.6f\n" % v)
        for t in range(0, len(idx), 3):
            a, b, c = remap[idx[t]] + 1, remap[idx[t + 1]] + 1, remap[idx[t + 2]] + 1
            f.write("f %d %d %d\n" % (a, b, c))
    xs = [v[0] for v in verts]; ys = [v[1] for v in verts]; zs = [v[2] for v in verts]
    print(name, "stride", stride, "verts", len(verts), "tris", len(idx) // 3,
          "x %.3f..%.3f y %.3f..%.3f z %.3f..%.3f" % (min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)))
