using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Visual review tool for the scene's boulders as the game's camera sees them (not a regular test): one boulder among
    /// the most others, from 15 to 150 m down a 35° slope, with the sun behind the camera and against it, and an overview of
    /// the steppe. Grass on. ROCKS_CODE=1 shoots the code-built rocks (before / after). CAPTURE_DIR = output folder.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class RockCapture
    {
        [UnityTest]
        public IEnumerator CaptureBouldersFar()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "rocks");
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1f);

            GameObject group = GameObject.Find("StylizedBoulders");
            Assert.IsNotNull(group, "the scene's boulders");
            var rocks = new List<Transform>();
            foreach (Transform t in group.transform) if (t.gameObject.activeInHierarchy) rocks.Add(t);
            Assert.Greater(rocks.Count, 0);
            Transform target = rocks[0];
            int best = -1;
            foreach (Transform a in rocks)
            {
                int near = 0;
                foreach (Transform b in rocks) if (a != b && (a.position - b.position).sqrMagnitude < 60f * 60f) near++;
                if (near > best) { best = near; target = a; }
            }
            Vector3 c = target.position + Vector3.up * 0.6f;

            Light sun = RenderSettings.sun;
            Vector3 toSun = sun != null ? -sun.transform.forward : Vector3.back;
            toSun.y = 0f;
            toSun = toSun.sqrMagnitude > 1e-4f ? toSun.normalized : Vector3.back;
            Vector3 Down(Vector3 flat, float d) => c + flat * d * Mathf.Cos(35f * Mathf.Deg2Rad) + Vector3.up * d * Mathf.Sin(35f * Mathf.Deg2Rad);
            Vector3 side = Quaternion.Euler(0f, 35f, 0f) * toSun;
            var views = new List<(string, Vector3, Vector3)>
            {
                ("sunlit_15m", Down(side, 15f), c),
                ("sunlit_30m", Down(side, 30f), c),
                ("sunlit_60m", Down(side, 60f), c),
                ("sunlit_100m", Down(side, 100f), c),
                ("sunlit_150m", Down(side, 150f), c),
                ("against_sun_30m", Down(-side, 30f), c),
                ("against_sun_80m", Down(-side, 80f), c),
                ("overview", c + side * 70f + Vector3.up * 45f, c - side * 40f),
            };
            var capture = new CaptureRenderer(dir, views.Count, 60f, drawGrass: true);
            for (int i = 0; i < views.Count; i++)
            {
                capture.Camera.transform.SetPositionAndRotation(views[i].Item2, Quaternion.LookRotation(views[i].Item3 - views[i].Item2));
                yield return null;
                capture.Shoot(i, views[i].Item1, views[i].Item2, views[i].Item3);
                yield return null;
            }
            capture.Finish();
            Debug.Log($"[RockCapture] {rocks.Count} boulders, target {target.name} scale {target.localScale}, {best} within 60 m");
        }
    }
}
