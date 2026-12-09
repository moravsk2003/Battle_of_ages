using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.Managers;
using BattleOfAges.Player;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using BattleOfAges.CameraSystem;
using BattleOfAges.InputSystem;
using BattleOfAges.UI;

namespace BattleOfAges.SaveLoad
{
    /// <summary>
    /// Saves and loads the game: slots 1..3 and the autosave (slot 0, also F5 / F9), JSON files in
    /// persistentDataPath/saves. A load (or a new game) reloads the game scene and then applies the save: resources,
    /// armory, buildings (rebuilt by type), units (villagers rebuilt, other own units matched by name), the hero and
    /// the world changes (WorldPersistence). Autosave every 5 minutes of play.
    /// </summary>
    public static class SaveSystem
    {
        public const string GameScene = "SampleScene";
        public const string MenuScene = "MainMenu";
        public const int ManualSlots = 9;
        public const int AutoSlot = 0;
        public const float AutosaveSeconds = 300f;

        private static SaveData pending;
        private static bool newGamePending;
        /// <summary>True between NewGame and the end of ApplySetupLater (so NetSession.TakeItsPlace waits until the start squad exists).</summary>
        public static bool SetupPending { get; private set; }
        /// <summary>Autosave runs for games started from the menu (not when the scene is opened directly: editor, tests).</summary>
        public static bool AutosaveEnabled { get; private set; }
        private static float playSecondsAtLoad, sceneStartTime;

        /// <summary>Tests point this at a temporary folder so they never touch the player's saves.</summary>
        public static string FolderOverride { get; set; }
        public static string Folder => !string.IsNullOrEmpty(FolderOverride) ? FolderOverride : Path.Combine(Application.persistentDataPath, "saves");
        public static string PathOf(int slot) => Path.Combine(Folder, slot == AutoSlot ? "auto.json" : $"slot{slot}.json");
        public static string SlotName(int slot) => slot == AutoSlot ? UI.Loc.Pick("Автозбереження", "Autosave") : UI.Loc.Pick($"Слот {slot}", $"Slot {slot}");
        public static float PlaySeconds => playSecondsAtLoad + (Time.unscaledTime - sceneStartTime);
        public static bool InGame => SceneManager.GetActiveScene().name == GameScene;

        // ------------------------------------------------------------------ slots

        public static SaveMeta Meta(int slot)
        {
            var meta = new SaveMeta { Slot = slot };
            SaveData d = Read(slot);
            if (d == null) return meta;
            meta.Exists = true;
            meta.SavedAt = new DateTime(d.SavedAtTicks, DateTimeKind.Utc).ToLocalTime();
            meta.Title = d.Title ?? "";
            meta.PlaySeconds = d.PlaySeconds;
            meta.Wood = d.Wood;
            meta.Ore = d.OreTotal;
            meta.Units = d.Units.Count;
            meta.Buildings = d.Buildings.Count;
            return meta;
        }

        /// <summary>The most recently written slot (manual or auto), -1 when there is none.</summary>
        public static int LatestSlot()
        {
            int best = -1;
            DateTime when = DateTime.MinValue;
            for (int s = 0; s <= ManualSlots; s++)
            {
                string p = PathOf(s);
                if (!File.Exists(p)) continue;
                DateTime t = File.GetLastWriteTimeUtc(p);
                if (t > when) { when = t; best = s; }
            }
            return best;
        }

        public static void Delete(int slot)
        {
            try { if (File.Exists(PathOf(slot))) File.Delete(PathOf(slot)); }
            catch (Exception e) { Debug.LogWarning("[Save] delete failed: " + e.Message); }
        }

        private static SaveData Read(int slot)
        {
            try
            {
                string p = PathOf(slot);
                return File.Exists(p) ? JsonUtility.FromJson<SaveData>(File.ReadAllText(p)) : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Save] slot {slot} unreadable: {e.Message}");
                return null;
            }
        }

        // ------------------------------------------------------------------ save

        /// <summary>Brings a save of an older version to the current shape (nothing lost: WorldStateTests).</summary>
        public static void Migrate(SaveData d)
        {
            if (d.Version < 2)
            {
                d.KingdomStates.Clear();
                foreach (KingdomSave old in d.Kingdoms) d.KingdomStates.Add(KingdomState.FromOldSave(old));
                d.Kingdoms.Clear();
            }
            if (d.Version < 3) MoveRanksForCaptain(d);
            d.Version = SaveData.CurrentVersion;
        }

