using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.Building;
using BattleOfAges.RTS;
using BattleOfAges.Utils;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>Visual review of the reception hall (§22.12): from outside at its door, and inside down the hall. CAPTURE_DIR: the output folder.</summary>
    [Explicit("Visual capture tool, run on demand")]
    public class HallCapture
    {
        [UnityTest, Timeout(180000)]
        public IEnumerator ReceptionHall()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Directory.GetCurrentDirectory(), ".agent_vision", "hall");
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(2f);
            GameObject player = GameObject.Find("Player");
            Assert.IsNotNull(player);
            Vector3 fwd = player.transform.forward; fwd.y = 0f; fwd.Normalize();
            Vector3 at = player.transform.position + fwd * 30f;
            at.y = RtsUnit.GetTerrainHeight(at);
            GameObject hall = BuildingPlacementSystem.CreateBuilding(BuildingType.ReceptionHall);
            hall.transform.SetPositionAndRotation(at, Quaternion.LookRotation(-fwd)); // its door towards the player
            yield return null;

            Vector3 Local(float x, float y, float z) => hall.transform.TransformPoint(new Vector3(x, y, z));
            float hl = ZoneBuildingBuilder.HallLength * 0.5f;
            var capture = new CaptureRenderer(dir, 4, 70f);
            capture.Shoot(0, "outside", Local(-9f, 4f, -hl - 16f), Local(0f, 3f, 0f));
            capture.Shoot(1, "door", Local(0f, 1.7f, -hl - 5f), Local(0f, 1.8f, hl));
            capture.Shoot(2, "inside", Local(0f, 1.7f, -hl + 2f), Local(0f, 1.2f, hl - 2f));

            // A king's envoy waiting before the dais (§22.12)
            AI.Diplomacy.Reset(neutral: true);
            int king = UnitSpatialGrid.TeamKingdomFirst;
            AI.Diplomacy.SendEnvoy(king, UnitSpatialGrid.TeamPlayer, AI.OfferKind.Embassies, 0, 0, out _);
            Combat.WorldClock.GameHours += Combat.GameBalance.EnvoyMinHours + 1.0;
            AI.Diplomacy.Tick();
            AI.EnvoyUnit.Sync(1f);
            Time.timeScale = 10f;
            float t = 0f;
            while (t < 6f) { t += Time.unscaledDeltaTime; yield return null; }
            Time.timeScale = 1f;
            yield return new WaitForSeconds(0.5f);
            capture.Shoot(3, "envoy", Local(-1.5f, 1.7f, hl - 12f), Local(0f, 1.3f, hl - 6f));

            // A king's embassy by the player's town hall
            Vector3 townAt = player.transform.position - fwd * 25f;
            townAt.y = RtsUnit.GetTerrainHeight(townAt);
            GameObject town = TownHall.Current != null ? TownHall.Current.gameObject : TownHall.CreatePrefab("CaptureTown");
            if (TownHall.Current == null || town.name == "CaptureTown") town.transform.position = townAt;
            AI.NpcKingdom k = AI.NpcKingdom.Found(player.transform.position + new Vector3(800f, 0f, 0f), "Сусіди", 2, 10);
            k.Economy.Wood = 200f; k.Economy.Ore = 50f;
            yield return null;
            AI.Diplomacy.Sign(k.Team, UnitSpatialGrid.TeamPlayer, AI.OfferKind.Embassies);
            AI.Diplomacy.BuildEmbassy(k.Team, UnitSpatialGrid.TeamPlayer, out _);
            Combat.WorldClock.GameHours += Combat.GameBalance.EmbassyBuildHours + 1.0;
            AI.EmbassyBuilding.Sync(5f);
            yield return null;
            var capture2 = new CaptureRenderer(Path.Combine(dir, "embassy"), 1, 60f);
            AI.EmbassyBuilding house = AI.EmbassyBuilding.Find(k.Team, UnitSpatialGrid.TeamPlayer);
            if (house != null)
            {
                Vector3 front = house.transform.TransformPoint(new Vector3(-6f, 3f, 12f));
                capture2.Shoot(0, "embassy", front, house.transform.position + Vector3.up * 2.5f);
            }
            capture.Finish();
            capture2.Finish();
            AI.Diplomacy.Reset(neutral: false);
        }
    }
}
