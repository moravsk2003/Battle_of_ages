using NUnit.Framework;
using BattleOfAges.Combat;

namespace BattleOfAges.Tests
{
    /// <summary>A target's price and the table of priorities "rank × weapon" (docs/GAME_DESIGN.md §11.5).</summary>
    [TestFixture]
    public class TargetPriorityTests
    {
        private static readonly PrioritySet Balanced = new PrioritySet();

        [Test]
        public void ACrowdedEnemy_CostsMore_ThanAFreeOneALittleFurther()
        {
            float crowded = TargetPriorities.Cost(Balanced, 5f, 2, TargetKind.Warrior, 1f);
            float free = TargetPriorities.Cost(Balanced, 8f, 0, TargetKind.Warrior, 1f);
            Assert.Less(free, crowded, "two on it already: the free one 3 m further is taken");
            float alone = TargetPriorities.Cost(Balanced, 20f, 0, TargetKind.Warrior, 1f);
            Assert.Less(crowded, alone, "no hard cap: with no free one near, they join the crowd");
        }

        [Test]
        public void TheHero_HasNoCrowdPenalty_TheyGoForHimTogether()
        {
            Assert.AreEqual(5f, TargetPriorities.Cost(Balanced, 5f, 10, TargetKind.Hero, 1f), 1e-4f);
        }

        [Test]
        public void HuntingTheHero_TakesHimOverANearerWarrior()
        {
            PrioritySet hunt = TargetPriorities.TableOf(TargetPriorities.Preset.HeroHunt).Common;
            Assert.Less(TargetPriorities.Cost(hunt, 15f, 0, TargetKind.Hero, 2f), TargetPriorities.Cost(hunt, 5f, 0, TargetKind.Warrior, 1f));
        }

        [Test]
        public void Strength_GoesForTheStrong_OrFinishesTheWeak()
        {
            var strong = new PrioritySet { Strength = 1f };
            var weak = new PrioritySet { Strength = -1f };
            Assert.Less(TargetPriorities.Cost(strong, 6f, 0, TargetKind.Warrior, 2f), TargetPriorities.Cost(strong, 6f, 0, TargetKind.Warrior, 0.5f));
            Assert.Less(TargetPriorities.Cost(weak, 6f, 0, TargetKind.Warrior, 0.5f), TargetPriorities.Cost(weak, 6f, 0, TargetKind.Warrior, 2f));
        }

        [Test]
        public void SparingWorkers_PutsThemLast()
        {
            PrioritySet spare = TargetPriorities.TableOf(TargetPriorities.Preset.SpareWorkers).Common;
            Assert.Greater(TargetPriorities.Cost(spare, 3f, 0, TargetKind.Worker, 1f), TargetPriorities.Cost(spare, 10f, 0, TargetKind.Warrior, 1f));
        }

        [Test]
        public void ACell_InheritsTheCommonSet_UntilItHasItsOwn()
        {
            var t = new PriorityTable();
            t.Common.Distance = 1.5f;
            Assert.AreSame(t.Common, t.For(UnitRank.Knight, WeaponKind.Melee));
            Assert.IsFalse(t.Overridden(UnitRank.Knight, WeaponKind.Melee));

            var own = new PrioritySet();
            own.Kind[(int)TargetKind.Hero] = 2;
            t.Set(UnitRank.Knight, WeaponKind.Melee, own);
            Assert.IsTrue(t.Overridden(UnitRank.Knight, WeaponKind.Melee));
            Assert.AreEqual(2, t.For(UnitRank.Knight, WeaponKind.Melee).KindOf(TargetKind.Hero));
            Assert.AreSame(t.Common, t.For(UnitRank.Knight, WeaponKind.Bow), "the other weapon still inherits");

            t.Reset(UnitRank.Knight, WeaponKind.Melee);
            Assert.AreSame(t.Common, t.For(UnitRank.Knight, WeaponKind.Melee));
        }

        [Test]
        public void ArchersOnArchers_ChangesOnlyTheBowColumn()
        {
            PriorityTable t = TargetPriorities.TableOf(TargetPriorities.Preset.ArchersOnArchers);
            for (int r = 0; r < PriorityTable.Ranks; r++)
            {
                Assert.AreEqual(2, t.For((UnitRank)r, WeaponKind.Bow).KindOf(TargetKind.Archer));
                Assert.IsTrue(t.For((UnitRank)r, WeaponKind.Melee).Plain);
            }
        }

        [Test]
        public void ATable_SurvivesASave_AndBadNumbersAreClamped()
        {
            var t = new PriorityTable();
            t.Common.Crowd = 0.5f;
            var own = new PrioritySet { Distance = 2f };
            own.Kind[(int)TargetKind.Archer] = 1;
            t.Set(UnitRank.Warrior, WeaponKind.Bow, own);
            PriorityTable back = PriorityTable.FromJson(UnityEngine.JsonUtility.ToJson(t));
            Assert.AreEqual(0.5f, back.Common.Crowd, 1e-5f);
            Assert.IsTrue(back.Overridden(UnitRank.Warrior, WeaponKind.Bow));
            Assert.IsTrue(back.For(UnitRank.Warrior, WeaponKind.Bow).SameAs(own));

            PriorityTable bad = PriorityTable.FromJson("{\"Common\":{\"Distance\":9,\"Crowd\":-3,\"Strength\":4,\"Kind\":[7,-9]}}");
            Assert.AreEqual(PrioritySet.MaxWeight, bad.Common.Distance);
            Assert.AreEqual(0f, bad.Common.Crowd);
            Assert.AreEqual(1f, bad.Common.Strength);
            Assert.AreEqual(PrioritySet.Kinds, bad.Common.Kind.Length);
            Assert.AreEqual(PrioritySet.MaxKind, bad.Common.Kind[0]);
            Assert.AreEqual(PrioritySet.MinKind, bad.Common.Kind[1]);
            Assert.IsTrue(PriorityTable.FromJson("not json").Common.Plain, "a broken save: balanced");
        }

        [Test]
        public void WithoutAHeadquarters_EveryoneFightsBalanced()
        {
            var t = new PriorityTable();
            t.Common.Kind[(int)TargetKind.Hero] = 2;
            TargetPriorities.SetPlayerTable(t);
            try
            {
                Assert.AreSame(TargetPriorities.Balanced, TargetPriorities.SetFor(RTS.UnitSpatialGrid.TeamPlayer, UnitRank.Warrior, false));
                Assert.AreSame(TargetPriorities.Balanced, TargetPriorities.SetFor(RTS.UnitSpatialGrid.TeamHostile, UnitRank.Warrior, false));
            }
            finally { TargetPriorities.SetPlayerTable(null); }
        }
    }
}
