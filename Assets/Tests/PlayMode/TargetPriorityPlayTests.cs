using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Choosing a target by its price in the world (docs/GAME_DESIGN.md §11.5): bandits spread over the workers instead of
    /// all going for one; the military headquarters is one a kingdom, from town hall II, and switches the player's table on.
    /// </summary>
    public class TargetPriorityPlayTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private static readonly Vector3 Base = new Vector3(-60f, 0f, 150f);

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            yield return null;
            if (ResourceManager.Instance == null) spawned.Add(new GameObject("Resources", typeof(ResourceManager)));
            foreach (BuildingNode b in new List<BuildingNode>(BuildingNode.Active)) if (b != null) Object.Destroy(b.gameObject);
            foreach (NpcResourceGatherer w in new List<NpcResourceGatherer>(WorkerRegistry.ActiveWorkers)) if (w != null) Object.Destroy(w.gameObject);
            TargetPriorities.SetPlayerTable(null);
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            TargetPriorities.SetPlayerTable(null);
            WorldSettings.Set(0, 0f);
        }

        private static Vector3 Ground(Vector3 at) { at.y = RtsUnit.GetTerrainHeight(at); return at; }

        [UnityTest, Timeout(60000)]
        public IEnumerator Bandits_SpreadOverTheWorkers_InsteadOfAllOnOne()
        {
            var workers = new List<HealthComponent>();
            for (int i = 0; i < 3; i++)
            {
                GameObject w = BuildingNode.CreateWorkerNpc(Ground(Base + new Vector3(i * 3f, 0f, 0f)), "NPC_Target_" + i);
                spawned.Add(w);
                w.GetComponent<NpcResourceGatherer>().SetGatherDirective(GatherDirective.Idle);
                workers.Add(w.GetComponent<HealthComponent>());
            }
            var bandits = new List<HostileMobAI>();
            for (int i = 0; i < 3; i++)
            {
                GameObject m = HostileCampBuilder.CreateHostileMob(HostileMobType.Bandit, "TargetBandit_" + i);
                m.transform.position = Ground(Base + new Vector3(-1f + i * 0.2f, 0f, 7f)); // all nearest to the first worker
                spawned.Add(m);
                bandits.Add(m.GetComponent<HostileMobAI>());
            }
            yield return null;
            yield return null;

            var taken = new HashSet<HealthComponent>();
            foreach (HostileMobAI b in bandits)
            {
                HealthComponent t = b.FindNearestTarget();
                Assert.IsNotNull(t, "a worker is in reach");
                Assert.IsTrue(workers.Contains(t), "a worker is taken: " + t.name);
                b.SetTarget(t);
                taken.Add(t);
            }
            Assert.AreEqual(3, taken.Count, "each bandit goes for a worker of its own");
            foreach (HealthComponent w in workers)
                Assert.AreEqual(1, UnitSpatialGrid.Attackers(TargetPriorities.GridIdOf(w)), "one on each: " + w.name);
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator TheHeadquarters_IsOneAKingdom_FromTownHallTwo_AndSwitchesTheTableOn()
        {
            GameObject hallGo = TownHall.CreatePrefab("Prio_Hall");
            hallGo.transform.position = Ground(Base + new Vector3(20f, 0f, 0f));
            spawned.Add(hallGo);
            TownHall hall = hallGo.GetComponent<TownHall>();
            hall.Level = 1;
            yield return null;
            Assert.IsFalse(MilitaryHqNode.MayPlace(out string reason), "not from hall I");
            StringAssert.Contains("II", reason);
            hall.Level = 2;
            Assert.IsTrue(MilitaryHqNode.MayPlace(out _), "from hall II");

            GameObject hq = BuildingPlacementSystem.CreateBuilding(BuildingType.MilitaryHq);
            Assert.IsNotNull(hq.GetComponent<MilitaryHqNode>());
            hq.transform.position = Ground(Base + new Vector3(30f, 0f, 0f));
            spawned.Add(hq);
            yield return null;
            Assert.IsFalse(MilitaryHqNode.MayPlace(out _), "one a kingdom");

            var t = new PriorityTable();
            t.Common.Kind[(int)TargetKind.Hero] = 2;
            TargetPriorities.SetPlayerTable(t);
            Assert.AreEqual(2, TargetPriorities.SetFor(UnitSpatialGrid.TeamPlayer, UnitRank.Warrior, false).KindOf(TargetKind.Hero), "a standing headquarters: the player's table");
            Assert.AreSame(TargetPriorities.Balanced, TargetPriorities.SetFor(UnitSpatialGrid.TeamHostile, UnitRank.Warrior, false), "camps: balanced");

            ConstructionSite.Begin(hq, BuildingType.MilitaryHq);
            Assert.AreSame(TargetPriorities.Balanced, TargetPriorities.SetFor(UnitSpatialGrid.TeamPlayer, UnitRank.Warrior, false), "still being built: balanced");

            new Net.PrioritiesCommand { Table = TargetPriorities.SaveJson() }.Execute();
            Assert.AreEqual(2, TargetPriorities.Player.Common.KindOf(TargetKind.Hero), "the command carries the table");
        }
    }
}
