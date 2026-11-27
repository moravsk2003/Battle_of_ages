using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace BattleOfAges.Utils
{
    /// <summary>
    /// The rocks made in Blender (Art/Blender/Props/Rocks.py, docs/MODELS.md §4.4): boulders Boulder0..3, grown out of the
    /// scene's code-built FacetedBoulder_0..3 (same frame and size, so the scene's MeshCollider, still the old mesh, fits
    /// them), with one baked texture set and a far mesh each. The scene's boulders (group "StylizedBoulders") are plain
    /// objects with no script: each scene load dresses them anew. ROCKS_CODE=1 keeps the code-built rocks (same-day A/B).
    /// </summary>
    public static class RockModels
    {
        public static readonly bool CodeRocks = System.Environment.GetEnvironmentVariable("ROCKS_CODE") == "1";
        public const int BoulderVariants = 4;
        /// <summary>Share of the screen height below which a boulder draws its far mesh (~150 tris; ~35 m for a 3 m rock).</summary>
        private const float BoulderNear = 0.08f;

        private static readonly Dictionary<int, ImportedModel> boulders = new Dictionary<int, ImportedModel>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Hook()
        {
            boulders.Clear();
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => DressSceneBoulders();

        /// <summary>The Blender boulder of this variant, or null (not imported, or ROCKS_CODE=1); a real C# null.</summary>
        public static ImportedModel Boulder(int variant)
        {
            if (CodeRocks) return null;
            variant = ((variant % BoulderVariants) + BoulderVariants) % BoulderVariants;
            if (!boulders.TryGetValue(variant, out ImportedModel m))
            {
                m = ImportedModel.Load("Props", "Boulder" + variant);
                if (m != null && (m.Parts.Count == 0 || m.Parts[0].Mesh == null || m.Far == null)) m = null;
                boulders[variant] = m;
            }
            return m;
        }

        /// <summary>The one material of every boulder: the variants share their texture set (Boulder_BaseColor ...).</summary>
        private static Material BoulderMaterial(ImportedModel fallback)
        {
            ImportedModel first = Boulder(0);
            return (first != null ? first : fallback).Material;
        }

        /// <summary>
        /// A code-built boulder (MeshFilter + MeshRenderer, any collider) drawn with the Blender variant instead: its mesh
        /// and material swapped, a far mesh under a LODGroup. Its collider and transform are left as they are. False if the
        /// model is not there (the rock stays as it was).
        /// </summary>
        public static bool DressBoulder(GameObject rock, int variant)
        {
            ImportedModel m = Boulder(variant);
            if (m == null || rock == null) return false;
            MeshFilter mf = rock.GetComponent<MeshFilter>();
            MeshRenderer mr = rock.GetComponent<MeshRenderer>();
            if (mf == null || mr == null) return false;
            if (mf.sharedMesh == m.Parts[0].Mesh) return true; // dressed already
            Material material = BoulderMaterial(m);
            mf.sharedMesh = m.Parts[0].Mesh;
            mr.sharedMaterial = material;
            var far = new GameObject("Far");
            far.transform.SetParent(rock.transform, false);
            far.layer = rock.layer;
            far.AddComponent<MeshFilter>().sharedMesh = m.Far;
            MeshRenderer fr = far.AddComponent<MeshRenderer>();
            fr.sharedMaterial = material;
            fr.shadowCastingMode = ShadowCastingMode.On;
            LODGroup lod = rock.GetComponent<LODGroup>();
            if (lod == null) lod = rock.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(BoulderNear, new Renderer[] { mr }), new LOD(0.003f, new Renderer[] { fr }) });
            lod.RecalculateBounds();
            return true;
        }

        /// <summary>The scene's boulders, each by the number of its code-built mesh (FacetedBoulder_k -> Boulderk).</summary>
        public static int DressSceneBoulders()
        {
            if (CodeRocks) return 0;
            GameObject group = GameObject.Find("StylizedBoulders");
            if (group == null) return 0;
            int dressed = 0;
            foreach (Transform t in group.transform)
            {
                MeshFilter mf = t.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                string n = mf.sharedMesh.name;
                int us = n.LastIndexOf('_');
                if (!n.StartsWith("FacetedBoulder") || us < 0 || !int.TryParse(n.Substring(us + 1), out int k)) continue;
                if (DressBoulder(t.gameObject, k)) dressed++;
            }
            return dressed;
        }
    }
}
