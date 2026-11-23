using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.World;

namespace BattleOfAges.Tests
{
    /// <summary>Zones on the map (M5 step 3): the brush marks and clears cells within the settlement's reach, on dry land only; a save restores them.</summary>
    [TestFixture]
    public class ZoneMapTests
    {
        [SetUp]
        public void SetUp()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            ZoneMap.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            ZoneMap.Clear();
            WorldSettings.Set(0, 0f);
        }

        [Test]
        public void TheBrush_MarksAndClears()
        {
            Vector3 at = new Vector3(40f, 0f, 40f);
            int marked = ZoneMap.Paint(at, 14f, ZoneType.Fields, out string refused);
            Assert.Greater(marked, 3, "several cells under the brush");
            Assert.IsNull(refused);
            Assert.AreEqual(ZoneType.Fields, ZoneMap.At(at));
            Assert.AreEqual(marked, ZoneMap.Count(ZoneType.Fields));
            Assert.AreEqual(0, ZoneMap.Paint(at, 14f, ZoneType.Fields, out _), "marked already");
            int changed = ZoneMap.Paint(at, 14f, ZoneType.Housing, out _);
            Assert.AreEqual(marked, changed, "another zone takes the cells over");
            Assert.AreEqual(0, ZoneMap.Count(ZoneType.Fields));
            Assert.AreEqual(marked, ZoneMap.Erase(at, 14f));
            Assert.AreEqual(ZoneType.None, ZoneMap.At(at));
        }

        [Test]
        public void NotFarFromTheSettlement_NotOnWater_TradeFromHallTwo()
        {
            Assert.AreEqual(GameBalance.ZoneReachBase, ZoneMap.Reach(), 1e-3f);
            Assert.AreEqual(0, ZoneMap.Paint(new Vector3(ZoneMap.Reach() + 200f, 0f, 0f), 14f, ZoneType.Housing, out string far));
            StringAssert.Contains("далеко", far);
            Lakes.Lake lake = Lakes.All[0];
            Assert.IsNotNull(ZoneMap.Forbidden(ZoneMap.CellOf(new Vector3(lake.Center.x, 0f, lake.Center.y)), ZoneType.Fields), "not on a lake");
            Assert.AreEqual(0, ZoneMap.Paint(new Vector3(20f, 0f, 20f), 14f, ZoneType.Trade, out string trade), "no market without a hall II");
            StringAssert.Contains("ратуші II", trade);
        }

        [Test]
        public void MarkedLand_IsClearedOfTrees_ExceptAForest_AndHousesGrowWithTheEpoch()
        {
            Vector3 fields = new Vector3(40f, 0f, 40f), forest = new Vector3(-60f, 0f, 30f);
            ZoneMap.Paint(fields, 14f, ZoneType.Fields, out _);
            ZoneMap.Paint(forest, 14f, ZoneType.Forest, out _);
            Assert.IsTrue(ProceduralBiomeChunk.ZoneClearsTrees(fields));
            Assert.IsFalse(ProceduralBiomeChunk.ZoneClearsTrees(forest), "a forest keeps its trees");
            Assert.IsFalse(ProceduralBiomeChunk.ZoneClearsTrees(new Vector3(200f, 0f, 200f)), "unmarked land too");
            Assert.Less(Building.BuildingNode.HouseScale(1), Building.BuildingNode.HouseScale(3));
            Assert.Less(Building.BuildingNode.HouseScale(3), Building.BuildingNode.HouseScale(5));
        }

        [Test]
        public void AFastStroke_LeavesNoGaps_AndTheBrushShowsTheCellsItTakes()
        {
            Vector3 from = new Vector3(20f, 0f, 40f), to = new Vector3(120f, 0f, 40f);
            UI.ZonePainter.PaintStroke(from, to, 1, ZoneType.Fields, out _);
            for (float x = 20f; x <= 120f; x += ZoneMap.CellSize)
                if (ZoneMap.Forbidden(ZoneMap.CellOf(new Vector3(x, 0f, 40f)), ZoneType.Fields) == null)
                    Assert.AreEqual(ZoneType.Fields, ZoneMap.At(new Vector3(x, 0f, 40f)), "at x " + x);

            ZoneMap.Clear();
            var cells = new System.Collections.Generic.List<Vector2Int>();
            Vector3 at = new Vector3(44f, 0f, 44f);
            ZoneMap.CellsIn(at, 14f, cells);
            int marked = ZoneMap.Paint(at, 14f, ZoneType.Housing, out _);
            Assert.GreaterOrEqual(cells.Count, marked);
            foreach (Vector2Int c in cells)
                if (ZoneMap.Forbidden(c, ZoneType.Housing) == null) Assert.AreEqual(ZoneType.Housing, ZoneMap.At(ZoneMap.CenterOf(c)), "what it shows is what it takes");
        }