        /// <summary>
        /// Version 3 put the captain between the knight and the general: every rank saved as 3 (the general) is 4 now. Units,
        /// kingdoms (heroes, garrisons, armies) and the target priorities' cells.
        /// </summary>
        private static void MoveRanksForCaptain(SaveData d)
        {
            int Up(int rank) => rank >= 3 ? rank + 1 : rank;
            void UpAll(List<UnitState> units) { if (units != null) foreach (UnitState u in units) if (u != null) u.Rank = Up(u.Rank); }
            if (d.Units != null) foreach (UnitSave u in d.Units) if (u != null) u.Rank = Up(u.Rank);
            if (d.KingdomStates != null)
                foreach (KingdomState k in d.KingdomStates)
                {
                    if (k == null) continue;
                    if (k.Hero?.Unit != null) k.Hero.Unit.Rank = Up(k.Hero.Unit.Rank);
                    if (k.Settlements != null) foreach (SettlementState s in k.Settlements) UpAll(s?.Garrison?.Units);
                    if (k.Armies != null) foreach (ArmyState a in k.Armies) UpAll(a?.Units);
                }
            if (!string.IsNullOrEmpty(d.TargetPriorities))
            {
                PriorityTable t = PriorityTable.FromJson(d.TargetPriorities);
                foreach (PriorityTable.Cell c in t.Cells) c.Rank = Up(c.Rank);
                d.TargetPriorities = JsonUtility.ToJson(t);
            }
        }

        /// <summary>Saves to the slot. title: the player's name for it; null keeps the one the slot has.</summary>
        public static bool Save(int slot, string title = null)
        {
            if (!InGame) return false;
            if (Net.NetSession.IsGuest) // a game with others is saved on its host (§14.1)
            {
                if (slot != AutoSlot) StrategyHud.Notify("Цю гру зберігає хост");
                return false;
            }
            try
            {
                SaveData d = Capture();
                d.Title = slot == AutoSlot ? "" : title != null ? title.Trim() : Meta(slot).Title;
                Directory.CreateDirectory(Folder);
                string tmp = PathOf(slot) + ".tmp";
                File.WriteAllText(tmp, JsonUtility.ToJson(d));
                if (File.Exists(PathOf(slot))) File.Delete(PathOf(slot));
                File.Move(tmp, PathOf(slot));
                UiSound.Play(UiSound.Kind.Success);
                StrategyHud.Notify(slot == AutoSlot ? "Гру збережено (авто)" : $"Гру збережено: {SlotName(slot)}");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[Save] failed: " + e);
                UiSound.Play(UiSound.Kind.Error);
                StrategyHud.Notify("Не вдалося зберегти гру");
                return false;
            }
        }

