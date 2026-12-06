"""2D concept sketches of the wolf (Battle of Ages) before its Blender model: three variants on the game's own joints.

  python Art/Blender/Creatures/wolf_concept.py   ->  Art/references/Wolf_concept.svg (+ .png when Edge is found)

Side views are to scale (1 m = 520 px, the game's VisualModel: z forward, y up) with the joints WolfModelBuilder uses
(shoulder 0.52 m, hip 0.56 m, head 0.80 m) marked, so whichever variant is picked becomes the blueprint of the model.
Drawn as pencil lines (a wobble filter) over blurred colour washes clipped to the body.

Second round: the user wants an aggressive wolf, not a peaceful one, after two references - a real Eurasian grey wolf
staring straight at the camera, and a dark, shaggy, snarling giant of a wolf (a bound Fenrir-like beast).
"""
import math
import os
import random
import subprocess

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
OUT = os.path.join(PROJECT, "Art", "references", "Wolf_concept.svg")
S = 520.0  # px per metre
OZ = 0.95  # z of the left edge of a side view (the stiff tail sticks out behind)

# joints of WolfModelBuilder (z, y) in VisualModel space
JOINTS = {"плече": (0.30, 0.52), "кульша": (-0.40, 0.56), "зап'ясток": (0.30, 0.20), "скакальний": (-0.50, 0.20),
          "шия": (0.40, 0.66), "голова": (0.67, 0.80), "хвіст": (-0.56, 0.68)}

INK = "#2a2622"
TOOTH, GUM, MOUTH = "#ece6d6", "#8a3a36", "#2a0f0f"


# ---------------------------------------------------------------- the silhouette (near side, facing right)

def spikes(pts, spans, seed=1):
    """Tufts out of an outline: spans of (first, last index, size, lean back, tufts per segment).

    Each segment gets tips pushed out along its normal (dy, -dz) and leaned along the travel direction, with base
    points between them, so the smooth path turns into a row of locks (hackles, ruff, ragged thighs)."""
    rnd = random.Random(seed)
    out = []
    for i, p in enumerate(pts):
        out.append(p)
        for a, b, amp, back, per in spans:
            if a <= i < b and i + 1 < len(pts):
                q = pts[i + 1]
                dz, dy = q[0] - p[0], q[1] - p[1]
                n = math.hypot(dz, dy) or 1
                nz, ny, tz, ty = dy / n, -dz / n, dz / n, dy / n
                for j in range(per):
                    m = amp * rnd.uniform(0.45, 1.3)
                    t = (j + rnd.uniform(0.3, 0.6)) / per
                    out.append((p[0] + dz * t + (nz + tz * back) * m, p[1] + dy * t + (ny + ty * back) * m))
                    t = (j + 0.95) / per
                    if j < per - 1:
                        out.append((p[0] + dz * t, p[1] + dy * t))
    return out


def outline(v):
    """Body outline as (z, y) points from the nose, over the back, round the legs and up the throat."""
    ruff, deep, lean, tuft, hack, paw = v["ruff"], v["deep"], v["lean"], v["tuft"], v["hack"], v["paw"]
    jaw = 0.014 if v["snarl"] else 0.0  # the lower jaw drops a little for the snarl
    top = [(0.925, 0.79), (0.905, 0.812), (0.83, 0.835), (0.77, 0.858), (0.735, 0.888), (0.69, 0.906), (0.635, 0.912),
           (0.59, 0.897), (0.53, 0.87 + ruff * 0.6), (0.43, 0.845 + ruff), (0.32, 0.815 + ruff * 0.7),
           (0.22, 0.80 + ruff * 0.3), (0.10, 0.785), (-0.05, 0.772), (-0.22, 0.765), (-0.38, 0.762), (-0.50, 0.75),
           (-0.56, 0.725)]
    rump = [(-0.605, 0.67), (-0.625 - lean * 0.2, 0.60), (-0.615, 0.50), (-0.585, 0.40), (-0.555, 0.30), (-0.54, 0.225),
            (-0.53, 0.13), (-0.528, 0.03), (-0.52 - paw * 0.008, 0.006), (-0.47, 0.0), (-0.42 + paw * 0.012, 0.006),
            (-0.418 + paw * 0.01, 0.03), (-0.452, 0.07), (-0.472, 0.15), (-0.478, 0.22), (-0.455, 0.30), (-0.40, 0.38),
            (-0.355, 0.435), (-0.32, 0.47 + lean)]
    belly = [(-0.25, 0.50 + lean), (-0.12, 0.47 + lean * 0.6 - deep * 0.5), (0.02, 0.43 - deep), (0.14, 0.385 - deep),
             (0.22, 0.375 - deep * 0.8)]
    front = [(0.235, 0.37), (0.255 - paw * 0.008, 0.30), (0.27 - paw * 0.01, 0.225), (0.276 - paw * 0.01, 0.18),
             (0.281 - paw * 0.01, 0.09), (0.285 - paw * 0.012, 0.03), (0.295 - paw * 0.012, 0.005), (0.35, 0.0),
             (0.378 + paw * 0.018, 0.008), (0.374 + paw * 0.016, 0.038), (0.34 + paw * 0.008, 0.065),
             (0.33 + paw * 0.008, 0.16), (0.335 + paw * 0.008, 0.225), (0.352, 0.32), (0.364, 0.42), (0.38, 0.48)]
    chest = [(0.41, 0.51 - deep * 0.5), (0.46, 0.56 - ruff * 0.3), (0.52 + ruff * 0.3, 0.615), (0.585 + ruff * 0.3, 0.67),
             (0.635, 0.705), (0.69, 0.725 - jaw * 0.3), (0.76, 0.74 - jaw), (0.83, 0.748 - jaw * 1.2),
             (0.88, 0.755 - jaw * 1.3), (0.905, 0.765 - jaw * 1.1), (0.92, 0.775 - jaw * 0.5)]
    pts = top + rump + belly + front + chest
    a, b, c = len(top), len(top) + len(rump), len(top) + len(rump) + len(belly) + len(front)
    spans = []
    if hack:  # raised hackles from the nape over the withers to the middle of the back
        spans.append((7, 14, hack, 1.6, 3))
    if tuft:  # shaggy coat: the backs of the thighs, the belly fringe, the throat and chest ruff
        spans += [(a + 1, a + 4, tuft * 0.8, 0.4, 2), (b, b + 4, tuft * 0.9, 0.5, 2), (c + 1, c + 5, tuft, 0.6, 3)]
    return spikes(pts, spans, seed=len(v["name"]))


