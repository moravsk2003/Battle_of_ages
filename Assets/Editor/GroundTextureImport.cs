using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BattleOfAges.EditorTools
{
    /// <summary>
    /// Import settings of the ground's soil tile (Assets/Resources/Terrain/Ground_*.png from
    /// Art/Blender/Terrain/GroundSoil.py): tiling, mips, strong anisotropic filtering (the ground is seen at grazing
    /// angles), BC7 / BC5. The base colour's alpha is a height, not a cut-out: no coverage tricks on it.
    /// </summary>
    public class GroundTextureImport : AssetPostprocessor
    {
        private const string Folder = "Assets/Resources/Terrain/Ground_";

        private void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith(Folder, StringComparison.Ordinal)) return;
            var importer = (TextureImporter)assetImporter;
            string name = Path.GetFileNameWithoutExtension(assetPath);
            importer.textureType = name.EndsWith("_Normal", StringComparison.Ordinal) ? TextureImporterType.NormalMap : TextureImporterType.Default;
            importer.sRGBTexture = name.EndsWith("_BaseColor", StringComparison.Ordinal);
            importer.alphaSource = name.EndsWith("_BaseColor", StringComparison.Ordinal) ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            importer.alphaIsTransparency = false;
            importer.mipmapEnabled = true;
            importer.mipMapsPreserveCoverage = false;
            importer.wrapMode = TextureWrapMode.Repeat;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 8;
            importer.maxTextureSize = 2048;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
        }
    }
}
