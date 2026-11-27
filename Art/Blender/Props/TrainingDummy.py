"""Training dummy for Battle of Ages (docs/MODELS.md): a detailed high model baked onto a light game mesh.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/TrainingDummy.py -- [--res 2048] [--samples 64] [--no-export]
Writes Art/Blender/Props/TrainingDummy.blend, textures/T_TrainingDummy_{BC,N,AO,R,ORM}.png, Assets/Models/Props/TrainingDummy.fbx
and its texture set (TrainingDummy_BaseColor / _Normal / _ORM .png).

The scene's dummy (SetupSteppeEnvironmentTool: a 2.1 m post, cross beam at 1.45 m, head at 2.15 m, capsule collider 2.2 m
high, radius 0.55) rebuilt as a real one: a sheaf of straw tied at the waist on a rough pole, straw arms on a cross bar
tied at the shoulders and wrists, a burlap tabard over the chest with a faded painted target (the old one's red and
white rings) and two slashes with straw poking out, a burlap-sack head tied at the neck, a patch sewn on the back, the
pole's foot in a mound of trampled earth wedged with stones.
Parts: TrainingDummy_Body (the mound, still) and TrainingDummy_Post (everything on the pole: DummyWiggleAnimation rocks
it on hits, pivot at the pole's foot on the ground), TrainingDummy_Far (one mesh, rest pose).
Blender axes: front = -Y, up = +Z, 1 unit = 1 m.
"""
import math
import os
import random
import shutil
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, noise
from mathutils.bvhtree import BVHTree

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers, skill paths, PROJECT)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
TEX = os.path.join(HERE, "textures")
NAME = "TrainingDummy"

# ---- dimensions (metres) ----
TORSO_Q = 0.80            # torso depth / width (flatter front to back)
ARM_Z = 1.50              # the cross bar (old cross beam 1.45, 1.35 long)
TARGET = (0.0, 1.42)      # painted target centre (x, z) on the front
TARGET_R = (0.055, 0.115, 0.19)  # red bull, white ring, red ring
TABARD_HALF = math.radians(62)   # each tabard panel spans +-62 deg round the front / the back
TABARD_OFF = 0.011        # tabard over the straw
LOW_OFF = 0.008           # game mesh over the straw (the bake's cage covers ropes and tabard)
HEM_Z = 1.09
# (x, z, angle, half length) of the slashes on the front
TEARS = ((-0.125, 1.67, math.radians(28), 0.042), (0.16, 1.20, math.radians(-22), 0.036))

# straw sheaf profile (z, r): from the pole under the skirt out to the ragged rim, up the outside to the pole on top
TORSO = [(0.93, 0.072), (0.90, 0.14), (0.86, 0.215), (0.805, 0.285),
         (0.84, 0.276), (0.90, 0.236), (0.96, 0.192), (1.00, 0.174), (1.04, 0.186), (1.10, 0.226), (1.18, 0.258),
         (1.28, 0.278), (1.40, 0.286), (1.52, 0.283), (1.62, 0.269), (1.70, 0.248), (1.77, 0.21), (1.82, 0.163),
         (1.85, 0.112), (1.866, 0.074)]
RIM_INDEX = 3             # TORSO[3] is the skirt's rim
HEAD = [(1.935, 0.095), (1.955, 0.14), (1.99, 0.185), (2.05, 0.215), (2.13, 0.228), (2.21, 0.22), (2.27, 0.203),
        (2.32, 0.183), (2.36, 0.168)]
HEM = [(1.925, 0.092), (1.892, 0.12), (1.858, 0.145), (1.861, 0.156), (1.89, 0.134), (1.925, 0.112), (1.955, 0.098)]
ARM = [(0.17, 0.07), (0.24, 0.078), (0.29, 0.081), (0.31, 0.067), (0.33, 0.08), (0.40, 0.088), (0.47, 0.083),
       (0.505, 0.071), (0.52, 0.058), (0.535, 0.068), (0.55, 0.071)]
MOUND = [(-0.045, 0.34), (-0.012, 0.31), (0.012, 0.27), (0.03, 0.21), (0.045, 0.15), (0.054, 0.10), (0.056, 0.075)]


def head_q(z):
    """Head depth / width: round below, flattening to the sack's closed seam on top (a ridge along X)."""
    t = min(1.0, max(0.0, (z - 2.18) / (2.36 - 2.18)))
    return 0.88 - 0.5 * t * t


# ---------------------------------------------------------------- generic helpers
def collection(name):
    c = bpy.data.collections.get(name) or bpy.data.collections.new(name)
    if c.name not in bpy.context.scene.collection.children:
        bpy.context.scene.collection.children.link(c)
    return c


def catmull(p0, p1, p2, p3, t):
    t2, t3 = t * t, t * t * t
    return 0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3)


def resample(prof, step, keep=()):
    """Smooth (Catmull-Rom) profile points about step apart; returns [(z, r, nz, nr)] with the outward normal of a
    profile walked with the solid on its right. Points whose index is in keep stay corners (the skirt's rim)."""
    pts = [Vector((r, z)) for z, r in prof]
    out = []
    for i in range(len(pts) - 1):
        p0 = pts[i] if i in keep else pts[max(i - 1, 0)]
        p3 = pts[i + 1] if (i + 1) in keep else pts[min(i + 2, len(pts) - 1)]
        n = max(1, int((pts[i + 1] - pts[i]).length / step + 0.5))
        for k in range(n):
            out.append(catmull(p0, pts[i], pts[i + 1], p3, k / n))
    out.append(pts[-1])
    res = []
    for i, p in enumerate(out):
        a, b = out[max(i - 1, 0)], out[min(i + 1, len(out) - 1)]
        d = (b - a).normalized()
        res.append((p.y, p.x, -d.x, d.y))  # normal (nz, nr) = (-dr, dz)
    return res


def offset(prof, off):
    return [(z + nz * off, r + nr * off, nz, nr) for z, r, nz, nr in prof]


def lathe(bm, prof, sides, q=1.0, dr=None, dz=None, cap0=False, cap1=False, frame=Matrix(), phase=0.0, layers=None,
          values=None):
    """Surface of revolution round local Z: rings of an ellipse (x radius r, y radius r * q). prof = [(z, r, ...)].
    dr(a, z, k) / dz(a, z, k) add detail; faces face out for a profile walked with the solid on its right."""
    rings = []
    for k, row in enumerate(prof):
        z, r = row[0], row[1]
        qq = q(z) if callable(q) else q
        ring = []
        for j in range(sides):
            a = phase + 2 * math.pi * j / sides
            d = dr(a, z, k) if dr else 0.0
            h = dz(a, z, k) if dz else 0.0
            ring.append(bm.verts.new(frame @ Vector((math.cos(a) * (r + d), math.sin(a) * (r * qq + d), z + h))))
        rings.append(ring)
    faces = []
    for k in range(len(rings) - 1):
        for j in range(sides):
            faces.append(bm.faces.new((rings[k][j], rings[k][(j + 1) % sides], rings[k + 1][(j + 1) % sides],
                                       rings[k + 1][j])))
    for cap, ring, flip in ((cap0, rings[0], True), (cap1, rings[-1], False)):
        if not cap:
            continue
        c = bm.verts.new(sum((v.co for v in ring), Vector()) / len(ring))
        for j in range(sides):
            a, b = ring[j], ring[(j + 1) % sides]
            faces.append(bm.faces.new((b, a, c) if flip else (a, b, c)))
    tag(bm, faces, layers, values)
    return faces


