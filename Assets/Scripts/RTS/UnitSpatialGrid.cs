using UnityEngine;
using BattleOfAges.Combat;

namespace BattleOfAges.RTS
{
    /// <summary>
    /// Uniform spatial hash of every moving agent (player units, raiders, animals), rebuilt lazily once per frame.
    /// Replaces scene-wide scans and Physics.OverlapSphere + GetComponentInParent for nearest-enemy searches,
    /// ally alerts and crowd separation, so the cost per query stays constant with 1000+ units.
    /// Zero allocations after warm-up.
    /// </summary>
    public static class UnitSpatialGrid
    {
        public const int TeamPlayer = 0, TeamHostile = 1, TeamNeutral = 2;
        /// <summary>NPC kingdoms get their own sides from here up: each one is its own side (docs/GAME_DESIGN.md §12.1).</summary>
        public const int TeamKingdomFirst = 3;

        /// <summary>
        /// Do these sides fight? Wildlife (neutral) fights nobody; camps (TeamHostile) and NPC kingdoms leave each other
        /// alone and camps fight the player; the player and NPC kingdoms fight whom they are at war with or weakening
        /// (AI.Diplomacy, §22.12: everyone, in a save from before diplomacy).
        /// </summary>
        public static bool Hostile(int a, int b)
        {
            if (a == b || a < 0 || b < 0 || a == TeamNeutral || b == TeamNeutral) return false;
            if ((a == TeamHostile && b >= TeamKingdomFirst) || (b == TeamHostile && a >= TeamKingdomFirst)) return false;
            if (a == TeamHostile || b == TeamHostile) return true;
            return AI.Diplomacy.Fighting(a, b);
        }

        private const float CellSize = 4f;
        private const int TableSize = 16384; // power of two (ten thousand units: a few to a bucket)
        private const int TableMask = TableSize - 1;

        private static Transform[] transforms = new Transform[256];
        private static HealthComponent[] healths = new HealthComponent[256];
        private static Component[] owners = new Component[256];
        private static int[] teams = new int[256];
        private static float[] radii = new float[256];
        private static Vector3[] positions = new Vector3[256];
        private static int[] next = new int[256];
        private static bool[] fed = new bool[256];
        private static byte[] alive = new byte[256];
        // The cell each agent was listed in at this frame's build (CellKey): a bucket holds several cells far apart, and a
        // query whose window took in two of them walked that bucket twice and listed its agents twice (a 120 m count of the
        // player's army in Diplomacy came out several times over; a 3x3 push at the world's middle counted twice)
        private static int[] cellOf = new int[256];
        // Who fights whom (Combat.TargetPriorities): each agent's claimed target, and how many claim each one (this frame)
        private static int[] claims = new int[256];
        private static int[] attackers = new int[256];

        // The crowd's jobs (AI.CrowdSim) read the grid as it was built this frame and write their units' new places into it
        internal const float CellMetres = CellSize;
        internal const int BucketMask = TableMask, Buckets = TableSize;
        internal static Vector3[] PositionArray => positions;
        internal static float[] RadiusArray => radii;
        internal static int[] NextArray => next;
        internal static int[] HeadArray => cellHead;
        internal static byte[] AliveArray => alive;
        internal static int[] CellArray => cellOf;
        /// <summary>One cell as one number (cells within ±32 767, 131 km either way).</summary>
        internal static int CellKey(int x, int z) => (x & 0xFFFF) | (z << 16);
        /// <summary>This agent's place is written by the crowd's job each frame: the grid does not ask its transform.</summary>
        internal static void SetFed(int id, bool value) { if (id >= 0 && id < capacity) { fed[id] = value; if (!value) builtFrame = -1; } }
        private static int[] freeList = new int[256];
        private static int freeCount, capacity; // ids in [0, capacity) are used or free
        private static readonly int[] cellHead = new int[TableSize];
        private static int builtFrame = -1;

        public static int Count => capacity - freeCount;
        /// <summary>Ids in [0, Capacity) are agents or free slots (IsAlive tells).</summary>
        public static int Capacity => capacity;
        /// <summary>Re-reads every agent's position now (normally done once per frame on the first query).</summary>
        public static void Refresh() { builtFrame = -1; EnsureBuilt(); }
        /// <summary>Positions as of this frame (read once per frame, like the queries do).</summary>
        public static void EnsureCurrent() => EnsureBuilt();

