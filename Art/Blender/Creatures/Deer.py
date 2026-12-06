"""Red deer for Battle of Ages (docs/MODELS.md), the first animal made in Blender.

Run headless (Blender 5.3):
  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Creatures/Deer.py -- [--stage geo] [--res 2048]
      [--samples 32] [--no-export]
Writes Art/Blender/Creatures/Deer.blend, textures/T_Deer_{BC,N,AO,R,M,ORM}.png and Assets/Models/Creatures/Deer.fbx
(copy T_Deer_BC/N/ORM to Assets/Models/Creatures/Deer_BaseColor/_Normal/_ORM.png).

The shapes, joints and coat are those of DeerModelBuilder.cs (same sizes and joint positions, so PeacefulAnimalAI drives
it unchanged), sculpted on a 4 mm grid instead of 17 mm, with hair lying along the body in the material, baked onto a
light skinned mesh. Objects: Deer (root) / Rig (bones LegPivot_0..3 / Knee_0..3, NeckPivot / Head / Ear_L, Ear_R,
TailPivot under Body) / Deer_Body, Deer_Far (skinned), Deer_Antlers, Deer_AntlersFar (on Head; hinds hide them).
--stage geo stops after the geometry (Deer_geo.blend) for a quick look.
"""
import math
import os
import sys
import time

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(os.path.expanduser("~"), ".claude", "skills", "blender-texture-baking", "scripts"))
import creature_kit as ck  # noqa: E402

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
RES = int(argv[argv.index("--res") + 1]) if "--res" in argv else 2048
SAMPLES = int(argv[argv.index("--samples") + 1]) if "--samples" in argv else 32
STAGE = argv[argv.index("--stage") + 1] if "--stage" in argv else "all"
NAME = "Deer"
H_HIGH, H_LOW = 0.004, 0.007
LOW_TRIS, FAR_TRIS = 3400, 520
HEAD_KEEP = 0.08      # Decimate vertex-group factor off the head: ~1 300 of the body triangles stay on the head (0: ~330)
HEAD_TEXELS = 1.7    # the head is unwrapped this much larger: ~3x the texels of the body per metre
ANTLER_TEXELS = 2.2  # the antlers too (with the head enlarged they were left a few pixels across)
EYE_TEXELS = 4.0     # the eyeballs: iris and pupil need pixels
FAR_UV = 0.45

# coat (sRGB, as DeerModelBuilder)
COAT = np.array((0.50, 0.355, 0.245))   # a touch less orange than the code's (0.53, 0.36, 0.23)
NECK = np.array((0.36, 0.27, 0.205))    # darker, greyer neck and mane of a stag
DORSAL = np.array((0.38, 0.24, 0.14))
FLANK = np.array((0.62, 0.46, 0.31))
BELLY = np.array((0.86, 0.79, 0.66))
WHITE = np.array((0.93, 0.89, 0.80))
LEG_DARK = np.array((0.33, 0.24, 0.17))
EAR = np.array((0.50, 0.38, 0.27))
RUMP = np.array((0.84, 0.73, 0.55))
INNER_EAR = np.array((0.70, 0.62, 0.54))  # greyer than the code's: the pale hairs on it must read
DARK = np.array((0.07, 0.06, 0.055))
HOOF = np.array((0.15, 0.13, 0.12))
CREASE = np.array((0.10, 0.07, 0.05))
ANTLER_BASE = np.array((0.34, 0.26, 0.18))
ANTLER_TIP = np.array((0.88, 0.82, 0.70))
EYE = np.array((0.05, 0.035, 0.03))
LID = np.array((0.05, 0.04, 0.035))      # the bare black skin round a deer's eye
IRIS = np.array((0.17, 0.095, 0.05))     # very dark brown, the pupil a black horizontal bar
PUPIL = np.array((0.012, 0.01, 0.009))
LIP = np.array((0.70, 0.63, 0.54))
FACE = np.array((0.40, 0.30, 0.22))      # red deer faces are greyer than the coat

EAR_FRAMES = {}  # ear joint -> (position, rotation), filled by build()
EYES = []        # (side, eyeball shape, lid shapes), filled by build()
NECK_BASE = np.array((0.0, 1.24, 0.46))
HEAD_POS = np.array((0.0, 1.67, 0.72))
THROAT_N = np.array((0.0, -0.524, 0.852))


