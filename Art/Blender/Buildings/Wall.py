"""Settlement stone wall for Battle of Ages (docs/MODELS.md §4.2): a detailed high model baked onto light game meshes.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Buildings/Wall.py -- [--models Wall,WallPier]
      [--res 4096] [--pier-res 2048] [--samples 32] [--no-export]
Writes textures/T_<Model>_*.png, Wall.blend, Assets/Models/Buildings/<Model>.fbx and the texture set next to it.

The design and sizes of the code-built wall it replaces (Utils/WallBuilder), in Blender axes (game x = -x, game z = -y,
game y = z; the outside is the front, -Y):
  Wall      a 4 m segment along X, 1.8 m thick: coursed ashlar on a battered plinth over a rubble foundation (down to
            -1.3 m for slopes), a flagged walkway at 3.6 m behind a breastwork (0.42 thick, 0.55 high) with a coping and
            two merlons, a string course under the walkway's inner edge. Its ends stand inside the piers.
  WallPier  the octagonal buttress at a joint (circumradius 1.12, flats facing the axes): a spreading foot, coursed
            stones, a corbelled top 3 cm above the walkway, outside a stretch of breastwork with a merlon.
High: every block its own stone (dressed face, rounded and chipped arrises, a tint per stone), mortar behind, worn
flags and copings; procedural Cycles materials (tooling, grit, lichen, rain streaks under the coping, moss and mud low
down, AO in the joints). Game: the blocks stay real relief (a chamfered slab each, 10 triangles) so the wall keeps its
shadows in low sun; copings, string course, merlons and plinth as boxes; the mortar plane behind gets a small island.
Each model has its own hand-made _Far (the same planes, no blocks) baked into a small corner of the same atlas.
"""
import math
import os
import random
import shutil
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, noise

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
SKILLS = os.path.join(os.path.expanduser("~"), ".claude", "skills")
for sub in ("blender-texture-baking", "blender-export-pipelines"):
    sys.path.insert(0, os.path.join(SKILLS, sub, "scripts"))
sys.path.insert(0, os.path.join(HERE, "..", "Plants"))
import BroadleafTree as bt  # noqa: E402  (node helpers: mnode, ramp, mix, ramp_value, wipe)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []


def opt(name, default):
    return argv[argv.index(name) + 1] if name in argv else default


MODELS = opt("--models", "Wall,WallPier").split(",")
RES = int(opt("--res", 4096))
PIER_RES = int(opt("--pier-res", 2048))
SAMPLES = int(opt("--samples", 32))
TEX = os.path.join(HERE, "textures")
OUT_DIR = os.path.join(PROJECT, "Assets", "Models", "Buildings")

# ---------------------------------------------------------------- sizes (WallBuilder)
L = 4.0                      # segment length
FACE = 0.9                   # half thickness: the ashlar faces
WALK = 3.6                   # walkway
PARA_T, BREAST_H, MERLON_H = 0.42, 0.55, 0.8
FOOT = -1.3                  # foundation's foot (deep enough for a slope)
OUTER_WALK = FACE - PARA_T   # 0.48: where the walkway meets the breastwork
PLINTH_OUT = FACE + 0.28     # the plinth's front
FOUND_OUT = 1.15             # the foundation's front
PIER_R = 1.12                # octagon circumradius
PIER_TOP = WALK + 0.03
PIER_MERLON_W = 0.8
GAP = 0.035                  # joint between blocks (as in the code)
RECESS = 0.07                # joints this deep behind the block faces (the code's blocks stand 0.16 proud: keep real shadow)
SKIRT = 0.08                 # the high stones' sides reach this deep behind the face
C22 = math.cos(math.pi / 8)
PIER_OFFSET = Vector((30.0, 0.0, 0.0))  # the pier is built off to the side (bakes and AO do not see the wall)


# ---------------------------------------------------------------- small helpers
def collection(name):
    c = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(c)
    return c


def obj_from_bm(name, bm, coll, mat, smooth=True):
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    if smooth:
        me.shade_smooth()
    me.materials.append(mat)
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    return ob


class Acc:
    def __init__(self):
        self.bm = bmesh.new()

    def add(self, piece, matrix=Matrix()):
        piece.transform(matrix)
        me = bpy.data.meshes.new("_t")
        piece.to_mesh(me)
        piece.free()
        self.bm.from_mesh(me)
        bpy.data.meshes.remove(me)

    def obj(self, name, coll, mat, smooth=True):
        return obj_from_bm(name, self.bm, coll, mat, smooth)


def samples(a, b, step, folds=()):
    n = max(2, math.ceil((b - a) / step))
    s = [a + (b - a) * i / n for i in range(n + 1)]
    for f in folds:
        if a < f < b:
            s.append(f)
    s = sorted(s)
    out = [s[0]]
    for v in s[1:]:
        if v - out[-1] > 1e-4:
            out.append(v)
        else:
            out[-1] = v if v in folds else out[-1]
    return out


def roll(e, r):
    """How far a rounded arris of radius r falls back at distance e from the edge."""
    return r - math.sqrt(max(0.0, r * r - (r - e) ** 2)) if e < r else 0.0


def pillow(surf, s0, s1, t0, t1, seed, step=0.02, R=0.015, dn=0.0, sfold=(), tfold=(), Rf=0.012, lift=0.0035,
           chip=1.0, tilt=(0.0, 0.0), skirt=SKIRT, taper=0.015):
    """A dressed stone's face over (s0..s1, t0..t1) of a surface (s, t) -> (point, outward normal), metres: gently
    uneven and a little tilted (tilt: metres per metre along s, t), the arrises rounded back R, chipped here and there,
    folds rounded; its sides (skirt) run back into the joint, flaring by taper."""
    bm = bmesh.new()
    sv = Vector((seed * 7.13 % 97, seed * 3.71 % 89, seed * 1.37 % 83))
    ss, ts = samples(s0, s1, step, sfold), samples(t0, t1, step, tfold)
    grid = []
    for t in ts:
        row = []
        for s in ss:
            p, n = surf(s, t)
            e = min(s - s0, s1 - s, t - t0, t1 - t)
            off = dn - roll(e, R) + tilt[0] * (s - (s0 + s1) / 2) + tilt[1] * (t - (t0 + t1) / 2)
            for f in sfold:
                off -= roll(abs(s - f), Rf)
            for f in tfold:
                off -= roll(abs(t - f), Rf)
            ef = min([e] + [abs(s - f) for f in sfold] + [abs(t - f) for f in tfold])
            off += lift * noise.noise(p * 2.2 + sv) + 0.0012 * noise.noise(p * 14.0 + sv)
            if ef < 0.08:  # spalls along the arrises
                c = noise.noise(p * 7.0 + sv * 2.0) - 0.18
                if c > 0:
                    off -= chip * 0.06 * c * (1.0 - ef / 0.08) ** 1.5
            row.append(bm.verts.new(p + n * off))
        grid.append(row)
    for j in range(len(ts) - 1):
        for i in range(len(ss) - 1):
            bm.faces.new((grid[j][i], grid[j][i + 1], grid[j + 1][i + 1], grid[j + 1][i]))
    if skirt > 0:  # the sides: round the border the way the face quads run, each edge stepped back into the joint
        ni, nj = len(ss) - 1, len(ts) - 1
        ring = [(i, 0) for i in range(ni)] + [(ni, j) for j in range(nj)] + [(i, nj) for i in range(ni, 0, -1)] + [(0, j) for j in range(nj, 0, -1)]
        back = []
        for (i, j) in ring:
            s, t = ss[i], ts[j]
            p, n = surf(s, t)
            ds = (surf(min(s + 1e-3, s1), t)[0] - surf(max(s - 1e-3, s0), t)[0]).normalized()
            dt = (surf(s, min(t + 1e-3, t1))[0] - surf(s, max(t - 1e-3, t0))[0]).normalized()
            out = Vector()
            out += -ds if i == 0 else (ds if i == ni else Vector())
            out += -dt if j == 0 else (dt if j == nj else Vector())
            back.append(bm.verts.new(grid[j][i].co + out * taper - n * skirt))
        for k in range(len(ring)):
            k1 = (k + 1) % len(ring)
            (ia, ja), (ib, jb) = ring[k], ring[k1]
            bm.faces.new((grid[jb][ib], grid[ja][ia], back[k], back[k1]))
    bm.normal_update()
    p, n = surf((s0 + s1) / 2, (t0 + t1) / 2)
    if sum((f.normal * f.calc_area() for f in bm.faces), Vector()).dot(n) < 0:
        bmesh.ops.reverse_faces(bm, faces=list(bm.faces))
    return bm