        public static int Register(Component owner, HealthComponent health, int team, float radius)
        {
            int id;
            if (freeCount > 0) id = freeList[--freeCount];
            else
            {
                if (capacity == transforms.Length) Grow();
                id = capacity++;
            }
            owners[id] = owner;
            transforms[id] = owner.transform;
            healths[id] = health;
            teams[id] = team;
            radii[id] = radius;
            positions[id] = owner.transform.position;
            fed[id] = false;
            claims[id] = -1;
            builtFrame = -1;
            return id;
        }

        public static void Unregister(int id)
        {
            if (id < 0 || id >= capacity || transforms[id] == null) return;
            transforms[id] = null; owners[id] = null; healths[id] = null; fed[id] = false; alive[id] = 0; claims[id] = -1;
            if (freeCount == freeList.Length) System.Array.Resize(ref freeList, freeList.Length * 2);
            freeList[freeCount++] = id;
            builtFrame = -1;
        }

        public static Vector3 Position(int id) => positions[id];
        public static float Radius(int id) => radii[id];
        public static int Team(int id) => teams[id];
        public static Component Owner(int id) => owners[id];
        public static HealthComponent Health(int id) => healths[id];

        /// <summary>
        /// This agent fights that one now (-1: nobody). Counted in Attackers at once (so several picking in one frame
        /// spread), and again from the claims at each build of the grid.
        /// </summary>
        public static void Claim(int id, int target)
        {
            if (id < 0 || id >= capacity) return;
            if (target < 0 || target >= capacity) target = -1;
            int old = claims[id];
            if (old == target) return;
            if (old >= 0 && attackers[old] > 0) attackers[old]--;
            if (target >= 0) attackers[target]++;
            claims[id] = target;
        }

        /// <summary>How many living agents fight this one (as of this frame's build of the grid).</summary>
        public static int Attackers(int id)
        {
            EnsureBuilt();
            return id >= 0 && id < capacity ? attackers[id] : 0;
        }

        public static bool IsAlive(int id)
        {
            if (transforms[id] == null) return false;
            HealthComponent h = healths[id];
            return h == null || h.IsAlive;
        }

        /// <summary>
        /// Living by this frame's build and by its health now (a death within the frame counts at once). Agents taken out
        /// (Unregister: destroyed ones go out in OnDisable) are 0 in alive: no Unity null check of the transform per agent.
        /// </summary>
        private static bool Live(int id)
        {
            if (alive[id] == 0) return false;
            HealthComponent h = healths[id];
            return (object)h == null || h.IsAlive;
        }

        /// <summary>Nearest living agent of the given team within maxDistance (ground distance), or -1.</summary>
        public static int FindNearest(Vector3 point, float maxDistance, int team, int excludeId = -1) =>
            Nearest(point, maxDistance, team, false, excludeId);

        /// <summary>Nearest living enemy of this side (Hostile) within maxDistance (ground distance), or -1.</summary>
        public static int FindNearestEnemy(Vector3 point, float maxDistance, int myTeam, int excludeId = -1) =>
            Nearest(point, maxDistance, myTeam, true, excludeId);

        /// <summary>
        /// Ring by ring out from the point's cell, done once the next ring lies further off than the nearest found: a near
        /// enemy is found in a few cells, not in the whole square of maxDistance.
        /// </summary>
        private static int Nearest(Vector3 point, float maxDistance, int team, bool enemies, int excludeId)
        {
            EnsureBuilt();
            int best = -1;
            float bestSqr = maxDistance * maxDistance;
            int r = Mathf.CeilToInt(maxDistance / CellSize);
            int cx = Cell(point.x), cz = Cell(point.z);
            for (int k = 0; k <= r; k++)
            {
                // Every point of a cell k rings out is more than (k - 1) cells from any point of the middle cell
                float nearestOfRing = (k - 1) * CellSize;
                if (best >= 0 && k > 1 && bestSqr <= nearestOfRing * nearestOfRing) break;
                for (int dz = -k; dz <= k; dz++)
                {
                    int step = dz == -k || dz == k ? 1 : 2 * k; // the top and bottom rows whole, the sides by their two ends
                    for (int dx = -k; dx <= k; dx += step)
                        NearestIn(cx + dx, cz + dz, point, team, enemies, excludeId, ref best, ref bestSqr);
                }
            }
            return best;
        }