def build():
    cr = ck.Creature("Body")
    EYES.clear()
    B = "Body"
    E, C = cr.ellipsoid, cr.cone
    # ---- torso
    E(B, (0, 1.08, 0.30), (0.19, 0.26, 0.28), (0, 0, 0), COAT, 0.09)          # chest
    E(B, (0, 0.90, 0.27), (0.15, 0.14, 0.22), (0, 0, 0), COAT, 0.11)           # deeper chest floor (new: legs read shorter)
    E(B, (0, 1.27, 0.26), (0.10, 0.10, 0.24), (-8, 0, 0), COAT, 0.10)         # withers
    E(B, (0, 1.10, -0.06), (0.20, 0.23, 0.37), (0, 0, 0), COAT, 0.10)         # barrel
    E(B, (0, 0.95, 0.04), (0.165, 0.14, 0.28), (0, 0, 0), COAT, 0.09)         # belly (deeper, tucked up behind)
    E(B, (0, 1.15, -0.40), (0.165, 0.18, 0.22), (0, 0, 0), COAT, 0.09)        # rump
    E(B, (0, 1.27, -0.32), (0.12, 0.08, 0.26), (6, 0, 0), COAT, 0.10)         # croup
    E(B, (0, 1.00, 0.48), (0.12, 0.16, 0.11), (0, 0, 0), COAT, 0.10)          # brisket
    for s in (-1, 1):
        E(B, (s * 0.13, 1.18, 0.36), (0.06, 0.15, 0.11), (-20, 0, 0), COAT, 0.07)   # shoulder blade
        E(B, (s * 0.145, 1.07, -0.30), (0.05, 0.12, 0.16), (12, 0, 0), COAT, 0.08)  # thigh over the stifle (new)

    # ---- legs: 0 front-left, 1 front-right, 2 hind-left, 3 hind-right
    for i in range(4):
        hind = i >= 2
        side = -1.0 if i % 2 == 0 else 1.0
        piv = cr.joint(f"LegPivot_{i}", B, (side * 0.105, 1.08, -0.40) if hind else (side * 0.115, 1.00, 0.40))
        knee_pos = (0, -0.60, -0.13) if hind else (0, -0.56, 0)
        kn = cr.joint(f"Knee_{i}", piv, knee_pos)
        if hind:
            E(piv, (side * 0.03, 0, -0.01), (0.095, 0.25, 0.165), (10, 0, 0), COAT, 0.07)       # ham (broader quarters)
            E(piv, (side * 0.01, -0.20, 0.06), (0.055, 0.08, 0.06), (0, 0, 0), COAT, 0.05)      # stifle
            C(piv, (0, -0.20, 0.03), knee_pos, 0.066, 0.028, COAT, 0.05, (0.85, 1, 1))          # gaskin
            C(piv, (0, -0.36, -0.07), np.add(knee_pos, (0, 0.03, -0.035)), 0.026, 0.015, COAT, 0.03)  # hamstring
            E(kn, (0, 0, -0.01), (0.025, 0.038, 0.034), (0, 0, 0), COAT, 0.02)                  # hock
            lower(cr, kn, 0.48, 0.02)
        else:
            E(piv, (side * 0.015, 0.02, 0), (0.07, 0.19, 0.11), (0, 0, 0), COAT, 0.06)          # upper arm
            E(piv, (0, -0.15, -0.06), (0.045, 0.05, 0.05), (0, 0, 0), COAT, 0.04)               # elbow
            C(piv, (0, -0.12, -0.01), knee_pos, 0.07, 0.029, COAT, 0.04, (0.85, 1, 1))          # forearm
            E(kn, (0, 0, 0.006), (0.027, 0.034, 0.031), (0, 0, 0), COAT, 0.02)                  # carpus
            lower(cr, kn, 0.44, 0.0)

    # ---- neck
    nk = cr.joint("NeckPivot", B, NECK_BASE)
    C(nk, (0, 0, 0), (0, 0.39, 0.24), 0.17, 0.09, COAT, 0.08, (0.78, 1, 1))    # a stag's thicker neck
    E(nk, (0, -0.02, 0.06), (0.13, 0.18, 0.13), (-35, 0, 0), COAT, 0.09)       # base
    E(nk, (0, 0.12, 0.13), (0.075, 0.14, 0.08), (-30, 0, 0), COAT, 0.06)       # throat mane

    # ---- head
    hd = cr.joint("Head", nk, HEAD_POS - NECK_BASE)
    E(hd, (0, 0.01, 0), (0.072, 0.07, 0.085), (0, 0, 0), COAT, 0.04)                       # cranium
    E(hd, (0, 0.035, 0.06), (0.06, 0.04, 0.07), (15, 0, 0), COAT, 0.04)                    # forehead
    # face: a long straight nasal line down to a squarish muzzle (the code ended it in a black ball)
    C(hd, (0, 0, 0.04), (0, -0.052, 0.245), 0.062, 0.032, COAT, 0.04, (0.82, 1, 1))        # face
    C(hd, (0, -0.045, 0.02), (0, -0.086, 0.228), 0.05, 0.021, COAT, 0.03, (0.8, 1, 1))     # lower jaw
    # muzzle narrower and longer, its top a straight line down to the nose (from the front it read as a round ball)
    E(hd, (0, -0.06, 0.248), (0.024, 0.027, 0.026), (0, 0, 0), COAT, 0.02)                  # muzzle
    E(hd, (0, -0.042, 0.232), (0.025, 0.016, 0.045), (8, 0, 0), COAT, 0.02)                 # flat top of the muzzle
    E(hd, (0, -0.05, 0.27), (0.027, 0.024, 0.012), (-20, 0, 0), DARK, 0.007, 0.0, rough=0.25)  # bare moist nose, wide at the top
    E(hd, (0, -0.094, 0.205), (0.02, 0.014, 0.03), (0, 0, 0), COAT, 0.015)                 # chin
    cr.carve_cone(hd, (0, -0.062, 0.279), (0, -0.076, 0.27), 0.0018, 0.0018, 0.002, CREASE)  # groove under the nose
    for s in (-1, 1):
        E(hd, (s * 0.042, -0.035, 0.05), (0.03, 0.04, 0.055), (0, 0, 0), COAT, 0.03)       # cheek
        E(hd, (s * 0.05, 0.0, 0.11), (0.015, 0.012, 0.045), (-8, 0, 0), COAT, 0.02)        # cheekbone under the eye
        E(hd, (s * 0.05, 0.047, 0.066), (0.022, 0.009, 0.032), (0, 0, 0), COAT, 0.035)     # brow, low and blended (the eye shows)
        E(hd, (s * 0.013, -0.075, 0.25), (0.017, 0.011, 0.024), (0, 0, 0), COAT, 0.01)     # upper lip
        cr.carve_ellipsoid(hd, (s * 0.069, 0.022, 0.08), (0.017, 0.014, 0.02), (0, 0, 0), 0.004)   # shallow eye socket
        # preorbital gland: a shallow soft dent (2-4 mm, the face is at x 0.064 there), painted as a dark teardrop
        # in paint_coat; a narrow 6 mm cone read as a knife cut
        cr.carve_ellipsoid(hd, (s * 0.071, 0.003, 0.112), (0.009, 0.013, 0.016), (35, 0, 0), 0.01)
        cr.carve_cone(hd, (s * 0.013, -0.042, 0.279), (s * 0.028, -0.055, 0.27), 0.0045, 0.0075, 0.003, CREASE)  # nostril,
        cr.carve_cone(hd, (s * 0.028, -0.055, 0.27), (s * 0.027, -0.068, 0.259), 0.0075, 0.0035, 0.003, CREASE)  # comma-shaped, to the side
        cr.carve_cone(hd, (s * 0.018, -0.084, 0.25), (s * 0.036, -0.079, 0.15), 0.004, 0.005, 0.006, CREASE)  # mouth
        # the eye sits in its carved socket, thin black lids hug it; the game mesh gets a real eyeball (eyeballs())
        cr.late_mode, cr.low_mode = True, False
        # set 5 mm deeper than at first: from the front the eyes stood out of the head like a frog's
        eye = E(hd, (s * 0.062, 0.022, 0.082), (0.017, 0.0148, 0.021), (0, s * 25, 0), EYE, 0.002, 0.0, rough=0.03)  # wider than tall
        lids = [E(hd, (s * 0.065, 0.0345, 0.082), (0.0145, 0.0032, 0.0175), (0, s * 25, -s * 10), LID, 0.002, 0.0, rough=0.45),
                E(hd, (s * 0.065, 0.0105, 0.083), (0.0125, 0.0026, 0.0155), (0, s * 25, s * 6), LID, 0.002, 0.0, rough=0.45)]
        cr.late_mode, cr.low_mode = False, True
        EYES.append((s, eye, lids))
        ear = cr.joint("Ear_L" if s < 0 else "Ear_R", hd, (s * 0.055, 0.065, -0.035), (-15, s * 20, -s * 52))
        C(ear, (0, 0, 0), (0, 0.05, 0), 0.022, 0.03, EAR, 0.015)
        E(ear, (0, 0.09, 0), (0.044, 0.088, 0.02), (0, 0, 0), EAR, 0.015)
        E(ear, (0, 0.168, 0), (0.016, 0.02, 0.016), (0, 0, 0), DARK * 2, 0.012, 0.3)    # dark tip
        cr.low_mode = False  # the game mesh keeps the ear solid: the cup would break up at its grid
        cr.carve_ellipsoid(ear, (0, 0.09, 0.02), (0.031, 0.07, 0.014), (0, 0, 0), 0.01, INNER_EAR)
        cr.low_mode = True

    for e in ("Ear_L", "Ear_R"):
        EAR_FRAMES[e] = cr.bones[e][:2]

    # ---- tail (short, flat) with its white tuft underneath
    tl = cr.joint("TailPivot", B, (0, 1.28, -0.60))
    C(tl, (0, 0, 0), (0, -0.14, -0.05), 0.04, 0.028, COAT, 0.03, (1, 1, 0.6))
    E(tl, (0, -0.15, -0.035), (0.03, 0.05, 0.022), (-15, 0, 0), WHITE, 0.02, 0.4)
    return cr


