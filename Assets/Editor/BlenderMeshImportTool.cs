#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using BattleOfAges.Utils;

namespace BattleOfAges.EditorTools
{
    /// <summary>
    /// Blender models (docs/MODELS.md): FBX files in Assets/Models/&lt;Category&gt;/ are imported with fixed settings
    /// (axes baked, readable, hierarchy kept, no animation, cameras or lights) and converted by ImportedModelConverter into
    /// Resources/Models/&lt;Category&gt;/&lt;Name&gt;.asset (an ImportedModel with its meshes inside; the asset keeps its GUID
    /// when converted again). A changed FBX is converted after its import; ConvertAll does every one and writes
    /// Logs/ModelImport.txt (also for -executeMethod).
    /// </summary>
    public sealed class BlenderMeshImportTool : AssetPostprocessor
    {
        private const string SourceRoot = "Assets/Models/";
        private const string ReportPath = "Logs/ModelImport.txt";

        /// <summary>The category of a model path (Assets/Models/Weapons/X.fbx → Weapons), or null if it is not one.</summary>
        public static string CategoryOf(string assetPath)
        {
            if (!assetPath.StartsWith(SourceRoot, StringComparison.Ordinal) || !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return null;
            string[] parts = assetPath.Substring(SourceRoot.Length).Split('/');
            if (parts.Length != 2) return null;
            return Array.IndexOf(ImportedModelConverter.Categories, parts[0]) >= 0 ? parts[0] : null;
        }

        public static string OutputPathFor(string assetPath) =>
            $"Assets/Resources/{ImportedModel.ResourcesFolder}/{CategoryOf(assetPath)}/{Path.GetFileNameWithoutExtension(assetPath)}.asset";

        public override uint GetVersion() => 5;

        /// <summary>Texture set of a model: &lt;Name&gt;_BaseColor (sRGB), _Normal (normal map), _ORM (linear) next to its FBX.</summary>
        public static readonly string[] TextureSuffixes = { "_BaseColor", "_Normal", "_ORM" };

        /// <summary>The model FBX a texture belongs to (Assets/Models/Props/Chest_ORM.png → Assets/Models/Props/Chest.fbx), or null.</summary>
        public static string ModelOfTexture(string texturePath)
        {
            if (!texturePath.StartsWith(SourceRoot, StringComparison.Ordinal) || !texturePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
            string name = Path.GetFileNameWithoutExtension(texturePath);
            foreach (string suffix in TextureSuffixes)
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    // (a family's shared set, BroadleafTree_BaseColor, names no single FBX: its models pick it up when converted)
                    string fbx = Path.GetDirectoryName(texturePath).Replace('\\', '/') + "/" + name.Substring(0, name.Length - suffix.Length) + ".fbx";
                    return CategoryOf(fbx) != null ? fbx : null;
                }
            return null;
        }

        private void OnPreprocessTexture()
        {
            if (ModelOfTexture(assetPath) == null) return;
            var importer = (TextureImporter)assetImporter;
            string name = Path.GetFileNameWithoutExtension(assetPath);
            importer.textureType = name.EndsWith("_Normal", StringComparison.Ordinal) ? TextureImporterType.NormalMap : TextureImporterType.Default;
            importer.sRGBTexture = name.EndsWith("_BaseColor", StringComparison.Ordinal);
            importer.mipmapEnabled = true;
            importer.alphaSource = TextureImporterAlphaSource.FromInput; // leaf atlases are cut by alpha (the others have none)
            importer.alphaIsTransparency = true; // colour bled under the cut-out: no dark fringes in the mips
            // Alpha-cut cards: each mip keeps the cut-out's coverage at the shader's cutoff (0.5); plain averaging thinned
            // needles below it with distance and far spruces stood bare
            importer.mipMapsPreserveCoverage = true;
            importer.alphaTestReferenceValue = 0.5f;
            importer.wrapMode = TextureWrapMode.Repeat; // tiling sets (bark) run past 0..1; baked sets keep their margins
            importer.anisoLevel = 4;
            // a cottage's one set covers ~70 m2 of walls and roof: 4096 keeps ~500 px a metre (2048 for props and plants)
            importer.maxTextureSize = assetPath.Contains("/Buildings/") ? 4096 : 2048;
            importer.textureCompression = TextureImporterCompression.CompressedHQ; // BC7 / BC5: no blocky normals
        }

        private void OnPreprocessModel()
        {
            if (CategoryOf(assetPath) == null) return;
            var importer = (ModelImporter)assetImporter;
            // The FBX is exported in Blender's own axes (Z up, docs/MODELS.md §3) and Unity bakes the conversion into every
            // node: Unity = (x, z, y) of Blender, nested parts and sockets right. (Blender's "Apply Transform" moved
            // sockets on turned parts; Y-up export left a -90° on the root.)
            importer.bakeAxisConversion = true;
            importer.useFileScale = true;
            importer.globalScale = 1f;
            importer.isReadable = true;
            importer.preserveHierarchy = true; // the root stays <Model>, parts and sockets under it
            importer.importAnimation = false;
            // Animals are skinned on their armature: without a rig type Unity drops the skin weights (no avatar, no clips)
            bool skinned = CategoryOf(assetPath) == "Creatures";
            importer.animationType = skinned ? ModelImporterAnimationType.Generic : ModelImporterAnimationType.None;
            if (skinned) importer.avatarSetup = ModelImporterAvatarSetup.NoAvatar;
            importer.importCameras = false;
            importer.importLights = false;
            importer.importBlendShapes = false;
            importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.CalculateMikk; // the bake's tangent space: the converter keeps these
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription; // names and base colours
            importer.addCollider = false;
        }

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            var changed = new List<string>();
            foreach (string p in imported) if (CategoryOf(p) != null) changed.Add(p);
            foreach (string p in moved) if (CategoryOf(p) != null) changed.Add(p);
            foreach (string p in imported)
            {
                string fbx = ModelOfTexture(p);
                if (fbx != null && !changed.Contains(fbx) && File.Exists(fbx)) changed.Add(fbx);
            }
            if (changed.Count == 0) return;
            EditorApplication.delayCall += () =>
            {
                var report = new List<string>();
                foreach (string p in changed) Convert(p, report);
                Finish(report);
            };
        }