        private static void NearestIn(int x, int z, Vector3 point, int team, bool enemies, int excludeId, ref int best, ref float bestSqr)
        {
            int key = CellKey(x, z);
            for (int id = cellHead[Hash(x, z)]; id >= 0; id = next[id])
            {
                if (cellOf[id] != key || id == excludeId) continue;
                if (enemies ? !Hostile(teams[id], team) : teams[id] != team) continue;
                if (!Live(id)) continue;
                Vector3 d = positions[id] - point;
                float sqr = d.x * d.x + d.z * d.z;
                if (sqr < bestSqr) { bestSqr = sqr; best = id; }
            }
        }

        /// <summary>Living enemies of this side (Hostile) within radius into buffer; returns the count.</summary>
        public static int QueryEnemies(Vector3 point, float radius, int myTeam, int[] buffer, int excludeId = -1)
        {
            EnsureBuilt();
            int count = 0;
            float sqrR = radius * radius;
            int r = Mathf.CeilToInt(radius / CellSize);
            int cx = Cell(point.x), cz = Cell(point.z);
            // Ring by ring out from the point: a full buffer holds the nearest (by rows from one corner, a crowd to the
            // south-west filled it and an enemy striking from the north-east was never seen)
            for (int k = 0; k <= r; k++)
            for (int dz = -k; dz <= k; dz++)
            {
                int step = dz == -k || dz == k ? 1 : 2 * k;
                for (int dx = -k; dx <= k; dx += step)
                {
                    int key = CellKey(cx + dx, cz + dz);
                    for (int id = cellHead[Hash(cx + dx, cz + dz)]; id >= 0; id = next[id])
                    {
                        if (cellOf[id] != key || id == excludeId || !Hostile(teams[id], myTeam) || !Live(id)) continue;
                        Vector3 d = positions[id] - point;
                        if (d.x * d.x + d.z * d.z > sqrR) continue;
                        buffer[count++] = id;
                        if (count == buffer.Length) return count;
                    }
                }
            }
            return count;
        }

        /// <summary>Living agents within radius (any team when team &lt; 0) into buffer; returns the count.</summary>
        public static int Query(Vector3 point, float radius, int team, int[] buffer, int excludeId = -1)
        {
            EnsureBuilt();
            int count = 0;
            float sqrR = radius * radius;
            int r = Mathf.CeilToInt(radius / CellSize);
            int cx = Cell(point.x), cz = Cell(point.z);
            for (int k = 0; k <= r; k++) // ring by ring: a full buffer holds the nearest (QueryEnemies)
            for (int dz = -k; dz <= k; dz++)
            {
                int step = dz == -k || dz == k ? 1 : 2 * k;
                for (int dx = -k; dx <= k; dx += step)
                {
                    int key = CellKey(cx + dx, cz + dz);
                    for (int id = cellHead[Hash(cx + dx, cz + dz)]; id >= 0; id = next[id])
                    {
                        if (cellOf[id] != key || id == excludeId || (team >= 0 && teams[id] != team) || !Live(id)) continue;
                        Vector3 d = positions[id] - point;
                        if (d.x * d.x + d.z * d.z > sqrR) continue;
                        buffer[count++] = id;
                        if (count == buffer.Length) return count;
                    }
                }
            }
            return count;
        }

        /// <summary>
        /// Living agents inside the square of this half side round the point into buffer (any team); returns the count. Cell by
        /// cell, so no agent comes twice: the minimap's dots, among ten thousand units.
        /// </summary>
        public static int QueryBox(Vector3 centre, float half, int[] buffer)
        {
            EnsureBuilt();
            int count = 0;
            int x0 = Cell(centre.x - half), x1 = Cell(centre.x + half), z0 = Cell(centre.z - half), z1 = Cell(centre.z + half);
            for (int cz = z0; cz <= z1; cz++)
            for (int cx = x0; cx <= x1; cx++)
            {
                int key = CellKey(cx, cz);
                for (int id = cellHead[Hash(cx, cz)]; id >= 0; id = next[id])
                {
                    Vector3 p = positions[id];
                    // (another cell of the same bucket; by the cell it was listed in, not where the crowd's job has moved it since)
                    if (cellOf[id] != key || !Live(id)) continue;
                    if (Mathf.Abs(p.x - centre.x) > half || Mathf.Abs(p.z - centre.z) > half) continue;
                    buffer[count++] = id;
                    if (count == buffer.Length) return count;
                }
            }
            return count;
        }

