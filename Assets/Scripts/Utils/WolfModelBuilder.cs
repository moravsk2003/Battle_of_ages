using UnityEngine;

namespace BattleOfAges.Utils
{
    /// <summary>
    /// Grey wolf (Canis lupus) sculpted with SdfCreature: deep narrow chest, tucked waist, long straight legs on
    /// compact four-toed paws, thick neck ruff, broad skull with a long muzzle and a black nose, amber eyes, upright
    /// pointed ears, a bushy tail hanging low. Coat: grizzled grey with a darker saddle and tail tip, tawny legs and ear
    /// backs, cream belly, throat, inner legs, cheeks and lips.
    /// Rig (animated by PeacefulAnimalAI): LegPivot_0..3 / Knee_0..3, NeckPivot / Head / Jaw, Ear_L, Ear_R, TailPivot.
    /// In the game the wolf is the Blender model on these joints (Art/Blender/Creatures/Wolf.py): its mouth opens on Jaw
    /// to bare the fangs when angry and to bite; the sculpted shapes below are the ANIMALS_CODE=1 fallback.
    /// </summary>
    public static class WolfModelBuilder
    {
        private static readonly Color Coat = new Color(0.46f, 0.43f, 0.39f);
        private static readonly Color Saddle = new Color(0.20f, 0.19f, 0.17f);
        private static readonly Color Tawny = new Color(0.56f, 0.46f, 0.34f);
        private static readonly Color Pale = new Color(0.82f, 0.78f, 0.70f);
        private static readonly Color Dark = new Color(0.07f, 0.065f, 0.06f);
        private static readonly Color Claw = new Color(0.13f, 0.12f, 0.11f);
        private static readonly Color Crease = new Color(0.06f, 0.05f, 0.05f);
        private static readonly Color InnerEar = new Color(0.62f, 0.56f, 0.50f);
        private static readonly Color Eye = new Color(0.62f, 0.42f, 0.10f);

        // Rest positions in VisualModel space (the coat masks use them)
        private static readonly Vector3 NeckBase = new Vector3(0f, 0.66f, 0.40f);
        private static readonly Vector3 HeadPos = new Vector3(0f, 0.80f, 0.67f);

