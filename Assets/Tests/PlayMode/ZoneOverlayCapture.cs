using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using BattleOfAges.Building;
using BattleOfAges.Managers;
using BattleOfAges.World;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Visual review of the zone overlay on the map (not a regular test): a mining cell with a mine on it, a 2 x 2 square of
    /// fields with its field, a lone field cell (no field may stand there) and an empty housing cell. CAPTURE_DIR.
    /// </summary>
    [Explicit("Visual capture tool, run on demand")]
    public class ZoneOverlayCapture
    {
        [UnityTest]
        public IEnumerator CaptureZones()
        {
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "zones");

            yield return SceneManager.LoadSceneAsync("SampleScene", LoadSceneMode.Single);
            yield return new WaitForSeconds(1.5f);
            GameModeManager modes = UnityEngine.Object.FindFirstObjectByType<GameModeManager>();
            modes?.SetGameMode(GameMode.RtsMap);
            yield return new WaitForSeconds(0.6f);

            Camera main = BattleOfAges.Utils.ViewCamera.Current;
            Assert.IsNotNull(main, "a map camera");
            Vector3 look = main.transform.forward;
            Vector3 mid = main.transform.position + look * ((main.transform.position.y - RTS.RtsUnit.GetTerrainHeight(main.transform.position)) / Mathf.Max(0.2f, -look.y));
            Vector2Int o = ZoneMap.CellOf(mid);

            ZoneMap.Clear();
            ZoneMap.SetRaw(o + new Vector2Int(-3, 0), ZoneType.Mining);
            for (int x = 0; x < 2; x++)
                for (int y = 0; y < 2; y++) ZoneMap.SetRaw(o + new Vector2Int(x, y), ZoneType.Fields);
            ZoneMap.SetRaw(o + new Vector2Int(3, 1), ZoneType.Fields);
            ZoneMap.SetRaw(o + new Vector2Int(-3, -2), ZoneType.Housing);
            ZoneMap.SetRaw(o + new Vector2Int(3, -2), ZoneType.Trade);

            Vector3 Ground(Vector3 p) { p.y = RTS.RtsUnit.GetTerrainHeight(p); return p; }
            GameObject mine = MineNode.CreateMinePrefab("CaptureMine");
            mine.transform.position = Ground(ZoneMap.CenterOf(o + new Vector2Int(-3, 0)));
            GameObject field = BattleOfAges.Utils.ZoneBuildingBuilder.CreateField("CaptureField");
            field.transform.position = Ground(new Vector3((o.x + 1) * ZoneMap.CellSize, 0f, (o.y + 1) * ZoneMap.CellSize));
            Assert.IsTrue(ZoneGrower.FitsZone(field.transform.position, BuildingData.GetDefinition(BuildingType.Field), ZoneType.Fields), "the field on its square");
            yield return new WaitForSeconds(1.2f); // the overlay sees the new buildings (every 0.5 s)

            Vector3 centre = Ground(new Vector3(o.x * ZoneMap.CellSize, 0f, (o.y + 0.5f) * ZoneMap.CellSize));
            var capture = new CaptureRenderer(dir, 2, 60f, drawGrass: true);
            capture.Camera.orthographic = true;
            float[] sizes = { 24f, 11f };
            Vector3[] targets = { centre, Ground(mine.transform.position) };
            string[] names = { "zones", "mine_close" };
            for (int i = 0; i < 2; i++)
            {
                capture.Camera.orthographicSize = sizes[i];
                capture.Shoot(i, names[i], targets[i] - look * 120f, targets[i]);
                yield return null;
            }
            capture.Finish();
            UnityEngine.Object.Destroy(mine);
            UnityEngine.Object.Destroy(field);
            ZoneMap.Clear();
        }
    }
}
