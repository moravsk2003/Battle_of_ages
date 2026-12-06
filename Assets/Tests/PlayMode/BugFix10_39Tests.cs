using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.Resources;
using BattleOfAges.SaveLoad;
using BattleOfAges.World;
using static BattleOfAges.PlayModeTests.TestKit;

namespace BattleOfAges.PlayModeTests
{
    public class BugFix10_39Tests
    {
        private readonly List<GameObject> spawned = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            DestroyAll(spawned);
            NpcKingdom.RemoveAll();
            KingdomRealm.Clear();
            ZoneMap.Clear();
            ZoneMap.ClearForeign();
            WorldPersistence.Clear();
        }

        [UnityTest]
        public IEnumerator WalledBotTown_DefendersHoldInsideRing_RatherThanRushingOut()
        {
            Vector3 site = new Vector3(3500f, 0f, -3500f);
            GroundBox(300f, site, spawned);
            Physics.SyncTransforms();

            NpcKingdom k = NpcKingdom.Found(site, "Фортеця", 0, 100, HeroClass.Tank);
            k.Economy.HallLevel = 3;
            HostileMobAI melee = k.AddSubject(UnitRank.Warrior, site + Vector3.right * 10f);
            HostileMobAI archer = k.AddSubject(UnitRank.Warrior, site + Vector3.right * 12f);
            archer.GetComponent<Equipment>().Equip(new Item(ItemType.Bow, 1));
            k.Town.RaiseAllNow();
            yield return null;

            Assert.IsTrue(k.Town.HasWalls, "hall III town has walls");
            Assert.IsTrue(melee.HoldsTownWalls);
            Assert.IsTrue(archer.HoldsTownWalls);

            // Enemy outside the wall ring at +X (beyond WallRingRadius ~61 m)
            var enemy = new GameObject("OutsideAttacker");
            enemy.transform.position = site + Vector3.right * (KingdomTown.WallRingRadius + 14f);
            HealthComponent enemyHp = enemy.AddComponent<HealthComponent>();
            enemyHp.InitializeHealth(500);
            spawned.Add(enemy);

            Vector3 meleeDest = melee.WalledDefenseDestination(enemyHp, ranged: false);
            Vector3 archerDest = archer.WalledDefenseDestination(enemyHp, ranged: true);
            Assert.IsTrue(k.Town.IsInsideRing(meleeDest, 1f), "melee defender holds inside the gate chokepoint");
            Assert.IsTrue(k.Town.IsInsideRing(archerDest, 1f), "archer stays behind the wall to shoot over it");

            melee.OrderAttack(enemyHp);
            archer.OrderAttack(enemyHp);
            yield return Run(2.5f);

            Assert.IsTrue(k.Town.IsInsideRing(melee.transform.position, 0f), "melee defender does not run outside the wall ring");
            Assert.IsTrue(k.Town.IsInsideRing(archer.transform.position, 0f), "archer defender stays inside the wall ring");
        }

        [UnityTest]
        public IEnumerator SharedWorld_PebbleSyncAndForeignZoneClearsLiveTrees()
        {
            Vector3 origin = new Vector3(-3600f, 0f, 3600f);
            GroundBox(100f, origin, spawned);
            Physics.SyncTransforms();

            // 1. Shared ore pebble sync via WorldPersistence
            GameObject pebbleGo = OrePebbleNode.CreatePebblePrefab("NetTestPebble");
            pebbleGo.transform.position = origin;
            spawned.Add(pebbleGo);
            OrePebbleNode pebble = pebbleGo.GetComponent<OrePebbleNode>();
            const string pebbleKey = "-56,56:p0";
            WorldPersistence.RegisterPebble(pebble, pebbleKey);
            yield return null;

            Assert.IsFalse(pebble.IsPickedUp);
            Assert.IsFalse(WorldPersistence.IsPebblePicked(pebbleKey));

            WorldPersistence.ApplyPickedPebble(pebbleKey);
            Assert.IsTrue(pebble.IsPickedUp, "remote pickup marks live pebble picked");
            Assert.IsTrue(WorldPersistence.IsPebblePicked(pebbleKey));
            Assert.IsFalse(pebbleGo.GetComponent<Collider>().enabled, "collider hidden on picked pebble");

            WorldSave snap = WorldPersistence.Capture();
            CollectionAssert.Contains(snap.PickedPebbles, pebbleKey, "picked pebble included in WorldSave");

            // 2. Foreign non-forest zone immediately clears standing trees in that cell (Forest leaves them)
            Vector3 fieldsPos = origin + new Vector3(16f, 0f, 0f);
            Vector3 forestPos = origin + new Vector3(32f, 0f, 0f);
            var fieldsTreeGo = new GameObject("LiveTreeFields", typeof(ResourceNodeTree));
            fieldsTreeGo.transform.position = fieldsPos;
            spawned.Add(fieldsTreeGo);
            var forestTreeGo = new GameObject("LiveTreeForest", typeof(ResourceNodeTree));
            forestTreeGo.transform.position = forestPos;
            spawned.Add(forestTreeGo);

            WorldPersistence.RegisterTree(fieldsTreeGo.GetComponent<ResourceNodeTree>(), "test:fields");
            WorldPersistence.RegisterTree(forestTreeGo.GetComponent<ResourceNodeTree>(), "test:forest");
            yield return null;

            ZoneMap.SetForeign(ZoneMap.CellOf(fieldsPos), ZoneType.Fields);
            ZoneMap.SetForeign(ZoneMap.CellOf(forestPos), ZoneType.Forest);

            Assert.IsFalse(fieldsTreeGo.activeSelf, "standing tree in a foreign Fields cell is cleared immediately");
            Assert.IsTrue(forestTreeGo.activeSelf, "standing tree in a foreign Forest cell stays standing");
        }
    }
}
