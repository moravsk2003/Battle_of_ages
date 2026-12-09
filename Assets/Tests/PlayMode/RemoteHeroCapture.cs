using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.Net;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Visual review tool (not a regular test): another player's hero as RemoteUnits builds it from its pose packets, beside a
    /// hero built the usual way, in several kinds of gear. Writes bone heights (report.txt) and shots. CAPTURE_DIR = output folder.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class RemoteHeroCapture
    {
        [UnityTest]
        public IEnumerator CaptureRemoteHero()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "remotehero");

            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1f);

            Vector3 Ground(float x, float z) => new Vector3(x, InfiniteWorldManager.GetSampledTerrainHeight(x, z), z);
            Vector3 centre = Ground(18f, -24f);
            ModelCapture.ClearStage(new[] { centre }, 12f);

            // (gear byte: weapon in the low 3 bits 1 sword 2 bow 3 staff 4 axe 5 pickaxe; 8 shield 16 helmet 32 chest)
            var kinds = new (string, byte, byte)[]
            {
                ("none", 0, 0), ("sword_shield", 1 | 8 | 16, 0), ("pickaxe", 5, 0), ("bow", 2, 0), ("staff", 3, 0), ("backpack", 1 | 32, UnitSnapshotWriter.PackBit), ("frozen", 1 | 8, 0), ("frozen_low", 1 | 8, 0), ("sunk", 1 | 8 | 16, 0),
            };
            // (frozen: its Animator stops after a while, as a culled one does; frozen_low: and its root 4 cm under the ground)

            var remote = new GameObject("RemoteUnitsCapture").AddComponent<RemoteUnits>();
            remote.WithModels = true;
            var buf = new byte[HeroPose.Bytes];
            var spots = new List<Vector3>();
            for (int i = 0; i < kinds.Length; i++) spots.Add(Ground(centre.x + (i - kinds.Length * 0.5f) * 2f, centre.z) + (kinds[i].Item1 == "frozen_low" ? Vector3.down * 0.04f : kinds[i].Item1 == "sunk" ? Vector3.down * 0.45f : Vector3.zero));
            uint seq = 0;
            void SendAll()
            {
                seq++;
                for (int i = 0; i < kinds.Length; i++)
                {
                    var pose = new HeroPose { Owner = (byte)(i + 1), Seq = seq, Time = Time.unscaledTime, Position = spots[i], Yaw = 180f, Health = 200, Flags = kinds[i].Item3, Gear = kinds[i].Item2 };
                    pose.Write(buf);
                    remote.Apply(buf, HeroPose.Bytes);
                }
            }

            // The usual hero beside them
            Vector3 localSpot = Ground(centre.x, centre.z + 3f);
            GameObject local = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.HeroPlayer, "LocalHero");
            local.transform.SetPositionAndRotation(localSpot, Quaternion.Euler(0f, 180f, 0f));

            var capture = new CaptureRenderer(dir, 4, 50f, drawGrass: false);
            Vector3 eye = centre + new Vector3(0f, 1.6f, -7f);
            capture.Camera.transform.position = eye;
            capture.Camera.transform.LookAt(centre + Vector3.up);
            GpuSkinnedCharacter.ViewerOverride = capture.Camera;
            SkinnedMeshLod.ViewerOverride = capture.Camera;
            FootIK.LodViewerOverride = capture.Camera.transform;

            for (float t = 0f; t < 2.5f; t += Time.unscaledDeltaTime)
            {
                SendAll();
                yield return null;
            }
            foreach (RemoteBody r in UnityEngine.Object.FindObjectsByType<RemoteBody>(FindObjectsSortMode.None))
                if (kinds[r.Owner - 1].Item1.StartsWith("frozen")) r.GetComponentInChildren<Animator>().enabled = false;
            for (float t = 0f; t < 1.5f; t += Time.unscaledDeltaTime)
            {
                SendAll();
                yield return null;
            }

            var report = new StringBuilder();
            void Measure(string label, Transform root, Vector3 at)
            {
                float g = at.y;
                Transform F(string n) { foreach (Transform x in root.GetComponentsInChildren<Transform>(true)) if (x.name == n) return x; return null; }
                string H(string n) { Transform b = F(n); return b == null ? "-" : (b.position.y - g).ToString("0.00"); }
                GpuSkinnedCharacter gpu = root.GetComponentInChildren<GpuSkinnedCharacter>();
                Animator an = root.GetComponentInChildren<Animator>();
                SkinnedMeshRenderer smr = root.GetComponentInChildren<SkinnedMeshRenderer>();
                string meshH = "-";
                if (smr != null && smr.sharedMesh != null)
                {
                    var baked = new Mesh();
                    smr.BakeMesh(baked, true);
                    float lo = float.MaxValue, hi = float.MinValue;
                    foreach (Vector3 v in baked.vertices) { float y = smr.transform.TransformPoint(v).y - g; lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y); }
                    meshH = lo.ToString("0.00") + ".." + hi.ToString("0.00");
                    UnityEngine.Object.Destroy(baked);
                }
                report.AppendLine($"{label}: root {root.position.y - g:0.00} hips {H("Hips")} head {H("Head")} handR {H("Hand.R")} handL {H("Hand.L")} footL {H("Foot.L")} footR {H("Foot.R")} " +
                                  $"mesh {meshH} animator {(an != null && an.enabled)} gpu {(gpu != null && gpu.IsFar)} renderers {root.GetComponentsInChildren<Renderer>(true).Length} mesh '{(smr != null && smr.sharedMesh != null ? smr.sharedMesh.name : "-")}'");
            }

            Measure("local", local.transform, localSpot);
            for (int i = 0; i < kinds.Length; i++)
            {
                GameObject body = GameObject.Find("Remote_" + UnitSnapshotWriter.HeroId);
                RemoteBody rb = null;
                foreach (RemoteBody r in UnityEngine.Object.FindObjectsByType<RemoteBody>(FindObjectsSortMode.None)) if (r.Owner == i + 1) rb = r;
                if (rb == null) { report.AppendLine(kinds[i].Item1 + ": no body"); continue; }
                Measure("remote " + kinds[i].Item1, rb.transform, Ground(spots[i].x, spots[i].z));
            }

            capture.Shoot(0, "front", eye, centre + Vector3.up);
            yield return null;
            Vector3 close = spots[1] + new Vector3(0f, 1.3f, -3f);
            int sunk = kinds.Length - 1;
            close = spots[sunk] + new Vector3(0f, 1.3f, -3f);
            capture.Shoot(1, "close_sunk", close, spots[sunk] + Vector3.up);
            yield return null;
            Vector3 back = centre + new Vector3(0f, 2f, 6f);
            capture.Shoot(2, "back", back, centre + Vector3.up);
            yield return null;
            Vector3 far = centre + new Vector3(0f, 3f, -16f);
            capture.Camera.transform.position = far;
            for (int k = 0; k < 10; k++) { SendAll(); yield return null; }
            capture.Shoot(3, "far", far, centre + Vector3.up);
            capture.Finish();

            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "report.txt"), report.ToString());
            Debug.Log("[RemoteHeroCapture]\n" + report);
            GpuSkinnedCharacter.ViewerOverride = null;
            SkinnedMeshLod.ViewerOverride = null;
            FootIK.LodViewerOverride = null;
            Assert.Pass();
        }
    }
}
