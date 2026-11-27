using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.Net;

namespace BattleOfAges.Tests
{
    /// <summary>The Multiclass artifact and all 6 two-class combinations (docs/GAME_DESIGN.md §9.1.1).</summary>
    [TestFixture]
    public class MulticlassTests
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
            heroObj = new GameObject("Hero", typeof(HealthComponent), typeof(CombatUnit));
            gear = heroObj.AddComponent<Equipment>();
            gear.SetBaseStats(500, 50, 2f, 3f);
            UnitProgress.Setup(heroObj, UnitRank.General, hero: true);
            hero = heroObj.AddComponent<HeroProgress>();
            skills = heroObj.AddComponent<HeroSkills>();
            bag = heroObj.AddComponent<HeroArtifacts>();
            hp = heroObj.GetComponent<HealthComponent>();
            combat = heroObj.GetComponent<CombatUnit>();
            hp.InitializeHealth(hp.MaxHealth);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(heroObj);

        [Test]
        public void ArtifactMetadata_IsLegendary_AndCombinesAllSixPairs()
        {
            Assert.AreEqual(ArtifactTier.Legendary, Artifacts.Tier(ArtifactType.Multiclass));
            Assert.IsFalse(Artifacts.IsConsumable(ArtifactType.Multiclass));
            Assert.AreEqual(6, HeroClassRules.Multiclasses.Length);
            Assert.AreEqual(HeroClass.TankDd, HeroClassRules.Combine(HeroClass.Tank, HeroClass.Dd));
            Assert.AreEqual(HeroClass.TankDd, HeroClassRules.Combine(HeroClass.Dd, HeroClass.Tank));
            Assert.AreEqual(HeroClass.TankArcher, HeroClassRules.Combine(HeroClass.Tank, HeroClass.Archer));
            Assert.AreEqual(HeroClass.TankMage, HeroClassRules.Combine(HeroClass.Tank, HeroClass.Mage));
            Assert.AreEqual(HeroClass.ArcherDd, HeroClassRules.Combine(HeroClass.Archer, HeroClass.Dd));
            Assert.AreEqual(HeroClass.MageDd, HeroClassRules.Combine(HeroClass.Mage, HeroClass.Dd));
            Assert.AreEqual(HeroClass.ArcherMage, HeroClassRules.Combine(HeroClass.Archer, HeroClass.Mage));
            Assert.AreEqual(HeroClass.None, HeroClassRules.Combine(HeroClass.Tank, HeroClass.Tank));
        }

        [Test]
        public void TankDd_HasTankHpAndIgnore_DdSpeedAndNoShield()
        {
            gear.Equip(new Item(ItemType.Sword, 1));
            gear.Equip(new Item(ItemType.Shield, 1));
            hero.ChooseClass(HeroClass.TankDd);

            Assert.AreEqual(700, hp.MaxHealth, "+40% HP");
            Assert.AreEqual(GameBalance.TankIgnoreEveryNthHit, hp.IgnoreEveryNthHit);
            Assert.IsTrue(gear.IsForbidden(EquipSlot.Shield), "No shield");
            Assert.IsTrue(gear[EquipSlot.Shield].IsEmpty, "Existing shield unequipped");
            Assert.AreEqual(2f * 0.85f * 0.5f, combat.AttackCooldown, 1e-3f, "Sword x2 attack speed");
        }

        [Test]
        public void TankArcher_NormalHp_Ignore10th_BowBonus_SwordPenalty_NoShield()
        {
            gear.Equip(new Item(ItemType.Shield, 1));
            hero.ChooseClass(HeroClass.TankArcher);

            Assert.AreEqual(600, hp.MaxHealth, "+40% - 20% = +20% HP");
            Assert.AreEqual(GameBalance.TankIgnoreEveryNthHit, hp.IgnoreEveryNthHit);
            Assert.IsTrue(gear.IsForbidden(EquipSlot.Shield), "No shield");
            Assert.IsTrue(gear[EquipSlot.Shield].IsEmpty);

            gear.Equip(new Item(ItemType.Sword, 1));
            Assert.AreEqual(50f, combat.Strength, 1e-3f);
            Assert.AreEqual(2f * 0.85f * 2f, combat.AttackCooldown, 1e-3f, "Sword penalty x2 slower");

            gear.Equip(new Item(ItemType.Bow, 1));
            Assert.AreEqual(100f, combat.Strength, 1e-3f, "Bow doubles strength");
            Assert.AreEqual(2f * 1.7f, combat.AttackCooldown, 1e-3f);
        }