def lower(cr, kn, h, f):
    """Cannon, fetlock, pastern, two pointed hoof toes with a cleft and dewclaws (DeerModelBuilder.Lower)."""
    C, E = cr.cone, cr.ellipsoid
    C(kn, (0, 0, 0), (0, -h + 0.075, f + 0.005), 0.025, 0.022, COAT, 0.02, (0.9, 1, 1))
    E(kn, (0, -h + 0.07, f), (0.022, 0.025, 0.026), (0, 0, 0), COAT, 0.015)
    C(kn, (0, -h + 0.07, f), (0, -h + 0.035, f + 0.018), 0.021, 0.02, COAT, 0.012)
    for t in (-1, 1):
        C(kn, (t * 0.011, -h + 0.03, f + 0.008), (t * 0.013, -h + 0.006, f + 0.05), 0.016, 0.006, HOOF, 0.005, paint=0.0, rough=0.5)
        E(kn, (t * 0.019, -h + 0.07, f - 0.024), (0.008, 0.013, 0.009), (-25, 0, 0), HOOF, 0.005, 0.0, rough=0.5)
    cr.carve_cone(kn, (0, -h + 0.024, f + 0.025), (0, -h, f + 0.065), 0.004, 0.005, 0.003, CREASE)


# ---------------------------------------------------------------- coat (rest pose, Unity VisualModel space)

def near(P, c, inner, outer):
    return ck.il(outer, inner, np.linalg.norm(P - np.asarray(c), axis=1))


def ear_mask_flat(P):
    """1 on the ear leaves (by position only), so the face tint leaves them alone."""
    m = np.zeros(len(P))
    for ear in ("Ear_L", "Ear_R"):
        q = (P - EAR_FRAMES[ear][0]) @ EAR_FRAMES[ear][1]
        r = np.sqrt((q[:, 0] / 0.05) ** 2 + ((q[:, 1] - 0.09) / 0.1) ** 2)
        m = np.maximum(m, ck.il(1.1, 0.9, r) * ck.il(0.0, 0.02, q[:, 1]) * ck.il(0.04, 0.025, np.abs(q[:, 2])))
    return m


def seg_dist(P, a, b):
    ab = b - a
    t = np.clip(((P - a) @ ab) / (ab @ ab), 0, 1)
    return np.linalg.norm(P - (a + t[:, None] * ab), axis=1)


