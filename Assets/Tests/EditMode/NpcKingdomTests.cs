using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.RTS;

namespace BattleOfAges.Tests
{
    /// <summary>NPC kings (docs/GAME_DESIGN.md §12, M0): economy, the king's death, raids, the fall, saves.</summary>
    public class NpcKingdomTests
    {
        private readonly List<GameObject> extra = new List<GameObject>();

        [SetUp]
        public void SetUp() { UnitSpatialGrid.Clear(); Random.InitState(7); }

        [TearDown]
        public void TearDown()
        {
            NpcKingdom.RemoveAll();
            foreach (GameObject go in extra) if (go != null) Object.DestroyImmediate(go);
            extra.Clear();
            foreach (HostileMobAI m in Object.FindObjectsByType<HostileMobAI>(FindObjectsSortMode.None)) Object.DestroyImmediate(m.gameObject); // deserters
            UnitSpatialGrid.Clear();
        }

        private static int Rank(HostileMobAI m) => (int)m.GetComponent<UnitProgress>().Rank;

        [Test]
        public void Economy_PeopleWork_HallCostsAndCaps()
        {
            var e = new KingdomEconomy();
            Assert.AreEqual(6, e.Cap, "no hall: the player's cap without a hall");
            e.Tick(2f, 5, 5);
            Assert.AreEqual(5 * 2 * GameBalance.KingdomWoodPerWorkerHour, e.Wood, 1e-3);
            Assert.AreEqual(5 * 2 * GameBalance.KingdomOrePerWorkerHour, e.Ore, 1e-3);
            Assert.IsTrue(e.TryUpgrade(), "hall I: 20 wood, 5 ore");
            Assert.AreEqual(1, e.HallLevel);
            Assert.AreEqual(15, e.Cap);
            Assert.IsFalse(e.TryUpgrade(), "hall II needs 60 wood and 10 ore");
            Assert.AreEqual(0, e.Tick(10f, 0, 15), "no births over the cap");
        }

        [Test]
        public void Found_KingIsAGeneralHero_WithPeople()
        {
            NpcKingdom k = NpcKingdom.Found(new Vector3(100f, 0f, 0f), "Test", 5, GameBalance.KingdomStartWood, HeroClass.Tank);
            Assert.AreEqual(5, k.Population);
            Assert.IsNotNull(k.King);
            Assert.AreEqual((int)UnitRank.General, Rank(k.King));
            Assert.AreEqual(UnitRanks.Health(UnitRank.General, hero: true), k.King.GetComponent<Equipment>().BaseHealth, "x2 base, as the player's hero");
            Assert.AreEqual(HeroClass.Tank, k.King.GetComponent<HeroProgress>().Class);
            Assert.AreEqual(0, k.Economy.HallLevel);
            k.Think();
            Assert.AreEqual(0, k.Economy.HallLevel, "no ore yet");
            k.Economy.Ore = 5;
            k.Think();
            Assert.AreEqual(1, k.Economy.HallLevel, "builds hall I as soon as it can");
        }

        [Test]
        public void KingDies_Interregnum_HalfDesert_StrongestIsCrowned()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Test", 0, 10, HeroClass.Dd);
            for (int i = 0; i < 9; i++) k.AddSubject(UnitRank.Person, k.Spot(), withModel: false);
            k.AddSubject(UnitRank.Knight, k.Spot(), withModel: false);
            HostileMobAI oldKing = k.King;
            oldKing.Health.TakeDamage(100000, ignoreArmor: true);
            Assert.IsTrue(k.InInterregnum);
            Assert.AreEqual(5, k.Population, "half of 10 desert");
            HostileMobAI heir = k.Strongest();
            k.Advance(0f, GameBalance.InterregnumSeconds + 1f);
            Assert.IsFalse(k.InInterregnum);
            Assert.AreSame(heir, k.King, "the strongest one left");
            Assert.AreEqual(1, k.King.GetComponent<HeroProgress>().Level);
            Assert.IsTrue(k.King.GetComponent<UnitProgress>().IsHero);
            Assert.AreEqual(4, k.Population);
        }

