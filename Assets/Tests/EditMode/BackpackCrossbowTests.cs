using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;

namespace BattleOfAges.Tests
{
    /// <summary>
    /// The backpack (chest slot: a worker carries GameBalance.CarryBase + its level per trip) and the crossbow (opened by
    /// the first world epoch, no levels, always CrossbowDamage, slow), the author's word 2026-11-22.
    /// </summary>
    [TestFixture]
    public class BackpackCrossbowTests
    {
        private int epochBefore;

        [SetUp] public void Remember() { epochBefore = CentralEmpire.WorldEpoch; CentralEmpire.WorldEpoch = 0; }
        [TearDown] public void Restore() => CentralEmpire.WorldEpoch = epochBefore;

        [Test]
        public void ABackpack_GoesOnTheChest_AndAddsItsLevelToTheLoad()
        {
            Assert.AreEqual(4, GameBalance.CarryBase, "one load of 4 for wood, pebbles and the mine");
            Assert.AreEqual(EquipSlot.Chest, new Item(ItemType.Backpack, 1).Slot, "in the armour's slot");
            Assert.AreEqual(4, ItemStatCalculator.CarryCapacity(Item.None));
            Assert.AreEqual(4, ItemStatCalculator.CarryCapacity(new Item(ItemType.Armor, 5)), "armour carries nothing more");
            Assert.AreEqual(5, ItemStatCalculator.CarryCapacity(new Item(ItemType.Backpack, 1)));
            Assert.AreEqual(9, ItemStatCalculator.CarryCapacity(new Item(ItemType.Backpack, 5)), "+1 a level");
            Assert.AreEqual(0f, ItemStatCalculator.DamageReduction(new Item(ItemType.Backpack, 5)), "no armour in it");
            Assert.AreEqual(0f, ItemStatCalculator.HealthBonus(new Item(ItemType.Backpack, 5)));

            var go = new GameObject("Carrier");
            try
            {
                Equipment gear = go.AddComponent<Equipment>();
                gear.SetBaseStats(20, 2, 2f, 1.5f);
                Assert.AreEqual(4, gear.CarryCapacity);
                gear.Equip(new Item(ItemType.Backpack, 3));
                Assert.AreEqual(7, gear.CarryCapacity);
                Item off = gear.Equip(new Item(ItemType.Armor, 2));
                Assert.AreEqual(ItemType.Backpack, off.Type, "armour and a backpack take the same slot");
                Assert.AreEqual(4, gear.CarryCapacity);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void TheCrossbow_OpensWithTheFirstEpoch_AtItsOwnPrice()
        {
            Assert.IsFalse(ItemTypeNames.Open(ItemType.Crossbow), "shut before the empire falls");
            Assert.IsTrue(ItemTypeNames.Open(ItemType.Sword));
            CentralEmpire.WorldEpoch = 1;
            Assert.IsTrue(ItemTypeNames.Open(ItemType.Crossbow));
            Assert.IsFalse(ItemTypeNames.HasLevels(ItemType.Crossbow), "one crossbow, no levels");
            Assert.AreEqual("Арбалет", ItemTypeNames.FullName(ItemType.Crossbow, 1));

            ItemStatCalculator.Cost c = ItemStatCalculator.Recipe(ItemType.Crossbow, 1);
            Assert.AreEqual(5, c.Wood, "5 wood");
            Assert.AreEqual(3, c.Ore); Assert.AreEqual(1, c.Tier, "3 ore of tier I");
            Assert.AreEqual(2, c.Ore2); Assert.AreEqual(0, c.Tier2, "2 ore of tier 0");
            Assert.IsTrue(ItemStatCalculator.Covers(null, c), "(no stock in a test: nothing to check)");
        }

        [Test]
        public void TheCrossbow_HitsForFour_WhoeverShoots_AndSlowly()
        {
            var go = new GameObject("Shooter");
            try
            {
                Equipment gear = go.AddComponent<Equipment>();
                foreach (int strength in new[] { 2, 4, 10, 25 })
                {
                    gear.SetBaseStats(40, strength, 2f, 1.5f);
                    gear.Equip(new Item(ItemType.Crossbow, 1));
                    Assert.AreEqual(GameBalance.CrossbowDamage, gear.Damage, $"strength {strength}: always 4");
                }
                Assert.AreEqual(4, GameBalance.CrossbowDamage);
                Assert.GreaterOrEqual(gear.Range, ItemStatCalculator.BOW_RANGE, "shoots as far as a bow");
                float crossbow = gear.Cooldown;
                gear.Equip(new Item(ItemType.Bow, 1));
                Assert.Greater(crossbow, gear.Cooldown * 1.9f, "twice as slow as a bow to shoot again");
                Assert.IsTrue(gear.HasShooter);
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