def paint_coat(P, N, col0, paint):
    """DeerModelBuilder.PaintCoat on numpy arrays."""
    x, y, z = P.T
    nx, ny, nz = N.T
    g, g2 = ck.noise(P * 9 + 2.3), ck.noise(P * 31)
    col = col0 * (0.9 + 0.18 * g)[:, None] * (0.96 + 0.07 * g2)[:, None]
    ax = np.abs(x)
    torso = ((z > -0.66) & (z < 0.62)).astype(float)
    ndt = N @ THROAT_N

    dorsal = ck.il(0.35, 0.9, ny) * ck.il(0.12, 0.02, ax)
    dorsal = np.maximum(dorsal, near(P, (0, 1.488, 0.542), 0.06, 0.22) * 0.7 * ck.il(0.2, 0.7, -ndt))
    col = ck.mix(col, DORSAL, dorsal * 0.55)
    col = ck.mix(col, FLANK, torso * ck.il(1.14, 0.98, y) * ck.il(0.80, 0.92, y) * 0.35)

    belly = ck.il(-0.25, -0.75, ny) * ck.il(1.04, 0.9, y) * torso * ck.il(0.55, 0.4, z)
    inner = ck.il(0.15, 0.75, -np.sign(x) * nx) * ck.il(1.02, 0.88, y) * ck.il(0.25, 0.55, y)
    col = ck.mix(col, BELLY, np.maximum(belly * 0.9, inner * 0.45))

    col = ck.mix(col, LEG_DARK, ck.il(0.62, 0.18, y) * 0.55)
    col = ck.mix(col, DARK * 2, ck.il(0.075, 0.04, y) * 0.7)

    # rump patch, smaller and softer than the code's (seen from behind it read as a flat sticker)
    rump = ck.il(-0.2, -0.75, nz) * ck.il(0.15, 0.06, ax) * ck.il(0.92, 1.06, y) * ck.il(1.40, 1.28, y) * ck.il(-0.42, -0.52, z)
    rump = rump * (0.85 + 0.3 * ck.noise(P * 40))
    col = ck.mix(col, DORSAL * 0.85, np.clip(1 - np.abs(rump - 0.25) / 0.2, 0, 1) * 0.35)
    col = ck.mix(col, RUMP, ck.il(0.3, 0.8, rump) * 0.72)
    tail_top = ck.il(-0.61, -0.66, z) * ck.il(1.10, 1.18, y) * ck.il(-0.2, -0.6, nz) * ck.il(0.05, 0.02, ax)
    col = ck.mix(col, DORSAL, tail_top * 0.5)

    # the face greyer and browner than the body (the code's was the same orange all over), the details on top of it
    face = near(P, HEAD_POS + (0, -0.02, 0.12), 0.11, 0.19) * (1 - ear_mask_flat(P))
    col = ck.mix(col, FACE, face * 0.5)
    throat = near(P, (0, 1.488, 0.722), 0.05, 0.10) * ck.il(0.2, 0.6, ndt)
    chin = near(P, HEAD_POS + (0, -0.085, 0.16), 0.03, 0.06) * ck.il(-0.1, -0.5, ny)
    col = ck.mix(col, WHITE, np.maximum(throat * 0.85, chin * 0.8))
    # lips and the band behind the nose pad pale grey-beige (the code had a white ring), a darker nasal bridge
    lips = near(P, HEAD_POS + (0, -0.08, 0.235), 0.022, 0.045) * ck.il(0.4, -0.2, ny)
    band = near(P, HEAD_POS + (0, -0.055, 0.245), 0.03, 0.045) * (1 - near(P, HEAD_POS + (0, -0.052, 0.268), 0.026, 0.034))
    col = ck.mix(col, LIP, np.maximum(lips * 0.65, band * 0.35))
    # preorbital gland: a dark teardrop from the front corner of the eye, fading out down the face
    for s in (-1, 1):
        a, b = HEAD_POS + np.array((s * 0.062, 0.014, 0.1)), HEAD_POS + np.array((s * 0.058, -0.004, 0.124))
        t = np.clip(((P - a) @ (b - a)) / ((b - a) @ (b - a)), 0, 1)
        d = seg_dist(P, a, b)
        col = ck.mix(col, DARK * 1.5, ck.il(0.009 - 0.004 * t, 0.002, d) * (0.6 - 0.25 * t))
    # the bare nose pad painted as well: the muzzle round it swallowed most of its shape
    pad = near(P, HEAD_POS + (0, -0.05, 0.272), 0.019, 0.027) * ck.il(0.0, 0.4, nz)
    col = ck.mix(col, DARK * 1.2, pad * 0.85)
    # nostrils painted dark too: a few-millimetre hole does not survive on the light mesh
    for s in (-1, 1):
        a, b, c = (HEAD_POS + np.array(v) for v in ((s * 0.013, -0.042, 0.279), (s * 0.028, -0.055, 0.27), (s * 0.027, -0.068, 0.259)))
        d = np.minimum(seg_dist(P, a, b), seg_dist(P, b, c))
        col = ck.mix(col, DARK * 0.6, ck.il(0.008, 0.004, d) * 0.9)
    bridge = near(P, HEAD_POS + (0, -0.01, 0.17), 0.04, 0.1) * ck.il(0.1, 0.6, ny)
    col = ck.mix(col, DORSAL * 0.75, bridge * 0.6)
    for s in (-1, 1):  # dark corner of the mouth, pale chin and lower lip
        col = ck.mix(col, DARK * 1.6, near(P, HEAD_POS + (s * 0.035, -0.08, 0.155), 0.006, 0.014) * 0.6)
    col = ck.mix(col, WHITE * 0.95, near(P, HEAD_POS + (0, -0.095, 0.215), 0.012, 0.03) * ck.il(0.2, -0.4, ny) * 0.7)
    for s in (-1, 1):
        d = np.linalg.norm(P - (HEAD_POS + (s * 0.064, 0.022, 0.075)), axis=1)
        col = ck.mix(col, BELLY, np.clip(1 - np.abs(d - 0.031) / 0.005, 0, 1) * 0.25)  # faint pale ring round the dark rim
    col = ck.mix(col, DORSAL * 0.9, near(P, HEAD_POS + (0, 0.06, 0.05), 0.03, 0.07) * ck.il(0.3, 0.8, ny) * 0.6)
    # ears: a dark rim round the leaf
    for ear in ("Ear_L", "Ear_R"):
        q = (P - EAR_FRAMES[ear][0]) @ EAR_FRAMES[ear][1]
        r = np.sqrt((q[:, 0] / 0.044) ** 2 + ((q[:, 1] - 0.09) / 0.088) ** 2)
        rim = ck.il(0.78, 0.97, r) * ck.il(0.02, 0.05, q[:, 1]) * ck.il(0.035, 0.02, np.abs(q[:, 2]))
        col = ck.mix(col, DARK * 2.5, rim * 0.6)
    # stag's neck: darker and greyer from behind the jaw to the shoulders, the throat patch kept
    s_neck = (P - NECK_BASE) @ NECK_DIR
    neck = ck.il(-0.06, 0.08, s_neck) * ck.il(0.50, 0.40, s_neck) * (1 - throat)
    col = ck.mix(col, NECK, neck * 0.6)
    return col0 + (col - col0) * paint[:, None]


# hair direction per bone (Unity): along the body to the tail, down the legs, down the neck, back from the nose
FLOWS = {"Body": (0, -0.35, -1), "NeckPivot": (0, -1, -0.45), "Head": (0, 0.25, -1), "TailPivot": (0, -1, -0.2)}


def flows(cr, P, N, idx, w):
    F = np.zeros_like(P)
    for b, name in enumerate(cr.order):
        if name.startswith(("LegPivot", "Knee")):
            f = np.array((0, -1.0, 0.0))
        elif name.startswith("Ear"):
            f = cr.bones[name][1] @ np.array((0, 1.0, 0))
        else:
            f = np.asarray(FLOWS.get(name, (0, -1, 0)), float)
        f = f / np.linalg.norm(f)
        wb = np.where(idx == b, w, 0).sum(axis=1)
        F += wb[:, None] * f[None, :]
    F -= N * (F * N).sum(axis=1, keepdims=True)
    F /= np.maximum(np.linalg.norm(F, axis=1, keepdims=True), 1e-6)
    return F