        [Test]
        public void NobodyLeft_KingdomFalls()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Test", 0, 10);
            NpcKingdom fallen = null;
            System.Action<NpcKingdom> on = f => fallen = f;
            NpcKingdom.Defeated += on;
            k.King.Health.TakeDamage(100000, ignoreArmor: true);
            k.Advance(0f, GameBalance.InterregnumSeconds + 1f);
            Assert.IsTrue(k.IsDefeated);
            NpcKingdom.Defeated -= on;
            Assert.AreSame(k, fallen);
        }

        [Test]
        public void HallDestroyed_KingdomFalls_KingGoesFree()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Test", 3, 10);
            k.SetHallLevel(1);
            Assert.AreEqual(GameBalance.TownHallHealth[1], k.Hall.MaxHealth);
            HostileMobAI king = k.King;
            k.Hall.TakeDamage(100000, ignoreArmor: true);
            Assert.IsTrue(k.IsDefeated);
            Assert.IsNull(king.Kingdom, "a free hero now (§7.3)");
            Assert.IsTrue(king.Health.IsAlive);
        }

        private HealthComponent PlayerUnit(Vector3 at, UnitRank rank, int count = 1)
        {
            HealthComponent first = null;
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject("Guard", typeof(HealthComponent), typeof(CombatUnit));
                go.transform.position = at + Vector3.right * i;
                go.AddComponent<Equipment>();
                UnitProgress.Setup(go, rank);
                HealthComponent hp = go.GetComponent<HealthComponent>();
                hp.InitializeHealth(hp.MaxHealth);
                UnitSpatialGrid.Register(go.GetComponent<CombatUnit>(), hp, UnitSpatialGrid.TeamPlayer, 0.4f);
                extra.Add(go);
                if (first == null) first = hp;
            }
            UnitSpatialGrid.Refresh();
            return first;
        }

        [Test]
        public void Raid_GoesOnlyWhenStrongerThanTheGuards_AndTurnsBackAfterLosses()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Test", 0, 10);
            for (int i = 0; i < 6; i++) k.AddSubject(UnitRank.Warrior, k.Spot(), withModel: false);
            Vector3 base_ = new Vector3(300f, 0f, 0f);
            HealthComponent target = PlayerUnit(base_, UnitRank.Person);
            PlayerUnit(base_ + Vector3.forward * 3f, UnitRank.General, 6);
            Assert.IsFalse(k.ConsiderRaid(target), "six generals guard it");

            foreach (GameObject go in extra) if (go.GetComponent<UnitProgress>().Rank == UnitRank.General) go.GetComponent<HealthComponent>().TakeDamage(100000, true);
            Assert.IsTrue(k.ConsiderRaid(target), "only a person guards it");
            Assert.AreEqual(5, k.Raiders.Count, "4 of 6 warriors (30% stay) and the king");
            Assert.IsTrue(new List<HostileMobAI>(k.Raiders).Contains(k.King));

            int lose = 3;
            foreach (HostileMobAI m in new List<HostileMobAI>(k.Raiders)) if (m != k.King && lose-- > 0) m.Health.TakeDamage(100000, true);
            k.Advance(0f, 1f);
            Assert.IsFalse(k.Raiding, "lost half: back home");
        }

        [Test]
        public void SaveRoundTrip_KeepsHallPeopleAndKing()
        {
            NpcKingdom k = NpcKingdom.Found(new Vector3(50f, 0f, 50f), "Test", 4, 10, HeroClass.Archer);
            k.SetHallLevel(2);
            k.AddSubject(UnitRank.Knight, k.Spot(), withModel: false);
            k.King.GetComponent<HeroProgress>().AddXp(HeroProgress.XpForLevelUp(1) + HeroProgress.XpForLevelUp(2) + 30);
            k.Economy.Wood = 42f;
            SaveLoad.KingdomState s = JsonUtility.FromJson<SaveLoad.KingdomState>(JsonUtility.ToJson(k.ToState()));
            NpcKingdom.RemoveAll();

            NpcKingdom r = NpcKingdom.FromState(s);
            Assert.AreEqual(2, r.Economy.HallLevel);
            Assert.AreEqual(42f, r.Economy.Wood, 1e-3);
            Assert.AreEqual(5, r.Population);
            Assert.AreEqual(1, new List<HostileMobAI>(r.Subjects).FindAll(m => Rank(m) == (int)UnitRank.Knight).Count);
            HeroProgress hero = r.King.GetComponent<HeroProgress>();
            Assert.AreEqual(3, hero.Level);
            Assert.AreEqual(30, hero.Xp);
            Assert.AreEqual(HeroClass.Archer, hero.Class);
            Assert.AreEqual(0, hero.AttributePoints, "spent again its usual way");
        }

        [Test]
        public void Kingdoms_AreEachTheirOwnSide_AndRaidEachOther()
        {
            NpcKingdom a = NpcKingdom.Found(Vector3.zero, "A", 0, 10);
            NpcKingdom b = NpcKingdom.Found(new Vector3(300f, 0f, 0f), "B", 0, 10);
            Assert.AreNotEqual(a.Team, b.Team);
            Assert.IsTrue(UnitSpatialGrid.Hostile(a.Team, b.Team), "kings fight each other");
            Assert.IsTrue(UnitSpatialGrid.Hostile(a.Team, UnitSpatialGrid.TeamPlayer), "and the player");
            Assert.IsFalse(UnitSpatialGrid.Hostile(a.Team, UnitSpatialGrid.TeamHostile), "camps leave them alone");
            Assert.IsFalse(UnitSpatialGrid.Hostile(a.Team, UnitSpatialGrid.TeamNeutral), "and wildlife");
            Assert.AreEqual(a.Team, a.King.Team);

            for (int i = 0; i < 6; i++) a.AddSubject(UnitRank.Warrior, a.Spot(), withModel: false);
            Assert.IsTrue(a.ConsiderRaid(), "the nearest enemy is the other king");
            Assert.IsTrue(new List<HealthComponent>(a.RaidTargets()).Contains(b.King.Health));
        }

        [Test]
        public void TwoKings_DoNotRaidTheSameTarget()
        {
            NpcKingdom a = NpcKingdom.Found(Vector3.zero, "A", 0, 10);
            NpcKingdom b = NpcKingdom.Found(new Vector3(600f, 0f, 0f), "B", 0, 10);
            NpcKingdom c = NpcKingdom.Found(new Vector3(300f, 0f, 400f), "C", 0, 10);
            for (int i = 0; i < 6; i++) a.AddSubject(UnitRank.Warrior, a.Spot(), withModel: false);
            Assert.IsTrue(a.ConsiderRaid(c.King.Health), "A goes for C");
            Assert.IsTrue(a.Raiding);
            Assert.IsFalse(new List<HealthComponent>(b.RaidTargets()).Contains(c.King.Health), "B leaves C to A's raid");
            Assert.IsTrue(new List<HealthComponent>(b.RaidTargets()).Contains(a.King.Health), "and looks at the others");
        }

        [Test]
        public void HallHealth_GrowsWithItsLevel_PlayerAndKingAlike()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Test", 0, 10);
            k.SetHallLevel(3);
            Assert.AreEqual(GameBalance.TownHallHealth[3], k.Hall.MaxHealth);
            GameObject hall = Building.TownHall.CreatePrefab("TestHall");
            extra.Add(hall);
            Building.TownHall th = hall.GetComponent<Building.TownHall>();
            HealthComponent hp = hall.GetComponent<HealthComponent>();
            Assert.AreEqual(GameBalance.TownHallHealth[1], hp.MaxHealth);
            hp.TakeDamage(hp.MaxHealth / 2, ignoreArmor: true);
            th.Level = 3;
            Assert.AreEqual(GameBalance.TownHallHealth[3], hp.MaxHealth);
            Assert.AreEqual(hp.MaxHealth / 2, hp.CurrentHealth, 2, "the same share of HP");
        }

        /// <summary>The tempo of an NPC kingdom on its own (§10.3): people, hall and soldiers over a 60-minute session.</summary>
        [Test]
        public void Tempo_OneHourSession()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Test");
            var log = new System.Text.StringBuilder("game hour: people / hall / soldiers\n");
            for (int h = 1; h <= 60; h++)
            {
                for (int s = 0; s < 10; s++) k.Advance(0.1f, GameBalance.GameHourSeconds * 0.1f);
                if (h % 10 == 0)
                {
                    int soldiers = new List<HostileMobAI>(k.Subjects).FindAll(m => Rank(m) > 0).Count;
                    log.AppendLine($"{h}: {k.Population} / {k.Economy.HallLevel} / {soldiers}");
                }
            }
            Debug.Log(log.ToString());
            Assert.GreaterOrEqual(k.Economy.HallLevel, 3, log.ToString());
            Assert.GreaterOrEqual(k.Population, 25, log.ToString());
        }

        [Test]
        public void ATownsRuins_CutItsWorkAndRoom_AndRiseAgainInTurnForWood()
        {
            // A hall III of 60: three sawmills wanted (60 / 25 + 1)
            var whole = new KingdomEconomy { HallLevel = 3 };
            var broken = new KingdomEconomy { HallLevel = 3 };
            for (int i = 0; i < 3; i++) broken.Ruins.Add(KingdomTown.RuinCode(KingdomTown.Kind.Sawmill, i));
            broken.Ruins.Add(KingdomTown.RuinCode(KingdomTown.Kind.House, 0));
            broken.Ruins.Add(KingdomTown.RuinCode(KingdomTown.Kind.House, 1));
            whole.Tick(1f, 30, 60);
            broken.Tick(1f, 30, 60);
            Assert.AreEqual(GameBalance.TownRuinFloor, broken.Wood / whole.Wood, 1e-3f, "every sawmill down: wood by hand");
            Assert.AreEqual(whole.Ore, broken.Ore, 1e-3f, "the mines stand");
            Assert.AreEqual(whole.Cap - 2 * GameBalance.TownPeoplePerHouse, broken.Room, "two houses fewer: room for fewer");

            // No wood: they stay down; wood: one every TownRepairHours, the oldest first
            var poor = new KingdomEconomy { HallLevel = 3 };
            poor.Ruins.Add(KingdomTown.RuinCode(KingdomTown.Kind.House, 0));
            poor.Tick(GameBalance.TownRepairHours * 3f, 0, 10);
            Assert.AreEqual(1, poor.Ruins.Count, "nothing to build with");
            var rich = new KingdomEconomy { HallLevel = 3, Wood = 100f };
            rich.Ruins.Add(KingdomTown.RuinCode(KingdomTown.Kind.Wall, 4));
            rich.Ruins.Add(KingdomTown.RuinCode(KingdomTown.Kind.House, 2));
            rich.Tick(GameBalance.TownRepairHours * 1.5f, 0, 10);
            CollectionAssert.AreEqual(new[] { KingdomTown.RuinCode(KingdomTown.Kind.House, 2) }, rich.Ruins, "the wall first, in its turn");
            Assert.AreEqual(100f - KingdomTown.RepairWood(KingdomTown.Kind.Wall), rich.Wood, 1e-3f, "for its wood");
        }

        [Test]
        public void CraftGearFor_EquipsFullWeaponsAndArmor_SpendsResources_AndRaisesPower()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Smithy", 0, 10, HeroClass.Tank);
            k.SetHallLevel(3); // GearLevel = 2
            k.AddSubject(UnitRank.Knight, k.Spot(), withModel: false);
            for (int i = 0; i < 3; i++) k.AddSubject(UnitRank.Warrior, k.Spot(), withModel: false); // 1 becomes archer
            for (int i = 0; i < 4; i++) k.AddSubject(UnitRank.Person, k.Spot(), withModel: false); // 2 stay in garrison, 2 join raid

            k.Economy.Wood = 1000f;
            k.Economy.Ore = 500f;
            List<HostileMobAI> party = k.RaidParty();
            float powerBefore = NpcKingdom.PowerOf(party.ConvertAll(m => m.Health));

            int crafted = k.CraftGearFor(party, reserveHallUpgrade: false);
            float powerAfter = NpcKingdom.PowerOf(party.ConvertAll(m => m.Health));

            Assert.Greater(crafted, 0);
            Assert.Less(k.Economy.Wood, 1000f);
            Assert.Less(k.Economy.Ore, 500f);
            Assert.Greater(powerAfter, powerBefore);

            Equipment kingGear = k.King.GetComponent<Equipment>();
            Assert.AreEqual(new Item(ItemType.Sword, 2), kingGear[EquipSlot.Weapon]);
            Assert.AreEqual(new Item(ItemType.Shield, 2), kingGear[EquipSlot.Shield]);
            Assert.AreEqual(new Item(ItemType.Helmet, 2), kingGear[EquipSlot.Helmet]);
            Assert.AreEqual(new Item(ItemType.Armor, 2), kingGear[EquipSlot.Chest]);
            Assert.AreEqual(new Item(ItemType.Gloves, 2), kingGear[EquipSlot.Gloves]);
            Assert.AreEqual(new Item(ItemType.Boots, 2), kingGear[EquipSlot.Boots]);

            bool checkedPerson = false, checkedArcher = false;
            foreach (HostileMobAI m in party)
            {
                if (m == k.King) continue;
                Equipment gear = m.GetComponent<Equipment>();
                UnitProgress up = m.GetComponent<UnitProgress>();
                if (up.Rank == UnitRank.Person)
                {
                    checkedPerson = true;
                    Assert.AreEqual(new Item(ItemType.Sword, 2), gear[EquipSlot.Weapon]);
                    Assert.AreEqual(new Item(ItemType.Armor, 2), gear[EquipSlot.Chest]);
                    Assert.AreEqual(new Item(ItemType.Shield, 2), gear[EquipSlot.Shield]);
                    Assert.AreEqual(new Item(ItemType.Helmet, 2), gear[EquipSlot.Helmet]);
                    Assert.AreEqual(new Item(ItemType.Gloves, 2), gear[EquipSlot.Gloves]);
                    Assert.AreEqual(new Item(ItemType.Boots, 2), gear[EquipSlot.Boots]);
                }
                else if (gear.HasBow)
                {
                    checkedArcher = true;
                    Assert.AreEqual(new Item(ItemType.Bow, 2), gear[EquipSlot.Weapon]);
                    Assert.IsTrue(gear[EquipSlot.Shield].IsEmpty);
                    Assert.AreEqual(new Item(ItemType.Armor, 2), gear[EquipSlot.Chest]);
                    Assert.AreEqual(new Item(ItemType.Helmet, 2), gear[EquipSlot.Helmet]);
                    Assert.AreEqual(new Item(ItemType.Gloves, 2), gear[EquipSlot.Gloves]);
                    Assert.AreEqual(new Item(ItemType.Boots, 2), gear[EquipSlot.Boots]);
                }
            }
            Assert.IsTrue(checkedPerson, "at least one drafted person should be in the raid party");
            Assert.IsTrue(checkedArcher, "an archer warrior should be in the raid party");
        }

        [Test]
        public void CraftGearFor_RespectsDuelistNoShield_LockedArtifacts_AndHallReserve()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Duelist", 0, 10, HeroClass.Dd);
            k.SetHallLevel(3); // GearLevel = 2
            Equipment kingGear = k.King.GetComponent<Equipment>();
            kingGear.Unequip(EquipSlot.Helmet);
            kingGear.Unequip(EquipSlot.Chest);
            kingGear.Unequip(EquipSlot.Gloves);
            kingGear.Unequip(EquipSlot.Boots);
            HeroArtifacts bag = k.King.gameObject.AddComponent<HeroArtifacts>();
            bag.Add(ArtifactType.Armor90);

            k.Economy.Wood = 300f;
            k.Economy.Ore = 100f;
            k.CraftGearFor(new List<HostileMobAI> { k.King }, reserveHallUpgrade: false);

            Assert.AreEqual(new Item(ItemType.Sword, 2), kingGear[EquipSlot.Weapon]);
            Assert.IsTrue(kingGear[EquipSlot.Shield].IsEmpty, "duelist cannot wear a shield");
            Assert.IsTrue(kingGear[EquipSlot.Helmet].IsEmpty, "locked by Armor90");
            Assert.IsTrue(kingGear[EquipSlot.Chest].IsEmpty, "locked by Armor90");
            Assert.IsTrue(kingGear[EquipSlot.Gloves].IsEmpty, "locked by Armor90");
            Assert.IsTrue(kingGear[EquipSlot.Boots].IsEmpty, "locked by Armor90");

            NpcKingdom r = NpcKingdom.Found(new Vector3(100f, 0f, 0f), "Reserve", 0, 10);
            r.SetHallLevel(1); // Cap = 15, Hall II costs 60 wood, 10 ore
            for (int i = 0; i < 13; i++) r.AddSubject(UnitRank.Person, r.Spot(), withModel: false);
            r.Economy.Wood = 70f;
            r.Economy.Ore = 15f;
            r.CraftGearFor(r.RaidParty(), reserveHallUpgrade: true);
            Assert.GreaterOrEqual(r.Economy.Wood, 60f, "hall upgrade wood stays reserved");
            Assert.GreaterOrEqual(r.Economy.Ore, 10f, "hall upgrade ore stays reserved");
            Assert.IsTrue(r.TryUpgradeHall(), "can still upgrade hall right after gearing");
        }
    }
}
