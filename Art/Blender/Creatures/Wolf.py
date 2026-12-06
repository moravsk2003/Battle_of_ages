"""Grey wolf for Battle of Ages (docs/MODELS.md), made in Blender like the deer (Deer.py).

Run headless (Blender 5.3):
  blender -b --factory-startup --python-exit-code 1 -P Art/Blender/Creatures/Wolf.py -- [--stage geo] [--res 2048]
      [--samples 32] [--no-export]
Writes Art/Blender/Creatures/Wolf.blend, textures/T_Wolf_{BC,N,AO,R,M,ORM}.png and Assets/Models/Creatures/Wolf.fbx
(copy T_Wolf_BC/N/ORM to Assets/Models/Creatures/Wolf_BaseColor/_Normal/_ORM.png).

Look: a Eurasian grey wolf as in the user's reference photo (grizzled coat, dark saddle, white cheeks and brow spots,
dark forehead line and tear lines, amber eyes), made aggressive by the face: heavy brows drawn down into a frown, narrow
slanted eyes, a bristling cheek ruff and hackles. The jaw is a real bone (Jaw, new to the rig): the mouth is a closed
slit over a pocket with fangs, incisors and cheek teeth, so the game can bare the teeth (snarl) and bite.
Joints and sizes are those of WolfModelBuilder.cs (PeacefulAnimalAI drives them): LegPivot_0..3 / Knee_0..3,
NeckPivot / Head / Jaw, Ear_L, Ear_R, TailPivot under Body.
--stage geo stops after the geometry (Wolf_geo.blend) for a quick look.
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
NAME = "Wolf"
H_HIGH, H_LOW = 0.004, 0.004  # the low grid finer than the deer's 7 mm: the mouth slit is ~8 mm
LOW_TRIS, FAR_TRIS = 3600, 560
HEAD_KEEP = 0.08
HEAD_TEXELS = 1.7
EYE_TEXELS = 4.0
TEETH_TEXELS = 3.0
FAR_UV = 0.45

# coat (sRGB): a grizzled Eurasian grey wolf
COAT = np.array((0.45, 0.44, 0.415))   # cooler, darker grey (in the game's light it read tan)
SADDLE = np.array((0.11, 0.10, 0.09))   # black-tipped guard hair of the back (the photo's wolf is near black there)
TAWNY = np.array((0.60, 0.53, 0.43))
PALE = np.array((0.86, 0.83, 0.77))
GREY = np.array((0.62, 0.60, 0.56))      # the lighter grey of the flanks and the throat collar
DARK = np.array((0.05, 0.045, 0.04))
CLAW = np.array((0.11, 0.10, 0.09))
INNER_EAR = np.array((0.78, 0.74, 0.68))
CREASE = np.array((0.05, 0.045, 0.04))
EYE = np.array((0.80, 0.58, 0.17))       # amber
IRIS = np.array((0.92, 0.7, 0.24))
PUPIL = np.array((0.01, 0.01, 0.01))
LID = np.array((0.035, 0.03, 0.028))     # black eyeliner
TOOTH = np.array((0.86, 0.82, 0.72))
GUM = np.array((0.30, 0.13, 0.13))
TONGUE = np.array((0.58, 0.27, 0.28))
PALATE = np.array((0.36, 0.17, 0.17))

# The frame of a real grey wolf (dimensions.com drawing, photos): front and hind paws ~0.6 m apart at a 0.8 m withers,
# the body ~1.07 x the withers long, the head close to the shoulders on a short thick neck. The code wolf's joints
# (legs 0.70 m apart, the nose 0.6 m ahead of the forelegs) made a long low dachshund of a wolf; WolfModelBuilder uses
# these for the Blender model and keeps the old ones for ANIMALS_CODE=1.
FRONT_PIVOT = np.array((0.085, 0.52, 0.24))
HIND_PIVOT = np.array((0.08, 0.56, -0.24))
HIND_KNEE = np.array((0.0, -0.36, -0.08))
NECK_BASE = np.array((0.0, 0.64, 0.33))
HEAD_POS = np.array((0.0, 0.79, 0.49))
TAIL_POS = np.array((0.0, 0.66, -0.38))
EAR_POS, EAR_EULER = np.array((0.058, 0.07, -0.015)), (-12.0, 14.0, -22.0)  # x and the y, z angles take the side's sign
# how the game carries the head (PeacefulAnimalAI adds it to the rest pose): low, a predator's
CARRIAGE = {"NeckPivot": (16.0, 0.0, 0.0), "Head": (8.0, 0.0, 0.0)}
NECK_DIR = (HEAD_POS - NECK_BASE) / np.linalg.norm(HEAD_POS - NECK_BASE)
JAW_POS = np.array((0.0, -0.040, 0.0))   # the hinge, head-local: in line with the mouth slit, behind the eye
# the mouth slit (head-local): a thin plate from the mouth corners to past the lips
# (wide enough to cut right through the lips at the sides: a narrower one left a skin across the open mouth)
SLIT_A, SLIT_B = np.array((0.0, -0.0353, 0.12)), np.array((0.0, -0.031, 0.250))
SLIT_RA, SLIT_RB, SLIT_SQ = 0.045, 0.034, 0.12  # the mouth corner under the front of the eye

EAR_FRAMES = {}  # ear joint -> (position, rotation of the ear's shapes), filled by build()
EAR_TILT = 4.0
TEETH = []       # (bone, root, tip, radius, flat) head-local, fitted inside the closed head by build()
EYES = []        # (side, eyeball shape, lid shapes, gaze)


def slit_y(z):
    """Height of the mouth slit (head-local) along z (extended straight past its ends)."""
    t = (z - SLIT_A[2]) / (SLIT_B[2] - SLIT_A[2])
    return SLIT_A[1] + (SLIT_B[1] - SLIT_A[1]) * t


def eye_frame(s):
    """Rotation (Unity euler) and matrix of the eye: facing forward and out like a predator's (~29 deg), its almond
    tilted up at the outer corner."""
    e = (0.0, s * 29.0, s * 15.0)
    return e, ck.euler(e)


def tuft(cr, bone, root, direction, length, ra, color, k=0.012, rb=0.0045):
    """A clump of fur as a tapering cone out of the body: the silhouette of the light mesh gets ragged edges (the
    locks of the high model only reach the textures)."""
    d = np.asarray(direction, float)
    d /= np.linalg.norm(d)
    root = np.asarray(root, float)
    return cr.cone(bone, root, root + d * length, ra, rb, color, k)


def build():
    cr = ck.Creature("Body")
    EYES.clear()
    rng = np.random.default_rng(3)
    B = "Body"
    E, C = cr.ellipsoid, cr.cone
    # ---- torso: a narrow deep chest (a keel from the front), tucked waist, sloping croup
    # the top line ~5 cm lower than the code wolf's (overlaid on the drawing its body was too deep)
    E(B, (0, 0.575, 0.19), (0.135, 0.19, 0.21), (0, 0, 0), COAT, 0.08)          # chest
    E(B, (0, 0.67, 0.14), (0.09, 0.075, 0.19), (-4, 0, 0), COAT, 0.08)          # withers
    E(B, (0, 0.47, 0.30), (0.09, 0.11, 0.09), (0, 0, 0), COAT, 0.07)            # brisket
    E(B, (0, 0.565, -0.05), (0.125, 0.15, 0.235), (0, 0, 0), COAT, 0.09)        # barrel (deeper belly: the overlay)
    E(B, (0, 0.595, -0.2), (0.105, 0.1, 0.14), (0, 0, 0), COAT, 0.08)           # loin (tucked)
    E(B, (0, 0.6, -0.295), (0.12, 0.13, 0.115), (0, 0, 0), COAT, 0.08)          # rump (its back at the drawing's)
    E(B, (0, 0.655, -0.315), (0.08, 0.055, 0.095), (12, 0, 0), COAT, 0.07)      # croup sloping to the tail
    for s in (-1, 1):
        E(B, (s * 0.092, 0.625, 0.215), (0.05, 0.125, 0.08), (-22, 0, 0), COAT, 0.06)  # shoulder blade
    # ---- legs: 0 front-left, 1 front-right, 2 hind-left, 3 hind-right
    for i in range(4):
        hind = i >= 2
        side = -1.0 if i % 2 == 0 else 1.0
        pv = HIND_PIVOT if hind else FRONT_PIVOT
        piv = cr.joint(f"LegPivot_{i}", B, (side * pv[0], pv[1], pv[2]))
        knee_pos = tuple(HIND_KNEE) if hind else (0, -0.32, 0)
        kn = cr.joint(f"Knee_{i}", piv, knee_pos)
        if hind:
            E(piv, (side * 0.02, -0.03, 0.0), (0.076, 0.18, 0.13), (12, 0, 0), COAT, 0.06)     # thigh
            E(piv, (0, -0.17, 0.06), (0.042, 0.05, 0.047), (0, 0, 0), COAT, 0.04)              # stifle
            C(piv, (0, -0.17, 0.035), knee_pos, 0.056, 0.027, COAT, 0.04, (0.78, 1, 1))        # gaskin
            C(piv, (0, -0.27, -0.065), np.add(knee_pos, (0, 0.02, -0.027)), 0.022, 0.013, COAT, 0.025)  # hamstring
            E(kn, (0, 0, -0.012), (0.024, 0.032, 0.032), (0, 0, 0), COAT, 0.02)                # hock
            E(piv, (side * 0.025, -0.1, -0.09), (0.05, 0.12, 0.06), (15, 0, 0), COAT, 0.04)    # "trousers": fuller back of the thigh
            lower(cr, kn, 0.03)
        else:
            E(piv, (side * 0.012, 0.0, -0.01), (0.06, 0.14, 0.09), (0, 0, 0), COAT, 0.05)      # upper arm
            E(piv, (0, -0.12, -0.05), (0.037, 0.042, 0.042), (0, 0, 0), COAT, 0.03)            # elbow
            C(piv, (0, -0.10, -0.018), knee_pos, 0.05, 0.029, COAT, 0.035, (0.8, 1, 1))        # forearm
            E(kn, (0, 0, 0.004), (0.026, 0.03, 0.029), (0, 0, 0), COAT, 0.015)                 # wrist
            lower(cr, kn, 0.02)

    # ---- neck: thick, the mane over the nape and withers raised (hackles), the throat ruff
    nk = cr.joint("NeckPivot", B, NECK_BASE)
    C(nk, (0, 0, 0), (0, 0.13, 0.17), 0.13, 0.095, COAT, 0.07, (0.85, 1, 1))
    E(nk, (0, 0.0, 0.07), (0.132, 0.15, 0.12), (-35, 0, 0), COAT, 0.06)           # ruff: the thick collar the head sits on
    E(nk, (0, -0.06, 0.10), (0.075, 0.08, 0.075), (0, 0, 0), COAT, 0.06)          # throat
    E(nk, (0, 0.15, 0.06), (0.085, 0.05, 0.14), (-25, 0, 0), COAT, 0.05)          # mane along the nape (a hump at the withers was too high)
    for s in (-1, 1):  # the collar flares out below the cheeks (the photos: no neck to be seen, only fur)
        E(nk, (s * 0.085, 0.07, 0.11), (0.06, 0.08, 0.07), (-20, 0, 0), COAT, 0.05)
    for j in range(7):  # its edge in soft clumps lying back
        t = j / 6
        p = np.array((0.0, 0.21, 0.15)) * (1 - t) + np.array((0.0, 0.12, -0.15)) * t
        for s in (-1, 1):
            q = p + np.array((s * (0.03 + 0.03 * rng.random()), -0.015 - 0.02 * rng.random(), 0.0))
            tuft(cr, nk, q, (s * 0.3, 0.45, -1), 0.03 + 0.012 * rng.random(), 0.03, COAT, k=0.02, rb=0.011)

    # ---- head: broad skull, a long straight muzzle, big nose; brows drawn down into a frown
    hd = cr.joint("Head", nk, HEAD_POS - NECK_BASE)
    E(hd, (0, 0.02, 0.0), (0.088, 0.071, 0.085), (0, 0, 0), COAT, 0.04)                      # cranium: broad, short behind the eyes
    E(hd, (0, 0.047, 0.055), (0.062, 0.036, 0.06), (12, 0, 0), COAT, 0.035)                  # forehead, flat and broad
    # muzzle tapering to a broad blunt end as wide as the nose (narrower, the nose sat on it like a ball on a stick)
    # deeper than a fox's (the photos: a wolf's muzzle is massive at the base)
    C(hd, (0, 0.002, 0.08), (0, -0.007, 0.232), 0.044, 0.023, COAT, 0.035, (0.86, 1, 1))
    E(hd, (0, -0.004, 0.1), (0.05, 0.037, 0.06), (0, 0, 0), COAT, 0.03)                      # its broad base: a wedge from above
    E(hd, (0, 0.004, 0.243), (0.019, 0.0125, 0.0115), (-20, 0, 0), DARK, 0.007, 0.0, rough=0.3)  # nose: wide, flat-fronted
    E(hd, (0, -0.013, 0.236), (0.019, 0.013, 0.014), (0, 0, 0), COAT, 0.012)                # upper lip under the nose
    for s in (-1, 1):
        E(hd, (s * 0.06, -0.01, 0.035), (0.032, 0.03, 0.06), (0, 0, 0), COAT, 0.03)         # cheekbone
        E(hd, (s * 0.074, -0.045, -0.03), (0.046, 0.056, 0.056), (0, 0, 0), COAT, 0.035)    # cheek ruff, behind and below the eye
        E(hd, (s * 0.019, -0.033, 0.192), (0.0135, 0.019, 0.046), (0, 0, 0), COAT, 0.012)   # upper lip (flews), over the fangs
        # brows: heavy, low over the eye and drawn down to the stop (a frown)
        E(hd, (s * 0.036, 0.047, 0.088), (0.03, 0.0125, 0.026), (-6, 0, s * 15), COAT, 0.02)
        for j in range(4):  # the cheek ruff flares out and down in soft clumps (the broad face of a wolf from the front)
            a = j / 3
            root = (s * (0.09 + 0.008 * rng.random()), -0.02 - 0.055 * a, 0.0 - 0.06 * a)
            tuft(cr, hd, root, (s * 1.0, -0.5 - 0.5 * a, -0.6), 0.03, 0.026, COAT, k=0.018, rb=0.01)
    # central frown crease between the brows, the stop below it
    cr.carve_cone(hd, (0, 0.072, 0.035), (0, 0.05, 0.1), 0.0035, 0.003, 0.006)
    for s in (-1, 1):
        cr.carve_ellipsoid(hd, (s * 0.044, 0.024, 0.097), (0.0155, 0.011, 0.014), (0, 0, s * 12), 0.006)  # eye socket
        cr.carve_cone(hd, (s * 0.011, 0.006, 0.256), (s * 0.019, -0.002, 0.252), 0.003, 0.0045, 0.002, CREASE)  # nostril
        cr.carve_cone(hd, (s * 0.019, -0.002, 0.252), (s * 0.02, -0.009, 0.246), 0.0045, 0.0025, 0.002, CREASE)
    cr.carve_cone(hd, (0, -0.006, 0.257), (0, -0.024, 0.25), 0.0018, 0.0018, 0.002, CREASE)  # groove under the nose

    # ---- jaw: on its own bone (snarl, bite); the slit between it and the muzzle is the closed mouth
    jw = cr.joint("Jaw", hd, JAW_POS)
    J = lambda p: np.asarray(p, float) - JAW_POS  # head-local to jaw-local
    C(jw, J((0, -0.056, 0.03)), J((0, -0.05, 0.212)), 0.036, 0.018, COAT, 0.03, (0.82, 1, 1))  # mandible, deep
    E(jw, J((0, -0.056, 0.205)), (0.017, 0.013, 0.026), (0, 0, 0), COAT, 0.015)               # chin
    for s in (-1, 1):
        E(jw, J((s * 0.021, -0.05, 0.11)), (0.015, 0.02, 0.06), (0, 0, 0), COAT, 0.02)        # lower lip and jaw side
    # the mouth: a sharp-edged cut (a soft one rounded the lips off and the closed teeth showed through them)
    cr.carve_cone(hd, SLIT_A, SLIT_B, SLIT_RA, SLIT_RB, 0.0006, None, (1, SLIT_SQ, 1))

    # ---- eyes (late: in their sockets after the carves), lids as thin black plates hugging them
    for s in (-1, 1):
        e, R = eye_frame(s)
        c = np.array((s * 0.042, 0.023, 0.094))
        cr.late_mode, cr.low_mode = True, False
        eye = E(hd, c, (0.0144, 0.0132, 0.014), e, EYE, 0.002, 0.0, rough=0.03)  # a little larger: they read as specks
        # lids: two round black shells a little larger than the ball, one shifted up and one down; the ball shows
        # only where neither covers it, a lens: the almond of a wolf's eye, narrowed (a frown, not a stare of fear)
        lids = [E(hd, c + R @ np.array((0.0, 0.0112, 0.0004)), (0.017, 0.0125, 0.0156), e, LID, 0.002, 0.0, rough=0.45),
                E(hd, c + R @ np.array((0.0, -0.0117, 0.0004)), (0.0166, 0.0118, 0.0153), e, LID, 0.002, 0.0, rough=0.45)]
        cr.late_mode, cr.low_mode = False, True
        EYES.append((s, eye, lids, R @ np.array((0, 0, 1.0))))

        ear = cr.joint("Ear_L" if s < 0 else "Ear_R", hd, (s * EAR_POS[0], EAR_POS[1], EAR_POS[2]),
                       (EAR_EULER[0], s * EAR_EULER[1], s * EAR_EULER[2]))
        # big, broad-based, set wide at the corners of the skull (photos), a rounded tip
        Rt = ck.euler((0, 0, -s * EAR_TILT))
        # (a narrow cone read as a cat's ear: broad, shorter, the tip rounded)
        C(ear, (0, 0.0, 0.0), Rt @ np.array((0, 0.108, 0.004)), 0.056, 0.017, COAT, 0.016, (1, 1, 0.46))
        E(ear, (0, 0.025, -0.004), (0.058, 0.035, 0.028), (0, 0, 0), COAT, 0.02)              # base, blended into the skull
        cr.low_mode = False
        cr.carve_cone(ear, Rt @ np.array((0, 0.03, 0.02)), Rt @ np.array((0, 0.094, 0.013)), 0.037, 0.011, 0.006,
                      INNER_EAR, (1, 1, 0.46))  # cup
        cr.low_mode = True
        pos, R = cr.bones[ear][:2]
        EAR_FRAMES[ear] = (pos, R @ Rt)
    TEETH[:] = fit_teeth(cr)
    CR[:] = [cr]

    # ---- tail: thick, bushy, hanging to the hocks, a dark tip
    tl = cr.joint("TailPivot", B, TAIL_POS)
    # hangs almost straight down by the hocks (it slanted back like a rudder)
    C(tl, (0, 0, 0), (0, -0.14, -0.045), 0.036, 0.05, COAT, 0.03)
    E(tl, (0, -0.22, -0.065), (0.048, 0.13, 0.05), (-10, 0, 0), COAT, 0.04)                  # the brush (twice the drawing's width at 6 cm)
    C(tl, (0, -0.30, -0.08), (0, -0.41, -0.095), 0.042, 0.018, COAT, 0.03)                   # tapering to a blunt tip
    return cr


def lower(cr, kn, f):
    """Pastern and a big compact paw (WolfModelBuilder.Lower, the paw larger): pad, four toes with dark claws."""
    C, E = cr.cone, cr.ellipsoid
    h = 0.20
    C(kn, (0, 0, 0), (0, -h + 0.035, f), 0.025, 0.023, COAT, 0.018, (0.9, 1, 1))          # pastern
    E(kn, (0, -h + 0.024, f + 0.02), (0.034, 0.024, 0.046), (0, 0, 0), COAT, 0.016)        # paw
    for t in range(4):
        x, z = (t - 1.5) * 0.0175, f + 0.056 - abs(t - 1.5) * 0.013
        E(kn, (x, -h + 0.015, z), (0.012, 0.014, 0.015), (0, 0, 0), COAT, 0.008)           # toe
        C(kn, (x, -h + 0.014, z + 0.009), (x, -h + 0.002, z + 0.024), 0.0055, 0.0016, CLAW, 0.002, paint=0.0, rough=0.4)
        if t < 3:  # the split between this toe and the next
            xs = x + 0.00875
            cr.carve_cone(kn, (xs, -h + 0.02, z + 0.002), (xs, -h + 0.008, z + 0.012), 0.002, 0.002, 0.002)
    E(kn, (0, -h + 0.006, f + 0.014), (0.024, 0.006, 0.024), (0, 0, 0), DARK, 0.006, 0.0, rough=0.6)  # pad


# ---------------------------------------------------------------- coat (rest pose, Unity VisualModel space)

def near(P, c, inner, outer):
    return ck.il(outer, inner, np.linalg.norm(P - np.asarray(c), axis=1))


def seg_dist(P, a, b):
    ab = b - a
    t = np.clip(((P - a) @ ab) / (ab @ ab), 0, 1)
    return np.linalg.norm(P - (a + t[:, None] * ab), axis=1)


def ear_local(P, ear):
    return (P - EAR_FRAMES[ear][0]) @ EAR_FRAMES[ear][1]


def ear_mask_flat(P):
    m = np.zeros(len(P))
    for ear in ("Ear_L", "Ear_R"):
        q = ear_local(P, ear)
        m = np.maximum(m, ck.il(-0.005, 0.02, q[:, 1]) * ck.il(0.06, 0.04, np.abs(q[:, 0])) * ck.il(0.04, 0.02, np.abs(q[:, 2])))
    return m


CR = []  # the creature of the last build() (mouth_inside needs its field)


def mouth_inside(P):
    """1 on the inside of the mouth (the pocket's roof and floor): near the slit and inside the head as it is closed
    (the field without its cuts), so the outer lips next to the slit are left out. Also returns the height off the
    slit (head-local)."""
    q = P - HEAD_POS
    d = q[:, 1] - slit_y(q[:, 2])
    along = ck.il(0.04, 0.07, q[:, 2]) * ck.il(0.3, 0.28, q[:, 2])
    inner = np.zeros(len(P))
    cand = (along > 0) & (np.abs(d) < 0.012) & (np.abs(q[:, 0]) < 0.07)
    if CR and cand.any():
        inner[cand] = ck.il(-0.0005, -0.0025, CR[0].field_at(P[cand], carve=False))
    return along * inner, d


def mouth_depth(P):
    """How deep under the closed lips a point is (the field without cuts, metres; 0 outside or away from the mouth)."""
    q = P - HEAD_POS
    d = q[:, 1] - slit_y(q[:, 2])
    out = np.zeros(len(P))
    cand = (q[:, 2] > 0.04) & (np.abs(d) < 0.012) & (np.abs(q[:, 0]) < 0.07)
    if CR and cand.any():
        out[cand] = np.maximum(-CR[0].field_at(P[cand], carve=False), 0)
    return out


def paint_coat(P, N, col0, paint):
    x, y, z = P.T
    nx, ny, nz = N.T
    ax = np.abs(x)
    q = P - HEAD_POS
    g = ck.noise(P * 9 + 2.3)
    pepper = ck.noise(P * 140) * 0.6 + ck.noise(P * 55) * 0.4   # grizzled: black- and white-tipped hairs, fine
    col = col0 * (0.88 + 0.22 * g)[:, None]
    torso = ((z > -0.5) & (z < 0.46)).astype(float)
    head = near(P, HEAD_POS + (0, -0.01, 0.06), 0.13, 0.2)

    # lighter grey lower flanks and sides of the neck; the dark saddle over the back, shoulders and nape
    col = ck.mix(col, GREY, torso * ck.il(0.66, 0.5, y) * ck.il(0.36, 0.46, y) * 0.45)
    saddle = ck.il(0.2, 0.85, ny) * ck.il(0.14, 0.03, ax) * ck.il(-0.5, -0.36, z) * ck.il(0.5, 0.3, z)
    saddle = np.maximum(saddle, ck.il(0.45, 0.62, y) * ck.il(0.0, 0.5, ny) * ck.il(-0.38, -0.17, z) * ck.il(0.3, 0.08, z) * 0.7)
    # the dark grizzle reaches well down the upper flanks and shoulders (the photo's wolf), fading to grey below
    saddle = np.maximum(saddle, ck.il(0.5, 0.68, y) * torso * ck.il(-0.3, 0.3, ny) * 0.55)
    nape = near(P, NECK_BASE + (0, 0.17, 0.1), 0.06, 0.2) * ck.il(-0.1, 0.6, ny)          # the mane: dark-tipped
    col = ck.mix(col, SADDLE, np.maximum(saddle, nape * 0.85) * (0.6 + 0.35 * pepper))
    # the dark band down the shoulder (Eurasian wolves) from the withers towards the elbow
    for s in (-1, 1):
        d = seg_dist(P, np.array((s * 0.1, 0.72, 0.17)), np.array((s * 0.12, 0.47, 0.26)))
        col = ck.mix(col, SADDLE * 1.3, ck.il(0.05, 0.015, d) * ck.il(0.03, 0.1, ax) * 0.45)

    # tawny-buff legs (outer) and the back of the ears, the nape behind the ears
    legs = ck.il(0.46, 0.26, y) * (1 - head)
    col = ck.mix(col, TAWNY, legs * 0.6)
    # the dark stripe down the front of the forelegs, from the elbow to the wrist
    fore = ((z > 0.12) & (z < 0.4)).astype(float)
    col = ck.mix(col, SADDLE * 1.2, fore * ck.il(0.42, 0.3, y) * ck.il(0.2, 0.24, y) * ck.il(0.55, 0.85, nz) * 0.6)
    col = ck.mix(col, PALE * 0.95, ck.il(0.1, 0.03, y) * 0.55)                                 # pale paws

    # pale undersides: belly, inner legs, throat and chest; a grey collar across the chest
    belly = ck.il(-0.2, -0.7, ny) * ck.il(0.5, 0.38, y) * torso
    inner = ck.il(0.15, 0.7, -np.sign(x) * nx) * ck.il(0.5, 0.36, y) * ck.il(0.06, 0.2, y)
    throat = near(P, (0, 0.6, 0.45), 0.07, 0.17) * ck.il(-0.1, 0.5, nz - ny * 0.5)
    col = ck.mix(col, PALE, np.maximum(np.maximum(belly * 0.85, inner * 0.7), throat * 0.8))
    collar = near(P, (0, 0.53, 0.40), 0.03, 0.07) * ck.il(0.2, 0.7, nz)
    col = ck.mix(col, GREY * 0.85, collar * 0.45)

    # ---- face (photo: white cheeks and lips, white brow spots, a dark forehead line and tear lines)
    col = ck.mix(col, COAT * 1.05, head * (1 - ear_mask_flat(P)) * 0.4)
    for s in (-1, 1):
        cheek = near(P, HEAD_POS + (s * 0.07, -0.035, 0.03), 0.035, 0.075) * ck.il(0.2, 0.6, s * nx)
        col = ck.mix(col, PALE, cheek * 0.85)
        brow = near(P, HEAD_POS + (s * 0.045, 0.047, 0.087), 0.008, 0.017) * ck.il(0.0, 0.5, ny + nz * 0.5)
        col = ck.mix(col, PALE, brow * 0.85)
        # tear line from the inner corner of the eye down the side of the muzzle
        a, b = HEAD_POS + np.array((s * 0.035, 0.016, 0.104)), HEAD_POS + np.array((s * 0.031, -0.004, 0.13))
        col = ck.mix(col, DARK * 2, ck.il(0.006, 0.0025, seg_dist(P, a, b)) * 0.75)
    lips = near(P, HEAD_POS + (0, -0.03, 0.17), 0.05, 0.09) * ck.il(0.6, -0.1, ny)  # white muzzle sides and lips (photos)
    chin = near(P, HEAD_POS + (0, -0.06, 0.18), 0.03, 0.07) * ck.il(-0.1, -0.5, ny)
    col = ck.mix(col, PALE, np.maximum(lips * 0.85, chin * 0.9))
    # the muzzle top grey-tawny, darker up the forehead in a line between the brows
    muzzle_top = near(P, HEAD_POS + (0, 0.02, 0.17), 0.04, 0.085) * ck.il(0.2, 0.7, ny)
    col = ck.mix(col, TAWNY * 0.82, muzzle_top * 0.65)
    line = ck.il(0.016, 0.004, np.abs(q[:, 0])) * ck.il(-0.01, 0.03, q[:, 2]) * ck.il(0.12, 0.08, q[:, 2]) * ck.il(0.2, 0.6, ny)
    col = ck.mix(col, SADDLE * 1.6, line * 0.4)
    # black lip line round the mouth, the corner, the dark nose pad
    md, dd = mouth_inside(P)
    edge = ck.il(0.0065, 0.0035, np.abs(dd))  # a thin black lip line (a 2 cm band read as a black smile)
    edge = edge * ck.il(0.06, 0.08, q[:, 2]) * ck.il(0.27, 0.255, q[:, 2]) * (1 - md)
    col = ck.mix(col, DARK * 1.4, edge * 0.85)
    pad = near(P, HEAD_POS + (0, 0.003, 0.246), 0.014, 0.02) * ck.il(-0.2, 0.3, nz + ny)
    col = ck.mix(col, DARK, pad * 0.85)
    # inside the mouth: black lips and gums along the edge (a wolf's are pigmented; the bake also reaches a little in
    # past the closed lips), pink palate and tongue only deeper in
    deep = ck.il(0.004, 0.009, mouth_depth(P))
    col = ck.mix(col, DARK * 1.3, md)
    col = ck.mix(col, np.where((dd > 0)[:, None], PALATE, TONGUE), md * deep)

    # ears: grey-tawny backs with a dark rim, pale inside
    for ear in ("Ear_L", "Ear_R"):
        el = ear_local(P, ear)
        on = ck.il(-0.004, 0.012, el[:, 1]) * ck.il(0.055, 0.04, np.abs(el[:, 0]))
        back = on * ck.il(0.0, -0.01, el[:, 2])
        col = ck.mix(col, TAWNY * 0.9, back * 0.6)
        w = 0.042 * (1 - np.clip(el[:, 1] / 0.118, 0, 1)) + 0.006
        rim = on * ck.il(0.7, 0.95, np.abs(el[:, 0]) / w) * ck.il(0.04, 0.07, el[:, 1])
        col = ck.mix(col, DARK * 2, rim * 0.7)
        tip = on * ck.il(0.095, 0.112, el[:, 1])
        col = ck.mix(col, DARK * 2.2, tip * 0.6)

    # tail: dark tip, a dark spot on top near the root (the violet gland), dark along the top
    tq = P - TAIL_POS
    tail = tail_mask(P, N)
    col = ck.mix(col, SADDLE, tail * ck.il(-0.2, 0.4, -nz * 0.6 + ny) * 0.6)
    col = ck.mix(col, DARK * 1.6, ck.il(-0.31, -0.37, tq[:, 1]) * tail * 0.85)
    col = ck.mix(col, DARK * 1.5, near(P, TAIL_POS + (0, -0.06, -0.06), 0.01, 0.03) * ck.il(0.0, 0.5, -nz) * 0.6)

    # pepper and salt: grizzle all over the coat (less on the face and legs)
    gr = (1 - 0.5 * legs) * (1 - 0.6 * head)
    col = ck.mix(col, DARK * 1.5, ck.il(0.62, 0.9, pepper) * 0.35 * gr)
    col = ck.mix(col, PALE, ck.il(0.32, 0.08, pepper) * 0.22 * gr)
    return col0 + (col - col0) * paint[:, None]


FLOWS = {"Body": (0, -0.35, -1), "NeckPivot": (0, -0.45, -1), "Head": (0, 0.2, -1), "Jaw": (0, -0.3, -1),
         "TailPivot": (0, -1, -0.35)}


def flows(cr, P, N, idx, w):
    F = np.zeros_like(P)
    for b, name in enumerate(cr.order):
        if name.startswith(("LegPivot", "Knee")):
            f = np.array((0, -1.0, -0.1))
        elif name.startswith("Ear"):
            f = cr.bones[name][1] @ np.array((0, 1.0, 0))
        else:
            f = np.asarray(FLOWS.get(name, (0, -1, 0)), float)
        f = f / np.linalg.norm(f)
        wb = np.where(idx == b, w, 0).sum(axis=1)
        F += wb[:, None] * f[None, :]
    # the cheek ruff sweeps out and back from the face
    q = P - HEAD_POS
    ch = near(P, HEAD_POS + (0, -0.03, 0.0), 0.06, 0.11) * ck.il(0.04, 0.07, np.abs(q[:, 0]))
    F += ch[:, None] * np.c_[np.sign(q[:, 0]) * 0.8, -0.5 * np.ones(len(P)), -0.6 * np.ones(len(P))]
    F -= N * (F * N).sum(axis=1, keepdims=True)
    F /= np.maximum(np.linalg.norm(F, axis=1, keepdims=True), 1e-6)
    return F


def jaw_share(P):
    """How much of the head's share of a vertex goes to the jaw: all below the mouth slit and none above it, with a
    sharp border along the lips and a soft one behind the mouth corner (the cheek stretches as the mouth opens)."""
    q = P - HEAD_POS
    d = q[:, 1] - slit_y(q[:, 2])
    w = 0.0025 + 0.03 * ck.il(0.085, 0.02, q[:, 2])
    f = np.clip(0.5 - d / (2 * w), 0, 1)
    f = f * f * (3 - 2 * f)
    # not the throat: the share fades out below the underside of the jaw (it stretched down to the chest)
    under = -0.086 + 0.022 * np.clip((q[:, 2] - 0.03) / 0.18, 0, 1)
    return f * ck.il(-0.03, 0.035, q[:, 2]) * ck.il(under - 0.014, under - 0.002, q[:, 1])


def close_mouth(ob, n=None):
    """Closes the mouth slit of a game mesh: the lips (and the pocket's roof and floor) are pulled together to ~1 mm,
    so the closed mouth is a thin line, not an 8 mm gap with the teeth in it. Done after the bake and the skin
    weights (both need the open slit); the teeth then sit inside the opposite jaw, hidden until it drops."""
    me = ob.data
    co = np.zeros(len(me.vertices) * 3)
    me.vertices.foreach_get("co", co)
    P = ck.b2u(co.reshape(-1, 3))
    q = P - HEAD_POS
    d = q[:, 1] - slit_y(q[:, 2])
    t = np.clip((q[:, 2] - SLIT_A[2]) / (SLIT_B[2] - SLIT_A[2]), 0, 1)
    half = SLIT_RA + (SLIT_RB - SLIT_RA) * t
    gh = half * SLIT_SQ * np.sqrt(np.clip(1 - (q[:, 0] / half) ** 2, 0.05, 1))  # the slit is a round-edged plate
    keep = -0.0004  # the lips cross a little: a 1 mm gap still showed the teeth behind it from the side
    a = np.abs(d)
    shift = np.where(a <= gh, a - a * keep / np.maximum(gh, 1e-6), (gh - keep) * ck.il(gh + 0.015, gh, a))
    zone = ck.il(0.045, 0.075, q[:, 2]) * ck.il(0.3, 0.28, q[:, 2]) * ck.il(half * 1.3, half * 1.0, np.abs(q[:, 0]))
    if n is not None:
        zone[n:] = 0  # the eyeballs and teeth joined after the body stay as they are
    P[:, 1] -= np.sign(d) * shift * zone
    me.vertices.foreach_set("co", ck.u2b(P).ravel())
    me.update()


def skin_weights(cr, P):
    """SdfCreature's weights, then: the neck blended into the body over ~30 cm (as the deer), the head's share split
    between Head and Jaw by the mouth slit."""
    idx, w = chunked(lambda Q: cr.weights(Q), P)
    n = len(P)
    dense = np.zeros((n, len(cr.order)))
    for j in range(idx.shape[1]):
        dense[np.arange(n), idx[:, j]] += w[:, j]
    b, k = cr.order.index("Body"), cr.order.index("NeckPivot")
    d = P - NECK_BASE
    s = d @ NECK_DIR
    perp = np.linalg.norm(d - s[:, None] * NECK_DIR, axis=1)
    f = ck.il(-0.1, 0.16, s)
    f = f * f * (3 - 2 * f) * (1 - ck.il(0.17, 0.27, perp))
    zone = (s > -0.12) & (perp < 0.28)
    m = dense[:, b] + dense[:, k]
    dense[zone, k] = m[zone] * f[zone]
    dense[zone, b] = m[zone] * (1 - f[zone])
    h, jj = cr.order.index("Head"), cr.order.index("Jaw")
    m = dense[:, h] + dense[:, jj]
    js = jaw_share(P)
    dense[:, jj] = m * js
    dense[:, h] = m * (1 - js)
    idx = np.argsort(-dense, axis=1)[:, :4]
    w = np.take_along_axis(dense, idx, axis=1)
    w[w < 0.02] = 0
    w /= w.sum(axis=1, keepdims=True)
    return idx, w


def paint_eyes(cr, P, col, rough):
    """Amber iris darkening to a black rim, a round pupil, black lids round the almond."""
    for s, eye, lids, g in EYES:
        d_eye = np.abs(cr.distance(eye, P[:, 0], P[:, 1], P[:, 2]))
        d_lid = np.min([np.abs(cr.distance(l, P[:, 0], P[:, 1], P[:, 2])) for l in lids], axis=0)
        on = (d_eye < 0.0015) & (d_eye < d_lid - 0.0003)
        q = P - eye.c
        q /= np.maximum(np.linalg.norm(q, axis=1, keepdims=True), 1e-9)
        along = q @ g
        iris = ck.mix(np.tile(IRIS, (len(P), 1)), IRIS * 0.55, ck.il(0.92, 0.7, along))        # deeper amber out
        iris = ck.mix(iris, np.array((0.95, 0.78, 0.35)), ck.il(0.93, 0.98, along) * 0.5)      # golden round the pupil
        iris = iris * (0.82 + 0.36 * ck.noise(q * 70))[:, None]
        iris = ck.mix(iris, DARK, ck.il(0.62, 0.5, along))                                     # dark limbal ring
        iris[along > 0.968] = PUPIL
        col[on] = iris[on]
        rough[on] = 0.03
        rim = (~on) & (d_eye < 0.005)
        col[rim] = ck.mix(col[rim], LID, ck.il(0.005, 0.0015, d_eye[rim]) * 0.95)
    return col, rough


def eye_color(s, eye, P):
    """sRGB colour, roughness of the game eyeball at points P (Unity): an almond opening tilted with the eye, an amber
    iris with a dark limbal ring and a round black pupil inside it, black lids all round."""
    R = eye.R
    q = P - eye.c
    q /= np.maximum(np.linalg.norm(q, axis=1, keepdims=True), 1e-9)
    u, v, along = q @ R[:, 0], q @ R[:, 1], q @ R[:, 2]
    W0, H0 = 0.9, 0.4  # the almond: half-width and half-height (unit sphere), narrowed for the frown
    edge = H0 * np.clip(1 - (u / W0) ** 2, 0, 1) - np.abs(v)
    open_ = ck.il(-0.02, 0.04, edge) * (along > 0)
    r = np.sqrt(u ** 2 + v ** 2)
    iris = ck.mix(np.tile(np.array((0.97, 0.78, 0.33)), (len(P), 1)), IRIS, ck.il(0.26, 0.4, r))
    iris = ck.mix(iris, np.array((0.66, 0.42, 0.11)), ck.il(0.45, 0.58, r))
    iris = iris * (0.84 + 0.3 * ck.noise(q * 45))[:, None]
    iris = ck.mix(iris, np.array((0.13, 0.08, 0.04)), ck.il(0.57, 0.65, r))    # limbal ring, then dark sclera
    iris = ck.mix(iris, PUPIL, ck.il(0.215, 0.185, r))                          # round pupil
    col = ck.mix(np.tile(LID * 0.9, (len(P), 1)), iris, open_)
    rough = 0.45 + (0.04 - 0.45) * open_
    return col, rough


def paint_eye_texels(eye_ob, maps):
    """Writes the eyes straight into the baked maps, texel by texel on the eyeballs' own UV islands (eye_color): the
    4 mm high model gives an eye only a few vertices across, and the baked almond came out ragged."""
    me = eye_ob.data
    uvl = me.uv_layers.active.data
    P = ck.verts_unity(eye_ob)
    imgs = {}
    for k in ("basecolor", "orm", "normal"):
        im = bpy.data.images.load(maps[k], check_existing=False)
        im.colorspace_settings.name = "Non-Color"  # raw (sRGB-encoded) values in and out
        w, h = im.size
        imgs[k] = (im, np.array(im.pixels[:], np.float32).reshape(h, w, 4))
    w, h = imgs["basecolor"][0].size
    for poly in me.polygons:
        vs = list(poly.vertices)
        ls = list(poly.loop_indices)
        for t in range(1, len(vs) - 1):  # fan of triangles
            tri = [0, t, t + 1]
            uv = np.array([uvl[ls[i]].uv[:] for i in tri]) * (w, h) - 0.5
            p3 = P[[vs[i] for i in tri]]
            lo_ = np.floor(uv.min(axis=0)).astype(int) - 2
            hi_ = np.ceil(uv.max(axis=0)).astype(int) + 2
            xs, ys = np.meshgrid(np.arange(max(lo_[0], 0), min(hi_[0], w - 1) + 1),
                                 np.arange(max(lo_[1], 0), min(hi_[1], h - 1) + 1))
            pix = np.c_[xs.ravel(), ys.ravel()].astype(float)
            m = np.c_[uv[1] - uv[0], uv[2] - uv[0]]
            if abs(np.linalg.det(m)) < 1e-9:
                continue
            ab = np.linalg.solve(m, (pix - uv[0]).T).T
            bary = np.c_[1 - ab.sum(axis=1), ab]
            ok = (bary > -0.12).all(axis=1)  # a pixel or two past the edges: no seam on the island border
            if not ok.any():
                continue
            pts = bary[ok] @ p3
            s = 1.0 if pts[:, 0].mean() > 0 else -1.0
            eye = next(e for ss, e, _, _ in EYES if ss == s)
            col, rough = eye_color(s, eye, pts)
            px, py = pix[ok, 0].astype(int), pix[ok, 1].astype(int)
            imgs["basecolor"][1][py, px, :3] = col
            imgs["orm"][1][py, px, :3] = np.c_[np.ones(len(rough)), rough, np.zeros(len(rough))]
            imgs["normal"][1][py, px, :3] = (0.5, 0.5, 1.0)
    for k, (im, px) in imgs.items():
        im.pixels.foreach_set(px.ravel())
        im.filepath_raw = maps[k]
        im.file_format = "PNG"
        im.save()
        bpy.data.images.remove(im)


def eyeballs(cr, coll):
    """The eyeballs of the game mesh: smooth spheres where the high model has its eyes, the lids swollen over the top
    and bottom so the bake gives the almond between them (Deer.eyeballs)."""
    bm = bmesh.new()
    for s, eye, lids, g in EYES:
        part = bmesh.new()
        bmesh.ops.create_uvsphere(part, u_segments=14, v_segments=9, radius=1.0)
        cut = [v for v in part.verts if (eye.R @ (np.array(v.co) * eye.r)) @ g < -0.45 * float(min(eye.r))]
        bmesh.ops.delete(part, geom=cut, context="VERTS")
        up = eye.R @ np.array((0, 1.0, 0))
        for v in part.verts:
            p = eye.c + eye.R @ (np.array(v.co) * eye.r)
            k = abs(((p - eye.c) / np.linalg.norm(p - eye.c)) @ up)
            p = eye.c + (p - eye.c) * (1 + 0.16 * ck.il(0.3, 0.6, k))
            v.co = Vector(ck.u2b(p))
        me = bpy.data.meshes.new("eye_tmp")
        part.to_mesh(me)
        part.free()
        bm.from_mesh(me)
        bpy.data.meshes.remove(me)
    me = bpy.data.meshes.new("Wolf_Eyes")
    bm.to_mesh(me)
    bm.free()
    ob = bpy.data.objects.new("Wolf_Eyes", me)
    coll.objects.link(ob)
    for p in me.polygons:
        p.use_smooth = True
    outward(ob, [ck.u2b(e.c) for _, e, _, _ in EYES])
    return ob


def outward(ob, centres):
    """Flips the faces of ob if most face the nearest of the centres (Unity to Blender is a mirror)."""
    me = ob.data
    flip = 0
    for p in me.polygons:
        c = np.array(p.center)
        o = min(centres, key=lambda e: np.linalg.norm(c - e))
        flip += 1 if np.dot(np.array(p.normal), c - o) < 0 else -1
    if flip > 0:
        bm = bmesh.new()
        bm.from_mesh(me)
        bmesh.ops.reverse_faces(bm, faces=bm.faces)
        bm.to_mesh(me)
        bm.free()


# ---------------------------------------------------------------- teeth (rigid on Head and Jaw)

def tooth_list():
    """(bone, root, tip, radius, flat) head-local: fangs, incisors, premolars and the carnassial. Upper teeth hang
    from the muzzle into the slit and on into the closed jaw, lower ones rise into the muzzle: both hidden inside the
    head at rest, bared when the jaw drops."""
    T = []
    for s in (-1, 1):
        T.append(("Head", (s * 0.017, -0.012, 0.204), (s * 0.02, -0.05, 0.197), 0.0048, 1.0))      # upper fang
        T.append(("Jaw", (s * 0.012, -0.05, 0.214), (s * 0.0165, -0.021, 0.225), 0.0044, 1.0))     # lower fang
        for j, x in enumerate((0.004, 0.0085, 0.013)):  # upper incisors: short, they end at the closed lips
            z = 0.234 - 0.005 * j
            T.append(("Head", (s * x, -0.021, z), (s * x, slit_y(z) - 0.0008, z + 0.001), 0.0022 + 0.0004 * j, 0.55))
        for j, x in enumerate((0.005, 0.0095)):         # lower incisors
            z = 0.22 - 0.006 * j
            T.append(("Jaw", (s * x, -0.045, z), (s * x, slit_y(z) + 0.0008, z + 0.002), 0.002, 0.55))
        for z, h, r in ((0.165, 0.008, 0.0038), (0.118, 0.013, 0.0045)):                         # premolar, carnassial
            T.append(("Head", (s * 0.021, -0.024, z), (s * 0.022, -0.035 - h, z - 0.003), r, 0.45))
        for z, h, r in ((0.17, 0.008, 0.0036), (0.126, 0.011, 0.0042)):                          # lower cheek teeth
            T.append(("Jaw", (s * 0.019, -0.046, z), (s * 0.02, -0.035 + h - 0.006, z + 0.002), r, 0.45))
    return T


def fit_teeth(cr, margin=0.0022):
    """Moves each tooth in towards the middle of the mouth until it lies wholly inside the closed head (the field
    without its cuts: the mouth slit closed, as close_mouth leaves the game mesh), so no tip shows at rest."""
    out = []
    for b, root, tip, r, flat in tooth_list():
        a, c = np.asarray(root, float), np.asarray(tip, float)
        for step in range(40):
            t = np.linspace(0, 1, 9)[:, None]
            pts = a + (c - a) * t
            rad = np.interp(t[:, 0], [0, 0.4, 1], [r * 0.7, r, r * 0.12])
            f = cr.field_at(HEAD_POS + pts, carve=False)
            worst = np.max(f + rad + margin)
            if worst <= 0:
                break
            if step < 10:  # first a shorter crown, then inwards
                c = a + (c - a) * 0.972
                continue
            mid = (a + c) / 2
            goal = np.array((0.0, slit_y(mid[2]), mid[2] - 0.02))
            move = goal - mid
            move = move / np.linalg.norm(move) * 0.0008
            move[0] = -np.sign(mid[0]) * 0.0008 if abs(mid[0]) > 0.004 else 0.0
            a, c = a + move, c + move
        out.append((b, tuple(a), tuple(c), r, flat))
        if step:
            print(f"TOOTH {b} moved {np.linalg.norm(a - np.asarray(root)) * 1000:.1f} mm ({step} steps)")
    return out


def fit_teeth_mesh(low, margin=0.0012):
    """The teeth fitted again, inside the game mesh itself (the field without cuts is only near it: the decimated,
    smoothed lips are a millimetre or two off, and the tips showed along the closed lips). Tested against the mesh
    with its slit still open: the lips beside the teeth, not the roof and floor of the slit."""
    from mathutils.bvhtree import BVHTree
    # the inside of the slit (roof and floor) left out: the gums close over the roots, only the outer lips count
    inner = mouth_inside(ck.verts_unity(low))[0] > 0.2
    bm = bmesh.new()
    bm.from_mesh(low.data)
    bm.verts.ensure_lookup_table()
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if sum(inner[v.index] for v in f.verts) >= 2], context="FACES")
    bm.normal_update()
    bvh = BVHTree.FromBMesh(bm)
    out = []
    for b, root, tip, r, flat in TEETH:
        a, c = np.asarray(root, float), np.asarray(tip, float)
        if a[2] < 0.18:  # cheek teeth: deep in the cheek, and by the mouth corner the slit's walls fool the test
            out.append((b, root, tip, r, flat))
            continue
        for step in range(40):
            worst = -1.0
            for tt in np.linspace(0, 1, 9):
                p = a + (c - a) * tt
                ts = np.clip((p[2] - SLIT_A[2]) / (SLIT_B[2] - SLIT_A[2]), 0, 1)
                half = SLIT_RA + (SLIT_RB - SLIT_RA) * ts
                if abs(p[1] - slit_y(p[2])) < 1.3 * half * SLIT_SQ + 0.001:
                    continue  # in the slit itself (its walls by the lips face inwards; close_mouth shuts it)
                rad = np.interp(tt, [0, 0.4, 1], [r * 0.7, r, r * 0.12])
                pb = Vector(ck.u2b(HEAD_POS + p))
                loc, nrm, _, dist = bvh.find_nearest(pb)
                inside = (pb - loc).dot(nrm) < 0
                worst = max(worst, (rad + margin - dist) if inside else (rad + margin + dist))
            if worst <= 0:
                break
            if step < 10:  # first a shorter crown (the tip back towards the root, up to ~25 %)
                c = a + (c - a) * 0.972
                continue
            mid = (a + c) / 2
            move = np.array((-np.sign(mid[0]) * 0.0006 if abs(mid[0]) > 0.004 else 0.0, 0.0, -0.0003))
            a, c = a + move, c + move
        if step:
            print(f"TOOTH {b} {np.round(np.asarray(root) * 1000).astype(int)} moved {np.linalg.norm(a - np.asarray(root)) * 1000:.1f} mm more")
        out.append((b, tuple(a), tuple(c), r, flat))
    TEETH[:] = out
    bm.free()


def teeth(cr, name, coll, high):
    """Upper and lower teeth as two objects (rigid on Head and Jaw): tapering cones, flattened sideways for the
    incisors and cheek teeth."""
    out = {}
    for bone in ("Head", "Jaw"):
        bm = bmesh.new()
        ts = []
        for b, root, tip, r, flat in TEETH:
            if b != bone:
                continue
            a, c = np.asarray(root, float), np.asarray(tip, float)
            mid = a + (c - a) * 0.4
            P = ck.u2b(np.array([HEAD_POS + a, HEAD_POS + mid, HEAD_POS + c]))
            radii = [r * 0.7, r, r * 0.12]  # widest at the gum line
            if high:
                P, radii = ck.catmull(P, radii, 4)
            elif flat < 1.0:  # small teeth on the game mesh: one segment (root to tip), four sides
                P, radii = P[[0, 2]], [r, r * 0.15]
            sides = (12 if high else (6 if flat == 1.0 else 4))

            def squash(p, d, t, flat=flat, root=a):
                # flatten across the jaw line (x in Unity is -x in Blender): incisors and cheek teeth are blades
                lat = abs(d[0])
                return -(1 - flat) * lat * 0.8

            t, _ = ck.tube_bm(bm, np.array(P), np.array(radii), sides, squash)
            ts += t
        me = bpy.data.meshes.new(f"{name}{bone}")
        bm.to_mesh(me)
        bm.free()
        ob = bpy.data.objects.new(f"{name}{bone}", me)
        coll.objects.link(ob)
        for p in me.polygons:
            p.use_smooth = True
        if high:
            t = np.array(ts)
            col = ck.mix(np.tile(TOOTH * 0.8, (len(t), 1)), TOOTH, ck.il(0.0, 0.6, t))
            ck.set_point_attr(ob, "Col", np.c_[ck.srgb_to_linear(col), np.ones(len(t))], "FLOAT_COLOR")
            ck.set_point_attr(ob, "rough", np.full(len(t), 0.3), "FLOAT")
            ck.set_point_attr(ob, "fur", np.zeros(len(t)), "FLOAT")
            ck.set_point_attr(ob, "flow", np.tile((0, 0, 1.0), (len(t), 1)), "FLOAT_VECTOR")
        out[bone] = ob
    return out


# ---------------------------------------------------------------- high model: paint, locks

def chunked(fn, P, size=150000):
    """fn over P in chunks (the per-shape distance tables of ~250 shapes x 1M points do not fit in memory)."""
    parts = [fn(P[i:i + size]) for i in range(0, len(P), size)]
    return tuple(np.concatenate([p[k] for p in parts]) for k in range(len(parts[0])))


def paint_high(cr, ob):
    P, N = ck.verts_unity(ob), ck.normals_unity(ob)
    col, paint, rough = chunked(cr.shape_colors, P)
    col = paint_coat(P, N, col, paint)
    col, rough = paint_eyes(cr, P, col, rough)
    md, _ = mouth_inside(P)
    rough = rough + (0.35 - rough) * md                                       # wet inside the mouth
    idx, w = skin_weights(cr, P)
    F = flows(cr, P, N, idx, w)
    ck.set_point_attr(ob, "Col", np.c_[ck.srgb_to_linear(col), np.ones(len(P))], "FLOAT_COLOR")
    ck.set_point_attr(ob, "rough", rough, "FLOAT")
    head = np.where(idx == cr.order.index("Head"), w, 0).sum(axis=1)
    fur = np.clip((paint - 0.2) / 0.6, 0, 1) * (1 - 0.4 * head) * (1 - md)
    ck.set_point_attr(ob, "fur", fur, "FLOAT")
    ck.set_point_attr(ob, "flow", ck.u2b(F), "FLOAT_VECTOR")


def mane_mask(P, N):
    """The ruff: nape, withers and the sides of the neck (the hackles), the throat and chest."""
    q = P - NECK_BASE
    s = q @ NECK_DIR
    along = ck.il(-0.2, -0.05, s) * ck.il(0.3, 0.2, s)
    top = ck.il(-0.2, 0.4, N[:, 1])
    throat = near(P, (0, 0.58, 0.43), 0.05, 0.14) * ck.il(0.0, 0.5, N[:, 2])
    return np.maximum(along * top, throat * 0.8) * (1 - near(P, HEAD_POS, 0.1, 0.13))


def cheek_mask(P, N):
    """The cheeks behind the mouth, not down the neck (spread onto the neck, their white locks read as scratches)."""
    q = P - HEAD_POS
    return (near(P, HEAD_POS + (0, -0.04, 0.0), 0.08, 0.12) * ck.il(0.05, 0.08, np.abs(q[:, 0]))
            * ck.il(0.06, 0.02, q[:, 2]) * ck.il(-0.09, -0.05, q[:, 2]) * ck.il(-0.12, -0.08, q[:, 1]))


def tail_mask(P, N):
    tq = P - TAIL_POS
    # near the tail's axis (it hangs by the hocks: by depth alone the backs of the legs counted too)
    d = seg_dist(P, TAIL_POS, TAIL_POS + np.array((0, -0.41, -0.095)))
    return ck.il(0.085, 0.06, d) * ck.il(0.0, -0.05, tq[:, 1])


def trousers_mask(P, N):
    return ck.il(0.0, -0.6, N[:, 2]) * ck.il(0.58, 0.5, P[:, 1]) * ck.il(0.24, 0.32, P[:, 1]) * ck.il(-0.28, -0.36, P[:, 2]) * \
        ck.il(0.03, 0.06, np.abs(P[:, 0]))


def ear_mask(P, N):
    m = np.zeros(len(P))
    for ear in ("Ear_L", "Ear_R"):
        pos, R = EAR_FRAMES[ear]
        q = (P - pos) @ R
        w = 0.028 * (1 - np.clip((q[:, 1] - 0.01) / 0.095, 0, 1))
        m = np.maximum(m, ck.il(1.0, 0.6, np.abs(q[:, 0]) / np.maximum(w, 1e-4)) * ck.il(0.02, 0.035, q[:, 1])
                       * ck.il(0.1, 0.08, q[:, 1]) * ck.il(0.2, 0.6, N @ R[:, 2]) * (q[:, 2] > -0.004))
    return m


def locks(cr, high, coll, name, mask_fn, count, length, radius, lean, out=0.55, droop=0.3, tint=None, seed=5):
    """Locks of hair rooted on the high model where mask_fn(P, N) is high, leaning along lean(P, N) (Unity), baked into
    the normal and colour maps (Deer.mane, with the lean per root)."""
    rng = np.random.default_rng(seed)
    P, N = ck.verts_unity(high), ck.normals_unity(high)
    m = np.nan_to_num(np.asarray(mask_fn(P, N), np.float64))
    cand = np.nonzero(m > 0.25)[0]
    if len(cand) == 0:
        print(f"LOCKS {name}: no roots")
        return None
    pw = m[cand] / m[cand].sum()
    pick = rng.choice(cand, size=min(count, len(cand)), replace=False, p=pw / pw.sum())
    print(f"LOCKS {name}: {len(pick)} of {len(cand)} roots")
    col, paint, _ = cr.shape_colors(P[pick])
    col = paint_coat(P[pick], N[pick], col, paint) if tint is None else np.tile(tint, (len(pick), 1))
    base = lean(P[pick], N[pick])
    bm = bmesh.new()
    cols, flows_ = [], []
    for k, i in enumerate(pick):
        n = N[i]
        d = base[k] / np.linalg.norm(base[k]) + n * (out + 0.3 * rng.random()) + rng.normal(0, 0.18, 3)
        d /= np.linalg.norm(d)
        size = (length[0] + (length[1] - length[0]) * rng.random()) * (0.6 + 0.4 * m[i])
        root = P[i] - n * 0.004
        mid = root + d * size * 0.5 + np.array((0, -1.0, 0)) * size * droop * 0.4
        tip = root + d * size + np.array((0, -1.0, 0)) * size * droop
        pts = ck.u2b(np.array([root, mid, tip]))
        pts, rad = ck.catmull(pts, [radius, radius * 0.64, radius * 0.15], 3)
        t, tn = ck.tube_bm(bm, pts, rad, 5)
        dark_tip = 0.9 if tint is None and rng.random() < 0.3 else 1.0   # black-tipped guard hairs among them
        for tv in t:  # soft: the strong light-dark locks read as quills in the game
            cols.append(col[k] * (0.96 + 0.1 * tv) * (1 - (1 - dark_tip) * ck.il(0.5, 1.0, tv)))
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


def fur_tufts(cr, low, coll, seed=11):
    """Clumps of longer fur on the game mesh: flat four-sided blades lying back along the hair (mane, cheeks, throat,
    tail, the backs of the thighs, the belly fringe), so its outline is shaggy, not the smooth skin of a short-haired
    dog. Every vertex takes the atlas colour of the body at the clump's root and the body's normal at
    the root, so a clump is lit and coloured like the coat it grows from. Returns the object and, per vertex, the root
    (Unity) for its skin weights and the normal (Blender) for the custom normals."""
    from mathutils.bvhtree import BVHTree
    rng = np.random.default_rng(seed)
    me = low.data
    me.calc_loop_triangles()
    tri_v = np.array([t.vertices[:] for t in me.loop_triangles])
    tri_l = np.array([t.loops[:] for t in me.loop_triangles])
    uvs = np.zeros(len(me.loops) * 2)
    me.uv_layers.active.data.foreach_get("uv", uvs)
    uvs = uvs.reshape(-1, 2)
    P, N = ck.verts_unity(low), ck.normals_unity(low)
    Pb = ck.u2b(P)
    bvh = BVHTree.FromPolygons([Vector(p) for p in Pb], tri_v.tolist())
    A, Bv, Cv = P[tri_v[:, 0]], P[tri_v[:, 1]], P[tri_v[:, 2]]
    cen = (A + Bv + Cv) / 3
    cn = N[tri_v].mean(axis=1)
    cn /= np.maximum(np.linalg.norm(cn, axis=1, keepdims=True), 1e-9)
    area = 0.5 * np.linalg.norm(np.cross(Bv - A, Cv - A), axis=1)

    def uv_at(pb):
        loc, _, fi, _ = bvh.find_nearest(Vector(pb))
        a, b, c = (Pb[i] for i in tri_v[fi])
        v0, v1, v2 = b - a, c - a, np.array(loc) - a
        d00, d01, d11, d20, d21 = v0 @ v0, v0 @ v1, v1 @ v1, v2 @ v0, v2 @ v1
        den = d00 * d11 - d01 * d01 or 1e-12
        bv = (d11 * d20 - d01 * d21) / den
        bw = (d00 * d21 - d01 * d20) / den
        return uvs[tri_l[fi]].T @ np.array((1 - bv - bw, bv, bw))

    torso = lambda P_: ((P_[:, 2] > -0.22) & (P_[:, 2] < 0.22)).astype(float)
    regions = [  # mask, count, length, lean, out, width, droop
        (lambda P_, N_: mane_mask(P_, N_) * ck.il(-0.1, 0.5, N_[:, 1]), 75, (0.035, 0.055), (0, 0.35, -1), 0.2, 0.016, 0.1),  # the top only: on the neck sides they read as flakes
        (cheek_mask, 28, (0.025, 0.04), None, 0.25, 0.016, 0.15),
        (lambda P_, N_: near(P_, (0, 0.56, 0.41), 0.04, 0.13) * ck.il(-0.2, 0.4, N_[:, 2]), 20, (0.02, 0.034), (0, -1, 0.15), 0.12, 0.024, 0.1),  # short: long ones hung like icicles
        (tail_mask, 50, (0.03, 0.05), (0, -1, -0.35), 0.35, 0.02, 0.2),
        (trousers_mask, 26, (0.025, 0.04), (0, -1, -0.45), 0.3, 0.018, 0.25),
        (lambda P_, N_: ck.il(-0.3, -0.8, N_[:, 1]) * ck.il(0.5, 0.4, P_[:, 1]) * torso(P_), 14, (0.015, 0.028), (0, -1, -0.5), 0.1, 0.022, 0.1),
    ]
    verts, faces, roots, norms, uvv = [], [], [], [], []
    for mask, count, (l0, l1), lean, out, width, droop in regions:
        m = mask(cen, cn) * area
        if m.sum() <= 0:
            continue
        for ti in rng.choice(len(m), size=count, p=m / m.sum()):
            u, v = rng.random(2)
            if u + v > 1:
                u, v = 1 - u, 1 - v
            p = A[ti] + (Bv[ti] - A[ti]) * u + (Cv[ti] - A[ti]) * v
            n = cn[ti]
            ln = np.array((np.sign(p[0]) * 1.0, -0.6, -0.7)) if lean is None else np.asarray(lean, float)  # cheeks: out
            t = ln - n * (ln @ n)
            t /= max(np.linalg.norm(t), 1e-9)
            d = t + n * out + rng.normal(0, 0.15, 3)
            d /= np.linalg.norm(d)
            L = l0 + (l1 - l0) * rng.random()
            r = p - n * 0.004
            tip = r + d * L + np.array((0, -1.0, 0)) * L * droop
            side = np.cross(d, n)
            side /= max(np.linalg.norm(side), 1e-9)
            up = np.cross(side, d)
            w = width * (0.8 + 0.4 * rng.random())
            ring = [r + side * w / 2, r + up * w * 0.18, r - side * w / 2, r - up * w * 0.18]
            k = len(verts)
            verts += ring + [tip]
            axis = r + (tip - r) * 0.3
            for a, b in ((0, 1), (1, 2), (2, 3), (3, 0)):
                f = [k + a, k + b, k + 4]
                pa, pb_, pc = (ck.u2b(np.array(verts[i])) for i in f)
                fn = np.cross(pb_ - pa, pc - pa)
                if fn @ ((pa + pb_ + pc) / 3 - ck.u2b(axis)) < 0:
                    f = [f[0], f[2], f[1]]
                faces.append(f)
            roots += [p] * 5
            norms += [ck.u2b(n)] * 5
    vb = ck.u2b(np.array(verts))
    tm = bpy.data.meshes.new("Wolf_Tufts")
    tm.from_pydata([tuple(x) for x in vb], [], faces)
    uvl = tm.uv_layers.new(name=me.uv_layers.active.name)
    for poly in tm.polygons:
        for li in poly.loop_indices:
            uvl.data[li].uv = uv_at(ck.u2b(roots[tm.loops[li].vertex_index]))  # the root's texel: tips crossed UV seams
    for poly in tm.polygons:
        poly.use_smooth = True
    ob = bpy.data.objects.new("Wolf_Tufts", tm)
    coll.objects.link(ob)
    return ob, np.array(roots), np.array(norms)


def all_locks(cr, high, coll):
    def back_up(P, N):
        return np.tile((0, 0.35, -1.0), (len(P), 1))

    def cheek_out(P, N):
        q = P - HEAD_POS
        return np.c_[np.sign(q[:, 0]) * 1.0, -0.6 * np.ones(len(P)), -0.7 * np.ones(len(P))]

    def down_back(P, N):
        return np.tile((0, -1.0, -0.45), (len(P), 1))

    def tail_down(P, N):
        return np.tile((0, -1.0, -0.35), (len(P), 1))

    def ear_up(P, N):
        out = np.zeros_like(P)
        for i, p in enumerate(P):
            ear = min(EAR_FRAMES, key=lambda e: np.linalg.norm(p - EAR_FRAMES[e][0]))
            out[i] = EAR_FRAMES[ear][1] @ np.array((0, 1.0, 0.2))
        return out

    return [
        # thin, many, lying flat: thick ones baked into pale quills with dark shadows round them (seen in the game)
        locks(cr, high, coll, "Wolf_ManeHigh", mane_mask, 1800, (0.025, 0.05), 0.003, back_up, out=0.35, droop=0.15, seed=5),
        locks(cr, high, coll, "Wolf_CheekHigh", cheek_mask, 260, (0.025, 0.05), 0.0045, cheek_out, out=0.45, droop=0.2, seed=6),
        locks(cr, high, coll, "Wolf_TailHigh", tail_mask, 380, (0.03, 0.06), 0.006, tail_down, out=0.5, droop=0.3, seed=7),
        locks(cr, high, coll, "Wolf_TrousersHigh", trousers_mask, 220, (0.025, 0.05), 0.005, down_back, out=0.45, droop=0.4, seed=8),
        locks(cr, high, coll, "Wolf_EarHairHigh", ear_mask, 350, (0.012, 0.024), 0.0013, ear_up, out=0.35, droop=0.03,
              tint=np.array((0.74, 0.7, 0.64)), seed=9),
    ]


# ---------------------------------------------------------------- pipeline

def head_weight(cr, P):
    hp = cr.bones["Head"][0]
    return ck.il(0.24, 0.15, np.linalg.norm(P - (hp + np.array((0, -0.02, 0.07))), axis=1))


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
    me = ob.data
    saved = np.zeros(len(me.vertices) * 3)
    me.vertices.foreach_get("co", saved)
    co = saved.reshape(-1, 3)
    w = head_weight(cr, ck.b2u(co))
    c = ck.u2b(cr.bones["Head"][0] + np.array((0, -0.02, 0.07)))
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


def faces_where(ob, mask, name, coll):
    """A copy of ob holding only the faces whose vertices are all in mask (for a bake of their own)."""
    me = ob.data.copy()
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.verts.ensure_lookup_table()
    drop = [f for f in bm.faces if not all(mask[v.index] for v in f.verts)]
    bmesh.ops.delete(bm, geom=drop, context="FACES")
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new(name, me)
    coll.objects.link(o)
    return o


def main():
    t0 = time.time()
    ck.wipe()
    high_c, game_c = ck.collection("High"), ck.collection("Game")
    cr = build()
    lo, hi = grid_bounds(cr, 0.02)

    F = cr.field(H_HIGH, lo, hi, carve=True)
    print(f"FIELD high {F.shape} in {time.time() - t0:.0f} s")
    high = ck.mesh_from_field(F, lo, H_HIGH, "Wolf_High", high_c)
    del F
    paint_high(cr, high)
    print(f"HIGH {len(high.data.vertices)} verts, {ck.tri_count(high)} tris, {time.time() - t0:.0f} s")
    mat_high = ck.high_material()
    high.data.materials.append(mat_high)

    F = cr.field(H_LOW, lo, hi, carve=True, inflate=0.0008, low=True)
    low = ck.mesh_from_field(F, lo, H_LOW, "Wolf_Body", game_c)
    del F
    ck.smooth_mesh(low, 1, 0.3)
    fit_teeth_mesh(low, margin=0.0018)  # on the full mesh: the decimated one has slivers that fooled the test
    Pl = ck.verts_unity(low)
    muzzle = ck.il(0.07, 0.04, np.linalg.norm(Pl - (HEAD_POS + np.array((0, -0.02, 0.21))), axis=1))
    md, _ = mouth_inside(Pl)
    ck.decimate(low, LOW_TRIS, keep=head_weight(cr, Pl) + 0.6 * muzzle + 0.6 * md, keep_factor=HEAD_KEEP)
    smooth_region(low, (head_weight(cr, ck.verts_unity(low)) > 0.3) & (mouth_inside(ck.verts_unity(low))[0] < 0.05),
                  iterations=2, factor=0.4)
    print(f"LOW head tris {head_tris(cr, low)} of {ck.tri_count(low)}")
    teeth_high = teeth(cr, "Wolf_TeethHigh", high_c, True)
    for o in teeth_high.values():
        o.data.materials.append(mat_high)
    eye_low = eyeballs(cr, game_c)
    teeth_low = teeth(cr, "Wolf_Teeth", game_c, False)
    low_mat = bpy.data.materials.new("S_Fur")
    low_mat.use_nodes = True
    for o in [low, eye_low] + list(teeth_low.values()):
        o.data.materials.append(low_mat)
    print(f"LOW body {ck.tri_count(low)} tris, eyes {ck.tri_count(eye_low)}, teeth "
          f"{sum(ck.tri_count(o) for o in teeth_low.values())}")

    if STAGE == "geo":
        root = bpy.data.objects.new(NAME, None)
        game_c.objects.link(root)
        rig = ck.build_armature(cr, game_c)
        rig.parent = root
        bm = bmesh.new()
        n_body = len(low.data.vertices)
        faces = [len(o.data.polygons) for o in (low, eye_low)]
        for o in [low, eye_low, teeth_low["Head"], teeth_low["Jaw"]]:
            bm.from_mesh(o.data)
        bm.to_mesh(low.data)
        bm.free()
        # clay look: grey body, amber eyes, ivory teeth
        low.data.materials.clear()
        for nm, c in (("M_Clay", (0.22, 0.22, 0.22)), ("M_EyeClay", (0.6, 0.35, 0.05)), ("M_ToothClay", (0.85, 0.82, 0.72))):
            m = bpy.data.materials.new(nm)
            m.use_nodes = True
            b = next(n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
            b.inputs["Base Color"].default_value = (*c, 1)
            b.inputs["Roughness"].default_value = 0.55
            low.data.materials.append(m)
        mi = np.zeros(len(low.data.polygons), np.int32)
        mi[faces[0]:faces[0] + faces[1]] = 1
        mi[faces[0] + faces[1]:] = 2
        low.data.polygons.foreach_set("material_index", mi)
        idx, w = skin_weights(cr, ck.verts_unity(low))
        n_eye, n_up = len(eye_low.data.vertices), len(teeth_low["Head"].data.vertices)
        rigid(idx, w, cr, n_body, n_body + n_eye + n_up, "Head")
        rigid(idx, w, cr, n_body + n_eye + n_up, len(low.data.vertices), "Jaw")
        ck.skin(low, rig, idx, w, cr.order)
        close_mouth(low, n_body)
        for o in [eye_low] + list(teeth_low.values()):
            bpy.data.objects.remove(o, do_unlink=True)
        idx, w = skin_weights(cr, ck.verts_unity(high))
        ck.skin(high, rig, idx, w, cr.order)
        for o in teeth_high.values():
            bpy.data.objects.remove(o, do_unlink=True)
        bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, "Wolf_geo.blend"))
        print(f"GEO saved {time.time() - t0:.0f} s")
        return

    hair = [o for o in all_locks(cr, high, high_c) if o is not None]
    for o in hair:
        o.data.materials.append(mat_high)
    print(f"LOCKS {sum(len(o.data.polygons) for o in hair)} faces, {time.time() - t0:.0f} s")

    far = low.copy()
    far.data = low.data.copy()
    game_c.objects.link(far)
    far.name = far.data.name = "Wolf_Far"
    ck.decimate(far, FAR_TRIS)

    for o in (far,):
        o.data.transform(Matrix.Scale(FAR_UV, 4))
    saved = head_texels(cr, low, HEAD_TEXELS)
    eye_low.data.transform(Matrix.Scale(EYE_TEXELS, 4))
    for o in teeth_low.values():
        o.data.transform(Matrix.Scale(TEETH_TEXELS, 4))
    ck.smart_uv([low, far, eye_low] + list(teeth_low.values()), angle=66.0, margin=0.004)
    eye_low.data.transform(Matrix.Scale(1 / EYE_TEXELS, 4))
    for o in teeth_low.values():
        o.data.transform(Matrix.Scale(1 / TEETH_TEXELS, 4))
    low.data.vertices.foreach_set("co", saved)
    low.data.update()
    far.data.transform(Matrix.Scale(1 / FAR_UV, 4))

    # main bake: body and the distant mesh against the high body and its locks (3 cm cage); the teeth 3 m away
    apart = Matrix.Translation((0, 0, 3.0))
    bake_low = bpy.data.objects.new("Wolf_BakeLow", bpy.data.meshes.new("Wolf_BakeLow"))
    game_c.objects.link(bake_low)
    bm = bmesh.new()
    for o in (low, far):
        bm.from_mesh(o.data)
    bm.to_mesh(bake_low.data)
    bm.free()
    for o in [low, far, eye_low] + list(teeth_low.values()):
        o.hide_render = True
    import bake_maps
    tex_dir = os.path.join(HERE, "textures")
    keys = ("basecolor", "normal", "orm", "ao", "roughness", "metallic")
    res = bake_maps.run(low=bake_low.name, high=[high.name] + [o.name for o in hair],
                        maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                        res=RES, samples=SAMPLES, margin_px=16, extrusion=0.03, out=tex_dir, name=NAME, pack_orm=True)
    print("BAKE", res, f"{time.time() - t0:.0f} s")
    maps = res["maps"]
    bpy.data.objects.remove(bake_low, do_unlink=True)

    # fine bake: the eyeballs, the teeth (apart) and the inside of the mouth with thin cages (the 3 cm one crosses the
    # 8 mm slit and the lids)
    Pl = ck.verts_unity(low)
    inside = mouth_inside(Pl)[0] > 0.3
    mouth_low = faces_where(low, inside, "Wolf_BakeMouth", game_c)
    fine = bpy.data.objects.new("Wolf_BakeFine", bpy.data.meshes.new("Wolf_BakeFine"))
    game_c.objects.link(fine)
    bm = bmesh.new()
    for o, moved in [(eye_low, False), (mouth_low, False)] + [(o, True) for o in teeth_low.values()]:
        me = o.data.copy()
        if moved:
            me.transform(apart)
        bm.from_mesh(me)
        bpy.data.meshes.remove(me)
    bm.to_mesh(fine.data)
    bm.free()
    bpy.data.objects.remove(mouth_low, do_unlink=True)
    for o in teeth_high.values():
        o.location = Vector((0, 0, 3.0))
    tmp_dir = os.path.join(HERE, "textures", "_fine")
    res2 = bake_maps.run(low=fine.name, high=[high.name] + [o.name for o in teeth_high.values()],
                         maps=["normal", "ao", "basecolor", "roughness", "metallic"],
                         res=RES, samples=SAMPLES, margin_px=2, extrusion=0.0035, out=tmp_dir, name="WolfFine", pack_orm=True)
    print("FINE BAKE", ck.overlay_maps(maps, res2["maps"], keys), "texels")
    for k in keys:
        os.remove(res2["maps"][k])
    os.rmdir(tmp_dir)
    bpy.data.objects.remove(fine, do_unlink=True)
    paint_eye_texels(eye_low, maps)
    ck.fill_gaps([maps[k] for k in ("basecolor", "normal", "orm", "ao", "roughness")], maps["basecolor"])
    for o in teeth_high.values():
        o.location = Vector()
    ck.preview_material(low_mat, tex_dir, NAME)

    # one skinned near mesh: body, eyeballs (Head), teeth (Head / Jaw) and the fur clumps (weights of their roots)
    tufts, tuft_roots, tuft_normals = fur_tufts(cr, low, game_c)
    tufts.data.materials.append(low_mat)
    n_body = len(low.data.vertices)
    n_eye, n_up = len(eye_low.data.vertices), len(teeth_low["Head"].data.vertices)
    n_teeth = n_up + len(teeth_low["Jaw"].data.vertices)
    bm = bmesh.new()
    for o in [low, eye_low, teeth_low["Head"], teeth_low["Jaw"], tufts]:
        bm.from_mesh(o.data)
    bm.to_mesh(low.data)
    bm.free()
    for o in [eye_low, tufts] + list(teeth_low.values()):
        bpy.data.objects.remove(o, do_unlink=True)
    n_tuft0 = n_body + n_eye + n_teeth

    root = bpy.data.objects.new(NAME, None)
    root.empty_display_type, root.empty_display_size = "PLAIN_AXES", 0.3
    game_c.objects.link(root)
    rig = ck.build_armature(cr, game_c)
    rig.parent = root
    Pw = ck.verts_unity(low)
    Pw[n_tuft0:] = tuft_roots  # a clump moves with the skin it grows from
    idx, w = skin_weights(cr, Pw)
    rigid(idx, w, cr, n_body, n_body + n_eye + n_up, "Head")
    rigid(idx, w, cr, n_body + n_eye + n_up, n_tuft0, "Jaw")
    ck.skin(low, rig, idx, w, cr.order)
    idx, w = skin_weights(cr, ck.verts_unity(far))
    ck.skin(far, rig, idx, w, cr.order)
    close_mouth(low, n_body)
    close_mouth(far)
    # custom normals: the mesh's own everywhere, the clumps lit as the skin under them
    low.data.update()
    nrm = np.zeros(len(low.data.vertices) * 3)
    low.data.vertices.foreach_get("normal", nrm)
    nrm = nrm.reshape(-1, 3)
    nrm[n_tuft0:] = tuft_normals
    low.data.normals_split_custom_set_from_vertices([tuple(v) for v in nrm])
    print(f"TUFTS {len(tuft_roots) // 5} clumps, near mesh {ck.tri_count(low)} tris")
    low.hide_render = False
    far.hide_render = True
    for o in [high] + list(teeth_high.values()) + hair:
        o.hide_set(True)
        o.hide_render = True

    print(f"STATS near_tris={ck.tri_count(low)} far_tris={ck.tri_count(far)} high_tris={ck.tri_count(high)} "
          f"dims={tuple(round(v, 3) for v in low.dimensions)} {time.time() - t0:.0f} s")
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(HERE, f"{NAME}.blend"))
    if "--no-export" not in argv:
        ck.export(NAME, "Creatures")


def rigid(idx, w, cr, a, b, bone):
    """Vertices a..b-1 wholly on one bone."""
    idx[a:b] = 0
    w[a:b] = 0
    idx[a:b, 0] = cr.order.index(bone)
    w[a:b, 0] = 1.0


if __name__ == "__main__":
    main()
