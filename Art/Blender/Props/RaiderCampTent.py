"""Raider tent for Battle of Ages (docs/MODELS.md §4.2): a detailed high model baked onto a light game mesh.

  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Props/RaiderCampTent.py -- [--res 2048] [--samples 64] [--no-export] [--no-bake <scratch.blend>]
Writes textures/T_RaiderTent_*.png, RaiderTent.blend, Assets/Models/Props/RaiderTent.fbx (+ _BaseColor/_Normal/_ORM).
The design and sizes of the code-built tent it replaces (Utils/CampBuilder.BuildTent): an A-frame canvas tent, ridge
along the length at 2.05 m, panels down to a hem 0.1 m off the ground at +-1.55 m, 3.2 m long, the door in the front
(-Y in Blender, +Z in the game) with both flaps tied back, a closed back, a ridge pole on two uprights, guy ropes to
pegs 1.1 m out front and back, four pegs along each hem, a bedroll and a fur inside.
High: canvas sewn from strips (felled seams, hemmed edges, patches), sagging between the ridge and the pegs with
tension folds from each peg, sun-bleached on top, mud and rain streaks below; rough poles, three-strand rope, split
pegs, a striped wool bedroll with straps, a pelt. Low: the same canvas surface (both sides), ~1 600 triangles.
Blender: front = -Y, up = +Z, 1 unit = 1 m.
"""
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector, noise

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import RaiderCamp as rc  # noqa: E402

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 64
NAME = "RaiderTent"
rng = random.Random(11)

W, L, H, E = 1.55, 1.6, 2.05, 0.1      # half width at the hem, half length, ridge height, hem height
TH = 0.006                              # half the canvas thickness (outer and inner side)
SLOPE = math.hypot(W, H - E)
PEG_Y = [-L + 0.3 + k * (2 * L - 0.6) / 3 for k in range(4)]
HP = H + 0.035                          # ridge pole axis (pressed into the canvas: no sky between them)
UPRIGHT_Y = L + 0.06
GUY_Y = UPRIGHT_Y + 1.1
PEG_X = W + 0.24
TIE = {s: Vector((s * 1.30, -L - 0.32, 0.95)) for s in (-1, 1)}
BEDROLL = (Vector((-0.55, -0.2, 0.1)), Vector((0.55, -0.2, 0.1)), 0.1)
FUR = (Vector((-0.1, 0.6, 0.0)), math.radians(-12))

# piece ids (face attribute "piece"): canvas sheets get one conformal island each
P_POLE, P_SMALL, P_BED = 100, 101, 102
CANVAS = {}  # (kind, s, side) -> piece id
for k, key in enumerate([(kd, s, sd) for kd in ("panel", "flap") for s in (-1, 1) for sd in ("out", "in")]
                        + [("back", 0, "out"), ("back", 0, "in")]):
    CANVAS[key] = k + 1


# ---------------------------------------------------------------- the canvas surface
def n_side(s):
    return Vector((s * (H - E), 0, W)).normalized()


def hem_pull(y):
    return min(1.0, sum(math.exp(-((y - yk) / 0.2) ** 2) for yk in PEG_Y))


def wrinkle(s, u, v):
    """Folds of the high canvas along the panel normal: tension fans from each peg, folds from the ridge ends, waves."""
    y = -L + 2 * L * v
    up = (1 - u) * SLOPE
    w = 0.0
    for yk in PEG_Y:
        dy = y - yk
        ang = math.atan2(dy, up + 0.08)
        w += 0.010 * math.cos(ang * 10) * math.exp(-up / 0.55) * math.exp(-(dy / 0.5) ** 2)
    for ye in (-L, L):
        d = abs(y - ye)
        w += 0.007 * math.sin((u * SLOPE + d) * 14) * math.exp(-(d + u * SLOPE * 0.5) / 0.45)
    q = Vector((u * SLOPE * 1.6, y * 1.6, s * 3.0))
    w += noise.noise(q) * 0.007 + noise.noise(q * 3.1) * 0.0025
    w *= 1 - math.exp(-u * SLOPE / 0.08)
    return max(-0.017, min(0.017, w))


def panel_point(s, u, v, high=False):
    y = -L + 2 * L * v
    p = Vector((s * W * u, y, H + (E - H) * u))
    f = hem_pull(y)
    h = u ** 3  # the hem is pulled out and down at each peg and rides up between them
    p += Vector((s * (0.05 * f - 0.015), 0, -0.03 * f + 0.05 * (1 - f))) * h
    sag = math.sin(math.pi * u) * (0.55 + 0.45 * math.sin(math.pi * v)) * 0.12 * (1 - 0.35 * f * u)
    n = n_side(s)
    p -= n * sag
    if high:
        p += n * wrinkle(s, u, v)
    return p


def back_point(u, f, high=False):
    """The closed back: row u from the apex (0) to the hem (1), f across from the left panel's edge to the right's."""
    a, b = panel_point(-1, u, 1.0, high), panel_point(1, u, 1.0, high)
    p = a.lerp(b, f)
    p += Vector((0, -0.05, 0)) * math.sin(math.pi * f) * math.sin(math.pi * u)   # it sags in a little
    p += Vector((0, 0, 0.05)) * math.sin(math.pi * f) * u ** 3                   # the hem rides up between corners
    if high:
        q = Vector((p.x * 1.7, p.z * 1.7, 7.0))
        w = noise.noise(q) * 0.006 + noise.noise(q * 3.3) * 0.002
        w += 0.006 * math.sin(f * math.pi * 9 + u * 3) * math.exp(-(1 - u) * 2.5) * math.sin(math.pi * f)
        p += Vector((0, 1, 0)) * w * (1 - math.exp(-u * SLOPE / 0.08))
    return p


def flap_normal(s):
    a, b = panel_point(s, 0, 0), panel_point(s, 1, 0)
    mid = panel_point(s, 0.5, 0)
    n = (b - a).cross(TIE[s] - mid).normalized()
    return n if n.dot((mid + TIE[s]) / 2 - Vector((0, 0, 1))) > 0 else -n


