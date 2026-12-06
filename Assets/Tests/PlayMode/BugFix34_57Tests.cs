using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using BattleOfAges.Combat;
using BattleOfAges.Managers;
using BattleOfAges.RTS;
using BattleOfAges.UI;
using static BattleOfAges.PlayModeTests.TestKit;

namespace BattleOfAges.PlayModeTests
{
    public class BugFix34_57Tests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            DestroyAll(spawned);
        }

        [UnityTest]
        public IEnumerator MeleeSwings_DoNotCreepForward()
        {
            Vector3 start = new Vector3(-4200f, 0f, -4200f);
            GroundBox(100f, start, spawned);
            Physics.SyncTransforms();

            var attacker = new GameObject("MeleeAttacker");
            attacker.transform.position = start;
            attacker.transform.rotation = Quaternion.identity;
            attacker.AddComponent<HealthComponent>().InitializeHealth(100);
            CombatUnit combat = attacker.AddComponent<CombatUnit>();
            combat.InitializeCombatStats(damage: 10, cooldown: 0.6f, range: 3f);
            spawned.Add(attacker);

            var target = new GameObject("DummyTarget");
            target.transform.position = start + Vector3.forward * 2f;
            HealthComponent targetHp = target.AddComponent<HealthComponent>();
            targetHp.InitializeHealth(1000);
            spawned.Add(target);

            yield return null;

            for (int i = 0; i < 3; i++)
            {
                combat.ResetAttackCooldown();
                Assert.IsTrue(combat.TryAttack(targetHp), $"swing {i} starts");
                yield return Run(0.6f);
            }

            Assert.Less(Vector3.Distance(attacker.transform.position, start), 0.01f,
                "melee attacks must not translate the unit forward");
        }

        [UnityTest]
        public IEnumerator WorkDirectiveButtons_DeselectUnits_StopKeepsSelection()
        {
            Vector3 origin = new Vector3(-4400f, 0f, -4400f);
            GroundBox(100f, origin, spawned);
            Physics.SyncTransforms();

            RtsUnitCommander commander = GameContext.Commander;
            if (commander == null)
            {
                var cmdGo = new GameObject("TestCommander");
                commander = cmdGo.AddComponent<RtsUnitCommander>();
                spawned.Add(cmdGo);
            }

            SelectedUnitUI panel = SelectedUnitUI.Instance;
            if (panel == null)
            {
                var uiGo = new GameObject("TestSelectedUnitUI", typeof(RectTransform));
                panel = uiGo.AddComponent<SelectedUnitUI>();
                spawned.Add(uiGo);
            }

            var workerGo = new GameObject("TestWorker");
            workerGo.transform.position = origin;
            workerGo.AddComponent<HealthComponent>().InitializeHealth(50);
            workerGo.AddComponent<CombatUnit>();
            RtsUnit unit = workerGo.AddComponent<RtsUnit>();
            unit.IsVillager = true;
            NpcResourceGatherer gatherer = workerGo.AddComponent<NpcResourceGatherer>();
            spawned.Add(workerGo);

            yield return null;
            yield return null;

            Button[] directiveButtons = panel.GetComponentsInChildren<Button>(true)
                .Where(b => b.name == "DirectiveBtn")
                .ToArray();
            Assert.AreEqual(5, directiveButtons.Length, "five work directive buttons on the unit panel");

            foreach (Button btn in directiveButtons)
            {
                commander.SelectOnly(unit);
                Assert.IsTrue(unit.IsSelected);
                btn.onClick.Invoke();
                Assert.AreEqual(0, commander.SelectedUnits.Count, "work directive button clears selection");
                Assert.IsFalse(unit.IsSelected, "unit is released so worker AI is not paused");
            }
            Assert.AreEqual(GatherDirective.Auto, gatherer.CurrentDirective, "last button sets Auto");

            Button stopBtn = panel.GetComponentsInChildren<Button>(true).First(b => b.name == "StopBtn");
            commander.SelectOnly(unit);
            stopBtn.onClick.Invoke();
            Assert.AreEqual(1, commander.SelectedUnits.Count, "Stop button keeps the unit selected");
            Assert.IsTrue(unit.IsSelected);
            Assert.AreEqual(GatherDirective.Idle, gatherer.CurrentDirective);

            commander.DeselectAll();
        }
    }
}
