using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.SaveLoad;

namespace BattleOfAges.Tests
{
    public class KingdomFoodTests
    {
        [TearDown]
        public void TearDown()
        {
            NpcKingdom.RemoveAll();
            KingdomRealm.Clear();
        }

        [Test]
        public void Economy_WorkersFeedThemselves_NoWorkersDrainsAndStarves()
        {
            var fed = new KingdomEconomy { HallLevel = 1, Food = GameBalance.FoodStart };
            fed.Tick(24f, workers: 10, population: 10, out int fedStarved);
            Assert.AreEqual(0, fedStarved);
            Assert.IsFalse(fed.Hungry);
            Assert.Greater(fed.Food, 0f, "working population produces enough food");

            var hungry = new KingdomEconomy { HallLevel = 1, Food = 0f };
            int born = hungry.Tick(GameBalance.StarveEveryHours * 2.1f, workers: 0, population: 5, out int starved);
            Assert.IsTrue(hungry.Hungry);
            Assert.AreEqual(0, born, "no births while hungry");
            Assert.AreEqual(2, starved, "one starves every StarveEveryHours");
        }

        [Test]
        public void CentralEmpire_DoesNotEatOrStarve()
        {
            var empire = new KingdomEconomy { HallLevel = 2, Free = true, Food = 0f };
            empire.Tick(48f, workers: 0, population: 20, out int starved);
            Assert.IsFalse(empire.Hungry);
            Assert.AreEqual(0, starved);
        }

        [Test]
        public void RealAndFarKingdom_StarveLowestRank_SpareKing_AndPersistFood()
        {
            NpcKingdom k = NpcKingdom.Found(new Vector3(500f, 0f, 500f), "Голодне", 0, 10, HeroClass.Tank);
            k.SetHallLevel(1);
            k.AddSubject(UnitRank.Person, k.Spot(), withModel: false);
            k.AddSubject(UnitRank.Knight, k.Spot(), withModel: false);
            k.Economy.Food = 0f;

            // Advance with 0 workers (put subjects out of home radius) so food stays 0
            foreach (HostileMobAI m in k.Subjects) m.transform.position = k.Home + Vector3.right * 100f;
            k.Advance(GameBalance.StarveEveryHours + 0.1f, 0f);
            Assert.IsTrue(k.King.Health.IsAlive, "king does not starve");
            Assert.AreEqual(1, k.Population, "lowest-rank person starved first");
            Assert.AreEqual(UnitRank.Knight, k.Subjects[0].GetComponent<UnitProgress>().Rank, "knight survived over person");

            // Save round-trip preserves food & starve clock, and legacy Food = -1 defaults to FoodStart
            k.Economy.Food = 13.5f;
            k.Economy.StarveClock = 1.2f;
            KingdomState saved = JsonUtility.FromJson<KingdomState>(JsonUtility.ToJson(k.ToState()));
            Assert.AreEqual(13.5f, saved.Food, 1e-3f);
            Assert.AreEqual(1.2f, saved.StarveClock, 1e-3f);

            saved.Food = -1f;
            NpcKingdom.RemoveAll();
            NpcKingdom restored = NpcKingdom.FromState(saved);
            Assert.AreEqual(GameBalance.FoodStart, restored.Economy.Food, 1e-3f, "old saves start with full food stock");

            // Far kingdom starvation removes lowest-rank subject
            KingdomState far = KingdomRealm.NewState(new Vector3(3000f, 0f, 3000f), "Далеке", false, 9, new System.Random(1));
            far.Subjects.Clear();
            far.Subjects.Add(new UnitState { Rank = (int)UnitRank.Knight });
            far.Subjects.Add(new UnitState { Rank = (int)UnitRank.Person });
            far.Armies.Add(new ArmyState { Units = new List<UnitState> { new UnitState(), new UnitState(), new UnitState(), new UnitState(), new UnitState(), new UnitState() } });
            far.Food = 0f;
            // 2 workers at home produce 0.2/hr, 8 total mouths eat 0.333/hr -> net drain, stays at 0 -> starves
            KingdomRealm.Advance(far, GameBalance.StarveEveryHours + 0.1f);
            Assert.AreEqual(1, far.Subjects.Count, "far kingdom starves one lowest-rank subject");
            Assert.AreEqual((int)UnitRank.Knight, far.Subjects[0].Rank, "knight kept over person");
        }
    }
}