def flap_point(s, sig, tau, high=False):
    """A door flap tied back: sig along its edge sewn to the panel (ridge 0 .. hem 1), tau out to the gathered tie."""
    a = panel_point(s, sig, 0.0, high)
    f = TIE[s] + Vector((0, 0, (0.5 - sig) * 0.12))
    t = tau * tau * (3 - 2 * tau)
    p = a.lerp(f, t)
    n = flap_normal(s)
    p += n * 0.08 * math.sin(math.pi * tau) * math.sin(math.pi * sig) ** 0.7       # billows out
    amp = 0.045 * math.sin(math.pi * tau) ** 0.6 * tau ** 0.5                       # folds gathered to the tie
    fold = math.sin(sig * math.pi * 3.5 + 0.4)
    if high:
        fold += 0.3 * math.sin(sig * math.pi * 9 + 1.1) + 0.15 * noise.noise(Vector((sig * 6, tau * 4, s)))
    return p + n * amp * fold


def surf_normal(fun, x, y, ref):
    e = 1e-3
    du = fun(min(x + e, 1.0), y) - fun(max(x - e, 0.0), y)
    dv = fun(x, min(y + e, 1.0)) - fun(x, max(y - e, 0.0))
    n = du.cross(dv)
    if n.length < 1e-9:
        return ref.normalized()
    n.normalize()
    return n if n.dot(ref) > 0 else -n


UP = Vector((0, 0, 1))


def panel_normal(s, u, v, high):
    """The offset direction of a panel's layers; straight up on the ridge, so both panels' layers meet there."""
    if u == 0.0:
        return UP
    return surf_normal(lambda a, b: panel_point(s, a, b, high), u, v, n_side(s))


def seam_fix(kind, s, high):
    """Where a sheet is sewn to a panel (the back's sides, the flap's sewn edge, the ridge) its layers take the panel's
    offset, so the two sides close the seam instead of leaving a slit the sky shows through."""
    def fix(x, y, n):
        if kind == "panel":
            return UP if x == 0.0 else n
        if kind == "back":
            if x == 0.0:
                return UP
            if y in (0.0, 1.0):
                return panel_normal(-1 if y == 0.0 else 1, x, 1.0, high)
            return n
        return panel_normal(s, x, 0.0, high) if y == 0.0 else n
    return fix


def build_sheet(bm, fun, rows, cols, ref, side, tri=False, extra=None, nfix=None):
    """One side ("out": +TH along the normal facing ref, "in": -TH, faces turned inward) of a canvas sheet.
    Returns (vertex grid, faces). extra(vert, x, y) stores per-vertex data (high: canvas coords); nfix(x, y, n) may
    replace the offset direction (seams)."""
    off = TH if side == "out" else -TH
    grid = []
    for i in range(rows + 1):
        x = i / rows
        n_in_row = (i + 1) if tri else (cols + 1)
        row = []
        for j in range(n_in_row):
            y = (j / i if i else 0.5) if tri else j / cols
            p = fun(x, y)
            n = surf_normal(fun, x, y, ref)
            if nfix:
                n = nfix(x, y, n)
            v = bm.verts.new(p + n * off)
            if extra:
                extra(v, x, y)
            row.append(v)
        grid.append(row)
    faces = rc.grid_faces(bm, grid, tri_rows=tri)
    rc.flip_to(faces, ref if side == "out" else -ref)
    return grid, faces


def sheets(high):
    """(key, fun(x, y), rows, cols, ref, tri) of every canvas sheet; high = the wrinkled surface at full resolution."""
    out = []
    for s in (-1, 1):
        out.append((("panel", s), lambda u, v, s=s: panel_point(s, u, v, high), 120 if high else 6, 150 if high else 12,
                    n_side(s), False))
        out.append((("flap", s), lambda a, b, s=s: flap_point(s, a, b, high), 90 if high else 8, 50 if high else 4,
                    flap_normal(s), False))
    out.append((("back", 0), lambda u, f: back_point(u, f, high), 110 if high else 6, 0, Vector((0, 1, 0)), True))
    return out


def canvas_coords(kind, s, x, y, p):
    """Canvas coordinates in metres (a along the strips' width, b down them) and the distance to a hemmed edge."""
    if kind == "panel":
        a, b = p.y, x * SLOPE
        edge = min((1 - x) * SLOPE, p.y + L, L - p.y, x * SLOPE)
    elif kind == "back":
        a, b = p.x, H - p.z
        row = 2 * W * x
        edge = min(y * row, (1 - y) * row, (1 - x) * SLOPE)
    else:
        a, b = x * SLOPE, y * 1.3
        edge = min(y * 1.3, x * SLOPE, (1 - x) * SLOPE)
    return a, b, max(edge, 0.0)


PATCHES = {("panel", -1): ((0.55, 1.25), (0.42, 0.30)), ("panel", 1): ((-0.75, 1.7), (0.30, 0.36)),
           ("back", 0): ((0.3, 0.9), (0.26, 0.24))}