        public static SaveData Capture()
        {
            var d = new SaveData { SavedAtTicks = DateTime.UtcNow.Ticks, PlaySeconds = PlaySeconds, GameHours = WorldClock.GameHours, WorldSeed = World.WorldSettings.Seed, WorldSize = World.WorldSettings.Size, BanditNextRaid = AI.BanditRaids.NextRaidHour, BanditRaids = AI.BanditRaids.RaidCount };

            d.Zones = World.ZoneMap.Save();
            d.LaborLimits = Building.SettlementLabor.Save();
            ResourceManager res = ResourceManager.Instance;
            if (res != null)
            {
                d.Wood = res.Main.WoodCount;
                d.Food = res.Main.Food;
                foreach (var p in res.Main.OreTiers()) d.Ore.Add(new TierCount(p.Key, p.Value));
            }
            foreach (Caravan c in Caravan.All)
                if (c != null && c.To != null) d.Caravans.Add(new CaravanSave { Position = c.transform.position, To = c.To.transform.position, Good = (int)c.Good, Amount = c.Amount });
            d.Armory.AddRange(Armory.Instance.Items);

            // Player
            PlayerCombatController player = Managers.GameContext.PlayerCombat;
            if (player != null)
            {
                d.Player.Position = player.transform.position;
                d.Player.Yaw = player.transform.eulerAngles.y;
                FirstPersonController look = player.GetComponent<FirstPersonController>();
                if (look != null) d.Player.Pitch = look.Pitch;
                HealthComponent hp = player.GetComponent<HealthComponent>();
                d.Player.Health = hp != null ? hp.CurrentHealth : 0;
                d.Player.Gear = player.Gear.SlotsCopy();
                HeroProgress hero = player.GetComponent<HeroProgress>();
                if (hero != null)
                {
                    d.Player.Level = hero.Level; d.Player.Xp = hero.Xp;
                    d.Player.AttributePoints = hero.AttributePoints; d.Player.SkillPoints = hero.SkillPoints;
                    d.Player.StrengthPoints = hero.StrengthPoints; d.Player.HealthPoints = hero.HealthPoints; d.Player.Class = (int)hero.Class;
                }
                HeroArtifacts bag = player.GetComponent<HeroArtifacts>();
                if (bag != null)
                {
                    foreach (ArtifactType a in bag.Held) d.Player.Artifacts.Add((int)a);
                    foreach (ArtifactType a in bag.Shards) d.Player.Shards.Add((int)a);
                    d.Player.StartArtifactChosen = bag.StartChosen;
                }
                foreach (ArtifactPickup p in ArtifactPickup.Active)
                    if (!p.Remote) // (one shown for another machine is in that machine's game)
                        d.Pickups.Add(new ArtifactSave { Type = (int)p.Type, Shard = p.IsShard, Position = p.transform.position, OwnedByPlayer = p.Owner != null });
                d.WorldEpoch = CentralEmpire.WorldEpoch;
                d.EmpireConquests = CentralEmpire.Conquests;
                d.EpochByConquest = CentralEmpire.EpochByConquest;
                d.WallLevel = Fortifications.Level;
                d.TargetPriorities = TargetPriorities.SaveJson();
                d.Diplomacy = AI.Diplomacy.SaveJson();
                d.KingdomsFounded = true;
                if (AI.KingdomRealm.Active) d.KingdomStates.AddRange(AI.KingdomRealm.AllStates()); // a campaign: the far ones too
                else foreach (AI.NpcKingdom k in AI.NpcKingdom.All) if (k != null) d.KingdomStates.Add(k.ToState());
                d.NextEntityId = WorldIds.Next;
                d.Guests.AddRange(Net.GuestBook.All);
                HeroSkills skills = player.GetComponent<HeroSkills>();
                if (skills != null)
                {
                    d.Player.RegenStart = skills.RegenStart; d.Player.RegenMaxPoints = skills.RegenMaxPoints; d.Player.RegenCurrentPoints = skills.RegenCurrentPoints;
                    d.Player.HealLevel = skills.HealLevel; d.Player.LongShot = skills.LongShot; d.Player.FireFan = skills.FireFan; d.Player.DashLevel = skills.DashLevel;
                    d.Player.PierceLevel = skills.PiercingArrow ? 1 : 0; d.Player.Meteor = skills.Meteor; d.Player.CriticalHit = skills.CriticalHit;
                }
            }
            GameModeManager modes = Managers.GameContext.Modes;
            if (modes != null) d.Player.Mode = (int)modes.CurrentMode;
            var mapCam = Managers.GameContext.MapCamera;
            if (mapCam != null) { d.Player.HasMapCamera = true; d.Player.MapCameraPosition = mapCam.transform.position; }

            // Buildings (index = their place in the list, units refer to it)
            var buildings = new List<BuildingNode>();
            foreach (BuildingNode b in BuildingNode.Active)
            {
                if (b == null || BuildGhost.Is(b)) continue;
                buildings.Add(b);
                var s = new BuildingSave { Type = (int)b.Type, Name = b.name, Position = b.transform.position, Yaw = b.transform.eulerAngles.y, SceneKey = b.SceneKey };
                ConstructionSite site = b.GetComponent<ConstructionSite>();
                if (site != null) { s.UnderConstruction = true; s.ConstructionProgress = site.Progress; }
                HealthComponent hp = b.GetComponent<HealthComponent>();
                s.Health = hp != null ? hp.CurrentHealth : 0;
                MineNode mine = b.GetComponent<MineNode>();
                if (mine != null) foreach (var p in mine.OreStock()) s.MineOre.Add(new TierCount(p.Key, p.Value));
                TownHall hall = b.GetComponent<TownHall>();
                if (hall != null)
                {
                    s.Level = hall.Level;
                    if (hall.HasOwnStock)
                    {
                        s.OwnStock = true;
                        s.StockWood = hall.Stock.WoodCount;
                        s.StockFood = hall.Stock.Food;
                        foreach (var p in hall.Stock.OreTiers()) s.StockOre.Add(new TierCount(p.Key, p.Value));
                    }
                }
                WallSegment wall = b.GetComponent<WallSegment>();
                if (wall != null) s.OreTier = wall.OreTier;
                WorkbenchNode bench = b.GetComponent<WorkbenchNode>();
                if (bench != null)
                {
                    foreach (CraftingTask t in bench.Queue.Queue) s.Queue.Add(new TaskSave { Type = (int)t.Type, Level = t.Level, Progress = t.ProgressSeconds, Smelt = t.SmeltTier + 1, SmeltCount = t.SmeltCount });
                    s.BenchWorkers = bench.AssignedWorkerCount;
                }
                d.Buildings.Add(s);
            }

            // Own units
            foreach (RtsUnit u in UnityEngine.Object.FindObjectsByType<RtsUnit>(FindObjectsSortMode.None))
            {
                if (u == null || u.GetComponent<FirstPersonController>() != null) continue;
                HealthComponent hp = u.GetComponent<HealthComponent>();
                if (hp != null && hp.MaxHealth > 0 && !hp.IsAlive) continue;
                NpcResourceGatherer g = u.GetComponent<NpcResourceGatherer>();
                Equipment gear = u.GetComponent<Equipment>();
                UnitProgress progress = u.GetComponent<UnitProgress>();
                var s = new UnitSave
                {
                    Name = u.name,
                    Villager = IsVillager(u),
                    Position = u.transform.position,
                    Yaw = u.transform.eulerAngles.y,
                    Health = hp != null ? hp.CurrentHealth : 0,
                    Gear = gear != null ? gear.SlotsCopy() : new Item[6],
                    Directive = g != null ? (int)g.CurrentDirective : 0,
                    Rank = progress != null ? (int)progress.Rank : -1,
                    BattleXp = progress != null ? progress.BattleXp : 0
                };
                if (g != null && g.IsInsideMine && g.AssignedMine != null)
                    s.InsideMine = buildings.FindIndex(b => b.gameObject == g.AssignedMine.gameObject);
                for (int i = 0; i < buildings.Count; i++)
                {
                    WorkbenchNode bench = buildings[i].GetComponent<WorkbenchNode>();
                    if (bench != null && ContainsUnit(bench.Workers, u)) s.AtBench = i;
                }
                d.Units.Add(s);
            }

            d.World = WorldPersistence.Capture();
            return d;
        }

