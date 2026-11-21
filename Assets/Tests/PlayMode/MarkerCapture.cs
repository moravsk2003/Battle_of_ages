using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Building;
using BattleOfAges.RTS;
using BattleOfAges.UI;
using BattleOfAges.Utils;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Visual review of own and foreign in first person (UI.HudUnitMarkers): own workers and bandits ahead, shot plain and
    /// with Alt held. CAPTURE_DIR: the output folder. The names are on the screen's canvas, not in these shots.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class MarkerCapture
    {
        [UnityTest, Timeout(180000)]
        public IEnumerator OwnAndForeign()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Directory.GetCurrentDirectory(), ".agent_vision", "markers");
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(2f);
            GameObject player = GameObject.Find("Player");
            Assert.IsNotNull(player);
            Vector3 eye = player.transform.position + Vector3.up * 1.7f;
            Vector3 fwd = player.transform.forward; fwd.y = 0f; fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd);

            Vector3 At(float side, float ahead) { Vector3 p = player.transform.position + fwd * ahead + right * side; p.y = RtsUnit.GetTerrainHeight(p); return p; }
            for (int i = 0; i < 4; i++)
            {
                GameObject w = BuildingNode.CreateWorkerNpc(At(-4f + i * 2.5f, 7f + i), "NPC_Mark_" + i);
                w.GetComponent<NpcResourceGatherer>().SetGatherDirective(GatherDirective.Idle);
            }
            for (int i = 0; i < 6; i++)
            {
                GameObject m = HostileCampBuilder.CreateHostileMob(HostileMobType.Bandit, "MarkBandit_" + i);
                m.transform.position = At(-6f + i * 2.6f, i == 2 ? 14f : 18f + i * 4f);
                // (left on: a disabled one leaves the unit grid)
            }
            yield return null;
            yield return null;

            var capture = new CaptureRenderer(dir, 2, 70f);
            HudUnitMarkers markers = HudUnitMarkers.Instance != null ? HudUnitMarkers.Instance : new GameObject("Markers").AddComponent<HudUnitMarkers>();
            Vector3 look = At(-0.8f, 14f) + Vector3.up * 1.1f; // the third bandit at the sight
            capture.Camera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(look - eye));
            markers.SubmitFor(capture.Camera, false);
            capture.Shoot(0, "plain", eye, look);
            Debug.Log($"[MarkerCapture] plain: chevrons {markers.LastChevrons}, aimed {markers.LastAimed}");
            yield return null;
            markers.SubmitFor(capture.Camera, true);
            capture.Shoot(1, "alt", eye, look);
            Debug.Log($"[MarkerCapture] alt: chevrons {markers.LastChevrons}, labels {markers.LastLabels}");
            capture.Finish();
        }
    }
}