def rbox(size, seed, R=0.02, step=0.025, lift=0.0025, chip=0.8, dish=0.0):
    """A stone block centred at the origin: faces gridded, arrises rounded (R), uneven, chipped; dish sinks the top
    (worn flags)."""
    h = [size[0] / 2, size[1] / 2, size[2] / 2]
    n = [max(2, math.ceil(s / step)) for s in size]
    co = [[-h[k] + 2 * h[k] * i / n[k] for i in range(n[k] + 1)] for k in range(3)]
    bm = bmesh.new()
    cache = {}

    def V(p):
        key = (round(p[0], 6), round(p[1], 6), round(p[2], 6))
        if key not in cache:
            cache[key] = bm.verts.new(p)
        return cache[key]

    for a in range(3):
        b, c = (a + 1) % 3, (a + 2) % 3
        for sign in (-1, 1):
            for i in range(n[b]):
                for j in range(n[c]):
                    quad = []
                    for (ii, jj) in ((i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1)):
                        p = [0.0, 0.0, 0.0]
                        p[a], p[b], p[c] = sign * h[a], co[b][ii], co[c][jj]
                        quad.append(V(p))
                    bm.faces.new(quad if sign > 0 else quad[::-1])
    sv = Vector((seed * 5.31 % 91, seed * 2.17 % 87, seed * 4.43 % 79))
    for v in bm.verts:
        p = Vector(v.co)
        d = sorted(h[k] - abs(p[k]) for k in range(3))
        e = d[1]  # distance to the nearest arris
        q = Vector([max(-h[k] + R, min(h[k] - R, p[k])) for k in range(3)])
        r = p - q
        if r.length > 1e-9:
            nrm = r.normalized()
            p = q + nrm * R
        else:
            k = min(range(3), key=lambda k: h[k] - abs(p[k]))
            nrm = Vector([0.0, 0.0, 0.0])
            nrm[k] = 1.0 if p[k] > 0 else -1.0
        off = lift * noise.noise(p * 2.5 + sv) + 0.001 * noise.noise(p * 15.0 + sv)
        if e < 0.06:
            ch = noise.noise(p * 7.0 + sv * 2.0) - 0.2
            if ch > 0:
                off -= chip * 0.045 * ch * (1.0 - e / 0.06) ** 1.5
        if dish and nrm.z > 0.7:
            u = max(0.0, min(1.0, min(h[0] - abs(p[0]), h[1] - abs(p[1])) / 0.12))
            off -= dish * u * (0.6 + 0.4 * noise.noise(p * 3.0 + sv))
        v.co = p + nrm * off
    return bm


def plane_surf(origin, U, V, N):
    origin, U, V, N = Vector(origin), Vector(U), Vector(V), Vector(N)
    return lambda s, t: (origin + U * s + V * t, N)


def polyline(points, outward):
    """A 2D profile (y, z) with arc length t: returns (f(t) -> (point, normal), fold positions, length)."""
    pts = [Vector(p) for p in points]
    seg = [(pts[i], pts[i + 1]) for i in range(len(pts) - 1)]
    lens = [(b - a).length for a, b in seg]
    nrms = []
    for a, b in seg:
        d = (b - a).normalized()
        n = Vector((-d.y, d.x))
        if n.dot(Vector(outward)) < 0:
            n = -n
        nrms.append(n)
    folds, acc = [], 0.0
    for ln in lens[:-1]:
        acc += ln
        folds.append(acc)

    def f(t):
        acc = 0.0
        for i, ln in enumerate(lens):
            if t <= acc + ln + 1e-9 or i == len(lens) - 1:
                u = (t - acc) / ln
                p = seg[i][0].lerp(seg[i][1], max(0.0, min(1.0, u)))
                n = nrms[i]
                if abs(t - acc - ln) < 1e-6 and i + 1 < len(lens):
                    n = (n + nrms[i + 1]).normalized()
                return p, n
            acc += ln
    return f, folds, sum(lens)


def ashlar_rows(rnd, x0, x1, y0, y1, row_h=0.45):
    """WallBuilder.Ashlar's layout: courses of blocks with staggered joints, (x0, x1, z0, z1) each."""
    rects, y, row = [], y0, 0
    while y < y1 - 0.05:
        h = min(row_h * rnd.uniform(0.85, 1.12), y1 - y)
        if y1 - (y + h) < 0.15:
            h = y1 - y
        x = x0 - (0.0 if row % 2 == 0 else rnd.uniform(0.25, 0.45))
        while x < x1 - 0.02:
            w = rnd.uniform(0.55, 1.15)
            a, b = max(x, x0), min(x + w, x1)
            if x1 - b < 0.2:
                b = x1
            if b - a > 0.05:
                rects.append((a, b, y, y + h, rnd.uniform(-0.008, 0.01), rnd.randrange(10000)))
            x = b
        y += h
        row += 1
    return rects


def runs(rnd, x0, x1, lo, hi, end=0.3):
    """Lengths along a course (copings, plinth stones): (a, b) pairs."""
    out, x = [], x0
    while x < x1 - 0.02:
        b = min(x + rnd.uniform(lo, hi), x1)
        if x1 - b < end:
            b = x1
        out.append((x, b))
        x = b
    return out


# ---------------------------------------------------------------- game mesh with planar UV islands
class Low:
    """The game mesh: every piece is one UV island projected flat on its own plane, in metres (so the texel density
    is even), scaled down for hidden faces; lod 0 = near, 1 = far (split after the bake)."""

    def __init__(self):
        self.bm = bmesh.new()
        self.uv = self.bm.loops.layers.uv.new("UVMap")
        self.lod = self.bm.faces.layers.int.new("lod")

    def piece(self, o, bu, bv, lod=0, scale=1.0):
        return Piece(self, o, bu, bv, lod, scale)

    def box(self, centre, size, faces, lod=0, scale=1.0, hidden=()):
        """Faces of a box ('+x', '-y', ...), each its own island; those in hidden get a small one."""
        c, h = Vector(centre), Vector(size) / 2
        axes = {"x": 0, "y": 1, "z": 2}
        basis = {0: (Vector((0, 1, 0)), Vector((0, 0, 1))), 1: (Vector((1, 0, 0)), Vector((0, 0, 1))),
                 2: (Vector((1, 0, 0)), Vector((0, 1, 0)))}
        for f in faces:
            a, sign = axes[f[1]], (1 if f[0] == "+" else -1)
            b, cc = (a + 1) % 3, (a + 2) % 3
            pts = []
            for (i, j) in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                p = Vector(c)
                p[a] += sign * h[a]
                p[b] += i * h[b]
                p[cc] += j * h[cc]
                pts.append(p)
            n = Vector((0, 0, 0))
            n[a] = sign
            bu, bv = basis[a]
            pc = self.piece(c, bu, bv, lod, scale * (0.3 if f in hidden else 1.0))
            pc.poly(pts, n)