        [MenuItem("Battle of Ages/Models/Convert Blender Models")]
        public static void ConvertAll()
        {
            AssetDatabase.Refresh();
            var report = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets/Models" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (CategoryOf(path) != null) Convert(path, report);
            }
            if (report.Count == 0) report.Add("No models in Assets/Models/<" + string.Join("|", ImportedModelConverter.Categories) + ">/.");
            Finish(report);
        }

        /// <summary>Batch: converts only the FBX in the CONVERT_MODEL environment variable (e.g. Assets/Models/Creatures/Wolf.fbx),
        /// leaving every other model's asset as it is (ConvertAll rewrites them all).</summary>
        public static void ConvertOne()
        {
            string path = Environment.GetEnvironmentVariable("CONVERT_MODEL");
            AssetDatabase.Refresh();
            var report = new List<string>();
            if (string.IsNullOrEmpty(path) || Convert(path, report) == null) report.Add($"CONVERT_MODEL '{path}': not a model in Assets/Models/<category>/");
            Finish(report);
        }

        /// <summary>Converts one FBX and saves (or updates) its ImportedModel asset; null if the file is not a model path.</summary>
        public static ImportedModel Convert(string fbxPath, List<string> report)
        {
            string category = CategoryOf(fbxPath);
            if (category == null) return null;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (source == null) { report.Add($"{fbxPath}: not loaded"); return null; }
            var importer = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
            if (importer != null && (!importer.isReadable || !importer.bakeAxisConversion || !importer.preserveHierarchy
                                     || importer.importTangents != ModelImporterTangents.CalculateMikk
                                     || (category == "Creatures" && importer.animationType != ModelImporterAnimationType.Generic)))
            {
                importer.SaveAndReimport(); // imported before this tool existed
                source = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            }

            GameObject instance = UnityEngine.Object.Instantiate(source);
            instance.name = source.name;
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            ImportedModel model;
            try { model = ImportedModelConverter.Convert(instance, category, report, ImportedModelConverter.BlenderToGame); }
            finally { UnityEngine.Object.DestroyImmediate(instance); }

            // <Model>_BaseColor.png, or the family's shared set: BroadleafTree2 → BroadleafTree_BaseColor.png
            string stem = fbxPath.Substring(0, fbxPath.Length - ".fbx".Length);
            if (AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_BaseColor.png") == null) stem = stem.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            model.BaseMap = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_BaseColor.png");
            model.NormalMap = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_Normal.png");
            model.OrmMap = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_ORM.png");
            if (model.BaseMap != null)
                report.Add($"  textures: base {model.BaseMap.width}px, normal {(model.NormalMap != null ? "yes" : "NO")}, ORM {(model.OrmMap != null ? "yes" : "NO")}");
            if (model.BaseMap != null && (model.NormalMap == null || model.OrmMap == null)) report.Add("  ! texture set incomplete: needs _BaseColor, _Normal and _ORM");
            string outPath = OutputPathFor(fbxPath);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            var existing = AssetDatabase.LoadAssetAtPath<ImportedModel>(outPath);
            ImportedModel target = existing;
            if (existing == null)
            {
                AssetDatabase.CreateAsset(model, outPath);
                target = model;
            }
            else
            {
                // The meshes already in the asset keep their sub-assets (file ids), the new data copied in: a scene that
                // saved a spawned model (RebuildScenePropsTool) points at them, and new sub-assets left it with no mesh
                var old = new Dictionary<string, Mesh>();
                foreach (UnityEngine.Object sub in AssetDatabase.LoadAllAssetRepresentationsAtPath(outPath))
                    if (sub is Mesh m && !old.ContainsKey(m.name)) old[m.name] = m;
                    else if (sub is Mesh) AssetDatabase.RemoveObjectFromAsset(sub);
                EditorUtility.CopySerialized(model, existing);
                existing.name = Path.GetFileNameWithoutExtension(outPath);
                Mesh Keep(Mesh fresh)
                {
                    if (fresh == null || !old.TryGetValue(fresh.name, out Mesh kept)) return fresh;
                    old.Remove(fresh.name);
                    string name = fresh.name;
                    CopyMeshData(fresh, kept); // CopySerialized left a part's old UVs in place (deer antlers, 2026-11-29)
                    kept.name = name;
                    UnityEngine.Object.DestroyImmediate(fresh);
                    return kept;
                }
                foreach (ImportedModel.Part p in existing.Parts) p.Mesh = Keep(p.Mesh);
                existing.Far = Keep(existing.Far);
                foreach (Mesh gone in old.Values) AssetDatabase.RemoveObjectFromAsset(gone);
            }
            foreach (ImportedModel.Part p in target.Parts)
                if (p.Mesh != null && !AssetDatabase.IsSubAsset(p.Mesh)) AssetDatabase.AddObjectToAsset(p.Mesh, target);
            if (target.Far != null && !AssetDatabase.IsSubAsset(target.Far)) AssetDatabase.AddObjectToAsset(target.Far, target);
            EditorUtility.SetDirty(target);
            if (existing != null) UnityEngine.Object.DestroyImmediate(model);
            report.Add($"  -> {outPath}");
            return target;
        }

