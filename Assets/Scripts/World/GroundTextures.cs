using System;
using UnityEngine;

namespace BattleOfAges.World
{
    /// <summary>
    /// The baked trampled-soil tile of Custom/StylizedTerrain (Art/Blender/Terrain/GroundSoil.py → Resources/Terrain/
    /// Ground_*.png, docs/MODELS.md "Земля"): set on every terrain material, the base's SteppeTerrain one included.
    /// GROUND_CODE=1 keeps the old ground (procedural pebbles, the plain far meadow) for comparisons.
    /// </summary>
    public static class GroundTextures
    {
        private static readonly int MapId = Shader.PropertyToID("_GroundMap");
        private static readonly int NormalId = Shader.PropertyToID("_GroundNormal");
        private static readonly int OrmId = Shader.PropertyToID("_GroundORM");
        private static readonly int TexturedId = Shader.PropertyToID("_GroundTextured");
        private static readonly int FarMeadowId = Shader.PropertyToID("_FarMeadow");

        private static Texture2D map, normal, orm;
        private static bool loaded;

        public static bool CodeOnly => Environment.GetEnvironmentVariable("GROUND_CODE") == "1";

        /// <summary>Gives a terrain material the soil textures (no-op for other shaders or when they are missing).</summary>
        public static void Apply(Material material)
        {
            if (material == null || !material.HasProperty(TexturedId)) return;
            if (!loaded)
            {
                loaded = true;
                map = UnityEngine.Resources.Load<Texture2D>("Terrain/Ground_BaseColor");
                normal = UnityEngine.Resources.Load<Texture2D>("Terrain/Ground_Normal");
                orm = UnityEngine.Resources.Load<Texture2D>("Terrain/Ground_ORM");
            }
            bool on = map != null && normal != null && orm != null && !CodeOnly;
            if (on)
            {
                material.SetTexture(MapId, map);
                material.SetTexture(NormalId, normal);
                material.SetTexture(OrmId, orm);
            }
            material.SetFloat(TexturedId, on ? 1f : 0f);
            material.SetFloat(FarMeadowId, CodeOnly ? 0f : 1f);
        }
    }
}
