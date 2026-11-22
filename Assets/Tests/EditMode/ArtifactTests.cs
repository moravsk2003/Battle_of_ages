using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;

namespace BattleOfAges.Tests
{
    /// <summary>The first artifacts and how they stack (docs/GAME_DESIGN.md §9.1.1).</summary>
    [TestFixture]
    public class ArtifactTests
    {
        private GameObject heroObj;
        private HeroArtifacts bag;
        private HealthComponent hp;
        private CombatUnit combat;
        private Equipment gear;

        [SetUp]
        public void SetUp()
        {
            heroObj = new GameObject("Hero", typeof(HealthComponent), typeof(CombatUnit));
            gear = heroObj.AddComponent<Equipment>();
            UnitProgress.Setup(heroObj, UnitRank.General, hero: true);
            heroObj.AddComponent<HeroProgress>();
            bag = heroObj.AddComponent<HeroArtifacts>();
            hp = heroObj.GetComponent<HealthComponent>();
            hp.InitializeHealth(hp.MaxHealth);
            combat = heroObj.GetComponent<CombatUnit>();
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(heroObj);

        [Test]
        public void StartingArtifact_IsChosenOnce()
        {
            Assert.IsTrue(bag.ChooseStart(ArtifactType.Wisdom));
            Assert.IsFalse(bag.ChooseStart(ArtifactType.SwordX5));
            Assert.AreEqual(1, bag.Held.Count);
        }

        [Test]
        public void SwordX5_TakesTheWeaponSlot()
        {
            gear.Equip(new Item(ItemType.Sword, 5)); // x2
            Assert.AreEqual(100, combat.AttackDamage);
            bag.Add(ArtifactType.SwordX5);
            Assert.AreEqual(170, combat.AttackDamage, "Strength 50 x 3.4: the artifact replaces the worn sword's x2.");

            var archerObj = new GameObject("ArcherHero", typeof(HealthComponent), typeof(CombatUnit));
            var mageObj = new GameObject("MageHero", typeof(HealthComponent), typeof(CombatUnit));
            try
            {
                archerObj.AddComponent<Equipment>().SetBaseStats(500, 50, 2f, 3f);
                UnitProgress.Setup(archerObj, UnitRank.General, hero: true);
                archerObj.AddComponent<HeroProgress>().ChooseClass(HeroClass.Archer);
                archerObj.AddComponent<HeroArtifacts>().Add(ArtifactType.SwordX5);
                Assert.AreEqual(300, archerObj.GetComponent<CombatUnit>().AttackDamage, "Archer strength 100 (with bow) x 3.0.");

                mageObj.AddComponent<Equipment>().SetBaseStats(500, 50, 2f, 3f);
                UnitProgress.Setup(mageObj, UnitRank.General, hero: true);
                mageObj.AddComponent<HeroProgress>().ChooseClass(HeroClass.Mage);
                mageObj.AddComponent<HeroArtifacts>().Add(ArtifactType.SwordX5);
                Assert.AreEqual(150, mageObj.GetComponent<CombatUnit>().AttackDamage, "Mage strength 50 x 3.0.");
            }
            finally { Object.DestroyImmediate(archerObj); Object.DestroyImmediate(mageObj); }
        }

        [Test]
        public void ArmourSet_StopsFourFifths_ButNotMagic()
        {
            bag.Add(ArtifactType.Armor90);
            hp.TakeDamage(100);
            Assert.AreEqual(hp.MaxHealth - 30, hp.CurrentHealth, "-70%");
            hp.TakeDamage(100, ignoreArmor: true);
            Assert.AreEqual(hp.MaxHealth - 130, hp.CurrentHealth, "The mage goes through.");
        }

        [Test]
        public void Vampiric_HealsFifteenPercentPlusOne_AndStacksWithTheSword()
        {
            bag.Add(ArtifactType.SwordX5);
            bag.Add(ArtifactType.Vampiric);
            hp.SetCurrentHealth(100);
            var victim = new GameObject("Victim", typeof(HealthComponent));
            try
            {
                HealthComponent vhp = victim.GetComponent<HealthComponent>();
                vhp.InitializeHealth(1000);
                combat.DeliverHit(vhp, combat.AttackDamage, ignoreArmor: false);
                Assert.AreEqual(100 + Mathf.RoundToInt(170 * 0.15f) + 1, hp.CurrentHealth, "15% of 170 (=26) + 1 = 27 HP healed.");

                int beforeInvuln = hp.CurrentHealth;
                vhp.InvulnerableUntil = Time.time + 5f;
                combat.DeliverHit(vhp, combat.AttackDamage, ignoreArmor: false);
                Assert.AreEqual(beforeInvuln, hp.CurrentHealth, "Zero damage dealt heals nothing.");
            }
            finally { Object.DestroyImmediate(victim); }
        }

        [Test]
        public void Wisdom_GivesTwentyPercentMoreXp()
        {
            bag.Add(ArtifactType.Wisdom);
            heroObj.GetComponent<HeroProgress>().AddXp(50);
            Assert.AreEqual(60, heroObj.GetComponent<HeroProgress>().Xp);
        }

        [Test]
        public void FullHeal_IsUsedOnce()
        {
            bag.Add(ArtifactType.FullHeal);
            hp.SetCurrentHealth(10);
            Assert.IsTrue(bag.Use(ArtifactType.FullHeal));
            Assert.AreEqual(hp.MaxHealth, hp.CurrentHealth);
            Assert.IsFalse(bag.Has(ArtifactType.FullHeal), "Gone after use.");
            Assert.IsFalse(bag.Use(ArtifactType.FullHeal));
        }

        [Test]
        public void FullHeal_GivesAMomentOfInvulnerability()
        {
            bag.Add(ArtifactType.FullHeal);
            hp.SetCurrentHealth(10);
            Assert.IsTrue(bag.Use(ArtifactType.FullHeal));
            Assert.IsTrue(hp.IsInvulnerable);
            Assert.AreEqual(Time.time + GameBalance.FullHealInvulnerableSeconds, hp.InvulnerableUntil, 1e-3f, "for 1 s");
            hp.TakeDamage(400, ignoreArmor: true);
            Assert.AreEqual(hp.MaxHealth, hp.CurrentHealth, "nothing hurts meanwhile, magic neither");
            hp.InvulnerableUntil = Time.time - 0.01f; // the second is over
            hp.TakeDamage(40, ignoreArmor: true);
            Assert.AreEqual(hp.MaxHealth - 40, hp.CurrentHealth, "then it does");
        }

        [Test]
        public void ArtifactSwordAndArmour_CannotBeTakenOffOrReplaced()
        {
            gear.Equip(new Item(ItemType.Sword, 3));
            gear.Equip(new Item(ItemType.Armor, 2));
            Assert.IsFalse(gear.IsLocked(EquipSlot.Weapon), "an ordinary sword comes off");
            bag.Add(ArtifactType.SwordX5);
            bag.Add(ArtifactType.Armor90);
            int damage = combat.AttackDamage;

            Assert.IsTrue(gear.IsLocked(EquipSlot.Weapon));
            Assert.IsTrue(gear.IsLocked(EquipSlot.Chest));
            Assert.IsTrue(gear.Unequip(EquipSlot.Weapon).IsEmpty, "the sword slot gives nothing up");
            Assert.IsTrue(gear.Unequip(EquipSlot.Chest).IsEmpty, "nor the armour slot");
            Item other = new Item(ItemType.Sword, 5);
            Assert.AreEqual(other, gear.Equip(other), "another sword is handed back");
            Assert.AreEqual(new Item(ItemType.Sword, 3), gear[EquipSlot.Weapon]);
            Assert.AreEqual(damage, combat.AttackDamage, "the artifact's damage stays");
            foreach (EquipSlot s in new[] { EquipSlot.Helmet, EquipSlot.Gloves, EquipSlot.Boots, EquipSlot.Shield })
                Assert.IsTrue(gear.IsLocked(s), $"{s}: part of the armour set");
            Item extraShield = new Item(ItemType.Shield, 1);
            Assert.AreEqual(extraShield, gear.Equip(extraShield), "cannot wear a separate shield with Armor90");
        }

        [Test]
        public void ArmourSet_ReplacesThePieces_BlocksShieldAndLockedSlotStatLeaks()
        {
            float baseCd = combat.AttackCooldown;
            int baseHp = hp.MaxHealth;
            gear.Equip(new Item(ItemType.Helmet, 5));
            gear.Equip(new Item(ItemType.Armor, 5));
            gear.Equip(new Item(ItemType.Gloves, 5));
            gear.Equip(new Item(ItemType.Shield, 5));
            Assert.Greater(hp.MaxHealth, baseHp);
            Assert.Less(combat.AttackCooldown, baseCd);

            bag.Add(ArtifactType.Armor90);
            Assert.AreEqual(GameBalance.ArmorArtifactReduction, gear.DamageReduction, 1e-4f, "70% total: ignores pre-worn shield and armor pieces");
            Assert.AreEqual(baseHp, hp.MaxHealth, "locked Chest does not leak MaxHealth bonus");
            Assert.AreEqual(baseCd, combat.AttackCooldown, 1e-4f, "locked Gloves do not leak attack speed bonus");

            Item shield2 = new Item(ItemType.Shield, 2);
            Assert.AreEqual(shield2, gear.Equip(shield2), "refuses equipping another shield while Armor90 is worn");
            Assert.AreEqual(GameBalance.ArmorArtifactReduction, gear.DamageReduction, 1e-4f);
        }

        [Test]
        public void TwoShards_MakeOneOfTheirArtifacts()
        {
            bag.AddShard(ArtifactType.Wisdom);
            Assert.IsFalse(bag.CombineShards(), "Two shards are needed.");
            bag.AddShard(ArtifactType.Vampiric);
            Assert.IsTrue(bag.CombineShards());
            Assert.AreEqual(0, bag.Shards.Count);
            Assert.AreEqual(1, bag.Held.Count);
            Assert.That(bag.Held[0] == ArtifactType.Wisdom || bag.Held[0] == ArtifactType.Vampiric);
        }
    }
}
