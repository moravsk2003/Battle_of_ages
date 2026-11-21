using System.Collections.Generic;
using UnityEngine;
using TMPro;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.InputSystem;
using BattleOfAges.RTS;
using BattleOfAges.Utils;

namespace BattleOfAges.UI
{
    /// <summary>
    /// Own and foreign in first person (docs/GAME_DESIGN.md §11.5): a small chevron of the side's colour over each head
    /// (the map rings' colours: own blue, camps red, kingdoms warm), within NearMetres, shrinking away towards its end;
    /// held Alt (KeyAction.ShowMarkers) shows everyone in view up to FarMetres, never under a few pixels, with rank and
    /// side written under the nearest. The enemy in front of the sight gets a ring of its colour at its feet and a bigger
    /// chevron. Drawn instanced from the unit grid each frame, only for the first-person camera: no objects per unit.
    /// </summary>
    public sealed class HudUnitMarkers : MonoBehaviour
    {
        public const float NearMetres = 30f, FadeFrom = 20f, FarMetres = 120f, AimMetres = 25f, AimDegrees = 6f;
        private const float ChevronMetres = 0.4f, MinPixels = 10f, HeadHeight = 2f;
        private const int MaxLabels = 24;

        private static Mesh chevron, ring;
        private readonly Dictionary<Color, List<Matrix4x4>> chevrons = new Dictionary<Color, List<Matrix4x4>>();
        private readonly Dictionary<Color, List<Matrix4x4>> rings = new Dictionary<Color, List<Matrix4x4>>();
        private readonly Matrix4x4[] chunk = new Matrix4x4[1023];
        private readonly List<(int id, float distance, float size, Vector3 at)> named = new List<(int, float, float, Vector3)>();

        private Canvas canvas;
        private readonly List<TMP_Text> labels = new List<TMP_Text>();

        // What each grid id is, looked up once per owner (as TeamMarkers does)
        private Component[] seen = new Component[0];
        private UnitProgress[] progress = new UnitProgress[0];
        private NpcResourceGatherer[] gatherers = new NpcResourceGatherer[0];

        /// <summary>Chevrons, written names and the aimed-at enemy (grid id, -1 none) in the last frame (tests).</summary>
        public int LastChevrons { get; private set; }
        public int LastLabels { get; private set; }
        public int LastAimed { get; private set; } = -1;
        public static HudUnitMarkers Instance { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (FindFirstObjectByType<HudUnitMarkers>() != null) return;
            var go = new GameObject("HudUnitMarkers");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<HudUnitMarkers>();
        }

        private void Awake() { if (Instance == null) Instance = this; }

        /// <summary>
        /// A chevron's size at this distance: its own size up close, shrinking to nothing from FadeFrom to NearMetres; with
        /// Alt held, up to FarMetres and never under MinPixels (metresPerPixel: of the view at one metre).
        /// </summary>
        public static float ChevronSize(float distance, bool showAll, float metresPerPixel)
        {
            if (showAll)
                return distance > FarMetres ? 0f : Mathf.Max(ChevronMetres, MinPixels * metresPerPixel * distance);
            if (distance >= NearMetres) return 0f;
            float fade = distance <= FadeFrom ? 1f : 1f - (distance - FadeFrom) / (NearMetres - FadeFrom);
            return ChevronMetres * fade;
        }

        /// <summary>A side's name as a label says it: own, a camp, a kingdom's name.</summary>
        public static string SideName(int team)
        {
            if (team == UnitSpatialGrid.TeamPlayer) return Loc.Pick("свої", "own");
            if (team == UnitSpatialGrid.TeamHostile) return Loc.Pick("розбійники", "raiders");
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && k.Team == team) return k.KingdomName;
            return Loc.Pick("королівство", "kingdom");
        }

        /// <summary>The enemy of this side most straight ahead of the eye within range and the angle, or -1.</summary>
        public static int Aimed(Vector3 eye, Vector3 forward, int myTeam, float range = AimMetres, float maxDegrees = AimDegrees)
        {
            var buffer = AimBuffer;
            int n = UnitSpatialGrid.QueryEnemies(eye, range, myTeam, buffer);
            float bestCos = Mathf.Cos(maxDegrees * Mathf.Deg2Rad);
            int best = -1;
            forward.Normalize();
            for (int i = 0; i < n; i++)
            {
                int id = buffer[i];
                if (UnitSpatialGrid.Radius(id) > 1.5f) continue; // a kingdom's hall
                Vector3 to = UnitSpatialGrid.Position(id) + Vector3.up * 1.1f - eye;
                float d = to.magnitude;
                if (d < 0.01f) continue;
                // Close by, a body fills more of the view: its width counts in the angle
                float cos = Vector3.Dot(to / d, forward) + Mathf.Clamp01(0.5f / d) * 0.02f;
                if (cos > bestCos) { bestCos = cos; best = id; }
            }
            return best;
        }

