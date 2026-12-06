using System;
using System.Collections.Generic;
using UnityEngine;

namespace BattleOfAges.Utils
{
    /// <summary>
    /// A model made in Blender, converted for the game (docs/MODELS.md): the body and each moving part as one mesh with
    /// colour and surface per vertex (like MeshKit), empty sockets, and one merged distant mesh. Made in the editor by
    /// BlenderMeshImportTool from Assets/Models/&lt;Category&gt;/&lt;Name&gt;.fbx, saved to
    /// Resources/Models/&lt;Category&gt;/&lt;Name&gt;.asset with the meshes inside; Spawn builds it on the shared prop material.
    /// </summary>
    public sealed class ImportedModel : ScriptableObject
    {
        public const string ResourcesFolder = "Models";

        /// <summary>A mesh with its frame: Parent is the part it hangs on ("" = the model root), the pose is relative to it.</summary>
        [Serializable]
        public sealed class Part
        {
            public string Name;
            public string Parent = "";
            public Vector3 Position;
            public Quaternion Rotation = Quaternion.identity;
            public Mesh Mesh;
        }

        /// <summary>An empty point of action (muzzle, smoke hole, hand); its +Y (transform.up) is the Blender empty's +Z, where the action points.</summary>
        [Serializable]
        public sealed class Socket
        {
            public string Name;
            public string Parent = "";
            public Vector3 Position;
            public Quaternion Rotation = Quaternion.identity;
        }

        public string Category = "";
        /// <summary>Parts[0] is the body (in the model root's frame); the rest move.</summary>
        public List<Part> Parts = new List<Part>();
        public List<Socket> Sockets = new List<Socket>();
        /// <summary>Everything merged in the root frame, simplified (or the model's own _Far object).</summary>
        public Mesh Far;
        public int NearTriangles, FarTriangles;
        /// <summary>Bounds of the near meshes in the root frame, metres.</summary>
        public Bounds Bounds;
        /// <summary>
        /// Baked texture set (Assets/Models/&lt;Category&gt;/&lt;Name&gt;_BaseColor / _Normal / _ORM .png next to the FBX); without a
        /// base map the model is drawn from its per-vertex colour and surface like MeshKit.
        /// </summary>
        public Texture2D BaseMap, NormalMap, OrmMap;

        /// <summary>
        /// Bone names of a skinned model (an animal on its armature; "" = the model root), indices of its meshes' bone
        /// weights; empty for rigid models. SpawnSkinned binds them to the game's joints of the same names.
        /// </summary>
        public List<string> Bones = new List<string>();
        public bool Skinned => Bones.Count > 0;

        [NonSerialized] private Material texturedMaterial;
        [NonSerialized] private Dictionary<Mesh, Mesh> boundMeshes;

        public static ImportedModel Load(string category, string name) => UnityEngine.Resources.Load<ImportedModel>($"{ResourcesFolder}/{category}/{name}");

        public Part FindPart(string name) => Parts.Find(p => p.Name == name);

        /// <summary>Held and worn things are drawn clean; props, buildings and creatures out in the weather (rust, moss, mud low down).</summary>
        public Material Material
        {
            get
            {
                Material shared = Category == "Weapons" || Category == "Armor" ? MeshKit.ItemMaterial() : MeshKit.PropMaterial();
                if (BaseMap == null) return shared;
                if (texturedMaterial != null) return texturedMaterial;
                // The same shader in its textured mode (no new variant: the switch is a material value), one per model
                texturedMaterial = new Material(shared) { name = "MAT_Model_" + name, enableInstancing = true };
                texturedMaterial.SetFloat("_Textured", 1f);
                texturedMaterial.SetTexture("_BaseMap", BaseMap);
                if (NormalMap != null) texturedMaterial.SetTexture("_BumpMap", NormalMap);
                if (OrmMap != null) texturedMaterial.SetTexture("_OrmMap", OrmMap);
                return texturedMaterial;
            }
        }