        private static bool ContainsUnit(IReadOnlyList<RtsUnit> list, RtsUnit u)
        {
            foreach (RtsUnit x in list) if (x == u) return true;
            return false;
        }

        // ------------------------------------------------------------------ load / new game

        /// <summary>A slot's save, read but not started (a lobby is opened from it); null if there is none.</summary>
        public static SaveData ReadSlot(int slot) => Read(slot);

        public static bool Load(int slot)
        {
            SaveData d = Read(slot);
            if (d == null) return false;
            Net.NetSession.Stop(); // a game loaded here is a game of its own
            Net.GuestBook.Load(d.Guests);
            LoadFrom(d);
            return true;
        }

        /// <summary>Starts this save's game: from a slot, or a guest's own, come back from its host.</summary>
        public static bool LoadFrom(SaveData d)
        {
            pending = d;
            newGamePending = false;
            SetupPending = false;
            AutosaveEnabled = true;
            WorldPersistence.Suspended = true;
            WorldPersistence.Load(d.World);
            Time.timeScale = 1f;
            SceneManager.LoadScene(GameScene);
            return true;
        }

        /// <summary>The choices of the campaign being started (applied to the hero once the scene is in).</summary>
        private static CampaignSetup startingSetup;

        public static void NewGame() => NewGame(null);

        /// <summary>A new campaign with these choices (the setup screen; null: a random world with the defaults).</summary>
        public static void NewGame(CampaignSetup setup)
        {
            WorldIds.Reset(1);
            if (!Net.NetSession.Active) Net.GuestBook.Clear(); // (a lobby's game keeps the guests it was started with)
            setup = setup ?? new CampaignSetup();
            startingSetup = setup;
            pending = null;
            AI.KingdomRealm.Clear(); // not the last campaign's heroes
            World.ZoneMap.Clear();
            Building.SettlementLabor.Clear();
            newGamePending = true;
            SetupPending = true;
            World.WorldSettings.Set(setup.SeedOrRandom(), setup.Size); // a world of its own (§5.1)
            GameBalance.CampaignHeroes = setup.Heroes;
            GameBalance.CampaignKingShare = setup.KingShare;
            AutosaveEnabled = true;
            WorldPersistence.Suspended = true;
            WorldPersistence.Clear();
            Fortifications.Level = 1;
            TargetPriorities.LoadJson("");
            AI.Diplomacy.Reset(neutral: true); // a new game: everyone at peace with no treaties (§22.12)
            Time.timeScale = 1f;
            SceneManager.LoadScene(GameScene);
        }

        public static void ToMainMenu()
        {
            Net.NetSession.EndForAll(); // the host leaving a game on: over for everyone, with an autosave (§14.4)
            Net.NetSession.Stop();
            pending = null;
            SetupPending = false;
            DemonMode.SetActive(false, null);
            AI.KingdomRealm.Clear();
            WorldPersistence.Suspended = true;
            Time.timeScale = 1f;
            SceneManager.LoadScene(MenuScene);
        }