class Piece:
    def __init__(self, low, o, bu, bv, lod, scale):
        self.low, self.o, self.bu, self.bv, self.lodv = low, Vector(o), Vector(bu) * scale, Vector(bv) * scale, lod
        self.cache = {}

    def v(self, p):
        key = (round(p[0], 5), round(p[1], 5), round(p[2], 5))
        if key not in self.cache:
            self.cache[key] = self.low.bm.verts.new(p)
        return self.cache[key]

    def poly(self, pts, out):
        f = self.low.bm.faces.new([self.v(Vector(p)) for p in pts])
        f.normal_update()
        if f.normal.dot(Vector(out)) < 0:
            f.normal_flip()
        f[self.low.lod] = self.lodv
        for lp in f.loops:
            d = lp.vert.co - self.o
            luv = lp[self.low.uv]
            luv.uv = (d.dot(self.bu), d.dot(self.bv))
        return f


def tilt_of(seed):
    r = random.Random(seed)
    return (r.uniform(-0.016, 0.016), r.uniform(-0.016, 0.016))


def low_block(low, surf_o, U, V, N, s0, s1, t0, t1, dn, tilt=(0.0, 0.0), c=0.015, depth=RECESS, taper=0.015):
    """A block of the game mesh, one island: its face (at dn, tilted as the stone), a narrow arris, its sides back
    into the joint (flaring by taper, nearly meeting the next block's: the mortar shows only deep in the joint)."""
    o, U, V, N = Vector(surf_o), Vector(U), Vector(V), Vector(N)
    sc, tc = (s0 + s1) / 2, (t0 + t1) / 2

    def P(s, t, d, tilted=True):
        return o + U * s + V * t + N * (d + ((tilt[0] * (s - sc) + tilt[1] * (t - tc)) if tilted else 0.0))
    F = [P(s0 + c, t0 + c, dn), P(s1 - c, t0 + c, dn), P(s1 - c, t1 - c, dn), P(s0 + c, t1 - c, dn)]
    M = [P(s0, t0, dn - 0.012), P(s1, t0, dn - 0.012), P(s1, t1, dn - 0.012), P(s0, t1, dn - 0.012)]
    B = [P(s0 - taper, t0 - taper, -depth, False), P(s1 + taper, t0 - taper, -depth, False),
         P(s1 + taper, t1 + taper, -depth, False), P(s0 - taper, t1 + taper, -depth, False)]
    pc = low.piece(o, U, V)
    pc.poly(F, N)
    for k, side in enumerate((-V, U, V, -U)):
        k1 = (k + 1) % 4
        pc.poly((M[k], M[k1], F[k1], F[k]), N + side)
        pc.poly((B[k], B[k1], M[k1], M[k]), N * 0.3 + side)


def oct_dir(k):
    a = (k + 0.5) * math.pi / 4  # vertices between the flats; flats face the axes
    return Vector((math.cos(a), math.sin(a), 0.0))


def low_oct_profile(low, profile, origin, lod=0, scale=1.0):
    """Octagonal bands along a (circumradius, z) profile, a piece (island) per facet."""
    o = Vector(origin)
    for k in range(8):
        d0, d1 = oct_dir(k - 1), oct_dir(k)
        n = Vector((math.cos(k * math.pi / 4), math.sin(k * math.pi / 4), 0))
        pc = low.piece(o, (d1 - d0).normalized(), Vector((0, 0, 1)), lod, scale)
        for (r0, z0), (r1, z1) in zip(profile[:-1], profile[1:]):
            pc.poly((o + d0 * r0 + Vector((0, 0, z0)), o + d1 * r0 + Vector((0, 0, z0)),
                     o + d1 * r1 + Vector((0, 0, z1)), o + d0 * r1 + Vector((0, 0, z1))), n)


def low_oct_cap(low, r, z, origin, lod=0, scale=1.0):
    o = Vector(origin)
    pc = low.piece(o, Vector((1, 0, 0)), Vector((0, 1, 0)), lod, scale)
    pc.poly([o + oct_dir(k) * r + Vector((0, 0, z)) for k in range(8)], Vector((0, 0, 1)))


# ---------------------------------------------------------------- materials (Cycles procedurals, baked)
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


def mapping(nt, vec, scale, rot=(0, 0, 0)):
    m = nt.nodes.new("ShaderNodeMapping")
    m.inputs["Scale"].default_value = scale
    m.inputs["Rotation"].default_value = rot
    nt.links.new(vec, m.inputs["Vector"])
    return m.outputs["Vector"]


def ao(nt, dist, only_local=False):
    n = nt.nodes.new("ShaderNodeAmbientOcclusion")
    n.samples = 16
    n.only_local = only_local
    n.inputs["Distance"].default_value = dist
    return n.outputs["AO"]


def edge_mask(nt, radius, gain):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    bev = nt.nodes.new("ShaderNodeBevel")
    bev.samples = 8
    bev.inputs["Radius"].default_value = radius
    dot = nt.nodes.new("ShaderNodeVectorMath")
    dot.operation = "DOT_PRODUCT"
    nt.links.new(bev.outputs["Normal"], dot.inputs[0])
    nt.links.new(geo.outputs["Normal"], dot.inputs[1])
    return bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, dot.outputs["Value"]), gain, clamp=True)


def xyz(nt, vec):
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(vec, sep.inputs[0])
    return sep.outputs


def bump(nt, bsdf, h, strength, dist):
    b = nt.nodes.new("ShaderNodeBump")
    b.inputs["Strength"].default_value = strength
    b.inputs["Distance"].default_value = dist
    nt.links.new(h, b.inputs["Height"])
    nt.links.new(b.outputs["Normal"], bsdf.inputs["Normal"])