        /// <summary>The author's word (2026-11-22): the brush is a square of 1 x 1, 2 x 2 or 3 x 3 cells, and it marks what it shows.</summary>
        [Test]
        public void TheBrush_IsASquareOfOneTwoOrThreeCells()
        {
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, UI.ZonePainter.Brushes);
            var cells = new System.Collections.Generic.List<Vector2Int>();
            Vector3 at = new Vector3(44.5f, 0f, 43.1f); // in cell (5, 5), nearer its (6, 5) corner
            foreach (int size in UI.ZonePainter.Brushes)
            {
                ZoneMap.Clear();
                ZoneMap.SquareCells(at, size, cells);
                Assert.AreEqual(size * size, cells.Count, $"{size}: {size} x {size}");
                int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
                foreach (Vector2Int c in cells) { minX = Mathf.Min(minX, c.x); maxX = Mathf.Max(maxX, c.x); minZ = Mathf.Min(minZ, c.y); maxZ = Mathf.Max(maxZ, c.y); }
                Assert.AreEqual(size - 1, maxX - minX, $"{size}: as wide as it is long");
                Assert.AreEqual(size - 1, maxZ - minZ);
                Assert.IsTrue(cells.Contains(ZoneMap.CellOf(at)), $"{size}: the cell under the cursor is in it");
                int marked = UI.ZonePainter.PaintStroke(at, at, size, ZoneType.Housing, out _);
                int allowed = 0;
                foreach (Vector2Int c in cells)
                {
                    if (ZoneMap.Forbidden(c, ZoneType.Housing) != null) continue;
                    allowed++;
                    Assert.AreEqual(ZoneType.Housing, ZoneMap.At(ZoneMap.CenterOf(c)), $"{size}: what it shows is what it marks");
                }
                Assert.AreEqual(allowed, marked, $"{size}: and nothing round it");
            }
            ZoneMap.SquareCells(at, 3, cells);
            Assert.IsTrue(cells.Contains(new Vector2Int(4, 4)) && cells.Contains(new Vector2Int(6, 6)), "3 x 3: the cell under it and the ring round it");
            ZoneMap.SquareCells(at, 2, cells);
            Assert.IsTrue(cells.Contains(new Vector2Int(5, 4)) && cells.Contains(new Vector2Int(6, 5)), "2 x 2: round the nearest corner");
        }

        [Test]
        public void NoNewSettlement_NextToARaidersCamp()
        {
            for (int x = 10; x < 200; x++)
                for (int z = 10; z < 200; z++)
                {
                    if (!ProceduralBiomeChunk.CampChunk(new Vector2Int(x, z), 64f)) continue;
                    StringAssert.Contains("табір", Building.TownHall.FoundingForbidden(new Vector3(x * 64f, 0f, z * 64f)));
                    return;
                }
            Assert.Fail("no camp in this part of the world");
        }

        [Test]
        public void ASave_RestoresTheZones()
        {
            ZoneMap.Paint(new Vector3(40f, 0f, 40f), 14f, ZoneType.Crafts, out _);
            ZoneMap.Paint(new Vector3(-60f, 0f, 30f), 14f, ZoneType.Fields, out _);
            int crafts = ZoneMap.Count(ZoneType.Crafts), fields = ZoneMap.Count(ZoneType.Fields);
            var saved = ZoneMap.Save();
            ZoneMap.Clear();
            Assert.AreEqual(0, ZoneMap.Count(ZoneType.Crafts));
            ZoneMap.Load(saved);
            Assert.AreEqual(crafts, ZoneMap.Count(ZoneType.Crafts));
            Assert.AreEqual(fields, ZoneMap.Count(ZoneType.Fields));
            Assert.AreEqual(ZoneType.Crafts, ZoneMap.At(new Vector3(40f, 0f, 40f)));
        }
    }
}
