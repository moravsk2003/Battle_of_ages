using System;
using UnityEngine;
using BattleOfAges.Building;
using Object = UnityEngine.Object;

namespace BattleOfAges.Utils
{
    /// <summary>The zones' new buildings (M5 step 4), one shared mesh each on the prop material: a tilled field with rows of crop, a sawmill shed by its log pile, a market of awninged stalls.</summary>
    public static class ZoneBuildingBuilder
    {
        private static readonly Color Soil = new Color(0.36f, 0.25f, 0.15f), Crop = new Color(0.78f, 0.68f, 0.25f), Oak = new Color(0.42f, 0.28f, 0.16f),
                                      Plank = new Color(0.62f, 0.46f, 0.28f), Thatch = new Color(0.66f, 0.55f, 0.3f), LogEnd = new Color(0.78f, 0.62f, 0.4f),
                                      Awning = new Color(0.72f, 0.2f, 0.16f), AwningB = new Color(0.88f, 0.78f, 0.55f);
        private static readonly Color Stone = new Color(0.52f, 0.5f, 0.47f), Banner = new Color(0.62f, 0.12f, 0.12f), Iron = new Color(0.3f, 0.3f, 0.32f);
        private static Mesh field, sawmill, market, headquarters, receptionHall, embassy;

        // ---------------------------------------------------------------- the Blender models (Art/Blender/Buildings)
        private static readonly System.Collections.Generic.Dictionary<string, ImportedModel> imported = new System.Collections.Generic.Dictionary<string, ImportedModel>();

        /// <summary>
        /// The imported model of that name (Assets/Models/Buildings, baked textures), or null (a real C# null) when there
        /// is none or ZONES_CODE=1 (same-day A/B in the probes): then the code-built one is used.
        /// </summary>
        public static ImportedModel Imported(string model)
        {
            if (imported.TryGetValue(model, out ImportedModel found)) return found;
            ImportedModel m = null;
            if (Environment.GetEnvironmentVariable("ZONES_CODE") != "1")
            {
                m = ImportedModel.Load("Buildings", model);
                if (m == null || m.Parts.Count == 0 || m.Parts[0].Mesh == null) m = null;
            }
            imported[model] = m;
            return m;
        }

