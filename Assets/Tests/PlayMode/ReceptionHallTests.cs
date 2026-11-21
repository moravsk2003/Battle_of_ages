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
    /// <summary>
    /// The reception hall (docs/GAME_DESIGN.md §22.12): one a kingdom, from town hall II; open inside for the hero, through
    /// its door; peace envoys only while it stands; the diplomacy window speaks of it.
    /// </summary>
    public class ReceptionHallTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();
        private static readonly Vector3 Base = new Vector3(-80f, 0f, 120f);

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            yield return null;
            if (ResourceManager.Instance == null) spawned.Add(new GameObject("Resources", typeof(ResourceManager)));
            foreach (BuildingNode b in new List<BuildingNode>(BuildingNode.Active)) if (b != null) Object.Destroy(b.gameObject);
            Diplomacy.Reset(neutral: true);
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            NpcKingdom.RemoveAll();
            foreach (EnvoyUnit u in new List<EnvoyUnit>(EnvoyUnit.All)) if (u != null) Object.Destroy(u.gameObject);
            foreach (EmbassyBuilding b in new List<EmbassyBuilding>(EmbassyBuilding.All)) if (b != null) Object.Destroy(b.gameObject);
            Time.timeScale = 1f;
            DiplomacyUI.CloseWindow();
            Diplomacy.Reset(neutral: false);
            WorldSettings.Set(0, 0f);
        }

        private static Vector3 Ground(Vector3 at) { at.y = RtsUnit.GetTerrainHeight(at); return at; }

        [UnityTest, Timeout(60000)]
        public IEnumerator TheHall_IsOneAKingdom_FromHallTwo_OpenInside_AndLetsEnvoysGo()
        {
            GameObject hallGo = TownHall.CreatePrefab("Recv_Town");
            hallGo.transform.position = Ground(Base + new Vector3(-30f, 0f, 0f));
            spawned.Add(hallGo);
            TownHall town = hallGo.GetComponent<TownHall>();
            town.Level = 1;
            yield return null;
            Assert.IsFalse(ReceptionHallNode.MayPlace(out string reason), "not from hall I");
            StringAssert.Contains("II", reason);
            town.Level = 2;
            Assert.IsTrue(ReceptionHallNode.MayPlace(out _));

            GameObject hall = BuildingPlacementSystem.CreateBuilding(BuildingType.ReceptionHall);
            Assert.IsNotNull(hall.GetComponent<ReceptionHallNode>());
            hall.transform.position = Ground(Base);
            spawned.Add(hall);
            yield return new WaitForFixedUpdate();
            yield return null;
            Assert.IsFalse(ReceptionHallNode.MayPlace(out _), "one a kingdom");
            Assert.IsTrue(ReceptionHallNode.Stands);

            // Inside: room for the hero to stand, and the way in through the door is clear
            Vector3 inside = hall.transform.position + Vector3.up * 1.3f;
            Assert.AreEqual(0, CountSolid(Physics.OverlapCapsule(inside - Vector3.up * 0.5f, inside + Vector3.up * 0.5f, 0.4f)), "the middle of the hall is empty");
            Vector3 door = hall.transform.position + new Vector3(0f, 1.5f, -ZoneBuildingBuilder.HallLength * 0.5f - 3f);
            float first = FirstWall(door);
            Assert.Greater(first, ZoneBuildingBuilder.HallLength * 0.8f, "through the door to the back wall");
            Assert.Less(FirstWall(door + Vector3.right * 4f), 4f, "beside the door: the front wall");

            int kingdom = UnitSpatialGrid.TeamKingdomFirst;
            Diplomacy.Declare(kingdom, UnitSpatialGrid.TeamPlayer, Stance.War);
            Assert.IsTrue(Diplomacy.SendPeaceEnvoy(UnitSpatialGrid.TeamPlayer, kingdom, out string why), "from a standing hall: " + why);
            Object.Destroy(hall);
            yield return null;
            Assert.IsFalse(ReceptionHallNode.Stands);
        }

        /// <summary>How far ahead the hall's own nearest wall is (the scene's trees and rocks do not count).</summary>
        private static float FirstWall(Vector3 from)
        {
            float best = float.MaxValue;
            foreach (RaycastHit h in Physics.RaycastAll(from, Vector3.forward, 40f, ~0, QueryTriggerInteraction.Ignore))
                if (h.collider.GetComponentInParent<ReceptionHallNode>() != null) best = Mathf.Min(best, h.distance);
            return best;
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AKingsEnvoy_WalksIntoTheHall_WaitsForAnAnswer_ThenLeaves()
        {
            GameObject town = TownHall.CreatePrefab("Envoy_Town");
            town.transform.position = Ground(Base + new Vector3(-30f, 0f, 0f));
            spawned.Add(town);
            GameObject hall = BuildingPlacementSystem.CreateBuilding(BuildingType.ReceptionHall);
            hall.transform.position = Ground(Base);
            spawned.Add(hall);
            yield return null;

            int king = UnitSpatialGrid.TeamKingdomFirst, me = UnitSpatialGrid.TeamPlayer;
            double start = Combat.WorldClock.GameHours;
            Assert.IsTrue(Diplomacy.SendEnvoy(king, me, OfferKind.Pact, 0, 0, out string why), why);
            Combat.WorldClock.GameHours = start + Combat.GameBalance.EnvoyMinHours + 1.0;
            Diplomacy.Tick();
            DiplomacyEnvoy e = Diplomacy.EnvoyOnWay(king, me);
            Assert.IsNotNull(e);
            Assert.IsTrue(e.Waiting, "it got to the hall and waits");

            EnvoyUnit.Sync(1f);
            EnvoyUnit u = null;
            foreach (EnvoyUnit x in EnvoyUnit.All) if (x.EnvoyId == e.Id) u = x;
            Assert.IsNotNull(u, "a person stands for it");
            spawned.Add(u.gameObject);
            Time.timeScale = 10f;
            float t = 0f;
            while (!u.Waiting && t < 20f) { t += Time.unscaledDeltaTime; yield return null; }
            Time.timeScale = 1f;
            Assert.IsTrue(u.Waiting, "it walked in");
            Assert.IsTrue(ReceptionHallNode.IsHallAt(u.transform.position.x, u.transform.position.z), "and stands inside the hall");

            Assert.IsTrue(Diplomacy.Answer(e.Id, accept: true));
            Assert.IsTrue(Diplomacy.InPact(king, me), "the pact is signed");
            EnvoyUnit.Sync(1f);
            Assert.IsFalse(u.Waiting, "and it goes");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AKingsEmbassy_StandsByThePlayersHall_ClearOfIt_AndGoesInWar()
        {
            GameObject town = TownHall.CreatePrefab("Embassy_Town");
            town.transform.position = Ground(Base + new Vector3(-30f, 0f, 0f));
            spawned.Add(town);
            NpcKingdom k = NpcKingdom.Found(Base + new Vector3(600f, 0f, 0f), "Embassy_King", 2, 10);
            spawned.Add(k.gameObject);
            k.Economy.Wood = 200f; k.Economy.Ore = 50f;
            yield return null;

            int me = UnitSpatialGrid.TeamPlayer;
            Diplomacy.Sign(k.Team, me, OfferKind.Embassies);
            Assert.IsTrue(Diplomacy.BuildEmbassy(k.Team, me, out string why), why);
            Combat.WorldClock.GameHours += Combat.GameBalance.EmbassyBuildHours + 1.0;
            EmbassyBuilding.Sync(5f);
            EmbassyBuilding house = EmbassyBuilding.Find(k.Team, me);
            Assert.IsNotNull(house, "the king's embassy stands");
            spawned.Add(house.gameObject);
            float d = Vector3.Distance(house.transform.position, town.transform.position);
            Assert.That(d, Is.InRange(12f, 50f), "by the player's town hall");
            Assert.IsFalse(Footprints.Inside(house.transform.position, 3f, out _), "not on a building");
            Assert.IsTrue(World.SolidProps.Inside(house.transform.position, 0.5f, out _), "solid to the units");

            Diplomacy.Declare(me, k.Team, Stance.War);
            EmbassyBuilding.Sync(5f);
            yield return null;
            Assert.IsTrue(house == null, "war closed it");
        }

        private static int CountSolid(Collider[] hits)
        {
            int n = 0;
            foreach (Collider c in hits) if (c != null && !c.isTrigger && !(c is TerrainCollider) && c.GetComponentInParent<ReceptionHallNode>() != null) n++;
            return n;
        }
    }
}
