"""Shared kit for the Blender animals of Battle of Ages (docs/MODELS.md): the same shape language as SdfCreature.cs
(smooth-blended ellipsoids and round cones on a joint hierarchy, carves), sculpted in numpy on a fine grid, meshed with
OpenVDB (Volume to Mesh), painted per vertex, skinned to the game's joints and baked onto a light game mesh.

Coordinates: shapes and joints are declared in the game's VisualModel space (Unity: x right, y up, z forward, the
animal faces +Z), exactly as the C# builders declare them, so the joints and sizes stay those of the game. Blender
objects get Blender axes (front = -Y, up = +Z): Blender = (-x, -z, y) of Unity.
"""
import math
import os
import tempfile

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))


# ---------------------------------------------------------------- axes

def u2b(p):
    p = np.asarray(p, dtype=np.float64)
    return np.stack([-p[..., 0], -p[..., 2], p[..., 1]], axis=-1)


def b2u(p):
    p = np.asarray(p, dtype=np.float64)
    return np.stack([-p[..., 0], p[..., 2], -p[..., 1]], axis=-1)


def rot_x(a):
    c, s = math.cos(a), math.sin(a)
    return np.array([[1, 0, 0], [0, c, -s], [0, s, c]])


def rot_y(a):
    c, s = math.cos(a), math.sin(a)
    return np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])


def rot_z(a):
    c, s = math.cos(a), math.sin(a)
    return np.array([[c, -s, 0], [s, c, 0], [0, 0, 1]])


def euler(e):
    """Unity's Quaternion.Euler(x, y, z) as a matrix (Z first, then X, then Y)."""
    x, y, z = (math.radians(v) for v in e)
    return rot_y(y) @ rot_x(x) @ rot_z(z)


def srgb_to_linear(c):
    c = np.clip(c, 0.0, None)
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def il(a, b, v):
    """Mathf.InverseLerp (clamped)."""
    return np.clip((v - a) / (b - a), 0.0, 1.0)


def mix(a, b, t):
    t = np.asarray(t)[..., None]
    return a + (np.asarray(b) - a) * t


# ---------------------------------------------------------------- value noise (0..1), like SdfCreature.Noise

def _hash(ix, iy, iz):
    h = (ix * 73856093) ^ (iy * 19349663) ^ (iz * 83492791)
    h = ((h ^ (h >> 13)) * 1274126177) & 0x7FFFFFFF
    return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0


def noise(p):
    p = np.asarray(p, dtype=np.float64)
    f = np.floor(p)
    t = p - f
    t = t * t * (3 - 2 * t)
    i = f.astype(np.int64)
    out = 0.0
    for dx in (0, 1):
        for dy in (0, 1):
            for dz in (0, 1):
                w = (t[..., 0] if dx else 1 - t[..., 0]) * (t[..., 1] if dy else 1 - t[..., 1]) * (t[..., 2] if dz else 1 - t[..., 2])
                out = out + w * _hash(i[..., 0] + dx, i[..., 1] + dy, i[..., 2] + dz)
    return out


# ---------------------------------------------------------------- rig + shapes

class Shape:
    pass


