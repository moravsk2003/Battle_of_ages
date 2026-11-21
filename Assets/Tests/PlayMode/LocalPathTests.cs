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
            float end = Time.time + 20f;
            while (Time.time < end && unit.HasMoveTarget)
            {
                routed |= unit.LocalRoute.Active;
                yield return null;
            }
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
    }
}
