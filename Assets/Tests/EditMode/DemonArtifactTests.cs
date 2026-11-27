using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.Net;
using BattleOfAges.RTS;
using BattleOfAges.SaveLoad;
using BattleOfAges.World;

namespace BattleOfAges.Tests
{
    /// <summary>The world-changing Demon artifact: stateless hero, 1000 HP / 100 strength, all weapons, Duelist skills, global war (§9.1.1).</summary>
    [TestFixture]
    public class DemonArtifactTests
    {
        private GameObject heroObj;
        private HeroProgress hero;
        private HeroSkills skills;
        private HeroArtifacts bag;
        private Equipment gear;
        private HealthComponent hp;
        private CombatUnit combat;

        [SetUp]
        public void SetUp()
        {
            Diplomacy.Reset(neutral: true);
            DemonMode.SetActive(false, null);
            CentralEmpire.SetActive(false, null);

            heroObj = new GameObject("DemonHero", typeof(HealthComponent), typeof(CombatUnit));
            gear = heroObj.AddComponent<Equipment>();
            gear.SetBaseStats(500, 50, 2f, 3f);
            UnitProgress.Setup(heroObj, UnitRank.General, hero: true);
            hero = heroObj.AddComponent<HeroProgress>();
            skills = heroObj.AddComponent<HeroSkills>();
            heroObj.AddComponent<HeroSuccession>();
            bag = heroObj.AddComponent<HeroArtifacts>();
            hp = heroObj.GetComponent<HealthComponent>();
            combat = heroObj.GetComponent<CombatUnit>();
            hp.InitializeHealth(hp.MaxHealth);
        }

        [TearDown]
        public void TearDown()
        {
            DemonMode.SetActive(false, null);
            CentralEmpire.SetActive(false, null);
            // A blown-up empire bearer opens an epoch: put the world's back, or later tests see level VI (TownHall.MaxLevel)
            CentralEmpire.WorldEpoch = 0;
            CentralEmpire.Conquests = 0;
            CentralEmpire.EpochByConquest = false;
            Diplomacy.Reset(neutral: false);
            KingdomRealm.Clear();
            NpcKingdom.RemoveAll();
            WorldSettings.Set(0, 0f);
            if (heroObj != null) Object.DestroyImmediate(heroObj);
            PendingHits.FlushAll();
            foreach (ArtifactPickup p in new List<ArtifactPickup>(ArtifactPickup.Active))
                if (p != null) Object.DestroyImmediate(p.gameObject);
        }

        [Test]
        public void DemonArtifact_Sets1000Hp100Strength_AllWeaponsShield_NormalSpeed_DuelistSkills()
        {
            Assert.AreEqual(ArtifactTier.WorldChanging, Artifacts.Tier(ArtifactType.Demon));
            Assert.IsFalse(Artifacts.IsConsumable(ArtifactType.Demon));

            Assert.IsTrue(bag.ChooseStart(ArtifactType.Demon));
            Assert.IsTrue(DemonMode.Active);
            Assert.AreEqual(HeroClass.Demon, hero.Class, "Demon artifact forces fixed Demon class");
            Assert.AreEqual(1000, hp.MaxHealth, "Base 1000 HP");
            Assert.AreEqual(100f, combat.Strength, 1e-3f, "Base 100 strength");

            // Shield allowed
            Assert.IsFalse(gear.IsForbidden(EquipSlot.Shield));
            gear.Equip(new Item(ItemType.Shield, 2));
            Assert.AreEqual(ItemType.Shield, gear[EquipSlot.Shield].Type);

            // Sword: melee, normal x1 speed (not DD's x2)
            gear.Equip(new Item(ItemType.Sword, 1));
            Assert.IsFalse(combat.FiresBolts);
            Assert.IsFalse(combat.NeedsStaff);
            Assert.AreEqual(2f * 0.85f, combat.AttackCooldown, 1e-3f, "Normal x1 attack speed with sword");

            // Bow: ranged, no penalty
            gear.Equip(new Item(ItemType.Bow, 1));
            Assert.IsFalse(combat.FiresBolts);
            Assert.IsFalse(combat.NeedsStaff);
            Assert.IsTrue(combat.IsRanged);

            // Staff: fires 5 homing bolts at standard Mage range (~25.5 m from 70% general body)
            gear.Equip(new Item(ItemType.Staff, 1));
            Assert.IsTrue(combat.FiresBolts);
            Assert.AreEqual(GameBalance.MageBolts, combat.BoltCount);
            float expectedMageRange = HeroClassRules.Range(CharacterSpeed.Of(CharacterSpeed.HeroModifier,
                UnitRanks.Strength(UnitRank.General, true) * GameBalance.MageBodyStrengthShare,
                UnitRanks.Health(UnitRank.General, true) * GameBalance.MageBodyStrengthShare));
            Assert.AreEqual(expectedMageRange, combat.AttackRange, 1e-2f, "Demon staff uses Mage range (~25.5 m)");

            // Class cannot be changed or combined with Multiclass
            bag.Add(ArtifactType.Multiclass);
            Assert.IsFalse(hero.ChooseClass(HeroClass.Tank));
            Assert.IsFalse(hero.ChooseClass(HeroClass.TankDd));

            // Learns Duelist skills (Dash on Q, CriticalHit on R), not other classes' skills
            hero.AddXp(5000);
            Assert.IsFalse(skills.LearnRegenStart());
            Assert.IsFalse(skills.LearnFireFan());
            Assert.IsFalse(skills.LearnLongShot());
            Assert.IsTrue(skills.LearnDash());
            Assert.IsTrue(skills.LearnCriticalHit());
            Assert.AreEqual(ActiveSkillKind.Dash, skills.ActiveKind(0));
            Assert.AreEqual(ActiveSkillKind.CriticalHit, skills.ActiveKind(1));
        }

