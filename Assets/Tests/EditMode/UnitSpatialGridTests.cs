using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.RTS;

namespace BattleOfAges.Tests
{
    /// <summary>
    /// The spatial hash lists each agent once a query, however many cells of one bucket the query's window takes in
    /// (cells (-1, 1) and (1, -1) share a bucket: a 3x3 push at the world's middle walked it twice), and the ring search
    /// finds the same nearest as a look at everyone.
    /// </summary>
    [TestFixture]
    public class UnitSpatialGridTests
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
        }

        private int Agent(Vector3 position, int team, float radius = 0.4f)
        {
            var go = new GameObject("Agent", typeof(HealthComponent));
            go.transform.position = position;
            HealthComponent hp = go.GetComponent<HealthComponent>();
            hp.InitializeHealth(100);
            objects.Add(go);
            int id = UnitSpatialGrid.Register(hp, hp, team, radius);
            ids.Add(id);
            return id;
        }

        [Test]
        public void Query_AWindowOverTwoCellsOfOneBucket_ListsTheAgentOnce()
        {
            int enemy = Agent(new Vector3(-2f, 0f, 6f), UnitSpatialGrid.TeamHostile); // cell (-1, 1)
            UnitSpatialGrid.Refresh();
            var buffer = new int[16];

            int n = UnitSpatialGrid.QueryEnemies(new Vector3(0.5f, 0f, 0.5f), 10f, UnitSpatialGrid.TeamPlayer, buffer); // takes in (1, -1) too
            Assert.AreEqual(1, n, "One enemy, listed once.");
            Assert.AreEqual(enemy, buffer[0]);
            Assert.AreEqual(1, UnitSpatialGrid.Query(new Vector3(0.5f, 0f, 0.5f), 10f, -1, buffer), "Any team: once too.");
        }

        [Test]
        public void Separation_FromTheWorldsMiddleCell_PushesOncePerNeighbour()
        {
            int self = Agent(new Vector3(0.1f, 0f, 3.9f), UnitSpatialGrid.TeamPlayer); // cell (0, 0)
            Agent(new Vector3(-0.1f, 0f, 4.1f), UnitSpatialGrid.TeamPlayer); // cell (-1, 1), the bucket of (1, -1)
            UnitSpatialGrid.Refresh();

            Vector3 push = UnitSpatialGrid.Separation(self, new Vector3(0.1f, 0f, 3.9f), 0.4f, 1f);
            float dist = new Vector2(0.2f, -0.2f).magnitude;
            Assert.AreEqual(0.8f - dist, push.magnitude, 1e-4f, "The overlap once, not twice.");
        }

        [Test]
        public void NearestAndQuery_MatchALookAtEveryone()
        {
            var rng = new System.Random(7);
            var places = new List<(int Id, Vector3 At, int Team)>();
            for (int i = 0; i < 300; i++)
            {
                var at = new Vector3((float)rng.NextDouble() * 160f - 80f, 0f, (float)rng.NextDouble() * 160f - 80f);
                int team = rng.Next(2) == 0 ? UnitSpatialGrid.TeamPlayer : UnitSpatialGrid.TeamHostile;
                places.Add((Agent(at, team), at, team));
            }
            UnitSpatialGrid.Refresh();
            var buffer = new int[512];

            for (int q = 0; q < 200; q++)
            {
                var from = new Vector3((float)rng.NextDouble() * 160f - 80f, 0f, (float)rng.NextDouble() * 160f - 80f);
                float reach = 5f + (float)rng.NextDouble() * 60f;
                int bestId = -1, count = 0;
                float best = reach * reach;
                foreach (var p in places)
                {
                    if (p.Team != UnitSpatialGrid.TeamHostile) continue;
                    float sqr = (p.At.x - from.x) * (p.At.x - from.x) + (p.At.z - from.z) * (p.At.z - from.z);
                    if (sqr <= reach * reach) count++;
                    if (sqr < best) { best = sqr; bestId = p.Id; }
                }
                Assert.AreEqual(bestId, UnitSpatialGrid.FindNearestEnemy(from, reach, UnitSpatialGrid.TeamPlayer), $"Nearest enemy from {from} within {reach}.");
                Assert.AreEqual(bestId, UnitSpatialGrid.FindNearest(from, reach, UnitSpatialGrid.TeamHostile), $"Nearest of the team from {from} within {reach}.");
                Assert.AreEqual(count, UnitSpatialGrid.QueryEnemies(from, reach, UnitSpatialGrid.TeamPlayer, buffer), $"Enemies within {reach} of {from}, each once.");
            }
        }

        [Test]
        public void AFullBuffer_HoldsTheNearest_FromWhicheverSide()
        {
            // A crowd to the south-west fills the buffer; one enemy right by the point to the north-east must be in it
            for (int i = 0; i < 20; i++) Agent(new Vector3(-10f + (i % 5) * 0.8f, 0f, -10f + (i / 5) * 0.8f), UnitSpatialGrid.TeamHostile);
            int near = Agent(new Vector3(4.5f, 0f, 4.5f), UnitSpatialGrid.TeamHostile);
            UnitSpatialGrid.Refresh();
            var buffer = new int[8];

            int n = UnitSpatialGrid.QueryEnemies(new Vector3(2f, 0f, 2f), 20f, UnitSpatialGrid.TeamPlayer, buffer);
            Assert.AreEqual(8, n);
            CollectionAssert.Contains(buffer, near, "the nearest enemy is among those listed");
        }

        [Test]
        public void ADeathWithinTheFrame_CountsAtOnce()
        {
            int enemy = Agent(new Vector3(3f, 0f, 0f), UnitSpatialGrid.TeamHostile);
            UnitSpatialGrid.Refresh();
            Assert.AreEqual(enemy, UnitSpatialGrid.FindNearestEnemy(Vector3.zero, 10f, UnitSpatialGrid.TeamPlayer));

            UnitSpatialGrid.Health(enemy).TakeDamage(1000);
            Assert.AreEqual(-1, UnitSpatialGrid.FindNearestEnemy(Vector3.zero, 10f, UnitSpatialGrid.TeamPlayer), "Dead since the build: not found.");
        }
    }
}