        /// <summary>
        /// Push-apart velocity for an agent overlapping its neighbours (crowd separation instead of capsule physics).
        /// </summary>
        public static Vector3 Separation(int selfId, Vector3 position, float radius, float strength)
        {
            EnsureBuilt();
            Vector3 push = Vector3.zero;
            int cx = Cell(position.x), cz = Cell(position.z);
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int key = CellKey(cx + dx, cz + dz);
                for (int id = cellHead[Hash(cx + dx, cz + dz)]; id >= 0; id = next[id])
                {
                    if (cellOf[id] != key || id == selfId || !Live(id)) continue;
                    Vector3 d = position - positions[id];
                    d.y = 0f;
                    float minDist = radius + radii[id];
                    float sqr = d.sqrMagnitude;
                    if (sqr >= minDist * minDist) continue;
                    float dist = Mathf.Sqrt(sqr);
                    // Coincident agents: split them deterministically by id
                    Vector3 dir = dist > 1e-4f ? d / dist : new Vector3(Mathf.Cos(selfId), 0f, Mathf.Sin(selfId));
                    push += dir * ((minDist - dist) * strength);
                }
            }
            return push;
        }

        private static void EnsureBuilt()
        {
            int frame = Time.frameCount;
            if (builtFrame == frame) return;
            builtFrame = frame;
            System.Array.Fill(cellHead, -1);
            for (int id = 0; id < capacity; id++)
            {
                Transform t = transforms[id];
                if ((object)t == null) { next[id] = -1; alive[id] = 0; continue; }
                Vector3 p;
                if (fed[id]) p = positions[id]; // moved by the crowd's job, which wrote its place here
                else
                {
                    if (t == null) { next[id] = -1; alive[id] = 0; continue; } // destroyed and never taken out
                    p = t.position;
                    positions[id] = p;
                }
                HealthComponent hp = healths[id];
                alive[id] = (byte)((object)hp == null || hp.IsAlive ? 1 : 0);
                int x = Cell(p.x), z = Cell(p.z);
                cellOf[id] = CellKey(x, z);
                int h = Hash(x, z);
                next[id] = cellHead[h];
                cellHead[h] = id;
            }
            System.Array.Clear(attackers, 0, capacity);
            for (int id = 0; id < capacity; id++)
            {
                int t = claims[id];
                if (t >= 0 && alive[id] != 0 && alive[t] != 0) attackers[t]++;
            }
        }

        private static int Cell(float v) => Mathf.FloorToInt(v / CellSize);
        private static int Hash(int x, int z) => ((x * 73856093) ^ (z * 19349663)) & TableMask;

        private static void Grow()
        {
            int n = transforms.Length * 2;
            System.Array.Resize(ref transforms, n);
            System.Array.Resize(ref healths, n);
            System.Array.Resize(ref owners, n);
            System.Array.Resize(ref teams, n);
            System.Array.Resize(ref radii, n);
            System.Array.Resize(ref positions, n);
            System.Array.Resize(ref next, n);
            System.Array.Resize(ref fed, n);
            System.Array.Resize(ref alive, n);
            System.Array.Resize(ref cellOf, n);
            System.Array.Resize(ref claims, n);
            System.Array.Resize(ref attackers, n);
        }

        /// <summary>Forget everything (scene reload): registered transforms of the old scene are gone.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Clear()
        {
            System.Array.Clear(transforms, 0, transforms.Length);
            System.Array.Clear(owners, 0, owners.Length);
            System.Array.Clear(healths, 0, healths.Length);
            capacity = 0; freeCount = 0; builtFrame = -1;
        }
    }
}