class Creature:
    """Joints (name -> position, rotation in VisualModel space) and SdfCreature-style shapes on them."""

    def __init__(self, root_bone="Body"):
        self.root = root_bone
        self.bones = {root_bone: (np.zeros(3), np.eye(3), None)}
        self.order = [root_bone]
        self.unions, self.carves = [], []
        # late: unions applied after the carves (an eyeball in its carved socket, lids over it);
        # low_mode False: shapes the light game mesh leaves out (thin cups that would break up at its coarser grid)
        self.late = []
        self.late_mode, self.low_mode = False, True

    # -- joints (local position / Unity euler relative to the parent joint, as SdfCreature's Joint())
    def joint(self, name, parent, local_pos, local_euler=(0, 0, 0)):
        pp, pr, _ = self.bones[parent]
        self.bones[name] = (pp + pr @ np.asarray(local_pos, float), pr @ euler(local_euler), parent)
        self.order.append(name)
        return name

    def to_root(self, bone, p):
        bp, br, _ = self.bones[bone]
        return bp + br @ np.asarray(p, float)

    # -- shapes (bone-local coordinates, colours sRGB as in the C# builders)
    def _add(self, s, carve):
        s.late, s.low = self.late_mode and not carve, self.low_mode
        (self.carves if carve else self.late if s.late else self.unions).append(s)
        return s

    def ellipsoid(self, bone, c, r, e, color, k, paint=1.0, rough=0.85, carve=False):
        s = Shape()
        s.kind, s.bone, s.k, s.paint, s.rough = "E", bone, k, paint, rough
        s.color = None if color is None else np.asarray(color[:3], float)
        s.c = self.to_root(bone, c)
        s.R = self.bones[bone][1] @ euler(e)
        s.r = np.asarray(r, float)
        s.bc, s.br = s.c, float(max(r))
        return self._add(s, carve)

    def carve_ellipsoid(self, bone, c, r, e, k, color=None):
        return self.ellipsoid(bone, c, r, e, color, k, 0.0, carve=True)

    def cone(self, bone, a, b, ra, rb, color, k, squash=(1, 1, 1), paint=1.0, rough=0.85, carve=False):
        s = Shape()
        s.kind, s.bone, s.k, s.paint, s.rough = "C", bone, k, paint, rough
        s.color = None if color is None else np.asarray(color[:3], float)
        ar, br_ = self.to_root(bone, a), self.to_root(bone, b)
        mid = (ar + br_) / 2
        s.R = self.bones[bone][1]
        s.sq = np.asarray(squash, float)
        s.mid = mid
        s.A = (s.R.T @ (ar - mid)) / s.sq
        s.B = (s.R.T @ (br_ - mid)) / s.sq
        s.ra, s.rb = ra, rb
        s.fix = float(min(squash))
        s.bc, s.br = mid, float(np.linalg.norm(ar - br_) / 2 + max(ra, rb))
        return self._add(s, carve)

    def carve_cone(self, bone, a, b, ra, rb, k, color=None, squash=(1, 1, 1)):
        return self.cone(bone, a, b, ra, rb, color, k, squash, 0.0, carve=True)

    # -- distances (Unity coordinate components, any broadcastable shapes)
    @staticmethod
    def distance(s, X, Y, Z):
        if s.kind == "E":
            dx, dy, dz = X - s.c[0], Y - s.c[1], Z - s.c[2]
            R = s.R
            qx = R[0, 0] * dx + R[1, 0] * dy + R[2, 0] * dz
            qy = R[0, 1] * dx + R[1, 1] * dy + R[2, 1] * dz
            qz = R[0, 2] * dx + R[1, 2] * dy + R[2, 2] * dz
            rx, ry, rz = s.r
            k0 = np.sqrt((qx / rx) ** 2 + (qy / ry) ** 2 + (qz / rz) ** 2)
            k1 = np.sqrt((qx / rx ** 2) ** 2 + (qy / ry ** 2) ** 2 + (qz / rz ** 2) ** 2)
            return np.where(k1 > 1e-9, k0 * (k0 - 1) / np.maximum(k1, 1e-9), -min(s.r))
        dx, dy, dz = X - s.mid[0], Y - s.mid[1], Z - s.mid[2]
        R = s.R
        qx = (R[0, 0] * dx + R[1, 0] * dy + R[2, 0] * dz) / s.sq[0]
        qy = (R[0, 1] * dx + R[1, 1] * dy + R[2, 1] * dz) / s.sq[1]
        qz = (R[0, 2] * dx + R[1, 2] * dy + R[2, 2] * dz) / s.sq[2]
        a, b, r1, r2 = s.A, s.B, s.ra, s.rb
        ba = b - a
        l2 = float(ba @ ba)
        rr = r1 - r2
        a2 = l2 - rr * rr
        il2 = 1.0 / l2
        pax, pay, paz = qx - a[0], qy - a[1], qz - a[2]
        y = pax * ba[0] + pay * ba[1] + paz * ba[2]
        z = y - l2
        xvx, xvy, xvz = pax * l2 - ba[0] * y, pay * l2 - ba[1] * y, paz * l2 - ba[2] * y
        x2 = xvx * xvx + xvy * xvy + xvz * xvz
        y2 = y * y * l2
        z2 = z * z * l2
        sg = 1.0 if rr >= 0 else -1.0
        k = sg * rr * rr * x2
        r_end = np.sqrt(x2 + z2) * il2 - r2
        r_start = np.sqrt(x2 + y2) * il2 - r1
        r_mid = (np.sqrt(np.maximum(x2 * a2 * il2, 0)) + y * rr) * il2 - r1
        sz = np.where(z >= 0, 1.0, -1.0)
        sy = np.where(y >= 0, 1.0, -1.0)
        d = np.where(sz * a2 * z2 > k, r_end, np.where(sy * a2 * y2 < k, r_start, r_mid))
        return d * s.fix

    @staticmethod
    def smin(a, b, k):
        hh = np.clip(0.5 + 0.5 * (b - a) / k, 0.0, 1.0)
        return b + (a - b) * hh - k * hh * (1 - hh)

    # -- the field on a Blender-axes grid
    def field(self, h, lo_b, hi_b, carve=True, inflate=0.0, low=False):
        lo_b, hi_b = np.asarray(lo_b, float), np.asarray(hi_b, float)
        n = np.ceil((hi_b - lo_b) / h).astype(int) + 1
        F = np.full(tuple(n), 1.0, dtype=np.float32)
        bx = lo_b[0] + h * np.arange(n[0])
        by = lo_b[1] + h * np.arange(n[1])
        bz = lo_b[2] + h * np.arange(n[2])

        def apply(s, union):
            cb = u2b(s.bc)
            reach = s.br + s.k + 3 * h
            i0 = np.maximum(np.floor((cb - reach - lo_b) / h).astype(int), 0)
            i1 = np.minimum(np.ceil((cb + reach - lo_b) / h).astype(int) + 1, n)
            if np.any(i1 <= i0):
                return
            X = (-bx[i0[0]:i1[0]])[:, None, None].astype(np.float32)
            Z = (-by[i0[1]:i1[1]])[None, :, None].astype(np.float32)
            Y = (bz[i0[2]:i1[2]])[None, None, :].astype(np.float32)
            d = self.distance(s, X, Y, Z).astype(np.float32)
            sub = F[i0[0]:i1[0], i0[1]:i1[1], i0[2]:i1[2]]
            if union:
                sub[...] = self.smin(sub, d, s.k)
            else:
                sub[...] = -self.smin(-sub, d, s.k)

        def keep(s):
            return s.low or not low

        for s in self.unions:
            if keep(s):
                apply(s, True)
        if carve:
            for s in self.carves:
                if keep(s):
                    apply(s, False)
        for s in self.late:
            if keep(s):
                apply(s, True)
        return F - inflate

    def sample(self, P, shapes):
        """Distances of points P (n, 3, Unity) to each shape: (len(shapes), n)."""
        X, Y, Z = P[:, 0], P[:, 1], P[:, 2]
        return np.stack([self.distance(s, X, Y, Z) for s in shapes])

    def field_at(self, P, carve=True):
        d = np.full(len(P), 1.0)
        for s in self.unions:
            d = self.smin(d, self.distance(s, P[:, 0], P[:, 1], P[:, 2]), s.k)
        if carve:
            for s in self.carves:
                d = -self.smin(-d, self.distance(s, P[:, 0], P[:, 1], P[:, 2]), s.k)
        for s in self.late:
            d = self.smin(d, self.distance(s, P[:, 0], P[:, 1], P[:, 2]), s.k)
        return d

    # -- per-vertex data (rest pose)
    def shape_colors(self, P):
        """Blended shape colour, paintable weight and roughness (SdfCreature.ShapeColor)."""
        solid = self.unions + self.late
        shapes = solid + [s for s in self.carves if s.color is not None]
        D = self.sample(P, shapes)
        D[len(solid):] = np.abs(D[len(solid):])
        dmin = D.min(axis=0)
        col, paint, rough, wsum = np.zeros((len(P), 3)), np.zeros(len(P)), np.zeros(len(P)), np.zeros(len(P))
        for i, s in enumerate(shapes):
            sigma = max(0.004, s.k * 0.35)
            w = np.exp(-(D[i] - dmin) / sigma)
            col += s.color[None, :] * w[:, None]
            paint += s.paint * w
            rough += s.rough * w
            wsum += w
        return col / wsum[:, None], paint / wsum, rough / wsum

    def weights(self, P, sigma=0.05, top=4):
        """Skin weights per vertex (SdfCreature.Weights): each bone scores by its nearest shape; the best four, normalised."""
        solid = self.unions + self.late
        D = self.sample(P, solid)
        dmin = D.min(axis=0)
        score = np.zeros((len(self.order), len(P)))
        for i, s in enumerate(solid):
            b = self.order.index(s.bone)
            score[b] = np.maximum(score[b], np.exp(-(D[i] - dmin) / sigma))
        idx = np.argsort(-score, axis=0)[:top]
        w = np.take_along_axis(score, idx, axis=0)
        w[w < 0.02] = 0.0
        w /= w.sum(axis=0, keepdims=True)
        return idx.T, w.T