NECK_DIR = (HEAD_POS - NECK_BASE) / np.linalg.norm(HEAD_POS - NECK_BASE)


def skin_weights(cr, P):
    """SdfCreature's weights, with the neck blended into the body over ~30 cm along the neck instead of a few cm: the
    deer drops its neck 85 deg to graze and a short blend folds the base into a crease."""
    idx, w = cr.weights(P)
    n = len(P)
    dense = np.zeros((n, len(cr.order)))
    np.put_along_axis(dense, idx, 0, axis=1)
    for j in range(idx.shape[1]):
        dense[np.arange(n), idx[:, j]] += w[:, j]
    b, k = cr.order.index("Body"), cr.order.index("NeckPivot")
    d = P - NECK_BASE
    s = d @ NECK_DIR
    perp = np.linalg.norm(d - s[:, None] * NECK_DIR, axis=1)
    f = ck.il(-0.12, 0.18, s)
    f = f * f * (3 - 2 * f) * (1 - ck.il(0.17, 0.27, perp))
    zone = (s > -0.14) & (perp < 0.28)
    m = dense[:, b] + dense[:, k]
    dense[zone, k] = m[zone] * f[zone]
    dense[zone, b] = m[zone] * (1 - f[zone])
    idx = np.argsort(-dense, axis=1)[:, :4]
    w = np.take_along_axis(dense, idx, axis=1)
    w[w < 0.02] = 0
    w /= w.sum(axis=1, keepdims=True)
    return idx, w


def eye_gaze(s):
    """Where an eye looks (Unity, VisualModel space): out to its side and a little forward."""
    g = np.array((s * 1.0, 0.05, 0.45))  # the head joint has no rest rotation
    return g / np.linalg.norm(g)


def paint_eyes(cr, P, col, rough):
    """Iris and pupil on the eyeballs, a black rim of bare skin round them (the code had a flat dark bead)."""
    for s, eye, lids in EYES:
        d_eye = np.abs(cr.distance(eye, P[:, 0], P[:, 1], P[:, 2]))
        d_lid = np.min([np.abs(cr.distance(l, P[:, 0], P[:, 1], P[:, 2])) for l in lids], axis=0)
        on = (d_eye < 0.0015) & (d_eye < d_lid - 0.0003)
        g = eye_gaze(s)
        up = np.array((0, 1.0, 0)) - g * g[1]
        up /= np.linalg.norm(up)
        fwd = np.cross(up, g)
        q = P - eye.c
        q /= np.maximum(np.linalg.norm(q, axis=1, keepdims=True), 1e-9)
        along, u, v = q @ g, q @ fwd, q @ up
        iris = ck.mix(np.tile(IRIS, (len(P), 1)), IRIS * 0.35, ck.il(0.85, 0.45, along))  # darker to the rim
        iris = iris * (0.8 + 0.4 * ck.noise(q * 60))[:, None]                              # fibres
        pupil = ((u / 0.40) ** 2 + (v / 0.16) ** 2 < 1) & (along > 0)
        iris[pupil] = PUPIL
        col[on] = iris[on]
        rough[on] = 0.03
        rim = (~on) & (d_eye < 0.0045)
        col[rim] = ck.mix(col[rim], LID, ck.il(0.0045, 0.0015, d_eye[rim]) * 0.85)
    return col, rough


def eyeballs(cr, coll):
    """The eyeballs of the game mesh: smooth spheres (12 x 8, the back half inside the head left out) where the high
    model has its eyes, so the game draws a round glossy eye with a real highlight."""
    bm = bmesh.new()
    for s, eye, lids in EYES:
        part = bmesh.new()
        bmesh.ops.create_uvsphere(part, u_segments=14, v_segments=9, radius=1.0)
        g = eye_gaze(s)
        cut = [v for v in part.verts if (eye.R @ (np.array(v.co) * eye.r)) @ g < -0.45 * float(min(eye.r))]
        bmesh.ops.delete(part, geom=cut, context="VERTS")
        up = np.array((0, 1.0, 0)) - g * g[1]
        up /= np.linalg.norm(up)
        for v in part.verts:
            p = eye.c + eye.R @ (np.array(v.co) * eye.r)
            # lids: the top and bottom of the ball swell out a little and bake black from the high lids, so the open
            # eye is the almond between them instead of a round button
            k = abs(((p - eye.c) / np.linalg.norm(p - eye.c)) @ up)
            p = eye.c + (p - eye.c) * (1 + 0.1 * ck.il(0.45, 0.7, k))
            v.co = Vector(ck.u2b(p))
        me = bpy.data.meshes.new("eye_tmp")
        part.to_mesh(me)
        part.free()
        bm.from_mesh(me)
        bpy.data.meshes.remove(me)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)  # open at the back, but recalc works on the cap
    me = bpy.data.meshes.new("Deer_Eyes")
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new("Deer_Eyes", me)
    coll.objects.link(ob)
    for p in me.polygons:
        p.use_smooth = True
    # outward normals: Unity to Blender is a mirror, so check against the centre and flip if needed
    flip = 0
    for p in me.polygons:
        centre = np.array(p.center)
        eye_c = min((ck.u2b(e.c) for _, e, _ in EYES), key=lambda ec: np.linalg.norm(centre - ec))
        flip += 1 if np.dot(np.array(p.normal), centre - eye_c) < 0 else -1
    if flip > 0:
        bm = bmesh.new()
        bm.from_mesh(me)
        bmesh.ops.reverse_faces(bm, faces=bm.faces)
        bm.to_mesh(me)
        bm.free()
    return ob