# ---------------------------------------------------------------- canvas material
def canvas_material(inner):
    m, nt, bsdf = rc.new_mat("M_CanvasIn" if inner else "M_Canvas")
    mn, rv = rc.mnode, rc.ramp_value
    uvn = nt.nodes.new("ShaderNodeUVMap")
    uvn.uv_map = "Canvas"
    uvv = uvn.outputs["UV"]
    a, b, _ = rc.sep_xyz(nt, uvv)

    def attr(name, out="Fac"):
        n = nt.nodes.new("ShaderNodeAttribute")
        n.attribute_name = name
        return n.outputs[out]
    edge = attr("edge")
    rnd = rc.obj_random(nt)
    # strips 0.82 m wide sewn with felled seams, each from another dye lot
    q = mn(nt, "ADD", mn(nt, "DIVIDE", a, 0.82), mn(nt, "MULTIPLY", rnd, 3.0))
    fq = mn(nt, "FRACT", q)
    sid = mn(nt, "FLOOR", q)
    wn = nt.nodes.new("ShaderNodeTexWhiteNoise")
    wn.noise_dimensions = "1D"
    nt.links.new(mn(nt, "ADD", sid, mn(nt, "MULTIPLY", rnd, 17.0)), wn.inputs["W"])
    srand = wn.outputs["Value"]
    dseam = mn(nt, "MULTIPLY", mn(nt, "MINIMUM", fq, mn(nt, "SUBTRACT", 1.0, fq)), 0.82)
    seam = mn(nt, "SUBTRACT", 1.0, rv(nt, dseam, 0.007, 0.011))

    def line(dist, at, width=0.0013):
        return mn(nt, "SUBTRACT", 1.0, rv(nt, mn(nt, "ABSOLUTE", mn(nt, "SUBTRACT", dist, at)), width * 0.6, width * 1.4))

    def dashes(coord, period=0.011):
        return rv(nt, mn(nt, "FRACT", mn(nt, "DIVIDE", coord, period)), 0.4, 0.55)
    thread = mn(nt, "MULTIPLY", line(dseam, 0.005), dashes(b))
    band = mn(nt, "SUBTRACT", 1.0, rv(nt, edge, 0.045, 0.05))
    thread = mn(nt, "MAXIMUM", thread, mn(nt, "MULTIPLY", line(edge, 0.04), dashes(mn(nt, "ADD", a, b))))
    # a patch sewn on (per sheet: centre and size in canvas metres, zero = none)
    pc = rc.sep_xyz(nt, attr("patch_c", "Vector"))
    ps = rc.sep_xyz(nt, attr("patch_s", "Vector"))
    rag = mn(nt, "MULTIPLY", mn(nt, "SUBTRACT", rc.noise_tex(nt, uvv, 30.0, 3.0), 0.5), 0.012)
    dx = mn(nt, "SUBTRACT", mn(nt, "ABSOLUTE", mn(nt, "SUBTRACT", a, pc[0])), mn(nt, "MULTIPLY", ps[0], 0.5))
    dy = mn(nt, "SUBTRACT", mn(nt, "ABSOLUTE", mn(nt, "SUBTRACT", b, pc[1])), mn(nt, "MULTIPLY", ps[1], 0.5))
    din = mn(nt, "SUBTRACT", 0.0, mn(nt, "ADD", mn(nt, "MAXIMUM", dx, dy), rag))
    has = mn(nt, "GREATER_THAN", ps[0], 0.01)
    patch = mn(nt, "MULTIPLY", rv(nt, din, -0.002, 0.002), has)
    thread = mn(nt, "MAXIMUM", thread, mn(nt, "MULTIPLY", mn(nt, "MULTIPLY", line(din, 0.012), has),
                                          dashes(mn(nt, "ADD", a, b))))
    # colour
    blotch = rc.noise_tex(nt, uvv, 2.2, 4.0)
    fine = rc.noise_tex(nt, uvv, 140.0, 3.0, 0.6)
    slub = rc.noise_tex(nt, rc.mapping(nt, uvv, (1.0, 40.0, 1.0)), 3.0, 3.0)
    col = rc.ramp(nt, srand, [(0.0, (0.235, 0.030, 0.017)), (0.5, (0.275, 0.036, 0.019)), (1.0, (0.21, 0.036, 0.022))])
    col = rc.mix(nt, col, rc.ramp(nt, blotch, [(0.3, 0.82), (0.7, 1.12)]), 1.0, "MULTIPLY")
    col = rc.mix(nt, col, rc.ramp(nt, fine, [(0.3, 0.9), (0.7, 1.07)]), 1.0, "MULTIPLY")
    col = rc.mix(nt, col, rc.ramp(nt, slub, [(0.35, 0.9), (0.65, 1.08)]), 1.0, "MULTIPLY")
    col = rc.mix(nt, col, (0.8, 0.8, 0.8), mn(nt, "MAXIMUM", seam, mn(nt, "MULTIPLY", band, 0.8)), "MULTIPLY")
    pcol = rc.ramp(nt, rnd, [(0.0, (0.13, 0.038, 0.02)), (1.0, (0.10, 0.05, 0.028))])
    pcol = rc.mix(nt, pcol, rc.ramp(nt, fine, [(0.3, 0.85), (0.7, 1.1)]), 1.0, "MULTIPLY")
    col = rc.mix(nt, col, pcol, patch)
    col = rc.mix(nt, col, (0.30, 0.235, 0.15), mn(nt, "MULTIPLY", thread, 0.85))
    pos, nrm = rc.geometry(nt)
    streak = None
    if not inner:
        nz = rc.sep_xyz(nt, nrm)[2]
        bleach = mn(nt, "MULTIPLY", rv(nt, nz, 0.25, 0.85),
                    mn(nt, "ADD", 0.12, mn(nt, "MULTIPLY", rc.noise_tex(nt, uvv, 1.3, 3.0), 0.3)))
        bleach = mn(nt, "ADD", bleach, mn(nt, "MULTIPLY", mn(nt, "SUBTRACT", 1.0, rv(nt, b, 0.0, 0.6)), 0.12), clamp=True)
        col = rc.mix(nt, col, (0.27, 0.095, 0.065), bleach)
        s_n = rc.noise_tex(nt, rc.mapping(nt, uvv, (14.0, 0.6, 1.0)), 4.0, 3.0)
        streak = mn(nt, "MULTIPLY", rv(nt, s_n, 0.56, 0.68), mn(nt, "SUBTRACT", 1.0, mn(nt, "MULTIPLY", rv(nt, b, 0.3, 2.2), 0.6)))
        col = rc.mix(nt, col, mn(nt, "SUBTRACT", 1.0, mn(nt, "MULTIPLY", streak, 0.45)), 1.0, "MULTIPLY")
        col, mud = rc.ground_dirt(nt, col, 0.55, mud=(0.05, 0.036, 0.023), amount=0.9)
        vd = nt.nodes.new("ShaderNodeTexVoronoi")
        nt.links.new(pos, vd.inputs["Vector"])
        vd.inputs["Scale"].default_value = 26.0
        spots = mn(nt, "MULTIPLY", mn(nt, "SUBTRACT", 1.0, rv(nt, vd.outputs["Distance"], 0.06, 0.12)),
                   mn(nt, "SUBTRACT", 1.0, rv(nt, rc.world_z(nt), 0.2, 0.75)))
        spots = mn(nt, "MULTIPLY", spots, rv(nt, rc.noise_tex(nt, pos, 9.0), 0.45, 0.6))
        col = rc.mix(nt, col, (0.08, 0.058, 0.036), mn(nt, "MULTIPLY", spots, 0.7))
        tide = mn(nt, "MULTIPLY", rv(nt, mud, 0.2, 0.35), mn(nt, "SUBTRACT", 1.0, rv(nt, mud, 0.35, 0.5)))
        col = rc.mix(nt, col, (0.7, 0.7, 0.7), mn(nt, "MULTIPLY", tide, 0.6), "MULTIPLY")
        mild = mn(nt, "MULTIPLY", rv(nt, rc.noise_tex(nt, pos, 16.0, 4.0), 0.62, 0.7),
                  mn(nt, "SUBTRACT", 1.0, rv(nt, rc.world_z(nt), 0.15, 0.6)))
        col = rc.mix(nt, col, (0.035, 0.04, 0.025), mn(nt, "MULTIPLY", mild, 0.6))
    else:
        col = rc.mix(nt, col, (0.86, 0.86, 0.86), 1.0, "MULTIPLY")
        col, mud = rc.ground_dirt(nt, col, 0.15, mud=(0.07, 0.05, 0.032), amount=0.6)
    ridge = mn(nt, "MULTIPLY", mn(nt, "SUBTRACT", 1.0, rv(nt, b, 0.02, 0.25)), rv(nt, rc.noise_tex(nt, uvv, 6.0, 3.0), 0.35, 0.6))
    col = rc.mix(nt, col, (0.72, 0.68, 0.66), ridge, "MULTIPLY")
    cav = mn(nt, "SUBTRACT", 1.0, rc.ao(nt, 0.04))
    col = rc.mix(nt, col, (0.03, 0.012, 0.008), mn(nt, "MULTIPLY", cav, 0.5, clamp=True))
    nt.links.new(col, bsdf.inputs["Base Color"])
    r = mn(nt, "SUBTRACT", mn(nt, "ADD", 0.88, mn(nt, "MULTIPLY", fine, 0.08)), mn(nt, "MULTIPLY", mud, 0.1))
    nt.links.new(r, bsdf.inputs["Roughness"])
    bsdf.inputs["Metallic"].default_value = 0.0
    h = mn(nt, "ADD", mn(nt, "MULTIPLY", seam, 0.8), mn(nt, "MULTIPLY", thread, 0.5))
    h = mn(nt, "ADD", h, mn(nt, "MULTIPLY", band, 0.5))
    h = mn(nt, "ADD", h, mn(nt, "MULTIPLY", patch, 0.6))
    h = mn(nt, "ADD", h, mn(nt, "ADD", mn(nt, "MULTIPLY", fine, 0.15), mn(nt, "MULTIPLY", slub, 0.2)))
    rc.bump(nt, bsdf, h, 0.5, 0.0015)
    return m


