using System.Collections.Generic;
using UnityEngine;

namespace BattleOfAges.RTS
{
    /// <summary>
    /// Ways round what a unit cannot walk through (buildings' footprints, trunks, boulders, ore rocks): an A* over a 1 m grid
    /// in a window round the unit and its goal, asked only when the straight way is blocked (docs/ARCHITECTURE.md, local paths).
    /// The steering probes and GroundMotor only slide a unit along an edge; between two obstacles (a sawmill and a boulder,
    /// known issue 56) that left it running on the spot. Cells are judged by the same checks GroundMotor pushes units out by,
    /// lazily (only the cells the search reaches), so a way found is one a unit can walk. A few searches a frame: the rest wait.
    /// </summary>
    public static class LocalPaths
    {
        public const float CellSize = 1f;
        /// <summary>The farthest a search plans: a goal further off is walked toward by a part of the way, then searched again.</summary>
        public const float MaxReach = 40f;
        private const float Pad = 8f;
        private const int MaxSide = 96, MaxExpanded = 2500;
        private const float SampleStep = 0.4f;
        /// <summary>The estimate weighed up (weighted A*): a way a few per cent longer than the best, for a fraction of the cells looked at.</summary>
        private const float Greed = 1.6f;

        /// <summary>Searches a frame (the rest of the askers wait a frame).</summary>
        public static int SearchesPerFrame = 4;
        /// <summary>For probes and tests: searches made, found, and their time.</summary>
        public static int Searches, Found, Looks;
        public static long Expanded;
        public static double Milliseconds, LookMilliseconds;

        private static int frame = -1, usedThisFrame, searchId;
        private static readonly int[] seen = new int[MaxSide * MaxSide];
        private static readonly byte[] walk = new byte[MaxSide * MaxSide]; // 1 free, 2 blocked (valid where seen == searchId)
        private static readonly bool[] closed = new bool[MaxSide * MaxSide];
        private static readonly float[] cost = new float[MaxSide * MaxSide];
        private static readonly float[] rank = new float[MaxSide * MaxSide];
        private static readonly int[] from = new int[MaxSide * MaxSide];
        private static readonly int[] heap = new int[MaxSide * MaxSide * 2];
        private static readonly List<Vector3> raw = new List<Vector3>(128);
        private static readonly System.Diagnostics.Stopwatch watch = new System.Diagnostics.Stopwatch(), lookWatch = new System.Diagnostics.Stopwatch();

        // The area being looked at: its buildings and props gathered once and listed by buckets of ground, so a point is tested
        // against the few shapes near it (the per-point lookups of Footprints and SolidProps made a search cost ~1 ms)
        private const int Buckets = 32;
        private static readonly List<Building.Footprints.Shape> rects = new List<Building.Footprints.Shape>(32);
        private static readonly List<Vector3> circles = new List<Vector3>(64);
        private static readonly List<int>[] bucketRects = NewBuckets(), bucketCircles = NewBuckets();
        private static float areaX, areaZ, bucketSize = 4f;
        private static int areaW, areaH;