def tail(v):
    w = v["tail"]
    if not v["stiff"]:  # hangs straight down along the hocks, widest in the middle
        pts = [(-0.56, 0.725), (-0.645 - 0.012 * w, 0.62), (-0.675 - 0.025 * w, 0.48), (-0.682 - 0.028 * w, 0.36),
               (-0.665, 0.25), (-0.638, 0.262), (-0.622 + 0.012 * w, 0.36), (-0.616 + 0.01 * w, 0.48), (-0.612, 0.60),
               (-0.605, 0.67)]
        return spikes(pts, [(1, 4, v["tuft"] * 0.8, 0.5, 2)] if v["tuft"] else [], seed=7), (-0.655, 0.27)
    # threat display: held stiff, straight out and a little down, bristling
    pts = [(-0.56, 0.725), (-0.66, 0.705 + 0.012 * w), (-0.76, 0.672 + 0.014 * w), (-0.85, 0.628 + 0.008 * w),
           (-0.905, 0.585), (-0.86, 0.565 - 0.006 * w), (-0.76, 0.598 - 0.016 * w), (-0.66, 0.632 - 0.012 * w),
           (-0.605, 0.66)]
    return spikes(pts, [(0, 4, 0.008 + v["hack"] * 0.3, 1.4, 3), (4, 7, 0.01 + v["tuft"] * 0.6, 0.8, 2)], seed=9), \
        (-0.87, 0.59)


def far_leg(front, paw):
    if front:
        return [(0.215, 0.40), (0.23 - paw * 0.008, 0.22), (0.24 - paw * 0.01, 0.02), (0.25 - paw * 0.01, 0.0),
                (0.315 + paw * 0.016, 0.004), (0.30 + paw * 0.008, 0.05), (0.285, 0.2), (0.30, 0.40)]
    return [(-0.58, 0.44), (-0.505, 0.22), (-0.49 - paw * 0.006, 0.03), (-0.48 - paw * 0.006, 0.0),
            (-0.42 + paw * 0.012, 0.006), (-0.44, 0.06), (-0.455, 0.2), (-0.39, 0.40)]


def ear(v):
    e, p = v["ear"], v["pin"]  # pin 1: flattened back against the neck
    return [(0.655, 0.89), (0.618 - 0.01 * e - 0.06 * p, 0.998 + 0.03 * e - 0.05 * p), (0.594, 0.895)]


# ---------------------------------------------------------------- svg helpers

def to_px(p, ox, oy):
    return ox + (p[0] + OZ) * S, oy + (1.05 - p[1]) * S


def smooth_path(pts, ox, oy, closed=True):
    """Catmull-Rom through the points as cubic Beziers."""
    P = [to_px(p, ox, oy) for p in pts]
    return catmull(P, closed)


def catmull(P, closed=True):
    n = len(P)
    d = f"M{P[0][0]:.1f},{P[0][1]:.1f}"
    for i in range(n if closed else n - 1):
        p0, p1, p2, p3 = P[(i - 1) % n], P[i], P[(i + 1) % n], P[(i + 2) % n]
        if not closed:
            p0 = P[max(i - 1, 0)]
            p3 = P[min(i + 2, n - 1)]
        c1 = (p1[0] + (p2[0] - p0[0]) / 6, p1[1] + (p2[1] - p0[1]) / 6)
        c2 = (p2[0] - (p3[0] - p1[0]) / 6, p2[1] - (p3[1] - p1[1]) / 6)
        d += f" C{c1[0]:.1f},{c1[1]:.1f} {c2[0]:.1f},{c2[1]:.1f} {p2[0]:.1f},{p2[1]:.1f}"
    return d + (" Z" if closed else "")


