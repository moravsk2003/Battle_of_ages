using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.RTS;

namespace BattleOfAges.Tests
{
    /// <summary>The pull of a battle: ±5% for a side's units moving to or from its enemies, only while they fight (§11.1).</summary>
    [TestFixture]
    public class BattleFrontTests
    {
        private readonly List<GameObject> objects = new List<GameObject>();
        private readonly List<int> ids = new List<int>();

        [TearDown]
        public void TearDown()
        {
            foreach (int id in ids) UnitSpatialGrid.Unregister(id);
            ids.Clear();
            foreach (GameObject g in objects) Object.DestroyImmediate(g);
            objects.Clear();
            BattleFront.Recompute();
        }

        private void Agent(Vector3 position, int team)
        {
            var go = new GameObject("Agent", typeof(HealthComponent));
            go.transform.position = position;
            HealthComponent hp = go.GetComponent<HealthComponent>();
            hp.InitializeHealth(100);
            objects.Add(go);
            ids.Add(UnitSpatialGrid.Register(hp, hp, team, 0.4f));
        }

        [Test]
        public void InBattle_TowardsTheEnemyIsFaster_AwayIsSlower()
        {
            Agent(new Vector3(0f, 0f, 0f), UnitSpatialGrid.TeamPlayer);
            Agent(new Vector3(0f, 0f, 1f), UnitSpatialGrid.TeamPlayer);
            Agent(new Vector3(0f, 0f, 15f), UnitSpatialGrid.TeamHostile); // 15 m north: within the battle radius
            BattleFront.Recompute();

            Assert.IsTrue(BattleFront.InBattle(UnitSpatialGrid.TeamPlayer));
            Assert.AreEqual(1f + GameBalance.BattlePull, BattleFront.Factor(UnitSpatialGrid.TeamPlayer, Vector3.forward), 1e-4f, "Towards the enemy: +BattlePull.");
            Assert.AreEqual(1f - GameBalance.BattlePull, BattleFront.Factor(UnitSpatialGrid.TeamPlayer, Vector3.back), 1e-4f, "Away: -BattlePull.");
            Assert.AreEqual(1f, BattleFront.Factor(UnitSpatialGrid.TeamPlayer, Vector3.right), 1e-4f, "Sideways: no change.");
            Assert.AreEqual(1f + GameBalance.BattlePull, BattleFront.Factor(UnitSpatialGrid.TeamHostile, Vector3.back), 1e-4f, "The other side is pulled the other way.");
            Assert.AreEqual(0.07f, GameBalance.BattlePull, 1e-5f);
        }

        [Test]
        public void AntiKite_MeleeHitSlowsTargetBy6Percent_AndRangedShotsStackGentleKiteFatigue()
        {
            var attackerObj = new GameObject("Attacker", typeof(HealthComponent), typeof(CombatUnit));
            var targetObj = new GameObject("Target", typeof(HealthComponent), typeof(CombatUnit));
            objects.Add(attackerObj);
            objects.Add(targetObj);

            CombatUnit attacker = attackerObj.GetComponent<CombatUnit>();
            CombatUnit target = targetObj.GetComponent<CombatUnit>();
            attackerObj.GetComponent<HealthComponent>().InitializeHealth(100);
            targetObj.GetComponent<HealthComponent>().InitializeHealth(100);
            attacker.InitializeCombatStats(10, 0f, 3f);
            target.InitializeCombatStats(10, 0f, 20f); // ranged target

            float baseSpeed = target.BaseMoveSpeed;
            Assert.AreEqual(1f, target.MeleeHitSlowFactor, 1e-5f);
            Assert.AreEqual(0f, target.KiteFatigue, 1e-5f);

            // Melee hit slows target by MeleeHitSlowShare (6%)
            Assert.IsTrue(attacker.TryAttack(targetObj.GetComponent<HealthComponent>()));
            PendingHits.FlushAll();
            Assert.AreEqual(1f - GameBalance.MeleeHitSlowShare, target.MeleeHitSlowFactor, 1e-5f);
            Assert.AreEqual(baseSpeed * (1f - GameBalance.MeleeHitSlowShare), target.MoveSpeed, 1e-3f);

            // Ranged shots gently stack kite fatigue up to KiteFatigueMax
            for (int i = 0; i < 10; i++) target.AddKiteFatigue();
            Assert.AreEqual(GameBalance.KiteFatigueMax, target.KiteFatigue, 1e-5f);
            Assert.AreEqual(baseSpeed * (1f - GameBalance.MeleeHitSlowShare) * (1f - GameBalance.KiteFatigueMax), target.MoveSpeed, 1e-3f);
        }

        [Test]
        public void NoBattle_NoPull()
        {
            Agent(new Vector3(0f, 0f, 0f), UnitSpatialGrid.TeamPlayer);
            Agent(new Vector3(0f, 0f, 200f), UnitSpatialGrid.TeamHostile); // far beyond the battle radius
            BattleFront.Recompute();

            Assert.IsFalse(BattleFront.InBattle(UnitSpatialGrid.TeamPlayer));
            Assert.AreEqual(1f, BattleFront.Factor(UnitSpatialGrid.TeamPlayer, Vector3.back), 1e-5f);
        }
    }
}
