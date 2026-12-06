using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using BattleOfAges.World;
using static BattleOfAges.PlayModeTests.TestKit;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Ways round obstacles (RTS.LocalPaths): known issue 56, a worker running on the spot in a gap between a sawmill and a
    /// boulder too narrow for it, now goes round; the search finds a way a unit can walk, and leaves open ground alone.
    /// </summary>
    public class LocalPathTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private static readonly Vector3 Base = new Vector3(-90f, 0f, 110f);

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            yield return null;
            if (ResourceManager.Instance == null) spawned.Add(new GameObject("Resources", typeof(ResourceManager)));
            foreach (BuildingNode b in new List<BuildingNode>(BuildingNode.Active)) if (b != null) Object.Destroy(b.gameObject);
            foreach (NpcResourceGatherer w in new List<NpcResourceGatherer>(WorkerRegistry.ActiveWorkers)) if (w != null) Object.Destroy(w.gameObject);
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in spawned)
            {
                if (go == null) continue;
                SolidProps.Remove(go);
                Object.Destroy(go);
            }
            spawned.Clear();
            Footprints.Refresh();
            WorldSettings.Set(0, 0f);
        }

        /// <summary>A sawmill at the base, and a boulder east of it leaving a gap of 0.5 m (a unit is 0.8 m wide).</summary>
        private Vector3 SawmillAndBoulder()
        {
            Vector3 at = Base;
            at.y = RtsUnit.GetTerrainHeight(at);
            GameObject mill = BuildingPlacementSystem.CreateBuilding(BuildingType.Sawmill);
            mill.transform.SetPositionAndRotation(at, Quaternion.identity);
            spawned.Add(mill);
            float half = Mathf.Max(BuildingData.GetDefinition(BuildingType.Sawmill).Size.x, BuildingData.GetDefinition(BuildingType.Sawmill).Size.z) * 0.5f;
            var rock = new GameObject("TestBoulder");
            rock.transform.position = at + new Vector3(half + 0.5f + 1.5f, 0f, 0f);
            spawned.Add(rock);
            SolidProps.Set(rock, rock.transform.position, 1.5f);
            Footprints.Refresh();
            return at + new Vector3(half + 0.25f, 0f, 0f); // the gap's middle
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator AWorker_SentThroughAGapTooNarrow_GoesRoundIt()
        {
            Vector3 gap = SawmillAndBoulder();
            Vector3 from = gap + new Vector3(0f, 0f, -8f), to = gap + new Vector3(0f, 0f, 8f);
            from.y = RtsUnit.GetTerrainHeight(from);
            to.y = RtsUnit.GetTerrainHeight(to);
            Assert.IsFalse(LocalPaths.Clear(from, to, 0.4f * 0.8f, to, 0.75f), "the straight way is blocked");

            GameObject w = BuildingNode.CreateWorkerNpc(from, "NPC_Through");
            spawned.Add(w);
            w.GetComponent<NpcResourceGatherer>().SetGatherDirective(GatherDirective.Idle);
            RtsUnit unit = w.GetComponent<RtsUnit>();
            yield return null;
            yield return null;
            unit.IssueMoveCommand(to);
            bool routed = false;
            yield return Until(() => !unit.HasMoveTarget, 20f, () => routed |= unit.LocalRoute.Active);
            Vector3 p = unit.transform.position;
            Assert.Less(new Vector2(p.x - to.x, p.z - to.z).magnitude, 1.5f, $"it got there (stands at {p - gap} from the gap)");
            Assert.IsTrue(routed, "by a way round");
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator TheSearch_FindsAWayAUnitFits_AndOpenGroundNeedsNone()
        {
            Vector3 gap = SawmillAndBoulder();
            yield return null;
            Vector3 from = gap + new Vector3(0f, 0f, -8f), to = gap + new Vector3(0f, 0f, 8f);
            var corners = new List<Vector3>();
            LocalPaths.SearchesPerFrame = 4;
            Assert.IsTrue(LocalPaths.TryFind(from, to, 0.4f, corners, out bool spent), "a way round, spent " + spent);
            Assert.GreaterOrEqual(corners.Count, 3, "with a corner or two");
            for (int i = 0; i + 1 < corners.Count; i++)
                Assert.IsTrue(LocalPaths.Clear(corners[i], corners[i + 1], 0.4f * 0.85f, to, 0.75f), $"leg {i} is walkable: {corners[i]} -> {corners[i + 1]}");
            float length = 0f;
            for (int i = 0; i + 1 < corners.Count; i++) length += Vector3.Distance(new Vector3(corners[i].x, 0f, corners[i].z), new Vector3(corners[i + 1].x, 0f, corners[i + 1].z));
            Assert.Less(length, 30f, "round the boulder, not the long way");

            var route = new LocalRoute();
            Vector3 via = route.Via(gap + new Vector3(30f, 0f, -20f), gap + new Vector3(30f, 0f, 20f), 0.4f);
            Assert.IsFalse(route.Active, "open ground: straight on, no search");
            Assert.AreEqual(gap.x + 30f, via.x, 1e-4f);
        }

        /// <summary>
        /// A look (the goal's slack, the straight way, the search) gathers the buildings and props round it once, not four
        /// times; a unit waiting for a search of the frame's few gathers nothing more while it waits.
        /// </summary>
        [UnityTest, Timeout(30000)]
        public IEnumerator ALook_GathersTheGroundOnce_AndWaitingGathersNothing()
        {
            Vector3 gap = SawmillAndBoulder();
            yield return null;
            Vector3 from = gap + new Vector3(0f, 0f, -8f), to = gap + new Vector3(0f, 0f, 8f);
            int searches = LocalPaths.SearchesPerFrame;
            try
            {
                var found = new LocalRoute();
                int before = LocalPaths.Gatherings;
                found.Via(from, to, 0.4f);
                Assert.IsTrue(found.Active, "a way round");
                Assert.AreEqual(1, LocalPaths.Gatherings - before, "slack, straight way and search: one gathering");

                LocalPaths.SearchesPerFrame = 0; // every search waits
                yield return null;
                var route = new LocalRoute();
                before = LocalPaths.Gatherings;
                route.Via(from, to, 0.4f);
                Assert.IsFalse(route.Active, "no search this frame");
                Assert.AreEqual(1, LocalPaths.Gatherings - before, "the look: one gathering");
                yield return null;
                before = LocalPaths.Gatherings;
                route.Via(from, to, 0.4f);
                Assert.AreEqual(0, LocalPaths.Gatherings - before, "waiting for a search: nothing gathered again");

                LocalPaths.SearchesPerFrame = 4;
                yield return null;
                route.Via(from, to, 0.4f);
                Assert.IsTrue(route.Active, "its turn came: a way round");
            }
            finally { LocalPaths.SearchesPerFrame = searches; }
        }
            /// <summary>
        /// The author's report (2026-11-22): a knight of the player's stuck among the houses of a housing zone. Houses grow on
        /// the zone's 8 m cells; an own knight (a worker promoted, told to stay idle) is sent across the block by several ways
        /// and must get to each spot.
        /// </summary>
        [UnityTest, Timeout(120000)]
        public IEnumerator AKnight_SentAcrossAHousingBlock_GetsThere()
        {
            Vector3 origin = Base + new Vector3(40f, 0f, 0f);
            for (int ix = 0; ix < 3; ix++)
                for (int iz = 0; iz < 3; iz++)
                {
                    Vector3 at = origin + new Vector3(ix * ZoneMap.CellSize, 0f, iz * ZoneMap.CellSize);
                    at.y = RtsUnit.GetTerrainHeight(at);
                    GameObject house = BuildingPlacementSystem.CreateBuilding(BuildingType.WorkerHouse);
                    house.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, (ix + iz) % 2 == 0 ? 0f : 90f, 0f));
                    spawned.Add(house);
                }
            Footprints.Refresh();
            float s = ZoneMap.CellSize; // a house to a cell, as a housing zone grows them
            Vector3 start = OnGround(origin + new Vector3(-8f, 0f, s * 0.5f));
            GameObject knightObj = BattleOfAges.UI.DevTools.SpawnOwn(UnitRank.Knight, start);
            spawned.Add(knightObj);
            knightObj.GetComponent<NpcResourceGatherer>().SetGatherDirective(GatherDirective.Idle);
            RtsUnit knight = knightObj.GetComponent<RtsUnit>();
            yield return null;
            yield return null;
            Assert.AreEqual(UnitRank.Knight, knightObj.GetComponent<UnitProgress>().Rank);
            var goals = new[]
            {
                origin + new Vector3(s * 2f + 8f, 0f, s * 0.5f),  // through the lane between the first two rows
                origin + new Vector3(s * 0.5f, 0f, s * 1.5f),     // into the middle of the block
                origin + new Vector3(s * 2f + 6f, 0f, s * 2f + 6f), // out past the far corner
                origin + new Vector3(s * 1f, 0f, -6f),            // back round the near side
                origin + new Vector3(s * 1.5f, 0f, s * 0.5f),     // into a lane from the side
            };
            var report = new System.Text.StringBuilder();
            int failed = 0;
            foreach (Vector3 g in goals)
            {
                Vector3 goal = OnGround(g);
                knight.IssueMoveCommand(goal);
                yield return Until(() => !knight.HasMoveTarget, 30f);
                Vector3 p = knight.transform.position;
                float off = new Vector2(p.x - goal.x, p.z - goal.z).magnitude;
                report.AppendLine($"to {goal - origin}: stands {off:0.0} m off at {p - origin}, still moving {knight.HasMoveTarget}");
                if (off > 1.5f) failed++;
            }
            Debug.Log("[HousingBlock] " + report);
            Assert.AreEqual(0, failed, "the knight got everywhere:" + System.Environment.NewLine + report);
        }
            /// <summary>
        /// The author's report (2026-11-22): "an invisible building NPCs cannot pass (I can)". A footprint was a square as wide as
        /// the building's longest side: the reception hall (16 x 24 m) kept people 4 m off each long wall, and a sawmill or the HQ
        /// (7 x 6 m) half a metre off their short sides. Now a footprint is the building's own rectangle, turned with it.
        /// </summary>
        [UnityTest, Timeout(30000)]
        public IEnumerator AFootprint_IsTheBuildingsOwnShape_NotASquareOfItsLongestSide()
        {
            foreach ((BuildingType type, float yaw) in new[] { (BuildingType.ReceptionHall, 0f), (BuildingType.ReceptionHall, 90f), (BuildingType.Sawmill, 30f) })
            {
                Vector3 at = OnGround(Base + new Vector3(60f, 0f, 60f));
                GameObject b = BuildingPlacementSystem.CreateBuilding(type);
                b.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
                spawned.Add(b);
                Footprints.Refresh();
                Vector3 size = BuildingData.GetDefinition(type).Size;
                const float unit = 0.4f;
                Vector3 Side(float lx, float lz) => b.transform.TransformPoint(new Vector3(lx, 0f, lz));
                // A step and a half off the narrow way of it (its X side: the hall's long wall, the sawmill's short one): free
                Vector3 beside = Side(size.x * 0.5f + 1.5f, 0f);
                Assert.IsFalse(Footprints.Inside(beside, unit, out _), $"{type} at {yaw}: 1.5 m off its side is open ground");
                // In the building, and just at its far ends: not
                Assert.IsTrue(Footprints.Inside(Side(0f, 0f), unit, out _), $"{type}: its middle is solid");
                Assert.IsTrue(Footprints.Inside(Side(0f, size.z * 0.5f - 0.2f), unit, out _), $"{type}: its end wall is solid");
                Assert.IsTrue(Footprints.Inside(Side(size.x * 0.5f - 0.2f, size.z * 0.5f - 0.2f), unit, out _), $"{type}: its corner is solid");
                spawned.Remove(b);
                Object.DestroyImmediate(b);
                yield return null;
            }
            Footprints.Refresh();
        }
    }
}