        // Called by SaveRunner when the game scene has loaded (before any Start).
        internal static void OnGameSceneLoaded(MonoBehaviour runner, Scene scene)
        {
            // Buildings that come with the scene get a key (name + place) before anything moves them
            foreach (BuildingNode b in BuildingNode.Active)
                if (b != null && !BuildGhost.Is(b))
                    b.SceneKey = b.name + "@" + Vector3Int.RoundToInt(b.transform.position);
            WorldPersistence.Suspended = false;
            sceneStartTime = Time.unscaledTime;
            if (pending != null) World.WorldSettings.Set(pending.WorldSeed, pending.WorldSize); // the saved world
            else if (!newGamePending)
            {
                World.WorldSettings.Set(0, 0f); // the scene opened directly (editor, tests): the fixed world
                AI.Diplomacy.Reset(neutral: false); // and its old rules: everyone at war (§22.12 is a new game's)
            }
            var roots = new List<Transform>();
            foreach (GameObject g in scene.GetRootGameObjects()) roots.Add(g.transform); // (the runner lives in DontDestroyOnLoad)
            World.WorldSettings.Reground(roots); // the scene's own trees, rocks and people onto this world's ground
            if (pending != null)
            {
                playSecondsAtLoad = pending.PlaySeconds;
                WorldClock.GameHours = pending.GameHours;
                AI.BanditRaids.RaidCount = pending.BanditRaids;
                AI.BanditRaids.NextRaidHour = pending.BanditNextRaid > 0.0 ? pending.BanditNextRaid : pending.GameHours + GameBalance.BanditFirstRaidHours;
                runner.StartCoroutine(ApplyWhenReady(pending));
                pending = null;
                return;
            }
            playSecondsAtLoad = 0f;
            bool found = newGamePending || !Application.isBatchMode; // (batch test runs open the scene for other things)
            if (!newGamePending) WorldPersistence.Clear(); // the scene was opened directly (editor, tests)
            if (newGamePending && ResourceManager.Instance != null) ResourceManager.Instance.ResetToInitial();
            WorldClock.GameHours = 0.0; // a new campaign (or the scene opened directly): day 1, morning
            AI.BanditRaids.Reset();
            if (newGamePending && startingSetup != null) { runner.StartCoroutine(ApplySetupLater(startingSetup)); startingSetup = null; }
            else SetupPending = false;
            newGamePending = false;
            runner.StartCoroutine(RegisterSceneTreesLater());
            if (found) runner.StartCoroutine(FoundKingdomsLater());
        }

        /// <summary>The hero's class and starting artifact chosen before the game (once the hero is in place).</summary>
        private static IEnumerator ApplySetupLater(CampaignSetup setup)
        {
            yield return null;
            try
            {
                GameObject player = Managers.GameContext.Player;
                if (player == null) yield break;
                if (setup.Class != HeroClass.None)
                {
                    player.GetComponent<HeroProgress>()?.ChooseClass(setup.Class);
                    Crafting.StartingKits.GiveClassWeapon(player.GetComponent<Crafting.Equipment>(), setup.Class);
                }
                if (setup.HasArtifact) player.GetComponent<HeroArtifacts>()?.ChooseStart(setup.Artifact);
                if (DemonMode.Active && player.TryGetComponent(out HealthComponent demonHp)) demonHp.InitializeHealth(demonHp.MaxHealth);
                SpawnPlayerStartSquad(player, World.WorldSettings.Seed);
            }
            finally { SetupPending = false; }
        }

        private static void SpawnPlayerStartSquad(GameObject player, int seed)
        {
            foreach (RtsUnit u in UnityEngine.Object.FindObjectsByType<RtsUnit>(FindObjectsSortMode.None))
            {
                if (u == null || u.GetComponent<FirstPersonController>() != null) continue;
                u.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(u.gameObject);
            }
            if (DemonMode.Active)
            {
                // Stateless Demon hero (§9.1.1): no starting units, no settlement/camp buildings
                foreach (BuildingNode b in new List<BuildingNode>(BuildingNode.Active))
                {
                    if (b == null || BuildGhost.Is(b)) continue;
                    b.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(b.gameObject);
                }
                return;
            }
            var rng = new System.Random(seed ^ 0x504C);
            HeroArtifacts bag = player.GetComponent<HeroArtifacts>();
            bool multi = !CentralEmpire.Active && bag != null && bag.Has(ArtifactType.Multiclass);
            float factor = CentralEmpire.Active ? GameBalance.EmpireStartSquadFactor : multi ? GameBalance.MulticlassStartSquadFactor : 1f;
            int minU = multi ? GameBalance.MulticlassStartPeopleMin : -1;
            int maxU = multi ? GameBalance.MulticlassStartPeopleMax : -1;
            List<UnitRank> squad = AI.NpcKingdom.RandomStartSquad(rng, factor, minU, maxU); // empire: ×1.5; multiclass: −15% and 3..5 (§9.1.1)
            Vector3 center = player.transform.position;
            int warriorsMade = 0;
            for (int i = 0; i < squad.Count; i++)
            {
                float angle = (float)rng.NextDouble() * Mathf.PI * 2f;
                float radius = 10f + (float)rng.NextDouble() * 6f;
                Vector3 pos = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                pos.y = RtsUnit.GetTerrainHeight(pos);
                UnitRank rank = squad[i];
                GameObject go = BuildingNode.CreateWorkerNpc(pos, BuildingNode.NextVillagerName());
                Equipment gear = go.GetComponent<Equipment>() ?? go.AddComponent<Equipment>();
                Item[] kit = AI.UnitStats.Kit(rank, 1);
                if (rank == UnitRank.Warrior && GameBalance.KingdomArcherEvery > 0 && ++warriorsMade % GameBalance.KingdomArcherEvery == 0)
                    kit = AI.UnitStats.ArcherKit(kit);
                gear.LoadSlots(kit);
                UnitProgress.Setup(go, rank);
                HealthComponent hp = go.GetComponent<HealthComponent>();
                if (hp != null) hp.InitializeHealth(hp.MaxHealth);
                BattleOfAges.Utils.RankModel rm = go.GetComponent<BattleOfAges.Utils.RankModel>() ?? go.AddComponent<BattleOfAges.Utils.RankModel>();
                rm.Sync();
                CentralEmpire.ApplyTo(go);
            }
        }