        private static List<int>[] NewBuckets()
        {
            var b = new List<int>[Buckets * Buckets];
            for (int i = 0; i < b.Length; i++) b[i] = new List<int>(4);
            return b;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { frame = -1; usedThisFrame = 0; Searches = Found = Looks = Gatherings = 0; Expanded = 0; Milliseconds = LookMilliseconds = 0; held = false; }

        /// <summary>A unit of this radius cannot stand here.</summary>
        public static bool Blocked(float x, float z, float radius)
        {
            Area(x, z, x, z, radius);
            return InArea(x, z, radius);
        }

        // One unit's look (LocalRoute.Via: the goal's slack, the straight way, a search) asks several questions of the same
        // ground: it is gathered once for them all while held, not afresh for each (four gatherings a search before)
        private static bool held;
        private static float heldMinX, heldMinZ, heldMaxX, heldMaxZ, heldRadius;
        /// <summary>The widest square held for one look (a goal further off is looked at piece by piece, as before).</summary>
        public const float HoldSpan = 72f;
        /// <summary>For probes and tests: gatherings of the ground made.</summary>
        public static int Gatherings;

        /// <summary>
        /// Gathers this square (a unit of up to this radius anywhere in it) once for the questions that follow, till Release.
        /// False, holding nothing, when it is wider than HoldSpan.
        /// </summary>
        public static bool Hold(float minX, float minZ, float maxX, float maxZ, float radius)
        {
            held = false;
            if (maxX - minX > HoldSpan || maxZ - minZ > HoldSpan) return false;
            Area(minX, minZ, maxX, maxZ, radius);
            held = true;
            heldMinX = minX; heldMinZ = minZ; heldMaxX = maxX; heldMaxZ = maxZ; heldRadius = radius;
            return true;
        }

        /// <summary>The look is over: the next question gathers its ground afresh (buildings and props may come and go).</summary>
        public static void Release() => held = false;

        /// <summary>Gathers what stands in this square (and a unit's reach round it), unless the square held covers it.</summary>
        private static void Area(float minX, float minZ, float maxX, float maxZ, float radius)
        {
            if (held)
            {
                if (minX >= heldMinX && minZ >= heldMinZ && maxX <= heldMaxX && maxZ <= heldMaxZ && radius <= heldRadius) return;
                held = false; // another square: the held one is gone
            }
            Gatherings++;
            for (int i = 0; i < areaW * areaH; i++) { bucketRects[i].Clear(); bucketCircles[i].Clear(); }
            rects.Clear();
            circles.Clear();
            float pad = radius + 0.1f;
            areaX = minX - pad;
            areaZ = minZ - pad;
            float span = Mathf.Max(maxX - minX, maxZ - minZ) + 2f * pad;
            bucketSize = Mathf.Max(4f, span / Buckets + 0.01f);
            areaW = Mathf.Clamp(Mathf.CeilToInt((maxX + pad - areaX) / bucketSize), 1, Buckets);
            areaH = Mathf.Clamp(Mathf.CeilToInt((maxZ + pad - areaZ) / bucketSize), 1, Buckets);
            Building.Footprints.Gather(areaX, areaZ, maxX + pad, maxZ + pad, rects);
            World.SolidProps.Gather(areaX, areaZ, maxX + pad, maxZ + pad, circles);
            for (int i = 0; i < rects.Count; i++) ListIn(bucketRects, i, rects[i].X, rects[i].Z, Mathf.Max(rects[i].HalfX, rects[i].HalfZ) * 1.42f + pad);
            for (int i = 0; i < circles.Count; i++) ListIn(bucketCircles, i, circles[i].x, circles[i].y, circles[i].z + pad);
        }

        private static void ListIn(List<int>[] buckets, int item, float x, float z, float reach)
        {
            int x0 = Mathf.Max(0, Mathf.FloorToInt((x - reach - areaX) / bucketSize)), x1 = Mathf.Min(areaW - 1, Mathf.FloorToInt((x + reach - areaX) / bucketSize));
            int z0 = Mathf.Max(0, Mathf.FloorToInt((z - reach - areaZ) / bucketSize)), z1 = Mathf.Min(areaH - 1, Mathf.FloorToInt((z + reach - areaZ) / bucketSize));
            for (int bz = z0; bz <= z1; bz++)
                for (int bx = x0; bx <= x1; bx++) buckets[bz * areaW + bx].Add(item);
        }

        /// <summary>A unit of this radius cannot stand here, by what the area gathered (a point outside it is looked up afresh).</summary>
        private static bool InArea(float x, float z, float radius)
        {
            int bx = Mathf.FloorToInt((x - areaX) / bucketSize), bz = Mathf.FloorToInt((z - areaZ) / bucketSize);
            if (bx < 0 || bz < 0 || bx >= areaW || bz >= areaH)
            {
                var p = new Vector3(x, 0f, z);
                return Building.Footprints.Inside(p, radius, out _) || World.SolidProps.Inside(p, radius, out _);
            }
            int b = bz * areaW + bx;
            List<int> near = bucketCircles[b];
            for (int k = 0; k < near.Count; k++)
            {
                Vector3 c = circles[near[k]];
                float dx = x - c.x, dz = z - c.y, reach = c.z + radius;
                if (dx * dx + dz * dz < reach * reach) return true;
            }
            near = bucketRects[b];
            for (int k = 0; k < near.Count; k++) if (Building.Footprints.In(rects[near[k]], x, z, radius)) return true;
            return false;
        }

        /// <summary>
        /// How near the goal counts as there: a goal inside something (the tree being chopped, a building to hit) is reached at
        /// that thing's edge, so the slack grows to the nearest free ground round it.
        /// </summary>
        public static float GoalSlack(Vector3 goal, float radius)
        {
            lookWatch.Restart();
            Looks++;
            float slack = 12f;
            Area(goal.x - 12f, goal.z - 12f, goal.x + 12f, goal.z + 12f, radius);
            if (!InArea(goal.x, goal.z, radius)) slack = 0.75f;
            else
            {
                for (float d = 0.5f; d <= 12f && slack == 12f; d += 0.5f)
                    for (int k = 0; k < 12; k++)
                    {
                        float a = k * (Mathf.PI / 6f);
                        if (!InArea(goal.x + Mathf.Cos(a) * d, goal.z + Mathf.Sin(a) * d, radius)) { slack = d + 1f; break; }
                    }
            }
            lookWatch.Stop();
            LookMilliseconds += lookWatch.Elapsed.TotalMilliseconds;
            return slack;
        }

        /// <summary>
        /// Nothing in the way between the two (the first MaxReach metres of it); within slack of the goal is not looked at,
        /// that is where the unit is going anyway.
        /// </summary>
        public static bool Clear(Vector3 a, Vector3 b, float radius, Vector3 goal, float slack)
        {
            lookWatch.Restart();
            Looks++;
            float dx = b.x - a.x, dz = b.z - a.z, length = Mathf.Sqrt(dx * dx + dz * dz);
            float t1 = length > 1e-3f ? Mathf.Min(length, MaxReach) / length : 0f;
            float ex = a.x + dx * t1, ez = a.z + dz * t1;
            Area(Mathf.Min(a.x, ex), Mathf.Min(a.z, ez), Mathf.Max(a.x, ex), Mathf.Max(a.z, ez), radius);
            bool clear = ClearIn(a, b, radius, goal, slack);
            lookWatch.Stop();
            LookMilliseconds += lookWatch.Elapsed.TotalMilliseconds;
            return clear;
        }

        /// <summary>Clear, by the area gathered now.</summary>
        private static bool ClearIn(Vector3 a, Vector3 b, float radius, Vector3 goal, float slack)
        {
            float dx = b.x - a.x, dz = b.z - a.z, length = Mathf.Sqrt(dx * dx + dz * dz);
            if (length < 1e-3f) return true;
            float look = Mathf.Min(length, MaxReach);
            int steps = Mathf.CeilToInt(look / SampleStep);
            float slack2 = slack * slack;
            for (int i = 1; i <= steps; i++)
            {
                float t = Mathf.Min(i * SampleStep, look) / length, x = a.x + dx * t, z = a.z + dz * t;
                float gx = x - goal.x, gz = z - goal.z;
                if (gx * gx + gz * gz < slack2) break;
                if (InArea(x, z, radius)) return false;
            }
            return true;
        }

        /// <summary>
        /// A way from start toward goal round the obstacles, as corners (the first is the start, the last the goal or, past
        /// MaxReach, a point toward it). False with spent: this frame's searches are used up (ask again next frame); without:
        /// no way within the window.
        /// </summary>
        public static bool TryFind(Vector3 start, Vector3 goal, float radius, List<Vector3> corners, out bool spent) =>
            TryFind(start, goal, radius, -1f, corners, out spent);

        /// <summary>TryFind with the goal's slack already looked up (GoalSlack; below 0: looked up here).</summary>
        public static bool TryFind(Vector3 start, Vector3 goal, float radius, float goalSlack, List<Vector3> corners, out bool spent)
        {
            spent = false;
            corners.Clear();
            if (frame != Time.frameCount) { frame = Time.frameCount; usedThisFrame = 0; }
            if (usedThisFrame >= SearchesPerFrame) { spent = true; return false; }
            usedThisFrame++;
            Searches++;
            watch.Restart();
            bool found = Search(start, goal, radius, goalSlack, corners);
            watch.Stop();
            Milliseconds += watch.Elapsed.TotalMilliseconds;
            if (found) Found++;
            return found;
        }

        private static bool Search(Vector3 start, Vector3 goal, float radius, float knownSlack, List<Vector3> corners)
        {
            Vector3 toGoal = goal - start;
            toGoal.y = 0f;
            Vector3 end = goal;
            bool partial = toGoal.magnitude > MaxReach;
            if (partial) end = start + toGoal.normalized * MaxReach;
            float slack = partial ? 2f : knownSlack >= 0f ? knownSlack : GoalSlack(goal, radius);

            float ox = Mathf.Floor(Mathf.Min(start.x, end.x) - Pad), oz = Mathf.Floor(Mathf.Min(start.z, end.z) - Pad);
            int w = Mathf.Min(MaxSide, Mathf.CeilToInt((Mathf.Max(start.x, end.x) + Pad - ox) / CellSize));
            int h = Mathf.Min(MaxSide, Mathf.CeilToInt((Mathf.Max(start.z, end.z) + Pad - oz) / CellSize));
            int sx = Mathf.Clamp(Mathf.FloorToInt((start.x - ox) / CellSize), 0, w - 1), sz = Mathf.Clamp(Mathf.FloorToInt((start.z - oz) / CellSize), 0, h - 1);
            float slack2 = slack * slack;
            Area(ox, oz, ox + w * CellSize, oz + h * CellSize, radius);

            searchId++;
            if (searchId == int.MaxValue) { System.Array.Clear(seen, 0, seen.Length); searchId = 1; }
            int count = 0;
            int startIndex = sz * w + sx;
            Touch(startIndex);
            walk[startIndex] = 1; // where it stands is where it starts, whatever is there
            cost[startIndex] = 0f;
            from[startIndex] = -1;
            rank[startIndex] = Estimate(sx, sz, end, ox, oz);
            Push(ref count, startIndex);

            int best = -1, expanded = 0;
            while (count > 0 && expanded < MaxExpanded)
            {
                int cur = Pop(ref count);
                if (closed[cur]) continue;
                closed[cur] = true;
                expanded++;
                int cx = cur % w, cz = cur / w;
                float wx = ox + (cx + 0.5f) * CellSize, wz = oz + (cz + 0.5f) * CellSize;
                float gx = wx - end.x, gz = wz - end.z;
                if (gx * gx + gz * gz <= slack2 || (cx == Mathf.FloorToInt((end.x - ox) / CellSize) && cz == Mathf.FloorToInt((end.z - oz) / CellSize))) { best = cur; break; }
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        int nx = cx + dx, nz = cz + dz;
                        if (nx < 0 || nz < 0 || nx >= w || nz >= h) continue;
                        int n = nz * w + nx;
                        if (!Free(n, nx, nz, ox, oz, radius)) continue;
                        if (dx != 0 && dz != 0 && (!Free(cz * w + nx, nx, cz, ox, oz, radius) || !Free(nz * w + cx, cx, nz, ox, oz, radius))) continue; // no cutting corners
                        if (closed[n]) continue;
                        float c = cost[cur] + (dx != 0 && dz != 0 ? 1.4142f : 1f);
                        if (c >= cost[n]) continue;
                        cost[n] = c;
                        from[n] = cur;
                        rank[n] = c + Estimate(nx, nz, end, ox, oz);
                        Push(ref count, n);
                    }
            }
            Expanded += expanded;
            if (best < 0) return false;

            raw.Clear();
            for (int i = best; i >= 0; i = from[i]) raw.Add(new Vector3(ox + (i % w + 0.5f) * CellSize, 0f, oz + (i / w + 0.5f) * CellSize));
            raw.Reverse();
            raw[0] = start;
            Vector3 last = partial || slack > 0.75f ? raw[raw.Count - 1] : goal;
            if (raw.Count == 1) raw.Add(last); else raw[raw.Count - 1] = last;

            // Pulled tight: from each corner straight to the farthest one in view
            corners.Add(start);
            int a = 0;
            while (a < raw.Count - 1)
            {
                int b = raw.Count - 1;
                while (b > a + 1 && !ClearIn(raw[a], raw[b], radius * 0.9f, goal, partial ? 0f : slack)) b--;
                corners.Add(raw[b]);
                a = b;
            }
            for (int i = 0; i < corners.Count; i++)
            {
                Vector3 c = corners[i];
                c.y = start.y; // (the units walk on the ground by themselves: reading its height cost 0.8 ms a search)
                corners[i] = c;
            }
            return true;
        }

