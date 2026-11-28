using System.Collections;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.Net;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>M8 step 2: a host and a player on this machine, over a real socket: joining, both channels, big messages, leaving, a command across.</summary>
    public class NetLinkTests
    {
        private const ushort Port = 27777;
        private NetLink host, client;

        [TearDown]
        public void Teardown()
        {
            client?.Dispose();
            host?.Dispose();
            client = host = null;
        }

        private IEnumerator Until(System.Func<bool> done, float seconds = 5f) => TestKit.UntilReal(done, seconds, () => { host?.Poll(); client?.Poll(); });

        private IEnumerator Connect()
        {
            host = NetLink.Host(Port);
            Assert.IsNotNull(host, "the port is free");
            client = NetLink.Join("127.0.0.1", Port);
            Assert.IsNotNull(client);
            bool hostSaw = false, clientSaw = false;
            host.Connected += _ => hostSaw = true;
            client.Connected += _ => clientSaw = true;
            yield return Until(() => hostSaw && clientSaw);
            Assert.IsTrue(hostSaw, "the host saw it join");
            Assert.IsTrue(clientSaw, "the player knows it is in");
        }

        [Test]
        public void ABadAddress_IsSaid_NotThrown()
        {
            Assert.IsNull(NetLink.Join("not an address"));
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator BothChannels_Carry_BothWays()
        {
            yield return Connect();
            var atHost = new List<string>();
            var atClient = new List<string>();
            host.Received += (_, ch, b, n) => atHost.Add(ch + ":" + Encoding.UTF8.GetString(b, 0, n));
            client.Received += (_, ch, b, n) => atClient.Add(ch + ":" + Encoding.UTF8.GetString(b, 0, n));

            byte[] order = Encoding.UTF8.GetBytes("наказ");
            client.Send(0, NetChannel.Reliable, order, order.Length);
            byte[] snapshot = Encoding.UTF8.GetBytes("знімок");
            host.SendAll(NetChannel.Fast, snapshot, snapshot.Length);
            yield return Until(() => atHost.Count > 0 && atClient.Count > 0);
            CollectionAssert.Contains(atHost, "Reliable:наказ");
            CollectionAssert.Contains(atClient, "Fast:знімок");
            Assert.Greater(client.BytesSent, 0);
            Assert.Greater(client.BytesReceived, 0);
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator AHundredKilobytes_AndManyInARow_ArriveWholeInOrder()
        {
            yield return Connect();
            var big = new byte[100 * 1024];
            for (int i = 0; i < big.Length; i++) big[i] = (byte)(i * 31);
            int bigSeen = 0;
            var numbers = new List<int>();
            client.Received += (_, ch, b, n) =>
            {
                if (n == big.Length)
                {
                    for (int i = 0; i < n; i++) if (b[i] != big[i]) { bigSeen = -1; return; }
                    bigSeen = 1;
                }
                else numbers.Add(System.BitConverter.ToInt32(b, 0));
            };
            host.SendAll(NetChannel.Reliable, big, big.Length);
            // More than a reliable window at once: the rest wait their turn
            for (int i = 0; i < 300; i++)
            {
                byte[] one = System.BitConverter.GetBytes(i);
                host.SendAll(NetChannel.Reliable, one, one.Length);
            }
            yield return Until(() => bigSeen != 0 && numbers.Count == 300, 15f);
            Assert.AreEqual(1, bigSeen, "the big one, every byte");
            Assert.AreEqual(300, numbers.Count, "and all the small ones");
            for (int i = 0; i < 300; i++) Assert.AreEqual(i, numbers[i], "in order");
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator APlayerLeaving_IsNoticed()
        {
            yield return Connect();
            Assert.AreEqual(1, host.PeerCount);
            bool left = false;
            host.Disconnected += _ => left = true;
            client.Dispose();
            client = null;
            yield return Until(() => left);
            Assert.IsTrue(left, "the host knows");
            Assert.AreEqual(0, host.PeerCount);
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator ACommand_GoesAcross_AndRunsAtTheHost()
        {
            yield return Connect();
            GameCommand arrived = null;
            host.Received += (_, ch, b, n) => arrived = CommandCodec.Decode(Encoding.UTF8.GetString(b, 0, n));
            var sent = new PaintZoneCommand { From = Vector3.one, To = Vector3.up, Size = 3, Zone = World.ZoneType.Mining, Issuer = 2 };
            byte[] text = Encoding.UTF8.GetBytes(CommandCodec.Encode(sent));
            client.Send(0, NetChannel.Reliable, text, text.Length);
            yield return Until(() => arrived != null);
            Assert.IsInstanceOf<PaintZoneCommand>(arrived);
            Assert.AreEqual(2, arrived.Issuer);
            Assert.AreEqual(World.ZoneType.Mining, ((PaintZoneCommand)arrived).Zone);
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator ABigBulkMessage_DoesNotHoldAnOrderUp_AndArrivesWhole()
        {
            // A guest's save goes on its own paced line: an order sent after it is there at once, the save a few seconds later
            yield return Connect();
            var big = new byte[30 * 1024];
            for (int i = 0; i < big.Length; i++) big[i] = (byte)(i * 31 + 7);
            var got = new List<(NetChannel channel, byte[] data)>();
            host.Received += (_, ch, b, n) => { var c = new byte[n]; System.Array.Copy(b, c, n); got.Add((ch, c)); };

            client.Send(0, NetChannel.Bulk, big, big.Length);
            byte[] order = Encoding.UTF8.GetBytes("наказ");
            client.Send(0, NetChannel.Reliable, order, order.Length);
            float sent = Time.realtimeSinceStartup;
            yield return Until(() => got.Exists(g => g.channel == NetChannel.Reliable));
            Assert.IsTrue(got.Exists(g => g.channel == NetChannel.Reliable), "the order came");
            Assert.Less(Time.realtimeSinceStartup - sent, 1f, "and did not wait for the save");
            Assert.IsFalse(got.Exists(g => g.channel == NetChannel.Bulk), "the save is still on its way (paced)");
            Assert.Greater(client.BulkWaiting, 0);

            yield return Until(() => got.Exists(g => g.channel == NetChannel.Bulk), 10f);
            (NetChannel _, byte[] save) = got.Find(g => g.channel == NetChannel.Bulk);
            Assert.IsNotNull(save, "the save came");
            CollectionAssert.AreEqual(big, save, "whole and in order");
            float took = Time.realtimeSinceStartup - sent;
            Assert.Greater(took, big.Length / (float)NetLink.BulkBytesPerSecond * 0.6f, "at its pace, not at once");
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator OneLeavingAndAnotherComing_InOneUpdate_AreBothSeen()
        {
            // The transport gives the newcomer the number of the one gone, and the goodbye of the one gone turned up in the
            // newcomer's queue: the newcomer was taken for gone, the one gone stayed a ghost, the newcomer's data went unread
            yield return Connect();
            var left = new List<int>();
            var came = new List<int>();
            var said = new List<string>();
            host.Disconnected += p => left.Add(p);
            host.Connected += p => came.Add(p);
            host.Received += (p, ch, b, n) => said.Add(p + ":" + Encoding.UTF8.GetString(b, 0, n));

            client.Dispose(); // the goodbye goes out
            client = NetLink.Join("127.0.0.1", Port);
            bool in2 = false;
            client.Connected += _ => in2 = true;
            for (int i = 0; i < 5; i++) { client.Poll(); yield return null; } // knocking, while the host does not read
            yield return Until(() => in2 && left.Count > 0 && came.Count > 0);
            byte[] hello = Encoding.UTF8.GetBytes("я тут");
            client.Send(0, NetChannel.Reliable, hello, hello.Length);
            yield return Until(() => said.Count > 0);

            CollectionAssert.AreEqual(new[] { 1 }, left, "the one gone is gone, and only it");
            CollectionAssert.AreEqual(new[] { 2 }, came, "the newcomer is in");
            Assert.AreEqual(1, host.PeerCount, "no ghost");
            CollectionAssert.AreEqual(new[] { "2:я тут" }, said, "its word is read, as its own");
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator AHandlerException_DoesNotPoisonSubsequentReliableMessages()
        {
            yield return Connect();
            var got = new List<string>();
            client.Received += (_, ch, b, n) =>
            {
                string s = Encoding.UTF8.GetString(b, 0, n);
                if (s == "bad") throw new System.InvalidOperationException("boom");
                got.Add(s);
            };
            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, "InvalidOperationException: boom");

            byte[] first = Encoding.UTF8.GetBytes("bad");
            byte[] second = Encoding.UTF8.GetBytes(new string('W', 4500)); // multi-piece message like WorldMapMessage
            host.SendAll(NetChannel.Reliable, first, first.Length);
            host.SendAll(NetChannel.Reliable, second, second.Length);
            yield return Until(() => got.Count > 0, 10f);

            Assert.AreEqual(1, got.Count, "the message after a throwing handler still arrives whole");
            Assert.AreEqual(4500, got[0].Length);
        }
    }
}