        private static IEnumerator FoundKingdomsLater()
        {
            yield return null; // the player is in place
            if (Net.NetSession.IsGuest) yield break; // a guest's world has the host's kingdoms, not its own
            if (AI.NpcKingdom.All.Count == 0 && AI.KingdomRealm.Far.Count == 0) FoundKingdoms();
        }

        /// <summary>The NPC kings of a new game around the player (docs/GAME_DESIGN.md §12, M0).</summary>
        private static void FoundKingdoms()
        {
            if (AI.KingdomRealm.Active) { AI.KingdomRealm.FoundCampaign(); return; } // a campaign: the heroes on their sites (M1)
            GameObject player = Managers.GameContext.Player;
            AI.NpcKingdom.FoundAround(player != null ? player.transform.position : Vector3.zero);
        }

        private static IEnumerator RegisterSceneTreesLater()
        {
            yield return null;
            WorldPersistence.RegisterSceneTrees();
        }

        private static IEnumerator ApplyWhenReady(SaveData d)
        {
            yield return null; // every Start has run (starting kits, singletons)
            yield return null;
            float applyFrom = Time.realtimeSinceStartup;
            try { Apply(d); }
            catch (Exception e) { Debug.LogError("[Save] load failed: " + e); }
            WorldPersistence.RegisterSceneTrees();
            Debug.Log($"[Net timing] {Time.realtimeSinceStartup:0.00}: the save applied in {(Time.realtimeSinceStartup - applyFrom) * 1000f:0} ms");
            StrategyHud.Notify("Гру завантажено");
        }

