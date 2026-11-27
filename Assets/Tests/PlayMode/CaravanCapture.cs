using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.Building;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Visual review tool for the caravan cart (not a regular test): one cart from views around it, a knight beside it for
    /// scale, the three loads (wood / food / ore) in a row and the cart from afar (distant mesh). CAPTURE_DIR = output
    /// folder, CAPTURE_LIST = "1,4" (view numbers). CARAVAN_CODE=1 gives the code-built cart.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class CaravanCapture
    {
        [UnityTest]
        public IEnumerator CaptureCaravan()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "caravan");
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1f);

            Light sun = RenderSettings.sun;
            if (sun == null)
                foreach (Light l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional) { sun = l; break; }
            Vector3 toSun = sun != null ? -sun.transform.forward : Vector3.back;
            toSun.y = 0f;
            Quaternion facing = Quaternion.LookRotation(toSun.sqrMagnitude > 1e-4f ? toSun.normalized : Vector3.back);
            Vector3 fwd = facing * Vector3.forward, right = facing * Vector3.right;
            Vector3 Ground(Vector3 p) => new Vector3(p.x, InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z), p.z);
            Vector3 origin = new Vector3(20f, 0f, -34f);

            GameObject Cart(Vector3 at, CaravanGood good, float yaw)
            {
                Caravan c = Caravan.Create(at, null, null, good, 10);
                c.enabled = false; // no hall to go to: it would deliver itself away
                c.transform.rotation = facing * Quaternion.Euler(0f, yaw, 0f);
                return c.gameObject;
            }
            // The cart looks a little to the left, so the side and the front both show
            GameObject cart = Cart(Ground(origin), CaravanGood.Food, -55f);
            var row = new List<GameObject>();
            for (int i = 0; i < 3; i++) row.Add(Cart(Ground(origin - fwd * 16f + right * ((i - 1) * 4f)), (CaravanGood)i, -90f));
            GameObject knight = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_Scale");
            knight.transform.SetPositionAndRotation(Ground(origin - cart.transform.right * 1.7f + cart.transform.forward * 0.6f), facing);

            var stage = new List<Vector3> { origin };
            foreach (GameObject g in row) stage.Add(g.transform.position);
            ModelCapture.ClearStage(stage.ToArray(), 7f);
            GrassFieldRenderer grassField = UnityEngine.Object.FindFirstObjectByType<GrassFieldRenderer>();
            if (grassField != null) grassField.enabled = false;
            yield return null;
            ModelCapture.Pose(new List<GameObject> { knight }, "Locomotion", 0f);
            yield return null;

            Vector3 c0 = cart.transform.position;
            Transform t = cart.transform;
            (Vector3, Vector3) Orbit(float yaw, float dist, float height, float lookY = 0.9f)
            {
                Vector3 d = Quaternion.AngleAxis(yaw, Vector3.up) * t.forward;
                Vector3 centre = c0 + t.forward * 0.1f;
                return (centre + d * dist + Vector3.up * height, centre + Vector3.up * lookY);
            }
            var views = new List<(string, Func<(Vector3, Vector3)>)>
            {
                ("front_three_quarter", () => Orbit(-40f, 6.0f, 2.4f)),
                ("side", () => Orbit(-90f, 6.2f, 1.6f)),
                ("rear_three_quarter", () => Orbit(-145f, 6.0f, 2.6f)),
                ("top", () => Orbit(-60f, 3.4f, 5.6f, 0.4f)),
                ("wheel_close", () => (t.TransformPoint(new Vector3(-2.3f, 1.1f, -0.2f)), t.TransformPoint(new Vector3(-0.75f, 0.55f, -0.8f)))),
                ("load_close", () => (t.TransformPoint(new Vector3(-1.9f, 2.7f, 0.9f)), t.TransformPoint(new Vector3(0f, 1.3f, -0.8f)))),
                ("loads_wood_food_ore", () => (Ground(origin - fwd * 16f) + fwd * 7.5f + Vector3.up * 3.4f, Ground(origin - fwd * 16f) + Vector3.up * 0.9f)),
                ("far", () => Orbit(-35f, 34f, 9f, 0.6f)),
            };
            var picked = new List<int>();
            string list = Environment.GetEnvironmentVariable("CAPTURE_LIST");
            if (!string.IsNullOrEmpty(list))
                foreach (string part in list.Split(',')) if (int.TryParse(part, out int v) && v >= 1 && v <= views.Count) picked.Add(v - 1);
            if (picked.Count == 0) for (int i = 0; i < views.Count; i++) picked.Add(i);

            var capture = new CaptureRenderer(dir, picked.Count, 50f, drawGrass: false);
            for (int j = 0; j < picked.Count; j++)
            {
                (Vector3 pos, Vector3 target) = views[picked[j]].Item2();
                capture.Camera.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(target - pos));
                SkinnedMeshLod.ViewerOverride = capture.Camera;
                SkinnedMeshLod.RefreshAll(capture.Camera);
                yield return null;
                capture.Shoot(j, views[picked[j]].Item1, pos, target);
                yield return null;
            }
            SkinnedMeshLod.ViewerOverride = null;
            capture.Finish();
        }
    }
}