        public static void Build(Transform root)
        {
            var sdf = new SdfCreature(root) { Paint = PaintCoat, AmbientOcclusion = 0.5f };
            // The Blender wolf stands on a real grey wolf's frame (Wolf.py: paws ~0.6 m apart at a 0.8 m withers, the head
            // close to the shoulders); the sculpted one below keeps its own longer frame (ANIMALS_CODE=1).
            ImportedModel imported = ImportedWolf();
            bool blender = imported != null;
            Vector3 neckBase = blender ? new Vector3(0f, 0.64f, 0.33f) : NeckBase;
            Vector3 headPos = blender ? new Vector3(0f, 0.79f, 0.49f) : HeadPos;

            // ---- torso (root bone): deep chest, tucked waist, a little lower over the croup
            sdf.Ellipsoid(root, new Vector3(0f, 0.58f, 0.22f), new Vector3(0.145f, 0.20f, 0.24f), Vector3.zero, Coat, 0.08f);              // chest
            sdf.Ellipsoid(root, new Vector3(0f, 0.72f, 0.16f), new Vector3(0.09f, 0.08f, 0.22f), new Vector3(-4f, 0f, 0f), Coat, 0.09f);   // withers
            sdf.Ellipsoid(root, new Vector3(0f, 0.47f, 0.32f), new Vector3(0.10f, 0.11f, 0.10f), Vector3.zero, Coat, 0.07f);               // brisket
            sdf.Ellipsoid(root, new Vector3(0f, 0.60f, -0.08f), new Vector3(0.13f, 0.145f, 0.28f), Vector3.zero, Coat, 0.09f);             // barrel
            sdf.Ellipsoid(root, new Vector3(0f, 0.62f, -0.30f), new Vector3(0.11f, 0.11f, 0.17f), Vector3.zero, Coat, 0.08f);              // loin (tucked)
            sdf.Ellipsoid(root, new Vector3(0f, 0.61f, -0.42f), new Vector3(0.125f, 0.14f, 0.15f), Vector3.zero, Coat, 0.08f);             // rump
            foreach (float s in new[] { -1f, 1f })
                sdf.Ellipsoid(root, new Vector3(s * 0.095f, 0.64f, 0.26f), new Vector3(0.05f, 0.13f, 0.09f), new Vector3(-22f, 0f, 0f), Coat, 0.06f); // shoulder blade

            // ---- legs: 0 front-left, 1 front-right, 2 hind-left, 3 hind-right
            for (int i = 0; i < 4; i++)
            {
                bool hind = i >= 2;
                float side = (i % 2 == 0) ? -1f : 1f;
                Vector3 pivotPos = hind
                    ? (blender ? new Vector3(side * 0.08f, 0.56f, -0.24f) : new Vector3(side * 0.085f, 0.56f, -0.40f))
                    : (blender ? new Vector3(side * 0.085f, 0.52f, 0.24f) : new Vector3(side * 0.09f, 0.52f, 0.30f));
                Transform pivot = Joint("LegPivot_" + i, root, pivotPos, Quaternion.identity);
                Vector3 kneePos = hind ? new Vector3(0f, -0.36f, blender ? -0.08f : -0.10f) : new Vector3(0f, -0.32f, 0f);
                Transform knee = Joint("Knee_" + i, pivot, kneePos, Quaternion.identity);

                if (hind)
                {
                    sdf.Ellipsoid(pivot, new Vector3(side * 0.015f, -0.03f, 0.0f), new Vector3(0.07f, 0.17f, 0.12f), new Vector3(12f, 0f, 0f), Coat, 0.06f); // thigh
                    sdf.Ellipsoid(pivot, new Vector3(0f, -0.17f, 0.06f), new Vector3(0.04f, 0.05f, 0.045f), Vector3.zero, Coat, 0.04f);                      // stifle
                    sdf.Cone(pivot, new Vector3(0f, -0.17f, 0.04f), kneePos, 0.05f, 0.024f, Coat, 0.04f, new Vector3(0.8f, 1f, 1f));                         // gaskin
                    sdf.Cone(pivot, new Vector3(0f, -0.27f, -0.06f), kneePos + new Vector3(0f, 0.02f, -0.025f), 0.02f, 0.012f, Coat, 0.025f);                // hamstring
                    sdf.Ellipsoid(knee, new Vector3(0f, 0f, -0.012f), new Vector3(0.022f, 0.03f, 0.03f), Vector3.zero, Coat, 0.02f);                         // hock
                    Lower(sdf, knee, 0.03f);
                }
                else
                {
                    sdf.Ellipsoid(pivot, new Vector3(side * 0.01f, 0.0f, -0.01f), new Vector3(0.055f, 0.13f, 0.08f), Vector3.zero, Coat, 0.05f);   // upper arm
                    sdf.Ellipsoid(pivot, new Vector3(0f, -0.12f, -0.05f), new Vector3(0.035f, 0.04f, 0.04f), Vector3.zero, Coat, 0.03f);           // elbow
                    sdf.Cone(pivot, new Vector3(0f, -0.10f, -0.015f), kneePos, 0.045f, 0.026f, Coat, 0.035f, new Vector3(0.85f, 1f, 1f));          // forearm
                    sdf.Ellipsoid(knee, new Vector3(0f, 0f, 0.004f), new Vector3(0.024f, 0.028f, 0.027f), Vector3.zero, Coat, 0.015f);             // wrist
                    Lower(sdf, knee, 0.02f);
                }
            }

            // ---- neck: thick, with the ruff, reaching forward and a little up
            Transform neck = Joint("NeckPivot", root, neckBase, Quaternion.identity);
            sdf.Cone(neck, Vector3.zero, new Vector3(0f, 0.12f, 0.22f), 0.13f, 0.09f, Coat, 0.07f, new Vector3(0.85f, 1f, 1f));
            sdf.Ellipsoid(neck, new Vector3(0f, 0.02f, 0.08f), new Vector3(0.135f, 0.16f, 0.14f), new Vector3(-30f, 0f, 0f), Coat, 0.07f);  // ruff
            sdf.Ellipsoid(neck, new Vector3(0f, -0.07f, 0.15f), new Vector3(0.08f, 0.09f, 0.09f), Vector3.zero, Coat, 0.06f);               // throat

            // ---- head: broad skull, a long muzzle, black nose
            Transform head = Joint("Head", neck, headPos - neckBase, Quaternion.identity);
            // The lower jaw's hinge (the Blender wolf's mouth opens on it: snarl, bite); the sculpted one has no shapes on it
            Joint("Jaw", head, new Vector3(0f, -0.04f, 0f), Quaternion.identity);
            sdf.Ellipsoid(head, new Vector3(0f, 0.02f, 0f), new Vector3(0.085f, 0.075f, 0.10f), Vector3.zero, Coat, 0.04f);                       // cranium
            sdf.Ellipsoid(head, new Vector3(0f, 0.04f, 0.06f), new Vector3(0.06f, 0.04f, 0.06f), new Vector3(12f, 0f, 0f), Coat, 0.035f);         // forehead
            sdf.Cone(head, new Vector3(0f, 0.0f, 0.06f), new Vector3(0f, -0.012f, 0.232f), 0.05f, 0.024f, Coat, 0.035f, new Vector3(0.88f, 1f, 1f)); // muzzle
            sdf.Cone(head, new Vector3(0f, -0.045f, 0.04f), new Vector3(0f, -0.052f, 0.205f), 0.042f, 0.02f, Coat, 0.03f, new Vector3(0.85f, 1f, 1f)); // lower jaw
            sdf.Ellipsoid(head, new Vector3(0f, -0.006f, 0.238f), new Vector3(0.017f, 0.014f, 0.014f), Vector3.zero, Dark, 0.008f, 0f);            // nose
            foreach (float s in new[] { -1f, 1f })
            {
                sdf.Ellipsoid(head, new Vector3(s * 0.068f, -0.03f, -0.01f), new Vector3(0.05f, 0.06f, 0.06f), Vector3.zero, Coat, 0.04f);       // cheek ruff
                sdf.Ellipsoid(head, new Vector3(s * 0.035f, 0.042f, 0.08f), new Vector3(0.026f, 0.017f, 0.03f), Vector3.zero, Coat, 0.02f);       // brow
                sdf.CarveEllipsoid(head, new Vector3(s * 0.046f, 0.024f, 0.098f), new Vector3(0.015f, 0.011f, 0.014f), new Vector3(0f, 0f, s * 12f), 0.006f); // eye socket
                sdf.GlossSphere(head, new Vector3(s * 0.042f, 0.024f, 0.101f), 0.0115f, Eye);
                sdf.CarveEllipsoid(head, new Vector3(s * 0.008f, -0.004f, 0.25f), new Vector3(0.005f, 0.006f, 0.006f), new Vector3(0f, s * 25f, 0f), 0.004f, Crease); // nostril
                sdf.CarveCone(head, new Vector3(s * 0.018f, -0.046f, 0.215f), new Vector3(s * 0.044f, -0.04f, 0.085f), 0.005f, 0.005f, 0.006f, Crease); // mouth line

                // Ear: upright pointed triangle, cupped forward, a little out
                Transform ear = blender
                    ? Joint(s < 0f ? "Ear_L" : "Ear_R", head, new Vector3(s * 0.058f, 0.07f, -0.015f), Quaternion.Euler(-12f, s * 14f, -s * 22f))
                    : Joint(s < 0f ? "Ear_L" : "Ear_R", head, new Vector3(s * 0.05f, 0.075f, -0.025f), Quaternion.Euler(-8f, s * 12f, -s * 16f));
                sdf.Cone(ear, Vector3.zero, new Vector3(0f, 0.115f, 0.004f), 0.04f, 0.004f, Tawny, 0.012f, new Vector3(1f, 1f, 0.45f));
                sdf.CarveCone(ear, new Vector3(0f, 0.018f, 0.016f), new Vector3(0f, 0.08f, 0.01f), 0.024f, 0.004f, 0.006f, InnerEar, new Vector3(1f, 1f, 0.45f));
            }

            // ---- tail: bushy, hanging low behind the hocks, dark tip
            Transform tail = Joint("TailPivot", root, blender ? new Vector3(0f, 0.66f, -0.38f) : new Vector3(0f, 0.68f, -0.56f), Quaternion.identity);
            sdf.Cone(tail, Vector3.zero, new Vector3(0f, -0.16f, -0.09f), 0.035f, 0.055f, Coat, 0.03f);
            sdf.Ellipsoid(tail, new Vector3(0f, -0.23f, -0.12f), new Vector3(0.055f, 0.13f, 0.06f), new Vector3(-22f, 0f, 0f), Coat, 0.04f);
            sdf.Ellipsoid(tail, new Vector3(0f, -0.35f, -0.16f), new Vector3(0.04f, 0.05f, 0.042f), Vector3.zero, Dark, 0.03f);
            sdf.AddTuft(tail, new Vector3(0f, -0.38f, -0.17f), new Vector3(0f, -1f, -0.3f), 18, 0.05f, 0.35f, 0.006f, Dark, Saddle);

            // ---- hair: the ruff along the neck and withers, cheek ruffs, a coat over the body
            sdf.Strands(new[]
            {
                new Vector3(0f, 0.88f, 0.62f), new Vector3(0f, 0.86f, 0.50f), new Vector3(0f, 0.82f, 0.36f), new Vector3(0f, 0.78f, 0.20f), new Vector3(0f, 0.75f, 0.04f)
            }, 300, 0.06f, t => Mathf.Lerp(0.07f, 0.04f, t) + 0.02f * Mathf.Sin(t * Mathf.PI), 0.007f, Saddle, Coat, new Vector3(0f, -0.1f, -0.5f));
            sdf.BodyBristles(1700, 0.022f, 0.05f, 0.005f, new Vector3(0f, -0.3f, -1f), 0.6f, (p, n) => p.z > 0.86f ? 0f : (p.y < 0.2f ? 0.15f : 1f));
            sdf.BodyBristles(300, 0.035f, 0.06f, 0.0055f, new Vector3(0f, -0.7f, -0.7f), 0.8f, (p, n) => CheekMask(p) > 0.3f ? 1f : 0f);

            // Full mesh up close, a coarse one beyond, culled when a speck (as the deer)
            SkinnedMeshRenderer[] skins = imported != null
                ? imported.SpawnSkinned(root, 0.18f, 0.006f) // the joints above are the bones; the shapes are not sculpted
                : sdf.ApplyWithLod("Wolf", 0.014f, 0.024f, 0.18f, 0.006f);

            // Individual coat shade (greyer / browner, lighter / darker) so a pack is not a row of clones.
            var block = new MaterialPropertyBlock();
            float shade = Random.Range(0.88f, 1.1f), warm = Random.Range(-0.04f, 0.05f);
            block.SetColor("_BaseColor", new Color(shade * (1f + warm), shade, shade * (1f - warm)));
            foreach (SkinnedMeshRenderer skin in skins)
            {
                if (imported != null) skin.SetPropertyBlock(block);
                else for (int i = 0; i < 2; i++) skin.SetPropertyBlock(block, i); // coat and hair, not the eyes
            }
        }

