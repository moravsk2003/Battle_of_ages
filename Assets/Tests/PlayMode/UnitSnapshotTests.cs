using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.Net;
using BattleOfAges.RTS;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>M8 step 3: units through a real socket: the player sees them where they are, as hurt as they are, gone when they fall, at the size the wire can take.</summary>
    public class UnitSnapshotTests
    {
        private const ushort Port = 27778;
        private static readonly Vector3 Far = new Vector3(5100f, 0f, -5100f);
        private NetLink host, client;
        private RemoteUnits remote;

        [TearDown]
        public void Teardown()
        {
            client?.Dispose();
            host?.Dispose();
            client = host = null;
            if (remote != null) Object.Destroy(remote.gameObject);
            NpcKingdom.RemoveAll();
        }

        [Test]
        public void ARow_ComesBackAsItWent()
        {
            var row = new UnitRow { Id = 4097, X = 12345, Z = 54321, Yaw = 200, Health = 150, Rank = 2, Team = 7, Gear = 25 };
            var bytes = new byte[UnitRow.Bytes];
            row.Write(bytes, 0);
            UnitRow back = UnitRow.Read(bytes, 0);
            Assert.AreEqual(row, back);
            Assert.AreEqual(100f, UnitSnapshotWriter.Unquantize(UnitSnapshotWriter.Quantize(100f)), 0.3f, "a quarter of a metre");
            Assert.AreEqual(-7000f, UnitSnapshotWriter.Unquantize(UnitSnapshotWriter.Quantize(-7000f)), 0.3f);
        }

        private IEnumerator Connect()
        {
            host = NetLink.Host(Port);
            client = NetLink.Join("127.0.0.1", Port);
            bool joined = false;
            host.Connected += _ => joined = true;
            remote = new GameObject("RemoteUnitsTest").AddComponent<RemoteUnits>();
            remote.WithModels = false;
            client.Received += (_, channel, data, length) => { if (channel == NetChannel.Fast) remote.Apply(data, length); };
            yield return TestKit.UntilReal(() => joined, 5f, () => { host.Poll(); client.Poll(); });
            Assert.IsTrue(joined);
        }

        private IEnumerator Run(UnitSnapshotWriter writer, float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end)
            {
                host.Poll();
                writer.Tick(host, Time.realtimeSinceStartup);
                client.Poll();
                yield return null;
            }
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator ThePlayer_SeesTheUnits_WhereTheyAre_AndLosesThemWhenTheyFall()
        {
            yield return Connect();
            NpcKingdom k = NpcKingdom.Found(Far, "Видимі", 0);
            k.enabled = false;
            HostileMobAI one = k.AddSubject(UnitRank.Knight, k.Home + new Vector3(6f, 0f, 0f));
            HostileMobAI two = k.AddSubject(UnitRank.Warrior, k.Home + new Vector3(-6f, 0f, 3f));
            yield return null;
            var writer = new UnitSnapshotWriter();
            yield return Run(writer, 1f);

            int idOne = one.GridId, idTwo = two.GridId;
            Assert.IsTrue(remote.TryGet(0, (ushort)idOne, out Vector3 seen, out int share), "it has come");
            Vector3 off = seen - one.transform.position;
            off.y = 0f;
            // shown up to a send interval plus the render delay (0.15 s) behind: a running knight (6.7 m/s) is over a metre on
            Assert.Less(off.magnitude, Mathf.Max(1f, one.Combat.MoveSpeed * (UnitSnapshotWriter.Interval + 0.15f)), "where it is");
            Assert.AreEqual(200, share, "whole");

            one.Health.TakeDamage(one.Health.MaxHealth / 2, ignoreArmor: true);
            yield return Run(writer, 0.6f);
            Assert.IsTrue(remote.TryGet(0, (ushort)idOne, out _, out share));
            Assert.AreEqual(100f, share, 5f, "hurt as it is hurt");

            two.Health.TakeDamage(int.MaxValue / 2, ignoreArmor: true);
            yield return Run(writer, 1f);
            Assert.IsFalse(remote.TryGet(0, (ushort)idTwo, out _, out _), "fallen, it is gone");
            // (a body in the grid is not sent on by the one who shows it)
            int rows = writer.RowsSent;
            one.Health.Heal(1);
            yield return Run(writer, 0.3f);
            Assert.Less(writer.RowsSent - rows, 10, "only what it simulates, not the bodies it shows");
        }

        /// <summary>Testers: a hero's jump did not show, and one standing on another's head was inside him on the other machine.</summary>
        [UnityTest, Timeout(60000)]
        public IEnumerator AHeroAboveTheGround_IsSeenAboveIt()
        {
            yield return Connect();
            var heroObj = new GameObject("LiftHero");
            CharacterController cc = heroObj.AddComponent<CharacterController>();
            cc.height = 2f; cc.center = new Vector3(0f, 1f, 0f);
            HealthComponent hp = heroObj.AddComponent<HealthComponent>();
            float ground = RtsUnit.GetTerrainHeight(Far);
            heroObj.transform.position = Far + Vector3.up * (ground + 1.8f); // on a head
            try
            {
                var writer = new UnitSnapshotWriter { Hero = hp };
                yield return Run(writer, 1f);
                Assert.IsTrue(remote.TryGet(0, UnitSnapshotWriter.HeroId, out Vector3 seen, out _), "the hero has come");
                Assert.AreEqual(ground + 1.8f, seen.y, 0.1f, "up where it stands");

                heroObj.transform.position = Far + Vector3.up * ground; // down again
                yield return Run(writer, 1f);
                Assert.IsTrue(remote.TryGet(0, UnitSnapshotWriter.HeroId, out seen, out _));
                Assert.AreEqual(ground, seen.y, 0.05f, "on the ground");
            }
            finally { Object.Destroy(heroObj); }
        }

        [UnityTest, Timeout(60000)]
        public IEnumerator UnitsAtRest_CostLittle_AndAMovingCrowd_FitsThePackets()
        {
            yield return Connect();
            var crowd = new System.Collections.Generic.List<GameObject>();
            for (int i = 0; i < 300; i++)
            {
                // At rest: no AI, only a place in the grid
                var go = new GameObject("Crowd_" + i, typeof(HealthComponent), typeof(CombatUnit));
                go.transform.position = Far + new Vector3(i % 20 * 2f, 0f, 300f + i / 20 * 2f);
                HealthComponent hp = go.GetComponent<HealthComponent>();
                hp.InitializeHealth(100);
                UnitSpatialGrid.Register(go.GetComponent<CombatUnit>(), hp, UnitSpatialGrid.TeamKingdomFirst, 0.4f);
                crowd.Add(go);
            }
            yield return null;
            var writer = new UnitSnapshotWriter();
            yield return Run(writer, 1f);
            Assert.GreaterOrEqual(remote.Count, 300, "a crowd bigger than one packet has come whole");
            Assert.Greater(300, UnitSnapshotWriter.RowsPerPacket);

            int before = writer.RowsSent;
            yield return Run(writer, 1f);
            int quiet = writer.RowsSent - before;
            foreach (GameObject go in crowd) { go.GetComponent<HealthComponent>().TakeDamage(int.MaxValue / 2, ignoreArmor: true); Object.Destroy(go); }
            Assert.Less(quiet, 60, "at rest it says next to nothing");
        }

        [UnityTest]
        public IEnumerator ABlowOfThePlayersOwnUnit_SaysWhoStruck()
        {
            // The striker of a blow at another player's unit goes by its grid number (the one the snapshots carry), so a
            // kill comes back to it: the player's own units went unnamed and never got the experience (KNOWN_ISSUES 55)
            var go = new GameObject("OwnSoldier");
            go.transform.position = Far + new Vector3(3f, 0f, 3f);
            go.AddComponent<HealthComponent>();
            CombatUnit combat = go.AddComponent<CombatUnit>();
            RtsUnit own = go.AddComponent<RtsUnit>();
            yield return null;
            Assert.GreaterOrEqual(own.GridId, 0, "in the unit grid");
            Assert.AreEqual((ushort)own.GridId, NetSession.IdOf(combat));
            Assert.AreEqual(NetSession.NoAttacker, NetSession.IdOf(null));
            Object.Destroy(go);
        }

        [Test]
        public void AHeroPose_ComesBackExact()
        {
            var sent = new HeroPose
            {
                Owner = 3, Seq = 42, Time = 123.456f,
                Position = new Vector3(1234.567f, 18.25f, -987.654f),
                Yaw = 271.5f, Health = 187, Flags = UnitSnapshotWriter.SwingBit | UnitSnapshotWriter.PackBit, Gear = 57
            };
            var bytes = new byte[HeroPose.Bytes];
            sent.Write(bytes);
            Assert.IsTrue(HeroPose.TryRead(bytes, bytes.Length, out HeroPose back));
            Assert.AreEqual(sent.Owner, back.Owner);
            Assert.AreEqual(sent.Seq, back.Seq);
            Assert.AreEqual(sent.Time, back.Time, 1e-5f);
            Assert.AreEqual(sent.Position.x, back.Position.x, 1e-5f);
            Assert.AreEqual(sent.Position.y, back.Position.y, 1e-5f);
            Assert.AreEqual(sent.Position.z, back.Position.z, 1e-5f);
            Assert.AreEqual(sent.Yaw, back.Yaw, 1e-4f);
            Assert.AreEqual(sent.Health, back.Health);
            Assert.AreEqual(sent.Flags, back.Flags);
            Assert.AreEqual(sent.Gear, back.Gear);
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator ARunningHero_MovesSmoothly_SurvivesPacketLoss_AndIgnoresStalePackets()
        {
            remote = new GameObject("RemoteUnitsSmoothTest").AddComponent<RemoteUnits>();
            remote.WithModels = false;
            var buf = new byte[HeroPose.Bytes];
            float ground = RtsUnit.GetTerrainHeight(Far);
            float speed = 12f;
            float startT = Time.realtimeSinceStartup;
            float nextSend = startT;
            uint seq = 0;
            byte[] stalePacket = null;
            bool injectedStale = false;

            float prevX = Far.x;
            bool hasPrev = false;
            float worstStep = 0f;
            float worstBack = 0f;
            float finalX = Far.x;

            // 0.8 s running at 12 m/s with packet #6 dropped and a stale packet (#3) injected out of order after #8
            while (Time.realtimeSinceStartup < startT + 1.25f)
            {
                float now = Time.realtimeSinceStartup;
                float elapsed = now - startT;
                while (now >= nextSend)
                {
                    float sampleElapsed = Mathf.Min(nextSend - startT, 0.8f);
                    float x = Far.x + sampleElapsed * speed;
                    if (sampleElapsed >= 0.8f) finalX = x;
                    seq++;
                    var pose = new HeroPose
                    {
                        Owner = 1, Seq = seq, Time = nextSend,
                        Position = new Vector3(x, ground, Far.z),
                        Yaw = 90f, Health = 200
                    };
                    pose.Write(buf);
                    if (seq == 3) { stalePacket = new byte[HeroPose.Bytes]; System.Array.Copy(buf, stalePacket, HeroPose.Bytes); }
                    if (seq != 6) remote.Apply(buf, HeroPose.Bytes); // drop packet #6
                    if (seq == 9 && stalePacket != null && !injectedStale)
                    {
                        injectedStale = true;
                        remote.Apply(stalePacket, HeroPose.Bytes); // out-of-order old packet must be ignored
                    }
                    nextSend += UnitSnapshotWriter.HeroInterval;
                }
                yield return null;
                if (remote.TryGet(1, UnitSnapshotWriter.HeroId, out Vector3 seen, out _))
                {
                    if (hasPrev)
                    {
                        float dx = seen.x - prevX;
                        if (dx < worstBack) worstBack = dx;
                        if (Mathf.Abs(dx) > worstStep) worstStep = Mathf.Abs(dx);
                    }
                    prevX = seen.x;
                    hasPrev = true;
                }
            }

            Assert.IsTrue(remote.TryGet(1, UnitSnapshotWriter.HeroId, out Vector3 endPos, out _), "hero is shown");
            Assert.Greater(worstBack, -0.05f, "no backward teleport on stale packet or jitter");
            Assert.Less(worstStep, 1.5f, "no large single-frame teleport jump during movement or packet loss");
            Assert.AreEqual(finalX, endPos.x, 0.05f, "converges accurately without 0.25 m quantization error");
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator AHero_WhoseOwnerHasLowerGround_StandsOnTheGroundHere_AndKeepsAJump()
        {
            // The ground here: a floor half a metre above the height its owner sends (its owner's ground was lower)
            float ground = RtsUnit.GetTerrainHeight(Far);
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(Far.x, ground + 0.5f - 0.5f, Far.z);
            floor.transform.localScale = new Vector3(6f, 1f, 6f);
            remote = new GameObject("RemoteUnitsGroundTest").AddComponent<RemoteUnits>();
            remote.WithModels = false;
            var buf = new byte[HeroPose.Bytes];
            try
            {
                IEnumerator Hold(float y, byte owner)
                {
                    float end = Time.realtimeSinceStartup + 0.5f;
                    uint seq = 0;
                    while (Time.realtimeSinceStartup < end)
                    {
                        new HeroPose { Owner = owner, Seq = ++seq, Time = Time.realtimeSinceStartup, Position = new Vector3(Far.x, y, Far.z), Yaw = 0f, Health = 200 }.Write(buf);
                        remote.Apply(buf, HeroPose.Bytes);
                        yield return null;
                    }
                }
                yield return Hold(ground, 1);
                Assert.IsTrue(remote.TryGet(1, UnitSnapshotWriter.HeroId, out Vector3 sunk, out _));
                Assert.AreEqual(ground + 0.5f, sunk.y, 0.02f, "lifted onto the floor here, not sunk half a metre in it");

                yield return Hold(ground + 1.7f, 2);
                Assert.IsTrue(remote.TryGet(2, UnitSnapshotWriter.HeroId, out Vector3 high, out _));
                Assert.AreEqual(ground + 1.7f, high.y, 0.02f, "a hero above the ground here (a jump, a wall) is not pulled down");
            }
            finally { Object.Destroy(floor); }
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator AHeroStopping_StillArrivesAtFinalSpot_WhenFirstStopPacketDrops()
        {
            host = NetLink.Host(Port);
            client = NetLink.Join("127.0.0.1", Port);
            bool joined = false;
            host.Connected += _ => joined = true;
            remote = new GameObject("RemoteUnitsStopTest").AddComponent<RemoteUnits>();
            remote.WithModels = false;
            bool dropNextAtFinal = false, droppedOne = false;
            float ground = RtsUnit.GetTerrainHeight(Far);
            Vector3 stopPos = Far + new Vector3(4.13f, ground, 2.37f);

            client.Received += (_, channel, data, length) =>
            {
                if (channel != NetChannel.Fast) return;
                if (dropNextAtFinal && !droppedOne && HeroPose.TryRead(data, length, out HeroPose p) && (p.Position - stopPos).sqrMagnitude < 0.01f)
                {
                    droppedOne = true; // simulate the final stop UDP packet being lost
                    return;
                }
                remote.Apply(data, length);
            };
            yield return TestKit.UntilReal(() => joined, 5f, () => { host.Poll(); client.Poll(); });
            Assert.IsTrue(joined);

            var heroObj = new GameObject("StopHero");
            CharacterController cc = heroObj.AddComponent<CharacterController>();
            cc.height = 2f; cc.center = new Vector3(0f, 1f, 0f);
            HealthComponent hp = heroObj.AddComponent<HealthComponent>();
            heroObj.transform.position = Far + Vector3.up * ground;
            try
            {
                var writer = new UnitSnapshotWriter { Hero = hp };
                yield return Run(writer, 0.3f);
                dropNextAtFinal = true;
                heroObj.transform.position = stopPos;
                yield return Run(writer, 0.5f); // well below the old 2 s RefreshSeconds stall

                Assert.IsTrue(droppedOne, "test dropped the first stop packet");
                Assert.IsTrue(remote.TryGet(0, UnitSnapshotWriter.HeroId, out Vector3 seen, out _));
                Assert.Less(Vector3.Distance(seen, stopPos), 0.05f, "trailing stop repeats deliver the final position without a 2 s freeze");
            }
            finally { Object.Destroy(heroObj); }
        }
    }
}
