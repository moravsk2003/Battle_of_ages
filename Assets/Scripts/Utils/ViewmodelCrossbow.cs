using UnityEngine;

namespace BattleOfAges.Utils
{
    /// <summary>
    /// The crossbow in the first-person right fist (right pivot space, beside ViewmodelArmsBuilder's sword grip): the stock
    /// runs forward out of the fist, the prod across at the front, the string drawn back to the nut. Kept out of
    /// ViewmodelArmsBuilder on purpose: that file's text names the baked arm meshes (SetupFpsViewmodelTool.Signature).
    /// </summary>
    public static class ViewmodelCrossbow
    {
        /// <summary>The grip in right pivot space (ViewmodelArmsBuilder.SwordPos), the stock pointing straight ahead.</summary>
        private static readonly Vector3 Grip = new Vector3(0.02f, 0.13f, 0.47f);

        public static Mesh Build()
        {
            var kit = new MeshKit();
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Color Lin(Color c) => linear ? c.linear : c;
            Color wood = Lin(new Color(0.30f, 0.18f, 0.10f)), butt = Lin(new Color(0.25f, 0.15f, 0.08f));
            Color steel = Lin(new Color(0.55f, 0.57f, 0.60f)), cord = Lin(new Color(0.86f, 0.82f, 0.70f));
            Vector3 woodS = new Vector3(4f, 0f, 0.24f), steelS = new Vector3(3f, 0.88f, 0.6f), cordS = new Vector3(1f, 0f, 0.3f);
            Matrix4x4 m = Matrix4x4.Translate(Grip);

            // Stock (along +Z) and the butt behind the fist
            kit.Box(m * Matrix4x4.Translate(new Vector3(0f, 0.025f, 0.16f)), new Vector3(0.042f, 0.045f, 0.56f), 0.007f, woodS, _ => wood);
            kit.Box(m * Matrix4x4.Translate(new Vector3(0f, -0.01f, -0.12f)), new Vector3(0.05f, 0.08f, 0.12f), 0.01f, woodS, _ => butt);
            // The prod across the nose, swept back
            const int N = 11;
            var prod = new Vector3[N, 6];
            for (int i = 0; i < N; i++)
            {
                float s = -1f + 2f * i / (N - 1);
                float x = s * 0.28f, z = 0.42f - s * s * 0.06f;
                float half = Mathf.Lerp(0.012f, 0.005f, Mathf.Abs(s));
                for (int j = 0; j < 6; j++)
                {
                    float a = j * Mathf.PI * 2f / 6f;
                    prod[i, j] = m.MultiplyPoint3x4(new Vector3(x, 0.05f + Mathf.Sin(a) * half * 0.7f, z + Mathf.Cos(a) * half));
                }
            }
            kit.Grid(prod, true, steelS, (i, j) => steel);
            // The string from each tip back to the nut
            Vector3 nut = m.MultiplyPoint3x4(new Vector3(0f, 0.055f, 0.2f));
            foreach (float side in new[] { -1f, 1f })
            {
                Vector3 tip = m.MultiplyPoint3x4(new Vector3(side * 0.28f, 0.05f, 0.36f));
                Vector3 dir = (tip - nut).normalized;
                Vector3 u = Vector3.Cross(dir, Vector3.up).normalized, w = Vector3.Cross(dir, u);
                var str = new Vector3[2, 4];
                for (int j = 0; j < 4; j++)
                {
                    Vector3 off = (u * Mathf.Cos(j * Mathf.PI * 0.5f) + w * Mathf.Sin(j * Mathf.PI * 0.5f)) * 0.002f;
                    str[0, j] = nut + off; str[1, j] = tip + off;
                }
                kit.Grid(str, true, cordS, (i, j) => cord);
            }
            // Nut, a bolt lying in the groove, and the stirrup
            kit.Box(m * Matrix4x4.Translate(new Vector3(0f, 0.055f, 0.2f)), new Vector3(0.03f, 0.022f, 0.025f), 0.004f, steelS, _ => steel * 0.8f);
            kit.Box(m * Matrix4x4.Translate(new Vector3(0f, 0.053f, 0.32f)), new Vector3(0.008f, 0.008f, 0.22f), 0.002f, woodS, _ => Lin(new Color(0.55f, 0.42f, 0.26f)));
            kit.Box(m * Matrix4x4.Translate(new Vector3(0f, 0.02f, 0.46f)), new Vector3(0.06f, 0.012f, 0.05f), 0.003f, steelS, _ => steel * 0.9f);
            return kit.ToMesh("ViewmodelCrossbow");
        }
    }
}