        [Test]
        public void TankMage_IsMageWithTankHpIgnoreAndShield()
        {
            gear.Equip(new Item(ItemType.Sword, 0));
            gear.Equip(new Item(ItemType.Shield, 2));
            hero.ChooseClass(HeroClass.TankMage);

            Assert.AreEqual(700, hp.MaxHealth, "+40% HP");
            Assert.AreEqual(GameBalance.TankIgnoreEveryNthHit, hp.IgnoreEveryNthHit);
            Assert.IsFalse(gear.IsForbidden(EquipSlot.Shield), "Shield allowed");
            Assert.AreEqual(ItemType.Staff, gear[EquipSlot.Weapon].Type, "Plain sword becomes staff");
            Assert.IsTrue(combat.FiresBolts);
            Assert.AreEqual(GameBalance.MageBolts, combat.BoltCount);
        }

        [Test]
        public void ArcherDd_BowHasSwordSpeedAndSwordTiming_SwordNormalSpeed_NoShield()
        {
            hero.ChooseClass(HeroClass.ArcherDd);

            Assert.AreEqual(400, hp.MaxHealth, "-20% HP");
            Assert.IsTrue(gear.IsForbidden(EquipSlot.Shield));

            gear.Equip(new Item(ItemType.Bow, 1));
            Assert.AreEqual(100f, combat.Strength, 1e-3f);
            Assert.AreEqual(2f * 0.85f, combat.AttackCooldown, 1e-3f, "Bow attack speed equals sword speed (1.7 * 0.5 = 0.85)");
            Assert.IsTrue(combat.MeleeTimingOnBow);
            Assert.AreEqual(GameBalance.MeleeWindup, combat.Windup, 1e-4f, "Bow windup equals melee windup");

            var victim = new GameObject("Victim", typeof(HealthComponent));
            try
            {
                HealthComponent vhp = victim.GetComponent<HealthComponent>();
                vhp.InitializeHealth(10000);
                Assert.IsTrue(combat.TryAttack(vhp));
                Assert.AreEqual(GameBalance.MeleeSlowFactor, combat.RecoveryFactor, 1e-4f, "Melee slow instead of ranged root");
            }
            finally { Object.DestroyImmediate(victim); PendingHits.FlushAll(); }

            gear.Equip(new Item(ItemType.Sword, 1));
            Assert.IsFalse(combat.MeleeTimingOnBow);
            Assert.AreEqual(2f * 0.85f, combat.AttackCooldown, 1e-3f, "Sword penalty x2 and DD x0.5 cancel to normal sword speed");
        }

        [Test]
        public void MageDd_StaffOnly_DoubleSpeed_NoShield_FourActiveSkills()
        {
            gear.Equip(new Item(ItemType.Sword, 3));
            hero.ChooseClass(HeroClass.MageDd);

            Assert.AreEqual(500, hp.MaxHealth);
            Assert.IsTrue(gear.IsForbidden(EquipSlot.Shield));
            Assert.IsTrue(combat.NeedsStaff, "Cannot attack without staff");

            gear.Equip(new Item(ItemType.Staff, 1));
            Assert.IsTrue(combat.FiresBolts);
            Assert.AreEqual(GameBalance.MageBolts, combat.BoltCount);
            Assert.AreEqual(2f * 0.5f, combat.AttackCooldown, 1e-3f, "Double attack speed with staff");

            // Learn all 4 active skills (Q, R, 3, 4)
            hero.AddXp(10000);
            Assert.IsTrue(skills.LearnFireFan());
            Assert.IsTrue(skills.LearnMeteor());
            Assert.IsTrue(skills.LearnDash());
            Assert.IsTrue(skills.LearnCriticalHit());
            Assert.AreEqual(ActiveSkillKind.FireFan, skills.ActiveKind(0));
            Assert.AreEqual(ActiveSkillKind.Meteor, skills.ActiveKind(1));
            Assert.AreEqual(ActiveSkillKind.Dash, skills.ActiveKind(2));
            Assert.AreEqual(ActiveSkillKind.CriticalHit, skills.ActiveKind(3));
            Assert.IsTrue(skills.HasActiveIn(0) && skills.HasActiveIn(1) && skills.HasActiveIn(2) && skills.HasActiveIn(3));
        }