def wool_material():
    m, nt, bsdf = rc.new_mat("M_Wool")
    mn, rv = rc.mnode, rc.ramp_value
    p = rc.obj_coords(nt)
    x, y, z = rc.sep_xyz(nt, p)
    ax = mn(nt, "ABSOLUTE", x)
    stripe = mn(nt, "MULTIPLY", rv(nt, ax, 0.355, 0.365), mn(nt, "SUBTRACT", 1.0, rv(nt, ax, 0.425, 0.435)))
    stripe = mn(nt, "MAXIMUM", stripe, mn(nt, "MULTIPLY", rv(nt, ax, 0.455, 0.46), mn(nt, "SUBTRACT", 1.0, rv(nt, ax, 0.475, 0.48))))
    fuzz = rc.noise_tex(nt, p, 220.0, 5.0, 0.7)
    col = rc.ramp(nt, rc.noise_tex(nt, p, 4.0), [(0.3, (0.06, 0.05, 0.038)), (0.7, (0.09, 0.075, 0.056))])
    col = rc.mix(nt, col, (0.20, 0.055, 0.025), stripe)
    col = rc.mix(nt, col, rc.ramp(nt, fuzz, [(0.3, 0.8), (0.7, 1.15)]), 1.0, "MULTIPLY")
    # the ends show the roll's spiral
    _, nrm = rc.geometry(nt)
    nx = rc.sep_xyz(nt, nrm)[0]
    cap = rv(nt, mn(nt, "ABSOLUTE", nx), 0.6, 0.8)
    yy, zz = mn(nt, "SUBTRACT", y, BEDROLL[0].y), mn(nt, "SUBTRACT", z, BEDROLL[0].z)
    rr = mn(nt, "SQRT", mn(nt, "ADD", mn(nt, "MULTIPLY", yy, yy), mn(nt, "MULTIPLY", zz, zz)))
    th = mn(nt, "DIVIDE", mn(nt, "ARCTAN2", zz, yy), 2 * math.pi)
    sp = mn(nt, "FRACT", mn(nt, "SUBTRACT", mn(nt, "DIVIDE", rr, 0.016), th))
    gap = mn(nt, "SUBTRACT", 1.0, rv(nt, mn(nt, "MINIMUM", sp, mn(nt, "SUBTRACT", 1.0, sp)), 0.05, 0.14))
    gap = mn(nt, "MULTIPLY", gap, cap)
    col = rc.mix(nt, col, (0.012, 0.01, 0.008), mn(nt, "MULTIPLY", gap, 0.85))
    col, _ = rc.ground_dirt(nt, col, 0.08, amount=0.5)
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.95
    rc.bump(nt, bsdf, mn(nt, "SUBTRACT", mn(nt, "MULTIPLY", fuzz, 0.4), gap), 0.6, 0.003)
    return m


