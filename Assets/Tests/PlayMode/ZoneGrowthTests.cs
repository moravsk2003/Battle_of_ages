using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using BattleOfAges.UI;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using BattleOfAges.World;
using static BattleOfAges.PlayModeTests.TestKit;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>Zones grow (M5 step 4): a marked zone gets its buildings by workers, a field feeds, Auto workers go to it when food runs short and leave when there is enough.</summary>
    public class ZoneGrowthTests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            ZoneMap.Clear();
            yield return null; // (what the last test destroyed is gone only now)
            if (ResourceManager.Instance == null) spawned.Add(new GameObject("Resources", typeof(ResourceManager)));
            ResourceManager.Instance.SetState(200, new[] { new KeyValuePair<int, int>(0, 100) });
            ResourceManager.Instance.SetFood(100f);
            foreach (ConstructionSite s in new List<ConstructionSite>(ConstructionSite.All)) if (s != null) Object.Destroy(s.gameObject); // (an earlier test's: this one counts them)
            foreach (BuildingNode b in new List<BuildingNode>(BuildingNode.Active)) if (b != null) Object.Destroy(b.gameObject);
            // Earlier tests' free workers would take the places a test means for its own (a field has two)
            foreach (NpcResourceGatherer w in new List<NpcResourceGatherer>(WorkerRegistry.ActiveWorkers)) if (w != null) Object.Destroy(w.gameObject);
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
            foreach (ConstructionSite s in new List<ConstructionSite>(ConstructionSite.All)) if (s != null) Object.Destroy(s.gameObject);
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            foreach (BuildingNode b in new List<BuildingNode>(BuildingNode.Active)) if (b != null) Object.Destroy(b.gameObject);
            ZoneMap.Clear();
            WorldSettings.Set(0, 0f);
        }

        private NpcResourceGatherer Worker(Vector3 pos, string name)
        {
            pos.y = RtsUnit.GetTerrainHeight(pos);
            GameObject w = BuildingNode.CreateWorkerNpc(pos, name);
            spawned.Add(w);
            return w.GetComponent<NpcResourceGatherer>();
        }

        private static ZoneGrower Grower()
        {
            ZoneGrower g = Object.FindFirstObjectByType<ZoneGrower>();
            return g != null ? g : new GameObject("ZoneGrower").AddComponent<ZoneGrower>();
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator AnAnimal_KilledByThePlayersSide_GivesFood_ByAnEnemy_None()
        {
            GameObject Animal(string name)
            {
                GameObject a = BattleOfAges.Utils.AnimalModelBuilder.CreateAnimalPrefab(BattleOfAges.AI.AnimalType.Deer, name);
                a.transform.position = new Vector3(40f, RtsUnit.GetTerrainHeight(new Vector3(40f, 0f, 40f)), 40f);
                spawned.Add(a);
                return a;
            }
            var ours = new GameObject("OurHunter", typeof(BattleOfAges.Combat.HealthComponent), typeof(BattleOfAges.Combat.CombatUnit));
            var theirs = new GameObject("TheirHunter", typeof(BattleOfAges.Combat.HealthComponent), typeof(BattleOfAges.Combat.CombatUnit));
            spawned.Add(ours);
            spawned.Add(theirs);
            ours.GetComponent<BattleOfAges.Combat.CombatUnit>().Team = UnitSpatialGrid.TeamPlayer;
            theirs.GetComponent<BattleOfAges.Combat.CombatUnit>().Team = UnitSpatialGrid.TeamHostile;
            GameObject one = Animal("HuntedDeer"), two = Animal("OtherDeer");
            yield return null;
            ResourceManager.Instance.SetFood(5f);
            BattleOfAges.Combat.HealthComponent hp = one.GetComponent<BattleOfAges.Combat.HealthComponent>();
            hp.LastAttacker = ours.GetComponent<BattleOfAges.Combat.CombatUnit>();
            hp.TakeDamage(100000, ignoreArmor: true);
            Assert.AreEqual(5f + GameBalance.FoodPerAnimal, ResourceManager.Instance.Food, 0.01f, "one piece");
            hp = two.GetComponent<BattleOfAges.Combat.HealthComponent>();
            hp.LastAttacker = theirs.GetComponent<BattleOfAges.Combat.CombatUnit>();
            hp.TakeDamage(100000, ignoreArmor: true);
            Assert.AreEqual(5f + GameBalance.FoodPerAnimal, ResourceManager.Instance.Food, 0.01f, "an enemy's kill feeds no one of ours");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AFarmer_GetsToAFieldThatLiesHigher_AndItFollowsTheLand()
        {
            Vector3 at = new Vector3(-60f, 0f, -60f);
            at.y = RtsUnit.GetTerrainHeight(at) + 2f; // higher than the ground it comes over
            GameObject fieldObj = BattleOfAges.Utils.ZoneBuildingBuilder.CreateField();
            fieldObj.transform.position = at;
            spawned.Add(fieldObj);
            FieldNode field = fieldObj.GetComponent<FieldNode>();
            yield return null;
            Assert.IsTrue(fieldObj.GetComponent<BoxCollider>().isTrigger, "for the mouse, not in the way");
            Vector3 corner = at + new Vector3(4f, 0f, 4f);
            float built = fieldObj.transform.TransformPoint(fieldObj.GetComponentInChildren<MeshFilter>().sharedMesh.bounds.max).y;
            Assert.Less(built, RtsUnit.GetTerrainHeight(corner) + 3f, "the wheat stands on the land, not on the height the field was set at");
            NpcResourceGatherer farmer = Worker(at + new Vector3(-16f, 0f, -16f), "NPC_Climber");
            Assert.IsTrue(farmer.AssignToPlace(field, true));
            Time.timeScale = 4f;
            yield return Until(() => field.Present > 0, 40f);
            Time.timeScale = 1f;
            Assert.AreEqual(1, field.Present, $"at its place: the farmer at {farmer.transform.position}, the field at {at}");
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator AClickOnTheLeaves_FindsTheTree_AndNoGrassGrowsOnAField()
        {
            Vector3 at = new Vector3(150f, 0f, -150f);
            at.y = RtsUnit.GetTerrainHeight(at);
            GameObject tree = BattleOfAges.Utils.SteppeTreeBuilder.CreateSteppeTree("TestTree");
            tree.transform.position = at;
            spawned.Add(tree);
            yield return null;
            // From a map camera's angle, through the crown, reaching the ground well beyond the trunk
            Vector3 crown = at + Vector3.up * 4.6f + new Vector3(1.5f, 0f, 0f);
            Ray ray = new Ray(crown + new Vector3(0f, 60f, -35f), new Vector3(0f, -60f, 35f).normalized);
            Vector3 ground = crown + ray.direction * (crown.y - at.y) / -ray.direction.y;
            Assert.AreSame(tree.GetComponent<ResourceNodeTree>(), ResourceGrid.CrownUnderRay(ray, ground), "the leaves are the tree");
            Ray beside = new Ray(ray.origin + new Vector3(12f, 0f, 0f), ray.direction);
            Assert.IsNull(ResourceGrid.CrownUnderRay(beside, ground + new Vector3(12f, 0f, 0f)), "open ground is open ground");

            Vector3 fieldAt = new Vector3(40f, 0f, 150f);
            fieldAt.y = RtsUnit.GetTerrainHeight(fieldAt);
            Assert.IsFalse(FieldNode.IsFieldAt(fieldAt.x, fieldAt.z));
            GameObject fieldObj = BattleOfAges.Utils.ZoneBuildingBuilder.CreateField();
            fieldObj.transform.position = fieldAt;
            spawned.Add(fieldObj);
            yield return null;
            Assert.IsTrue(FieldNode.IsFieldAt(fieldAt.x + 3f, fieldAt.z - 3f));
            Assert.AreEqual(0f, BattleOfAges.World.GrassFieldRenderer.GrassDensity(fieldAt.x + 3f, fieldAt.z - 3f, out _), 1e-4f, "ploughed");
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator BeforeTheFirstHall_TheZonesLeaveItsPrice()
        {
            foreach (TownHall h in Object.FindObjectsByType<TownHall>(FindObjectsSortMode.None)) Object.Destroy(h.gameObject);
            yield return null;
            BuildingDefinition hall = BuildingData.GetDefinition(BuildingType.TownHall);
            BuildingDefinition field = BuildingData.GetDefinition(BuildingType.Field);
            Assert.Greater(ZoneMap.Paint(new Vector3(60f, 0f, 60f), 14f, ZoneType.Fields, out _), 0);
            ResourceManager.Instance.SetState(hall.WoodCost + field.WoodCost - 1, new[] { new KeyValuePair<int, int>(0, hall.OreCost) });
            Grower().Tick();
            yield return null;
            Assert.AreEqual(0, ConstructionSite.All.Count, "the hall's wood is not for fields");
            ResourceManager.Instance.AddResource(ResourceType.Wood, 1);
            Grower().Tick();
            yield return null;
            Assert.AreEqual(1, ConstructionSite.All.Count, "what is over it is");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator WithNoOre_AnAutoWorker_GoesForPebbles_ThoughTreesAreNearer()
        {
            Vector3 at = new Vector3(90f, 0f, 90f);
            at.y = RtsUnit.GetTerrainHeight(at);
            foreach (MineNode left in new List<MineNode>(MineNode.ActiveMines)) if (left != null) Object.Destroy(left.gameObject);
            foreach (NpcResourceGatherer left in new List<NpcResourceGatherer>(WorkerRegistry.ActiveWorkers)) if (left != null) Object.Destroy(left.gameObject);
            yield return null;
            ResourceManager.Instance.SetState(200, null);
            GameObject chest = StorageChestNode.CreateStorageChestPrefab("TestChest");
            chest.transform.position = at;
            spawned.Add(chest);
            GameObject pebble = OrePebbleNode.CreatePebblePrefab("TestPebble");
            Vector3 pebbleAt = at + new Vector3(7f, 0f, 2f); // (near: an earlier test's world may still be loaded, cliffs and all)
            pebbleAt.y = RtsUnit.GetTerrainHeight(pebbleAt);
            pebble.transform.position = pebbleAt;
            spawned.Add(pebble);
            GameObject tree = BattleOfAges.Utils.SteppeTreeBuilder.CreateSteppeTree("TestTree");
            Vector3 treeAt = at + new Vector3(2f, 0f, 4f);
            treeAt.y = RtsUnit.GetTerrainHeight(treeAt);
            tree.transform.position = treeAt;
            spawned.Add(tree);
            yield return null;
            NpcResourceGatherer pebbler = Worker(at + new Vector3(2f, 0f, 2f), "NPC_Pebbler");
            Time.timeScale = 6f;
            yield return Until(() => ResourceManager.Instance.OreCount > 0, 90f);
            Time.timeScale = 1f;
            Assert.Greater(ResourceManager.Instance.OreCount, 0, $"the ore reached the chest; state {pebbler.CurrentState}, at {pebbler.transform.position}, chest {at}, pebble taken {pebble.GetComponent<OrePebbleNode>().IsPickedUp}, alarm {SettlementAlarm.Active}, halls {TownHall.All.Count}, chests {StorageChestNode.ActiveChests.Count}, target {pebbler.GetComponent<RtsUnit>().HasAttackTarget}, stock wood {ResourceManager.Instance.Main.WoodCount} ore {ResourceManager.Instance.Main.OreCount}");
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator TheToolbar_TakesUpAndPutsDownTheBrush_AndSaysWhatComesNext()
        {
            var parent = new GameObject("TestCanvas", typeof(RectTransform), typeof(Canvas));
            spawned.Add(parent);
            ZoneToolbar bar = ZoneToolbar.Create(parent.transform);
            yield return null;
            Assert.IsFalse(bar.transform.Find("Row/Zones").gameObject.activeSelf, "the zones wait behind one button");
            bar.transform.Find("Row/Build").GetComponent<Button>().onClick.Invoke();
            Assert.IsTrue(bar.transform.Find("Row/Zones").gameObject.activeSelf);
            Button fields = bar.transform.Find("Row/Zones/Zone_Fields").GetComponent<Button>();
            fields.onClick.Invoke();
            Assert.AreEqual(ZoneType.Fields, ZonePainter.Tool, "one click takes it up");
            StringAssert.Contains("золотого кола", ZoneToolbar.StatusText(), "nothing marked: what to do");
            Assert.Greater(ZoneMap.Paint(new Vector3(60f, 0f, 60f), 14f, ZoneType.Fields, out _), 0);
            StringAssert.Contains("Розмічено", ZoneToolbar.StatusText(), "marked: how far along");
            ResourceManager.Instance.SetState(0, null);
            StringAssert.Contains("треба", ZoneToolbar.StatusText(), "and what is short");
            bar.transform.Find("Row/Eraser").GetComponent<Button>().onClick.Invoke();
            Assert.IsTrue(ZonePainter.Erasing);
            Assert.AreEqual(ZoneType.None, ZonePainter.Tool, "the eraser in its place");
            bar.transform.Find("Row/Zones/Zone_Housing").GetComponent<Button>().onClick.Invoke();
            Assert.IsFalse(ZonePainter.Erasing);
            bar.transform.Find("Row/Zones/Zone_Housing").GetComponent<Button>().onClick.Invoke();
            Assert.IsFalse(ZonePainter.Painting, "a second click puts it down");
            bar.transform.Find("Row/Zones/Size2").GetComponent<Button>().onClick.Invoke();
            Assert.AreEqual(ZonePainter.Brushes[2], ZonePainter.Brush);
            ZonePainter.BrushIndex = 1;
            ZonePainter.Stop();
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator TheMapView_GoesBackToItsUsualLook_OverTheSamePlace()
        {
            var go = new GameObject("TestMapCamera", typeof(Camera));
            spawned.Add(go);
            BattleOfAges.CameraSystem.RtsMapCameraController map = go.AddComponent<BattleOfAges.CameraSystem.RtsMapCameraController>();
            Camera cam = go.GetComponent<Camera>();
            float usualZoom = cam.orthographicSize;
            yield return null;
            Vector3 place = new Vector3(120f, 0f, -70f);
            map.LookAtGround(place);
            cam.orthographicSize = usualZoom * 3f;
            map.ResetView();
            Assert.AreEqual(usualZoom, cam.orthographicSize, 1e-3f, "the zoom");
            Vector3 f = go.transform.forward;
            Vector3 middle = go.transform.position + f * (go.transform.position.y / -f.y);
            Assert.Less(Vector2.Distance(new Vector2(middle.x, middle.z), new Vector2(place.x, place.z)), 1f, "the same place in the middle");
        }

        [Category("Slow")]
        [UnityTest, Timeout(60000)]
        public IEnumerator AWalker_ShouldersThroughARowOfUnits_InsteadOfGoingRound()
        {
            Vector3 from = new Vector3(70f, 0f, -120f);
            from.y = RtsUnit.GetTerrainHeight(from);
            var row = new List<NpcResourceGatherer>();
            for (int i = -6; i <= 6; i++)
            {
                NpcResourceGatherer standing = Worker(from + new Vector3(7f, 0f, i * 0.85f), "NPC_Standing_" + i);
                standing.SetGatherDirective(GatherDirective.Idle);
                row.Add(standing);
            }
            NpcResourceGatherer walker = Worker(from, "NPC_Walker");
            walker.SetGatherDirective(GatherDirective.Idle);
            RtsUnit unit = walker.GetComponent<RtsUnit>();
            yield return null;
            yield return null;
            Vector3 to = from + new Vector3(14f, 0f, 0f);
            unit.IssueMoveCommand(to);
            float side = 0f;
            yield return Until(() => Mathf.Abs(walker.transform.position.x - to.x) <= 1f, 15f,
                () => side = Mathf.Max(side, Mathf.Abs(walker.transform.position.z - from.z)));
            Assert.Less(Mathf.Abs(walker.transform.position.x - to.x), 1f, $"it got there (went {side:0.0} m aside)");
            Assert.Less(side, 2f, "straight through the row: going round it is 5.5 m aside");
        }

        [Test]
        public void TheCampaignMenu_OffersKeyBuildingsOnly()
        {
            foreach (BuildingDefinition d in BuildingData.MenuDefinitions()) Assert.IsFalse(BuildingData.GrowsFromZone(d.Type), d.Type + " grows from a zone");
            Assert.AreEqual(1, ZoneGrower.Wanted(ZoneType.Fields, 1), "the first with the first cells");
            Assert.AreEqual(2, ZoneGrower.Wanted(ZoneType.Fields, GameBalance.ZoneCellsField + 1));
        }

        [Test]
        public void AField_StandsOnlyOnASquareOfItsZone_AllInside()
        {
            BuildingDefinition def = BuildingData.GetDefinition(BuildingType.Field);
            Assert.AreEqual(2, ZoneGrower.SideInCells(ZoneType.Fields), "a field of 13 m takes a square of 2 x 2 cells");
            Assert.AreEqual(2, ZoneGrower.SideInCells(ZoneType.Trade), "a market of 9 m too");
            Assert.AreEqual(1, ZoneGrower.SideInCells(ZoneType.Mining), "a mine one cell");
            Assert.AreEqual(1, ZoneGrower.SideInCells(ZoneType.Forest), "a sawmill one cell");

            var a = new Vector2Int(7, 7);
            ZoneMap.SetRaw(a, ZoneType.Fields);
            Assert.IsFalse(ZoneGrower.TryFindSpot(ZoneType.Fields, def, out _), "one cell of 8 m: no field (it spilled 2.5 m over each side)");
            Assert.IsFalse(ZoneGrower.HasRoomFor(ZoneType.Fields));
            Grower().Tick();
            Assert.AreEqual(0, ConstructionSite.All.Count, "no site on one cell");
            ZonePainter.Begin(ZoneType.Fields);
            try { StringAssert.Contains("2×2", ZoneToolbar.StatusText(), "the brush's line says what is missing"); }
            finally { ZonePainter.Stop(); }

            for (int i = 1; i < 4; i++) ZoneMap.SetRaw(a + new Vector2Int(i, 0), ZoneType.Fields);
            Assert.IsFalse(ZoneGrower.TryFindSpot(ZoneType.Fields, def, out _), "a row of four is no square");

            ZoneMap.SetRaw(a + new Vector2Int(1, 1), ZoneType.Fields);
            ZoneMap.SetRaw(a + new Vector2Int(2, 1), ZoneType.Fields);
            Assert.IsTrue(ZoneGrower.TryFindSpot(ZoneType.Fields, def, out Vector3 spot), "a 2 x 2 square holds one");
            Assert.AreEqual(0f, Mathf.Repeat(spot.x, ZoneMap.CellSize), 0.001f, "in the middle of the square: on the cells' corner");
            Assert.AreEqual(0f, Mathf.Repeat(spot.z, ZoneMap.CellSize), 0.001f);
            ZoneGrower.FootprintCells(spot, def, out Vector2Int first, out Vector2Int last);
            Assert.AreEqual(new Vector2Int(1, 1), last - first, "its ground takes four cells");
            for (int x = first.x; x <= last.x; x++)
                for (int y = first.y; y <= last.y; y++)
                    Assert.IsTrue(ZoneMap.Cells.TryGetValue(new Vector2Int(x, y), out ZoneType t) && t == ZoneType.Fields, $"cell {x},{y} under the field is the zone's");
            float half = def.Size.x * 0.5f;
            Assert.AreEqual(ZoneType.Fields, ZoneMap.At(spot + new Vector3(-half + 0.3f, 0f, -half + 0.3f)), "its near corner inside");
            Assert.AreEqual(ZoneType.Fields, ZoneMap.At(spot + new Vector3(half - 0.3f, 0f, half - 0.3f)), "its far corner inside");
            Assert.IsTrue(ZoneGrower.StandsIn(spot, ZoneType.Fields), "counted as the zone's");

            Grower().Tick();
            Assert.AreEqual(1, ConstructionSite.All.Count, "the square gets its field");
            Assert.AreEqual(spot.x, ConstructionSite.All[0].transform.position.x, 0.001f);
            Assert.AreEqual(spot.z, ConstructionSite.All[0].transform.position.z, 0.001f);
            ZoneGrower.Progress(ZoneType.Fields, null, out _, out _, out int have, out int sites);
            Assert.AreEqual(1, have, "the field on the corner counts for the zone");
            Assert.AreEqual(1, sites);
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator TheFirstMine_GoesFirst_OtherZonesLeaveItsOre_AndAStalledZoneSaysWhy()
        {
            GameObject hall = BuildingPlacementSystem.CreateBuilding(BuildingType.TownHall);
            hall.transform.position = new Vector3(0f, RtsUnit.GetTerrainHeight(Vector3.zero), 0f);
            hall.GetComponent<BuildingNode>().OnBuilt();
            spawned.Add(hall);
            yield return null;
            Assert.Greater(ZoneMap.Paint(new Vector3(60f, 0f, 60f), 10f, ZoneType.Mining, out _), 0);
            Assert.Greater(ZoneMap.Paint(new Vector3(60f, 0f, -60f), 10f, ZoneType.Housing, out _), 0);
            Assert.Greater(ZoneMap.Paint(new Vector3(-60f, 0f, 60f), 10f, ZoneType.Crafts, out _), 0);
            BuildingDefinition mine = BuildingData.GetDefinition(BuildingType.Mine);

            // A tester's houses took the ore down to one: the mine could not be paid, and nothing showed why
            ResourceManager.Instance.SetState(500, new[] { new KeyValuePair<int, int>(0, mine.OreCost - 1) });
            Grower().Tick();
            yield return null;
            Assert.AreEqual(0, ConstructionSite.All.Count, "the bench leaves the ore for the first mine");
            bool said = false;
            foreach (ZoneGrower.Stall s in ZoneGrower.Stalls) if (s.Zone == ZoneType.Mining) { said = true; Assert.IsFalse(string.IsNullOrEmpty(s.Why)); Assert.AreEqual(ZoneType.Mining, ZoneMap.At(s.At), "said over the zone"); }
            Assert.IsTrue(said, "the mining zone says why it stands");

            // Ore for a mine and a house, not both: the mine first
            BuildingDefinition house = BuildingData.GetDefinition(BuildingType.WorkerHouse);
            ResourceManager.Instance.SetState(500, new[] { new KeyValuePair<int, int>(0, Mathf.Max(mine.OreCost, house.OreCost)) });
            Grower().Tick();
            yield return null;
            bool mineSite = false;
            foreach (ConstructionSite s in ConstructionSite.All) if (s != null && s.Type == BuildingType.Mine) mineSite = true;
            Assert.IsTrue(mineSite, "the mine's site set out first");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AMarkedZone_GetsItsBuildings_OnFreeGround_AndThePays()
        {
            Vector3 at = new Vector3(60f, 0f, 60f);
            Assert.Greater(ZoneMap.Paint(at, 14f, ZoneType.Fields, out _), 0);
            int wood = ResourceManager.Instance.WoodCount;
            BuildingDefinition def = BuildingData.GetDefinition(BuildingType.Field);
            Assert.IsTrue(ZoneGrower.TryFindSpot(ZoneType.Fields, def, out Vector3 spot), "a free spot in the zone; cells " + ZoneMap.Count(ZoneType.Fields));
            Assert.AreEqual(ZoneType.Fields, ZoneMap.At(spot));
            Grower().Tick();
            yield return null;
            Assert.AreEqual(1, ConstructionSite.All.Count, "one field's site set out");
            ConstructionSite site = ConstructionSite.All[0];
            Assert.AreEqual(BuildingType.Field, site.Type);
            Assert.AreEqual(ZoneType.Fields, ZoneMap.At(site.transform.position), "inside the zone");
            Assert.AreEqual(wood - BuildingData.GetDefinition(BuildingType.Field).WoodCost, ResourceManager.Instance.WoodCount, "paid");
            int wanted = ZoneGrower.Wanted(ZoneType.Fields, ZoneMap.Count(ZoneType.Fields));
            for (int i = 0; i < 6; i++) { Grower().Tick(); yield return null; }
            Assert.LessOrEqual(ConstructionSite.All.Count, wanted, "no more than the zone's size calls for");
            Assert.LessOrEqual(ConstructionSite.All.Count, GameBalance.ZoneSitesAtOnce, "and a few at a time");
            foreach (ConstructionSite s in new List<ConstructionSite>(ConstructionSite.All)) s.Work(s.WorkSeconds + 1f);
            yield return null;
            Assert.AreEqual(0, ConstructionSite.All.Count, "built");
            Assert.Greater(WorkPlace.All.Count, 0, "the field works now");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AHousingZone_SpreadsItsHouses_OverTheGroundItWasGiven()
        {
            Vector3 at = new Vector3(60f, 0f, -60f);
            int cells = ZoneMap.Paint(at, 20f, ZoneType.Housing, out _);
            Assert.Greater(cells, 8);
            Assert.AreEqual(cells, ZoneGrower.Wanted(ZoneType.Housing, cells), "a house to a cell");
            ResourceManager.Instance.SetState(5000, new[] { new KeyValuePair<int, int>(0, 5000) });
            for (int i = 0; i < 8; i++)
            {
                Grower().Tick();
                yield return null;
                foreach (ConstructionSite s in new List<ConstructionSite>(ConstructionSite.All)) s.Work(s.WorkSeconds + 1f);
                yield return null;
            }
            var houses = new List<Vector3>();
            foreach (BuildingNode b in BuildingNode.Active) if (b != null && b.Type == BuildingType.WorkerHouse) houses.Add(b.transform.position);
            Assert.GreaterOrEqual(houses.Count, 6, "the zone grew");
            float near = float.MaxValue;
            for (int i = 0; i < houses.Count; i++)
                for (int j = i + 1; j < houses.Count; j++)
                {
                    Vector3 d = houses[i] - houses[j]; d.y = 0f;
                    near = Mathf.Min(near, d.magnitude);
                }
            Assert.GreaterOrEqual(near, ZoneGrower.Spacing(ZoneType.Housing) - 0.01f, "a plot apart, not packed by the hall (was 4 m)");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AField_Feeds_AutoWorkersComeWhenShort_LeaveWhenEnough()
        {
            Vector3 at = new Vector3(-60f, 0f, 60f);
            at.y = RtsUnit.GetTerrainHeight(at);
            GameObject fieldObj = BattleOfAges.Utils.ZoneBuildingBuilder.CreateField();
            fieldObj.transform.position = at;
            spawned.Add(fieldObj);
            FieldNode field = fieldObj.GetComponent<FieldNode>();
            yield return null;

            float before = ResourceManager.Instance.Food;
            field.Produce(2, 1f);
            Assert.AreEqual(before + 2f * GameBalance.FarmerFoodPerHour, ResourceManager.Instance.Food, 1e-3f, "two farmers, an hour");
            Assert.Greater(12f * GameBalance.FoodPerPersonPerDay / 24f, GameBalance.FarmerFoodPerHour * 0.9f, "a farmer feeds about a dozen");

            ResourceManager.Instance.SetFood(0.5f);
            NpcResourceGatherer auto = Worker(at + new Vector3(10f, 0f, 0f), "NPC_Farmer");
            Assert.AreEqual(GatherDirective.Auto, auto.CurrentDirective);
            Assert.IsTrue(field.WantsHands, "food is short");
            yield return Until(() => auto.CurrentState == GathererState.WorkingAtPlace, 1.5f);
            Assert.AreEqual(GathererState.WorkingAtPlace, auto.CurrentState, $"an Auto worker goes to the field; on it {field.WorkerCount}/{field.Slots}, people {WorkerRegistry.WorkerCount}");
            Assert.AreSame(field, auto.AssignedPlace);

            ResourceManager.Instance.SetFood(10000f);
            Assert.IsFalse(field.Wanted, "plenty now");
            yield return null;
            yield return null;
            Assert.IsFalse(auto.AtPlace, "and it goes back to other work");

            ResourceManager.Instance.SetFood(10000f);
            NpcResourceGatherer sent = Worker(at + new Vector3(-10f, 0f, 0f), "NPC_Sent");
            Assert.IsTrue(sent.AssignToPlace(field, true));
            yield return null;
            yield return null;
            Assert.IsTrue(sent.AtPlace, "one sent there stays, plenty or not");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator AMine_GetsAutoMinersWhenOreIsShort_NoMoreThanItsShare_TheyComeOutAtPlenty()
        {
            foreach (MineNode left in new List<MineNode>(MineNode.ActiveMines)) if (left != null) Object.Destroy(left.gameObject); // (other tests' ore counts too)
            foreach (NpcResourceGatherer left in new List<NpcResourceGatherer>(WorkerRegistry.ActiveWorkers)) if (left != null) Object.Destroy(left.gameObject); // (and their free workers would take the places)
            yield return null;
            Vector3 at = new Vector3(-90f, 0f, -60f);
            at.y = RtsUnit.GetTerrainHeight(at);
            GameObject mineObj = MineNode.CreateMinePrefab("ShortMine");
            mineObj.transform.position = at;
            spawned.Add(mineObj);
            MineNode mine = mineObj.GetComponent<MineNode>();
            ResourceManager.Instance.SetState(5000, new[] { new KeyValuePair<int, int>(0, 0) });
            yield return null;
            Assert.IsTrue(mine.OreShort);

            var people = new List<NpcResourceGatherer>();
            for (int i = 0; i < GameBalance.MineAutoMiners + 2; i++) people.Add(Worker(at + new Vector3(6f + i, 0f, 4f), "NPC_Miner_" + i));
            NpcResourceGatherer sent = Worker(at + new Vector3(4f, 0f, 8f), "NPC_SentMiner");
            sent.AssignToWorkInMine(mine);
            Time.timeScale = 4f;
            yield return Until(() => people.FindAll(p => p.IsInsideMine).Count >= GameBalance.MineAutoMiners - 1, 40f);
            Time.timeScale = 1f;
            int auto = people.FindAll(p => p.AutoMiner).Count;
            Assert.GreaterOrEqual(auto, GameBalance.MineAutoMiners - 1, "workers go down on their own");
            Assert.LessOrEqual(auto + 1, GameBalance.MineAutoMiners, "no more than a mine's share, the one sent counted");

            ResourceManager.Instance.SetState(5000, new[] { new KeyValuePair<int, int>(0, GameBalance.MineEnoughOre) });
            yield return null;
            yield return null;
            Assert.AreEqual(0, people.FindAll(p => p.IsMiner).Count, "those who went on their own come out");
            Assert.IsTrue(sent.IsMiner, "one sent stays");
            Assert.IsNull(MineNode.NearestWantingHands(at, 100f), "and no one goes while there is plenty");
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator TheHallsNextStep_SendsMinersDown_AndACraftsBenchMeltsOreUpForIt()
        {
            foreach (TownHall h in Object.FindObjectsByType<TownHall>(FindObjectsSortMode.None)) Object.Destroy(h.gameObject);
            foreach (MineNode left in new List<MineNode>(MineNode.ActiveMines)) if (left != null) Object.Destroy(left.gameObject);
            yield return null;
            Vector3 at = new Vector3(-60f, 0f, 90f);
            at.y = RtsUnit.GetTerrainHeight(at);
            GameObject hallObj = BuildingPlacementSystem.CreateBuilding(BuildingType.TownHall);
            hallObj.transform.position = at;
            spawned.Add(hallObj);
            TownHall hall = hallObj.GetComponent<TownHall>();
            hall.Level = 2;
            GameObject mineObj = MineNode.CreateMinePrefab("GoalMine");
            mineObj.transform.position = at + new Vector3(20f, 0f, 0f);
            spawned.Add(mineObj);
            MineNode mine = mineObj.GetComponent<MineNode>();
            Assert.IsTrue(ZoneMap.Paint(at + new Vector3(-20f, 0f, 0f), 8f, ZoneType.Crafts, out _) > 0);
            GameObject benchObj = Crafting.WorkbenchNode.CreateWorkbenchPrefab("GoalBench");
            benchObj.transform.position = at + new Vector3(-20f, 0f, 0f);
            spawned.Add(benchObj);
            Crafting.WorkbenchNode bench = benchObj.GetComponent<Crafting.WorkbenchNode>();
            yield return null;

            OreDemand.HallGoal(hall, out int pieces, out int tier);
            Assert.AreEqual(GameBalance.TownHallOre[3], pieces);
            Assert.AreEqual(2, tier, "hall III asks for ore II+");
            SettlementStock stock = hall.Stock;
            int plenty = (pieces - 1) * 100; // a piece short of the goal, though far over MineEnoughOre
            Assert.Greater(plenty, GameBalance.MineEnoughOre);
            stock.SetState(5000, new[] { new KeyValuePair<int, int>(0, plenty) });
            yield return null;
            Assert.IsTrue(mine.OreShort, "ore 0 enough to sit on, yet the hall's next step is short: miners go down");
            Assert.IsFalse(mine.OrePlenty);

            Assert.IsTrue(Building.ZoneWork.TrySmeltForHall(bench), "the Crafts bench melts for the hall");
            Assert.AreEqual(0, stock.GetOreTierCount(0), "all of it goes up: the hall wants more than there is");
            Assert.AreEqual(5000 - plenty / GameBalance.SmeltRatio * GameBalance.SmeltWood(1), stock.WoodCount, "burning wood");

            stock.SetState(5000, new[] { new KeyValuePair<int, int>(0, GameBalance.MineEnoughOre), new KeyValuePair<int, int>(tier, pieces) });
            yield return null;
            Assert.IsFalse(mine.OreShort, "the step covered");
            Assert.IsTrue(mine.OrePlenty);
            Assert.IsFalse(Building.ZoneWork.TrySmeltForHall(bench), "nothing to melt for");
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator AHouse_QuickensBirths_AMineFollowsTheVein()
        {
            float without = TownHall.GrowthPerHour(10);
            Vector3 at = new Vector3(80f, 0f, -60f);
            at.y = RtsUnit.GetTerrainHeight(at);
            GameObject house = BuildingPlacementSystem.CreateBuilding(BuildingType.WorkerHouse);
            house.transform.position = at;
            spawned.Add(house);
            house.GetComponent<BuildingNode>().SetType(BuildingType.WorkerHouse);
            yield return null;
            Assert.AreEqual(without + GameBalance.HouseBirthsPerHour, TownHall.GrowthPerHour(10), 1e-3f, "a house adds to the births");
            Assert.AreEqual(2f * GameBalance.HouseBirthsPerHour, TownHall.HousesShare(4), 1e-4f, "four houses twice one: the root of their count");
            Assert.AreEqual(10f * GameBalance.HouseBirthsPerHour, TownHall.HousesShare(100), 1e-4f, "a hundred, ten times");
            Assert.AreEqual(0f, TownHall.HousesShare(0));
            int workers = WorkerRegistry.WorkerCount;
            house.GetComponent<BuildingNode>().OnBuilt();
            Assert.AreEqual(workers, WorkerRegistry.WorkerCount, "and gives no worker in a campaign");

            GameObject mine = MineNode.CreateMinePrefab("VeinMine");
            mine.transform.position = at + new Vector3(30f, 0f, 0f);
            spawned.Add(mine);
            Assert.That(mine.GetComponent<MineNode>().Richness, Is.InRange(0.7f, 1.6f));
        }
    }
}