        /// <summary>
        /// The model under parent: one object per part (named as in Blender, nested as there), sockets as empty transforms,
        /// "Far" with the merged mesh, and a LODGroup that switches to it below nearScreenHeight of the screen height.
        /// </summary>
        public GameObject Spawn(Transform parent, string objectName, float nearScreenHeight = 0.05f)
        {
            var root = new GameObject(objectName);
            root.transform.SetParent(parent, false);
            var frames = new Dictionary<string, Transform> { [""] = root.transform };
            var near = new List<Renderer>();
            Material material = Material;

            for (int i = 0; i < Parts.Count; i++)
            {
                Part p = Parts[i];
                Transform t;
                if (i == 0) t = root.transform; // the body is drawn on the root itself
                else
                {
                    t = new GameObject(p.Name).transform;
                    t.SetParent(frames.TryGetValue(p.Parent, out Transform up) ? up : root.transform, false);
                    t.localPosition = p.Position;
                    t.localRotation = p.Rotation;
                }
                frames[p.Name] = t;
                if (p.Mesh == null) continue;
                GameObject holder = i == 0 ? new GameObject("Body") : t.gameObject;
                if (i == 0) holder.transform.SetParent(root.transform, false);
                holder.AddComponent<MeshFilter>().sharedMesh = p.Mesh;
                MeshRenderer mr = holder.AddComponent<MeshRenderer>();
                mr.sharedMaterial = material;
                near.Add(mr);
            }

            foreach (Socket s in Sockets)
            {
                var t = new GameObject(s.Name).transform;
                t.SetParent(frames.TryGetValue(s.Parent, out Transform up) ? up : root.transform, false);
                t.localPosition = s.Position;
                t.localRotation = s.Rotation;
            }

            if (Far != null)
            {
                var far = new GameObject("Far");
                far.transform.SetParent(root.transform, false);
                far.AddComponent<MeshFilter>().sharedMesh = Far;
                MeshRenderer fr = far.AddComponent<MeshRenderer>();
                fr.sharedMaterial = material;
                LODGroup lod = root.AddComponent<LODGroup>();
                lod.SetLODs(new[] { new LOD(nearScreenHeight, near.ToArray()), new LOD(0.004f, new Renderer[] { fr }) });
                lod.RecalculateBounds();
            }
            return root;
        }

        /// <summary>
        /// A skinned model on joints the game already built under visualRoot (named as the Blender bones; a bone not found
        /// there, e.g. the armature's root, is the visual root): one SkinnedMeshRenderer per mesh, named as in Blender
        /// (&lt;Model&gt;_Body, its parts, &lt;Model&gt;_Far and parts whose name ends in "Far"), and a LODGroup on visualRoot
        /// (near above nearScreenHeight, distant down to cullScreenHeight). Call it with the joints in their rest pose:
        /// the bind poses are taken from them once per model (every specimen shares its rest pose). Skinned parts are
        /// expected in the model root's frame (Blender: parented to the armature without an offset).
        /// </summary>
        public SkinnedMeshRenderer[] SpawnSkinned(Transform visualRoot, float nearScreenHeight, float cullScreenHeight)
        {
            var joints = visualRoot.GetComponentsInChildren<Transform>(true);
            var bones = new Transform[Bones.Count];
            for (int i = 0; i < bones.Length; i++)
            {
                bones[i] = visualRoot;
                if (Bones[i].Length == 0) continue;
                foreach (Transform t in joints)
                    if (t != visualRoot && t.name == Bones[i]) { bones[i] = t; break; }
            }
            Material material = Material;
            var made = new List<SkinnedMeshRenderer>();
            var near = new List<Renderer>();
            var far = new List<Renderer>();

            SkinnedMeshRenderer Make(string objectName, Mesh mesh)
            {
                var go = new GameObject(objectName);
                go.transform.SetParent(visualRoot, false);
                var smr = go.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = Bound(mesh, bones, visualRoot);
                smr.bones = bones;
                smr.rootBone = visualRoot;
                Bounds b = mesh.bounds;
                b.Expand(0.3f); // room for the gait
                smr.localBounds = b;
                smr.sharedMaterial = material;
                made.Add(smr);
                return smr;
            }

            for (int i = 0; i < Parts.Count; i++)
            {
                Part p = Parts[i];
                if (p.Mesh == null) continue;
                SkinnedMeshRenderer smr = Make(p.Name, p.Mesh);
                (i > 0 && p.Name.EndsWith("Far", StringComparison.Ordinal) ? far : near).Add(smr);
            }
            if (Far != null) far.Insert(0, Make(name + "_Far", Far));
            LODGroup lod = visualRoot.gameObject.AddComponent<LODGroup>();
            lod.SetLODs(far.Count > 0
                ? new[] { new LOD(nearScreenHeight, near.ToArray()), new LOD(cullScreenHeight, far.ToArray()) }
                : new[] { new LOD(cullScreenHeight, near.ToArray()) });
            lod.RecalculateBounds();
            return made.ToArray();
        }

        /// <summary>The model's mesh with bind poses from the joints' rest pose (a copy per mesh, made once).</summary>
        private Mesh Bound(Mesh mesh, Transform[] bones, Transform visualRoot)
        {
            boundMeshes ??= new Dictionary<Mesh, Mesh>();
            if (boundMeshes.TryGetValue(mesh, out Mesh bound) && bound != null) return bound;
            bound = Instantiate(mesh);
            bound.name = mesh.name;
            var bindposes = new Matrix4x4[bones.Length];
            for (int i = 0; i < bones.Length; i++) bindposes[i] = bones[i].worldToLocalMatrix * visualRoot.localToWorldMatrix;
            bound.bindposes = bindposes;
            boundMeshes[mesh] = bound;
            return bound;
        }

        /// <summary>The transform of a part or socket in a spawned model (by its Blender name).</summary>
        public static Transform Find(GameObject spawned, string name)
        {
            foreach (Transform t in spawned.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }
    }
}
