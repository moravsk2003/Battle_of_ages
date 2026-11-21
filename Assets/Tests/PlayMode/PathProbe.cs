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
    /// What ways round obstacles (RTS.LocalPaths) cost in a fight: 100 of the player's against 100 bandits, once on open ground
    /// and once among houses and boulders. Logs "[PathProbe]" lines: searches, their time a frame, routes walked, frame time.
    /// </summary>
    [Explicit("Movement measurement, run on demand")]
    public class PathProbe
    {
        private readonly List<GameObject> spawned = new List<GameObject>();

        [UnityTest, Timeout(600000)]
        public IEnumerator HundredOnHundred()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            yield return null;
            if (ResourceManager.Instance == null) spawned.Add(new GameObject("Resources", typeof(ResourceManager)));
            yield return Fight("open field", new Vector3(-100f, 0f, 120f), false);
            yield return Fight("houses and rocks", new Vector3(100f, 0f, 120f), true);
            WorldSettings.Set(0, 0f);
        }

        private IEnumerator Fight(string scene, Vector3 c, bool obstacles)
        {
            if (obstacles)
            {
                var rng = new System.Random(7);
                for (int i = 0; i < 10; i++)
                {
                    Vector3 at = c + new Vector3(-20f + (i % 5) * 10f + (float)rng.NextDouble() * 3f, 0f, i < 5 ? -4f : 5f);
                    at.y = RtsUnit.GetTerrainHeight(at);
                    GameObject b = BuildingPlacementSystem.CreateBuilding(i % 3 == 0 ? BuildingType.Sawmill : BuildingType.WorkerHouse);
                    b.transform.SetPositionAndRotation(at, Quaternion.identity);
                    spawned.Add(b);
                }
                for (int i = 0; i < 14; i++)
                {
                    var rock = new GameObject("ProbeBoulder");
                    rock.transform.position = c + new Vector3(-24f + (float)rng.NextDouble() * 48f, 0f, -10f + (float)rng.NextDouble() * 20f);
                    spawned.Add(rock);
                    SolidProps.Set(rock, rock.transform.position, 0.8f + (float)rng.NextDouble() * 1.2f);
                }
                Footprints.Refresh();
            }

            var ours = new List<RtsUnit>();
            for (int i = 0; i < 100; i++)
            {
                Vector3 at = c + new Vector3(-11f + (i % 10) * 2.2f, 0f, -24f - (i / 10) * 1.6f);
                at.y = RtsUnit.GetTerrainHeight(at);
                GameObject w = BuildingNode.CreateWorkerNpc(at, "NPC_Probe_" + i);
                spawned.Add(w);
                w.GetComponent<NpcResourceGatherer>().SetGatherDirective(GatherDirective.Idle);
                ours.Add(w.GetComponent<RtsUnit>());
            }
            var theirs = new List<AIBaseController>();
            for (int i = 0; i < 100; i++)
            {
                Vector3 at = c + new Vector3(-11f + (i % 10) * 2.2f, 0f, 24f + (i / 10) * 1.6f);
                at.y = RtsUnit.GetTerrainHeight(at);
                GameObject m = HostileCampBuilder.CreateHostileMob(HostileMobType.Bandit, "ProbeBandit_" + i);
                m.transform.position = at;
                spawned.Add(m);
                theirs.Add(m.GetComponent<AIBaseController>());
            }
            yield return null;
            yield return null;
            foreach (RtsUnit u in ours) u.IssueAttackMove(c + new Vector3(0f, 0f, 30f));
            foreach (AIBaseController a in theirs) if (a != null) a.SetMoveDestination(c + new Vector3(0f, 0f, -30f));

            long expanded0 = LocalPaths.Expanded;
            int searches0 = LocalPaths.Searches, found0 = LocalPaths.Found;
            double ms0 = LocalPaths.Milliseconds, look0 = LocalPaths.LookMilliseconds;
            int looks0 = LocalPaths.Looks;
            int frames = 0, peakRoutes = 0, worstSearchesInFrame = 0;
            double worstMs = 0, frameSum = 0;
            float end = Time.time + 40f;
            while (Time.time < end)
            {
                int s = LocalPaths.Searches;
                double ms = LocalPaths.Milliseconds;
                yield return null;
                frames++;
                frameSum += Time.unscaledDeltaTime * 1000f;
                worstSearchesInFrame = Mathf.Max(worstSearchesInFrame, LocalPaths.Searches - s);
                worstMs = System.Math.Max(worstMs, LocalPaths.Milliseconds - ms);
                int routes = 0;
                foreach (RtsUnit u in ours) if (u != null && u.LocalRoute.Active) routes++;
                foreach (AIBaseController a in theirs) if (a != null && a.LocalRoute.Active) routes++;
                peakRoutes = Mathf.Max(peakRoutes, routes);
            }
            int aliveOurs = 0, aliveTheirs = 0;
            foreach (RtsUnit u in ours) if (u != null && u.gameObject.activeInHierarchy) aliveOurs++;
            foreach (AIBaseController a in theirs) if (a != null && a.gameObject.activeInHierarchy) aliveTheirs++;
            int searches = LocalPaths.Searches - searches0;
            double total = LocalPaths.Milliseconds - ms0;
            Debug.Log($"[PathProbe] {scene}: {frames} frames, frame {frameSum / Mathf.Max(1, frames):0.0} ms; searches {searches} (found {LocalPaths.Found - found0}), " +
                      $"{total:0.0} ms in all, {total / Mathf.Max(1, frames):0.000} ms a frame, worst frame {worstMs:0.00} ms / {worstSearchesInFrame} searches, " +
                      $"{(searches > 0 ? total / searches : 0):0.000} ms a search, {(LocalPaths.Expanded - expanded0) / (double)Mathf.Max(1, searches):0} cells; routes walked at once up to {peakRoutes}; line checks {LocalPaths.Looks - looks0}, {(LocalPaths.LookMilliseconds - look0) / Mathf.Max(1, frames):0.000} ms a frame; left standing {aliveOurs} / {aliveTheirs}");

            foreach (GameObject go in spawned)
            {
                if (go == null) continue;
                SolidProps.Remove(go);
                Object.Destroy(go);
            }
            spawned.Clear();
            yield return null;
            Footprints.Refresh();
        }
    }
}