def tag(bm, faces, layers, values):
    if not layers:
        return
    for name, val in zip(layers, values):
        lay = name if not isinstance(name, str) else bm.faces.layers.int.get(name) or bm.faces.layers.float.get(name)
        for f in faces:
            f[lay] = val


def frames_along(pts, closed):
    n = len(pts)
    tans = []
    for i in range(n):
        if closed:
            t = pts[(i + 1) % n] - pts[i - 1]
        else:
            t = pts[min(i + 1, n - 1)] - pts[max(i - 1, 0)]
        tans.append(t.normalized())
    up = Vector((0, 0, 1)) if abs(tans[0].z) < 0.9 else Vector((1, 0, 0))
    nrm = [tans[0].cross(up).normalized()]
    for i in range(1, n):
        v = nrm[-1] - tans[i] * nrm[-1].dot(tans[i])
        nrm.append(v.normalized())
    if closed:  # spread the transport's twist mismatch along the loop
        last = nrm[-1] - tans[0] * nrm[-1].dot(tans[0])
        ang = math.atan2(tans[0].dot(last.cross(nrm[0])), last.dot(nrm[0]))
        for i in range(n):
            nrm[i] = Matrix.Rotation(ang * i / n, 3, tans[i]) @ nrm[i]
    return tans, nrm


def tube(bm, pts, radius, sides, closed=False, caps=True, layers=None, values=None):
    """Tube along pts; radius(s, phi) with s = 0..1 along it."""
    tans, nrms = frames_along(pts, closed)
    n = len(pts)
    rings = []
    for i in range(n):
        s = i / (n if closed else max(n - 1, 1))
        b = tans[i].cross(nrms[i])
        ring = []
        for j in range(sides):
            phi = 2 * math.pi * j / sides
            ring.append(bm.verts.new(pts[i] + (nrms[i] * math.cos(phi) + b * math.sin(phi)) * radius(s, phi)))
        rings.append(ring)
    faces = []
    for i in range(n if closed else n - 1):
        a, c = rings[i], rings[(i + 1) % n]
        for j in range(sides):
            faces.append(bm.faces.new((a[j], a[(j + 1) % sides], c[(j + 1) % sides], c[j])))
    if caps and not closed:
        faces.append(bm.faces.new(rings[0][::-1]))
        faces.append(bm.faces.new(rings[-1]))
    tag(bm, faces, layers, values)
    return faces


def rope_radius(r0, length, pitch=0.028):
    """Three twisted strands: the radius rises over each strand."""
    turns = length / pitch
    return lambda s, phi: r0 * (0.80 + 0.22 * abs(math.cos(1.5 * (phi - 2 * math.pi * s * turns))))


def ring_path(z, rx, ry, n, a0=0.0, a1=2 * math.pi, closed=True, frame=Matrix()):
    cnt = n if closed else n + 1
    return [frame @ Vector((math.cos(a0 + (a1 - a0) * i / n) * rx, math.sin(a0 + (a1 - a0) * i / n) * ry, z))
            for i in range(cnt)]


def path_len(pts, closed):
    return sum((pts[(i + 1) % len(pts)] - pts[i]).length for i in range(len(pts) if closed else len(pts) - 1))


def spike(bm, base, d, length, width, rnd, layers=None, values=None):
    """Three-sided pyramid from base along d (a tuft of straw in the game mesh); the base stays open inside the body."""
    d = d.normalized()
    u = d.orthogonal().normalized()
    v = d.cross(u)
    th = rnd.uniform(0, 2 * math.pi)
    vs = [bm.verts.new(base + (u * math.cos(th + k * 2.0944) + v * math.sin(th + k * 2.0944)) * width * 0.577)
          for k in range(3)]
    apex = bm.verts.new(base + d * length)
    faces = [bm.faces.new((vs[k], vs[(k + 1) % 3], apex)) for k in range(3)]
    tag(bm, faces, layers, values)
    return faces


def strands_for(bm, base, d, length, width, rnd, count, tint_layer, core=True):
    """The high-model tuft a spike stands for: loose straws filling its volume round a dark core."""
    d = d.normalized()
    u = d.orthogonal().normalized()
    v = d.cross(u)
    if core:
        spike(bm, base - d * 0.01, d, length * 0.85, width * 0.8, rnd, [tint_layer], [0.95])
    for _ in range(count):
        rr, th = width * 0.45 * math.sqrt(rnd.random()), rnd.uniform(0, 2 * math.pi)
        off = u * math.cos(th) * rr + v * math.sin(th) * rr
        p0 = base - d * 0.02 + off
        side = (u * rnd.uniform(-1, 1) + v * rnd.uniform(-1, 1)) * 0.012
        p2 = base + d * length * rnd.uniform(0.7, 1.12) + off * rnd.uniform(0.6, 1.8) + side
        p1 = (p0 + p2) / 2 + side * 0.5 + (u * rnd.uniform(-1, 1) + v * rnd.uniform(-1, 1)) * 0.004
        straw(bm, [p0, p1, p2], rnd, tint_layer)


def straw(bm, pts, rnd, tint_layer, r=0.0022):
    faces = tube(bm, pts, lambda s, phi: r * (1.0 - 0.4 * s), 3, caps=False)
    t = rnd.random() ** 1.6 * 0.6
    for f in faces:
        f[tint_layer] = t


def stone_bm(rnd, size):
    """A rounded field stone: a subdivided box pulled toward an ellipsoid, then dented."""
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector((v.co.x * size[0], v.co.y * size[1], v.co.z * size[2]))
    bmesh.ops.subdivide_edges(bm, edges=list(bm.edges), cuts=3, use_grid_fill=True)
    seed = Vector((rnd.uniform(0, 100), rnd.uniform(0, 100), rnd.uniform(0, 100)))
    half = Vector(size) / 2
    for v in bm.verts:
        n = Vector((v.co.x / half.x, v.co.y / half.y, v.co.z / half.z))
        sph = n.normalized() if n.length > 1e-6 else n
        v.co = v.co.lerp(Vector((sph.x * half.x, sph.y * half.y, sph.z * half.z)), 0.5)
        if v.co.length > 1e-6:
            v.co += v.co.normalized() * 0.006 * noise.noise(v.co * 25 + seed)
    return bm


def merge_into(dst, src, matrix=Matrix()):
    src.transform(matrix)
    me = bpy.data.meshes.new("_tmp")
    src.to_mesh(me)
    src.free()
    dst.from_mesh(me)
    bpy.data.meshes.remove(me)


def to_object(bm, name, coll, mat, smooth=True):
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    if smooth:
        me.shade_smooth()
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    if mat:
        me.materials.append(mat)
    return ob