        private static void Touch(int i)
        {
            seen[i] = searchId;
            walk[i] = 0;
            closed[i] = false;
            cost[i] = float.MaxValue;
        }

        private static bool Free(int i, int x, int z, float ox, float oz, float radius)
        {
            if (seen[i] != searchId) Touch(i);
            if (walk[i] == 0) walk[i] = InArea(ox + (x + 0.5f) * CellSize, oz + (z + 0.5f) * CellSize, radius) ? (byte)2 : (byte)1;
            return walk[i] == 1;
        }

        private static float Estimate(int x, int z, Vector3 end, float ox, float oz)
        {
            float dx = Mathf.Abs(ox + (x + 0.5f) * CellSize - end.x), dz = Mathf.Abs(oz + (z + 0.5f) * CellSize - end.z);
            return Greed * (Mathf.Max(dx, dz) + 0.4142f * Mathf.Min(dx, dz));
        }

        private static void Push(ref int count, int item)
        {
            if (count >= heap.Length) return;
            int i = count++;
            heap[i] = item;
            while (i > 0)
            {
                int up = (i - 1) >> 1;
                if (rank[heap[up]] <= rank[heap[i]]) break;
                (heap[up], heap[i]) = (heap[i], heap[up]);
                i = up;
            }
        }

        private static int Pop(ref int count)
        {
            int top = heap[0];
            heap[0] = heap[--count];
            int i = 0;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, m = i;
                if (l < count && rank[heap[l]] < rank[heap[m]]) m = l;
                if (r < count && rank[heap[r]] < rank[heap[m]]) m = r;
                if (m == i) break;
                (heap[m], heap[i]) = (heap[i], heap[m]);
                i = m;
            }
            return top;
        }
    }

    /// <summary>
    /// One unit's way round obstacles to where it is going (LocalPaths): looked for when the straight way is blocked, walked
    /// corner by corner, dropped as soon as the goal is in view. A goal that moves (an enemy) is searched again only when it has
    /// gone a few metres from the way's end, and at most once a second.
    /// </summary>
    public sealed class LocalRoute
    {
        private const float LookEvery = 0.5f, CheckEvery = 0.25f, ReplanEvery = 1f, RetargetDistance = 3f, CornerReached = 0.5f;

        private readonly List<Vector3> corners = new List<Vector3>(8);
        private int next;
        private Vector3 goal;
        private float slack, lookAt, checkAt, replanAt;
        // Blocked and waiting for a search of this frame's few: what the look found holds a while, the next frames only
        // ask for the search (they looked at the slack and the straight way afresh each frame, twice gathering the ground)
        private bool waiting;
        private Vector3 waitingFor;
        private float waitUntil;

        /// <summary>Walking a way round something now (the crowd's job must leave the unit to its own code).</summary>
        public bool Active { get; private set; }
        /// <summary>The last search found no way within its window.</summary>
        public bool Unreachable { get; private set; }
        public int CornersLeft => Active ? corners.Count - next : 0;

        public void Clear()
        {
            Active = false;
            corners.Clear();
            lookAt = 0f;
            waiting = false;
        }

        /// <summary>Where the unit should head now on its way to target: target itself, or the next corner round what is in the way.</summary>
        public Vector3 Via(Vector3 pos, Vector3 target, float radius)
        {
            float now = Time.time;
            if (Active)
            {
                float mx = target.x - goal.x, mz = target.z - goal.z;
                if (mx * mx + mz * mz > RetargetDistance * RetargetDistance && now >= replanAt) { Active = false; lookAt = 0f; }
                else
                {
                    while (next < corners.Count - 1 && Flat2(corners[next] - pos) < CornerReached * CornerReached) next++;
                    if (now >= checkAt)
                    {
                        checkAt = now + CheckEvery;
                        // The straight way and the corners ahead, on the ground gathered once
                        Vector3 reach = Reach(pos, target);
                        float minX = Mathf.Min(pos.x, reach.x), minZ = Mathf.Min(pos.z, reach.z), maxX = Mathf.Max(pos.x, reach.x), maxZ = Mathf.Max(pos.z, reach.z);
                        for (int i = next; i < corners.Count; i++)
                        {
                            Vector3 c = Reach(pos, corners[i]);
                            minX = Mathf.Min(minX, c.x); minZ = Mathf.Min(minZ, c.z); maxX = Mathf.Max(maxX, c.x); maxZ = Mathf.Max(maxZ, c.z);
                        }
                        LocalPaths.Hold(minX - 0.5f, minZ - 0.5f, maxX + 0.5f, maxZ + 0.5f, radius * 0.9f); // (a little room: Clear rounds its own end)
                        try
                        {
                            if (LocalPaths.Clear(pos, target, radius * 0.8f, target, slack)) { Active = false; lookAt = now + LookEvery; return target; }
                            while (next < corners.Count - 1 && LocalPaths.Clear(pos, corners[next + 1], radius * 0.9f, target, slack)) next++;
                        }
                        finally { LocalPaths.Release(); }
                    }
                    if (next >= corners.Count - 1 && Flat2(corners[corners.Count - 1] - pos) < CornerReached * CornerReached) { Active = false; lookAt = 0f; return target; }
                    return corners[next];
                }
            }
            if (now < lookAt) return target;
            bool found, spent;
            if (waiting && now < waitUntil && Flat2(target - waitingFor) < 1f)
                found = LocalPaths.TryFind(pos, target, radius, slack, corners, out spent); // the look stands: only the search
            else
            {
                waiting = false;
                lookAt = now + LookEvery;
                // The goal's slack, the straight way and the search window all lie within GoalSlack's 12 m round the two
                LocalPaths.Hold(Mathf.Min(pos.x, target.x) - 12f, Mathf.Min(pos.z, target.z) - 12f,
                                Mathf.Max(pos.x, target.x) + 12f, Mathf.Max(pos.z, target.z) + 12f, radius);
                try
                {
                    slack = LocalPaths.GoalSlack(target, radius);
                    if (LocalPaths.Clear(pos, target, radius * 0.8f, target, slack)) { Unreachable = false; return target; }
                    found = LocalPaths.TryFind(pos, target, radius, slack, corners, out spent);
                }
                finally { LocalPaths.Release(); }
            }
            if (!found)
            {
                if (spent)
                {
                    lookAt = 0f; // next frame
                    if (!waiting) { waiting = true; waitingFor = target; waitUntil = now + LookEvery; }
                }
                else { waiting = false; Unreachable = true; lookAt = now + 2f; }
                return target;
            }
            waiting = false;
            Unreachable = false;
            Active = corners.Count > 1;
            next = 1;
            goal = target;
            replanAt = now + ReplanEvery;
            checkAt = now + CheckEvery;
            return Active ? corners[next] : target;
        }

        private static float Flat2(Vector3 v) => v.x * v.x + v.z * v.z;

        /// <summary>The farthest LocalPaths.Clear looks from a toward b (MaxReach along it).</summary>
        private static Vector3 Reach(Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x, dz = b.z - a.z, length = Mathf.Sqrt(dx * dx + dz * dz);
            if (length <= LocalPaths.MaxReach) return b;
            float t = LocalPaths.MaxReach / length;
            return new Vector3(a.x + dx * t, b.y, a.z + dz * t);
        }
    }
}
