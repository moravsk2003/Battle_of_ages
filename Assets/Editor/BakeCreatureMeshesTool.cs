#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Utils;

namespace BattleOfAges.EditorTools
{
    /// <summary>
    /// Sculpts the SdfCreature models (animals, the knight guard and the people on the villager skeleton) once in the editor and saves their meshes, and the
    /// distant LOD meshes where a model has them, to Resources/Creatures, so the game loads them instead of sculpting on
    /// first spawn (one to several seconds each). File names carry a signature of the model code; if the code changes,
    /// the game sculpts at runtime and warns.
    /// </summary>
    public static class BakeCreatureMeshesTool
    {
        private static readonly (string key, Func<string, GameObject> create)[] Models =
        {
            ("Boar", n => AnimalModelBuilder.CreateAnimalPrefab(AnimalType.Boar, n)),
            ("Deer", n => AnimalModelBuilder.CreateAnimalPrefab(AnimalType.Deer, n)),
            ("Rabbit", n => AnimalModelBuilder.CreateAnimalPrefab(AnimalType.Rabbit, n)),
            ("Wolf", n => AnimalModelBuilder.CreateAnimalPrefab(AnimalType.Wolf, n)),
            ("Knight", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, n)),
            ("KnightBow", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, n, bow: true)),
            ("Captain", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.Captain, n)),
            ("CaptainBow", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.Captain, n, bow: true)),
            ("General", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.General, n)),
            ("GeneralBow", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.General, n, bow: true)),
            ("GeneralStaff", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.General, n, staff: true)),
            ("Hero", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.HeroPlayer, n)),
            ("HeroBow", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.HeroPlayer, n, bow: true)),
            ("HeroStaff", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.HeroPlayer, n, staff: true)),
            ("Peasant", n => Villager(PeasantModelBuilder.Peasant, n)),
            ("PeasantShaven", n => Villager(PeasantModelBuilder.PeasantShaven, n)),
            ("Warrior", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.Soldier, n)),
            ("Bandit", n => HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.Bandit, n)),
        };

        private static GameObject Villager(PeasantModelBuilder.Style look, string name)
        {
            PeasantModelBuilder.Forced = look;
            try { return HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.Villager, name); }
            finally { PeasantModelBuilder.Forced = null; }
        }

        [MenuItem("Battle of Ages/Bake Creature Meshes")]
        public static void Bake()
        {
            string folder = "Assets/Resources/" + SdfCreature.BakedFolder;
            Directory.CreateDirectory(folder);
            // BAKE_ONLY=HeroStaff,GeneralStaff bakes just those (a new model leaves the others' files untouched)
            string only = Environment.GetEnvironmentVariable("BAKE_ONLY");
            string[] picked = string.IsNullOrEmpty(only) ? null : only.Split(',');
            foreach ((string key, Func<string, GameObject> create) in Models)
            {
                if (picked != null && Array.IndexOf(picked, key) < 0) continue;
                // Never load an old bake while rebuilding (also older "Blockout_" bakes of the previous sculptor)
                foreach (string old in Directory.GetFiles(folder, $"*_{key}_*.asset")) AssetDatabase.DeleteAsset(old.Replace('\\', '/'));
                SdfCreature.ClearCache();
                GameObject temp = create("BakeTemp_" + key);
                Mesh mesh = SdfCreature.CachedMesh(key);
                if (mesh != null) Save(mesh, folder);
                else Debug.LogError($"[Battle of Ages] No mesh was built for {key}.");
                Mesh distant = SdfCreature.CachedMesh(key + SdfCreature.LodSuffix); // models with a LOD
                if (distant != null) Save(distant, folder);
                UnityEngine.Object.DestroyImmediate(temp);
            }
            SdfCreature.ClearCache();
            WriteIndex();
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// Lists the baked meshes for a player build, which finds them by model key (its float rounding can change the
        /// signature). Bake and every build write it.
        /// </summary>
        public static void WriteIndex()
        {
            string folder = "Assets/Resources/" + SdfCreature.BakedFolder;
            if (!Directory.Exists(folder)) return;
            var names = new System.Collections.Generic.List<string>();
            foreach (string file in Directory.GetFiles(folder, "Sculpted_*.asset")) names.Add(Path.GetFileNameWithoutExtension(file));
            names.Sort(StringComparer.Ordinal);
            string path = $"{folder}/{SdfCreature.BakedIndex}.txt";
            string text = string.Join("\n", names) + "\n";
            if (File.Exists(path) && File.ReadAllText(path) == text) return;
            File.WriteAllText(path, text);
            AssetDatabase.ImportAsset(path);
        }

        private static void Save(Mesh mesh, string folder)
        {
            string path = $"{folder}/{mesh.name}.asset"; // name carries the signature
            Mesh copy = UnityEngine.Object.Instantiate(mesh);
            copy.name = mesh.name;
            AssetDatabase.CreateAsset(copy, path);
            Debug.Log($"[Battle of Ages] Baked {mesh.name}: {mesh.vertexCount} vertices -> {path}");
        }
    }
}
#endif