# ---------------------------------------------------------------- shape functions shared by high and low
def torso_point(x, z):
    """Front point of the tabard at (x, z) and its outward normal."""
    r = profile_r(TORSO_OUT, z)
    rx, ry = r + TABARD_OFF, r * TORSO_Q + TABARD_OFF
    a = -math.acos(max(-1.0, min(1.0, x / rx)))
    p = Vector((math.cos(a) * rx, math.sin(a) * ry, z))
    n = Vector((math.cos(a) / rx, math.sin(a) / ry, 0)).normalized()
    return p, n


def profile_r(prof, z):
    """Radius of the outside of the sheaf at height z (prof = the resampled outside walk, z rising)."""
    for (z0, r0, *_), (z1, r1, *_) in zip(prof, prof[1:]):
        if z0 <= z <= z1:
            return r0 + (r1 - r0) * (z - z0) / max(z1 - z0, 1e-6)
    return prof[-1][1] if z > prof[-1][0] else prof[0][1]


TORSO_HI = resample(TORSO, 0.006, keep=(RIM_INDEX,))
TORSO_OUT = [p for p in TORSO_HI[[i for i, p in enumerate(TORSO_HI) if abs(p[0] - TORSO[RIM_INDEX][0]) < 1e-6][0]:]]


def walk_from(z0, r_end, n):
    """n points evenly along the sheaf's outside from height z0 up over the shoulder to radius r_end: (z, r, nz, nr)."""
    pts = [p for p in TORSO_OUT if p[0] > z0 and p[1] >= r_end]
    first = (z0, profile_r(TORSO_OUT, z0), 0.0, 1.0)
    pts = [first] + pts
    acc = [0.0]
    for a, b in zip(pts, pts[1:]):
        acc.append(acc[-1] + math.hypot(b[0] - a[0], b[1] - a[1]))
    out = []
    k = 0
    for i in range(n):
        s = acc[-1] * i / (n - 1)
        while k < len(acc) - 2 and acc[k + 1] < s:
            k += 1
        t = (s - acc[k]) / max(acc[k + 1] - acc[k], 1e-9)
        a, b = pts[k], pts[k + 1]
        out.append(tuple(a[m] + (b[m] - a[m]) * t for m in range(4)))
    return out


def skirt_spikes():
    """(base, direction, length, width) of the ragged straw ends round the skirt's rim."""
    rnd = random.Random(11)
    out = []
    n = 30
    zr, rr = TORSO[RIM_INDEX]
    for i in range(n):
        a = 2 * math.pi * (i + rnd.uniform(-0.3, 0.3)) / n
        radial = Vector((math.cos(a), math.sin(a) * TORSO_Q, 0))
        base = Vector((math.cos(a) * (rr - 0.02), math.sin(a) * (rr - 0.02) * TORSO_Q, zr + 0.022))
        d = (radial * rnd.uniform(0.3, 0.55) + Vector((0, 0, -1))).normalized()
        out.append((base, d, rnd.uniform(0.07, 0.12), rnd.uniform(0.045, 0.06)))
    for i in range(14):  # a shorter inner row so the skirt reads thick from below
        a = 2 * math.pi * (i + 0.5) / 14
        base = Vector((math.cos(a) * (rr - 0.07), math.sin(a) * (rr - 0.07) * TORSO_Q, zr + 0.03))
        d = (Vector((math.cos(a), math.sin(a), 0)) * 0.2 + Vector((0, 0, -1))).normalized()
        out.append((base, d, rnd.uniform(0.05, 0.08), 0.05))
    return out


def arm_frame(side):
    return Matrix.Translation((0, 0, ARM_Z)) @ Matrix.Rotation(side * math.pi / 2, 4, "Y")


def arm_spikes(side):
    rnd = random.Random(20 + side)
    fr = arm_frame(side)
    out = []
    end = ARM[-1][0]
    for i in range(11):
        a = 2 * math.pi * i / 9 if i < 9 else 0.0
        rr = 0.048 if i < 9 else rnd.uniform(0.0, 0.02)
        local = Vector((math.cos(a) * rr, math.sin(a) * rr, end - 0.012))
        dl = Vector((math.cos(a) * rnd.uniform(0.25, 0.6), math.sin(a) * rnd.uniform(0.25, 0.6), 1.0))
        base = fr @ local
        d = (fr.to_3x3() @ dl).normalized()
        out.append((base, d, rnd.uniform(0.07, 0.12), 0.04))
    return out


def tear_spikes():
    rnd = random.Random(31)
    out = []
    for (x, z, ang, hl) in TEARS:
        for t in (-0.5, 0.1, 0.55):
            px, pz = x + math.cos(ang) * hl * t, z + math.sin(ang) * hl * t
            p, n = torso_point(px, pz)
            d = (n + Vector((rnd.uniform(-0.3, 0.3), 0, rnd.uniform(-0.4, 0.2)))).normalized()
            out.append((p - n * 0.012, d, rnd.uniform(0.035, 0.055), 0.022))
    return out


# ---------------------------------------------------------------- materials (Cycles, baked)
def new_mat(name):
    m = bpy.data.materials.new(name)
    nt = m.node_tree
    return m, nt, next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")


def noise_tex(nt, vec, scale, detail=4.0, rough=0.55):
    n = nt.nodes.new("ShaderNodeTexNoise")
    if vec is not None:
        nt.links.new(vec, n.inputs["Vector"])
    n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail
    n.inputs["Roughness"].default_value = rough
    return n.outputs["Fac"]


def mapping(nt, vec, scale):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Scale"].default_value = scale
    nt.links.new(vec, m.inputs["Vector"])
    return m.outputs["Vector"]


def ao(nt, dist):
    n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    n.samples = 16
    n.inputs["Distance"].default_value = dist
    return n.outputs["AO"]


def bump(nt, bsdf, h, strength, dist):
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = strength
    b.inputs["Distance"].default_value = dist
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def xyz(nt, sock):
    s = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(sock, s.inputs[0])
    return s.outputs["X"], s.outputs["Y"], s.outputs["Z"]


def obj_pos(nt):
    return nt.nodes.new("ShaderNodeTexCoord").outputs["Object"]


def geo_normal(nt):
    return nt.nodes.new("ShaderNodeNewGeometry").outputs["Normal"]


M = bt.mnode


def cavity(nt, col, dist, amount, tint=(0.03, 0.022, 0.012)):
    cav = M(nt, "SUBTRACT", 1.0, ao(nt, dist))
    return bt.mix(nt, col, tint, M(nt, "MULTIPLY", cav, amount, clamp=True))