def paint_high(cr, ob):
    P, N = ck.verts_unity(ob), ck.normals_unity(ob)
    col, paint, rough = cr.shape_colors(P)
    col = paint_coat(P, N, col, paint)
    col, rough = paint_eyes(cr, P, col, rough)
    idx, w = skin_weights(cr, P)
    F = flows(cr, P, N, idx, w)
    ck.set_point_attr(ob, "Col", np.c_[ck.srgb_to_linear(col), np.ones(len(P))], "FLOAT_COLOR")
    ck.set_point_attr(ob, "rough", rough, "FLOAT")
    head = np.where(idx == cr.order.index("Head"), w, 0).sum(axis=1)
    ck.set_point_attr(ob, "fur", np.clip((paint - 0.2) / 0.6, 0, 1) * (1 - 0.45 * head), "FLOAT")  # short hair on the face
    ck.set_point_attr(ob, "flow", ck.u2b(F), "FLOAT_VECTOR")


# ---------------------------------------------------------------- throat mane: real locks on the high model

def mane_mask(P, N):
    x, y, z = P.T
    along = ck.il(1.16, 1.26, y) * ck.il(1.50, 1.42, y) * ck.il(0.44, 0.52, z) * ck.il(0.78, 0.72, z)
    return along * ck.il(-0.1, 0.5, N @ THROAT_N)


def ear_mask(P, N):
    """Inside the ear cups, away from the rim and the base."""
    m = np.zeros(len(P))
    for ear in ("Ear_L", "Ear_R"):
        pos, R = EAR_FRAMES[ear]
        q = (P - pos) @ R
        r = np.sqrt((q[:, 0] / 0.044) ** 2 + ((q[:, 1] - 0.09) / 0.088) ** 2)
        # densest along the front edge of the cup and low in it, as on a deer
        edge = 0.5 + 0.5 * ck.il(0.0, 0.025, -np.sign(q[:, 0] * (1 if ear == "Ear_L" else -1)) * np.abs(q[:, 0]))
        low = ck.il(0.16, 0.06, q[:, 1])
        m = np.maximum(m, ck.il(0.9, 0.65, r) * ck.il(0.02, 0.04, q[:, 1]) * ck.il(0.2, 0.6, N @ R[:, 2])
                       * (q[:, 2] > -0.005) * np.maximum(edge, low))
    return m


def mane(cr, high, coll, name="Deer_ManeHigh", mask_fn=None, count=320, length=(0.03, 0.065), radius=0.0055,
         lean=(0, -1.0, -0.3), out=0.55, droop=0.3, tint=None, seed=5):
    """Locks of hair rooted on the high model where mask_fn(P, N) is high (throat mane; white hairs inside the ears),
    leaning along lean (Unity; None = up the ear the root is on), baked into the normal and colour maps."""
    rng = np.random.default_rng(seed)
    P, N = ck.verts_unity(high), ck.normals_unity(high)
    m = (mask_fn or mane_mask)(P, N)
    cand = np.nonzero(m > 0.25)[0]
    pick = rng.choice(cand, size=min(count, len(cand)), replace=False, p=m[cand] / m[cand].sum())
    col, paint, _ = cr.shape_colors(P[pick])
    col = paint_coat(P[pick], N[pick], col, paint) if tint is None else np.tile(tint, (len(pick), 1))
    bm = bmesh.new()
    cols, flows_ = [], []
    for k, i in enumerate(pick):
        n = N[i]
        if lean is None:
            ear = min(EAR_FRAMES, key=lambda e: np.linalg.norm(P[i] - EAR_FRAMES[e][0]))
            base = EAR_FRAMES[ear][1] @ np.array((0, 1.0, 0))
        else:
            base = np.asarray(lean, float)
        d = base + n * (out + 0.3 * rng.random()) + rng.normal(0, 0.18, 3)
        d /= np.linalg.norm(d)
        size = (length[0] + (length[1] - length[0]) * rng.random()) * (0.6 + 0.4 * m[i])
        root = P[i] - n * 0.004
        mid = root + d * size * 0.5 + np.array((0, -1.0, 0)) * size * droop * 0.4
        tip = root + d * size + np.array((0, -1.0, 0)) * size * droop
        pts = ck.u2b(np.array([root, mid, tip]))
        pts, rad = ck.catmull(pts, [radius, radius * 0.64, radius * 0.15], 3)
        t, tn = ck.tube_bm(bm, pts, rad, 5)
        for tv in t:
            cols.append(col[k] * (0.92 + 0.22 * tv))  # lighter tips
        flows_ += tn
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    for p in me.polygons:
        p.use_smooth = True
    c = np.array(cols)
    ck.set_point_attr(ob, "Col", np.c_[ck.srgb_to_linear(c), np.ones(len(c))], "FLOAT_COLOR")
    ck.set_point_attr(ob, "rough", np.full(len(c), 0.85), "FLOAT")
    ck.set_point_attr(ob, "fur", np.full(len(c), 0.6), "FLOAT")
    ck.set_point_attr(ob, "flow", np.array(flows_), "FLOAT_VECTOR")
    return ob


# ---------------------------------------------------------------- antlers (rigid on the head)

def antler_paths(s):
    beam = ([(s * 0.038, 0.05, -0.004), (s * 0.052, 0.10, -0.014), (s * 0.08, 0.15, -0.035), (s * 0.125, 0.23, -0.075),
             (s * 0.17, 0.32, -0.10), (s * 0.195, 0.41, -0.09), (s * 0.19, 0.49, -0.05), (s * 0.165, 0.55, 0.0)],
            [0.021, 0.024, 0.017, 0.015, 0.013, 0.011, 0.009, 0.003])
    brow = ([(s * 0.078, 0.145, -0.036), (s * 0.085, 0.17, 0.02), (s * 0.09, 0.19, 0.08), (s * 0.085, 0.235, 0.13), (s * 0.08, 0.26, 0.15)],
            [0.013, 0.011, 0.008, 0.005, 0.002])
    trez = ([(s * 0.122, 0.225, -0.077), (s * 0.135, 0.26, -0.02), (s * 0.14, 0.30, 0.04), (s * 0.138, 0.32, 0.06)],
            [0.011, 0.009, 0.005, 0.002])
    crown = ([(s * 0.194, 0.405, -0.092), (s * 0.215, 0.46, -0.13), (s * 0.225, 0.52, -0.15), (s * 0.226, 0.545, -0.155)],
             [0.009, 0.007, 0.004, 0.002])
    return [beam, brow, trez, crown]