# ---------------------------------------------------------------- meshing

def collection(name):
    c = bpy.data.collections.get(name) or bpy.data.collections.new(name)
    if c.name not in bpy.context.scene.collection.children:
        bpy.context.scene.collection.children.link(c)
    return c


def wipe():
    for ob in list(bpy.data.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    for coll in (bpy.data.meshes, bpy.data.materials, bpy.data.images, bpy.data.volumes, bpy.data.armatures):
        for d in list(coll):
            coll.remove(d)


def mesh_from_field(F, lo_b, h, name, coll):
    """Iso-surface (field < 0 inside) of a Blender-axes grid as a mesh object, through an OpenVDB volume."""
    import openvdb as vdb
    dens = np.clip(0.5 - F / (2 * h), 0.0, 1.0).astype(np.float32)
    grid = vdb.FloatGrid()
    grid.copyFromArray(dens)
    grid.name = "density"
    grid.transform = vdb.createLinearTransform(voxelSize=h)
    path = os.path.join(tempfile.gettempdir(), f"bo_{name}_{os.getpid()}.vdb")
    vdb.write(path, grids=[grid])
    vol = bpy.data.volumes.new(name + "_vol")
    vol.filepath = path
    vob = bpy.data.objects.new(name + "_vol", vol)
    bpy.context.scene.collection.objects.link(vob)
    holder = bpy.data.objects.new(name + "_holder", bpy.data.meshes.new(name + "_holder"))
    bpy.context.scene.collection.objects.link(holder)
    mod = holder.modifiers.new("mesh", "VOLUME_TO_MESH")
    mod.object = vob
    mod.grid_name = "density"
    mod.threshold = 0.5
    mod.resolution_mode = "GRID"
    mod.adaptivity = 0.0
    bpy.context.view_layer.update()
    ev = holder.evaluated_get(bpy.context.evaluated_depsgraph_get())
    me = bpy.data.meshes.new_from_object(ev)
    hm = holder.data
    bpy.data.objects.remove(holder, do_unlink=True)
    bpy.data.meshes.remove(hm)
    bpy.data.objects.remove(vob, do_unlink=True)
    bpy.data.volumes.remove(vol)
    os.remove(path)
    me.name = name
    me.transform(Matrix.Translation(Vector(lo_b)))
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    # keep only the largest piece (stray specks of the iso-surface)
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.verts.ensure_lookup_table()
    seen, pieces = set(), []
    for v in bm.verts:
        if v.index in seen:
            continue
        stack, piece = [v], []
        seen.add(v.index)
        while stack:
            a = stack.pop()
            piece.append(a)
            for e in a.link_edges:
                b = e.other_vert(a)
                if b.index not in seen:
                    seen.add(b.index)
                    stack.append(b)
        pieces.append(piece)
    pieces.sort(key=len, reverse=True)
    for piece in pieces[1:]:
        bmesh.ops.delete(bm, geom=piece, context="VERTS")
    bm.to_mesh(me)
    bm.free()
    for p in me.polygons:
        p.use_smooth = True
    return ob


def verts_unity(ob):
    me = ob.data
    co = np.zeros(len(me.vertices) * 3)
    me.vertices.foreach_get("co", co)
    return b2u(co.reshape(-1, 3))


def normals_unity(ob):
    me = ob.data
    n = np.zeros(len(me.vertices) * 3)
    me.vertices.foreach_get("normal", n)
    return b2u(n.reshape(-1, 3))


def set_point_attr(ob, name, values, kind):
    me = ob.data
    if name in me.attributes:
        me.attributes.remove(me.attributes[name])
    a = me.attributes.new(name, kind, "POINT")
    key = "color" if kind == "FLOAT_COLOR" else "vector" if kind == "FLOAT_VECTOR" else "value"
    a.data.foreach_set(key, np.ascontiguousarray(values, dtype=np.float32).ravel())


def decimate(ob, target_tris, keep=None, keep_factor=0.0):
    """Collapse to about target_tris; keep (0..1 per vertex) marks where to keep detail: Blender multiplies an edge's
    collapse cost by 1 + (2 - w_a - w_b) * factor for vertex-group weights w, so the group gets 1 - keep."""
    tris = sum(len(p.vertices) - 2 for p in ob.data.polygons)
    if tris <= target_tris:
        return
    m = ob.modifiers.new("dec", "DECIMATE")
    m.decimate_type = "COLLAPSE"
    m.ratio = target_tris / tris
    m.use_collapse_triangulate = True
    if keep is not None:
        g = ob.vertex_groups.new(name="keep_detail")
        for v, k in enumerate(keep):
            g.add([v], float(max(0.05, 1.0 - 0.7 * k)), "REPLACE")  # never 0: a zero-weight vertex is not collapsed at all
        m.vertex_group = g.name
        m.vertex_group_factor = keep_factor
    apply_modifiers(ob)
    if keep is not None:
        ob.vertex_groups.remove(ob.vertex_groups["keep_detail"])


def apply_modifiers(ob):
    bpy.context.view_layer.update()
    ev = ob.evaluated_get(bpy.context.evaluated_depsgraph_get())
    me = bpy.data.meshes.new_from_object(ev)
    old = ob.data
    ob.modifiers.clear()
    ob.data = me
    bpy.data.meshes.remove(old)


def tri_count(ob):
    return sum(len(p.vertices) - 2 for p in ob.data.polygons)


def smooth_mesh(ob, iterations=2, factor=0.5):
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    for _ in range(iterations):
        bmesh.ops.smooth_vert(bm, verts=bm.verts, factor=factor, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.to_mesh(ob.data)
    bm.free()


# ---------------------------------------------------------------- tubes (antlers, horns)

def catmull(points, radii, per_seg):
    P = [np.asarray(p, float) for p in points]
    P = [P[0] * 2 - P[1]] + P + [P[-1] * 2 - P[-2]]
    out, rad = [], []
    for i in range(1, len(P) - 2):
        p0, p1, p2, p3 = P[i - 1], P[i], P[i + 1], P[i + 2]
        for j in range(per_seg):
            t = j / per_seg
            t2, t3 = t * t, t * t * t
            out.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3))
            rad.append(radii[i - 1] + (radii[i] - radii[i - 1]) * t)
    out.append(P[-2])
    rad.append(radii[-1])
    return np.array(out), np.array(rad)