def poly(pts, ox, oy):
    P = [to_px(p, ox, oy) for p in pts]
    return "M" + " L".join(f"{x:.1f},{y:.1f}" for x, y in P) + " Z"


# ---------------------------------------------------------------- variants

GREY = dict(coat="#8a847a", saddle="#4a4640", pale="#e2dccf", tawny="#a08a6c", dark="#1c1a17", eye="#d8a034",
            fur="#2a2622")
VARIANTS = [
    dict(key="A", name="A · Сірий (як на 1-му фото)", **GREY, ruff=0.03, deep=0.005, lean=0.0, tuft=0.007, hack=0.0,
         tail=1.0, ear=0.6, pin=0.0, snarl=False, stiff=False, paw=0.3, claws=False, ropes=False, scars=[],
         notes=["Справжній євразійський вовк: сивувата «перцева» шерсть,",
                "біла маска на щоках і над очима, темна риска на лобі.",
                "Агресія — у погляді: голова трохи нижче, очі в упор,",
                "вуха вперед, легка щетина на загривку. Рот закритий."]),
    dict(key="B", name="B · Сірий, вищир", **dict(GREY, saddle="#3a3631", eye="#e2aa2e"), ruff=0.035, deep=0.012,
         lean=0.0, tuft=0.009, hack=0.02, tail=1.1, ear=0.6, pin=1.0, snarl=True, stiff=True, paw=0.5, claws=True,
         ropes=False, scars=[[(0.735, 0.905), (0.762, 0.86), (0.79, 0.80)], [(0.27, 0.66), (0.33, 0.60)]],
         notes=["Той самий сірий вовк у загрозі: вищир з іклами,",
                "зморшки на переніссі, вуха притиснуті назад,",
                "дибки на загривку й спині, хвіст напружено назад.",
                "Шрами через око й на плечі. Ворог, а не дичина."]),
    dict(key="C", name="C · Темний звір (як на 2-му)", coat="#3d3936", saddle="#1d1b19", pale="#7d766d",
         tawny="#57493b", dark="#0e0d0c", eye="#ecb92a", fur="#a39b90", ruff=0.065, deep=0.03, lean=-0.01, tuft=0.017,
         hack=0.03, tail=1.4, ear=0.3, pin=0.6, snarl=True, stiff=True, paw=1.0, claws=True, ropes=True, scars=[],
         notes=["Майже чорний, кудлатий, з важкою гривою на плечах.",
                "Масивні груди, великі лапи з кігтями, довгі ікла.",
                "Жовті очі світяться на темній морді.",
                "Обривки мотузок на лапах — за бажанням (як Фенрір)."]),
]