        /// <summary>
        /// The Blender wolf (Art/Blender/Creatures/Wolf.py → Resources/Models/Creatures/Wolf): the same joints plus Jaw,
        /// skinned with baked textures. ANIMALS_CODE=1 keeps the sculpted one from this file (A/B comparisons).
        /// </summary>
        public const string Imported = "Wolf";

        private static ImportedModel ImportedWolf()
        {
            if (System.Environment.GetEnvironmentVariable("ANIMALS_CODE") == "1") return null;
            ImportedModel model = ImportedModel.Load("Creatures", Imported);
            return model != null && model.Skinned ? model : null;
        }

        /// <summary>Pastern from the wrist / hock and a compact paw: pad, four toes with dark claws (knee bone space).</summary>
        private static void Lower(SdfCreature sdf, Transform knee, float f)
        {
            const float h = 0.20f; // from the wrist / hock to the ground
            sdf.Cone(knee, Vector3.zero, new Vector3(0f, -h + 0.035f, f), 0.024f, 0.022f, Coat, 0.018f, new Vector3(0.9f, 1f, 1f));     // pastern
            sdf.Ellipsoid(knee, new Vector3(0f, -h + 0.022f, f + 0.018f), new Vector3(0.031f, 0.022f, 0.042f), Vector3.zero, Coat, 0.015f); // paw
            for (int t = 0; t < 4; t++)
            {
                float x = (t - 1.5f) * 0.016f, z = f + 0.05f - Mathf.Abs(t - 1.5f) * 0.012f;
                sdf.Ellipsoid(knee, new Vector3(x, -h + 0.014f, z), new Vector3(0.011f, 0.013f, 0.014f), Vector3.zero, Coat, 0.008f);          // toe
                sdf.Cone(knee, new Vector3(x, -h + 0.012f, z + 0.008f), new Vector3(x, -h + 0.002f, z + 0.022f), 0.005f, 0.0015f, Claw, 0.002f, null, 0f); // claw
            }
            sdf.Ellipsoid(knee, new Vector3(0f, -h + 0.005f, f + 0.012f), new Vector3(0.022f, 0.006f, 0.022f), Vector3.zero, Dark, 0.006f, 0f); // pad
        }