def tube_bm(bm, pts, radii, sides, bump=None, tip_close=True):
    """Tube along Blender-space points; returns the per-vertex distance along it (0 base .. 1 tip)."""
    n = len(pts)
    seg = np.linalg.norm(np.diff(pts, axis=0), axis=1)
    along = np.concatenate([[0], np.cumsum(seg)])
    along /= along[-1]
    t0 = pts[1] - pts[0]
    t0 /= np.linalg.norm(t0)
    ref = np.array([0, 0, 1.0]) if abs(t0[2]) < 0.9 else np.array([1.0, 0, 0])
    u = np.cross(t0, ref)
    u /= np.linalg.norm(u)
    rings, ts, tans = [], [], []
    for i in range(n):
        tan = pts[min(i + 1, n - 1)] - pts[max(i - 1, 0)]
        tan /= np.linalg.norm(tan)
        u = u - tan * (u @ tan)
        u /= np.linalg.norm(u)
        v = np.cross(tan, u)
        ring = []
        for k in range(sides):
            a = 2 * math.pi * k / sides
            d = math.cos(a) * u + math.sin(a) * v
            r = radii[i] * (1 + (bump(pts[i], d, along[i]) if bump else 0))
            ring.append(bm.verts.new(Vector(pts[i] + d * r)))
            ts.append(along[i])
            tans.append(tan)
        rings.append(ring)
    for i in range(n - 1):
        for k in range(sides):
            k2 = (k + 1) % sides
            bm.faces.new((rings[i][k], rings[i][k2], rings[i + 1][k2], rings[i + 1][k]))
    bm.faces.new(list(reversed(rings[0])))
    if tip_close:
        tip = bm.verts.new(Vector(pts[-1] + (pts[-1] - pts[-2]) / np.linalg.norm(pts[-1] - pts[-2]) * radii[-1]))
        ts.append(1.0)
        tans.append(tans[-1])
        for k in range(sides):
            bm.faces.new((rings[-1][k], rings[-1][(k + 1) % sides], tip))
    return ts, tans