def fur_material():
    """A pelt in its own local frame: x nose-tail, y across; dark along the spine, pale at the edges, strands."""
    m, nt, bsdf = rc.new_mat("M_Fur")
    mn, rv = rc.mnode, rc.ramp_value
    p = rc.obj_coords(nt)
    x, y, z = rc.sep_xyz(nt, p)
    spine = mn(nt, "SUBTRACT", 1.0, rv(nt, mn(nt, "ABSOLUTE", y), 0.03, 0.2))
    rim = rv(nt, mn(nt, "ADD", mn(nt, "MULTIPLY", mn(nt, "DIVIDE", x, 0.62), mn(nt, "DIVIDE", x, 0.62)),
                    mn(nt, "MULTIPLY", mn(nt, "DIVIDE", y, 0.42), mn(nt, "DIVIDE", y, 0.42))), 0.45, 0.95)
    vd = nt.nodes.new("ShaderNodeTexVoronoi")
    nt.links.new(p, vd.inputs["Vector"])
    vd.inputs["Scale"].default_value = 38.0
    clump = mn(nt, "SUBTRACT", 1.0, rv(nt, vd.outputs["Distance"], 0.0, 0.5))
    strands = rc.noise_tex(nt, rc.mapping(nt, p, (1.0, 4.0, 1.0)), 160.0, 5.0, 0.7)
    col = rc.ramp(nt, rc.noise_tex(nt, p, 3.0), [(0.3, (0.085, 0.062, 0.04)), (0.7, (0.11, 0.08, 0.05))])
    col = rc.mix(nt, col, (0.035, 0.025, 0.017), mn(nt, "MULTIPLY", spine, 0.8))
    col = rc.mix(nt, col, (0.17, 0.14, 0.10), mn(nt, "MULTIPLY", rim, 0.6))
    col = rc.mix(nt, col, rc.ramp(nt, clump, [(0.0, 0.6), (1.0, 1.15)]), 1.0, "MULTIPLY")
    col = rc.mix(nt, col, rc.ramp(nt, strands, [(0.3, 0.75), (0.7, 1.2)]), 1.0, "MULTIPLY")
    nt.links.new(col, bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.92
    rc.bump(nt, bsdf, mn(nt, "ADD", mn(nt, "MULTIPLY", clump, 0.6), mn(nt, "MULTIPLY", strands, 0.6)), 0.8, 0.004)
    return m


# ---------------------------------------------------------------- shared shapes (high and low)
def pelt_radius(th):
    a, b = 0.62, 0.42
    r = 1.0 / math.sqrt((math.cos(th) / a) ** 2 + (math.sin(th) / b) ** 2)
    for c, amp, w in ((0.75, 0.14, 0.13), (-0.75, 0.14, 0.13), (2.4, 0.13, 0.13), (-2.4, 0.13, 0.13), (0.0, 0.07, 0.22),
                      (math.pi, 0.12, 0.07), (-math.pi, 0.12, 0.07)):
        d = math.atan2(math.sin(th - c), math.cos(th - c))
        r += amp * math.exp(-(d / w) ** 2)
    return r + 0.015 * noise.noise(Vector((math.cos(th) * 3, math.sin(th) * 3, 0.3)))


def pelt(bm, matrix, rings, segs, high):
    """The pelt: a domed top (fur clumps in high) over polar rings, and a skirt down to the ground."""
    centre = bm.verts.new(matrix @ Vector((0, 0, 0.032)))
    grid = []
    for i in range(1, rings + 1):
        rho = i / rings
        row = []
        for k in range(segs):
            th = 2 * math.pi * k / segs
            r = pelt_radius(th) * rho
            hgt = 0.006 + 0.026 * math.sqrt(max(0.0, 1 - rho ** 2.5))
            if high:
                hgt += 0.008 * noise.noise(Vector((r * math.cos(th) * 14, r * math.sin(th) * 14, 1.7))) * (1 - rho ** 4)
            row.append(bm.verts.new(matrix @ Vector((r * math.cos(th), r * math.sin(th), hgt))))
        grid.append(row)
    faces = [bm.faces.new((centre, grid[0][k], grid[0][(k + 1) % segs])) for k in range(segs)]
    for a, b in zip(grid, grid[1:]):
        faces += [bm.faces.new((a[k], b[k], b[(k + 1) % segs], a[(k + 1) % segs])) for k in range(segs)]
    foot = [bm.verts.new(matrix @ Vector((pelt_radius(2 * math.pi * k / segs) * math.cos(2 * math.pi * k / segs),
                                          pelt_radius(2 * math.pi * k / segs) * math.sin(2 * math.pi * k / segs), 0.0)))
            for k in range(segs)]
    edge = grid[-1]
    faces += [bm.faces.new((edge[k], foot[k], foot[(k + 1) % segs], edge[(k + 1) % segs])) for k in range(segs)]
    rc.flip_to(faces, Vector((0, 0, 1)))
    return faces


def fur_matrix():
    c, a = FUR
    return Matrix.Translation(c) @ Matrix.Rotation(a, 4, "Z")


def guy_peg(y):
    """(peg base, peg top, rope notch) of a guy peg at y (leaning away from the tent)."""
    sy = 1 if y > 0 else -1
    base = Vector((0, y - sy * 0.03, -0.1))
    top = Vector((0, y + sy * 0.06, 0.2))
    return base, top, base.lerp(top, 0.8)


def side_peg(s, y):
    base = Vector((s * (PEG_X - 0.03), y, -0.08))
    top = Vector((s * (PEG_X + 0.04), y, 0.16))
    return base, top, base.lerp(top, 0.72)


def hem_anchor(s, y):
    v = (y + L) / (2 * L)
    return panel_point(s, 0.985, v)


# ---------------------------------------------------------------- high model
def build_high(coll, mats):
    highs = []
    # canvas sheets: each side its own object (material: outside / inside), canvas coordinates in metres
    for (kind, s), fun, rows, cols, ref, tri in sheets(high=True):
        for side in ("out", "in"):
            bm = bmesh.new()
            ca = bm.verts.layers.float_vector.new("canvas")
            ed = bm.verts.layers.float.new("edge")
            pcl = bm.verts.layers.float_vector.new("patch_c")
            psl = bm.verts.layers.float_vector.new("patch_s")
            (pc, ps) = PATCHES.get((kind, s), ((0, 0), (0, 0)))

            def extra(v, x, y, kind=kind, s=s, fun=fun):
                a, b, e = canvas_coords(kind, s, x, y, fun(x, y))
                v[ca] = (a, b, 0.0)
                v[ed] = e
                v[pcl] = (pc[0], pc[1], 0.0)
                v[psl] = (ps[0], ps[1], 0.0)
            build_sheet(bm, fun, rows, cols, ref, side, tri, extra, seam_fix(kind, s, True))
            uv = bm.loops.layers.uv.new("Canvas")
            for f in bm.faces:
                for lp in f.loops:
                    c = lp.vert[ca]
                    lp[uv].uv = (c[0], c[1])
            name = f"hi_{kind}{s:+d}_{side}"
            me = bpy.data.meshes.new(name)
            bm.to_mesh(me)
            bm.free()
            me.shade_smooth()
            me.materials.append(mats["canvas_in" if side == "in" else "canvas"])
            ob = bpy.data.objects.new(name, me)
            coll.objects.link(ob)
            highs.append(ob)

    def pole(name, a, b, r0, r1, mat, sides=20, seed=0.0):
        a, b = Vector(a), Vector(b)
        L_ = (b - a).length
        n = max(2, int(L_ / 0.02))
        prof = [(0.0, 0.0)]
        for i in range(n + 1):
            t = i / n
            z = L_ * t
            r = r0 + (r1 - r0) * t + 0.003 * noise.noise(Vector((z * 3, seed, 0.4)))
            prof.append((r * (0.85 if i in (0, n) else 1.0), z))
        prof.append((0.0, L_))
        bm = bmesh.new()
        rc.lathe(bm, Matrix(), prof, sides)
        for v in bm.verts:  # lumps and flats of a hand-hewn pole
            ang = math.atan2(v.co.y, v.co.x)
            k = 1 + 0.05 * noise.noise(Vector((math.cos(ang) * 2, math.sin(ang) * 2, v.co.z * 4 + seed)))
            v.co.x *= k
            v.co.y *= k
        acc = rc.Acc(bm)
        highs.append(acc.obj(name, coll, mat, matrix=rc.axis_matrix(a, b)))

    pole("hi_ridge", (0, -L - 0.13, HP), (0, L + 0.13, HP), 0.046, 0.043, mats["pole"], seed=1)
    for sy in (-1, 1):
        y = sy * UPRIGHT_Y
        pole(f"hi_upright{sy}", (0, y, -0.1), (0, y, HP - 0.03), 0.046, 0.04, mats["pole"], seed=2 + sy)
        pole(f"hi_pin{sy}", (0, y, HP - 0.06), (0, y, H + 0.2), 0.017, 0.014, mats["pole"], 10, seed=5 + sy)
    # pegs: split stakes with a notch for the rope and a head mushroomed by the mallet
    pegs = [guy_peg(sy * GUY_Y) for sy in (-1, 1)] + [side_peg(s, y) for s in (-1, 1) for y in PEG_Y]
    for k, (base, top, notch) in enumerate(pegs):
        Lp = (top - base).length
        zn = (notch - base).length
        r = 0.022
        prof = [(0.0, 0.0), (r * 0.35, 0.03), (r, 0.1), (r, zn - 0.014), (r * 0.62, zn - 0.004), (r * 0.62, zn + 0.006),
                (r, zn + 0.016), (r * 1.1, Lp - 0.012), (r * 0.9, Lp - 0.002), (0.0, Lp)]
        bm = bmesh.new()
        rc.lathe(bm, Matrix(), prof, 7, phase=rng.uniform(0, 1))
        acc = rc.Acc(bm)
        highs.append(acc.obj(f"hi_peg{k}", coll, mats["peg"], matrix=rc.axis_matrix(base, top)))
    # ropes
    ropes = bmesh.new()
    for sy in (-1, 1):
        y = sy * UPRIGHT_Y
        _, _, notch = guy_peg(sy * GUY_Y)
        rc.rope_high(ropes, rc.polyline((0, y, H + 0.165), notch, 16, sag=0.025), 0.0075)
        rc.rope_high(ropes, [Vector((0, y, H + 0.185)) + Vector((0.026 * math.cos(t), 0.026 * math.sin(t), -0.004 * t))
                             for t in (i * 0.25 for i in range(52))], 0.006)          # the turns round the pin
        helix = [Vector((0.055 * math.cos(t), y - sy * 0.035 + sy * 0.07 * t / (8 * math.pi), HP + 0.055 * math.sin(t)))
                 for t in (i * 0.2 for i in range(int(8 * math.pi / 0.2) + 1))]
        rc.rope_high(ropes, helix, 0.006)                                              # lashing on the ridge pole
    for s in (-1, 1):
        for y in PEG_Y:
            _, _, notch = side_peg(s, y)
            a = hem_anchor(s, y)
            rc.rope_high(ropes, rc.polyline(a, notch, 8, sag=0.01), 0.006)
            rc.rope_high(ropes, [notch + Vector((0.026 * math.cos(t), 0.026 * math.sin(t), 0.0))
                                 for t in (i * 0.3 for i in range(22))], 0.0055)       # hitched round the peg
        # the tie round each gathered flap, two turns, and its hanging end
        c = flap_point(s, 0.5, 0.93)
        ax = (flap_point(s, 0.5, 1.0) - flap_point(s, 0.5, 0.8)).normalized()
        m = Matrix.Translation(c) @ Vector((0, 0, 1)).rotation_difference(ax).to_matrix().to_4x4()
        for dz in (-0.012, 0.012):
            pts = [m @ Vector((0.07 * math.cos(t), 0.075 * math.sin(t), dz + 0.004 * math.sin(t * 2)))
                   for t in (i * 2 * math.pi / 48 for i in range(49))]
            rc.rope_high(ropes, pts, 0.0065)
        start = m @ Vector((0.07, 0, 0))
        rc.rope_high(ropes, rc.polyline(start, start + Vector((s * 0.03, -0.07, -0.33)), 10, wobble=0.02, seed=s), 0.0065)
    highs.append(rc.Acc(ropes).obj("hi_ropes", coll, mats["rope"]))
    # bedroll: the roll, two leather straps with iron buckles
    a, b, r = BEDROLL
    bm = bmesh.new()
    prof = [(0.0, 0.0)] + [(r * (0.93 if i in (0, 40) else 1.0) * (1 + 0.025 * math.sin(i * 0.9)), (b - a).length * i / 40)
                            for i in range(41)] + [(0.0, (b - a).length)]
    rc.lathe(bm, Matrix(), prof, 32)
    acc = rc.Acc(bm)
    roll = acc.obj("hi_bedroll", coll, mats["wool"], matrix=rc.axis_matrix(a, b))
    roll.data.transform(roll.matrix_world)  # wool works in world coords (stripes by x, spiral round the axis)
    roll.matrix_world = Matrix()
    highs.append(roll)
    straps, buckles = bmesh.new(), bmesh.new()
    for x in (-0.3, 0.3):
        m = rc.axis_matrix(Vector((x - 0.016, a.y, a.z)), Vector((x + 0.016, a.y, a.z)))
        rc.lathe(straps, m, [(r * 1.0, 0.0), (r * 1.045, 0.002), (r * 1.045, 0.030), (r * 1.0, 0.032)], 32)
        bx = bmesh.ops.create_cube(buckles, size=1.0)["verts"]
        for v in bx:
            v.co = Vector((x + v.co.x * 0.04, a.y - 0.03 + v.co.y * 0.008, a.z + r * 0.75 + v.co.z * 0.03))
        bmesh.ops.rotate(buckles, verts=bx, cent=Vector((x, a.y - 0.03, a.z + r * 0.75)),
                         matrix=Matrix.Rotation(math.radians(-50), 3, "X"))
    acc = rc.Acc(straps)
    highs.append(acc.obj("hi_straps", coll, mats["leather"]))
    acc = rc.Acc(buckles)
    highs.append(acc.obj("hi_buckles", coll, mats["iron"]))
    # the pelt (local frame: the fur material reads object coordinates)
    bm = bmesh.new()
    pelt(bm, Matrix(), 40, 160, True)
    acc = rc.Acc(bm)
    highs.append(acc.obj("hi_fur", coll, mats["fur"], matrix=fur_matrix()))
    return highs


# ---------------------------------------------------------------- low model
def build_low(coll, mat):
    """One mesh; face attribute piece (canvas sheets 1.., poles, small things, bedding); returns (object, grids)."""
    bm = bmesh.new()
    piece = bm.faces.layers.int.new("piece")
    grids = {}

    def tag(faces, pid):
        for f in faces:
            f[piece] = pid
    for (kind, s), fun, rows, cols, ref, tri in sheets(high=False):
        for side in ("out", "in"):
            grid, faces = build_sheet(bm, fun, rows, cols, ref, side, tri, nfix=seam_fix(kind, s, False))
            pid = CANVAS[(kind, s, side)]
            tag(faces, pid)
            grids[pid] = (grid, tri, ref if side == "out" else -ref)
    # poles (6 sides), pins
    m = rc.axis_matrix((0, -L - 0.13, HP), (0, L + 0.13, HP))
    tag(rc.lathe(bm, m, [(0.0, 0.0), (0.045, 0.0), (0.044, 2 * L + 0.26), (0.0, 2 * L + 0.26)], 6), P_POLE)
    for sy in (-1, 1):
        y = sy * UPRIGHT_Y
        m = rc.axis_matrix((0, y, -0.1), (0, y, HP - 0.03))
        tag(rc.lathe(bm, m, [(0.046, 0.0), (0.041, HP + 0.07), (0.0, HP + 0.07)], 6), P_POLE)
        m = rc.axis_matrix((0, y, HP + 0.02), (0, y, H + 0.2))
        tag(rc.lathe(bm, m, [(0.017, 0.0), (0.015, H + 0.18 - HP), (0.0, H + 0.2 - HP)], 5), P_SMALL)
        m = rc.axis_matrix((0, y - sy * 0.04, HP), (0, y + sy * 0.04, HP))
        tag(rc.lathe(bm, m, [(0.052, 0.0), (0.058, 0.04), (0.052, 0.08)], 6), P_SMALL)        # lashing
        tag(rc.lathe(bm, Matrix.Translation((0, y, H + 0.175)), [(0.022, -0.012), (0.03, 0.0), (0.022, 0.012)], 5), P_SMALL)
        _, _, notch = guy_peg(sy * GUY_Y)
        tag(rc.tube(bm, rc.polyline((0, y, H + 0.165), notch, 3, sag=0.025), 0.009, 4), P_SMALL)
    pegs = [guy_peg(sy * GUY_Y) for sy in (-1, 1)] + [side_peg(s, y) for s in (-1, 1) for y in PEG_Y]
    for base, top, notch in pegs:
        Lp = (top - base).length
        z0 = 0.08 if base.z < -0.09 else 0.06
        tag(rc.lathe(bm, rc.axis_matrix(base, top), [(0.023, z0), (0.023, Lp - 0.012), (0.0, Lp)], 5), P_SMALL)
    for s in (-1, 1):
        for y in PEG_Y:
            _, _, notch = side_peg(s, y)
            tag(rc.tube(bm, [hem_anchor(s, y), notch], 0.0075, 4), P_SMALL)
        c = flap_point(s, 0.5, 0.93)
        ax = (flap_point(s, 0.5, 1.0) - flap_point(s, 0.5, 0.8)).normalized()
        m = Matrix.Translation(c) @ Vector((0, 0, 1)).rotation_difference(ax).to_matrix().to_4x4()
        tag(rc.torus(bm, m @ Matrix.Scale(1.0, 4), 0.072, 0.016, 8, 4), P_SMALL)
        start = m @ Vector((0.07, 0, 0))
        tag(rc.tube(bm, rc.polyline(start, start + Vector((s * 0.03, -0.07, -0.33)), 2), 0.008, 4), P_SMALL)
    # bedding
    a, b, r = BEDROLL
    tag(rc.lathe(bm, rc.axis_matrix(a, b), [(0.0, 0.0), (r * 0.95, 0.0), (r * 1.04, 0.3), (r * 1.04, 0.8),
                                             (r * 0.95, 1.1), (0.0, 1.1)], 10), P_BED)
    tag(pelt(bm, fur_matrix(), 2, 16, False), P_BED)
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 4])
    bm.verts.index_update()
    idx = {pid: ([[v.index for v in row] for row in g], tri, ref) for pid, (g, tri, ref) in grids.items()}
    me = bpy.data.meshes.new(f"{NAME}_Body")
    bm.to_mesh(me)
    bm.free()
    me.shade_smooth()
    me.set_sharp_from_angle(angle=math.radians(40))
    me.materials.append(mat)
    ob = bpy.data.objects.new(f"{NAME}_Body", me)
    coll.objects.link(ob)
    return ob, idx


