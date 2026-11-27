using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.RTS;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Visual review, not a regular test: a kingdom's town with its wall ring (hall III) seen as a player sees it, from eye
    /// height 100 and 150 m off: with the sun behind the camera, against the sun, and straight at a way through (two piers
    /// and a gap), plus one view from 30 m. CAPTURE_DIR = output folder; WALLS_CODE=1 for the code-built walls.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class KingdomTownCapture
    {
        [TearDown]
        public void Teardown()
        {
            NpcKingdom.RemoveAll();
            KingdomRealm.Clear();
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator CaptureTownWalls()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "town_walls");
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1f);
            LogAssert.ignoreFailingMessages = true;

            // The flattest open ground round about (the views stand 150 m off the ring at eye height)
            Vector3 site = Vector3.zero;
            float best = float.MaxValue;
            for (float x = -3000f; x <= 3000f; x += 300f)
                for (float z = -3000f; z <= 3000f; z += 300f)
                {
                    if (Mathf.Abs(x) < 400f && Mathf.Abs(z) < 400f) continue; // not on the scene's own props
                    float lo = float.MaxValue, hi = float.MinValue;
                    for (float dx = -240f; dx <= 240f; dx += 40f)
                        for (float dz = -240f; dz <= 240f; dz += 40f)
                        {
                            if (Lakes.InWater(x + dx, z + dz, 1f)) { lo = -1e6f; hi = 1e6f; }
                            float h = InfiniteWorldManager.GetSampledTerrainHeight(x + dx, z + dz);
                            lo = Mathf.Min(lo, h); hi = Mathf.Max(hi, h);
                        }
                    if (hi - lo < best) { best = hi - lo; site = new Vector3(x, 0f, z); }
                }
            site.y = InfiniteWorldManager.GetSampledTerrainHeight(site.x, site.z);
            Debug.Log($"[TownCapture] site {site} relief {best:0.0} m");
            GameObject player = GameObject.Find("Player");
            CharacterController cc = player != null ? player.GetComponent<CharacterController>() : null;
            if (player != null)
            {
                player.GetComponent<HealthComponent>()?.InitializeHealth(100000000);
                if (cc != null) cc.enabled = false;
                player.transform.position = site + Vector3.up * 1f;
            }
            for (float waited = 0f; waited < 60f && !Physics.Raycast(site + Vector3.up * 50f, Vector3.down, 200f, ~0, QueryTriggerInteraction.Ignore); waited += Time.unscaledDeltaTime) yield return null;
            if (cc != null) cc.enabled = true;

            NpcKingdom k = NpcKingdom.Found(site, "WallView", 30, 100000, HeroClass.Tank);
            k.FirstRaidAt = 1e9f;
            k.SetHallLevel(3);
            k.Town.RaiseAllNow();
            yield return new WaitForSeconds(3f);
            int walls = 0, piers = 0, shown = 0;
            foreach (Transform t in k.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "TownWall" && walls++ == 0)
                {
                    Renderer[] rs = t.GetComponentsInChildren<Renderer>(true);
                    Debug.Log($"[TownCapture] first wall at {t.position} ({Vector3.Distance(t.position, k.Home):0.0} m off home), layer {t.gameObject.layer}, active {t.gameObject.activeInHierarchy}, renderers {rs.Length}: " +
                        string.Join("; ", System.Linq.Enumerable.Select(rs, r => $"{r.name} on={r.enabled} layer={r.gameObject.layer} bounds={r.bounds.center}/{r.bounds.size} mat={(r.sharedMaterial != null ? r.sharedMaterial.name : "null")}")));
                }
                if (t.name == "TownPier") piers++;
            }
            foreach (Renderer r in k.GetComponentsInChildren<Renderer>(true)) if (r.enabled && r.gameObject.activeInHierarchy) shown++;
            Debug.Log($"[TownCapture] home {k.Home} walls {walls} piers {piers} renderers shown {shown} town {(k.Town != null ? k.Town.transform.position.ToString() : "none")} kingdom at {k.transform.position}");

            Light sun = RenderSettings.sun;
            Vector3 toSun = sun != null ? -sun.transform.forward : Vector3.back;
            toSun.y = 0f;
            toSun = toSun.sqrMagnitude > 1e-4f ? toSun.normalized : Vector3.back;
            // Round to 45° off a way (ways at 0/90/180/270°) so the lit and back-lit views see a stretch of wall
            float sunDeg = Mathf.Atan2(toSun.z, toSun.x) * Mathf.Rad2Deg;
            float litDeg = Mathf.Round((sunDeg - 45f) / 90f) * 90f + 45f;
            Vector3 Dir(float deg) => new Vector3(Mathf.Cos(deg * Mathf.Deg2Rad), 0f, Mathf.Sin(deg * Mathf.Deg2Rad));
            Vector3 home = k.Home;
            float R = KingdomTown.WallRingRadius;
            Vector3 Ground(Vector3 p) => new Vector3(p.x, InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z), p.z);
            (Vector3, Vector3) From(float deg, float dist)
            {
                Vector3 wallAt = Ground(home + Dir(deg) * R);
                return (Ground(home + Dir(deg) * (R + dist)) + Vector3.up * 1.7f, wallAt + Vector3.up * 3f);
            }

            var views = new (string, (Vector3, Vector3))[]
            {
                ("lit_30", From(litDeg, 30f)),
                ("lit_100", From(litDeg, 100f)),
                ("lit_150", From(litDeg, 150f)),
                ("backlit_100", From(litDeg + 180f, 100f)),
                ("backlit_150", From(litDeg + 180f, 150f)),
                ("way_100", From(litDeg - 45f, 100f)),
                ("way_150", From(litDeg - 45f, 150f)),
                ("way_backlit_150", From(litDeg + 135f, 150f)),
                ("overview", (home + Dir(litDeg) * (R + 60f) + Vector3.up * 70f, home)),
            };
            Debug.Log($"[TownCapture] capture cullingMask {Camera.main?.cullingMask}, lodBias {QualitySettings.lodBias}, maxLOD {QualitySettings.maximumLODLevel}");
            var capture = new CaptureRenderer(dir, views.Length);
            for (int i = 0; i < views.Length; i++)
            {
                (Vector3 pos, Vector3 target) = views[i].Item2;
                capture.Camera.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(target - pos));
                SkinnedMeshLod.ViewerOverride = capture.Camera;
                yield return null;
                capture.Shoot(i, views[i].Item1, pos, target);
                yield return null;
            }
            SkinnedMeshLod.ViewerOverride = null;
            capture.Finish();
        }
    }
}