        private static void Apply(SaveData d)
        {
            if (ResourceManager.Instance != null)
            {
                var ore = new List<KeyValuePair<int, int>>();
                foreach (TierCount t in d.Ore) ore.Add(new KeyValuePair<int, int>(t.Tier, t.Count));
                ResourceManager.Instance.Main.SetState(d.Wood, ore);
                ResourceManager.Instance.Main.SetFood(d.Food >= 0f ? d.Food : GameBalance.FoodStart);
                World.ZoneMap.Load(d.Zones);
                Building.SettlementLabor.Load(d.LaborLimits);
            }
            Armory.Instance.Clear();
            foreach (Item i in d.Armory) Armory.Instance.Add(i);

            // Buildings: the scene's own keep their objects (only their state is restored; those missing from the save
            // were destroyed), the ones built during play are rebuilt by type
            var sceneBuildings = new Dictionary<string, BuildingNode>();
            foreach (BuildingNode b in new List<BuildingNode>(BuildingNode.Active))
            {
                if (b == null || BuildGhost.Is(b)) continue;
                if (!string.IsNullOrEmpty(b.SceneKey) && !sceneBuildings.ContainsKey(b.SceneKey)) sceneBuildings[b.SceneKey] = b;
                else { b.gameObject.SetActive(false); UnityEngine.Object.Destroy(b.gameObject); }
            }
            var kept = new HashSet<string>();
            var built = new List<GameObject>();
            foreach (BuildingSave s in d.Buildings)
            {
                GameObject go;
                if (!string.IsNullOrEmpty(s.SceneKey) && sceneBuildings.TryGetValue(s.SceneKey, out BuildingNode own))
                {
                    go = own.gameObject;
                    kept.Add(s.SceneKey);
                    // A returning guest's starting buildings were moved to its site via MoveBase; restore them there too
                    go.transform.SetPositionAndRotation(s.Position, Quaternion.Euler(0f, s.Yaw, 0f));
                }
                else
                {
                    go = BuildingPlacementSystem.CreateBuilding((BuildingType)s.Type);
                    if (go != null && !string.IsNullOrEmpty(s.Name)) go.name = s.Name;
                    if (go != null) go.transform.SetPositionAndRotation(s.Position, Quaternion.Euler(0f, s.Yaw, 0f));
                }
                built.Add(go);
                if (go == null) continue;
                HealthComponent hp = go.GetComponent<HealthComponent>();
                if (hp != null)
                {
                    WallSegment wall = go.GetComponent<WallSegment>();
                    if (wall != null) wall.OreTier = s.OreTier;
                    if (!kept.Contains(s.SceneKey ?? "")) hp.InitializeHealth(wall != null ? WallSegment.MaxHealthFor((BuildingType)s.Type, s.OreTier) : BuildingData.GetDefinition((BuildingType)s.Type).MaxHealth);
                    if (s.Health > 0) hp.SetCurrentHealth(s.Health);
                }
                if (s.UnderConstruction) ConstructionSite.Begin(go, (BuildingType)s.Type, s.ConstructionProgress);
                TownHall hall = go.GetComponent<TownHall>();
                if (hall != null && s.Level > 0) hall.Level = s.Level;
                if (hall != null && s.OwnStock)
                {
                    var ownOre = new List<KeyValuePair<int, int>>();
                    foreach (TierCount t in s.StockOre) ownOre.Add(new KeyValuePair<int, int>(t.Tier, t.Count));
                    hall.AdoptStock(s.StockWood, s.StockFood, ownOre);
                }
                MineNode mine = go.GetComponent<MineNode>();
                if (mine != null)
                {
                    var stock = new List<KeyValuePair<int, int>>();
                    foreach (TierCount t in s.MineOre) stock.Add(new KeyValuePair<int, int>(t.Tier, t.Count));
                    mine.SetOreStock(stock);
                }
                WorkbenchNode bench = go.GetComponent<WorkbenchNode>();
                if (bench != null)
                {
                    var tasks = new List<(ItemType, int, float, int, int)>();
                    foreach (TaskSave t in s.Queue) tasks.Add(((ItemType)t.Type, t.Level, t.Progress, t.Smelt - 1, t.SmeltCount));
                    bench.LoadQueue(tasks);
                }
            }
            foreach (var pair in sceneBuildings)
                if (!kept.Contains(pair.Key) && pair.Value != null) { pair.Value.gameObject.SetActive(false); UnityEngine.Object.Destroy(pair.Value.gameObject); }
            WallPier.Resync(); // (a scene wall set where the save has it, e.g. a returning guest's at its site: its piers follow)

            // Units: villagers are rebuilt, the rest are the scene's own units (dead ones are removed)
            var savedNames = new HashSet<string>();
            foreach (UnitSave s in d.Units) savedNames.Add(s.Name);
            foreach (RtsUnit u in UnityEngine.Object.FindObjectsByType<RtsUnit>(FindObjectsSortMode.None))
            {
                if (u == null || u.GetComponent<FirstPersonController>() != null) continue;
                if (IsVillager(u) || !savedNames.Contains(u.name)) { u.gameObject.SetActive(false); UnityEngine.Object.Destroy(u.gameObject); }
            }
            foreach (UnitSave s in d.Units)
            {
                GameObject go = s.Villager ? BuildingNode.CreateWorkerNpc(s.Position, s.Name) : FindUnit(s.Name);
                if (go == null) continue;
                Place(go, s.Position, s.Yaw);
                ApplyGear(go, s.Gear);
                if (s.Rank >= 0) UnitProgress.Restore(go, (UnitRank)s.Rank, s.BattleXp);
                HealthComponent hp = go.GetComponent<HealthComponent>();
                if (hp != null && s.Health > 0) hp.SetCurrentHealth(s.Health);
                NpcResourceGatherer g = go.GetComponent<NpcResourceGatherer>();
                if (g != null)
                {
                    g.SetGatherDirective((GatherDirective)s.Directive);
                    if (s.InsideMine >= 0 && s.InsideMine < built.Count && built[s.InsideMine] != null)
                        g.EnterMineNow(built[s.InsideMine].GetComponent<MineNode>());
                }
                if (s.AtBench >= 0 && s.AtBench < built.Count && built[s.AtBench] != null)
                {
                    WorkbenchNode bench = built[s.AtBench].GetComponent<WorkbenchNode>();
                    RtsUnit unit = go.GetComponent<RtsUnit>();
                    if (bench != null && unit != null) bench.AssignWorker(unit);
                }
            }

            // The hero
            PlayerCombatController player = Managers.GameContext.PlayerCombat;
            if (player != null)
            {
                Place(player.gameObject, d.Player.Position, d.Player.Yaw);
                FirstPersonController look = player.GetComponent<FirstPersonController>();
                if (look != null) look.Pitch = d.Player.Pitch;
                player.Gear.LoadSlots(d.Player.Gear);
                HeroProgress hero = player.GetComponent<HeroProgress>();
                if (hero != null) hero.Restore(d.Player.Level, d.Player.Xp, d.Player.AttributePoints, d.Player.SkillPoints, d.Player.StrengthPoints, d.Player.HealthPoints, (HeroClass)d.Player.Class);
                HeroSkills skills = player.GetComponent<HeroSkills>();
                if (skills != null) skills.Restore(d.Player.RegenStart, d.Player.RegenMaxPoints, d.Player.RegenCurrentPoints, d.Player.HealLevel, d.Player.LongShot, d.Player.FireFan, d.Player.DashLevel,
                                                   d.Player.PierceLevel, d.Player.Meteor, d.Player.CriticalHit);
                player.GetComponent<HeroArtifacts>()?.Restore(d.Player.Artifacts, d.Player.Shards, d.Player.StartArtifactChosen);
                CentralEmpire.WorldEpoch = d.WorldEpoch;
                CentralEmpire.Conquests = d.EmpireConquests;
                CentralEmpire.EpochByConquest = d.EpochByConquest;
                Fortifications.Level = d.WallLevel;
                TargetPriorities.LoadJson(d.TargetPriorities);
                AI.Diplomacy.LoadJson(d.Diplomacy);
                foreach (Caravan c in new List<Caravan>(Caravan.All)) if (c != null) { c.gameObject.SetActive(false); UnityEngine.Object.Destroy(c.gameObject); }
                foreach (CaravanSave c in d.Caravans) Caravan.Create(c.Position, null, TownHall.Nearest(c.To), (CaravanGood)c.Good, c.Amount);
                foreach (ArtifactPickup p in new List<ArtifactPickup>(ArtifactPickup.Active)) if (!p.Remote) UnityEngine.Object.Destroy(p.gameObject);
                foreach (ArtifactSave a in d.Pickups)
                    ArtifactPickup.Spawn((ArtifactType)a.Type, a.Position, a.Shard, a.OwnedByPlayer ? player.GetComponent<HeroSuccession>() : null);
                HealthComponent hp = player.GetComponent<HealthComponent>();
                if (hp != null && d.Player.Health > 0) hp.SetCurrentHealth(d.Player.Health);
            }
            AI.NpcKingdom.RemoveAll();
            WorldIds.Reset(d.NextEntityId);
            Migrate(d);
            if (d.KingdomsFounded && AI.KingdomRealm.Active) AI.KingdomRealm.Load(d.KingdomStates); // near ones real, the rest as data
            else if (d.KingdomsFounded) foreach (KingdomState k in d.KingdomStates) AI.NpcKingdom.FromState(k);
            else FoundKingdoms(); // a save from before the NPC kings
            var mapCam = Managers.GameContext.MapCamera;
            if (mapCam != null && d.Player.HasMapCamera) mapCam.transform.position = d.Player.MapCameraPosition;
            GameModeManager modes = Managers.GameContext.Modes;
            if (modes != null) modes.SetGameMode((GameMode)d.Player.Mode);
        }