def build_far(low, idx, coll):
    """Every second row and column of the low canvas grids (their vertices and UVs) and the low poles."""
    me = low.data
    uv = me.uv_layers.active.data
    vuv = {}
    for poly in me.polygons:
        for li in poly.loop_indices:
            vuv.setdefault(me.loops[li].vertex_index, tuple(uv[li].uv))
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new("UVMap")
    for pid, (grid, tri, ref) in idx.items():
        if tri:
            sub = [[grid[i][j] for j in range(0, i + 1, 2)] for i in range(0, len(grid), 2)]
        else:
            sub = [[row[j] for j in range(0, len(row), 2)] for row in grid[::2]]
        verts = [[bm.verts.new(me.vertices[i].co) for i in row] for row in sub]
        faces = rc.grid_faces(bm, verts, tri_rows=tri)
        rc.flip_to(faces, ref)
        lookup = {verts[a][b]: sub[a][b] for a in range(len(sub)) for b in range(len(sub[a]))}
        for f in faces:
            for lp in f.loops:
                lp[uvl].uv = vuv[lookup[lp.vert]]
    pattr = me.attributes["piece"].data
    for poly in me.polygons:
        if pattr[poly.index].value != P_POLE:
            continue
        vs = [bm.verts.new(me.vertices[i].co) for i in poly.vertices]
        f = bm.faces.new(vs)
        for lp, li in zip(f.loops, poly.loop_indices):
            lp[uvl].uv = uv[li].uv
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)
    far = bpy.data.meshes.new(f"{NAME}_Far")
    bm.to_mesh(far)
    bm.free()
    far.shade_smooth()
    far.set_sharp_from_angle(angle=math.radians(40))
    far.materials.append(low.data.materials[0])
    ob = bpy.data.objects.new(f"{NAME}_Far", far)
    coll.objects.link(ob)
    return ob