def antlers(cr, name, coll, high):
    bm = bmesh.new()
    ts, tans, base_r = [], [], []
    for s in (-1, 1):
        for j, (pts, rad) in enumerate(antler_paths(s)):
            P = ck.u2b(np.array([cr.to_root("Head", p) for p in pts]))
            per = (8 if high else (2 if j == 0 else 1))
            sides = (16 if high else (6 if j == 0 else 5))
            P, R = ck.catmull(P, rad, per)
            if high:
                def bump(p, d, t):
                    return float((ck.noise(np.asarray(p) * 160 + d * 2.0) - 0.5) * 0.5 * (1 - t) ** 1.5)
            else:
                bump = None
            t, tn = ck.tube_bm(bm, P, R, sides, bump)
            ts += [0.35 + 0.65 * v if j else v for v in t]  # tines start part way up the colour ramp
            tans += tn
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    for p in me.polygons:
        p.use_smooth = True
    if high:
        t = np.array(ts)
        col = ck.mix(np.tile(ANTLER_BASE, (len(t), 1)), ANTLER_TIP, ck.il(0.25, 0.95, t) ** 0.8)
        ck.set_point_attr(ob, "Col", np.c_[ck.srgb_to_linear(col), np.ones(len(t))], "FLOAT_COLOR")
        ck.set_point_attr(ob, "rough", 0.62 - 0.12 * t, "FLOAT")
        ck.set_point_attr(ob, "fur", 0.55 * (1 - t * 0.6), "FLOAT")
        ck.set_point_attr(ob, "flow", np.array(tans), "FLOAT_VECTOR")
    return ob


# ---------------------------------------------------------------- pipeline

def head_weight(cr, P):
    """1 on the head (ears included), fading to 0 down the upper neck."""
    hp = cr.bones["Head"][0]
    return ck.il(0.26, 0.16, np.linalg.norm(P - (hp + np.array((0, -0.02, 0.06))), axis=1))