# ---------------------------------------------------------------- materials

def _n(nt, kind, **kw):
    node = nt.nodes.new(kind)
    for k, v in kw.items():
        setattr(node, k, v)
    return node


def attr(nt, name, kind="GEOMETRY"):
    a = _n(nt, "ShaderNodeAttribute")
    a.attribute_name = name
    a.attribute_type = kind
    return a


def vmath(nt, op, a, b=None, scale=None):
    m = _n(nt, "ShaderNodeVectorMath", operation=op)
    nt.links.new(a, m.inputs[0])
    if b is not None:
        if isinstance(b, (int, float)):
            m.inputs[1].default_value = (b, b, b)
        else:
            nt.links.new(b, m.inputs[1])
    if scale is not None:
        if isinstance(scale, (int, float)):
            m.inputs["Scale"].default_value = scale
        else:
            nt.links.new(scale, m.inputs["Scale"])
    return m.outputs["Value"] if op in ("DOT_PRODUCT", "LENGTH", "DISTANCE") else m.outputs["Vector"]


def fmath(nt, op, a, b=None, clamp=False):
    m = _n(nt, "ShaderNodeMath", operation=op, use_clamp=clamp)
    for i, v in enumerate((a, b)):
        if v is None:
            continue
        if isinstance(v, (int, float)):
            m.inputs[i].default_value = v
        else:
            nt.links.new(v, m.inputs[i])
    return m.outputs[0]