def main():
    rc.wipe()
    high_c, game_c = rc.collection("High"), rc.collection("Game")
    mats = {"canvas": canvas_material(False), "canvas_in": canvas_material(True), "pole": rc.pole_material(),
            "peg": rc.pole_material("M_Peg", dark=False), "rope": rc.rope_material(), "wool": wool_material(),
            "leather": rc.flat_material("M_Leather", (0.045, 0.024, 0.012), 0.6, 0.0, 90.0),
            "iron": rc.flat_material("M_Iron", (0.05, 0.048, 0.046), 0.55, 1.0), "fur": fur_material()}
    highs = build_high(high_c, mats)
    low_mat = bpy.data.materials.new("S_Cloth")
    low, idx = build_low(game_c, low_mat)
    weights = {pid: (0.55 if key[2] == "in" else 1.0) for key, pid in CANVAS.items()}
    weights.update({P_POLE: 1.0, P_SMALL: 1.0, P_BED: 0.9})
    rc.unwrap(low, set(CANVAS.values()), weights)
    # ground for the baked AO (contact shade under the hem, the pegs, the bedding); not part of the model
    gme = bpy.data.meshes.new("_ground")
    gbm = bmesh.new()
    bmesh.ops.create_grid(gbm, x_segments=1, y_segments=1, size=6.0)
    gbm.to_mesh(gme)
    gbm.free()
    ground = bpy.data.objects.new("_ground", gme)
    gme.materials.append(rc.flat_material("M_Ground", (0.05, 0.06, 0.03), 0.9))
    bpy.context.scene.collection.objects.link(ground)
    bpy.context.view_layer.update()
    if "--no-bake" in argv:  # geometry check only
        far = build_far(low, idx, game_c)
        print("STATS near", rc.tris_of(low.data), "far", rc.tris_of(far.data), "high tris", sum(rc.tris_of(h.data) for h in highs))
        bpy.ops.wm.save_as_mainfile(filepath=argv[argv.index("--no-bake") + 1])
        return
    import bake_maps
    res = bake_maps.run(low=low.name, high=[h.name for h in highs], maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.022, out=rc.TEX, name=NAME, pack_orm=True)
    print("BAKE", res["ok"], res.get("device"))
    bpy.data.objects.remove(ground, do_unlink=True)
    rc.preview(low_mat, NAME)
    far = build_far(low, idx, game_c)
    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.5
    game_c.objects.link(root)
    for ob in (low, far):
        ob.parent = root
    far.hide_render = True
    for h in highs:
        h.hide_set(True)
        h.hide_render = True
    if "piece" in low.data.attributes:
        low.data.attributes.remove(low.data.attributes["piece"])
    print("STATS near", rc.tris_of(low.data), "far", rc.tris_of(far.data), "high objects", len(highs),
          "high tris", sum(rc.tris_of(h.data) for h in highs))
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(rc.HERE, f"{NAME}.blend"))
    if "--no-export" not in argv:
        rc.export(NAME)


main()