def weather(nt, col, p, z, nz, top, ground=0.0):
    """Shared weathering: rain streaks running down from under the top, lichen, moss and mud low down."""
    streak = bt.ramp_value(nt, noise_tex(nt, mapping(nt, p, (7.0, 7.0, 0.3)), 3.5, 3.0), 0.52, 0.78)
    below_top = bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, z, top - 2.4, top - 0.2),
                         bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, nz, 0.5, 0.8)))
    col = bt.mix(nt, col, (0.085, 0.082, 0.072), bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "MULTIPLY", streak, below_top), 0.5))
    lich = bt.ramp_value(nt, noise_tex(nt, p, 5.5, 6.0, 0.62), 0.64, 0.69)
    lich2 = bt.ramp_value(nt, noise_tex(nt, mapping(nt, p, (1.3, 1.3, 1.3)), 9.0, 5.0, 0.6), 0.66, 0.70)
    col = bt.mix(nt, col, (0.36, 0.25, 0.07), bt.mnode(nt, "MULTIPLY", lich, 0.55))          # yellow lichen
    col = bt.mix(nt, col, (0.42, 0.42, 0.38), bt.mnode(nt, "MULTIPLY", lich2, 0.45))         # grey crust
    low = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, z, ground - 0.05, ground + 1.0))
    patch = bt.ramp_value(nt, noise_tex(nt, p, 3.0, 5.0, 0.6), 0.42, 0.68)
    mud = bt.mnode(nt, "MULTIPLY", low, patch)
    col = bt.mix(nt, col, (0.075, 0.06, 0.042), bt.mnode(nt, "MULTIPLY", mud, 0.7))
    cav = bt.mnode(nt, "SUBTRACT", 1.0, ao(nt, 0.08))
    moss_m = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", low, 0.8), bt.mnode(nt, "MULTIPLY", cav, 0.6)),
                      bt.ramp_value(nt, noise_tex(nt, p, 4.0, 6.0, 0.65), 0.55, 0.72), clamp=True)
    col = bt.mix(nt, col, (0.055, 0.075, 0.025), bt.mnode(nt, "MULTIPLY", moss_m, 0.75))
    col = bt.mix(nt, col, (0.03, 0.027, 0.022), bt.mnode(nt, "MULTIPLY", cav, 1.0, clamp=True))
    return col


def stone_material(name, tones, top=4.2, worn=False, rough=0.86, tool=True):
    """Dressed stone: a tint per stone (random per island), mottling, grit and pits, tooling, fresh chipped arrises,
    sun-bleached tops, then the weather."""
    m, nt, bsdf = new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    p = tc.outputs["Object"]
    z = xyz(nt, geo.outputs["Position"])["Z"]
    nz = xyz(nt, geo.outputs["Normal"])["Z"]
    col = bt.ramp(nt, geo.outputs["Random Per Island"], tones)
    mott = noise_tex(nt, p, 1.8, 4.0)
    col = bt.mix(nt, col, bt.ramp(nt, mott, [(0.3, 0.86), (0.7, 1.08)]), 1.0, "MULTIPLY")
    grit = noise_tex(nt, p, 60.0, 6.0, 0.7)
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.86), (0.7, 1.1)]), 1.0, "MULTIPLY")
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    vor.inputs["Scale"].default_value = 70.0
    nt.links.new(p, vor.inputs["Vector"])
    pits = bt.mnode(nt, "MULTIPLY", bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, vor.outputs["Distance"], 0.03, 0.12)),
                    bt.ramp_value(nt, noise_tex(nt, p, 6.0, 3.0), 0.45, 0.65))
    col = bt.mix(nt, col, (0.05, 0.045, 0.04), bt.mnode(nt, "MULTIPLY", pits, 0.6))
    h = bt.mnode(nt, "SUBTRACT", bt.mnode(nt, "MULTIPLY", grit, 0.5), bt.mnode(nt, "MULTIPLY", pits, 0.6))
    if tool:  # chisel tooling: fine diagonal bands
        wave = nt.nodes.new("ShaderNodeTexWave")
        wave.wave_type, wave.bands_direction = "BANDS", "DIAGONAL"
        wave.inputs["Scale"].default_value = 26.0
        wave.inputs["Distortion"].default_value = 4.0
        wave.inputs["Detail"].default_value = 2.0
        nt.links.new(p, wave.inputs["Vector"])
        tl = bt.mnode(nt, "MULTIPLY", wave.outputs["Fac"], bt.ramp_value(nt, noise_tex(nt, p, 2.0, 2.0), 0.35, 0.7))
        col = bt.mix(nt, col, bt.ramp(nt, tl, [(0.0, 1.03), (1.0, 0.93)]), 1.0, "MULTIPLY")
        h = bt.mnode(nt, "ADD", h, bt.mnode(nt, "MULTIPLY", tl, 0.35))
    wear = bt.mnode(nt, "MULTIPLY", edge_mask(nt, 0.015, 5.0), bt.ramp_value(nt, noise_tex(nt, p, 30.0), 0.4, 0.6), clamp=True)
    col = bt.mix(nt, col, bt.mix(nt, col, (1.35, 1.3, 1.2), 1.0, "MULTIPLY"), bt.mnode(nt, "MULTIPLY", wear, 0.6))
    col = bt.mix(nt, col, bt.mix(nt, col, (1.12, 1.1, 1.06), 1.0, "MULTIPLY"), bt.ramp_value(nt, nz, 0.6, 0.9))  # bleached tops
    col = weather(nt, col, p, z, nz, top)
    nt.links.new(col, bsdf.inputs["Base Color"])
    nt.links.new(bt.mnode(nt, "ADD", rough - (0.12 if worn else 0.0), bt.mnode(nt, "MULTIPLY", grit, 0.08)), bsdf.inputs["Roughness"])
    bump(nt, bsdf, h, 0.45 if worn else 0.6, 0.004)
    return m


def mortar_material():
    m, nt, bsdf = new_mat("M_Mortar")
    tc = nt.nodes.new("ShaderNodeTexCoord")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    p = tc.outputs["Object"]
    grit = noise_tex(nt, p, 90.0, 5.0, 0.7)
    col = bt.ramp(nt, noise_tex(nt, p, 4.0, 4.0), [(0.3, (0.13, 0.12, 0.10)), (0.7, (0.17, 0.155, 0.13))])
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.75), (0.7, 1.15)]), 1.0, "MULTIPLY")
    col = weather(nt, col, p, xyz(nt, geo.outputs["Position"])["Z"], xyz(nt, geo.outputs["Normal"])["Z"], 4.2)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.95
    bump(nt, bsdf, grit, 0.6, 0.004)
    return m


def cells_material(name, tones, scale, edge, earth=True):
    """Rubble or flags drawn by cells (Voronoi): a tint per cell, dark joints, earth toward the foot."""
    m, nt, bsdf = new_mat(name)
    tc = nt.nodes.new("ShaderNodeTexCoord")
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    p = tc.outputs["Object"]
    wn = nt.nodes.new("ShaderNodeTexNoise")
    wn.inputs["Scale"].default_value = 2.0
    nt.links.new(p, wn.inputs["Vector"])
    sc = nt.nodes.new("ShaderNodeVectorMath")
    sc.operation = "SCALE"
    sc.inputs["Scale"].default_value = 0.08
    nt.links.new(wn.outputs["Color"], sc.inputs[0])
    w2 = nt.nodes.new("ShaderNodeVectorMath")
    w2.operation = "ADD"
    nt.links.new(p, w2.inputs[0])
    nt.links.new(sc.outputs[0], w2.inputs[1])
    vor = nt.nodes.new("ShaderNodeTexVoronoi")
    vor.feature = "DISTANCE_TO_EDGE"
    vor.inputs["Scale"].default_value = scale
    nt.links.new(w2.outputs[0], vor.inputs["Vector"])
    vc = nt.nodes.new("ShaderNodeTexVoronoi")
    vc.inputs["Scale"].default_value = scale
    nt.links.new(w2.outputs[0], vc.inputs["Vector"])
    sepc = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(vc.outputs["Color"], sepc.inputs["Color"])
    col = bt.ramp(nt, sepc.outputs["Red"], tones)
    grit = noise_tex(nt, p, 50.0, 6.0, 0.7)
    col = bt.mix(nt, col, bt.ramp(nt, grit, [(0.3, 0.84), (0.7, 1.1)]), 1.0, "MULTIPLY")
    joint = bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, vor.outputs["Distance"], 0.0, edge))
    col = bt.mix(nt, col, (0.035, 0.03, 0.025), bt.mnode(nt, "MULTIPLY", joint, 0.9))
    z = xyz(nt, geo.outputs["Position"])["Z"]
    col = weather(nt, col, p, z, xyz(nt, geo.outputs["Normal"])["Z"], 4.2)
    if earth:
        col = bt.mix(nt, col, (0.06, 0.045, 0.03), bt.mnode(nt, "SUBTRACT", 1.0, bt.ramp_value(nt, z, -1.3, -0.3)))
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.9
    h = bt.mnode(nt, "ADD", bt.mnode(nt, "MULTIPLY", bt.ramp_value(nt, vor.outputs["Distance"], 0.0, edge * 2.5), 1.0),
                 bt.mnode(nt, "MULTIPLY", grit, 0.3))
    bump(nt, bsdf, h, 0.8, 0.01)
    return m


