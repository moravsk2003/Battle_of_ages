using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>A hero's experience from its own kills (docs/GAME_DESIGN.md §8), through the real kill event, before and after new levels.</summary>
    public class HeroKillXpTests
    {
        [Test]
        public void Kills_KeepGivingXp_PastEachNewLevel()
        {
            var heroObj = new GameObject("Hero", typeof(HealthComponent), typeof(CombatUnit));
            try
            {
                heroObj.AddComponent<Equipment>();
                UnitProgress.Setup(heroObj, UnitRank.General, hero: true);
                HeroProgress hero = heroObj.AddComponent<HeroProgress>();
                CombatUnit combat = heroObj.GetComponent<CombatUnit>();
                for (int i = 0; i < 60; i++) // 60 knights x 15 = 900: levels 2, 3 and 4 on the way
                {
                    var victim = new GameObject("Victim", typeof(HealthComponent), typeof(CombatUnit));
                    victim.AddComponent<Equipment>();
                    UnitProgress.Setup(victim, UnitRank.Knight);
                    combat.DeliverHit(victim.GetComponent<HealthComponent>(), 100000, ignoreArmor: true);
                    Object.DestroyImmediate(victim);
                }
                int total = hero.Xp;
                for (int l = 1; l < hero.Level; l++) total += HeroProgress.XpForLevelUp(l);
                Assert.AreEqual(60 * 15, total, "every kill counted, before and after each new level");
                Assert.AreEqual(4, hero.Level);
            }
            finally { Object.DestroyImmediate(heroObj); }
        }
    }
}