        private static readonly int[] AimBuffer = new int[128];

        private void LateUpdate()
        {
            LastChevrons = LastLabels = 0;
            LastAimed = -1;
            Camera cam = ViewCamera.Current;
            bool firstPerson = cam != null && !cam.orthographic && Managers.GameContext.Player != null;
            if (!firstPerson) { HideLabels(0); return; }
            SubmitFor(cam, KeybindsManager.GetKeyHeld(KeyAction.ShowMarkers) && !GameWindows.AnyModalOpen);
        }

        /// <summary>Queues this frame's chevrons, rings and labels as seen by this first-person camera.</summary>
        public void SubmitFor(Camera cam, bool showAll)
        {
            if (chevron == null) { chevron = MakeChevron(); ring = TeamMarkers.MakeRing(0.62f, 1f, 32); }
            foreach (var list in chevrons.Values) list.Clear();
            foreach (var list in rings.Values) list.Clear();
            named.Clear();
            UnitSpatialGrid.EnsureCurrent();
            Grow(UnitSpatialGrid.Capacity);

            Vector3 eye = cam.transform.position;
            Quaternion facing = cam.transform.rotation;
            float metresPerPixel = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1f, Screen.height);
            float reach = showAll ? FarMetres : NearMetres, reachSqr = reach * reach;
            Plane[] frustum = GeometryUtility.CalculateFrustumPlanes(cam);
            int aimed = Aimed(eye, cam.transform.forward, UnitSpatialGrid.TeamPlayer);
            LastAimed = aimed;
            byte[] alive = UnitSpatialGrid.AliveArray;
            for (int id = 0; id < UnitSpatialGrid.Capacity; id++)
            {
                if (alive[id] == 0) continue;
                Vector3 at = UnitSpatialGrid.Position(id);
                Vector3 d = at - eye;
                float sqr = d.x * d.x + d.z * d.z;
                if (sqr > reachSqr) continue;
                if (UnitSpatialGrid.Radius(id) > 1.5f) continue; // a kingdom's hall is in the grid too
                Color side = TeamMarkers.SideColour(UnitSpatialGrid.Team(id));
                if (side.a <= 0f) continue; // wildlife
                Component owner = UnitSpatialGrid.Owner(id);
                if (owner == null) continue;
                // Where the body is now: the grid has it as of the frame's first query, and a unit walking since is off by its step
                at = owner.transform.position;
                Vector3 head = at + Vector3.up * HeadHeight;
                if (!GeometryUtility.TestPlanesAABB(frustum, new Bounds(head - Vector3.up * 1f, new Vector3(1f, 2.6f, 1f)))) continue;
                if (seen[id] != owner) Learn(id, owner);
                if (gatherers[id] != null && gatherers[id].IsInsideMine) continue; // out of sight

                float distance = Mathf.Sqrt(sqr);
                float size = ChevronSize(distance, showAll, metresPerPixel);
                if (id == aimed)
                {
                    size = Mathf.Max(size, ChevronMetres) * 1.6f;
                    Add(rings, side, Matrix4x4.TRS(owner.transform.position + Vector3.up * 0.15f, Quaternion.identity, new Vector3(0.85f, 1f, 0.85f)));
                }
                if (size <= 0.001f) continue;
                LastChevrons++;
                // The tip just over the head whatever the size (a far one drawn bigger grows upwards, not off the head)
                Add(chevrons, side, Matrix4x4.TRS(head + Vector3.up * (0.4f * size), facing, Vector3.one * size));
                if (showAll || id == aimed) named.Add((id, id == aimed ? -1f : distance, size, at));
            }
            Draw(chevron, chevrons, cam);
            Draw(ring, rings, cam);
            WriteLabels(cam);
        }

        private void WriteLabels(Camera cam)
        {
            named.Sort((a, b) => a.distance.CompareTo(b.distance));
            int shown = 0;
            for (int i = 0; i < named.Count && shown < MaxLabels; i++)
            {
                int id = named[i].id;
                // Over the chevron, not across the face
                Vector3 screen = cam.WorldToScreenPoint(named[i].at + Vector3.up * (HeadHeight + 0.8f * named[i].size));
                if (screen.z <= 0f) continue;
                TMP_Text t = Label(shown);
                t.text = LabelText(id);
                t.color = TeamMarkers.SideColour(UnitSpatialGrid.Team(id));
                t.rectTransform.parent.position = new Vector3(screen.x, screen.y + 2f, 0f);
                shown++;
            }
            LastLabels = shown;
            HideLabels(shown);
        }

        private string LabelText(int id)
        {
            UnitProgress p = progress[id];
            string what = p == null ? Loc.Pick("боєць", "fighter")
                        : p.IsHero ? Loc.Pick("герой", "hero")
                        : gatherers[id] != null && p.Rank == UnitRank.Person ? Loc.Pick("робітник", "worker")
                        : HeroUI.RankName(p.Rank);
            return $"{what} · {SideName(UnitSpatialGrid.Team(id))}";
        }

        private TMP_Text Label(int i)
        {
            if (canvas == null)
            {
                canvas = UiTheme.CreateCanvas("UnitMarkersCanvas", 4);
                canvas.transform.SetParent(transform, false);
            }
            while (labels.Count <= i)
            {
                RectTransform r = UiTheme.Rect(canvas.transform, "Name" + labels.Count, new Vector2(0f, 0f), Vector2.zero, new Vector2(260f, 24f));
                r.pivot = new Vector2(0.5f, 0f);
                TMP_Text t = UiTheme.Label(r, "Text", "", 15, TextAnchor.LowerCenter, Color.white);
                LocText.Detach(t);
                t.raycastTarget = false;
                labels.Add(t);
            }
            TMP_Text label = labels[i];
            if (!label.transform.parent.gameObject.activeSelf) label.transform.parent.gameObject.SetActive(true);
            return label;
        }

        private void HideLabels(int from)
        {
            for (int i = from; i < labels.Count; i++)
            {
                GameObject g = labels[i].transform.parent.gameObject;
                if (g.activeSelf) g.SetActive(false);
            }
        }

        private void Learn(int id, Component owner)
        {
            seen[id] = owner;
            progress[id] = owner.GetComponent<UnitProgress>();
            gatherers[id] = owner.GetComponent<NpcResourceGatherer>();
        }

        private void Grow(int n)
        {
            if (seen.Length >= n) return;
            int size = Mathf.Max(n, seen.Length * 2);
            System.Array.Resize(ref seen, size);
            System.Array.Resize(ref progress, size);
            System.Array.Resize(ref gatherers, size);
        }

        private static void Add(Dictionary<Color, List<Matrix4x4>> batches, Color c, Matrix4x4 m)
        {
            if (!batches.TryGetValue(c, out List<Matrix4x4> list)) batches[c] = list = new List<Matrix4x4>();
            list.Add(m);
        }

        private void Draw(Mesh mesh, Dictionary<Color, List<Matrix4x4>> batches, Camera cam)
        {
            foreach (KeyValuePair<Color, List<Matrix4x4>> kv in batches)
            {
                if (kv.Value.Count == 0) continue;
                Material mat = RuntimeShaders.UnlitMaterial(kv.Key);
                if (mat == null) return;
                mat.enableInstancing = true;
                var rp = new RenderParams(mat) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false, camera = cam };
                for (int start = 0; start < kv.Value.Count; start += chunk.Length)
                {
                    int count = Mathf.Min(chunk.Length, kv.Value.Count - start);
                    kv.Value.CopyTo(start, chunk, 0, count);
                    Graphics.RenderMeshInstanced(rp, mesh, 0, chunk, count);
                }
            }
        }

        /// <summary>A chevron pointing down at the head, 1 across, both faces (turned to the camera).</summary>
        private static Mesh MakeChevron()
        {
            var m = new Mesh
            {
                name = "SideChevron",
                vertices = new[]
                {
                    new Vector3(-0.5f, 0.35f, 0f), new Vector3(-0.28f, 0.35f, 0f), new Vector3(0f, -0.05f, 0f),
                    new Vector3(0.28f, 0.35f, 0f), new Vector3(0.5f, 0.35f, 0f), new Vector3(0f, -0.4f, 0f)
                },
                // the left arm, the right arm (0-1-2-5, 2-3-4-5), each face twice
                triangles = new[] { 0, 1, 2, 0, 2, 5, 2, 3, 4, 2, 4, 5, 2, 1, 0, 5, 2, 0, 4, 3, 2, 5, 4, 2 }
            };
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }
    }
}