def streak_noise(nt, pos, flow, perp, par, detail=2.0):
    """3D noise stretched along the per-point flow: hair lying in that direction."""
    t = vmath(nt, "DOT_PRODUCT", pos, flow)
    ppar = vmath(nt, "SCALE", flow, scale=t)
    pperp = vmath(nt, "SUBTRACT", pos, ppar)
    co = vmath(nt, "ADD", vmath(nt, "SCALE", pperp, scale=perp), vmath(nt, "SCALE", ppar, scale=par))
    nz = _n(nt, "ShaderNodeTexNoise")
    nz.inputs["Scale"].default_value = 1.0
    nz.inputs["Detail"].default_value = detail
    nz.inputs["Roughness"].default_value = 0.6
    nt.links.new(co, nz.inputs["Vector"])
    return nz.outputs["Fac"]


def high_material(name="M_CreatureHigh", strand=(150.0, 13.0), clump=(34.0, 4.5), bump_strength=1.0):
    """High-model material from per-point attributes: Col (sRGB-painted coat), rough, fur (0..1), flow (hair direction)."""
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tc = _n(nt, "ShaderNodeTexCoord")
    pos = tc.outputs["Object"]
    flow = attr(nt, "flow").outputs["Vector"]
    fur = attr(nt, "fur").outputs["Fac"]
    strands = streak_noise(nt, pos, flow, strand[0], strand[1], 3.0)
    clumps = streak_noise(nt, pos, flow, clump[0], clump[1], 2.0)
    hair = fmath(nt, "ADD", fmath(nt, "MULTIPLY", strands, 0.55), fmath(nt, "MULTIPLY", clumps, 0.45))
    # colour: strands lighter / darker, clumps a little, only where there is fur
    shade = _n(nt, "ShaderNodeMix", data_type="FLOAT")
    nt.links.new(fur, shade.inputs["Factor"])
    shade.inputs["A"].default_value = 1.0
    nt.links.new(fmath(nt, "ADD", 0.62, fmath(nt, "MULTIPLY", hair, 0.74)), shade.inputs["B"])
    col = attr(nt, "Col").outputs["Color"]
    tint = _n(nt, "ShaderNodeMix", data_type="RGBA", blend_type="MULTIPLY")
    tint.inputs["Factor"].default_value = 1.0
    nt.links.new(col, tint.inputs["A"])
    nt.links.new(shade.outputs["Result"], tint.inputs["B"])
    nt.links.new(tint.outputs["Result"], bsdf.inputs["Base Color"])
    rough = attr(nt, "rough").outputs["Fac"]
    nt.links.new(rough, bsdf.inputs["Roughness"])
    bsdf.inputs["Metallic"].default_value = 0.0
    bmp = _n(nt, "ShaderNodeBump")
    bmp.inputs["Distance"].default_value = 0.004
    nt.links.new(fmath(nt, "MULTIPLY", fur, bump_strength), bmp.inputs["Strength"])
    nt.links.new(hair, bmp.inputs["Height"])
    nt.links.new(bmp.outputs["Normal"], bsdf.inputs["Normal"])
    return mat