        [Test]
        public void ArcherMage_Fires10Bolts_AtHalfSpeed_WithPiercingEmpoweringVolley()
        {
            gear.Equip(new Item(ItemType.Staff, 0));
            hero.ChooseClass(HeroClass.ArcherMage);

            Assert.AreEqual(400, hp.MaxHealth, "-20% HP");
            Assert.IsFalse(gear.IsForbidden(EquipSlot.Shield));
            Assert.IsTrue(combat.FiresBolts);
            Assert.AreEqual(GameBalance.ArcherMageBolts, combat.BoltCount, "10 bolts per volley");
            Assert.AreEqual(2f * GameBalance.ArcherMageCooldownFactor, combat.AttackCooldown, 1e-3f, "Twice as slow");

            var victim = new GameObject("Victim", typeof(HealthComponent));
            try
            {
                HealthComponent vhp = victim.GetComponent<HealthComponent>();
                vhp.InitializeHealth(10000);
                vhp.DamageReduction = 0.7f; // armour ignored by bolts
                combat.InitializeCombatStats(combat.AttackDamage, 0f, combat.AttackRange); // no cooldown between edit-mode test shots
                Assert.IsTrue(combat.TryAttack(vhp));
                PendingHits.FlushAll();
                // 50 damage * 20% = 10 per bolt * 10 bolts = 100 damage through armour
                Assert.AreEqual(10000 - 100, vhp.CurrentHealth, "10 bolts x 20% = 200% damage through armour");

                // Piercing arrow empowers next bolt volley to x2 (10 bolts x 40% of current AttackDamage)
                hero.AddXp(10000);
                Assert.IsTrue(skills.LearnLongShot());
                Assert.IsTrue(skills.LearnPierce());
                Assert.AreEqual(ActiveSkillKind.PiercingArrow, skills.ActiveKind(0));
                int dmgAfterLevel = combat.AttackDamage;
                int expectedPiercing = Mathf.RoundToInt(dmgAfterLevel * GameBalance.PierceShotMultiplier * GameBalance.MageBoltShare) * GameBalance.ArcherMageBolts;
                Assert.IsTrue(skills.UseActive(0, Vector3.forward));
                combat.InitializeCombatStats(dmgAfterLevel, 0f, combat.AttackRange);
                Assert.IsTrue(combat.TryAttack(vhp));
                PendingHits.FlushAll();
                Assert.AreEqual(10000 - 100 - expectedPiercing, vhp.CurrentHealth, "Piercing volley deals x2 damage (10 bolts x 40%)");
            }
            finally { Object.DestroyImmediate(victim); PendingHits.FlushAll(); }
        }

        [Test]
        public void MidGameMulticlassPickup_AllowsUpgradingBaseClassToPair()
        {
            hero.ChooseClass(HeroClass.Tank);
            Assert.IsFalse(hero.ChooseClass(HeroClass.TankDd), "Cannot upgrade without Multiclass artifact");

            bag.Add(ArtifactType.Multiclass);
            Assert.IsFalse(hero.ChooseClass(HeroClass.ArcherMage), "Upgrade must include existing base class");
            Assert.IsTrue(hero.ChooseClass(HeroClass.TankDd), "Upgrades Tank -> Tank+DD");
            Assert.AreEqual(HeroClass.TankDd, hero.Class);
            Assert.IsFalse(hero.ChooseClass(HeroClass.TankMage), "Cannot upgrade a second time");
        }

