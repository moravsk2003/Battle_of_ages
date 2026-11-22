using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;

namespace BattleOfAges.Tests
{
    /// <summary>
    /// World epochs (docs/GAME_DESIGN.md §10.4, the author's word 2026-11-22): the world starts at level V; each fall of
    /// the Central Empire opens one level more — epoch 1 opens gear VI (made of ore V), town hall VI and walls VI.
    /// </summary>
    [TestFixture]
    public class WorldEpochTests
    {
        private int epochBefore, wallsBefore, conquestsBefore;
        private bool byConquestBefore;

        [SetUp]
        public void Remember()
        {
            epochBefore = CentralEmpire.WorldEpoch; wallsBefore = Fortifications.Level;
            conquestsBefore = CentralEmpire.Conquests; byConquestBefore = CentralEmpire.EpochByConquest;
            CentralEmpire.WorldEpoch = 0; CentralEmpire.Conquests = 0; CentralEmpire.EpochByConquest = false;
        }

        [TearDown]
        public void Restore()
        {
            CentralEmpire.WorldEpoch = epochBefore; Fortifications.Level = wallsBefore;
            CentralEmpire.Conquests = conquestsBefore; CentralEmpire.EpochByConquest = byConquestBefore;
        }

        [Test]
        public void TheEmpire_DestroyingAFifthOfTheKingdoms_OpensAnEpoch()
        {
            Assert.AreEqual(2, CentralEmpire.ConquestsForEpoch(10), "20% of 10");
            Assert.AreEqual(3, CentralEmpire.ConquestsForEpoch(11), "rounded up");
            Assert.AreEqual(1, CentralEmpire.ConquestsForEpoch(2), "at least one");
            CentralEmpire.EmpireConquered(10);
            Assert.AreEqual(0, CentralEmpire.WorldEpoch, "one of ten is not yet a fifth");
            CentralEmpire.EmpireConquered(10);
            Assert.AreEqual(1, CentralEmpire.WorldEpoch, "the second of ten opens the epoch");
            Assert.AreEqual(6, CentralEmpire.OpenLevel);
            CentralEmpire.EmpireConquered(10);
            CentralEmpire.EmpireConquered(10);
            Assert.AreEqual(1, CentralEmpire.WorldEpoch, "more conquests by the same empire open no more");
        }

        [Test]
        public void BothTriggers_WhicheverFirst()
        {
            CentralEmpire.EmpireConquered(10);
            CentralEmpire.EmpireConquered(10);
            CentralEmpire.EmpireFell();
            Assert.AreEqual(1, CentralEmpire.WorldEpoch, "its conquests opened the epoch: its fall opens none more");
            Assert.AreEqual(0, CentralEmpire.Conquests, "the next empire counts afresh");
            CentralEmpire.EmpireFell();
            Assert.AreEqual(2, CentralEmpire.WorldEpoch, "an empire that fell before its 20% opens one by its fall");
        }

        [Test]
        public void TheWorldStartsAtLevelFive()
        {
            Assert.AreEqual(5, CentralEmpire.OpenLevel);
            Assert.AreEqual(5, ItemStatCalculator.OpenMaxLevel, "gear up to V");
            Assert.AreEqual(5, TownHall.MaxLevel, "hall up to V");
            Assert.AreEqual(5, Fortifications.MaxLevel, "walls up to V");
            Fortifications.Level = 6;
            Assert.AreEqual(5, Fortifications.Level, "walls VI are shut before the empire falls");
            Assert.IsFalse(Fortifications.CanUpgrade(out string why));
            StringAssert.Contains("епоха", why, "the player is told what opens the next level");
        }

        [Test]
        public void TheFirstEpoch_OpensLevelSix_OnOreFive()
        {
            CentralEmpire.WorldEpoch = 1;
            Assert.AreEqual(6, ItemStatCalculator.OpenMaxLevel);
            Assert.AreEqual(5, ItemStatCalculator.CalculateRequiredOreTier(6), "gear VI is made of ore V (adamantite)");
            Assert.AreEqual(6, new Item(ItemType.Sword, 6).Level, "an item VI keeps its level");
            Assert.AreEqual(2.2f, ItemStatCalculator.WeaponDamageMultiplier(new Item(ItemType.Sword, 6)), 1e-4f, "+20% a level: sword VI x2.2");
            StringAssert.StartsWith("Адамантитов", ItemTypeNames.MaterialName(ItemType.Sword, 6));
            Assert.AreEqual("VI", ItemTypeNames.Roman(6), "tabs, hall and item names read VI");
            Assert.AreEqual("XX", ItemTypeNames.Roman(CentralEmpire.TopLevel));

            Assert.AreEqual(6, TownHall.MaxLevel);
            TownHall.UpgradeCost(6, out int wood, out int ore, out int tier);
            Assert.AreEqual(450, wood);
            Assert.AreEqual(25, ore);
            Assert.AreEqual(5, tier, "hall VI needs ore V+");
            Assert.AreEqual(115, TownHall.CapForLevel(6));
            Assert.Greater(GameBalance.TownHallHealth[6], GameBalance.TownHallHealth[5]);

            Assert.AreEqual(6, Fortifications.MaxLevel);
            Fortifications.UpgradeCost(6, out wood, out ore, out tier);
            Assert.AreEqual(380, wood);
            Assert.AreEqual(32, ore);
            Assert.AreEqual(5, tier, "walls VI need ore V+");
            Fortifications.Level = 6;
            Assert.AreEqual(0.6f, Fortifications.DamageBonus, 1e-4f, "walls VI: +60%");
        }

        [Test]
        public void EachEpoch_OpensOneLevelMore()
        {
            int lastCap = TownHall.CapForLevel(5);
            for (int epoch = 1; epoch <= 4; epoch++)
            {
                CentralEmpire.WorldEpoch = epoch;
                int top = 5 + epoch;
                Assert.AreEqual(top, ItemStatCalculator.OpenMaxLevel, $"epoch {epoch}");
                Assert.AreEqual(top, TownHall.MaxLevel, $"epoch {epoch}");
                Assert.Greater(TownHall.CapForLevel(top), lastCap, $"hall {top} holds more people");
                TownHall.UpgradeCost(top, out int wood, out int ore, out int tier);
                Assert.AreEqual(top - 1, tier);
                Assert.Greater(wood, GameBalance.TownHallWood[top - 1]);
                Assert.Greater(ore, GameBalance.TownHallOre[top - 1]);
                lastCap = TownHall.CapForLevel(top);
            }
        }

        [Test]
        public void ASavedHallVI_KeepsItsLevel_WhateverOrderTheSaveComesIn()
        {
            GameObject go = TownHall.CreatePrefab("EpochHall");
            try
            {
                TownHall hall = go.GetComponent<TownHall>();
                hall.Level = 6; // a save restores halls before the world epoch
                Assert.AreEqual(6, hall.Level);
                Assert.IsFalse(hall.CanUpgrade(out string why), "VII is shut at epoch 0");
                StringAssert.Contains("VII", why);
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