        /// <summary>Villagers are rebuilt on load (CreateWorkerNpc makes them); other own units are scene units matched by name.</summary>
        private static bool IsVillager(RtsUnit u) => u.IsVillager;

        private static GameObject FindUnit(string name)
        {
            foreach (RtsUnit u in UnityEngine.Object.FindObjectsByType<RtsUnit>(FindObjectsSortMode.None))
                if (u != null && u.name == name && u.gameObject.activeInHierarchy) return u.gameObject;
            return null;
        }

        private static void Place(GameObject go, Vector3 pos, float yaw)
        {
            CharacterController cc = go.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
            if (cc != null) cc.enabled = true;
            RtsUnit unit = go.GetComponent<RtsUnit>();
            if (unit != null && go.GetComponent<FirstPersonController>() == null) unit.IssueMoveCommand(pos);
        }

        private static void ApplyGear(GameObject go, Item[] gear)
        {
            if (gear == null) return;
            Equipment e = go.GetComponent<Equipment>();
            if (e == null) e = go.AddComponent<Equipment>();
            e.LoadSlots(gear);
        }
    }

    /// <summary>Keeps the save system ticking: applies a pending load, autosaves, F5 quick save / F9 quick load.</summary>
    public sealed class SaveRunner : MonoBehaviour
    {
        private float autosaveTimer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Boot()
        {
            var go = new GameObject("SaveRunner");
            DontDestroyOnLoad(go);
            go.AddComponent<SaveRunner>();
        }

        private void Awake() => SceneManager.sceneLoaded += OnSceneLoaded;
        private void OnDestroy() => SceneManager.sceneLoaded -= OnSceneLoaded;

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            autosaveTimer = SaveSystem.AutosaveSeconds;
            if (scene.name == SaveSystem.GameScene) SaveSystem.OnGameSceneLoaded(this, scene);
            else WorldPersistence.Suspended = false;
        }

        private void Update()
        {
            if (!SaveSystem.InGame) return;
            if (Time.timeScale > 0f && SaveSystem.AutosaveEnabled)
            {
                autosaveTimer -= Time.unscaledDeltaTime;
                if (autosaveTimer <= 0f) { autosaveTimer = SaveSystem.AutosaveSeconds; SaveSystem.Save(SaveSystem.AutoSlot); }
            }
            if (UniversalInput.IsKeyDown(KeyCode.F5)) SaveSystem.Save(SaveSystem.AutoSlot);
            if (UniversalInput.IsKeyDown(KeyCode.F9) && File.Exists(SaveSystem.PathOf(SaveSystem.AutoSlot))) SaveSystem.Load(SaveSystem.AutoSlot);
        }
    }
}