# Linear base colours round WallBuilder's (Stone sRGB 0.55, 0.52, 0.48; dark 0.40, 0.38, 0.35; light 0.66, 0.63, 0.58)
# (warm sandstone as the wall reads in the game's sun: a buff tint per block, a few greyer and a few ochre)
ASHLAR = [(0.0, (0.18, 0.165, 0.14)), (0.25, (0.25, 0.222, 0.18)), (0.5, (0.285, 0.252, 0.198)), (0.7, (0.225, 0.208, 0.18)),
          (0.85, (0.295, 0.25, 0.178)), (1.0, (0.255, 0.21, 0.155))]
DARK = [(0.0, (0.11, 0.1, 0.085)), (0.5, (0.15, 0.132, 0.105)), (1.0, (0.18, 0.155, 0.115))]
LIGHT = [(0.0, (0.29, 0.268, 0.23)), (0.5, (0.35, 0.318, 0.265)), (1.0, (0.38, 0.335, 0.265))]


def materials():
    return {"ashlar": stone_material("M_Ashlar", ASHLAR),
            "dark": stone_material("M_StoneDark", DARK, tool=False),
            "light": stone_material("M_StoneLight", LIGHT, worn=True),
            "mortar": mortar_material(),
            "rubble": cells_material("M_Rubble", [(0.0, (0.09, 0.085, 0.075)), (0.5, (0.14, 0.125, 0.10)), (1.0, (0.17, 0.15, 0.12))], 5.0, 0.06),
            "flags": cells_material("M_Flags", LIGHT, 1.6, 0.025, earth=False)}


# ---------------------------------------------------------------- the segment
def merlon_xs():
    inner0, inner1 = -L / 2 + PIER_MERLON_W / 2, L / 2 - PIER_MERLON_W / 2
    span = inner1 - inner0
    n = max(1, round((span - 0.55) / (0.7 + 0.55)))
    gap = (span - n * 0.7) / (n + 1)
    return [inner0 + gap + 0.35 + i * (0.7 + gap) for i in range(n)]