def overlay_maps(main, sub, keys):
    """Pastes the texels of a second bake (sub: map -> path, baked with a small margin) over the main one where the
    second bake wrote anything (its base colour is not black), in place."""
    def load(p):
        im = bpy.data.images.load(p, check_existing=False)
        im.colorspace_settings.name = "Non-Color"
        w, h = im.size
        return im, np.array(im.pixels[:], np.float32).reshape(h, w, 4)

    _, ref = load(sub["basecolor"])
    mask = ref[..., :3].max(axis=2) > 1e-4
    for k in keys:
        im, px = load(main[k])
        _, sp = load(sub[k])
        px[mask] = sp[mask]
        im.pixels.foreach_set(px.ravel())
        im.filepath_raw = main[k]
        im.file_format = "PNG"
        im.save()
        bpy.data.images.remove(im)
    return int(mask.sum())


def fill_gaps(paths, mask_from):
    """Fills every texel outside the UV islands with the colour of the nearest islands (push-pull), in place. The bake
    margin is only 16 px: thin islands (antler strips) then took the black background in the far mips."""
    def load(p):
        im = bpy.data.images.load(p, check_existing=False)
        im.colorspace_settings.name = "Non-Color"  # raw values, written back unchanged
        w, h = im.size
        return im, np.array(im.pixels[:], np.float32).reshape(h, w, 4)

    _, ref = load(mask_from)
    mask = ref[..., :3].max(axis=2) > 1e-4
    for p in paths:
        im, px = load(p)
        levels = [(px[..., :3] * mask[..., None], mask.astype(np.float32))]
        while levels[-1][1].shape[0] > 1:
            c, w = levels[-1]
            h2, w2 = c.shape[0] // 2, c.shape[1] // 2
            c2 = c[:h2 * 2, :w2 * 2].reshape(h2, 2, w2, 2, 3).sum(axis=(1, 3))
            n2 = w[:h2 * 2, :w2 * 2].reshape(h2, 2, w2, 2).sum(axis=(1, 3))
            levels.append((c2, n2))
        fill = levels[-1][0] / np.maximum(levels[-1][1], 1e-6)[..., None]
        for c, w in reversed(levels[:-1]):
            up = np.repeat(np.repeat(fill, 2, axis=0), 2, axis=1)[:c.shape[0], :c.shape[1]]
            mean = c / np.maximum(w, 1e-6)[..., None]
            fill = np.where((w > 0)[..., None], mean, up)
        px[..., :3] = np.where(mask[..., None], px[..., :3], fill)
        im.pixels.foreach_set(px.ravel())
        im.filepath_raw = p
        im.file_format = "PNG"
        im.save()
        bpy.data.images.remove(im)