def variant_svg(v, ox, oy, idx):
    k = v["key"]
    body = outline(v)
    tl, tip = tail(v)
    out = []
    lx = lambda z: ox + (z + OZ) * S
    ly = lambda y: oy + (1.05 - y) * S
    # construction circles under everything, as in a draughtsman's sketch: chest, hips, skull, muzzle
    for (z, y, r) in ((0.20, 0.585, 0.21), (-0.43, 0.60, 0.16), (0.64, 0.84, 0.075), (0.84, 0.79, 0.045)):
        out.append(f'<circle cx="{lx(z):.1f}" cy="{ly(y):.1f}" r="{r * S:.1f}" fill="none" '
                   f'stroke="#9a9284" stroke-width="1" opacity="0.5" filter="url(#pencil)"/>')
    out.append(f'<clipPath id="body{k}"><path d="{smooth_path(body, ox, oy)}"/><path d="{smooth_path(tl, ox, oy)}"/>'
               f'<path d="{smooth_path(ear(v), ox, oy)}"/></clipPath>')
    # far legs behind, darker
    for front in (True, False):
        out.append(f'<path d="{smooth_path(far_leg(front, v["paw"]), ox, oy)}" fill="{v["saddle"]}" opacity="0.8" '
                   f'filter="url(#pencil)" stroke="#3a3630" stroke-width="1.6"/>')
    # colour washes clipped to the body
    g = [f'<g clip-path="url(#body{k})">',
         f'<rect x="{ox}" y="{oy}" width="{2.1 * S}" height="{1.1 * S}" fill="{v["coat"]}"/>',
         f'<rect x="{ox}" y="{ly(0.42)}" width="{2.1 * S}" height="{0.5 * S}" fill="{v["tawny"]}" opacity="0.6" filter="url(#wash)"/>']
    sad = [(0.56, 0.91), (0.40, 0.88), (0.20, 0.83), (-0.05, 0.80), (-0.30, 0.79), (-0.55, 0.77), (-0.75, 0.68)]
    g.append(f'<path d="{smooth_path(sad, ox, oy, closed=False)}" fill="none" stroke="{v["saddle"]}" stroke-width="{0.12 * S}" '
             f'stroke-linecap="round" opacity="0.85" filter="url(#wash)"/>')
    pale = [(0.86, 0.75), (0.70, 0.73), (0.55, 0.63), (0.42, 0.51), (0.20, 0.40), (-0.05, 0.44), (-0.25, 0.48)]
    g.append(f'<path d="{smooth_path(pale, ox, oy, closed=False)}" fill="none" stroke="{v["pale"]}" stroke-width="{0.09 * S}" '
             f'stroke-linecap="round" opacity="0.85" filter="url(#wash)"/>')
    # cheek and brow spot pale, muzzle top darker, tail tip dark
    g.append(f'<ellipse cx="{lx(0.70)}" cy="{ly(0.79)}" rx="{0.06 * S}" ry="{0.032 * S}" fill="{v["pale"]}" opacity="0.85" filter="url(#wash)"/>')
    g.append(f'<ellipse cx="{lx(0.75)}" cy="{ly(0.868)}" rx="{0.018 * S}" ry="{0.009 * S}" fill="{v["pale"]}" opacity="0.9" filter="url(#soft)"/>')
    g.append(f'<ellipse cx="{lx(0.84)}" cy="{ly(0.83)}" rx="{0.08 * S}" ry="{0.02 * S}" fill="{v["saddle"]}" opacity="0.6" filter="url(#wash)"/>')
    g.append(f'<ellipse cx="{lx(tip[0])}" cy="{ly(tip[1])}" rx="{0.045 * S}" ry="{0.04 * S}" fill="{v["dark"]}" opacity="0.9" filter="url(#wash)"/>')
    # grizzled fur: dark and light strokes lying back and down, bristling up along the hackles
    rnd = random.Random(idx)
    for _ in range(520):
        z, y = rnd.uniform(-0.92, 0.9), rnd.uniform(0.02, 1.0)
        x0, y0 = lx(z), ly(y)
        ln = rnd.uniform(5, 13) * (1.0 + v["tuft"] * 40)
        if y > 0.72 and -0.1 < z < 0.6 and v["hack"] > 0.02:
            ang = math.radians(rnd.uniform(120, 150))
        else:
            ang = math.radians(rnd.uniform(195, 235) if y > 0.45 else rnd.uniform(250, 290))
        col = v["fur"] if rnd.random() < 0.6 else v["pale"]
        g.append(f'<line x1="{x0:.1f}" y1="{y0:.1f}" x2="{x0 + ln * math.cos(ang):.1f}" y2="{y0 - ln * math.sin(ang):.1f}" '
                 f'stroke="{col}" stroke-width="1" opacity="{0.3 if col == v["fur"] else 0.35}"/>')
    g.append("</g>")
    out += g
    # pencil outlines (twice, a little offset, as a sketch)
    for w, op in ((2.4, 0.85), (1.1, 0.5)):
        for shape in (tl, body, ear(v)):
            out.append(f'<path d="{smooth_path(shape, ox, oy)}" fill="none" stroke="{INK}" stroke-width="{w}" '
                       f'opacity="{op}" filter="url(#pencil)"/>')
    # inner ear (hidden when pinned flat)
    e, p = v["ear"], v["pin"]
    if p < 0.8:
        out.append(f'<path d="{smooth_path([(0.652, 0.895), (0.627 - 0.05 * p, 0.975 + 0.025 * e - 0.04 * p), (0.615, 0.90)], ox, oy)}" '
                   f'fill="{v["pale"]}" opacity="0.8" stroke="{INK}" stroke-width="1" filter="url(#pencil)"/>')
    # eye: narrowed under a heavy brow when snarling, an almond stare otherwise; dark rim and tear line
    ex, ey = lx(0.765), ly(0.835)
    h = 4 if v["snarl"] else 7
    out.append(f'<g transform="rotate(14 {ex} {ey})"><path d="M{ex - 11},{ey + 1} Q{ex},{ey - h} {ex + 11},{ey} Q{ex},{ey + 5} {ex - 11},{ey + 1} Z" '
               f'fill="{v["eye"]}" stroke="#0c0b0a" stroke-width="2.6"/><circle cx="{ex + 1}" cy="{ey}" r="2.6" fill="#0c0b0a"/>'
               f'<circle cx="{ex + 3}" cy="{ey - 1.5}" r="1.1" fill="#fff"/></g>')
    out.append(f'<path d="M{ex + 10},{ey + 3} q6,6 7,14" fill="none" stroke="{v["dark"]}" stroke-width="2" opacity="0.6"/>')
    if v["snarl"]:  # the brow comes down over the eye
        out.append(f'<path d="{poly([(0.735, 0.858), (0.79, 0.846), (0.80, 0.838), (0.75, 0.848)], ox, oy)}" fill="{v["dark"]}" opacity="0.85"/>')
    # nose
    out.append(f'<ellipse cx="{lx(0.915)}" cy="{ly(0.797)}" rx="10" ry="8" fill="#141210"/>')
    if v["snarl"]:
        # open snarl: mouth, lifted upper lip with gum, fangs, then the lip lines; wrinkles on the bridge
        out.append(f'<path d="{poly([(0.915, 0.777), (0.86, 0.769), (0.80, 0.762), (0.785, 0.756), (0.83, 0.744), (0.88, 0.744), (0.912, 0.752)], ox, oy)}" fill="{MOUTH}"/>')
        out.append(f'<path d="{poly([(0.918, 0.786), (0.86, 0.778), (0.80, 0.770), (0.80, 0.764), (0.86, 0.770), (0.914, 0.776)], ox, oy)}" fill="{GUM}"/>')
        teeth = [[(0.878, 0.771), (0.894, 0.771), (0.885, 0.744)],  # upper fang
                 [(0.897, 0.775), (0.904, 0.775), (0.9, 0.765)], [(0.905, 0.776), (0.912, 0.776), (0.909, 0.766)],
                 [(0.84, 0.768), (0.855, 0.769), (0.848, 0.759)], [(0.815, 0.765), (0.83, 0.766), (0.822, 0.757)],
                 [(0.892, 0.745), (0.904, 0.746), (0.896, 0.766)],  # lower fang
                 [(0.85, 0.745), (0.862, 0.745), (0.856, 0.754)]]
        for t in teeth:
            out.append(f'<path d="{poly(t, ox, oy)}" fill="{TOOTH}" stroke="#3a332c" stroke-width="0.8"/>')
        out.append(f'<path d="{smooth_path([(0.925, 0.787), (0.86, 0.779), (0.80, 0.771), (0.782, 0.758)], ox, oy, closed=False)}" '
                   f'fill="none" stroke="#141210" stroke-width="2.4" filter="url(#pencil)"/>')
        out.append(f'<path d="{smooth_path([(0.782, 0.758), (0.83, 0.743), (0.89, 0.742), (0.916, 0.752)], ox, oy, closed=False)}" '
                   f'fill="none" stroke="#141210" stroke-width="2" filter="url(#pencil)"/>')
        for z in (0.82, 0.845, 0.87):
            out.append(f'<path d="{smooth_path([(z + 0.006, 0.84 - (z - 0.82) * 0.45), (z, 0.825 - (z - 0.82) * 0.45), (z + 0.004, 0.808 - (z - 0.82) * 0.4)], ox, oy, closed=False)}" '
                       f'fill="none" stroke="{v["dark"]}" stroke-width="1.6" opacity="0.8"/>')
    else:
        out.append(f'<path d="{smooth_path([(0.905, 0.772), (0.85, 0.765), (0.79, 0.762), (0.735, 0.77)], ox, oy, closed=False)}" '
                   f'fill="none" stroke="#141210" stroke-width="2.2" filter="url(#pencil)"/>')
    for sc in v["scars"]:
        out.append(f'<path d="{smooth_path(sc, ox, oy, closed=False)}" fill="none" stroke="#5a3a30" stroke-width="4" opacity="0.5"/>'
                   f'<path d="{smooth_path(sc, ox, oy, closed=False)}" fill="none" stroke="{v["pale"]}" stroke-width="1.6"/>')
    if v["claws"]:
        for (z0, y0) in ((0.378 + v["paw"] * 0.018, 0.006), (0.315 + v["paw"] * 0.016, 0.003), (-0.42 + v["paw"] * 0.012, 0.004)):
            for dz in (0.0, -0.014):
                out.append(f'<path d="{poly([(z0 + dz - 0.012, 0.016), (z0 + dz, 0.012), (z0 + dz + 0.006, -0.002)], ox, oy)}" '
                           f'fill="{TOOTH}" stroke="#2a2622" stroke-width="0.8"/>')
    if v["ropes"]:  # two wraps on the near foreleg and a torn end trailing on the ground
        for y in (0.13, 0.27):
            out.append(f'<path d="{smooth_path([(0.268, y - 0.012), (0.31, y + 0.012), (0.348, y - 0.004)], ox, oy, closed=False)}" '
                       f'fill="none" stroke="#b8a582" stroke-width="3" opacity="0.9"/>')
        out.append(f'<path d="{smooth_path([(0.345, 0.13), (0.42, 0.07), (0.50, 0.03), (0.58, 0.012)], ox, oy, closed=False)}" '
                   f'fill="none" stroke="#b8a582" stroke-width="2.4" opacity="0.85" filter="url(#pencil)"/>')
    if v["ruff"] > 0.01:
        for i in range(10):
            z = 0.36 + i * 0.03
            out.append(f'<path d="{smooth_path([(z, 0.74 + v["ruff"]), (z - 0.03, 0.68), (z - 0.05, 0.62)], ox, oy, closed=False)}" '
                       f'fill="none" stroke="{v["fur"]}" stroke-width="1" opacity="0.5" filter="url(#pencil)"/>')
    # ground line and the game's joints
    out.append(f'<line x1="{ox}" y1="{ly(0)}" x2="{lx(0.98)}" y2="{ly(0)}" stroke="#8a8478" stroke-width="1.5" stroke-dasharray="6 5"/>')
    for name, (z, y) in JOINTS.items():
        out.append(f'<circle cx="{lx(z):.1f}" cy="{ly(y):.1f}" r="4.5" fill="none" stroke="#c2412d" stroke-width="1.6" opacity="0.85"/>')
    out.append(f'<line x1="{ox + 20}" y1="{ly(-0.035)}" x2="{ox + 20 + S}" y2="{ly(-0.035)}" stroke="#5a554c" stroke-width="2"/>'
               f'<text x="{ox + 20 + S / 2}" y="{ly(-0.035) + 17}" font-size="14" text-anchor="middle" fill="#5a554c">1 м</text>')
    return "\n".join(out)


