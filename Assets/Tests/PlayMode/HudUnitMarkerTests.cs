using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Building;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using BattleOfAges.UI;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>Own and foreign in first person (UI.HudUnitMarkers): the chevrons' reach, Alt, and the enemy at the sight.</summary>
    public class HudUnitMarkerTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private static readonly Vector3 Base = new Vector3(-40f, 0f, 170f);

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            yield return null;
            if (ResourceManager.Instance == null) spawned.Add(new GameObject("Resources", typeof(ResourceManager)));
            foreach (NpcResourceGatherer w in new List<NpcResourceGatherer>(WorkerRegistry.ActiveWorkers)) if (w != null) Object.Destroy(w.gameObject);
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            WorldSettings.Set(0, 0f);
        }

        private static Vector3 Ground(Vector3 at) { at.y = RtsUnit.GetTerrainHeight(at); return at; }

        [Test]
        public void Chevrons_ShowNearAndFadeOut_AltShowsFarToo()
        {
            const float mpp = 0.001f;
            Assert.AreEqual(0.4f, HudUnitMarkers.ChevronSize(10f, false, mpp), 1e-4f, "full size up close");
            float fading = HudUnitMarkers.ChevronSize(25f, false, mpp);
            Assert.That(fading, Is.GreaterThan(0f).And.LessThan(0.4f), "shrinking towards the end of the reach");
            Assert.AreEqual(0f, HudUnitMarkers.ChevronSize(35f, false, mpp), "none beyond 30 m");
            Assert.Greater(HudUnitMarkers.ChevronSize(35f, true, mpp), 0f, "Alt: far ones too");
            Assert.GreaterOrEqual(HudUnitMarkers.ChevronSize(100f, true, mpp), 10f * mpp * 100f - 1e-4f, "never under a few pixels");
            Assert.AreEqual(0f, HudUnitMarkers.ChevronSize(130f, true, mpp), "not beyond 120 m");
        }

        [Test]
        public void TheOwnSide_IsCalledOwn()
        {
            StringAssert.Contains(Loc.Pick("свої", "own"), HudUnitMarkers.SideName(UnitSpatialGrid.TeamPlayer));
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator TheEnemyAtTheSight_IsTheOneStraightAhead_NotAFriend()
        {
            Vector3 eye = Ground(Base) + Vector3.up * 1.7f;
            GameObject friend = BuildingNode.CreateWorkerNpc(Ground(Base + new Vector3(0f, 0f, 5f)), "NPC_Sight");
            spawned.Add(friend);
            friend.GetComponent<NpcResourceGatherer>().SetGatherDirective(GatherDirective.Idle);
            GameObject ahead = HostileCampBuilder.CreateHostileMob(HostileMobType.Bandit, "SightAhead");
            ahead.transform.position = Ground(Base + new Vector3(0f, 0f, 12f));
            spawned.Add(ahead);
            GameObject aside = HostileCampBuilder.CreateHostileMob(HostileMobType.Bandit, "SightAside");
            aside.transform.position = Ground(Base + new Vector3(5f, 0f, 9f));
            spawned.Add(aside);
            yield return null;
            yield return null;

            int aimed = HudUnitMarkers.Aimed(eye, Vector3.forward, UnitSpatialGrid.TeamPlayer);
            Assert.GreaterOrEqual(aimed, 0, "an enemy at the sight");
            Assert.AreSame(ahead.GetComponent<AIBaseController>(), UnitSpatialGrid.Owner(aimed), "the one straight ahead, past the friend before it");
            Assert.Less(HudUnitMarkers.Aimed(eye, Vector3.back, UnitSpatialGrid.TeamPlayer), 0, "nobody behind");
        }
    }
}