        /// <summary>Overwrites every vertex stream and index list of kept with fresh's (kept stays the same sub-asset).</summary>
        private static void CopyMeshData(Mesh fresh, Mesh kept)
        {
            kept.Clear();
            kept.indexFormat = fresh.indexFormat;
            kept.vertices = fresh.vertices;
            kept.normals = fresh.normals;
            kept.tangents = fresh.tangents;
            kept.colors = fresh.colors;
            for (int channel = 0; channel < 8; channel++)
            {
                var attribute = UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel;
                if (!fresh.HasVertexAttribute(attribute)) continue;
                int dimension = fresh.GetVertexAttributeDimension(attribute); // keep it: uv0 is 2D, the surfaces in uv2 3D
                if (dimension == 2) { var uv = new List<Vector2>(); fresh.GetUVs(channel, uv); kept.SetUVs(channel, uv); }
                else if (dimension == 3) { var uv = new List<Vector3>(); fresh.GetUVs(channel, uv); kept.SetUVs(channel, uv); }
                else { var uv = new List<Vector4>(); fresh.GetUVs(channel, uv); kept.SetUVs(channel, uv); }
            }
            kept.boneWeights = fresh.boneWeights;
            kept.bindposes = fresh.bindposes;
            kept.subMeshCount = fresh.subMeshCount;
            for (int i = 0; i < fresh.subMeshCount; i++) kept.SetTriangles(fresh.GetTriangles(i), i);
            kept.bounds = fresh.bounds;
        }

        private static void Finish(List<string> report)
        {
            AssetDatabase.SaveAssets();
            string text = string.Join("\n", report) + "\n";
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
            File.WriteAllText(ReportPath, text);
            bool warn = report.Exists(l => l.StartsWith("  !", StringComparison.Ordinal));
            if (warn) Debug.LogWarning("[Battle of Ages] Model import:\n" + text);
            else Debug.Log("[Battle of Ages] Model import:\n" + text);
        }
    }
}
#endif