def straw_material(name, grain):
    """Dry straw: stalks along the grain axis (Z for the sheaf, X for the arms), per-straw tint (attribute 'tint' on
    loose straws), cut ends (hollow stalks) on faces looking along the grain, grey old straw in patches."""
    m, nt, bsdf = new_mat(name)
    p = obj_pos(nt)
    st = {"Z": (1.0, 1.0, 0.035), "X": (0.035, 1.0, 1.0), "-": (1.0, 1.0, 1.0)}[grain]
    st2 = {"Z": (1.0, 1.0, 0.07), "X": (0.07, 1.0, 1.0), "-": (1.0, 1.0, 1.0)}[grain]
    strands = noise_tex(nt, mapping(nt, p, st), 230.0, 4.0, 0.6)
    fine = noise_tex(nt, mapping(nt, p, st2), 650.0, 2.0, 0.5)
    big = noise_tex(nt, p, 2.4, 3.0)
    col = bt.ramp(nt, big, [(0.3, (0.40, 0.265, 0.07)), (0.55, (0.56, 0.39, 0.11)), (0.78, (0.66, 0.48, 0.15))])
    grey = M(nt, "MULTIPLY", bt.ramp_value(nt, noise_tex(nt, p, 3.2, 3.0), 0.55, 0.72), 0.45)
    col = bt.mix(nt, col, (0.33, 0.28, 0.18), grey)
    col = bt.mix(nt, col, bt.ramp(nt, strands, [(0.2, 0.55), (0.5, 1.0), (0.8, 1.22)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, fine, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
    attr = nt.nodes.new("ShaderNodeAttribute")
    attr.attribute_name = "tint"
    col = bt.mix(nt, col, (0.16, 0.10, 0.03), M(nt, "MULTIPLY", attr.outputs["Fac"], 0.85, clamp=True))
    if grain != "-":
        nx, ny, nz = xyz(nt, geo_normal(nt))
        along = M(nt, "ABSOLUTE", nz if grain == "Z" else nx)
        ends = bt.ramp_value(nt, along, 0.7, 0.85)
        vor = nt.nodes.new("ShaderNodeTexVoronoi")
        vor.inputs["Scale"].default_value = 260.0
        nt.links.new(p, vor.inputs["Vector"])
        hole = M(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, vor.outputs["Distance"], 0.12, 0.3))
        cut = bt.mix(nt, (0.50, 0.36, 0.11), (0.10, 0.06, 0.02), hole)
        col = bt.mix(nt, col, cut, ends)
    col = cavity(nt, col, 0.04, 1.1, (0.05, 0.03, 0.01))
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(M(nt, "ADD", 0.58, M(nt, "MULTIPLY", strands, 0.25)), bsdf.inputs["Roughness"])
    bump(nt, bsdf, M(nt, "ADD", strands, M(nt, "MULTIPLY", fine, 0.4)), 0.5, 0.004)
    return m


def weave(nt, freq):
    """Plain weave height 0..1 (threads over and under, gaps between), tri-planar on object coordinates."""
    p = obj_pos(nt)
    x, y, z = xyz(nt, p)
    nx, ny, nz = xyz(nt, geo_normal(nt))
    j1 = M(nt, "SUBTRACT", noise_tex(nt, p, 22.0, 2.0), 0.5)
    j2 = M(nt, "SUBTRACT", noise_tex(nt, mapping(nt, p, (1.3, 0.7, 1.1)), 19.0, 2.0), 0.5)

    def tri(u):
        return M(nt, "SUBTRACT", 1.0, M(nt, "ABSOLUTE", M(nt, "SUBTRACT", M(nt, "MULTIPLY", M(nt, "FRACT", u), 2.0), 1.0)))

    def plane(a, b):
        u = M(nt, "ADD", M(nt, "MULTIPLY", a, freq), M(nt, "MULTIPLY", j1, 0.7))
        v = M(nt, "ADD", M(nt, "MULTIPLY", b, freq), M(nt, "MULTIPLY", j2, 0.7))
        tu, tv = tri(u), tri(v)
        par = M(nt, "MULTIPLY", M(nt, "FRACT", M(nt, "MULTIPLY", M(nt, "ADD", M(nt, "FLOOR", u), M(nt, "FLOOR", v)), 0.5)), 2.0)
        hw = M(nt, "MULTIPLY", M(nt, "SQRT", tu), M(nt, "ADD", 0.5, M(nt, "MULTIPLY", tv, 0.5)))
        hf = M(nt, "MULTIPLY", M(nt, "SQRT", tv), M(nt, "ADD", 0.5, M(nt, "MULTIPLY", tu, 0.5)))
        return M(nt, "ADD", hf, M(nt, "MULTIPLY", M(nt, "SUBTRACT", hw, hf), par))

    ws = [M(nt, "POWER", M(nt, "ABSOLUTE", c), 4.0) for c in (nx, ny, nz)]
    hs = [plane(y, z), plane(x, z), plane(x, y)]
    num = M(nt, "ADD", M(nt, "ADD", M(nt, "MULTIPLY", hs[0], ws[0]), M(nt, "MULTIPLY", hs[1], ws[1])),
            M(nt, "MULTIPLY", hs[2], ws[2]))
    den = M(nt, "ADD", M(nt, "ADD", ws[0], ws[1]), M(nt, "ADD", ws[2], 1e-4))
    return M(nt, "DIVIDE", num, den)


def burlap_material(name, base, front_paint=False):
    """Coarse sackcloth: plain weave with dark gaps, hairy fibres, blotchy dirt and sun-bleaching; on the tabard the
    faded painted target and the slashes."""
    m, nt, bsdf = new_mat(name)
    p = obj_pos(nt)
    x, y, z = xyz(nt, p)
    h = weave(nt, 155.0)
    big = noise_tex(nt, p, 3.0, 4.0)
    lo = tuple(c * 0.72 for c in base)
    hi = tuple(min(1.0, c * 1.18) for c in base)
    col = bt.ramp(nt, big, [(0.3, lo), (0.7, hi)])
    col = bt.mix(nt, col, bt.ramp(nt, h, [(0.0, 0.25), (0.3, 0.7), (0.7, 1.0), (1.0, 1.12)]), 1.0, "MULTIPLY")
    hair = noise_tex(nt, p, 900.0, 2.0)
    col = bt.mix(nt, col, bt.ramp(nt, hair, [(0.3, 0.88), (0.7, 1.1)]), 1.0, "MULTIPLY")
    stain = M(nt, "MULTIPLY", bt.ramp_value(nt, noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.6)), 4.5, 4.0, 0.6), 0.55, 0.7), 0.5)
    col = bt.mix(nt, col, (0.08, 0.055, 0.03), stain)
    nx, ny, nz = xyz(nt, geo_normal(nt))
    sun = M(nt, "MULTIPLY", bt.ramp_value(nt, nz, 0.3, 0.9), 0.35)
    col = bt.mix(nt, col, (0.52, 0.45, 0.33), sun)
    rough = M(nt, "ADD", 0.86, M(nt, "MULTIPLY", h, 0.08))
    height = h
    if front_paint:
        front = bt.ramp_value(nt, M(nt, "MULTIPLY", y, -1.0), 0.06, 0.14)
        dx = M(nt, "SUBTRACT", x, TARGET[0])
        dz = M(nt, "SUBTRACT", z, TARGET[1])
        wob = M(nt, "MULTIPLY", M(nt, "SUBTRACT", noise_tex(nt, p, 16.0, 3.0), 0.5), 0.014)
        d = M(nt, "ADD", M(nt, "SQRT", M(nt, "ADD", M(nt, "MULTIPLY", dx, dx), M(nt, "MULTIPLY", dz, dz))), wob)

        def inside(r):
            return M(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, d, r - 0.004, r + 0.004))
        bull, white, red = inside(TARGET_R[0]), inside(TARGET_R[1]), inside(TARGET_R[2])
        red_m = M(nt, "ADD", bull, M(nt, "SUBTRACT", red, white), clamp=True)
        white_m = M(nt, "SUBTRACT", white, bull, clamp=True)
        flake = bt.ramp_value(nt, noise_tex(nt, p, 34.0, 4.0, 0.6), 0.3, 0.42)
        cover = M(nt, "MULTIPLY", M(nt, "MULTIPLY", flake, front), bt.ramp_value(nt, h, 0.05, 0.35))
        col = bt.mix(nt, col, bt.mix(nt, (0.36, 0.032, 0.022), (0.20, 0.02, 0.015), M(nt, "MULTIPLY", stain, 1.5)),
                     M(nt, "MULTIPLY", red_m, cover))
        col = bt.mix(nt, col, (0.56, 0.51, 0.41), M(nt, "MULTIPLY", white_m, M(nt, "MULTIPLY", cover, 0.9)))
        rough = M(nt, "SUBTRACT", rough, M(nt, "MULTIPLY", M(nt, "ADD", red_m, white_m), M(nt, "MULTIPLY", cover, 0.18)))
        for (tx, tz, ang, hl) in TEARS:
            ex, ez = M(nt, "SUBTRACT", x, tx), M(nt, "SUBTRACT", z, tz)
            s = M(nt, "ADD", M(nt, "MULTIPLY", ex, math.cos(ang)), M(nt, "MULTIPLY", ez, math.sin(ang)))
            t = M(nt, "SUBTRACT", M(nt, "MULTIPLY", ez, math.cos(ang)), M(nt, "MULTIPLY", ex, math.sin(ang)))
            s2 = M(nt, "POWER", M(nt, "DIVIDE", s, hl), 2.0)

            def ell(w):
                e = M(nt, "ADD", s2, M(nt, "POWER", M(nt, "DIVIDE", t, w), 2.0))
                return M(nt, "MULTIPLY", M(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, e, 0.7, 1.0)), front)
            slit, lip = ell(0.007), ell(0.016)
            col = bt.mix(nt, col, (0.40, 0.27, 0.07), M(nt, "SUBTRACT", lip, slit, clamp=True))
            col = bt.mix(nt, col, (0.03, 0.02, 0.008), slit)
            height = M(nt, "SUBTRACT", height, M(nt, "MULTIPLY", slit, 2.0))
    col = cavity(nt, col, 0.035, 1.2)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(rough, bsdf.inputs["Roughness"])
    bump(nt, bsdf, height, 0.55, 0.0022)
    return m