def head_front_svg(v, cx, cy, idx):
    """Front view of the head, 2x the side scale (the first reference stares straight at us like this)."""
    k = 2 * S
    P = lambda x, y: (cx + x * k, cy - y * k)
    path = lambda pts, closed=True: catmull([P(*p) for p in pts], closed)
    ruff = v["ruff"] * 0.35 + v["tuft"] * 0.6
    snarl = v["snarl"]
    chin = -0.08 if snarl else -0.072
    # skull broad, cheeks fringed with fur flaring out and down (the white cheek ruff of a real wolf)
    half = [(0, 0.102), (-0.042, 0.097), (-0.074, 0.08), (-0.092, 0.045), (-0.104 - ruff, 0.0), (-0.1 - ruff, -0.04),
            (-0.078, -0.064), (-0.045, chin + 0.008), (-0.022, chin + 0.002), (0, chin)]
    half = spikes(half, [(3, 7, 0.006 + ruff * 0.25, 1.1, 5)], seed=idx + 3)
    pts = half + [(-x, y) for x, y in reversed(half[1:-1])]
    e, p = v["ear"], v["pin"]
    out = []
    for s in (-1, 1):  # big upright ears, or swept out and back
        tipx, tipy = s * (0.08 + 0.008 * e + 0.06 * p), 0.185 + 0.02 * e - 0.07 * p
        out.append(f'<path d="{path([(s * 0.032, 0.092), (tipx, tipy), (s * (0.098 + 0.006 * e + 0.02 * p), 0.058 - 0.01 * p)])}" '
                   f'fill="{v["saddle"]}" stroke="{INK}" stroke-width="2" filter="url(#pencil)"/>')
        if p < 0.8:
            out.append(f'<path d="{path([(s * 0.045, 0.09), (tipx * 0.9, tipy - 0.03), (s * (0.088 + 0.015 * p), 0.075)])}" '
                       f'fill="{v["pale"]}" opacity="0.85"/>')
    out.append(f'<clipPath id="head{v["key"]}"><path d="{path(pts)}"/></clipPath>')
    out.append(f'<path d="{path(pts)}" fill="{v["coat"]}"/>')
    g = [f'<g clip-path="url(#head{v["key"]})">']
    # mask: white cheeks and lips, white brow spots, dark forehead line down to the bridge, dark eye rims
    for s in (-1, 1):
        g.append(f'<ellipse cx="{P(s * 0.072, -0.03)[0]}" cy="{P(0, -0.03)[1]}" rx="{0.034 * k}" ry="{0.032 * k}" fill="{v["pale"]}" opacity="0.85" filter="url(#wash)"/>')
        g.append(f'<ellipse cx="{P(s * 0.045, 0.047)[0]}" cy="{P(0, 0.047)[1]}" rx="{0.015 * k}" ry="{0.008 * k}" fill="{v["pale"]}" opacity="0.95" filter="url(#soft)"/>')
    g.append(f'<ellipse cx="{cx}" cy="{P(0, -0.062)[1]}" rx="{0.03 * k}" ry="{0.018 * k}" fill="{v["pale"]}" opacity="0.8" filter="url(#soft)"/>')
    g.append(f'<path d="{path([(0, 0.095), (0, 0.04), (0, 0.0)], closed=False)}" stroke="{v["dark"]}" stroke-width="{0.012 * k}" opacity="0.7" fill="none" filter="url(#soft)"/>')
    rnd = random.Random(idx + 11)
    for _ in range(330):  # fur radiating out and down from the middle of the face
        x, y = rnd.uniform(-0.13, 0.13), rnd.uniform(-0.09, 0.1)
        if abs(x) < 0.03 and -0.06 < y < 0.03:
            continue  # the short-haired muzzle
        ang = math.atan2(y - 0.03, x) + rnd.uniform(-0.3, 0.3)
        ang = ang if y < 0.03 else math.atan2(-1, x * 3)
        ln = rnd.uniform(0.008, 0.02) * k * (1 + v["tuft"] * 30)
        x0, y0 = P(x, y)
        col = v["fur"] if rnd.random() < 0.55 else v["pale"]
        g.append(f'<line x1="{x0:.1f}" y1="{y0:.1f}" x2="{x0 + ln * math.cos(ang):.1f}" y2="{y0 - ln * math.sin(ang):.1f}" '
                 f'stroke="{col}" stroke-width="1" opacity="0.35"/>')
    g.append("</g>")
    out += g
    out.append(f'<path d="{path(pts)}" fill="none" stroke="{INK}" stroke-width="2.2" filter="url(#pencil)"/>')
    # muzzle coming at us: the bridge, then the nose
    out.append(f'<path d="{path([(-0.024, 0.03), (-0.027, -0.005), (-0.031, -0.04), (-0.018, -0.054), (0.018, -0.054), (0.031, -0.04), (0.027, -0.005), (0.024, 0.03)])}" '
               f'fill="{v["saddle"]}" opacity="0.3" filter="url(#soft)"/>')
    if snarl:  # wrinkled bridge
        for y in (0.012, 0.0, -0.01):
            out.append(f'<path d="{path([(-0.022, y - 0.004), (0, y + 0.002), (0.022, y - 0.004)], closed=False)}" fill="none" '
                       f'stroke="{v["dark"]}" stroke-width="1.6" opacity="0.8"/>')
    out.append(f'<path d="{path([(-0.022, -0.012), (0.022, -0.012), (0.017, -0.032), (0, -0.038), (-0.017, -0.032)])}" fill="#141210"/>')
    if snarl:
        out.append(f'<path d="{path([(-0.034, -0.046), (0.034, -0.046), (0.03, -0.07), (0, -0.077), (-0.03, -0.07)])}" fill="{MOUTH}"/>')
        out.append(f'<path d="{path([(-0.037, -0.041), (0, -0.037), (0.037, -0.041), (0.034, -0.05), (0, -0.047), (-0.034, -0.05)])}" fill="{GUM}"/>')
        teeth = [[(s * 0.017, -0.047), (s * 0.028, -0.048), (s * 0.023, -0.069)] for s in (-1, 1)]  # upper fangs
        teeth += [[(x - 0.003, -0.047), (x + 0.003, -0.047), (x, -0.055)] for x in (-0.01, -0.0035, 0.0035, 0.01)]
        teeth += [[(s * 0.011, -0.075), (s * 0.02, -0.074), (s * 0.014, -0.057)] for s in (-1, 1)]  # lower fangs
        for t in teeth:
            out.append(f'<path d="{"M" + " L".join(f"{P(*q)[0]:.1f},{P(*q)[1]:.1f}" for q in t)} Z" fill="{TOOTH}" stroke="#3a332c" stroke-width="0.8"/>')
        out.append(f'<path d="{path([(-0.04, -0.052), (-0.034, -0.044), (0, -0.039), (0.034, -0.044), (0.04, -0.052)], closed=False)}" '
                   f'fill="none" stroke="#141210" stroke-width="2.2"/>')
        out.append(f'<path d="{path([(-0.032, -0.068), (0, -0.079), (0.032, -0.068)], closed=False)}" fill="none" stroke="#141210" stroke-width="2"/>')
    else:
        out.append(f'<path d="M{P(-0.028, -0.06)[0]},{P(0, -0.06)[1]} Q{cx},{P(0, -0.048)[1]} {P(0.028, -0.06)[0]},{P(0, -0.06)[1]}" '
                   f'fill="none" stroke="#141210" stroke-width="2"/>')
    for s in (-1, 1):
        ex, ey = P(s * 0.042, 0.024)
        h = 4 if snarl else 7
        out.append(f'<g transform="rotate({s * -14} {ex} {ey})">'
                   f'<ellipse cx="{ex}" cy="{ey + 1}" rx="17" ry="{h + 5}" fill="{v["dark"]}" opacity="0.55" filter="url(#soft)"/>'
                   f'<path d="M{ex - 12},{ey + 2} Q{ex},{ey - h - 2} {ex + 12},{ey + 2} Q{ex},{ey + 6} {ex - 12},{ey + 2} Z" '
                   f'fill="{v["eye"]}" stroke="#0c0b0a" stroke-width="2.6"/>'
                   f'<circle cx="{ex}" cy="{ey + 1}" r="3.4" fill="#0c0b0a"/><circle cx="{ex + 2}" cy="{ey - 1}" r="1.3" fill="#fff"/></g>')
        # tear line from the inner corner down the side of the muzzle
        ix, iy = P(s * 0.028, 0.018)
        out.append(f'<path d="M{ix},{iy} q{-s * 2},10 {-s * 1},20" fill="none" stroke="{v["dark"]}" stroke-width="2" opacity="0.6"/>')
        if snarl:  # brows pulled down into a V
            out.append(f'<path d="M{P(s * 0.07, 0.05)[0]:.1f},{P(0, 0.05)[1]:.1f} L{P(s * 0.016, 0.03)[0]:.1f},{P(0, 0.03)[1]:.1f}" '
                       f'stroke="{v["dark"]}" stroke-width="5" stroke-linecap="round" opacity="0.85"/>')
    for sc in v["scars"][:1]:  # the scar across the eye (side-view coordinates: only the near, right eye)
        out.append(f'<path d="M{P(0.03, 0.065)[0]:.1f},{P(0, 0.065)[1]:.1f} L{P(0.058, -0.012)[0]:.1f},{P(0, -0.012)[1]:.1f}" '
                   f'stroke="#5a3a30" stroke-width="4" opacity="0.5"/><path d="M{P(0.03, 0.065)[0]:.1f},{P(0, 0.065)[1]:.1f} '
                   f'L{P(0.058, -0.012)[0]:.1f},{P(0, -0.012)[1]:.1f}" stroke="{v["pale"]}" stroke-width="1.6"/>')
    return "\n".join(out)