def build_wall(coll, mats):
    rnd = random.Random(4100)
    x0, x1 = -L / 2, L / 2
    hi = {k: Acc() for k in ("ashlar", "dark", "light", "mortar", "rubble")}
    low = Low()

    # faces of coursed ashlar: (origin, U, V, N, layout in (s, t)); outer, inner, the breastwork's walk side
    faces = [((0, -FACE, 0), (1, 0, 0), (0, 0, 1), (0, -1, 0), ashlar_rows(rnd, x0, x1, 0.35, WALK + BREAST_H), (x0, x1)),
             ((0, FACE, 0), (-1, 0, 0), (0, 0, 1), (0, 1, 0), ashlar_rows(rnd, x0, x1, 0.35, WALK - 0.15), (-x1, -x0)),
             ((0, -OUTER_WALK, 0), (-1, 0, 0), (0, 0, 1), (0, 1, 0), ashlar_rows(rnd, x0, x1, WALK, WALK + BREAST_H, 0.28), (-x1, -x0))]
    for o, U, V, N, rects, (s_lo, s_hi) in faces:
        surf = plane_surf(o, U, V, N)
        for (a, b, z0, z1, dn, seed) in rects:
            if U[0] < 0:  # the layout is in x; this face runs along -x
                a, b = -b, -a
            s0, s1 = a + (GAP / 2 if a > s_lo + 1e-6 else 0), b - (GAP / 2 if b < s_hi - 1e-6 else 0)
            t0, t1 = z0 + GAP / 2, z1 - GAP / 2
            hi["ashlar"].add(pillow(surf, s0, s1, t0, t1, seed, dn=dn, tilt=tilt_of(seed)))
            low_block(low, o, U, V, N, s0, s1, t0, t1, dn, tilt_of(seed))
        zs = [r[2] for r in rects] + [r[3] for r in rects]
        # the mortar behind: a small island (it shows only in the joints)
        mo = Vector(o) + Vector(N) * -(RECESS - 0.002)
        pc = low.piece(mo, U, V, 0, 0.15)
        pc.poly([mo + Vector(U) * s + Vector(V) * t for s, t in ((s_lo, min(zs)), (s_hi, min(zs)), (s_hi, max(zs)), (s_lo, max(zs)))], N)

    # mortar core (high): the body and the breastwork's
    core = bmesh.new()
    bmesh.ops.create_cube(core, size=1.0)
    bmesh.ops.scale(core, vec=(L, 2 * (FACE - RECESS - 0.005), WALK - 0.025 + 0.25), verts=core.verts)
    hi["mortar"].add(core, Matrix.Translation((0, 0, (WALK - 0.025 - 0.25) / 2)))
    core = bmesh.new()
    bmesh.ops.create_cube(core, size=1.0)
    bmesh.ops.scale(core, vec=(L, PARA_T - 2 * (RECESS + 0.005), BREAST_H + 0.1), verts=core.verts)
    hi["mortar"].add(core, Matrix.Translation((0, -(FACE + OUTER_WALK) / 2, WALK + BREAST_H / 2 - 0.05)))

    # walkway flags: two across, the joint between them staggered (as in the code)
    row = 0
    for (a, b) in runs(rnd, x0, x1, 0.6, 1.0, 0.25):
        split = FACE + (-OUTER_WALK - FACE) * (0.45 if row % 2 == 0 else 0.6)
        for (ya, yb) in ((FACE, split), (split, -OUTER_WALK)):
            w, d = b - a - 0.02, abs(ya - yb) - 0.02
            hi["light"].add(rbox((w, d, 0.08), rnd.randrange(9999), R=0.012, dish=0.004), Matrix.Translation(((a + b) / 2, (ya + yb) / 2, WALK - 0.04)))
        row += 1
    low.box((0, (FACE - OUTER_WALK) / 2, WALK - 0.001), (L, FACE + OUTER_WALK, 0.002), ["+z"])
    pc = low.piece((0, FACE, 0), (-1, 0, 0), (0, 0, 1))
    pc.poly([(x1, FACE, 3.51), (x0, FACE, 3.51), (x0, FACE, WALK), (x1, FACE, WALK)], (0, 1, 0))

    # string course under the walkway's inner edge
    for (a, b) in runs(rnd, x0, x1, 0.9, 1.3):
        hi["dark"].add(rbox((b - a - 0.015, 0.16, 0.14), rnd.randrange(9999), R=0.015), Matrix.Translation(((a + b) / 2, 0.94, WALK - 0.16)))
    low.box((0, 0.94, WALK - 0.16), (L, 0.16, 0.14), ["+y", "+z", "-z"], hidden=("-z",))

    # coping on the breastwork
    for (a, b) in runs(rnd, x0, x1, 0.8, 1.3):
        hi["light"].add(rbox((b - a - 0.015, PARA_T + 0.06, 0.08), rnd.randrange(9999), R=0.014), Matrix.Translation(((a + b) / 2, -(FACE - PARA_T / 2), WALK + BREAST_H + 0.04)))
    low.box((0, -(FACE - PARA_T / 2), WALK + BREAST_H + 0.04), (L, PARA_T + 0.06, 0.08), ["+z", "-y", "+y", "-z"], hidden=("-z",))

    # merlons: two blocks and a cap each
    y0m = WALK + BREAST_H + 0.08
    for mx in merlon_xs():
        h1 = MERLON_H * rnd.uniform(0.45, 0.55)
        yc = -(FACE - PARA_T / 2)
        for (za, zb) in ((y0m, y0m + h1), (y0m + h1, y0m + MERLON_H)):
            hi["ashlar"].add(rbox((0.67, PARA_T, zb - za - 0.03), rnd.randrange(9999), R=0.022, step=0.022), Matrix.Translation((mx, yc, (za + zb) / 2)))
        hi["light"].add(rbox((0.76, PARA_T + 0.06, 0.08), rnd.randrange(9999), R=0.014), Matrix.Translation((mx, yc, y0m + MERLON_H + 0.04)))
        core = bmesh.new()
        bmesh.ops.create_cube(core, size=1.0)
        bmesh.ops.scale(core, vec=(0.62, PARA_T - 0.05, MERLON_H), verts=core.verts)
        hi["mortar"].add(core, Matrix.Translation((mx, yc, y0m + MERLON_H / 2)))
        low.box((mx, yc, y0m + MERLON_H / 2), (0.67, PARA_T, MERLON_H), ["+x", "-x", "+y", "-y"])
        low.box((mx, yc, y0m + MERLON_H + 0.04), (0.76, PARA_T + 0.06, 0.08), ["+z", "+x", "-x", "+y", "-y", "-z"], hidden=("-z",))
        # far: one box per merlon
        low.box((mx, yc, y0m + MERLON_H / 2 + 0.04 - 0.04), (0.7, PARA_T, MERLON_H + 0.08 + 0.08), ["+z", "+x", "-x", "+y", "-y"], lod=1, scale=0.25)

    # plinth: big rough stones, battered back to the face; the rubble foundation under it
    for side in (-1, 1):
        prof, folds, plen = polyline([(side * PLINTH_OUT, -0.25), (side * PLINTH_OUT, 0.30), (side * FACE, 0.45)], (side, 0.2))

        def surf(s, t, prof=prof, side=side):
            q, n = prof(t)
            return Vector((s * -side, q.x, q.y)), Vector((0.0, n.x, n.y))
        for (a, b) in runs(rnd, x0, x1, 0.9, 1.4):
            a, b = sorted((a * -side, b * -side))
            hi["dark"].add(pillow(surf, a + 0.02, b - 0.02, 0.0, plen, rnd.randrange(9999), step=0.025, R=0.04, tfold=folds,
                                  Rf=0.03, lift=0.008, chip=1.4))
        U = Vector((-side, 0, 0))
        for (za, zb, sc) in ((FOOT, 0.0, 0.4), (0.0, 0.30, 1.0)):
            for lod, scale in ((0, sc), (1, sc * 0.25)):
                pc = low.piece((0, side * PLINTH_OUT, 0), U, (0, 0, 1), lod, scale)
                pc.poly([(x0, side * PLINTH_OUT, za), (x1, side * PLINTH_OUT, za), (x1, side * PLINTH_OUT, zb), (x0, side * PLINTH_OUT, zb)], (0, side, 0))
        slope_v = Vector((0, -side * (PLINTH_OUT - FACE), 0.15)).normalized()
        for lod, scale in ((0, 1.0), (1, 0.25)):
            pc = low.piece((0, side * PLINTH_OUT, 0.30), U, slope_v, lod, scale)
            pc.poly([(x0, side * PLINTH_OUT, 0.30), (x1, side * PLINTH_OUT, 0.30), (x1, side * FACE, 0.45), (x0, side * FACE, 0.45)], (0, side, 1))
    found = rbox((L, 2 * FOUND_OUT, -0.2 - FOOT), 77, R=0.03, step=0.05, lift=0.006, chip=0.0)
    hi["rubble"].add(found, Matrix.Translation((0, 0, (FOOT - 0.2) / 2)))
    core = bmesh.new()
    bmesh.ops.create_cube(core, size=1.0)
    bmesh.ops.scale(core, vec=(L, 2 * PLINTH_OUT - 0.1, 0.5), verts=core.verts)
    hi["mortar"].add(core, Matrix.Translation((0, 0, 0.0)))

    # far: the same planes without blocks
    def far_quad(o, U, V, pts, n):
        pc = low.piece(o, U, V, 1, 0.25)
        pc.poly(pts, n)
    zt = WALK + BREAST_H + 0.08
    far_quad((0, -FACE, 0), (1, 0, 0), (0, 0, 1), [(x0, -FACE, 0.45), (x1, -FACE, 0.45), (x1, -FACE, zt), (x0, -FACE, zt)], (0, -1, 0))
    far_quad((0, FACE, 0), (-1, 0, 0), (0, 0, 1), [(x0, FACE, 0.45), (x1, FACE, 0.45), (x1, FACE, WALK), (x0, FACE, WALK)], (0, 1, 0))
    far_quad((0, 0, WALK), (1, 0, 0), (0, 1, 0), [(x0, -OUTER_WALK, WALK), (x1, -OUTER_WALK, WALK), (x1, FACE, WALK), (x0, FACE, WALK)], (0, 0, 1))
    far_quad((0, -OUTER_WALK, 0), (-1, 0, 0), (0, 0, 1), [(x0, -OUTER_WALK, WALK), (x1, -OUTER_WALK, WALK), (x1, -OUTER_WALK, zt), (x0, -OUTER_WALK, zt)], (0, 1, 0))
    far_quad((0, 0, zt), (1, 0, 0), (0, 1, 0), [(x0, -FACE, zt), (x1, -FACE, zt), (x1, -OUTER_WALK, zt), (x0, -OUTER_WALK, zt)], (0, 0, 1))

    highs = [hi[k].obj(f"hi_wall_{k}", coll, mats[k]) for k in hi]
    return highs, low


# ---------------------------------------------------------------- the pier
def oct_surface(profile, origin):
    """(s, t) -> point on an octagonal surface: s round the octagon (metres at the shaft's radius), t along a
    (circumradius, z) profile."""
    side = 2 * PIER_R * math.sin(math.pi / 8)
    prof, folds, plen = polyline(profile, (1.0, 0.3))
    o = Vector(origin)

    def surf(s, t):
        q, n2 = prof(t)
        r = q.x
        u = (s / side) % 8.0
        k = int(math.floor(u))
        f = u - k
        p = oct_dir(k - 1).lerp(oct_dir(k), f) * r
        fn = Vector((math.cos(k * math.pi / 4), math.sin(k * math.pi / 4), 0))
        if f < 1e-4 or f > 1 - 1e-4:  # on a corner: the two flats' normals averaged
            kk = k if f < 0.5 else k + 1
            fn = (Vector((math.cos(kk * math.pi / 4), math.sin(kk * math.pi / 4), 0)) +
                  Vector((math.cos((kk - 1) * math.pi / 4), math.sin((kk - 1) * math.pi / 4), 0))).normalized()
        return o + p + Vector((0, 0, q.y)), (fn * n2.x + Vector((0, 0, n2.y))).normalized()
    return surf, folds, plen, side