def rope_material():
    m, nt, bsdf = new_mat("M_Rope")
    p = obj_pos(nt)
    fib = noise_tex(nt, p, 520.0, 3.0, 0.6)
    big = noise_tex(nt, p, 6.0, 3.0)
    col = bt.ramp(nt, big, [(0.3, (0.20, 0.135, 0.06)), (0.7, (0.30, 0.21, 0.10))])
    col = bt.mix(nt, col, bt.ramp(nt, fib, [(0.3, 0.75), (0.7, 1.18)]), 1.0, "MULTIPLY")
    col = cavity(nt, col, 0.012, 1.4, (0.02, 0.013, 0.006))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.85
    bump(nt, bsdf, fib, 0.4, 0.0015)
    return m


def wood_material():
    """A rough pole: grain along Z, weathered grey-brown, scraps of bark left on, dark and muddy at the foot."""
    m, nt, bsdf = new_mat("M_Pole")
    p = obj_pos(nt)
    x, y, z = xyz(nt, p)
    fib = noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.03)), 80.0, 6.0, 0.6)
    streak = noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.06)), 16.0, 3.0)
    col = bt.ramp(nt, noise_tex(nt, p, 2.0, 3.0), [(0.3, (0.12, 0.085, 0.05)), (0.7, (0.19, 0.15, 0.10))])
    col = bt.mix(nt, col, bt.ramp(nt, fib, [(0.3, 0.72), (0.7, 1.15)]), 1.0, "MULTIPLY")
    col = bt.mix(nt, col, bt.ramp(nt, streak, [(0.3, 0.85), (0.7, 1.1)]), 1.0, "MULTIPLY")
    barkn = noise_tex(nt, mapping(nt, p, (1.0, 1.0, 0.25)), 9.0, 4.0, 0.6)
    bark = bt.ramp_value(nt, barkn, 0.58, 0.62)
    bark_col = bt.mix(nt, (0.045, 0.035, 0.025), (0.09, 0.07, 0.05), noise_tex(nt, p, 60.0, 4.0))
    col = bt.mix(nt, col, bark_col, bark)
    mud = M(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, M(nt, "ADD", z, M(nt, "MULTIPLY", noise_tex(nt, p, 8.0), 0.15)), 0.12, 0.42))
    col = bt.mix(nt, col, (0.045, 0.03, 0.018), M(nt, "MULTIPLY", mud, 0.85))
    col = cavity(nt, col, 0.03, 1.0)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(M(nt, "ADD", 0.74, M(nt, "MULTIPLY", bark, 0.15)), bsdf.inputs["Roughness"])
    bump(nt, bsdf, M(nt, "ADD", fib, M(nt, "MULTIPLY", bark, 1.5)), 0.6, 0.004)
    return m


def earth_material():
    m, nt, bsdf = new_mat("M_Earth")
    p = obj_pos(nt)
    x, y, z = xyz(nt, p)
    crumb = noise_tex(nt, p, 90.0, 5.0, 0.65)
    col = bt.ramp(nt, noise_tex(nt, p, 7.0, 4.0), [(0.3, (0.075, 0.052, 0.032)), (0.7, (0.14, 0.10, 0.06))])
    col = bt.mix(nt, col, bt.ramp(nt, crumb, [(0.3, 0.7), (0.7, 1.2)]), 1.0, "MULTIPLY")
    r = M(nt, "SQRT", M(nt, "ADD", M(nt, "MULTIPLY", x, x), M(nt, "MULTIPLY", y, y)))
    edge = bt.ramp_value(nt, M(nt, "ADD", r, M(nt, "MULTIPLY", noise_tex(nt, p, 9.0), 0.12)), 0.21, 0.31)
    col = bt.mix(nt, col, (0.14, 0.15, 0.055), M(nt, "MULTIPLY", edge, 0.8))  # trampled grass at the mound's edge
    col = cavity(nt, col, 0.03, 1.0)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.95
    bump(nt, bsdf, crumb, 0.7, 0.004)
    return m


def stone_material():
    m, nt, bsdf = new_mat("M_Stone")
    p = obj_pos(nt)
    col = bt.ramp(nt, noise_tex(nt, p, 14.0, 5.0), [(0.3, (0.13, 0.125, 0.11)), (0.7, (0.24, 0.22, 0.19))])
    lichen = M(nt, "MULTIPLY", bt.ramp_value(nt, noise_tex(nt, p, 30.0, 4.0), 0.62, 0.7), 0.6)
    col = bt.mix(nt, col, (0.20, 0.19, 0.10), lichen)
    col = cavity(nt, col, 0.02, 1.0)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.82
    bump(nt, bsdf, noise_tex(nt, p, 60.0, 5.0), 0.5, 0.003)
    return m