def preview_material(mat, tex_dir, name):
    """Game look in Blender: the baked maps on the low mesh."""
    nt = mat.node_tree if mat.use_nodes else None
    if nt is None:
        mat.use_nodes = True
        nt = mat.node_tree
    for n in list(nt.nodes):
        if n.type not in ("BSDF_PRINCIPLED", "OUTPUT_MATERIAL"):
            nt.nodes.remove(n)
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")

    def img(suffix, data):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = bpy.data.images.load(os.path.join(tex_dir, f"T_{name}_{suffix}.png"), check_existing=True)
        n.image.colorspace_settings.name = "Non-Color" if data else "sRGB"
        return n

    bc, orm, nrm = img("BC", False), img("ORM", True), img("N", True)
    nt.links.new(bc.outputs["Color"], bsdf.inputs["Base Color"])
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    nt.links.new(orm.outputs["Color"], sep.inputs["Color"])
    nt.links.new(sep.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sep.outputs["Blue"], bsdf.inputs["Metallic"])
    nm = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nrm.outputs["Color"], nm.inputs["Color"])
    nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])


# ---------------------------------------------------------------- rig

def build_armature(cr, coll, name="Rig"):
    """Armature whose bones sit on the creature's joints (heads at the joints, names as in the game)."""
    arm = bpy.data.armatures.new(name)
    ob = bpy.data.objects.new(name, arm)
    coll.objects.link(ob)
    bpy.context.view_layer.objects.active = ob
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    ob.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    children = {n: [c for c in cr.order if cr.bones[c][2] == n] for n in cr.order}
    eb = {}
    for n in cr.order:
        pos, R, parent = cr.bones[n]
        head = u2b(pos)
        kids = children[n]
        if kids and n != cr.root:
            tail = u2b(cr.bones[kids[0]][0])
        else:
            tail = u2b(pos + R @ np.array([0, 0.08, 0]))
        if np.linalg.norm(tail - head) < 0.01:
            tail = head + np.array([0, 0, 0.05])
        b = arm.edit_bones.new(n)
        b.head, b.tail = Vector(head), Vector(tail)
        if parent:
            b.parent = eb[parent]
        eb[n] = b
    bpy.ops.object.mode_set(mode="OBJECT")
    return ob


def skin(ob, rig, idx, w, names):
    """Vertex groups from per-vertex bone indices / weights, and an Armature modifier on rig."""
    ob.vertex_groups.clear()
    groups = [ob.vertex_groups.new(name=n) for n in names]
    for vi in range(len(idx)):
        for j in range(idx.shape[1]):
            if w[vi, j] > 0:
                groups[idx[vi, j]].add([vi], float(w[vi, j]), "REPLACE")
    ob.parent = rig
    m = ob.modifiers.new("Armature", "ARMATURE")
    m.object = rig


def rigid_skin(ob, rig, bone):
    ob.vertex_groups.clear()
    g = ob.vertex_groups.new(name=bone)
    g.add(list(range(len(ob.data.vertices))), 1.0, "REPLACE")
    ob.parent = rig
    m = ob.modifiers.new("Armature", "ARMATURE")
    m.object = rig


def smart_uv(objs, angle=70.0, margin=0.004):
    bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
    for o in bpy.context.view_layer.objects:
        if o is not None:
            o.select_set(False)
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(angle), island_margin=margin, area_weight=0.0, scale_to_bounds=False)
    bpy.ops.uv.pack_islands(margin=margin, rotate=True)
    bpy.ops.object.mode_set(mode="OBJECT")
    for o in objs:
        o.select_set(False)


def transfer_uvs(src, dst):
    """UVs of dst from the nearest face of src (a hand-reduced distant mesh in the same atlas)."""
    if not dst.data.uv_layers:
        dst.data.uv_layers.new(name=src.data.uv_layers[0].name)
    m = dst.modifiers.new("uvt", "DATA_TRANSFER")
    m.object = src
    m.use_loop_data = True
    m.data_types_loops = {"UV"}
    m.loop_mapping = "POLYINTERP_NEAREST"
    apply_modifiers(dst)


def export(root_name, category):
    import sys
    sys.path.insert(0, os.path.join(os.path.expanduser("~"), ".claude", "skills", "blender-export-pipelines", "scripts"))
    import export_asset
    out = os.path.join(PROJECT, "Assets", "Models", category, "x.fbx")
    r = export_asset.run(preset="unity", objects=[root_name], out=out, batch=True,
                         set=["bake_space_transform=False", "axis_up=Z", "axis_forward=Y"])
    print("EXPORT", [(os.path.basename(f["file"]), f["ok"]) for f in r["files"]], r["warnings"])
    return r
