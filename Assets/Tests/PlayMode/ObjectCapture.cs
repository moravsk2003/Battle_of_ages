using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.Building;
using BattleOfAges.Crafting;
using BattleOfAges.Resources;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Visual review tool for the world objects (not a regular test): buildings, workbench, chest, mine, castle wall,
    /// trees, a boulder, ore pebbles and a raider camp built side by side on the plateau, plus the scene's training
    /// dummy, each with a knight for scale. CAPTURE_VIEWS = 1..14, CAPTURE_FROM, CAPTURE_LIST = "3,8" (view numbers),
    /// CAPTURE_DIR = output folder.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class ObjectCapture
    {
        [UnityTest]
        public IEnumerator CaptureObjects()
        {
            int count = Mathf.Clamp(int.TryParse(Environment.GetEnvironmentVariable("CAPTURE_VIEWS"), out int n) ? n : 4, 1, 14);
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "objects");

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
            GameObject Place(GameObject go, Vector3 pos, float yaw = 0f)
            {
                go.transform.SetPositionAndRotation(pos, facing * Quaternion.Euler(0f, yaw, 0f));
                stage.Add(pos);
                return go;
            }

            GameObject house = Place(BuildingNode.CreateWorkerHousePrefab("Cap_House"), Slot(-24f));
            GameObject chest = Place(StorageChestNode.CreateStorageChestPrefab("Cap_Chest"), Slot(-15f));
            GameObject mine = Place(MineNode.CreateMinePrefab("Cap_Mine"), Slot(-8f));
            GameObject bench = Place(WorkbenchNode.CreateWorkbenchPrefab("Cap_Workbench"), Slot(0f));
            GameObject wall = Place(BuildingNode.CreateCastleWallPrefab("Cap_Wall"), Slot(9f));
            GameObject tree = Place(SteppeTreeBuilder.CreateSteppeTree("Cap_Tree", 1), Slot(20f));
            GameObject pine = Place(SteppeTreeBuilder.CreatePineTree("Cap_Pine", 2), Slot(28f));
            // A line of wall: stairs, a segment, the gate, and a corner turning in (outside = toward the camera)
            Vector3 wallAt = wall.transform.position;
            GameObject wallStairs = Place(BuildingNode.CreateWallPrefab(BuildingType.WallStairs, "Cap_WallStairs"), Ground(wallAt - right * 4f));
            GameObject gate = Place(BuildingNode.CreateWallPrefab(BuildingType.WallGate, "Cap_WallGate"), Ground(wallAt + right * 5f));
            GameObject corner = Place(BuildingNode.CreateWallPrefab(BuildingType.CastleWall, "Cap_WallCorner"), Ground(wallAt + right * 8f - fwd * 2f), 90f);
            foreach (GameObject g in new[] { wallStairs, wall, gate, corner }) g.transform.position = new Vector3(g.transform.position.x, wallAt.y, g.transform.position.z); // one walkway
            SiegeLadder.Raise(wall.GetComponent<WallSegment>(), wallAt + right * 0.6f, fwd).RaiseNow();
            var pebbles = new List<GameObject>();
            for (int i = 0; i < 3; i++) pebbles.Add(Place(OrePebbleNode.CreatePebblePrefab("Cap_Pebble_" + i), Slot(-3f + i * 1.1f, -5f), i * 50f));

            // Boulder as the world scatter builds it
            GameObject boulder = new GameObject("Cap_Boulder");
            boulder.AddComponent<MeshFilter>().sharedMesh = ProceduralMeshBuilder.CreateFacetedRockMesh(1.0f, 2, 77, 0.4f);
            boulder.AddComponent<MeshRenderer>().sharedMaterial = ProceduralVisualMaterials.Get(ProceduralVisualMaterials.Surface.Stone, new Color(0.46f, 0.44f, 0.42f), 0.05f, 0.25f);
            boulder.transform.localScale = new Vector3(1.8f, 1.35f, 2.0f);
            RockModels.DressBoulder(boulder, 1); // (seed 77 is the scene's FacetedBoulder_1) the Blender one, unless ROCKS_CODE=1
            Place(boulder, Slot(5f, -6f) + Vector3.down * 0.15f, 30f);

            Vector3 campCentre = Ground(origin - fwd * 26f);
            GameObject camp = HostileCampBuilder.CreateHostileCamp(campCentre, "Cap_Camp");
            foreach (var mob in camp.GetComponentsInChildren<BattleOfAges.AI.HostileMobAI>()) mob.enabled = false;
            stage.Add(campCentre);

            GameObject dummy = GameObject.Find("DummyTarget_1");
            GameObject campfire = GameObject.Find("Campfire");
            GameObject fortress = GameObject.Find("FortressWall_1");

            // Knights for scale
            var knights = new List<GameObject>();
            foreach (GameObject g in new[] { house, mine, bench, wall, tree })
            {
                GameObject k = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_Scale");
                k.transform.SetPositionAndRotation(Ground(g.transform.position + right * 3.2f + fwd * 1.5f), facing);
                knights.Add(k);
            }
            // A defender at a post on the walkway (§10.5)
            GameObject guard = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_WallGuard");
            guard.transform.SetPositionAndRotation(WallWalk.PostPoint(new WallWalk.Post(wall.GetComponent<WallSegment>(), 0)), facing);
            knights.Add(guard);
            // CAPTURE_EQUATOR = "r,g,b": try another trilight horizon (ambient) colour for this capture only
            string eq = Environment.GetEnvironmentVariable("CAPTURE_EQUATOR");
            if (!string.IsNullOrEmpty(eq))
            {
                string[] c = eq.Split(',');
                if (c.Length == 3) RenderSettings.ambientEquatorColor = new Color(float.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(c[2], System.Globalization.CultureInfo.InvariantCulture));
            }
            // CAPTURE_GRASS = 1: the grass kept (does it grow through the rocks?)
            bool withGrass = Environment.GetEnvironmentVariable("CAPTURE_GRASS") == "1";
            GrassFieldRenderer grassField = UnityEngine.Object.FindFirstObjectByType<GrassFieldRenderer>();
            if (grassField != null && !withGrass) grassField.enabled = false;
            stage.Add(campCentre);
            ModelCapture.ClearStage(stage.ToArray(), 7f);
            yield return null;
            yield return null;
            ModelCapture.Pose(knights, "Locomotion", 0f);
            yield return null;

            Bounds B(GameObject g)
            {
                var b = new Bounds(g.transform.position, Vector3.one * 0.5f);
                foreach (Renderer r in g.GetComponentsInChildren<Renderer>()) if (r.enabled) b.Encapsulate(r.bounds);
                return b;
            }
            (Vector3, Vector3) Look(GameObject g, float side, float dist, float height = 0.45f)
            {
                if (g == null) return (origin + Vector3.up * 50f, origin);
                Bounds b = B(g);
                float size = Mathf.Max(b.size.x, b.size.y, b.size.z);
                Vector3 c = b.center;
                Vector3 dir = (fwd + right * side).normalized;
                return (c + dir * size * dist + Vector3.up * size * height, c);
            }

            var views = new List<(string, Func<(Vector3, Vector3)>)>
            {
                ("worker_house", () => Look(house, -0.6f, 1.25f)),
                ("storage_chest", () => Look(chest, -0.5f, 1.6f, 0.6f)),
                ("mine", () => Look(mine, -0.5f, 1.3f)),
                ("workbench", () => Look(bench, -0.5f, 1.4f, 0.6f)),
                ("castle_wall", () => Look(wall, -0.6f, 1.0f, 0.3f)),
                ("raider_camp", () => (campCentre + fwd * 14f - right * 6f + Vector3.up * 6f, campCentre + Vector3.up * 0.8f)),
                ("steppe_tree", () => Look(tree, -0.4f, 1.3f, 0.1f)),
                ("pine_tree", () => Look(pine, -0.4f, 1.3f, 0.1f)),
                ("boulder_and_ore", () => (Ground(origin + right * 2f + fwd * 4.5f) + Vector3.up * 2.2f, Ground(origin + right * 2f - fwd * 5.5f) + Vector3.up * 0.4f)),
                ("training_dummy", () => Look(dummy, 0.5f, 1.4f, 0.2f)),
                ("scene_campfire", () => Look(campfire, 0.4f, 1.6f, 0.7f)),
                ("scene_fortress_wall", () => Look(fortress, 0.5f, 1.0f, 0.3f)),
                ("lineup_overview", () => (origin + fwd * 30f + Vector3.up * 14f, Ground(origin) + Vector3.up * 2f)),
                ("house_detail", () => Look(house, 0.3f, 0.6f, 0.05f)),
                ("wall_line_outside", () => (wallAt + fwd * 13f - right * 3f + Vector3.up * 6f, wallAt + right * 2.5f + Vector3.up * 2f)),
                ("wall_line_inside", () => (wallAt - fwd * 13f + right * 1f + Vector3.up * 7f, wallAt + right * 2f + Vector3.up * 1.5f)),
                ("wall_gate_close", () => (gate.transform.position + fwd * 6.5f - right * 1.5f + Vector3.up * 2.2f, gate.transform.position + Vector3.up * 2.2f)),
                ("wall_ladder", () => (wallAt + fwd * 6f + right * 4f + Vector3.up * 3f, wallAt + right * 0.6f + fwd * 0.8f + Vector3.up * 2.2f)),
                ("wall_foot_low", () => (wallAt + fwd * 3.2f + Vector3.up * 0.15f, wallAt - fwd * 3f + Vector3.up * 0.05f)),
                ("workbench_vise", () => (bench.transform.TransformPoint(new Vector3(1.9f, 1.25f, 1.7f)), bench.transform.TransformPoint(new Vector3(1.08f, 0.85f, 0.75f)))),
                ("wall_walkway", () => (wallStairs.transform.position - fwd * 1.6f - right * 1.5f + Vector3.up * 5.4f, gate.transform.position + Vector3.up * 3.8f)),
                // The wall line from a player's eye height, far off (the far meshes)
                ("wall_far_60", () => (Ground(wallAt + fwd * 60f + right * 2f) + Vector3.up * 1.7f, wallAt + right * 2f + Vector3.up * 3f)),
                ("wall_far_100", () => (Ground(wallAt + fwd * 100f + right * 2f) + Vector3.up * 1.7f, wallAt + right * 2f + Vector3.up * 3f)),
                ("wall_far_150", () => (Ground(wallAt + fwd * 150f + right * 2f) + Vector3.up * 1.7f, wallAt + right * 2f + Vector3.up * 3f)),
                // The scene's own fortress wall by the base, far off from either side
                ("fortress_far_100", () => FarOff(fortress, 1f, 100f)),
                ("fortress_far_150", () => FarOff(fortress, 1f, 150f)),
                ("fortress_back_100", () => FarOff(fortress, -1f, 100f)),
                ("fortress_back_150", () => FarOff(fortress, -1f, 150f)),
            };
            (Vector3, Vector3) FarOff(GameObject g, float side, float dist)
            {
                Bounds b = B(g);
                Vector3 c = b.center;
                Vector3 d = g.transform.forward * side;
                d.y = 0f;
                return (Ground(c + d.normalized * dist) + Vector3.up * 1.7f, c);
            }
            if (fortress != null) Debug.Log($"[ObjectCapture] fortress {fortress.transform.position} bounds {B(fortress).size}: " + string.Join("; ", System.Linq.Enumerable.Select(fortress.GetComponentsInChildren<Renderer>(true), r => $"{r.name} on={r.enabled} mesh={(r.GetComponent<MeshFilter>()?.sharedMesh != null ? r.GetComponent<MeshFilter>().sharedMesh.name : "NULL")} mat={(r.sharedMaterial != null ? r.sharedMaterial.name + "/" + (r.sharedMaterial.HasProperty("_MainTex") && r.sharedMaterial.mainTexture != null ? r.sharedMaterial.mainTexture.name : "notex") : "NULL")}")));

            // CAPTURE_FOCUS = house / chest / mine / workbench / wall / dummy / camp / tent / barricade / standard / clutter / ore / boulder / campfire: 14 views around that one object instead
            var focusObjects = new Dictionary<string, GameObject>
            {
                { "house", house }, { "chest", chest }, { "mine", mine }, { "workbench", bench }, { "wall", wall }, { "dummy", dummy }, { "camp", camp },
                { "ore", pebbles[1] }, { "boulder", boulder }, { "campfire", campfire },
                { "tent", camp.transform.Find("RaiderTent")?.gameObject }, { "barricade", camp.transform.Find("SpikeBarricade")?.gameObject },
                { "standard", camp.transform.Find("WarStandard")?.gameObject }, { "clutter", camp.transform.Find("CampClutter")?.gameObject }
            };
            string focus = Environment.GetEnvironmentVariable("CAPTURE_FOCUS");
            if (!string.IsNullOrEmpty(focus) && focusObjects.TryGetValue(focus, out GameObject fo) && fo != null)
            {
                Bounds fb = B(fo);
                if (focus == "campfire") // the stones and logs only: the flames and sparks pushed the camera far off
                {
                    fb = new Bounds(fo.transform.position, Vector3.one * 0.1f);
                    foreach (MeshRenderer r in fo.GetComponentsInChildren<MeshRenderer>()) if (r.enabled) fb.Encapsulate(r.bounds);
                }
                float fs = Mathf.Max(fb.size.x, fb.size.y, fb.size.z);
                Vector3 fc = fb.center, ff = fo.transform.forward, fr = fo.transform.right, fg = Ground(fo.transform.position);
                (Vector3, Vector3) Orbit(float yaw, float dist, float height, float lookY = 0.5f)
                {
                    Vector3 d = Quaternion.AngleAxis(yaw, Vector3.up) * ff;
                    return (fg + d * fs * dist + Vector3.up * fs * height, fg + Vector3.up * fb.size.y * lookY);
                }
                (Vector3, Vector3) Close(Vector3 localTarget, Vector3 localCam) =>
                    (fo.transform.TransformPoint(localCam), fo.transform.TransformPoint(localTarget));
                views = new List<(string, Func<(Vector3, Vector3)>)>
                {
                    ("front_three_quarter_left", () => Orbit(-35f, 1.5f, 0.55f)),
                    ("front", () => Orbit(0f, 1.6f, 0.4f)),
                    ("front_three_quarter_right", () => Orbit(40f, 1.5f, 0.55f)),
                    ("right_side", () => Orbit(90f, 1.6f, 0.35f)),
                    ("rear_three_quarter", () => Orbit(145f, 1.5f, 0.55f)),
                    ("rear", () => Orbit(180f, 1.6f, 0.4f)),
                    ("left_side", () => Orbit(-90f, 1.6f, 0.35f)),
                    ("low_angle", () => Orbit(-20f, 0.95f, 0.05f, 0.6f)),
                    ("top_down", () => Orbit(-30f, 0.9f, 1.6f, 0.2f)),
                    ("detail_front", () => Close(new Vector3(0f, fb.size.y * 0.3f, fb.extents.z * 0.8f), new Vector3(-fs * 0.22f, fb.size.y * 0.35f, fb.extents.z + fs * 0.35f))),
                    ("detail_left", () => Close(new Vector3(-fb.extents.x * 0.8f, fb.size.y * 0.35f, 0f), new Vector3(-fb.extents.x - fs * 0.35f, fb.size.y * 0.4f, fs * 0.15f))),
                    ("detail_top", () => Close(new Vector3(0f, fb.size.y * 0.75f, fb.extents.z * 0.5f), new Vector3(fs * 0.25f, fb.size.y * 0.9f, fb.extents.z + fs * 0.3f))),
                    ("with_knight", () => (fg + ff * fs * 1.3f + fr * fs * 0.9f + Vector3.up * 1.6f, fg + fr * 2.2f + Vector3.up * 1.2f)),
                    ("far", () => Orbit(-25f, 6f, 1.6f)),
                };
                ModelCapture.ClearStage(new[] { fg }, fs * 2.5f);
            }

            var picked = new List<int>();
            string list = Environment.GetEnvironmentVariable("CAPTURE_LIST");
            if (!string.IsNullOrEmpty(list))
                foreach (string part in list.Split(',')) if (int.TryParse(part, out int v) && v >= 1 && v <= views.Count) picked.Add(v - 1);
            if (picked.Count == 0)
            {
                int from = Mathf.Clamp(int.TryParse(Environment.GetEnvironmentVariable("CAPTURE_FROM"), out int f0) ? f0 : 0, 0, views.Count - 1);
                for (int i = from; i < Mathf.Min(from + count, views.Count); i++) picked.Add(i);
            }
            var capture = new CaptureRenderer(dir, picked.Count, 50f, drawGrass: withGrass);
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

        /// <summary>
        /// The trees (CAPTURE_DIR): the four broadleaf and four pine variants in a row with a knight for scale, then close-ups
        /// of the bark, the crown from below and from above, the forest from afar (LOD) and a felled tree (stump and logs).
        /// </summary>
        [UnityTest]
        public IEnumerator CaptureTrees()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "trees");
            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1f);

            Light sun = RenderSettings.sun;
            Vector3 toSun = sun != null ? -sun.transform.forward : Vector3.back;
            toSun.y = 0f;
            Quaternion facing = Quaternion.LookRotation(toSun.sqrMagnitude > 1e-4f ? toSun.normalized : Vector3.back);
            Vector3 fwd = facing * Vector3.forward, right = facing * Vector3.right;
            Vector3 Ground(Vector3 p) => new Vector3(p.x, InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z), p.z);
            Vector3 origin = new Vector3(20f, 0f, -34f);

            var stage = new List<Vector3>();
            var trees = new List<GameObject>();
            for (int i = 0; i < 8; i++)
            {
                GameObject t = i < 4 ? SteppeTreeBuilder.CreateSteppeTree("Cap_Tree_" + i, i) : SteppeTreeBuilder.CreatePineTree("Cap_Pine_" + i, i - 4);
                Vector3 p = Ground(origin + right * ((i - 3.5f) * 9f));
                t.transform.SetPositionAndRotation(p, facing * Quaternion.Euler(0f, i * 40f, 0f));
                trees.Add(t);
                stage.Add(p);
            }
            GameObject felled = SteppeTreeBuilder.CreateSteppeTree("Cap_Felled", 1);
            Vector3 fp = Ground(origin - fwd * 12f);
            felled.transform.SetPositionAndRotation(fp, facing);
            felled.GetComponent<ResourceNodeTree>().ConvertToWoodPile();
            stage.Add(fp);
            GameObject knight = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.KnightGuard, "Cap_Scale");
            knight.transform.SetPositionAndRotation(Ground(trees[1].transform.position + right * 3.5f + fwd * 1.5f), facing);
            // A small grove far off for the distant look
            for (int i = 0; i < 24; i++)
            {
                Vector3 p = Ground(origin - fwd * (70f + (i % 6) * 7f) + right * ((i / 6) * 9f - 14f + (i % 2) * 3f));
                GameObject g = (i % 3 == 0) ? SteppeTreeBuilder.CreatePineTree("Cap_Grove_" + i, i) : SteppeTreeBuilder.CreateSteppeTree("Cap_Grove_" + i, i);
                g.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, i * 57f, 0f));
                stage.Add(p);
            }
            ModelCapture.ClearStage(stage.ToArray(), 6f);
            yield return null;
            ModelCapture.Pose(new List<GameObject> { knight }, "Locomotion", 0f);
            yield return null;

            Bounds B(GameObject g)
            {
                var b = new Bounds(g.transform.position, Vector3.one * 0.5f);
                foreach (Renderer r in g.GetComponentsInChildren<Renderer>()) if (r.enabled) b.Encapsulate(r.bounds);
                return b;
            }
            (Vector3, Vector3) Look(GameObject g, float side, float dist, float height, float lookY = 0.5f)
            {
                Bounds b = B(g);
                float size = Mathf.Max(b.size.x, b.size.y);
                Vector3 c = Ground(g.transform.position) + Vector3.up * b.size.y * lookY;
                Vector3 d = (fwd + right * side).normalized;
                return (c + d * size * dist + Vector3.up * size * height, c);
            }
            var views = new List<(string, Func<(Vector3, Vector3)>)>
            {
                ("lineup", () => (Ground(origin) + fwd * 42f + Vector3.up * 7f, Ground(origin) + Vector3.up * 4f)),
                ("broadleaf_0", () => Look(trees[0], -0.4f, 1.3f, 0.05f)),
                ("broadleaf_1_knight", () => Look(trees[1], 0.3f, 1.3f, 0.05f)),
                ("broadleaf_2", () => Look(trees[2], -0.4f, 1.3f, 0.05f)),
                ("broadleaf_3", () => Look(trees[3], 0.4f, 1.3f, 0.05f)),
                ("pine_0", () => Look(trees[4], -0.4f, 1.2f, 0.05f)),
                ("pine_1", () => Look(trees[5], 0.4f, 1.2f, 0.05f)),
                ("pine_2", () => Look(trees[6], -0.4f, 1.2f, 0.05f)),
                ("pine_3", () => Look(trees[7], 0.4f, 1.2f, 0.05f)),
                ("bark_closeup", () => (Ground(trees[1].transform.position) + fwd * 1.6f + right * 0.4f + Vector3.up * 1.4f, Ground(trees[1].transform.position) + Vector3.up * 1.1f)),
                ("crown_from_below", () => (Ground(trees[2].transform.position) + fwd * 4.5f + right * 1f + Vector3.up * 1.3f, Ground(trees[2].transform.position) + Vector3.up * 4.2f)),
                ("crown_from_above", () => Look(trees[1], -0.3f, 0.9f, 1.1f, 0.7f)),
                ("felled", () => (fp + fwd * 3.2f + right * 1.2f + Vector3.up * 1.6f, fp + Vector3.up * 0.3f)),
                ("stump_close", () => (fp + fwd * 1.1f + right * 0.3f + Vector3.up * 1.5f, fp + Vector3.up * 0.35f)),
                ("forest_far", () => (Ground(origin) + fwd * 8f + Vector3.up * 9f, Ground(origin - fwd * 85f) + Vector3.up * 3f)),
            };
            var capture = new CaptureRenderer(dir, views.Count, 50f, drawGrass: true);
            for (int j = 0; j < views.Count; j++)
            {
                (Vector3 pos, Vector3 target) = views[j].Item2();
                capture.Camera.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(target - pos));
                yield return null;
                capture.Shoot(j, views[j].Item1, pos, target);
                yield return null;
            }
            capture.Finish();
        }
    }
}