# ---------------------------------------------------------------- high model
def build_high(coll, mats):
    rnd = random.Random(5)
    highs = []

    # the pole and the cross bar
    bm = bmesh.new()
    pole = [(z, 0.073 - 0.006 * z / 2.0) for z in [-0.10 + 0.02 * i for i in range(108)]]

    def pole_dr(a, z, k):
        knot = max(0.0, noise.noise(Vector((math.cos(a) * 2, math.sin(a) * 2, z * 3.0))) - 0.35) * 0.03
        return 0.0025 * noise.noise(Vector((math.cos(a) * 6, math.sin(a) * 6, z * 12))) + knot
    lathe(bm, pole, 24, 1.0, pole_dr, cap1=True)
    bar = [(-0.64 + 0.02 * i, 0.036) for i in range(65)]
    lathe(bm, bar, 16, 1.0, lambda a, z, k: 0.002 * noise.noise(Vector((math.cos(a) * 6, math.sin(a) * 6, z * 12))),
          cap0=True, cap1=True, frame=Matrix.Translation((0, 0, ARM_Z)) @ Matrix.Rotation(math.pi / 2, 4, "Y"))
    highs.append(to_object(bm, "hi_pole", coll, mats["wood"]))

    # the sheaf: straw lumps and vertical stalk grooves, pinched where the waist rope bites
    bm = bmesh.new()

    def torso_dr(a, z, k):
        lump = 0.0045 * noise.noise(Vector((math.cos(a) * 3, math.sin(a) * 3, z * 6)))
        groove = 0.0028 * noise.noise(Vector((math.cos(a) * 70, math.sin(a) * 70, z * 2.5)))
        return lump + groove
    lathe(bm, TORSO_HI, 128, TORSO_Q, torso_dr, cap0=True, cap1=True)
    highs.append(to_object(bm, "hi_sheaf", coll, mats["strawZ"]))

    # arms: straw bundles on the bar
    bm = bmesh.new()
    arm_hi = resample(ARM, 0.006)
    for side in (1, -1):
        lathe(bm, arm_hi, 48, 1.0, lambda a, z, k: 0.003 * noise.noise(Vector((math.cos(a) * 30, math.sin(a) * 30, z * 3)))
              + 0.003 * noise.noise(Vector((math.cos(a) * 3, math.sin(a) * 3, z * 9 + side))), cap1=True,
              frame=arm_frame(side))
    highs.append(to_object(bm, "hi_arms", coll, mats["strawX"]))

    # loose straw: the skirt's ragged ends, the arms' tufts, out of the slashes, fallen on the mound
    bm = bmesh.new()
    tl = bm.faces.layers.float.new("tint")
    for base, d, ln, w in skirt_spikes() + arm_spikes(1) + arm_spikes(-1) + tear_spikes():
        strands_for(bm, base, d, ln, w, rnd, 26 if w > 0.03 else 12, tl)
    for _ in range(34):
        a, r = rnd.uniform(0, 2 * math.pi), rnd.uniform(0.1, 0.27)
        p0 = Vector((math.cos(a) * r, math.sin(a) * r, 0))
        d = Vector((math.cos(rnd.uniform(0, 6.3)), math.sin(rnd.uniform(0, 6.3)), 0)) * rnd.uniform(0.08, 0.18)
        pts = [p0 + d * t for t in (0.0, 0.5, 1.0)]
        for q in pts:
            q.z = mound_h(Vector((q.x, q.y, 0)).length) + 0.0015
        straw(bm, pts, rnd, tl)
    highs.append(to_object(bm, "hi_loose", coll, mats["strawLoose"]))

    # the tabard: front and back panels a little off the straw, ragged hem, over the shoulders to the neck
    bm = bmesh.new()
    nrows = 110
    for centre in (-math.pi / 2, math.pi / 2):
        cols = 90
        verts = []
        for j in range(cols + 1):
            a = centre - TABARD_HALF + 2 * TABARD_HALF * j / cols
            hem = HEM_Z + 0.012 * noise.noise(Vector((a * 9, 0.3, centre))) + 0.006 * noise.noise(Vector((a * 40, 1.7, 0)))
            col = []
            for i, (z, r, nz, nr) in enumerate(walk_from(hem, 0.088, nrows)):
                off = TABARD_OFF + 0.0025 * noise.noise(Vector((a * 4, z * 6, centre)))
                col.append(bm.verts.new((math.cos(a) * (r + off * nr), math.sin(a) * (r * TORSO_Q + off * nr), z + off * nz)))
            verts.append(col)
        for j in range(cols):
            for i in range(nrows - 1):
                bm.faces.new((verts[j][i], verts[j + 1][i], verts[j + 1][i + 1], verts[j][i + 1]))
    for f in bm.faces:  # an open sheet: make sure it faces away from the sheaf's axis
        c = f.calc_center_median()
        out = Vector((c.x, c.y / TORSO_Q, 0.0 if c.z < 1.72 else (c.z - 1.6) * 2))
        if f.normal.dot(out) < 0:
            f.normal_flip()
    highs.append(to_object(bm, "hi_tabard", coll, mats["tabard"]))

    # a patch sewn on the back
    bm = bmesh.new()
    a0, a1, z0, z1 = math.radians(98), math.radians(124), 1.22, 1.37
    pg = []
    for i in range(9):
        z = z0 + (z1 - z0) * i / 8
        r = profile_r(TORSO_OUT, z)
        row = []
        for j in range(9):
            a = a0 + (a1 - a0) * j / 8
            off = TABARD_OFF + 0.004
            row.append(bm.verts.new((math.cos(a) * (r + off), math.sin(a) * (r * TORSO_Q + off), z)))
        pg.append(row)
    for i in range(8):
        for j in range(8):
            f = bm.faces.new((pg[i][j], pg[i][j + 1], pg[i + 1][j + 1], pg[i + 1][j]))
            c = f.calc_center_median()
            if f.normal.dot(Vector((c.x, c.y, 0))) < 0:
                f.normal_flip()
    highs.append(to_object(bm, "hi_patch", coll, mats["burlapDark"]))

    # head: a sack stuffed with straw, gathered and tied at the neck; its hem flares below the tie
    bm = bmesh.new()
    head_hi = resample(HEAD, 0.005)

    def head_dr(a, z, k):
        neck = max(0.0, 1.0 - (z - 1.935) / 0.09)
        folds = 0.011 * neck * neck * (0.5 + 0.5 * math.sin(a * 11 + 2 * noise.noise(Vector((a, z * 9, 0)))))
        return folds + 0.0035 * noise.noise(Vector((math.cos(a) * 4, math.sin(a) * 4, z * 7)))

    def head_dz(a, z, k):
        return 0.014 * max(0.0, abs(math.cos(a)) - 0.75) / 0.25 if k == len(head_hi) - 1 else 0.0
    lathe(bm, head_hi, 96, head_q, head_dr, head_dz, cap1=True)
    hem_hi = resample(HEM, 0.004, keep=(2, 3))

    def hem_dz(a, z, k):
        return 0.009 * noise.noise(Vector((math.cos(a) * 6, math.sin(a) * 6, 3.0))) if 2 <= k <= len(hem_hi) - 3 and abs(z - 1.86) < 0.012 else 0.0
    lathe(bm, hem_hi, 96, 0.9, lambda a, z, k: 0.006 * math.sin(a * 13) * max(0.0, (1.94 - z) / 0.07), hem_dz)
    highs.append(to_object(bm, "hi_head", coll, mats["burlap"]))

    # ropes: a double turn at the waist with a knot and tails, ties under the arms, the neck, the arms' shoulders and wrists
    bm = bmesh.new()
    rr = 0.0105
    for z in (0.992, 1.014):
        r = profile_r(TORSO_OUT, z)
        pts = ring_path(z, r + rr * 0.7, r * TORSO_Q + rr * 0.7, 110)
        tube(bm, pts, rope_radius(rr, path_len(pts, True)), 10, closed=True)
    ka = math.radians(-125)
    r = profile_r(TORSO_OUT, 1.003)
    knot = Vector((math.cos(ka) * (r + 0.02), math.sin(ka) * (r * TORSO_Q + 0.02), 1.003))
    kb = bmesh.ops.create_icosphere(bm, subdivisions=2, radius=0.02)
    for v in kb["verts"]:
        v.co = Vector((v.co.x * 1.1, v.co.y * 0.8, v.co.z * 0.9)) + knot
    for t in (-1, 1):
        tail = [knot + Vector((t * 0.012, -0.004, -0.01)), knot + Vector((t * 0.02, -0.012, -0.06)),
                knot + Vector((t * 0.024, -0.016, -0.11 + 0.02 * t))]
        tube(bm, tail, rope_radius(rr * 0.9, 0.11), 8)
    for sx in (1, -1):  # side ties joining the tabard's panels under the arms
        z = 1.24
        r = profile_r(TORSO_OUT, z) + TABARD_OFF + rr * 0.8
        a0 = -math.radians(34) if sx > 0 else math.pi - math.radians(34)
        pts = ring_path(z, r, r * TORSO_Q + 0.003, 24, a0, a0 + math.radians(68), closed=False)
        tube(bm, pts, rope_radius(rr * 0.85, path_len(pts, False)), 8)
        mid = Vector((sx * (r + 0.006), 0, z))
        kb = bmesh.ops.create_icosphere(bm, subdivisions=2, radius=0.016)
        for v in kb["verts"]:
            v.co += mid
    neck = ring_path(1.94, 0.104, 0.097, 64)
    tube(bm, neck, rope_radius(0.0105, path_len(neck, True)), 8, closed=True)
    for side in (1, -1):
        fr = arm_frame(side)
        for zt, rt in ((0.31, 0.067), (0.52, 0.058)):
            for dzz in (-0.009, 0.009):
                pts = ring_path(zt + dzz, rt + 0.0085, rt + 0.0085, 40, frame=fr)
                tube(bm, pts, rope_radius(0.0085, path_len(pts, True)), 8, closed=True)
    # stitches round the patch
    a0, a1, z0, z1 = math.radians(98), math.radians(124), 1.22, 1.37
    for i in range(30):
        t = i / 30
        if t < 0.25:
            a, z = a0 + (a1 - a0) * t / 0.25, z0
        elif t < 0.5:
            a, z = a1, z0 + (z1 - z0) * (t - 0.25) / 0.25
        elif t < 0.75:
            a, z = a1 - (a1 - a0) * (t - 0.5) / 0.25, z1
        else:
            a, z = a0, z1 - (z1 - z0) * (t - 0.75) / 0.25
        r = profile_r(TORSO_OUT, z) + TABARD_OFF + 0.006
        c = Vector((math.cos(a) * r, math.sin(a) * (r * TORSO_Q), z))
        along = Vector((-math.sin(a), math.cos(a) * TORSO_Q, 0)).normalized() if t < 0.25 or 0.5 <= t < 0.75 else Vector((0, 0, 1))
        across = Vector((0, 0, 1)) if t < 0.25 or 0.5 <= t < 0.75 else Vector((-math.sin(a), math.cos(a) * TORSO_Q, 0)).normalized()
        tube(bm, [c - across * 0.012 + along * 0.003, c + across * 0.012 - along * 0.003], lambda s, phi: 0.0016, 4)
    highs.append(to_object(bm, "hi_rope", coll, mats["rope"]))

    # the mound and its stones
    bm = bmesh.new()
    mound_hi = resample(MOUND, 0.01)
    lathe(bm, mound_hi, 64, 1.0, lambda a, z, k: 0.006 * noise.noise(Vector((math.cos(a) * 5, math.sin(a) * 5, z * 20))),
          lambda a, z, k: 0.004 * noise.noise(Vector((math.cos(a) * 9, math.sin(a) * 9, 3.3))) if k > 0 else 0.0,
          cap1=True)
    highs.append(to_object(bm, "hi_mound", coll, mats["earth"]))
    bm = bmesh.new()
    for a, r, size in ((0.4, 0.13, (0.13, 0.10, 0.08)), (1.9, 0.14, (0.11, 0.12, 0.07)), (3.3, 0.135, (0.14, 0.09, 0.075)),
                       (4.6, 0.15, (0.10, 0.11, 0.065)), (5.6, 0.2, (0.07, 0.06, 0.045)), (2.6, 0.22, (0.06, 0.05, 0.035)),
                       (1.1, 0.23, (0.05, 0.045, 0.03))):
        st = stone_bm(rnd, size)
        z = mound_h(r) + size[2] * 0.12
        merge_into(bm, st, Matrix.Translation((math.cos(a) * r, math.sin(a) * r, z)) @ Matrix.Rotation(a + 0.4, 4, "Z")
                   @ Matrix.Rotation(rnd.uniform(-0.3, 0.3), 4, "X"))
    highs.append(to_object(bm, "hi_stones", coll, mats["stone"]))
    return highs