def smooth_region(ob, mask, iterations=2, factor=0.5):
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    bm.verts.ensure_lookup_table()
    verts = [bm.verts[i] for i in np.nonzero(mask)[0]]
    for _ in range(iterations):
        bmesh.ops.smooth_vert(bm, verts=verts, factor=factor, use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.to_mesh(ob.data)
    bm.free()


def head_tris(cr, ob):
    P = ck.verts_unity(ob)
    on = head_weight(cr, P) > 0.5
    return sum(1 for p in ob.data.polygons if all(on[v] for v in p.vertices))


def head_texels(cr, ob, scale):
    """Scales the head about its centre (smooth falloff down the neck): unwrapping it so gives it more of the atlas.
    Returns the original coordinates to put back."""
    me = ob.data
    saved = np.zeros(len(me.vertices) * 3)
    me.vertices.foreach_get("co", saved)
    co = saved.reshape(-1, 3)
    w = head_weight(cr, ck.b2u(co))
    c = ck.u2b(cr.bones["Head"][0] + np.array((0, -0.02, 0.06)))
    co = c + (co - c) * (1 + (scale - 1) * w)[:, None]
    me.vertices.foreach_set("co", co.ravel())
    me.update()
    return saved


def grid_bounds(cr, pad):
    lo, hi = np.full(3, 1e9), np.full(3, -1e9)
    for s in cr.unions:
        b = ck.u2b(s.bc)
        lo, hi = np.minimum(lo, b - s.br - s.k), np.maximum(hi, b + s.br + s.k)
    return lo - pad, hi + pad


def main():
    t0 = time.time()
    ck.wipe()
    high_c, game_c = ck.collection("High"), ck.collection("Game")
    cr = build()
    lo, hi = grid_bounds(cr, 0.02)

    F = cr.field(H_HIGH, lo, hi, carve=True)
    print(f"FIELD high {F.shape} in {time.time() - t0:.0f} s")
    high = ck.mesh_from_field(F, lo, H_HIGH, "Deer_High", high_c)
    del F
    paint_high(cr, high)
    print(f"HIGH {len(high.data.vertices)} verts, {ck.tri_count(high)} tris, {time.time() - t0:.0f} s")
    ant_high = antlers(cr, "Deer_AntlersHigh", high_c, True)
    mane_high = mane(cr, high, high_c)
    ear_hair = mane(cr, high, high_c, "Deer_EarHairHigh", ear_mask, count=600, length=(0.012, 0.024), radius=0.0015,
                    lean=None, out=0.3, droop=0.03, tint=np.array((0.72, 0.67, 0.59)), seed=9)
    mat_high = ck.high_material()
    for o in (high, ant_high, mane_high, ear_hair):
        o.data.materials.append(mat_high)

    # light game mesh: the field without the cuts (they live in the normal map), a little proud of the high
    # the eyes, nostrils and mouth are cut in it too (the ear cups are not); the head keeps more triangles
    F = cr.field(H_LOW, lo, hi, carve=True, inflate=0.0015, low=True)
    low = ck.mesh_from_field(F, lo, H_LOW, "Deer_Body", game_c)
    del F
    ck.smooth_mesh(low, 1, 0.35)
    Pl = ck.verts_unity(low)
    muzzle = ck.il(0.07, 0.04, np.linalg.norm(Pl - (HEAD_POS + np.array((0, -0.06, 0.24))), axis=1))
    ck.decimate(low, LOW_TRIS, keep=head_weight(cr, Pl) + 0.6 * muzzle, keep_factor=HEAD_KEEP)  # the muzzle tip most
    # decimation folded a few slivers on the face (a dark scratch above the eye): relax the head a little
    smooth_region(low, head_weight(cr, ck.verts_unity(low)) > 0.3, iterations=3, factor=0.45)
    print(f"LOW head tris {head_tris(cr, low)} of {ck.tri_count(low)}")
    ant_low = antlers(cr, "Deer_Antlers", game_c, False)
    eye_low = eyeballs(cr, game_c)
    low_mat = bpy.data.materials.new("S_Fur")
    low_mat.use_nodes = True
    for o in (low, ant_low, eye_low):
        o.data.materials.append(low_mat)
    print(f"LOW body {ck.tri_count(low)} tris, antlers {ck.tri_count(ant_low)} tris")

    if STAGE == "geo":
        for o in (low, ant_low):
            o.hide_render = True
        bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "Deer_geo.blend"))
        return

    # distant meshes: reduced copies of the near ones
    far = low.copy()
    far.data = low.data.copy()
    game_c.objects.link(far)
    far.name = far.data.name = "Deer_Far"
    ck.decimate(far, FAR_TRIS)
    ant_far = ant_low.copy()
    ant_far.data = ant_low.data.copy()
    game_c.objects.link(ant_far)
    ant_far.name = ant_far.data.name = "Deer_AntlersFar"
    ck.decimate(ant_far, 120)

    # one atlas for all four; the distant meshes get their own small islands (unwrapped at FAR_UV scale, so they
    # take ~1/5 of the space) and are baked like the near ones, so no UV is smeared across a seam
    for o in (far, ant_far):
        o.data.transform(Matrix.Scale(FAR_UV, 4))
    saved = head_texels(cr, low, HEAD_TEXELS)  # the face takes more of the atlas: unwrapped enlarged, put back after
    for o in (ant_low, ant_far):  # thin antler tubes too, or the far mips bleed the neighbours into them
        o.data.transform(Matrix.Scale(ANTLER_TEXELS, 4))
    eye_low.data.transform(Matrix.Scale(EYE_TEXELS, 4))
    ck.smart_uv([low, ant_low, far, ant_far, eye_low], angle=66.0, margin=0.004)
    for o in (ant_low, ant_far):
        o.data.transform(Matrix.Scale(1 / ANTLER_TEXELS, 4))
    eye_low.data.transform(Matrix.Scale(1 / EYE_TEXELS, 4))
    low.data.vertices.foreach_set("co", saved)
    low.data.update()
    for o in (far, ant_far):
        o.data.transform(Matrix.Scale(1 / FAR_UV, 4))
    # baked apart (antlers 3 m up) so antler and head rays do not cross; near and far share the place
    apart = Matrix.Translation((0, 0, 3.0))
    bake_low = bpy.data.objects.new("Deer_BakeLow", bpy.data.meshes.new("Deer_BakeLow"))
    game_c.objects.link(bake_low)
    bm = bmesh.new()
    for o, moved in ((low, False), (far, False), (ant_low, True), (ant_far, True)):
        me = o.data.copy()
        if moved:
            me.transform(apart)
        bm.from_mesh(me)
        bpy.data.meshes.remove(me)
    bm.to_mesh(bake_low.data)
    bm.free()
    ant_high.location = Vector((0, 0, 3.0))
    for o in (low, ant_low, far, ant_far, eye_low):
        o.hide_render = True

    import bake_maps
    tex_dir = os.path.join(HERE, "textures")
    res = bake_maps.run(low=bake_low.name, high=[high.name, ant_high.name, mane_high.name, ear_hair.name],
                        maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.03, out=tex_dir, name=NAME, pack_orm=True)
    print("BAKE", res, f"{time.time() - t0:.0f} s")
    maps = res["maps"]
    # the antlers and the eyeballs again on their own with a thin cage: the 3 cm one (for the mane locks) is thicker
    # than a tine (its rays hit the neighbouring tines: dark/pale halves in the game) and reaches past the brow onto
    # the eye
    ant_bake = bpy.data.objects.new("Deer_BakeAntlers", bpy.data.meshes.new("Deer_BakeAntlers"))
    game_c.objects.link(ant_bake)
    bm = bmesh.new()
    for o, moved in ((ant_low, True), (ant_far, True), (eye_low, False)):
        me = o.data.copy()
        if moved:
            me.transform(apart)
        bm.from_mesh(me)
        bpy.data.meshes.remove(me)
    bm.to_mesh(ant_bake.data)
    bm.free()
    bake_low.hide_render = True
    tmp_dir = os.path.join(HERE, "textures", "_antlers")
    res2 = bake_maps.run(low=ant_bake.name, high=[ant_high.name, high.name], maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                         res=RES, samples=SAMPLES, margin_px=2, extrusion=0.006, out=tmp_dir, name="DeerAntlers", pack_orm=True)
    keys = ("basecolor", "normal", "orm", "ao", "roughness", "metallic")
    print("ANTLER BAKE", ck.overlay_maps(maps, res2["maps"], keys), "texels")
    for k in keys:
        os.remove(res2["maps"][k])
    os.rmdir(tmp_dir)
    bpy.data.objects.remove(ant_bake, do_unlink=True)
    ck.fill_gaps([maps[k] for k in ("basecolor", "normal", "orm", "ao", "roughness")], maps["basecolor"])
    bpy.data.objects.remove(bake_low, do_unlink=True)
    ant_high.location = Vector()
    ck.preview_material(low_mat, tex_dir, NAME)
    # the eyeballs join the body (one skinned mesh; their weights come from the eye shapes: the head)
    bm = bmesh.new()
    bm.from_mesh(low.data)
    bm.from_mesh(eye_low.data)
    bm.to_mesh(low.data)
    bm.free()
    bpy.data.objects.remove(eye_low, do_unlink=True)

    # rig: bones on the game's joints, weights as SdfCreature gives them
    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.3
    game_c.objects.link(root)
    rig = ck.build_armature(cr, game_c)
    rig.parent = root
    for ob in (low, far):
        idx, w = skin_weights(cr, ck.verts_unity(ob))
        ck.skin(ob, rig, idx, w, cr.order)
    for ob in (ant_low, ant_far):
        ck.rigid_skin(ob, rig, "Head")
    for ob in (low, ant_low):
        ob.hide_render = False
    for ob in (far, ant_far):
        ob.hide_render = True
    for o in (high, ant_high, mane_high, ear_hair):
        o.hide_set(True)
        o.hide_render = True

    print(f"STATS near_tris={ck.tri_count(low) + ck.tri_count(ant_low)} (body {ck.tri_count(low)}, antlers {ck.tri_count(ant_low)}) "
          f"far_tris={ck.tri_count(far) + ck.tri_count(ant_far)} high_tris={ck.tri_count(high) + ck.tri_count(ant_high)} "
          f"dims={tuple(round(v, 3) for v in low.dimensions)} {time.time() - t0:.0f} s")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv:
        ck.export(NAME, "Creatures")


if __name__ == "__main__":
    main()