def build_pier(coll, mats):
    rnd = random.Random(4300)
    O = PIER_OFFSET
    hi = {k: Acc() for k in ("ashlar", "dark", "light", "mortar", "flags")}
    low = Low()
    r, rf = PIER_R, PIER_R + 0.25
    joints = [0.5 + 0.45 * i for i in range(1, 7)]  # 0.95 .. 3.2
    courses = [0.5] + joints + [PIER_TOP - 0.2]

    # foot: one big stone per corner, from below the ground up the batter
    surf, folds, plen, side = oct_surface([(rf, FOOT), (rf, 0.3), (r, 0.5)], O)
    for k in range(8):
        s0 = (k - 0.5) * side
        hi["dark"].add(pillow(surf, s0 + 0.012, s0 + side - 0.012, 0.0, plen, rnd.randrange(9999), step=0.03, R=0.04,
                              sfold=[k * side], tfold=folds, Rf=0.03, lift=0.008, chip=1.4))
    # shaft: four stones a course, each round two corners, the joints moving a flat each course
    for c, (za, zb) in enumerate(zip(courses[:-1], courses[1:])):
        surf, _, _, _ = oct_surface([(r, za - 0.5), (r, zb + 0.5)], O)
        for k in range(4):
            s0 = (2 * k + 0.5 + (c % 2)) * side
            s1 = s0 + 2 * side
            hi["ashlar"].add(pillow(surf, s0 + 0.01, s1 - 0.01, 0.5 + 0.012, (zb - za) + 0.5 - 0.012, rnd.randrange(9999),
                                    dn=rnd.uniform(-0.004, 0.005), sfold=[math.ceil(s0 / side) * side, math.ceil(s0 / side) * side + side]))
    # corbelled top: a ring of four cap stones over the shaft, their tops running in a little; flags in the middle
    surf, folds, plen, _ = oct_surface([(r, PIER_TOP - 0.2), (r + 0.1, PIER_TOP - 0.12), (r + 0.1, PIER_TOP), (r - 0.18, PIER_TOP)], O)
    for k in range(4):
        s0 = (2 * k + 0.5) * side
        hi["light"].add(pillow(surf, s0 + 0.01, s0 + 2 * side - 0.01, 0.012, plen, rnd.randrange(9999), tfold=folds, Rf=0.015,
                               sfold=[math.ceil(s0 / side) * side, math.ceil(s0 / side) * side + side]))
    top = bmesh.new()
    vs = [top.verts.new(O + oct_dir(k) * (r - 0.12) + Vector((0, 0, PIER_TOP - 0.004))) for k in range(8)]
    top.faces.new(vs)
    hi["flags"].add(top)
    # mortar core
    core = bmesh.new()
    rings = []
    for (rr, zz) in ((rf - 0.08, FOOT), (rf - 0.08, 0.3), (r - 0.08, 0.5), (r - 0.08, PIER_TOP - 0.01)):
        rings.append([core.verts.new(O + oct_dir(k) * rr + Vector((0, 0, zz))) for k in range(8)])
    for a, b in zip(rings[:-1], rings[1:]):
        for k in range(8):
            core.faces.new((a[k], a[(k + 1) % 8], b[(k + 1) % 8], b[k]))
    core.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(core, faces=list(core.faces))
    hi["mortar"].add(core)

    # breastwork outside: two courses of two stones, a coping, a merlon
    by, bz0 = -(FACE - PARA_T / 2 + 0.06), PIER_TOP
    for (za, zb, split) in ((bz0, bz0 + BREAST_H / 2, -0.1), (bz0 + BREAST_H / 2, bz0 + BREAST_H, 0.15)):
        for (xa, xb) in ((-0.65, split), (split, 0.65)):
            hi["ashlar"].add(rbox((xb - xa - 0.02, PARA_T + 0.12, zb - za - 0.02), rnd.randrange(9999), R=0.02),
                             Matrix.Translation(O + Vector(((xa + xb) / 2, by, (za + zb) / 2))))
    hi["light"].add(rbox((PIER_MERLON_W + 0.56, PARA_T + 0.18, 0.08), rnd.randrange(9999), R=0.014), Matrix.Translation(O + Vector((0, by, bz0 + BREAST_H + 0.04))))
    m0, myc = bz0 + BREAST_H + 0.08, -(FACE - PARA_T / 2)
    h1 = MERLON_H * rnd.uniform(0.45, 0.55)
    for (za, zb) in ((m0, m0 + h1), (m0 + h1, m0 + MERLON_H)):
        hi["ashlar"].add(rbox((PIER_MERLON_W - 0.03, PARA_T, zb - za - 0.03), rnd.randrange(9999), R=0.022, step=0.022), Matrix.Translation(O + Vector((0, myc, (za + zb) / 2))))
    hi["light"].add(rbox((PIER_MERLON_W + 0.06, PARA_T + 0.06, 0.08), rnd.randrange(9999), R=0.014), Matrix.Translation(O + Vector((0, myc, m0 + MERLON_H + 0.04))))
    # mortar cores, inside the stones on every side (a core flush with a face showed through it)
    for (sx, sy, z0c, z1c, yc) in ((1.24, PARA_T + 0.06, bz0 - 0.05, bz0 + BREAST_H, by), (PIER_MERLON_W - 0.08, PARA_T - 0.06, m0 - 0.05, m0 + MERLON_H, myc)):
        core = bmesh.new()
        bmesh.ops.create_cube(core, size=1.0)
        bmesh.ops.scale(core, vec=(sx, sy, z1c - z0c), verts=core.verts)
        hi["mortar"].add(core, Matrix.Translation(O + Vector((0, yc, (z0c + z1c) / 2))))

    # game mesh: the foot (underground small), the shaft with a groove at each course, the corbel, the top
    low_oct_profile(low, [(rf, FOOT), (rf, 0.0)], O, 0, 0.4)
    prof = [(rf, 0.0), (rf, 0.3), (r, 0.5)]
    for j in joints:
        prof += [(r, j - 0.02), (r - 0.05, j), (r, j + 0.02)]
    prof += [(r, PIER_TOP - 0.2), (r + 0.1, PIER_TOP - 0.12), (r + 0.1, PIER_TOP)]
    low_oct_profile(low, prof, O)
    low_oct_cap(low, r + 0.1, PIER_TOP, O)
    low.box(O + Vector((0, by, bz0 + BREAST_H / 2)), (1.3, PARA_T + 0.12, BREAST_H), ["+x", "-x", "+y", "-y"])
    low.box(O + Vector((0, by, bz0 + BREAST_H + 0.04)), (PIER_MERLON_W + 0.56, PARA_T + 0.18, 0.08), ["+z", "+x", "-x", "+y", "-y", "-z"], hidden=("-z",))
    low.box(O + Vector((0, myc, m0 + MERLON_H / 2)), (PIER_MERLON_W - 0.03, PARA_T, MERLON_H), ["+x", "-x", "+y", "-y"])
    low.box(O + Vector((0, myc, m0 + MERLON_H + 0.04)), (PIER_MERLON_W + 0.06, PARA_T + 0.06, 0.08), ["+z", "+x", "-x", "+y", "-y", "-z"], hidden=("-z",))
    # far
    low_oct_profile(low, [(rf, FOOT), (rf, 0.3), (r, 0.5), (r, PIER_TOP - 0.2), (r + 0.1, PIER_TOP)], O, 1, 0.25)
    low_oct_cap(low, r + 0.1, PIER_TOP, O, 1, 0.25)
    low.box(O + Vector((0, by, bz0 + (BREAST_H + 0.08) / 2)), (1.3, PARA_T + 0.12, BREAST_H + 0.08), ["+z", "+x", "-x", "+y", "-y"], lod=1, scale=0.25)
    low.box(O + Vector((0, myc, m0 + (MERLON_H + 0.08) / 2)), (PIER_MERLON_W, PARA_T, MERLON_H + 0.08), ["+z", "+x", "-x", "+y", "-y"], lod=1, scale=0.25)

    highs = [hi[k].obj(f"hi_pier_{k}", coll, mats[k]) for k in hi]
    return highs, low


