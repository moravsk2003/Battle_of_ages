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
    /// Visual review of the zones' buildings (ZoneBuildingBuilder), not a regular test: the field, sawmill, market and
    /// headquarters built on the plateau with a knight for scale, 14 views round the one named by CAPTURE_FOCUS
    /// (field / sawmill / market / hq; field by default). CAPTURE_LIST = "3,8" (view numbers), CAPTURE_DIR = output folder.
    /// A second field is raised the way a kingdom's town does it (draped near, the shared far mesh past ~55 m) for the
    /// "far" views.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class ZoneBuildingCapture
    {
        [UnityTest, Timeout(240000)]
        public IEnumerator CaptureZoneBuildings()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "zones");
            string focus = Environment.GetEnvironmentVariable("CAPTURE_FOCUS");
            if (string.IsNullOrEmpty(focus)) focus = "field";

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
            Vector3 Slot(float along, float back = 0f) => Ground(origin + right * along - fwd * back);

            var stage = new List<Vector3>();
            GameObject Place(GameObject go, Vector3 pos)
            {
                go.transform.SetPositionAndRotation(pos, facing);
                stage.Add(pos);
                return go;
            }
            GameObject field = Place(ZoneBuildingBuilder.CreateField("Cap_Field"), Slot(-44f));
            GameObject sawmill = Place(ZoneBuildingBuilder.CreateSawmill("Cap_Sawmill"), Slot(-18f));
            GameObject market = Place(ZoneBuildingBuilder.CreateMarket("Cap_Market"), Slot(4f));
            GameObject hq = Place(ZoneBuildingBuilder.CreateHeadquarters("Cap_Hq"), Slot(26f));
            // A kingdom town's field (KingdomTown.Raise): draped near, the far mesh tilted to the slope
            GameObject townField = new GameObject("Cap_TownField");
            Place(townField, Slot(-44f, 30f));
            Mesh draped = ZoneBuildingBuilder.Draped(ZoneBuildingBuilder.FieldModel, townField.transform);
            ZoneBuildingBuilder.AttachField(townField, draped);

            var focusObjects = new Dictionary<string, GameObject> { { "field", field }, { "sawmill", sawmill }, { "market", market }, { "hq", hq } };
            if (!focusObjects.TryGetValue(focus, out GameObject fo)) fo = field;

            var knights = new List<GameObject>();
            foreach (GameObject g in new[] { field, sawmill, market, hq })
            {
                GameObject k = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_Scale");
                Bounds gb = Bounds(g);
                k.transform.SetPositionAndRotation(Ground(g.transform.position + right * (gb.extents.x + 1.2f) + fwd * 1.5f), facing);
                knights.Add(k);
            }

            GrassFieldRenderer grassField = UnityEngine.Object.FindFirstObjectByType<GrassFieldRenderer>();
            bool withGrass = Environment.GetEnvironmentVariable("CAPTURE_GRASS") == "1";
            if (grassField != null && !withGrass) grassField.enabled = false;
            ModelCapture.ClearStage(stage.ToArray(), 9f);
            yield return null;
            yield return null; // (FieldNode.Start has draped the field by now)
            ModelCapture.Pose(knights, "Locomotion", 0f);
            yield return null;

            Bounds fb = Bounds(fo);
            float fs = Mathf.Max(fb.size.x, fb.size.y, fb.size.z);
            Vector3 ff = fo.transform.forward, fr = fo.transform.right, fg = Ground(fo.transform.position);
            float lookUp = Mathf.Max(fb.size.y, 1.2f);
            (Vector3, Vector3) Orbit(float yaw, float dist, float height, float lookY = 0.5f)
            {
                Vector3 d = Quaternion.AngleAxis(yaw, Vector3.up) * ff;
                return (fg + d * fs * dist + Vector3.up * fs * height, fg + Vector3.up * lookUp * lookY);
            }
            (Vector3, Vector3) Close(Vector3 localTarget, Vector3 localCam) => (fo.transform.TransformPoint(localCam), fo.transform.TransformPoint(localTarget));
            Vector3 tf = townField.transform.position;
            var views = new List<(string, Func<(Vector3, Vector3)>)>
            {
                ("front_three_quarter_left", () => Orbit(-35f, 1.1f, 0.55f)),
                ("front", () => Orbit(0f, 1.2f, 0.4f)),
                ("front_three_quarter_right", () => Orbit(40f, 1.1f, 0.55f)),
                ("right_side", () => Orbit(90f, 1.2f, 0.35f)),
                ("rear_three_quarter", () => Orbit(145f, 1.1f, 0.55f)),
                ("rear", () => Orbit(180f, 1.2f, 0.4f)),
                ("rts_camera", () => Orbit(-20f, 1.4f, 1.3f, 0.2f)),
                ("low_angle", () => Orbit(-20f, 0.75f, 0.06f, 0.6f)),
                ("top_down", () => Orbit(-30f, 0.5f, 1.6f, 0.2f)),
                ("detail_front", () => Close(new Vector3(0f, lookUp * 0.4f, -fb.extents.z * 0.7f), new Vector3(-fs * 0.12f, lookUp * 0.9f + 0.6f, -fb.extents.z - fs * 0.18f))),
                ("detail_corner", () => Close(new Vector3(-fb.extents.x * 0.7f, lookUp * 0.35f, -fb.extents.z * 0.7f), new Vector3(-fb.extents.x - fs * 0.15f, lookUp * 0.8f + 0.4f, -fb.extents.z - fs * 0.12f))),
                ("with_knight", () => (fg + ff * fs * 1.0f + fr * fs * 0.7f + Vector3.up * 1.8f, fg + fr * (fb.extents.x + 1.2f) + ff * 1.5f + Vector3.up * 1.0f)),
                ("far", () => Orbit(-25f, 6f, 1.6f)),
                ("town_field_far", () => (tf + fwd * 70f + right * 25f + Vector3.up * 40f, tf)),
            };
            if (focus != "field") views.RemoveAt(views.Count - 1);
            ModelCapture.ClearStage(new[] { fg }, fs * 1.6f);

            var picked = new List<int>();
            string list = Environment.GetEnvironmentVariable("CAPTURE_LIST");
            if (!string.IsNullOrEmpty(list))
                foreach (string part in list.Split(',')) if (int.TryParse(part, out int v) && v >= 1 && v <= views.Count) picked.Add(v - 1);
            if (picked.Count == 0) for (int i = 0; i < views.Count; i++) picked.Add(i);
            var capture = new CaptureRenderer(dir, picked.Count, 50f, drawGrass: withGrass);
            // A first throwaway frame: shaders compiling draw it pink and black
            (Vector3 p0, Vector3 t0) = views[picked[0]].Item2();
            capture.Camera.transform.SetPositionAndRotation(p0, Quaternion.LookRotation(t0 - p0));
            capture.Camera.targetTexture = new RenderTexture(64, 64, 24);
            capture.Camera.Render();
            yield return null;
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

        private static Bounds Bounds(GameObject g)
        {
            var b = new Bounds(g.transform.position, Vector3.one * 0.5f);
            foreach (Renderer r in g.GetComponentsInChildren<Renderer>()) if (r.enabled) b.Encapsulate(r.bounds);
            return b;
        }
    }
}