        [Test]
        public void StartingSquadDebuff_Minus15PercentStrength_And3To5Units()
        {
            var rng = new System.Random(42);
            float target = GameBalance.KingdomStartSquadStrength * GameBalance.MulticlassStartSquadFactor;
            float minStr = target * (1f - GameBalance.KingdomStartSquadTolerance) - 0.05f;
            float maxStr = target * (1f + GameBalance.KingdomStartSquadTolerance) + 0.05f;

            for (int i = 0; i < 40; i++)
            {
                List<UnitRank> squad = NpcKingdom.RandomStartSquad(rng, GameBalance.MulticlassStartSquadFactor,
                    GameBalance.MulticlassStartPeopleMin, GameBalance.MulticlassStartPeopleMax);
                Assert.That(squad.Count, Is.InRange(3, 5), "Multiclass starting squad has 3..5 units");
                int p = 0, w = 0, k = 0;
                foreach (UnitRank r in squad)
                {
                    if (r == UnitRank.Person) p++;
                    else if (r == UnitRank.Warrior) w++;
                    else if (r == UnitRank.Knight) k++;
                }
                Assert.GreaterOrEqual(p, 1, "At least 1 villager");
                float str = NpcKingdom.SquadStrength(p, w, k);
                Assert.That(str, Is.InRange(minStr, maxStr), $"Squad strength {str:0.0} within -15% target {target:0.0} ±10%");
            }
        }

        [Test]
        public void LobbyHost_AcceptsMulticlassOnlyWithMulticlassArtifact()
        {
            var lobby = new LobbyHost();
            Assert.IsNull(lobby.Join(1, "tok1", "Player1"));
            Assert.IsNull(lobby.Choose(1, new NetLobbyChoice
            {
                Name = "Player1", Class = (int)HeroClass.MageDd, HasArtifact = true, Artifact = (int)ArtifactType.Multiclass, Ready = true
            }));
            Assert.AreEqual((int)HeroClass.MageDd, lobby.Here[1].Class);
            Assert.AreEqual((int)ArtifactType.Multiclass, lobby.Here[1].Artifact);

            // Switching back to a non-multiclass artifact coerces class to a valid base class
            Assert.IsNull(lobby.Choose(1, new NetLobbyChoice
            {
                Name = "Player1", Class = (int)HeroClass.MageDd, HasArtifact = true, Artifact = (int)ArtifactType.Wisdom, Ready = true
            }));
            Assert.IsFalse(HeroClassRules.IsMulticlass((HeroClass)lobby.Here[1].Class));
        }

        [Test]
        public void AbstractBattle_EvaluatesAllSixMulticlasses()
        {
            foreach (HeroClass mc in HeroClassRules.Multiclasses)
            {
                UnitStats stats = UnitStats.Of(UnitGroup.Hero(UnitRank.General, 2, mc));
                stats.EvaluateForPower(mc, 1f, 5, out float ehp, out float edps);
                Assert.Greater(ehp, 0f, mc.ToString());
                Assert.Greater(edps, 0f, mc.ToString());
            }
            UnitStats archerMage = UnitStats.Of(UnitGroup.Hero(UnitRank.General, 2, HeroClass.ArcherMage));
            UnitStats mage = UnitStats.Of(UnitGroup.Hero(UnitRank.General, 2, HeroClass.Mage));
            Assert.AreEqual(mage.Damage * 2f, archerMage.Damage, 1.5f, "Archer+Mage volley deals 2x damage per cast");
            Assert.AreEqual(mage.Cooldown * 2f, archerMage.Cooldown, 1e-3f, "Archer+Mage attacks half as often");
            Assert.IsTrue(archerMage.PiercesArmour);
        }
    }
}
