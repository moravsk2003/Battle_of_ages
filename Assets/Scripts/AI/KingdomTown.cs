using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.RTS;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.AI
{
    /// <summary>
    /// What an NPC kingdom's hall has round it: houses, fields, a sawmill, mines and from hall III a ring of walls with four
    /// ways through. How much stands follows its people and its hall (Wanted), where it stands follows its name, so the same
    /// town comes back each time the kingdom turns real and nothing needs saving. Houses, the sawmill, the mines and the ring's
    /// segments can be broken (KingdomTownPart, the health of the player's like buildings; a segment only by those that can
    /// harm walls): a ruin is kept in the kingdom's economy (KingdomEconomy.Ruins, so in its state near and far), holds its
    /// work up and rises again in its turn. A standing segment stops a blow across it (Blocked): a sword goes round by a way
    /// or through a breach (docs/GAME_DESIGN.md §18.4).
    /// </summary>
    public sealed class KingdomTown : MonoBehaviour
    {
        public enum Kind { House, Field, Sawmill, Mine, Wall, Pier }

        private struct Spot { public Kind Kind; public Vector3 At; public float Yaw, Half; public int Segment; }

        private const int MaxHouses = 24, MaxFields = 8, MaxSawmills = 2, MaxMines = 2, RaisedPerFrame = 3;
        /// <summary>The ring: whole wall segments from pier to pier, a way through on each of the four axes, GateSegments each side of it.</summary>
        public const int RingSegments = 96;
        private const int GateSegments = 2;
        private const float RingStep = 360f / RingSegments;
        /// <summary>From the hall to the piers; the segments are WallBuilder.Length long, so nothing shows between them.</summary>
        public static readonly float WallRingRadius = WallBuilder.Length * 0.5f / Mathf.Sin(RingStep * 0.5f * Mathf.Deg2Rad);
        /// <summary>How far from the wall's line a unit heading through a way lines up, and half the way's width it may be off its axis.</summary>
        private const float GateApproach = 4f;
        private static readonly float GateHalfWidth = GateSegments * WallBuilder.Length;

        /// <summary>Ground every standing town holds: no tree grows on it (ProceduralBiomeChunk).</summary>
        private static readonly List<KingdomTown> towns = new List<KingdomTown>();

        private NpcKingdom kingdom;
        private readonly List<Spot>[] plan = new List<Spot>[6];
        private readonly int[] raised = new int[6];
        private readonly List<Spot> claimed = new List<Spot>();
        private Vector2 centre;
        private readonly bool[] segmentUp = new bool[RingSegments];
        private readonly List<Mesh> ownMeshes = new List<Mesh>();
        /// <summary>What stands of each kind, by its place in the plan (null: not raised, or in ruins).</summary>
        private readonly List<GameObject>[] built = { new List<GameObject>(), new List<GameObject>(), new List<GameObject>(), new List<GameObject>(), new List<GameObject>(), new List<GameObject>() };
        private int lastRuins = -1;

        public static int RuinCode(Kind kind, int index) => (int)kind * 1000 + index;
        public static Kind KindOf(int code) => (Kind)(code / 1000);
        public static int IndexOf(int code) => code % 1000;

        /// <summary>What a ruin of a kind takes to rise again: the wood of the player's like building.</summary>
        public static int RepairWood(Kind kind) => Building.BuildingData.GetDefinition(LikeBuilding(kind)).WoodCost;

        private static Building.BuildingType LikeBuilding(Kind kind) => kind switch
        {
            Kind.House => Building.BuildingType.WorkerHouse,
            Kind.Sawmill => Building.BuildingType.Sawmill,
            Kind.Mine => Building.BuildingType.Mine,
            _ => Building.BuildingType.CastleWall
        };

        /// <summary>A kind that can be broken (fields are trodden, piers are part of the segments).</summary>
        public static bool Breakable(Kind kind) => kind == Kind.House || kind == Kind.Sawmill || kind == Kind.Mine || kind == Kind.Wall;

        /// <summary>A segment of a town's ring (only those that can harm walls break it, and a blow at it is no blow across it).</summary>
        public static bool IsRingWall(Component c)
        {
            KingdomTownPart part = c != null ? c.GetComponent<KingdomTownPart>() : null;
            return part != null && part.Kind == Kind.Wall;
        }

        /// <summary>
        /// Whether a standing segment of a town's ring lies across the straight line between the two (a sword does not reach
        /// over it; a way through or a breach lets it).
        /// </summary>
        public static bool Blocked(Vector3 from, Vector3 to)
        {
            if (towns.Count == 0) return false;
            List<KingdomTown> near = Along(from, to);
            for (int i = 0; i < near.Count; i++)
            {
                KingdomTown t = near[i];
                if (t == null || !t.Walled) continue;
                Vector2 a = new Vector2(from.x - t.centre.x, from.z - t.centre.y), d = new Vector2(to.x - from.x, to.z - from.z);
                float R = WallRingRadius, qa = Vector2.Dot(d, d), qb = 2f * Vector2.Dot(a, d), qc = Vector2.Dot(a, a) - R * R;
                float disc = qb * qb - 4f * qa * qc;
                if (qa < 1e-6f || disc < 0f) continue;
                float root = Mathf.Sqrt(disc);
                for (int k = -1; k <= 1; k += 2)
                {
                    float u = (-qb + k * root) / (2f * qa);
                    if (u <= 0f || u >= 1f) continue;
                    Vector2 p = a + d * u;
                    float degrees = Mathf.Atan2(p.y, p.x) * Mathf.Rad2Deg;
                    if (!IsWay(degrees) && t.UpAt(degrees)) return true;
                }
            }
            return false;
        }

        /// <summary>A melee blow from here at the target meets a ring's wall first (a blow at the wall itself does not).</summary>
        public static bool MeleeBlocked(Vector3 from, Component target) =>
            target != null && towns.Count > 0 && !IsRingWall(target) && Blocked(from, target.transform.position);
        private int lastHall = -1, lastPeople = -1;

        /// <summary>How many of a kind stand for this many people under a hall of this level.</summary>
        public static int Wanted(Kind kind, int hall, int people)
        {
            if (hall <= 0) return 0;
            switch (kind)
            {
                case Kind.House: return Mathf.Clamp(people / Mathf.Max(1, GameBalance.TownPeoplePerHouse), 1, MaxHouses);
                case Kind.Field: return Mathf.Clamp(people / Mathf.Max(1, GameBalance.TownPeoplePerField), 1, MaxFields);
                case Kind.Sawmill: return Mathf.Clamp(people / 25 + 1, 1, MaxSawmills);
                case Kind.Mine: return hall >= 2 ? Mathf.Clamp(hall - 1, 1, MaxMines) : 0;
                case Kind.Wall:
                case Kind.Pier: return hall >= GameBalance.TownWallHall ? int.MaxValue : 0;
                default: return 0;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { towns.Clear(); grid.Clear(); RingsVersion++; }

        /// <summary>A town holds this ground.</summary>
        public static bool Holds(float x, float z)
        {
            foreach (KingdomTown t in At(x, z))
            {
                if (t == null) continue;
                float dx = x - t.centre.x, dz = z - t.centre.y, reach = WallRingRadius + 6f;
                if (dx * dx + dz * dz > reach * reach) continue;
                foreach (Spot s in t.claimed)
                    if (Mathf.Abs(s.At.x - x) < s.Half + 1.5f && Mathf.Abs(s.At.z - z) < s.Half + 1.5f) return true;
            }
            return false;
        }

        public static KingdomTown Attach(NpcKingdom kingdom)
        {
            KingdomTown town = kingdom.gameObject.AddComponent<KingdomTown>();
            town.kingdom = kingdom;
            town.MakePlan();
            return town;
        }

        private void OnEnable() { if (!towns.Contains(this)) towns.Add(this); EnterGrid(); }
        private void OnDisable() { towns.Remove(this); LeaveGrid(); }

        private void OnDestroy()
        {
            foreach (Mesh m in ownMeshes) if (m != null) Destroy(m);
        }

        // ------------------------------------------------------------------ the ring in the way of the kinematic units

        private bool Walled => raised[(int)Kind.Wall] > 0;

        private static bool IsWay(float degrees)
        {
            float axis = Mathf.Round(degrees / 90f) * 90f;
            return Mathf.Abs(Mathf.DeltaAngle(degrees, axis)) < GateSegments * RingStep;
        }

        /// <summary>
        /// Where a unit at from should head for to, with the kingdoms' rings round their halls: to itself when no ring is in
        /// the way, else the nearest way through it, or round it when it only lies across the road (a ring has four ways
        /// and is a plain circle, so this needs no graph, unlike the player's own walls).
        /// </summary>
        public static Vector3 Route(Vector3 from, Vector3 to)
        {
            RouteTown(from, to, out Vector3 via);
            return via;
        }

        /// <summary>The town whose ring sends a unit at from, going to, round by via (null: the road is free, via is to).</summary>
        public static KingdomTown RouteTown(Vector3 from, Vector3 to, out Vector3 via)
        {
            List<KingdomTown> near = Along(from, to);
            for (int i = 0; i < near.Count; i++)
                if (near[i] != null && near[i].Walled && near[i].RouteRound(from, to, out via)) return near[i];
            via = to;
            return null;
        }

        // ------------------------------------------------------------------ the rings as the crowd's job reads them (AI.CrowdSim)

        /// <summary>Changes whenever a ring comes, goes, or a segment of one rises or falls.</summary>
        public static int RingsVersion { get; private set; }
        /// <summary>Its place among the rings the crowd's job knows (CrowdSim keeps it; -1: none yet).</summary>
        internal int RingSlot = -1;
        internal static List<KingdomTown> All => towns;
        internal Vector2 Centre => centre;
        internal bool InGrid => inGrid;
        public bool HasWalls => Walled;
        internal const int WaySegments = GateSegments;
        internal const float WayApproach = GateApproach;

        /// <summary>True when p lies inside this town's wall ring (shrunk by margin).</summary>
        public bool IsInsideRing(Vector3 p, float margin = 0f)
        {
            float dx = p.x - centre.x, dz = p.z - centre.y;
            float r = Mathf.Max(0f, WallRingRadius - margin);
            return dx * dx + dz * dz <= r * r;
        }

        /// <summary>The defensive chokepoint just inside the gate nearest to an approaching enemy.</summary>
        public Vector3 NearestGateInside(Vector3 towards)
        {
            Vector2 b = new Vector2(towards.x - centre.x, towards.z - centre.y);
            Vector2 best = Vector2.right;
            float bestDist = float.MaxValue;
            float r = WallRingRadius - GateApproach;
            for (int k = 0; k < 4; k++)
            {
                float rad = k * Mathf.PI * 0.5f;
                Vector2 axis = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                float d = (b - axis * WallRingRadius).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = axis; }
            }
            return To3(best * r, towards.y);
        }

        /// <summary>Keeps a destination inside the wall ring (for archers stepping up to shoot over the wall).</summary>
        public Vector3 ClampInsideRing(Vector3 target, float margin = 2.5f)
        {
            Vector2 v = new Vector2(target.x - centre.x, target.z - centre.y);
            float limit = Mathf.Max(1f, WallRingRadius - margin);
            float mag = v.magnitude;
            if (mag <= limit || mag < 1e-4f) return target;
            return To3(v * (limit / mag), target.y);
        }

        /// <summary>Which of its ring's segments stand, a bit each.</summary>
        internal void RingBits(out ulong low, out ulong high)
        {
            low = high = 0UL;
            for (int i = 0; i < RingSegments; i++)
            {
                if (!segmentUp[i]) continue;
                if (i < 64) low |= 1UL << i; else high |= 1UL << (i - 64);
            }
        }

        /// <summary>How many towns' rings (standing or not yet) run within this margin of the point, and the last of them.</summary>
        internal static int RingsNear(float x, float z, float margin, out KingdomTown last)
        {
            last = null;
            int n = 0;
            foreach (KingdomTown t in At(x, z))
            {
                if (t == null) continue;
                float dx = x - t.centre.x, dz = z - t.centre.y;
                if (Mathf.Abs(Mathf.Sqrt(dx * dx + dz * dz) - WallRingRadius) < margin) { n++; last = t; }
            }
            return n;
        }

        // ------------------------------------------------------------------ which towns are near (a grid: every unit asks every frame)

        private const float GridCell = 128f;
        private static readonly Dictionary<long, List<KingdomTown>> grid = new Dictionary<long, List<KingdomTown>>();
        private static readonly List<KingdomTown> none = new List<KingdomTown>(), gathered = new List<KingdomTown>();
        private static int serials;
        private int serial;
        private bool inGrid;
        private Vector2 gridCentre;

        private static int Cell(float v) => Mathf.FloorToInt(v / GridCell);
        private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
        /// <summary>How far from its hall a town matters to anyone walking: the ring, a unit's width and the way round it.</summary>
        private static float Reach => WallRingRadius + 8f;

        /// <summary>A town's ring (standing or not yet) runs within this margin of the point: walkers there are checked against it.</summary>
        public static bool RingNear(float x, float z, float margin)
        {
            foreach (KingdomTown t in At(x, z))
            {
                if (t == null) continue;
                float dx = x - t.centre.x, dz = z - t.centre.y;
                if (Mathf.Abs(Mathf.Sqrt(dx * dx + dz * dz) - WallRingRadius) < margin) return true;
            }
            return false;
        }

        private void EnterGrid()
        {
            LeaveGrid();
            if (plan[0] == null) return; // not planned yet: no place
            CrowdSim.GroundChangedEverywhere();
            RingsVersion++;
            serial = ++serials;
            gridCentre = centre;
            for (int x = Cell(centre.x - Reach); x <= Cell(centre.x + Reach); x++)
                for (int z = Cell(centre.y - Reach); z <= Cell(centre.y + Reach); z++)
                {
                    if (!grid.TryGetValue(Key(x, z), out List<KingdomTown> list)) grid[Key(x, z)] = list = new List<KingdomTown>(2);
                    list.Add(this);
                }
            inGrid = true;
        }

        private void LeaveGrid()
        {
            if (!inGrid) return;
            inGrid = false;
            RingsVersion++;
            for (int x = Cell(gridCentre.x - Reach); x <= Cell(gridCentre.x + Reach); x++)
                for (int z = Cell(gridCentre.y - Reach); z <= Cell(gridCentre.y + Reach); z++)
                    if (grid.TryGetValue(Key(x, z), out List<KingdomTown> list)) list.Remove(this);
        }

        /// <summary>The towns within reach of this point, in the order they were founded.</summary>
        private static List<KingdomTown> At(float x, float z) => grid.TryGetValue(Key(Cell(x), Cell(z)), out List<KingdomTown> list) ? list : none;

        /// <summary>The towns within reach of the straight road between two points, in the order they were founded.</summary>
        private static List<KingdomTown> Along(Vector3 from, Vector3 to)
        {
            int x0 = Cell(Mathf.Min(from.x, to.x)), x1 = Cell(Mathf.Max(from.x, to.x)), z0 = Cell(Mathf.Min(from.z, to.z)), z1 = Cell(Mathf.Max(from.z, to.z));
            if (x0 == x1 && z0 == z1) return At(from.x, from.z);
            if ((x1 - x0 + 1) * (z1 - z0 + 1) > 256) return towns; // across the whole world: all of them
            gathered.Clear();
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                    if (grid.TryGetValue(Key(x, z), out List<KingdomTown> list))
                        foreach (KingdomTown t in list) if (!gathered.Contains(t)) gathered.Add(t);
            if (gathered.Count > 1) gathered.Sort((a, b) => a.serial.CompareTo(b.serial));
            return gathered;
        }

        private bool RouteRound(Vector3 from, Vector3 to, out Vector3 via)
        {
            via = to;
            Vector2 a = new Vector2(from.x - centre.x, from.z - centre.y), b = new Vector2(to.x - centre.x, to.z - centre.y), ab = b - a;
            float R = WallRingRadius, ra = a.magnitude, rb = b.magnitude;
            bool aIn = ra < R, bIn = rb < R;
            if (aIn && bIn) return false;
            if (!aIn && !bIn)
            {
                // Both outside: only a road that cuts through the ring goes round it
                float u = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(-Vector2.Dot(a, ab) / ab.sqrMagnitude) : 0f;
                Vector2 nearest = a + ab * u;
                if (nearest.sqrMagnitude >= (R + 1.5f) * (R + 1.5f)) return false;
                Vector2 side = nearest.sqrMagnitude > 1f ? nearest.normalized : new Vector2(-ab.y, ab.x).normalized;
                via = To3(side * (R + GateApproach + 1f), from.y);
                return true;
            }
            // Across the ring: where the road meets it
            float qa = ab.sqrMagnitude, qb = 2f * Vector2.Dot(a, ab), qc = a.sqrMagnitude - R * R;
            float t = qa > 1e-6f ? (-qb + (aIn ? 1f : -1f) * Mathf.Sqrt(Mathf.Max(0f, qb * qb - 4f * qa * qc))) / (2f * qa) : 0f;
            Vector2 meet = a + ab * Mathf.Clamp01(t);
            float meetAngle = Mathf.Atan2(meet.y, meet.x) * Mathf.Rad2Deg;
            if (IsWay(meetAngle) || !UpAt(meetAngle)) return false;
            // The way that makes the shortest road
            Vector2 best = Vector2.zero;
            float bestLength = float.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                float rad = k * Mathf.PI * 0.5f;
                Vector2 axis = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                float length = (a - axis * R).magnitude + (b - axis * R).magnitude;
                if (length < bestLength) { bestLength = length; best = axis; }
            }
            Vector2 across = new Vector2(-best.y, best.x);
            bool inCorridor = Mathf.Abs(Vector2.Dot(a, across)) < GateHalfWidth - 1f && Mathf.Abs(ra - R) < GateApproach + 1f;
            // In front of the way, then out behind it
            via = To3(best * (R + (aIn == inCorridor ? GateApproach : -GateApproach)), from.y);
            return true;
        }

        private Vector3 To3(Vector2 local, float y) => new Vector3(centre.x + local.x, y, centre.y + local.y);

        private bool UpAt(float degrees) => segmentUp[Mathf.Clamp(Mathf.FloorToInt(Mathf.Repeat(degrees, 360f) / RingStep), 0, RingSegments - 1)];

        /// <summary>The step from p against the rings: one deeper into a standing wall slides along it, one out of it is free.</summary>
        public static Vector3 Constrain(Vector3 p, Vector3 step, float radius)
        {
            List<KingdomTown> near = At(p.x, p.z);
            for (int i = 0; i < near.Count; i++)
            {
                KingdomTown t = near[i];
                if (t == null || !t.Walled) continue;
                Vector2 to = new Vector2(p.x + step.x - t.centre.x, p.z + step.z - t.centre.y);
                float r = to.magnitude, room = WallBuilder.Thickness * 0.5f + radius;
                if (Mathf.Abs(r - WallRingRadius) >= room || r < 1f) continue;
                float degrees = Mathf.Atan2(to.y, to.x) * Mathf.Rad2Deg;
                if (!t.UpAt(degrees)) continue;
                Vector2 from = new Vector2(p.x - t.centre.x, p.z - t.centre.y);
                if (Mathf.Abs(from.magnitude - WallRingRadius) <= Mathf.Abs(r - WallRingRadius)) continue; // on its way out
                Vector2 outward = from.magnitude > 1e-3f ? from.normalized : to / r;
                float into = step.x * outward.x + step.z * outward.y;
                step -= new Vector3(outward.x, 0f, outward.y) * into;
            }
            return step;
        }

        /// <summary>How many stand now, of a kind.</summary>
        public int Standing(Kind kind)
        {
            int n = 0;
            foreach (GameObject go in built[(int)kind]) if (go != null) n++;
            return n;
        }

        /// <summary>The standing building of a kind at its place in the plan (null: none; tests).</summary>
        public GameObject Built(Kind kind, int index) => index >= 0 && index < built[(int)kind].Count ? built[(int)kind][index] : null;

        /// <summary>A building fell: it lies in ruins in the kingdom's books and comes down here.</summary>
        private void Ruin(KingdomTownPart part)
        {
            if (part == null || kingdom == null) return;
            int code = RuinCode(part.Kind, part.Index);
            if (!kingdom.Economy.Ruins.Contains(code)) kingdom.Economy.Ruins.Add(code);
            lastRuins = kingdom.Economy.Ruins.Count;
            if (part.Kind == Kind.Wall && part.Index < plan[(int)Kind.Wall].Count) { segmentUp[plan[(int)Kind.Wall][part.Index].Segment] = false; RingsVersion++; }
            built[(int)part.Kind][part.Index] = null;
            Destroy(part.gameObject);
        }

        /// <summary>A stable number from a name (string.GetHashCode changes between runs).</summary>
        public static int Seed(string name)
        {
            int h = 17;
            foreach (char c in name) h = unchecked(h * 31 + c);
            return h;
        }

        private static bool Buildable(Vector3 at, float half)
        {
            if (Lakes.InWater(at.x, at.z, half + 1f) || (WorldSettings.Bounded && !WorldSettings.Inside(at, half + 10f))) return false;
            float low = float.MaxValue, high = float.MinValue;
            for (int ix = -1; ix <= 1; ix += 2)
                for (int iz = -1; iz <= 1; iz += 2)
                {
                    float h = InfiniteWorldManager.GetSampledTerrainHeight(at.x + ix * half, at.z + iz * half);
                    low = Mathf.Min(low, h);
                    high = Mathf.Max(high, h);
                }
            return high - low <= half * 0.6f + 0.5f;
        }

        /// <summary>The places for all it can ever have, nearest the hall first for houses, further out for fields; the same for the same name.</summary>
        private void MakePlan()
        {
            for (int i = 0; i < plan.Length; i++) plan[i] = new List<Spot>();
            var rng = new System.Random(Seed(kingdom.KingdomName));
            Vector3 home = kingdom.Home;
            centre = new Vector2(home.x, home.z);
            var taken = new List<Spot>();

            void Take(Kind kind, int count, float half, float from, float to)
            {
                int left = count, tries = count * 24;
                float r = from;
                while (left > 0 && tries-- > 0)
                {
                    float a = (float)rng.NextDouble() * Mathf.PI * 2f, ring = r + (float)rng.NextDouble() * 6f;
                    r = Mathf.Min(to, r + 0.7f);
                    Vector3 at = home + new Vector3(Mathf.Cos(a) * ring, 0f, Mathf.Sin(a) * ring);
                    bool free = Buildable(at, half);
                    foreach (Spot s in taken)
                        if (Mathf.Abs(s.At.x - at.x) < s.Half + half + 1.5f && Mathf.Abs(s.At.z - at.z) < s.Half + half + 1.5f) free = false;
                    if (!free) continue;
                    at.y = InfiniteWorldManager.GetSampledTerrainHeight(at.x, at.z);
                    var spot = new Spot { Kind = kind, At = at, Yaw = Mathf.Round(a * Mathf.Rad2Deg / 45f) * 45f, Half = half };
                    taken.Add(spot);
                    plan[(int)kind].Add(spot);
                    left--;
                }
            }

            // All inside the ring, corners too
            Take(Kind.House, MaxHouses, 2f, 13f, 34f);
            Take(Kind.Sawmill, MaxSawmills, 4f, 22f, 42f);
            Take(Kind.Mine, MaxMines, 3f, 25f, 44f);
            Take(Kind.Field, MaxFields, 7f, 28f, 42f);

            // The wall's ring: whole segments round the hall, four ways through
            for (int i = 0; i < RingSegments; i++)
            {
                float a0 = i * RingStep, mid = a0 + RingStep * 0.5f;
                if (IsWay(mid)) continue;
                Vector3 at = RingPoint(mid, WallRingRadius * Mathf.Cos(RingStep * 0.5f * Mathf.Deg2Rad)), pier = RingPoint(a0, WallRingRadius);
                if (Lakes.InWater(at.x, at.z, 1f)) continue;
                // Length along the ring's tangent (a yaw turns +X to (cos, 0, -sin))
                plan[(int)Kind.Wall].Add(new Spot { Kind = Kind.Wall, At = at, Yaw = 90f - mid, Half = WallBuilder.Length * 0.5f, Segment = i });
                plan[(int)Kind.Pier].Add(new Spot { Kind = Kind.Pier, At = pier, Yaw = -a0, Half = 1.1f });
                if (IsWay(mid + RingStep))
                    plan[(int)Kind.Pier].Add(new Spot { Kind = Kind.Pier, At = RingPoint(a0 + RingStep, WallRingRadius), Yaw = -a0, Half = 1.1f });
            }
            claimed.AddRange(taken);
            claimed.AddRange(plan[(int)Kind.Wall]);
            claimed.AddRange(plan[(int)Kind.Pier]);
            if (towns.Contains(this)) EnterGrid();

            Vector3 RingPoint(float degrees, float radius)
            {
                float rad = degrees * Mathf.Deg2Rad;
                Vector3 p = home + new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad)) * radius;
                p.y = InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z);
                return p;
            }
        }

        private static readonly Kind[] AllKinds = { Kind.House, Kind.Field, Kind.Sawmill, Kind.Mine, Kind.Wall, Kind.Pier };

        public void Step()
        {
            if (kingdom == null) return;
            int hall = kingdom.Economy.HallLevel, people = kingdom.PeopleListed, ruins = kingdom.Economy.Ruins.Count;
            if (hall == lastHall && people == lastPeople && ruins == lastRuins && !Unfinished) return;
            lastHall = hall;
            lastPeople = people;
            lastRuins = ruins;
            int budget = RaisedPerFrame;
            for (int i = 0; i < AllKinds.Length; i++)
            {
                Kind kind = AllKinds[i];
                // Ruins that have risen again in the kingdom's books
                for (int n = 0; n < raised[(int)kind] && budget > 0; n++)
                    if (built[(int)kind][n] == null && Breakable(kind) && !kingdom.Economy.Ruins.Contains(RuinCode(kind, n))) { Raise(plan[(int)kind][n], n); budget--; }
                int want = Mathf.Min(Wanted(kind, hall, people), plan[(int)kind].Count);
                while (raised[(int)kind] < want && budget > 0)
                {
                    int n = raised[(int)kind];
                    built[(int)kind].Add(null);
                    if (!kingdom.Economy.Ruins.Contains(RuinCode(kind, n))) { Raise(plan[(int)kind][n], n); budget--; } // (one in ruins stays down)
                    raised[(int)kind]++;
                    if (kind == Kind.Wall) RingsVersion++;
                }
            }
            unfinished = budget == 0;
        }

        private bool unfinished;
        private bool Unfinished => unfinished;

        /// <summary>Puts one up at once (a test's way to see all of it; Step does a few a frame).</summary>
        public void RaiseAllNow()
        {
            int hall = kingdom.Economy.HallLevel, people = kingdom.Population;
            for (int i = 0; i < AllKinds.Length; i++)
            {
                Kind kind = AllKinds[i];
                int want = Mathf.Min(Wanted(kind, hall, people), plan[(int)kind].Count);
                while (raised[(int)kind] < want)
                {
                    int n = raised[(int)kind];
                    built[(int)kind].Add(null);
                    if (!kingdom.Economy.Ruins.Contains(RuinCode(kind, n))) Raise(plan[(int)kind][n], n);
                    raised[(int)kind]++;
                    if (kind == Kind.Wall) RingsVersion++;
                }
            }
        }

        private void Raise(Spot s, int index)
        {
            var go = new GameObject("Town" + s.Kind);
            built[(int)s.Kind][index] = go;
            go.transform.SetParent(transform, false);
            go.transform.SetPositionAndRotation(s.At, Quaternion.Euler(0f, s.Yaw, 0f));
            Vector3 colliderSize = Vector3.zero, colliderCentre = Vector3.zero;
            switch (s.Kind)
            {
                case Kind.House:
                    WorkerHouseBuilder.Attach(go.transform);
                    colliderSize = new Vector3(3.6f, 3f, 3.6f);
                    colliderCentre = new Vector3(0f, 1.5f, 0f);
                    ChimneySmoke.Ensure(go);
                    break;
                case Kind.Field:
                    Mesh draped = ZoneBuildingBuilder.Draped(ZoneBuildingBuilder.FieldModel, go.transform);
                    ownMeshes.Add(draped);
                    ZoneBuildingBuilder.AttachField(go, draped); // (no shadows; far off, one light mesh shared by every field)
                    break;
                case Kind.Sawmill:
                    Model(go, ZoneBuildingBuilder.SawmillModel);
                    colliderSize = new Vector3(7f, 3.4f, 6f);
                    colliderCentre = new Vector3(0f, 1.7f, 0f);
                    break;
                case Kind.Mine:
                    MineBuilder.Attach(go.transform);
                    colliderSize = new Vector3(4.2f, 2.8f, 3.5f);
                    colliderCentre = new Vector3(0f, 1.3f, -0.45f);
                    break;
                case Kind.Wall:
                    WallBuilder.Attach(go.transform, WallBuilder.Kind.Wall);
                    colliderSize = new Vector3(WallBuilder.Length, WallBuilder.WalkY + 0.6f, WallBuilder.Thickness);
                    colliderCentre = new Vector3(0f, (WallBuilder.WalkY + 0.6f) * 0.5f, 0f);
                    segmentUp[s.Segment] = true;
                    RingsVersion++;
                    break;
                case Kind.Pier:
                    WallBuilder.AttachPier(go.transform);
                    break;
            }
            if (colliderSize != Vector3.zero)
            {
                BoxCollider col = go.AddComponent<BoxCollider>();
                col.size = colliderSize;
                col.center = colliderCentre;
            }
            if (Breakable(s.Kind))
            {
                KingdomTownPart part = go.AddComponent<KingdomTownPart>();
                part.Kind = s.Kind;
                part.Index = index;
                HealthComponent health = go.AddComponent<HealthComponent>();
                health.InitializeHealth(Building.BuildingData.GetDefinition(LikeBuilding(s.Kind)).MaxHealth);
                health.OnDeath += () => Ruin(part);
            }
        }

        private static void Model(GameObject go, Mesh mesh)
        {
            Material look = MeshKit.PropMaterial();
            if (look == null) return;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = look;
        }
    }
}