def build():
    W, H = 1760, 1975
    parts = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}" font-family="Segoe UI, Arial">',
             '<defs><filter id="pencil" x="-5%" y="-5%" width="110%" height="110%">'
             '<feTurbulence type="fractalNoise" baseFrequency="0.035" numOctaves="2" seed="3"/>'
             '<feDisplacementMap in="SourceGraphic" scale="3.2"/></filter>'
             '<filter id="wash" x="-20%" y="-20%" width="140%" height="140%"><feGaussianBlur stdDeviation="9"/></filter>'
             '<filter id="soft" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="3"/></filter>'
             '<pattern id="paper" width="6" height="6" patternUnits="userSpaceOnUse"><rect width="6" height="6" fill="#f4efe4"/>'
             '<circle cx="1" cy="2" r="0.5" fill="#e9e2d3"/></pattern></defs>',
             f'<rect width="{W}" height="{H}" fill="url(#paper)"/>',
             '<text x="40" y="58" font-size="34" font-weight="600" fill="#2a2622">Вовк — ескізи, раунд 2: агресивний</text>',
             '<text x="40" y="88" font-size="17" fill="#5a554c">Збоку — у масштабі суглобів гри (червоні кола — суглоби, які рухає ІІ: '
             'плече, кульша, зап\'ястки, скакальні, шия, голова, хвіст).</text>',
             '<text x="40" y="110" font-size="17" fill="#5a554c">Справа — голова спереду ×2, палітра, задум. '
             'Опущена голова, кидок, задерта морда — це пози анімації, а не моделі.</text>']
    for i, v in enumerate(VARIANTS):
        oy = 130 + i * 610
        parts.append(f'<line x1="30" y1="{oy - 6}" x2="{W - 30}" y2="{oy - 6}" stroke="#cfc6b4" stroke-width="1.5"/>')
        parts.append(f'<text x="40" y="{oy + 34}" font-size="28" font-weight="600" fill="#2a2622">{v["name"]}</text>')
        parts.append(variant_svg(v, 30, oy + 10, i))
        parts.append(head_front_svg(v, 1330, oy + 215, i))
        for j, key in enumerate(("coat", "saddle", "pale", "tawny", "dark", "eye")):
            x = 1100 + j * 78
            parts.append(f'<rect x="{x}" y="{oy + 410}" width="64" height="34" rx="4" fill="{v[key]}" stroke="#2a2622" stroke-width="1"/>'
                         f'<text x="{x + 32}" y="{oy + 462}" font-size="12" text-anchor="middle" fill="#5a554c">'
                         f'{dict(coat="шерсть", saddle="сідло", pale="світле", tawny="руде", dark="чорне", eye="око")[key]}</text>')
        for j, line in enumerate(v["notes"]):
            parts.append(f'<text x="1100" y="{oy + 496 + j * 24}" font-size="16" fill="#2a2622">{line}</text>')
    parts.append("</svg>")
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w", encoding="utf-8") as f:
        f.write("\n".join(parts))
    print("SVG", OUT)
    edge = next((p for p in (r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                             r"C:\Program Files\Microsoft\Edge\Application\msedge.exe") if os.path.exists(p)), None)
    if edge:
        png = OUT[:-4] + ".png"
        url = "file:///" + OUT.replace("\\", "/")
        subprocess.run([edge, "--headless=new", "--disable-gpu", "--hide-scrollbars", f"--window-size={W},{H}",
                        f"--screenshot={png}", url], check=False, capture_output=True, timeout=120)
        print("PNG", png if os.path.exists(png) else "not written")


if __name__ == "__main__":
    build()
