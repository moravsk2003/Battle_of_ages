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
    /// Visual review of the siege ladder (not a regular test): a wall segment with a ladder raised against it, a knight
    /// halfway up and one on the walkway, a second ladder lying where it is being raised. CAPTURE_DIR = output folder,
    /// CAPTURE_LIST = "3,8" (view numbers). LADDERS_CODE = 1 draws the code-built ladder (before / after).
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class LadderCapture
    {
        [UnityTest]
        public IEnumerator CaptureLadder()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "ladder");
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1f);

            Light sun = RenderSettings.sun;
            Vector3 toSun = sun != null ? -sun.transform.forward : Vector3.back;
            toSun.y = 0f;
            Quaternion facing = Quaternion.LookRotation(toSun.sqrMagnitude > 1e-4f ? toSun.normalized : Vector3.back);
            Vector3 fwd = facing * Vector3.forward, right = facing * Vector3.right;
            Vector3 Ground(Vector3 p) => new Vector3(p.x, InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z), p.z);
            Vector3 origin = Ground(new Vector3(20f, 0f, -34f));

            // Three segments in a line (outside = toward the sun and the camera), the ladder on the middle one
            var walls = new List<GameObject>();
            for (int i = -1; i <= 1; i++)
            {
                GameObject w = BuildingNode.CreateCastleWallPrefab("Cap_Wall_" + i);
                w.transform.SetPositionAndRotation(origin + right * (i * WallBuilder.Length), facing); // one walkway
                walls.Add(w);
            }
            WallSegment seg = walls[1].GetComponent<WallSegment>();
            SiegeLadder ladder = SiegeLadder.Raise(seg, origin + right * 0.4f, fwd);
            ladder.RaiseNow();
            // A second one lying at the next segment's foot, as it is when they begin to raise it
            SiegeLadder lying = SiegeLadder.Raise(walls[2].GetComponent<WallSegment>(), origin + right * (WallBuilder.Length + 0.2f), fwd);
            lying.enabled = false;

            var knights = new List<GameObject>();
            GameObject climber = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_Climber");
            climber.transform.SetPositionAndRotation(Vector3.Lerp(ladder.Foot, ladder.Top, 0.42f), Quaternion.LookRotation(-fwd));
            knights.Add(climber);
            GameObject guard = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_Guard");
            guard.transform.SetPositionAndRotation(WallWalk.PostPoint(new WallWalk.Post(walls[0].GetComponent<WallSegment>(), 0)), Quaternion.LookRotation(fwd));
            knights.Add(guard);
            GameObject scale = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_Scale");
            scale.transform.SetPositionAndRotation(Ground(ladder.Foot - right * 1.4f + fwd * 0.4f), Quaternion.LookRotation(-fwd));
            knights.Add(scale);

            GrassFieldRenderer grassField = UnityEngine.Object.FindFirstObjectByType<GrassFieldRenderer>();
            if (grassField != null) grassField.enabled = false;
            ModelCapture.ClearStage(new[] { origin }, 14f);
            yield return null;
            ModelCapture.Pose(knights, "Locomotion", 0f);
            yield return null;

            Vector3 foot = ladder.Foot, top = ladder.Top, mid = Vector3.Lerp(foot, top, 0.5f);
            Vector3 tip = foot + ladder.transform.GetChild(0).up * WallBuilder.LadderLength; // the top of the rails
            Vector3 lyingMid = lying.Foot - fwd * 2.2f + Vector3.up * 0.2f;
            var views = new List<(string, Func<(Vector3, Vector3)>)>
            {
                ("outside_three_quarter_left", () => (mid + fwd * 4.2f - right * 3.2f + Vector3.up * 0.6f, mid)),
                ("outside_front", () => (mid + fwd * 5.2f + Vector3.up * 0.3f, mid)),
                ("outside_three_quarter_right", () => (mid + fwd * 4.0f + right * 3.4f + Vector3.up * 0.9f, mid)),
                ("side_profile", () => (mid + right * 5.5f + fwd * 0.4f, mid + fwd * 0.1f)),
                ("top_hooks_outside", () => (tip + fwd * 1.5f - right * 0.9f + Vector3.up * 0.7f, tip - Vector3.up * 0.2f)),
                ("top_hooks_walkway", () => (tip - fwd * 2.0f + right * 0.9f + Vector3.up * 0.7f, tip - Vector3.up * 0.2f)),
                ("rungs_close", () => (foot + Vector3.up * 1.3f + fwd * 1.5f + right * 0.8f, foot + Vector3.up * 0.9f - fwd * 0.3f)),
                ("foot_close", () => (foot + fwd * 1.1f + right * 0.9f + Vector3.up * 0.6f, foot + Vector3.up * 0.2f - fwd * 0.1f)),
                ("climber", () => (mid + fwd * 3.6f - right * 2.0f + Vector3.up * 0.2f, climber.transform.position + Vector3.up * 1.0f)),
                ("lying", () => (lyingMid + fwd * 2.6f + right * 1.8f + Vector3.up * 1.6f, lyingMid)),
                ("low_from_foot", () => (foot + fwd * 1.1f - right * 0.4f + Vector3.up * 0.25f, tip)),
                ("far", () => (mid + fwd * 30f - right * 12f + Vector3.up * 9f, mid)),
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
