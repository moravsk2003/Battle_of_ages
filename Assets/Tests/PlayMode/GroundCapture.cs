using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.Combat;
using BattleOfAges.World;
using Debug = UnityEngine.Debug;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Review tool for the ground (Custom/StylizedTerrain, docs/MODELS.md "Земля"): not a regular test.
    /// CaptureGround: shots of the trampled clearing round the base campfire, a bare patch / path out in the steppe
    /// and the far steppe, to CAPTURE_DIR (NN_name.png + sheet.png). GroundCost: the same views rendered at 1920x1080
    /// many times with the old ground and the new (_GroundTextured and _FarMeadow on every terrain material), alternating in the same
    /// process (the laptop's run-to-run noise cancels out), to CAPTURE_DIR/ground_cost.md.
    /// </summary>
    [Explicit("Visual capture / cost tool, run on demand")]
    public class GroundCapture
    {
        private const int Width = 1280, Height = 720, ThumbWidth = 640, ThumbHeight = 360;
        private static readonly Vector3 Campfire = new Vector3(0.5f, 0f, 3.2f);

        private sealed class View
        {
            public string Name;
            public Vector2 PlayerXZ;
            public Func<(Vector3 pos, Vector3 target)> Pose;
        }

        private static float H(float x, float z) => InfiniteWorldManager.GetSampledTerrainHeight(x, z);
        private static Vector3 Ground(float x, float z, float up = 0f) => new Vector3(x, H(x, z) + up, z);

        [UnityTest]
        public IEnumerator CaptureGround()
        {
            string dir = OutDir();
            foreach (string old in Directory.GetFiles(dir, "*.png")) File.Delete(old);
            yield return LoadScene();
            List<View> views = Views();
            string names = Environment.GetEnvironmentVariable("CAPTURE_NAMES");
            if (!string.IsNullOrEmpty(names)) views = views.FindAll(v => Array.IndexOf(names.Split(','), v.Name) >= 0);

            Camera cam = MakeCamera();
            GrassFieldRenderer grass = UnityEngine.Object.FindFirstObjectByType<GrassFieldRenderer>();
            GameObject player = GameObject.Find("Player");
            int cols = views.Count <= 2 ? views.Count : 3, rows = Mathf.CeilToInt(views.Count / (float)cols);
            var sheet = new Texture2D(cols * ThumbWidth, rows * ThumbHeight, TextureFormat.RGB24, false);
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            var thumb = new RenderTexture(ThumbWidth, ThumbHeight, 0, RenderTextureFormat.ARGB32);
            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            for (int i = 0; i < views.Count; i++)
            {
                View v = views[i];
                Teleport(player, v.PlayerXZ);
                yield return new WaitForSeconds(1.5f);
                (Vector3 pos, Vector3 target) = v.Pose();
                cam.transform.position = pos;
                cam.transform.LookAt(target);
                cam.targetTexture = rt;
                for (int k = 0; k < 2; k++) // the first render can be pink while shaders compile
                {
                    yield return null;
                    if (grass != null) grass.SubmitFor(cam);
                    cam.Render();
                }
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(Path.Combine(dir, $"{i + 1:00}_{v.Name}.png"), tex.EncodeToPNG());
                Graphics.Blit(rt, thumb);
                RenderTexture.active = thumb;
                sheet.ReadPixels(new Rect(0, 0, ThumbWidth, ThumbHeight), (i % cols) * ThumbWidth, (rows - 1 - i / cols) * ThumbHeight);
                RenderTexture.active = null;
                Debug.Log($"[GroundCapture] {v.Name} pos={pos} target={target}");
            }
            sheet.Apply();
            File.WriteAllBytes(Path.Combine(dir, "sheet.png"), sheet.EncodeToPNG());
            cam.targetTexture = null;
            UnityEngine.Object.Destroy(cam.gameObject);
            rt.Release();
            thumb.Release();
        }

        [UnityTest]
        public IEnumerator GroundCost()
        {
            string dir = OutDir();
            yield return LoadScene();
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
            int frames = int.TryParse(Environment.GetEnvironmentVariable("COST_FRAMES"), out int f) ? f : 120;
            int rounds = int.TryParse(Environment.GetEnvironmentVariable("COST_ROUNDS"), out int r) ? r : 6;

            Camera cam = MakeCamera();
            GrassFieldRenderer grass = UnityEngine.Object.FindFirstObjectByType<GrassFieldRenderer>();
            GameObject player = GameObject.Find("Player");
            var rt = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            var report = new StringBuilder();
            report.AppendLine($"# Ground cost — {SystemInfo.graphicsDeviceName}, 1920x1080, {frames} renders x {rounds} rounds per mode, alternating");
            report.AppendLine();
            report.AppendLine("| View | old ground ms (median of rounds) | new ground ms | difference ms | all rounds (proc / baked) |");
            report.AppendLine("|---|---|---|---|---|");
            foreach (View v in Views())
            {
                if (v.Name.EndsWith("_top")) continue;
                Teleport(player, v.PlayerXZ);
                yield return new WaitForSeconds(1.5f);
                (Vector3 pos, Vector3 target) = v.Pose();
                cam.transform.position = pos;
                cam.transform.LookAt(target);
                var a = new List<double>();
                var b = new List<double>();
                for (int round = 0; round < rounds * 2 + 1; round++)
                {
                    bool baked = (round & 1) == 1;
                    SetTextured(baked);
                    yield return null;
                    if (grass != null) grass.SubmitFor(cam);
                    for (int k = 0; k < 10; k++) cam.Render(); // warm up
                    AsyncGPUReadback.Request(rt).WaitForCompletion();
                    var sw = Stopwatch.StartNew();
                    for (int k = 0; k < frames; k++) cam.Render();
                    AsyncGPUReadback.Request(rt).WaitForCompletion();
                    double ms = sw.Elapsed.TotalMilliseconds / frames;
                    if (round > 0) (baked ? b : a).Add(ms); // round 0: warm-up of the whole view
                }
                double ma = Median(a), mb = Median(b);
                report.AppendLine($"| {v.Name} | {ma:0.00} | {mb:0.00} | {mb - ma:+0.00;-0.00} | {string.Join(" ", a.ConvertAll(x => x.ToString("0.00")))} / {string.Join(" ", b.ConvertAll(x => x.ToString("0.00")))} |");
            }
            SetTextured(GroundTexturesOn());
            File.WriteAllText(Path.Combine(dir, "ground_cost.md"), report.ToString());
            Debug.Log("[GroundCost]\n" + report);
            cam.targetTexture = null;
            UnityEngine.Object.Destroy(cam.gameObject);
            rt.Release();
        }

        private static bool GroundTexturesOn() => Environment.GetEnvironmentVariable("GROUND_CODE") != "1";

        private static void SetTextured(bool on)
        {
            foreach (Renderer rr in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                foreach (Material m in rr.sharedMaterials)
                    if (m != null && m.shader != null && m.shader.name == "Custom/StylizedTerrain") { m.SetFloat("_GroundTextured", on ? 1f : 0f); m.SetFloat("_FarMeadow", on ? 1f : 0f); }
        }

        private static double Median(List<double> xs)
        {
            xs = new List<double>(xs);
            xs.Sort();
            return xs.Count == 0 ? 0 : xs[xs.Count / 2];
        }

        private static string OutDir()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Directory.GetCurrentDirectory(), ".agent_vision", "ground");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static IEnumerator LoadScene()
        {
            LogAssert.ignoreFailingMessages = true;
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1f);
            GameObject player = GameObject.Find("Player");
            Assert.IsNotNull(player);
            player.GetComponent<HealthComponent>()?.InitializeHealth(1000000);
        }

        private static Camera MakeCamera()
        {
            Camera main = Camera.main;
            var camObj = new GameObject("GroundCaptureCamera");
            Camera cam = camObj.AddComponent<Camera>();
            if (main != null) cam.CopyFrom(main);
            cam.fieldOfView = 60f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, 2000f);
            cam.enabled = false;
            int vm = LayerMask.NameToLayer("Viewmodel");
            if (vm >= 0) cam.cullingMask &= ~(1 << vm); // no first-person arms in the shots
            var data = camObj.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            data.renderShadows = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            data.antialiasingQuality = AntialiasingQuality.High;
            return cam;
        }

        private static List<View> Views()
        {
            Vector2 patch = FindBarePatch();
            Vector2 steppe = FindOpenSteppe();
            Debug.Log($"[GroundCapture] bare patch at {patch}, open steppe at {steppe}");
            Vector2 away = steppe + steppe.normalized * 300f;
            Vector2 c = new Vector2(Campfire.x, Campfire.z);
            return new List<View>
            {
                // the author's view: standing ~3 m from the fire, looking down at the trampled ground
                new View { Name = "camp_close", PlayerXZ = new Vector2(0f, -6f), Pose = () => (Ground(c.x - 0.6f, c.y - 3.6f, 1.75f), Ground(c.x - 0.1f, c.y - 0.6f)) },
                new View { Name = "camp_mid", PlayerXZ = new Vector2(0f, -6f), Pose = () => (Ground(c.x - 7f, c.y - 6f, 2.2f), Ground(c.x, c.y)) },
                new View { Name = "camp_top", PlayerXZ = new Vector2(0f, -6f), Pose = () => (Ground(c.x + 1f, c.y - 9f, 9f), Ground(c.x + 1f, c.y + 0.5f)) },
                new View { Name = "path_close", PlayerXZ = patch + new Vector2(0f, -8f), Pose = () => (Ground(patch.x - 1f, patch.y - 3.5f, 1.7f), Ground(patch.x, patch.y)) },
                new View { Name = "path_mid", PlayerXZ = patch + new Vector2(0f, -8f), Pose = () => (Ground(patch.x - 9f, patch.y - 10f, 2.4f), Ground(patch.x, patch.y)) },
                // the author's second shot: out on the steppe, looking back over the land at the base
                new View { Name = "steppe_far", PlayerXZ = steppe, Pose = () => { Vector2 e = ClearSpot(steppe, Vector2.zero); return (Ground(e.x, e.y, 1.75f), Ground(0f, 0f, 2f)); } },
                new View { Name = "steppe_level", PlayerXZ = steppe, Pose = () => { Vector2 e = ClearSpot(steppe, away); return (Ground(e.x, e.y, 1.75f), Ground(e.x + (away.x - steppe.x), e.y + (away.y - steppe.y), 4f)); } },
            };
        }

        /// <summary>A spot near p (within 40 m) with nothing standing in the first 25 m towards target: no tree in the face.</summary>
        private static Vector2 ClearSpot(Vector2 p, Vector2 target)
        {
            for (float r = 0f; r <= 64f; r += 8f)
            for (int a = 0; a < (r == 0f ? 1 : 12); a++)
            {
                Vector2 q = p + new Vector2(Mathf.Cos(a * Mathf.PI / 6f), Mathf.Sin(a * Mathf.PI / 6f)) * r;
                Vector3 eye = Ground(q.x, q.y, 1.75f);
                Vector2 d2 = (target - q).normalized;
                bool clear = true;
                for (float s = 0f; s <= 25f && clear; s += 5f)
                    foreach (Collider c in Physics.OverlapSphere(eye + new Vector3(d2.x, 0f, d2.y) * s, 7f))
                    {
                        string n = c.gameObject.name;
                        if (n.Contains("Chunk") || n.Contains("Terrain") || n == "Player" || c.isTrigger) continue;
                        clear = false;
                        break;
                    }
                if (clear) return q;
            }
            return p;
        }

        /// <summary>A point 140-220 m out with open steppe all the way back to the base and on beyond (the author's view).</summary>
        private static Vector2 FindOpenSteppe()
        {
            InfiniteWorldManager world = InfiniteWorldManager.Instance;
            Vector2 best = new Vector2(0f, -170f);
            float bestScore = float.MinValue;
            for (int a = 0; a < 36; a++)
            for (float r = 140f; r <= 220f; r += 20f)
            {
                Vector2 dir = new Vector2(Mathf.Cos(a * Mathf.PI / 18f), Mathf.Sin(a * Mathf.PI / 18f));
                float score = 0f;
                for (float s = 0f; s <= r + 300f; s += 20f)
                {
                    Vector2 q = dir * s;
                    if (world != null && world.GetBiomeAtWorldPos(new Vector3(q.x, 0f, q.y)) != BiomeType.Steppe) score -= 1f;
                }
                Vector2 p = dir * r;
                score -= Mathf.Abs(H(p.x + 6f, p.y) - H(p.x - 6f, p.y)) * 0.3f + Mathf.Abs(H(p.x, p.y + 6f) - H(p.x, p.y - 6f)) * 0.3f;
                if (score > bestScore) { bestScore = score; best = p; }
            }
            return best;
        }

        /// <summary>The flattest strongly bare dirt patch (the shader's dirtPatch mask) 20-90 m from the base.</summary>
        private static Vector2 FindBarePatch()
        {
            Vector2 best = new Vector2(40f, 0f);
            float bestScore = float.MinValue;
            for (float x = -90f; x <= 90f; x += 2f)
            for (float z = -90f; z <= 90f; z += 2f)
            {
                float d = Mathf.Sqrt(x * x + z * z);
                if (d < 20f) continue;
                float m2 = Fbm3(x * 0.05f + 31.7f, z * 0.05f + 7.3f);
                float m3 = Noise(x * 0.33f + 5.1f, z * 0.33f + 9.9f);
                float v = m2 * 0.65f + m3 * 0.35f;
                float slope = Mathf.Abs(H(x + 3f, z) - H(x - 3f, z)) + Mathf.Abs(H(x, z + 3f) - H(x, z - 3f));
                float score = v - slope * 0.1f - d * 0.0008f;
                if (Building.FieldNode.IsFieldAt(x, z)) continue;
                if (score > bestScore) { bestScore = score; best = new Vector2(x, z); }
            }
            return best;
        }

        // ---- copies of the terrain shader's noise (as GrassFieldRenderer has)
        private static float Frac(float v) => v - Mathf.Floor(v);
        private static float Hash(float px, float py)
        {
            px = Frac(px * 234.34f); py = Frac(py * 435.345f);
            float d = px * (px + 34.23f) + py * (py + 34.23f);
            px += d; py += d;
            return Frac(px * py);
        }
        private static float Noise(float x, float y)
        {
            float ix = Mathf.Floor(x), iy = Mathf.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float a = Hash(ix, iy), b = Hash(ix + 1f, iy), c = Hash(ix, iy + 1f), d = Hash(ix + 1f, iy + 1f);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }
        private static float Fbm3(float x, float y) =>
            Noise(x, y) * 0.55f + Noise(x * 2.07f + 13.1f, y * 2.07f + 13.1f) * 0.30f + Noise(x * 4.13f + 71.7f, y * 4.13f + 71.7f) * 0.15f;

        private static void Teleport(GameObject player, Vector2 xz)
        {
            CharacterController cc = player.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
            player.transform.position = Ground(xz.x, xz.y, 1f);
            if (cc != null) cc.enabled = true;
            Physics.SyncTransforms();
        }
    }
}