        [Test]
        public void DemonMode_GlobalWarWithEveryone_NoPeace_NoBuilding()
        {
            int kingdom = UnitSpatialGrid.TeamKingdomFirst;
            Assert.AreEqual(Stance.Peace, Diplomacy.StanceOf(UnitSpatialGrid.TeamPlayer, kingdom));
            Assert.IsTrue(BuildingPlacementSystem.IsAllowed(BuildingType.TownHall, out _));

            bag.ChooseStart(ArtifactType.Demon);

            Assert.IsTrue(DemonMode.Active);
            Assert.IsTrue(Diplomacy.Fighting(UnitSpatialGrid.TeamPlayer, kingdom));
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(UnitSpatialGrid.TeamPlayer, kingdom));
            Diplomacy.MakePeace(UnitSpatialGrid.TeamPlayer, kingdom);
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(UnitSpatialGrid.TeamPlayer, kingdom), "Peace impossible with Demon");
            Assert.IsFalse(Diplomacy.CanOffer(UnitSpatialGrid.TeamPlayer, kingdom, OfferKind.Peace, out _));
            Assert.IsFalse(BuildingPlacementSystem.IsAllowed(BuildingType.TownHall, out _), "Demon cannot build settlements");
        }

        [Test]
        public void SecondWorldChangingArtifact_BlowsUpDemonBearer()
        {
            bag.ChooseStart(ArtifactType.Demon);
            hp.InitializeHealth(hp.MaxHealth);
            Assert.IsTrue(hp.IsAlive);

            bag.Add(ArtifactType.CentralEmpire);
            Assert.IsFalse(hp.IsAlive, "Demon + Central Empire blows the bearer up (§9.2)");
        }

        [Test]
        public void WorldCampaign_SpawnsOneNpcDemonWithZeroUnits_UnlessPlayerPickedDemon()
        {
            WorldSettings.Set(2024, CampaignSetup.FirstSize);
            KingdomRealm.FoundCampaign(16, 0.75f);
            List<KingdomState> all = KingdomRealm.AllStates();
            int demons = 0;
            KingdomState npcDemon = null;
            foreach (KingdomState s in all)
                if (s.Demon) { demons++; npcDemon = s; }

            Assert.AreEqual(1, demons, "One wandering NPC Demon spawns when player didn't take it");
            Assert.IsTrue(npcDemon.Free);
            Assert.AreEqual(0, npcDemon.Subjects.Count, "NPC Demon has 0 units");
            Assert.AreEqual((int)HeroClass.Demon, npcDemon.KingClass);
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(npcDemon.Team, UnitSpatialGrid.TeamPlayer), "NPC Demon at war with player");

            // When player holds Demon, no NPC Demon spawns
            KingdomRealm.Clear();
            Diplomacy.Reset(neutral: true);
            bag.ChooseStart(ArtifactType.Demon);
            KingdomRealm.FoundCampaign(16, 0.75f);
            int demonsWhenPlayerIsDemon = 0;
            foreach (KingdomState s in KingdomRealm.AllStates()) if (s.Demon) demonsWhenPlayerIsDemon++;
            Assert.AreEqual(0, demonsWhenPlayerIsDemon, "No second Demon in the world");
        }

        [Test]
        public void LobbyHost_DemonIsHostOnly_AndFixesClassToDemon()
        {
            var lobby = new LobbyHost();
            Assert.IsNull(lobby.Join(1, "tok1", "Guest1"));
            Assert.IsNotNull(lobby.Choose(1, new NetLobbyChoice
            {
                Name = "Guest1", Class = (int)HeroClass.Demon, HasArtifact = true, Artifact = (int)ArtifactType.Demon
            }), "World-changing Demon is host-only");

            lobby.ChooseHost(new NetLobbyChoice
            {
                Name = "Host", Class = (int)HeroClass.Tank, HasArtifact = true, Artifact = (int)ArtifactType.Demon
            });
            Assert.AreEqual((int)ArtifactType.Demon, lobby.Host.Artifact);
            Assert.AreEqual((int)HeroClass.Demon, lobby.Host.Class, "Class forced to Demon");
        }

        [Test]
        public void AbstractBattle_EvaluatesDemonAt1000Hp100Strength()
        {
            UnitStats demon = UnitStats.Of(UnitGroup.Hero(UnitRank.General, 1, HeroClass.Demon));
            UnitStats plain = UnitStats.Of(UnitGroup.Hero(UnitRank.General, 1, HeroClass.None));
            Assert.AreEqual(plain.Health * 2f, demon.Health, 2f, "1000 vs 500 base HP");
            Assert.AreEqual(plain.Damage * 2f, demon.Damage, 2f, "100 vs 50 base strength");
            Assert.AreEqual(plain.Cooldown, demon.Cooldown, 1e-4f, "Normal x1 attack speed");
        }
    }
}