def mound_h(r):
    return profile_r([(z, rr) for z, rr in [(p[1], p[0]) for p in MOUND]][::-1], r) if r < MOUND[0][1] else MOUND[0][0]


# ---------------------------------------------------------------- low model
def build_low(coll, mat, highs):
    bm = bmesh.new()
    part = bm.faces.layers.int.new("part")    # 0 the mound (still), 1 everything on the pole (rocks)
    small = bm.faces.layers.int.new("small")  # left out of the distant mesh
    L = ("part", "small")
    rnd = random.Random(9)
    # pole: from under the ground to inside the sheaf
    lathe(bm, [(-0.08, 0.072), (0.30, 0.071), (0.65, 0.069), (0.97, 0.067)], 8, layers=L, values=(1, 0))
    # sheaf: the high profile thinned, a little outside the straw
    lathe(bm, offset(resample(TORSO, 1.0, keep=(RIM_INDEX,)), LOW_OFF), 16, TORSO_Q, cap0=True, cap1=True, layers=L,
          values=(1, 0))
    # arms
    for side in (1, -1):
        prof = [(0.17, 0.075), (0.28, 0.087), (0.31, 0.078), (0.34, 0.089), (0.40, 0.097), (0.47, 0.092),
                (0.505, 0.08), (0.52, 0.07), (0.55, 0.078)]
        lathe(bm, prof, 10, cap1=True, frame=arm_frame(side), layers=L, values=(1, 0))
    # head and its hem
    head_lo = [HEAD[0], HEAD[1], HEAD[2], HEAD[3], HEAD[4], HEAD[5], HEAD[6], HEAD[7], HEAD[8]]
    head_lo = [(z, r + 0.007) for z, r in head_lo]

    def head_dz(a, z, k):
        return 0.014 * max(0.0, abs(math.cos(a)) - 0.75) / 0.25 if k == len(head_lo) - 1 else 0.0
    lathe(bm, head_lo, 14, head_q, None, head_dz, cap1=True, layers=L, values=(1, 0))
    lathe(bm, [(1.92, 0.09), (1.856, 0.141), (1.859, 0.161), (1.925, 0.118), (1.958, 0.104)], 14, 0.9, layers=L, values=(1, 0))
    # straw tufts
    for base, d, ln, w in skirt_spikes() + arm_spikes(1) + arm_spikes(-1) + tear_spikes():
        spike(bm, base, d, ln, w, rnd, L, (1, 1))
    # the mound: rings dropped onto the high mound and stones from above
    trees = []
    for h in highs:
        if h.name in ("hi_mound", "hi_stones"):
            hb = bmesh.new()
            hb.from_mesh(h.data)
            trees.append(BVHTree.FromBMesh(hb))
            hb.free()
    rows = [(0.34, None), (0.29, None), (0.23, None), (0.17, None), (0.12, None), (0.08, None)]
    sides = 12
    rings = []
    for k, (r, _) in enumerate(rows):
        ring = []
        for j in range(sides):
            a = 2 * math.pi * j / sides
            x, y = math.cos(a) * r, math.sin(a) * r
            z = -0.045 if k == 0 else max((t.ray_cast(Vector((x, y, 1.0)), Vector((0, 0, -1)))[0] or Vector((0, 0, -0.07))).z
                                           for t in trees) + 0.002
            ring.append(bm.verts.new((x, y, z)))
        rings.append(ring)
    faces = []
    for k in range(len(rings) - 1):  # rings walk inward: wind so the faces look up
        for j in range(sides):
            faces.append(bm.faces.new((rings[k][j], rings[k][(j + 1) % sides], rings[k + 1][(j + 1) % sides], rings[k + 1][j])))
    c = bm.verts.new((0, 0, rings[-1][0].co.z))
    for j in range(sides):
        faces.append(bm.faces.new((rings[-1][j], rings[-1][(j + 1) % sides], c)))
    for f in faces:
        if f.normal.z < 0:
            f.normal_flip()
    tag(bm, faces, L, (0, 0))
    ob = to_object(bm, f"{NAME}_low", coll, mat)
    ob.data.set_sharp_from_angle(angle=math.radians(48))
    return ob


