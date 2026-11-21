using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Building;
using BattleOfAges.RTS;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.AI
{
    /// <summary>
    /// An embassy standing in the world (docs/GAME_DESIGN.md §22.12): a small stone house with its owner's banner on a plot the
    /// host gives by its hall - the player's town hall, or a king's in sight. It is the body of a DiplomacyEmbassy record (made
    /// again after a load, gone when the embassy closes); not one of the player's buildings, so it is in no build list, but solid
    /// to everyone (World.SolidProps). Far kings' embassies are only data.
    /// </summary>
    public sealed class EmbassyBuilding : MonoBehaviour
    {
        public const float Width = 6f, Depth = 5f, Height = 4f;
        private static readonly List<EmbassyBuilding> all = new List<EmbassyBuilding>();
        public static IReadOnlyList<EmbassyBuilding> All => all;
        private static float syncClock;
        private static readonly Collider[] overlap = new Collider[16];

        public int Owner { get; private set; }
        public int Host { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { all.Clear(); syncClock = 0f; }

        private void OnEnable() { if (!all.Contains(this)) all.Add(this); }
        private void OnDisable() => all.Remove(this);
        private void OnDestroy() => SolidProps.Remove(this);

        /// <summary>Once a second (WorldClockDriver): every finished embassy by a hall in the scene has its house; a closed one's goes.</summary>
        public static void Sync(float dt)
        {
            syncClock -= dt;
            if (syncClock > 0f) return;
            syncClock = 1f;
            if (!Diplomacy.Active && all.Count == 0) return;
            foreach (DiplomacyEmbassy e in Diplomacy.State.EmbassyBuildings)
            {
                if (e.ReadyAt > Combat.WorldClock.GameHours || Find(e.Owner, e.Host) != null) continue;
                if (!HallOf(e.Host, out Vector3 hall)) continue;
                if (!e.HasSpot)
                {
                    if (!FindPlot(hall, out e.Spot, out e.Yaw)) continue; // (no room yet: another try next second)
                    e.HasSpot = true;
                }
                Spawn(e);
            }
            foreach (EmbassyBuilding b in all.ToArray())
                if (b != null && Diplomacy.EmbassyOf(b.Owner, b.Host) == null) Destroy(b.gameObject);
        }

        public static EmbassyBuilding Find(int owner, int host)
        {
            foreach (EmbassyBuilding b in all) if (b != null && b.Owner == owner && b.Host == host) return b;
            return null;
        }

        /// <summary>The host's hall in the scene: the player's town hall, or a real king's (none: a far king, data only).</summary>
        private static bool HallOf(int host, out Vector3 at)
        {
            at = default;
            if (host == UnitSpatialGrid.TeamPlayer)
            {
                if (TownHall.Current == null) return false;
                at = TownHall.Current.transform.position;
                return true;
            }
            foreach (NpcKingdom k in NpcKingdom.All)
                if (k != null && k.Team == host && !k.IsDefeated) { at = k.Home; return true; }
            return false;
        }

        /// <summary>
        /// The host's plot (§22.12, "the host gives it"): the nearest free, dry, level square on rings round its hall, clear of
        /// buildings, rocks and trees, facing the hall.
        /// </summary>
        public static bool FindPlot(Vector3 hall, out Vector3 spot, out float yaw)
        {
            for (float r = 16f; r <= 48f; r += 4f)
                for (int i = 0; i < 16; i++)
                {
                    float a = (i * 22.5f + r * 7f) * Mathf.Deg2Rad;
                    Vector3 p = hall + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r;
                    if (!Clear(p)) continue;
                    p.y = RtsUnit.GetTerrainHeight(p);
                    Vector3 toHall = hall - p;
                    toHall.y = 0f;
                    yaw = Quaternion.LookRotation(toHall).eulerAngles.y;
                    spot = p;
                    return true;
                }
            spot = default;
            yaw = 0f;
            return false;
        }

        private static bool Clear(Vector3 p)
        {
            const float half = 4.2f;
            if (Lakes.InWater(p.x, p.z, half)) return false;
            if (WorldSettings.Bounded && !WorldSettings.Inside(p, 40f)) return false;
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (Vector2 c in new[] { new Vector2(-half, -half), new Vector2(half, -half), new Vector2(-half, half), new Vector2(half, half), Vector2.zero })
            {
                float h = RtsUnit.GetTerrainHeight(new Vector3(p.x + c.x, 0f, p.z + c.y));
                lo = Mathf.Min(lo, h);
                hi = Mathf.Max(hi, h);
            }
            if (hi - lo > 1.2f) return false; // a hillside
            if (Footprints.Inside(new Vector3(p.x, lo, p.z), half + 1f, out _) || SolidProps.Inside(new Vector3(p.x, lo, p.z), half, out _)) return false;
            int n = Physics.OverlapBoxNonAlloc(new Vector3(p.x, lo + 2.5f, p.z), new Vector3(half, 2f, half), overlap);
            for (int i = 0; i < n; i++)
            {
                Collider c = overlap[i];
                if (c == null || c.isTrigger || c is CharacterController || BuildingPlacementSystem.IsTerrainCollider(c)) continue;
                return false;
            }
            return true;
        }

        private static EmbassyBuilding Spawn(DiplomacyEmbassy e)
        {
            var go = new GameObject($"Embassy_{Diplomacy.NameOf(e.Owner)}_in_{Diplomacy.NameOf(e.Host)}");
            go.transform.SetPositionAndRotation(e.Spot, Quaternion.Euler(0f, e.Yaw, 0f));
            EmbassyBuilding b = go.AddComponent<EmbassyBuilding>();
            b.Owner = e.Owner;
            b.Host = e.Host;
            BoxCollider box = go.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, Height * 0.5f, 0f);
            box.size = new Vector3(Width, Height, Depth);
            if (Application.isPlaying)
            {
                Material look = MeshKit.PropMaterial();
                if (look != null)
                {
                    var model = new GameObject("Model");
                    model.transform.SetParent(go.transform, false);
                    model.AddComponent<MeshFilter>().sharedMesh = ZoneBuildingBuilder.EmbassyMesh();
                    model.AddComponent<MeshRenderer>().sharedMaterial = look;
                }
                Flag(go.transform, TeamMarkers.SideColour(e.Owner));
            }
            SolidProps.Set(b, e.Spot, Mathf.Max(Width, Depth) * 0.5f + 0.3f);
            return b;
        }

        /// <summary>The owner's colours over the door: whose embassy it is, seen from afar.</summary>
        private static void Flag(Transform house, Color colour)
        {
            GameObject cloth = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(cloth.GetComponent<Collider>());
            cloth.name = "EmbassyFlag";
            cloth.transform.SetParent(house, false);
            cloth.transform.localPosition = new Vector3(0.9f, Height + 2.6f, 0f);
            cloth.transform.localScale = new Vector3(1.6f, 1.1f, 0.05f);
            cloth.GetComponent<Renderer>().sharedMaterial = RuntimeShaders.UnlitMaterial(colour);
            GameObject banner = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(banner.GetComponent<Collider>());
            banner.name = "EmbassyBanner";
            banner.transform.SetParent(house, false);
            banner.transform.localPosition = new Vector3(0f, 3.2f, Depth * 0.5f + 0.06f); // over the door, under the eaves
            banner.transform.localScale = new Vector3(1.4f, 0.85f, 0.04f);
            banner.GetComponent<Renderer>().sharedMaterial = RuntimeShaders.UnlitMaterial(colour);
        }
    }
}