        // ------------------------------------------------------------------ coat (rest pose, VisualModel space)

        private static float Near(Vector3 p, Vector3 c, float inner, float outer) => Mathf.InverseLerp(outer, inner, Vector3.Distance(p, c));

        private static float CheekMask(Vector3 p)
        {
            // The sides of the head below and behind the eyes, where the cheek ruff flares
            float along = Mathf.InverseLerp(0.58f, 0.64f, p.z) * Mathf.InverseLerp(0.75f, 0.69f, p.z);
            float height = Mathf.InverseLerp(0.70f, 0.75f, p.y) * Mathf.InverseLerp(0.84f, 0.79f, p.y);
            float sideways = Mathf.InverseLerp(0.05f, 0.09f, Mathf.Abs(p.x));
            return along * height * sideways;
        }

        private static Color PaintCoat(Vector3 p, Vector3 n, Color c, float paintable)
        {
            if (paintable < 0.01f) return c;
            float g = SdfCreature.Noise(p * 24f), g2 = SdfCreature.Noise(p * 8f + Vector3.one * 1.7f);
            Color col = c * Mathf.Lerp(0.86f, 1.1f, g2);
            float ax = Mathf.Abs(p.x);
            bool body = p.z > -0.60f && p.z < 0.56f;

            // Dark saddle over the back and shoulders, tapering onto the tail
            float saddle = Mathf.InverseLerp(0.35f, 0.9f, n.y) * Mathf.InverseLerp(0.13f, 0.03f, ax) * (body ? 1f : 0f)
                           * Mathf.InverseLerp(-0.58f, -0.40f, p.z) * Mathf.InverseLerp(0.42f, 0.22f, p.z);
            col = Color.Lerp(col, Saddle, saddle * 0.6f);

            // Tawny legs (outer), ear backs, muzzle top
            col = Color.Lerp(col, Tawny, Mathf.InverseLerp(0.44f, 0.22f, p.y) * 0.55f);
            float muzzleTop = Near(p, HeadPos + new Vector3(0f, 0.01f, 0.16f), 0.03f, 0.07f) * Mathf.InverseLerp(0.1f, 0.6f, n.y);
            col = Color.Lerp(col, Tawny, muzzleTop * 0.5f);

            // Cream belly, throat, chest, inner legs, cheeks, lips and chin
            float belly = Mathf.InverseLerp(-0.2f, -0.7f, n.y) * Mathf.InverseLerp(0.52f, 0.38f, p.y) * (body ? 1f : 0f);
            float inner = Mathf.InverseLerp(0.15f, 0.7f, -Mathf.Sign(p.x) * n.x) * Mathf.InverseLerp(0.50f, 0.36f, p.y) * Mathf.InverseLerp(0.08f, 0.2f, p.y);
            float throat = Near(p, new Vector3(0f, 0.58f, 0.52f), 0.06f, 0.16f) * Mathf.InverseLerp(-0.1f, 0.5f, n.z - n.y * 0.5f);
            float lips = Near(p, HeadPos + new Vector3(0f, -0.05f, 0.14f), 0.03f, 0.08f) * Mathf.InverseLerp(0.1f, -0.5f, n.y);
            col = Color.Lerp(col, Pale, Mathf.Max(Mathf.Max(belly * 0.85f, inner * 0.7f), Mathf.Max(throat * 0.75f, lips * 0.85f)));
            col = Color.Lerp(col, Pale, CheekMask(p) * 0.7f);
            foreach (float s in new[] { -1f, 1f })
                col = Color.Lerp(col, Pale, Near(p, HeadPos + new Vector3(s * 0.044f, 0.04f, 0.10f), 0.008f, 0.02f) * 0.6f); // pale brow spot over the eye

            // Grizzled speckle, black lip line
            col = Color.Lerp(col, Dark, Mathf.InverseLerp(0.6f, 0.95f, g) * 0.25f);
            col = Color.Lerp(col, Pale, Mathf.InverseLerp(0.35f, 0.05f, g) * 0.15f);
            col = Color.Lerp(col, Dark, Near(p, HeadPos + new Vector3(0f, -0.045f, 0.2f), 0.012f, 0.03f) * Mathf.InverseLerp(0.02f, 0.03f, ax) * 0.6f);

            col.a = 1f;
            return Color.Lerp(c, col, paintable);
        }

        private static Transform Joint(string name, Transform parent, Vector3 localPosition, Quaternion localRotation)
        {
            Transform t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = localPosition;
            t.localRotation = localRotation;
            return t;
        }
    }
}