        /// <summary>All of an imported model's near parts merged into one mesh in the model's space (one draw, drapable).</summary>
        private static Mesh Merged(ImportedModel m, string meshName)
        {
            var frames = new System.Collections.Generic.Dictionary<string, Matrix4x4> { [""] = Matrix4x4.identity };
            var parts = new System.Collections.Generic.List<CombineInstance>();
            for (int i = 0; i < m.Parts.Count; i++)
            {
                ImportedModel.Part p = m.Parts[i];
                Matrix4x4 at = i == 0 ? Matrix4x4.identity
                    : (frames.TryGetValue(p.Parent, out Matrix4x4 up) ? up : Matrix4x4.identity) * Matrix4x4.TRS(p.Position, p.Rotation, Vector3.one);
                frames[p.Name] = at;
                if (p.Mesh != null) parts.Add(new CombineInstance { mesh = p.Mesh, transform = at });
            }
            var mesh = new Mesh { name = meshName, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.CombineMeshes(parts.ToArray(), true, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Meshes stacked as the submeshes of one (each keeps its own material; one mesh to drape).</summary>
        private static Mesh Stacked(string meshName, params Mesh[] meshes)
        {
            var parts = new CombineInstance[meshes.Length];
            for (int i = 0; i < meshes.Length; i++) parts[i] = new CombineInstance { mesh = meshes[i], transform = Matrix4x4.identity };
            var mesh = new Mesh { name = meshName, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.CombineMeshes(parts, false, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        // ---------------------------------------------------------------- the Blender field: the land (Field) and the wheat (FieldCrop)
        private static Material cropMaterial;

        /// <summary>
        /// Both halves of the Blender field (Art/Blender/Buildings/Field.py), or false (the code-built field): the baked land
        /// and the wheat, alpha-cut cards on the foliage shader that sway in the wind like the tree crowns.
        /// </summary>
        private static bool ImportedField(out ImportedModel land, out ImportedModel crop)
        {
            land = Imported("Field");
            crop = Imported("FieldCrop");
            return land != null && crop != null && crop.BaseMap != null;
        }

        /// <summary>The field's materials, one per submesh: the land's (baked maps) and the wheat cards'; the prop material alone for the code-built field.</summary>
        private static Material[] FieldMaterials()
        {
            if (!ImportedField(out ImportedModel land, out ImportedModel crop)) return new[] { MeshKit.PropMaterial() };
            if (cropMaterial == null)
            {
                Material foliage = ProceduralVisualMaterials.Get(ProceduralVisualMaterials.Surface.Foliage, Color.white, 0f, 0.25f);
                if (foliage == null) return new[] { land.Material };
                cropMaterial = new Material(foliage) { name = "MAT_FieldCrop", enableInstancing = true };
                cropMaterial.SetFloat("_Textured", 1f);
                cropMaterial.SetTexture("_LeafMap", crop.BaseMap);
                cropMaterial.SetColor("_BaseColor", Color.white);
                cropMaterial.SetFloat("_Cutoff", 0.5f);
                cropMaterial.SetFloat("_Translucency", 0.3f);
                cropMaterial.SetFloat("_WindStrength", 0.07f);
            }
            return new[] { land.Material, cropMaterial };
        }

        /// <summary>The material for a zone building's mesh: its imported model's (baked maps), else the shared prop one.</summary>
        private static Material Look(string model) => Imported(model) is ImportedModel m ? m.Material : MeshKit.PropMaterial();

        private static GameObject Root(string name, BuildingType type, Mesh mesh, Vector3 colliderSize, string model = null, Material[] looks = null)
        {
            var root = new GameObject(name);
            root.AddComponent<BuildingNode>().SetType(type);
            looks = looks ?? new[] { model != null ? Look(model) : MeshKit.PropMaterial() };
            if (looks[0] != null)
            {
                var holder = new GameObject("Model");
                holder.transform.SetParent(root.transform, false);
                holder.AddComponent<MeshFilter>().sharedMesh = mesh;
                holder.AddComponent<MeshRenderer>().sharedMaterials = looks;
            }
            BoxCollider col = root.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, colliderSize.y * 0.5f, 0f);
            col.size = colliderSize;
            return root;
        }

        public static GameObject CreateField(string name = "Field")
        {
            if (field == null) field = FieldMesh();
            GameObject go = Root(name, BuildingType.Field, field, new Vector3(13f, 0.6f, 13f), looks: FieldMaterials());
            go.GetComponent<BoxCollider>().isTrigger = true; // for the mouse only: farmers walk on it, and a solid one above the ground kept them off
            go.AddComponent<FieldNode>();
            return go;
        }

        public static GameObject CreateSawmill(string name = "Sawmill")
        {
            if (sawmill == null) sawmill = SawmillMesh();
            GameObject go = Root(name, BuildingType.Sawmill, sawmill, new Vector3(7f, 3.4f, 6f));
            go.AddComponent<SawmillNode>();
            return go;
        }

        public static GameObject CreateMarket(string name = "Market")
        {
            if (market == null) market = MarketMesh();
            GameObject go = Root(name, BuildingType.Market, market, new Vector3(9f, 3f, 9f));
            go.AddComponent<MarketNode>();
            return go;
        }

        /// <summary>The military headquarters (§11.5): a stone-footed timber hall with a war banner and a rack of spears.</summary>
        public static GameObject CreateHeadquarters(string name = "MilitaryHq")
        {
            if (headquarters == null) headquarters = HeadquartersMesh();
            GameObject go = Root(name, BuildingType.MilitaryHq, headquarters, new Vector3(7f, 4.5f, 6f));
            go.AddComponent<MilitaryHqNode>();
            return go;
        }

        /// <summary>The reception hall's size (§22.12): wide, long and high, the door in the middle of the front (−Z).</summary>
        public const float HallWidth = 16f, HallLength = 24f, HallHeight = 7f, HallWall = 0.6f, HallDoorWidth = 3.2f, HallDoorHeight = 4.2f;

        /// <summary>
        /// The reception hall (§22.12): stone walls round an empty hall the hero walks into through the front door, high windows,
        /// a timber roof, banners by the door. Walls, roof and floor are solid each on its own; the box round it all only takes
        /// the mouse (for selecting it), so the inside stays open.
        /// </summary>
        public static GameObject CreateReceptionHall(string name = "ReceptionHall")
        {
            if (receptionHall == null) receptionHall = ReceptionHallMesh();
            GameObject go = Root(name, BuildingType.ReceptionHall, receptionHall, new Vector3(HallWidth, HallHeight, HallLength));
            go.GetComponent<BoxCollider>().isTrigger = true; // the mouse only: inside it is open
            float hw = HallWidth * 0.5f, hl = HallLength * 0.5f, t = HallWall, side = (HallWidth - HallDoorWidth) * 0.5f;
            void Solid(string part, Vector3 centre, Vector3 size)
            {
                var c = new GameObject(part);
                c.transform.SetParent(go.transform, false);
                BoxCollider b = c.AddComponent<BoxCollider>();
                b.center = centre;
                b.size = size;
            }
            Solid("BackWall", new Vector3(0f, HallHeight * 0.5f, hl - t * 0.5f), new Vector3(HallWidth, HallHeight, t));
            Solid("LeftWall", new Vector3(-hw + t * 0.5f, HallHeight * 0.5f, 0f), new Vector3(t, HallHeight, HallLength));
            Solid("RightWall", new Vector3(hw - t * 0.5f, HallHeight * 0.5f, 0f), new Vector3(t, HallHeight, HallLength));
            Solid("FrontLeft", new Vector3(-hw + side * 0.5f, HallHeight * 0.5f, -hl + t * 0.5f), new Vector3(side, HallHeight, t));
            Solid("FrontRight", new Vector3(hw - side * 0.5f, HallHeight * 0.5f, -hl + t * 0.5f), new Vector3(side, HallHeight, t));
            Solid("Lintel", new Vector3(0f, (HallHeight + HallDoorHeight) * 0.5f, -hl + t * 0.5f), new Vector3(HallDoorWidth, HallHeight - HallDoorHeight, t));
            Solid("Roof", new Vector3(0f, HallHeight + 0.2f, 0f), new Vector3(HallWidth, 0.4f, HallLength));
            Solid("Floor", new Vector3(0f, 0.15f, 0f), new Vector3(HallWidth - 2f * t, 0.3f, HallLength - 2f * t));
            go.AddComponent<ReceptionHallNode>();
            return go;
        }

        /// <summary>A copy of a flat mesh laid over the land under this place: each vertex up or down by the ground under it.</summary>
        public static Mesh Draped(Mesh flat, Transform at)
        {
            Mesh mesh = Object.Instantiate(flat);
            mesh.name = flat.name + "_Draped";
            Vector3[] v = mesh.vertices;
            float y = at.position.y;
            for (int i = 0; i < v.Length; i++)
            {
                Vector3 w = at.TransformPoint(v[i]);
                v[i].y += RTS.RtsUnit.GetTerrainHeight(w) - y;
            }
            mesh.vertices = v;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void B(MeshKit kit, Vector3 at, Vector3 size, Color c, float yaw = 0f) =>
            kit.Box(Matrix4x4.TRS(at, Quaternion.Euler(0f, yaw, 0f), Vector3.one), size, 0.02f, Vector3.zero, _ => c);

        /// <summary>The ploughed land alone, no thicker than paint: a fine sheet to lie on the relief (Draped), furrows in its colour.</summary>
        private static void Tilth(MeshKit kit)
        {
            const int n = 27;
            const float half = 6.5f;
            var p = new Vector3[n, n];
            var rng = new System.Random(77);
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    bool edge = i == 0 || j == 0 || i == n - 1 || j == n - 1;
                    float jx = edge ? (float)rng.NextDouble() * 0.5f - 0.25f : 0f, jz = edge ? (float)rng.NextDouble() * 0.5f - 0.25f : 0f;
                    p[i, j] = new Vector3(-half + 2f * half * i / (n - 1) + jx, 0.07f, -half + 2f * half * j / (n - 1) + jz);
                }
            kit.Grid(p, false, new Vector3(1f, 0f, 0.05f), (i, j) =>
            {
                float furrow = 0.5f + 0.5f * Mathf.Sin(j * Mathf.PI * 2f / 3.2f);
                return Color.Lerp(Soil * 0.72f, Soil * 1.1f, furrow);
            }, Vector3.up);
        }

        /// <summary>
        /// The field from afar: the land as a coarse sheet and each row of corn as one low block. Flat, the same mesh for every
        /// field (so they are drawn as one batch): it is laid on the slope by turning it (AttachField), not vertex by vertex.
        /// </summary>
        public static Mesh FieldFarModel
        {
            get
            {
                if (fieldFar != null) return fieldFar;
                if (ImportedField(out ImportedModel land, out ImportedModel crop) && land.Far != null && crop.Far != null)
                    return fieldFar = Stacked("FieldFar", land.Far, crop.Far); // (the land as a quad, a line of big cards a row)
                var kit = new MeshKit();
                B(kit, new Vector3(0f, 0.02f, 0f), new Vector3(13.2f, 0.12f, 13.2f), Soil * 0.9f);
                Color corn = Color.Lerp(new Color(0.55f, 0.58f, 0.24f), Color.Lerp(Crop, new Color(0.88f, 0.72f, 0.33f), 0.5f), 0.6f);
                for (int r = 0; r < 8; r++) B(kit, new Vector3(0f, 0.6f, -5.6f + r * 1.6f), new Vector3(12.3f, 1.1f, 0.85f), r % 2 == 0 ? corn : corn * 0.94f);
                return fieldFar = kit.ToMesh("FieldFar");
            }
        }
        private static Mesh fieldFar;

        /// <summary>
        /// A field's model under its root: near, the mesh given (draped over the relief, this field's own); past ~55 m the
        /// shared far one, tilted to the slope under the field. Its 18 thousand triangles and a draw of its own were paid for
        /// every field in sight, however far. Neither casts a shadow (tilth lying on the ground).
        /// </summary>
        public static void AttachField(GameObject root, Mesh nearDraped)
        {
            Material[] looks = FieldMaterials();
            if (looks[0] == null) return;
            Renderer Part(string name, Mesh m)
            {
                var p = new GameObject(name);
                p.transform.SetParent(root.transform, false);
                p.AddComponent<MeshFilter>().sharedMesh = m;
                MeshRenderer mr = p.AddComponent<MeshRenderer>();
                mr.sharedMaterials = looks;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                return mr;
            }
            Renderer near = Part("Near", nearDraped), far = Part("Far", FieldFarModel);
            // The slope under it, in the field's own frame
            const float half = 6.5f;
            Transform t = root.transform;
            float H(float x, float z) => RTS.RtsUnit.GetTerrainHeight(t.TransformPoint(new Vector3(x, 0f, z)));
            float xp = H(half, 0f), xm = H(-half, 0f), zp = H(0f, half), zm = H(0f, -half);
            Vector3 normal = new Vector3(-(xp - xm) / (2f * half), 1f, -(zp - zm) / (2f * half)).normalized;
            far.transform.localRotation = Quaternion.FromToRotation(Vector3.up, normal);
            far.transform.localPosition = new Vector3(0f, (xp + xm + zp + zm) * 0.25f - t.position.y, 0f);
            LODGroup lod = root.AddComponent<LODGroup>();
            lod.SetLODs(new[] { new LOD(0.25f, new[] { near }), new LOD(0.004f, new[] { far }) });
            lod.RecalculateBounds();
        }

        /// <summary>The bare models, for a kingdom's town (no building of the player's).</summary>
        public static Mesh FieldModel => field != null ? field : (field = FieldMesh());
        public static Mesh SawmillModel => sawmill != null ? sawmill : (sawmill = SawmillMesh());

        /// <summary>A field's site: the land ploughed, nothing yet growing.</summary>
        public static Mesh FieldSite
        {
            get
            {
                if (fieldSite != null) return fieldSite;
                if (ImportedField(out ImportedModel land, out _)) return fieldSite = land.Parts[0].Mesh; // Field_Body: the tilled land alone
                var kit = new MeshKit();
                Tilth(kit);
                return fieldSite = kit.ToMesh("FieldSite");
            }
        }

        /// <summary>A field's site's material (ConstructionSite): the imported field's, else the shared prop one.</summary>
        public static Material FieldSiteMaterial => FieldMaterials()[0];
        private static Mesh fieldSite;

        /// <summary>Ploughed land with wheat on it: no platform, the ground itself changes (lying on the relief, FieldNode). Thin round stalks with tapering ears, leaning each its own way.</summary>
        private static Mesh FieldMesh()
        {
            // The Blender field (Art/Blender/Buildings/Field.py): the baked land and the wheat cards as two submeshes, if imported
            if (ImportedField(out ImportedModel land, out ImportedModel crop)) return Stacked("Field", Merged(land, "FieldLand"), Merged(crop, "FieldCrop"));
            var kit = new MeshKit();
            Tilth(kit);
            var rng = new System.Random(4217);
            float Rand(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
            Vector3 straw = new Vector3(1f, 0f, 0.15f);
            for (int r = 0; r < 8; r++)
            {
                float z = -5.6f + r * 1.6f;
                for (int i = 0; i < 72; i++)
                {
                    float h = Rand(0.8f, 1.2f), x = Rand(-6.1f, 6.1f), side = Rand(-0.45f, 0.45f);
                    Quaternion lean = Quaternion.Euler(Rand(-11f, 11f), Rand(0f, 180f), Rand(-11f, 11f));
                    Vector3 foot = new Vector3(x, 0.05f, z + side);
                    Color stalk = Color.Lerp(new Color(0.55f, 0.58f, 0.24f), Crop * 0.92f, Rand(0f, 1f));
                    Color ear = Color.Lerp(Crop, new Color(0.88f, 0.72f, 0.33f), Rand(0f, 1f));
                    kit.Lathe(Matrix4x4.TRS(foot, lean, Vector3.one), new[] { new Vector2(0.012f, 0f), new Vector2(0.007f, h) }, 3, straw, (a, b0) => stalk);
                    kit.Lathe(Matrix4x4.TRS(foot + lean * new Vector3(0f, h, 0f), lean, Vector3.one), new[] { new Vector2(0.005f, 0f), new Vector2(0.024f, 0.07f), new Vector2(0.02f, 0.17f), new Vector2(0.002f, 0.27f) }, 4, straw, (a, b0) => ear);
                }
            }
            return kit.ToMesh("Field");
        }

        private static Mesh SawmillMesh()
        {
            var kit = new MeshKit();
            B(kit, new Vector3(0f, 0.1f, 0f), new Vector3(7f, 0.2f, 5.4f), Plank);
            foreach (float x in new[] { -3.2f, 3.2f })
                foreach (float z in new[] { -2.4f, 2.4f })
                    B(kit, new Vector3(x, 1.5f, z), new Vector3(0.24f, 2.8f, 0.24f), Oak);
            B(kit, new Vector3(0f, 3.05f, -1.35f), new Vector3(7.4f, 0.16f, 3.1f), Thatch);
            B(kit, new Vector3(0f, 3.05f, 1.35f), new Vector3(7.4f, 0.16f, 3.1f), Thatch * 0.92f);
            B(kit, new Vector3(0f, 3.25f, 0f), new Vector3(7.4f, 0.2f, 0.3f), Thatch * 0.8f);
            B(kit, new Vector3(-0.6f, 0.85f, 0f), new Vector3(3.6f, 0.16f, 1f), Oak); // the saw bench
            foreach (float x in new[] { -2f, 0.8f }) B(kit, new Vector3(x, 0.5f, 0f), new Vector3(0.2f, 0.7f, 0.9f), Oak);
            B(kit, new Vector3(-0.6f, 1.05f, 0f), new Vector3(3.2f, 0.26f, 0.26f), LogEnd);
            for (int i = 0; i < 6; i++) // the log pile
            {
                int row = i < 3 ? 0 : i < 5 ? 1 : 2;
                float z = (i < 3 ? i - 1f : i < 5 ? i - 3.5f : 0f) * 0.42f;
                B(kit, new Vector3(2.2f, 0.42f + row * 0.36f, z + 1.2f), new Vector3(2.6f, 0.36f, 0.36f), i % 2 == 0 ? LogEnd : Oak * 1.2f);
            }
            return kit.ToMesh("Sawmill");
        }

        private static Mesh MarketMesh()
        {
            var kit = new MeshKit();
            B(kit, new Vector3(0f, 0.06f, 0f), new Vector3(9f, 0.12f, 9f), Plank * 0.8f);
            foreach (Vector3 s in new[] { new Vector3(-2.6f, 0f, -2.4f), new Vector3(2.6f, 0f, -2.4f), new Vector3(0f, 0f, 2.6f) })
            {
                B(kit, s + new Vector3(0f, 0.55f, 0f), new Vector3(2.8f, 0.9f, 1.3f), Plank); // the counter
                foreach (float x in new[] { -1.4f, 1.4f })
                    foreach (float z in new[] { -0.8f, 0.8f })
                        B(kit, s + new Vector3(x, 1.25f, z), new Vector3(0.12f, 2.4f, 0.12f), Oak);
                for (int i = 0; i < 4; i++) // the striped awning
                    B(kit, s + new Vector3(-1.2f + i * 0.8f, 2.5f, 0f), new Vector3(0.8f, 0.08f, 2.1f), i % 2 == 0 ? Awning : AwningB);
                B(kit, s + new Vector3(-0.7f, 1.12f, 0f), new Vector3(0.5f, 0.3f, 0.5f), Crop);
                B(kit, s + new Vector3(0.6f, 1.12f, 0.1f), new Vector3(0.6f, 0.26f, 0.4f), LogEnd);
            }
            return kit.ToMesh("Market");
        }

        private static Mesh HeadquartersMesh()
        {
            var kit = new MeshKit();
            B(kit, new Vector3(0f, 0.3f, 0f), new Vector3(7f, 0.6f, 6f), Stone); // the stone footing
            B(kit, new Vector3(0f, 1.6f, 0f), new Vector3(6.4f, 2f, 5.4f), Plank); // the timber walls
            foreach (float x in new[] { -3.15f, 3.15f })
                foreach (float z in new[] { -2.65f, 2.65f })
                    B(kit, new Vector3(x, 1.6f, z), new Vector3(0.3f, 2.1f, 0.3f), Oak); // the corner posts
            B(kit, new Vector3(0f, 1.2f, -2.72f), new Vector3(1.3f, 1.8f, 0.08f), Oak * 0.7f); // the door
            for (int i = 0; i < 4; i++) // the roof, stepped up to its ridge
                B(kit, new Vector3(0f, 2.75f + i * 0.35f, 0f), new Vector3(6.9f - i * 0.2f, 0.35f, 5.9f - i * 1.4f), Thatch * (1f - i * 0.05f));
            B(kit, new Vector3(2.6f, 3.6f, -1.8f), new Vector3(0.12f, 6.6f, 0.12f), Oak); // the banner's pole
            B(kit, new Vector3(2.6f, 6.1f, -1.25f), new Vector3(0.06f, 1.4f, 1f), Banner); // the war banner
            B(kit, new Vector3(-2.2f, 0.95f, -3.2f), new Vector3(2.2f, 0.12f, 0.2f), Oak); // the spear rack
            for (int i = 0; i < 5; i++)
                B(kit, new Vector3(-3.1f + i * 0.45f, 1.5f, -3.25f), new Vector3(0.06f, 2.4f, 0.06f), i % 2 == 0 ? Iron : Oak);
            return kit.ToMesh("MilitaryHq");
        }

        /// <summary>
        /// An embassy (§22.12, AI.EmbassyBuilding): a small stone house of 6 × 5 m, plastered, a timber door to the front (+Z,
        /// towards the host's hall), a tiled roof and a flagpole; the owner's colours go on as their own pieces.
        /// </summary>
        public static Mesh EmbassyMesh()
        {
            if (embassy != null) return embassy;
            var kit = new MeshKit();
            Color plaster = new Color(0.82f, 0.78f, 0.68f), tiles = new Color(0.36f, 0.3f, 0.42f);
            B(kit, new Vector3(0f, 0.2f, 0f), new Vector3(6.4f, 0.4f, 5.4f), Stone); // the footing
            B(kit, new Vector3(0f, 2.1f, 0f), new Vector3(6f, 3.4f, 5f), plaster); // the walls
            foreach (float x in new[] { -2.9f, 2.9f })
                foreach (float z in new[] { -2.4f, 2.4f })
                    B(kit, new Vector3(x, 2.1f, z), new Vector3(0.35f, 3.5f, 0.35f), Stone); // the quoins
            Color door = Oak * 0.75f;
            door.a = 1f;
            B(kit, new Vector3(0f, 1.3f, 2.52f), new Vector3(1.3f, 2.2f, 0.08f), door); // the door
            B(kit, new Vector3(0f, 2.55f, 2.56f), new Vector3(1.7f, 0.25f, 0.12f), Stone); // its lintel
            foreach (float x in new[] { -1.9f, 1.9f })
                B(kit, new Vector3(x, 2.2f, 2.52f), new Vector3(0.9f, 0.9f, 0.06f), new Color(0.2f, 0.22f, 0.26f)); // windows
            for (int i = 0; i < 4; i++) // the roof, stepped up to its ridge
            {
                Color c = tiles * (1f - i * 0.05f);
                c.a = 1f;
                B(kit, new Vector3(0f, 3.95f + i * 0.3f, 0f), new Vector3(6.6f, 0.3f, 5.6f - i * 1.35f), c);
            }
            B(kit, new Vector3(0f, 5.2f, 0f), new Vector3(0.1f, 3.6f, 0.1f), Oak); // the flagpole
            embassy = kit.ToMesh("Embassy");
            return embassy;
        }

        private static Mesh ReceptionHallMesh()
        {
            var kit = new MeshKit();
            float hw = HallWidth * 0.5f, hl = HallLength * 0.5f, t = HallWall, h = HallHeight, side = (HallWidth - HallDoorWidth) * 0.5f;
            Color dark = Stone * 0.8f;
            dark.a = 1f;
            B(kit, new Vector3(0f, 0.15f, 0f), new Vector3(HallWidth + 0.6f, 0.3f, HallLength + 0.6f), dark); // the plinth
            B(kit, new Vector3(0f, 0.31f, 0f), new Vector3(HallWidth - 2f * t, 0.02f, HallLength - 2f * t), Plank); // the floor
            B(kit, new Vector3(0f, 0.33f, 0f), new Vector3(3f, 0.02f, HallLength - 4f), Banner); // a long red carpet to the far end
            // The long walls, solid below and above the high windows, piers between them
            const float sill = 4.2f, head = 5.8f;
            foreach (float x in new[] { -hw + t * 0.5f, hw - t * 0.5f })
            {
                B(kit, new Vector3(x, sill * 0.5f, 0f), new Vector3(t, sill, HallLength), Stone);
                B(kit, new Vector3(x, (head + h) * 0.5f, 0f), new Vector3(t, h - head, HallLength), Stone);
                for (int i = 0; i <= 6; i++) // five windows a side
                {
                    float z = -hl + 1f + i * (HallLength - 2f) / 6f;
                    B(kit, new Vector3(x, (sill + head) * 0.5f, z), new Vector3(t, head - sill, i == 0 || i == 6 ? 2f : 1.2f), Stone);
                }
                B(kit, new Vector3(x, sill, 0f), new Vector3(t + 0.2f, 0.15f, HallLength), dark); // the sill course
            }
            // The back wall and the front with its door
            B(kit, new Vector3(0f, h * 0.5f, hl - t * 0.5f), new Vector3(HallWidth, h, t), Stone);
            B(kit, new Vector3(-hw + side * 0.5f, h * 0.5f, -hl + t * 0.5f), new Vector3(side, h, t), Stone);
            B(kit, new Vector3(hw - side * 0.5f, h * 0.5f, -hl + t * 0.5f), new Vector3(side, h, t), Stone);
            B(kit, new Vector3(0f, (h + HallDoorHeight) * 0.5f, -hl + t * 0.5f), new Vector3(HallDoorWidth, h - HallDoorHeight, t), Stone);
            B(kit, new Vector3(0f, HallDoorHeight + 0.2f, -hl - 0.05f), new Vector3(HallDoorWidth + 0.8f, 0.4f, t + 0.3f), Oak); // the door's lintel beam
            foreach (float x in new[] { -HallDoorWidth * 0.5f - 0.2f, HallDoorWidth * 0.5f + 0.2f })
                B(kit, new Vector3(x, HallDoorHeight * 0.5f, -hl - 0.05f), new Vector3(0.4f, HallDoorHeight, t + 0.3f), Oak); // its posts
            // Buttresses at the corners
            foreach (float x in new[] { -hw, hw })
                foreach (float z in new[] { -hl, hl })
                    B(kit, new Vector3(x, h * 0.55f, z), new Vector3(1.2f, h * 1.1f, 1.2f), dark);
            // Pillars down the hall, beams across it; the roof in slabs stepped up to the ridge
            for (int i = 1; i < 6; i++)
            {
                float z = -hl + i * HallLength / 6f;
                foreach (float x in new[] { -hw + 2.4f, hw - 2.4f }) B(kit, new Vector3(x, h * 0.5f, z), new Vector3(0.6f, h, 0.6f), Oak);
                B(kit, new Vector3(0f, h - 0.3f, z), new Vector3(HallWidth - 2f * t, 0.4f, 0.4f), Oak);
            }
            Color tiles = new Color(0.42f, 0.22f, 0.16f);
            for (int i = 0; i < 6; i++)
            {
                Color c = tiles * (1f - i * 0.04f);
                c.a = 1f;
                B(kit, new Vector3(0f, h + 0.2f + i * 0.45f, 0f), new Vector3(HallWidth + 1f - i * 2.6f, 0.45f, HallLength + 1f), c);
            }
            // Banners by the door; the throne's dais at the far end (empty: the hall's builder comes later)
            foreach (float x in new[] { -HallDoorWidth * 0.5f - 1.6f, HallDoorWidth * 0.5f + 1.6f })
            {
                B(kit, new Vector3(x, 3.4f, -hl - 0.4f), new Vector3(1.3f, 3.2f, 0.06f), Banner);
                B(kit, new Vector3(x, 5.05f, -hl - 0.4f), new Vector3(1.6f, 0.12f, 0.12f), Iron);
            }
            B(kit, new Vector3(0f, 0.5f, hl - 2.5f), new Vector3(6f, 0.4f, 3f), dark);
            return kit.ToMesh("ReceptionHall");
        }
    }
}