def unwrap(ob):
    bpy.context.view_layer.update()
    for o in list(bpy.context.view_layer.objects):
        if o is not None:
            o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.uv.smart_project(angle_limit=math.radians(55), island_margin=0.004, area_weight=0.0, correct_aspect=True,
                                 scale_to_bounds=False)
        bpy.ops.uv.pack_islands(rotate=True, margin=0.004)
        bpy.ops.object.mode_set(mode="OBJECT")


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


def split(low, coll):
    out = {}
    for name, keep in ((f"{NAME}_Body", 0), (f"{NAME}_Post", 1)):
        me = low.data.copy()
        me.name = name
        bm = bmesh.new()
        bm.from_mesh(me)
        lay = bm.faces.layers.int.get("part")
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[lay] != keep], context="FACES")
        bm.to_mesh(me)
        bm.free()
        for a in ("part", "small"):
            me.attributes.remove(me.attributes[a])
        ob = bpy.data.objects.new(name, me)
        coll.objects.link(ob)
        out[keep] = ob  # the post's pivot is the root's origin: its foot on the ground
    return out[0], out[1]


def build_far(low, coll, target=280):
    far = low.copy()
    far.data = low.data.copy()
    coll.objects.link(far)
    bm = bmesh.new()
    bm.from_mesh(far.data)
    lay = bm.faces.layers.int.get("small")
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[lay]], context="FACES")
    bm.to_mesh(far.data)
    bm.free()
    tris = sum(len(p.vertices) - 2 for p in far.data.polygons)
    mod = far.modifiers.new("dec", "DECIMATE")
    mod.ratio = min(1.0, target / max(tris, 1))
    mod.use_collapse_triangulate = True
    bpy.context.view_layer.update()
    me = bpy.data.meshes.new_from_object(far.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    old = far.data
    far.modifiers.clear()
    far.data = me
    bpy.data.meshes.remove(old)
    for a in ("part", "small"):
        if a in me.attributes:
            me.attributes.remove(me.attributes[a])
    far.name = me.name = f"{NAME}_Far"
    return far


def main():
    bt.wipe()
    high_c, game_c = collection("High"), collection("Game")
    mats = {"wood": wood_material(), "strawZ": straw_material("M_StrawSheaf", "Z"),
            "strawX": straw_material("M_StrawArms", "X"), "strawLoose": straw_material("M_StrawLoose", "-"),
            "tabard": burlap_material("M_Tabard", (0.36, 0.255, 0.135), front_paint=True),
            "burlap": burlap_material("M_Sack", (0.38, 0.28, 0.15)),
            "burlapDark": burlap_material("M_Patch", (0.17, 0.13, 0.08)),
            "rope": rope_material(), "earth": earth_material(), "stone": stone_material()}
    highs = build_high(high_c, mats)
    low_mat = bpy.data.materials.new("S_Cloth")
    low = build_low(game_c, low_mat, highs)
    unwrap(low)
    bpy.context.view_layer.update()
    if "--dry" in argv:  # geometry only: no bake, no export (a quick look at the shapes and counts)
        print("STATS near_tris", sum(len(p.vertices) - 2 for p in low.data.polygons),
              "high_tris", sum(sum(len(p.vertices) - 2 for p in h.data.polygons) for h in highs))
        bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}_dry.blend"))
        return
    import bake_maps
    res = bake_maps.run(low=low.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.03, out=TEX, name=NAME, pack_orm=True)
    print("BAKE", res["ok"], res.get("device"))
    preview(low_mat)
    near_tris = sum(len(p.vertices) - 2 for p in low.data.polygons)
    far = build_far(low, game_c)
    body, post = split(low, game_c)
    bpy.data.objects.remove(low, do_unlink=True)
    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.3
    game_c.objects.link(root)
    for ob in (body, post, far):
        ob.parent = root
    far.hide_render = True
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    print(f"STATS near_tris={near_tris} body={sum(len(p.vertices) - 2 for p in body.data.polygons)} "
          f"post={sum(len(p.vertices) - 2 for p in post.data.polygons)} far_tris={sum(len(p.vertices) - 2 for p in far.data.polygons)} "
          f"high_tris={sum(sum(len(p.vertices) - 2 for p in h.data.polygons) for h in highs)}")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv:
        import export_asset
        out_dir = os.path.join(bt.PROJECT, "Assets", "Models", "Props")
        r = export_asset.run(preset="unity", objects=[NAME], out=os.path.join(out_dir, f"{NAME}.fbx"),
                             set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
        print("EXPORT", r["ok"], r["warnings"])
        for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
            shutil.copyfile(os.path.join(TEX, f"T_{NAME}_{src}.png"), os.path.join(out_dir, f"{NAME}_{dst}.png"))


if __name__ == "__main__":
    main()
