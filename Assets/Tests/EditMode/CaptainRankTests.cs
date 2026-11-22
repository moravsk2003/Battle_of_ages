using NUnit.Framework;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.SaveLoad;
using BattleOfAges.Utils;

namespace BattleOfAges.Tests
{
    /// <summary>The captain (§11.1, 2026-11-22): between the knight and the general, 160 HP and 16 strength, its own look; saves from before it keep their generals.</summary>
    public class CaptainRankTests
    {
        [Test]
        public void Captain_StandsBetweenKnightAndGeneral()
        {
            Assert.AreEqual(UnitRank.Knight + 1, UnitRank.Captain);
            Assert.AreEqual(UnitRank.Captain + 1, UnitRank.General);
            Assert.AreEqual(160, UnitRanks.Health(UnitRank.Captain));
            Assert.AreEqual(16, UnitRanks.Strength(UnitRank.Captain));
            Assert.AreEqual(HumanoidModelBuilder.HumanType.Captain, RankLooks.ModelFor(UnitRank.Captain));
            Assert.AreEqual(UnitRank.Captain, RankLooks.RankOf(HumanoidModelBuilder.HumanType.Captain));
            Assert.Greater(UnitProgress.XpToPromote(UnitRank.Knight), 0, "a knight earns its captaincy in battle");
            Assert.Greater(UnitProgress.XpToPromote(UnitRank.Captain), 0, "and a captain its generalship");
            Assert.Greater(GameBalance.WorkPromotion(UnitRank.Captain), 0f);
            Assert.Greater(NpcKingdom.PromotionChance(UnitRank.Knight, 5, false, 1.0), NpcKingdom.PromotionChance(UnitRank.Captain, 5, false, 1.0),
                           "a kingdom trains captains sooner than generals");
        }

        [Test]
        public void ASaveFromBeforeTheCaptain_KeepsItsGenerals()
        {
            var d = new SaveData { Version = 2 };
            d.Units.Add(new UnitSave { Name = "g", Rank = 3 });
            d.Units.Add(new UnitSave { Name = "k", Rank = 2 });
            d.Units.Add(new UnitSave { Name = "old", Rank = -1 });
            var k = new KingdomState { Name = "Старе" };
            k.King = new UnitState { Rank = 3 };
            k.Subjects.Add(new UnitState { Rank = 3 });
            k.Subjects.Add(new UnitState { Rank = 1 });
            k.Armies.Add(new ArmyState());
            k.Armies[0].Units.Add(new UnitState { Rank = 3 });
            d.KingdomStates.Add(k);
            var table = new PriorityTable();
            table.Set(UnitRank.Captain, WeaponKind.Melee, new PrioritySet()); // as an old save's general cell: rank 3
            d.TargetPriorities = JsonUtility.ToJson(table);

            SaveSystem.Migrate(d);

            Assert.AreEqual(SaveData.CurrentVersion, d.Version);
            Assert.AreEqual((int)UnitRank.General, d.Units[0].Rank);
            Assert.AreEqual((int)UnitRank.Knight, d.Units[1].Rank);
            Assert.AreEqual(-1, d.Units[2].Rank, "an older unit with no rank stays so");
            Assert.AreEqual((int)UnitRank.General, d.KingdomStates[0].King.Rank);
            Assert.AreEqual((int)UnitRank.General, d.KingdomStates[0].Subjects[0].Rank);
            Assert.AreEqual((int)UnitRank.Warrior, d.KingdomStates[0].Subjects[1].Rank);
            Assert.AreEqual((int)UnitRank.General, d.KingdomStates[0].Armies[0].Units[0].Rank);
            Assert.IsTrue(PriorityTable.FromJson(d.TargetPriorities).Overridden(UnitRank.General, WeaponKind.Melee));

            SaveSystem.Migrate(d);
            Assert.AreEqual((int)UnitRank.General, d.Units[0].Rank, "once only");
        }
    }
}