# ---------------------------------------------------------------- bake, split, export
def pack(ob):
    bpy.context.view_layer.update()
    for o in list(bpy.context.view_layer.objects):
        if o is not None:
            o.select_set(False)
    ob.select_set(True)
    bpy.context.view_layer.objects.active = ob
    with bpy.context.temp_override(active_object=ob, object=ob, selected_objects=[ob], selected_editable_objects=[ob]):
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        try:
            bpy.ops.uv.select_all(action="SELECT")
        except RuntimeError:
            pass
        try:
            bpy.ops.uv.pack_islands(rotate=True, rotate_method="CARDINAL", scale=True, margin_method="FRACTION",
                                    margin=0.0045, shape_method="AABB")
        except TypeError:
            bpy.ops.uv.pack_islands(rotate=True, margin=0.0045)
        bpy.ops.object.mode_set(mode="OBJECT")


def preview(mat, name):
    nt = mat.node_tree
    for n in list(nt.nodes):
        if n.type not in ("BSDF_PRINCIPLED", "OUTPUT_MATERIAL"):
            nt.nodes.remove(n)
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")

    def img(suffix, data):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = bpy.data.images.load(os.path.join(TEX, f"T_{name}_{suffix}.png"), check_existing=True)
        n.image.colorspace_settings.name = "Non-Color" if data else "sRGB"
        return n
    bc, orm, nrm = img("BC", False), img("ORM", True), img("N", True)
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sp = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sp.inputs["Color"])
    nt.links.new(sp.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sp.outputs["Blue"], bsdf.inputs["Metallic"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])


def tris(me):
    return sum(len(p.vertices) - 2 for p in me.polygons)


def finish(name, highs, low, coll, res, offset=Vector()):
    import bake_maps
    mat = bpy.data.materials.new(f"S_Stone_{name}")
    lob = obj_from_bm(f"{name}_bake", low.bm, coll, mat, smooth=False)
    pack(lob)
    for attr in ("visible_diffuse", "visible_glossy", "visible_shadow", "visible_transmission", "visible_volume_scatter"):
        setattr(lob, attr, False)  # the game mesh lies on the stones: AO rays must not hit it
    others = [o for o in bpy.data.objects if o.type == "MESH" and o not in highs and o is not lob]
    for o in others:
        o.hide_render = True
    bpy.context.view_layer.update()
    r = bake_maps.run(low=lob.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                      res=res, samples=SAMPLES, margin_px=16, extrusion=0.05, out=TEX, name=name, pack_orm=True)
    print("BAKE", name, r["ok"], r.get("device"))
    for o in others:
        o.hide_render = False
    for attr in ("visible_diffuse", "visible_glossy", "visible_shadow", "visible_transmission", "visible_volume_scatter"):
        setattr(lob, attr, True)
    preview(mat, name)
    # split near / far, back to the origin, triangulated
    lob.data.transform(Matrix.Translation(-offset))
    root = bpy.data.objects.new(name, None)
    coll.objects.link(root)
    out = {}
    for lod, suffix in ((0, "Body"), (1, "Far")):
        bm = bmesh.new()
        bm.from_mesh(lob.data)
        tag = bm.faces.layers.int.get("lod")
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if f[tag] != lod], context="FACES")
        bmesh.ops.triangulate(bm, faces=list(bm.faces))
        ob = obj_from_bm(f"{name}_{suffix}", bm, coll, mat, smooth=False)  # flat, as baked
        ob.parent = root
        out[suffix] = ob
    out["Far"].hide_render = True
    bpy.data.objects.remove(lob, do_unlink=True)
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    print("STATS", name, "near", tris(out["Body"].data), "far", tris(out["Far"].data), "high",
          sum(tris(h.data) for h in highs))
    return root


def export(name):
    import export_asset
    r = export_asset.run(preset="unity", objects=[name], out=os.path.join(OUT_DIR, f"{name}.fbx"),
                         set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
    print("EXPORT", name, r["ok"], r["warnings"])
    for src, dst in (("BC", "BaseColor"), ("N", "Normal"), ("ORM", "ORM")):
        shutil.copyfile(os.path.join(TEX, f"T_{name}_{src}.png"), os.path.join(OUT_DIR, f"{name}_{dst}.png"))


def review_set():
    """WallSet (for review_render.py only, not exported): two segments turning a corner, piers at the joints, as the
    game puts them together (a segment's ends stand inside its piers)."""
    coll = collection("Review")
    root = bpy.data.objects.new("WallSet", None)
    coll.objects.link(root)
    rot = Matrix.Rotation(math.pi / 2, 4, "Z")  # the second segment turns in at the right end, its outside to +X
    for (name, src, m) in (("SetWallA", "Wall", Matrix()), ("SetWallB", "Wall", Matrix.Translation((L / 2, L / 2, 0)) @ rot),
                           ("SetPier0", "WallPier", Matrix.Translation((-L / 2, 0, 0))),
                           ("SetPier1", "WallPier", Matrix.Translation((L / 2, 0, 0))),
                           ("SetPier2", "WallPier", Matrix.Translation((L / 2, L, 0)) @ rot)):
        for suffix in ("Body", "Far"):
            ob = bpy.data.objects.new(f"{name}_{suffix}" if suffix == "Body" else f"{name}_Far", bpy.data.objects[f"{src}_{suffix}"].data)
            coll.objects.link(ob)
            ob.matrix_world = m
            ob.parent = root
            ob.hide_render = suffix == "Far"


def main():
    bt.wipe()
    mats = materials()
    roots = []
    if "Wall" in MODELS:
        c = collection("Wall")
        highs, low = build_wall(c, mats)
        roots.append(finish("Wall", highs, low, c, RES))
    if "WallPier" in MODELS:
        c = collection("WallPier")
        highs, low = build_pier(c, mats)
        roots.append(finish("WallPier", highs, low, c, PIER_RES, PIER_OFFSET))
    if "Wall" in MODELS and "WallPier" in MODELS:
        review_set()
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "Wall.blend"))
    if "--no-export" not in argv:
        for r in roots:
            export(r.name)


main()
