using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.World;

namespace BattleOfAges.Tests
{
    /// <summary>The campaign's world (M1): a seed makes a world of its own, a size walls it in; seed 0 is the old fixed world.</summary>
    [TestFixture]
    public class WorldSettingsTests
    {
        [TearDown]
        public void TearDown() => WorldSettings.Set(0, 0f);

        private static float H(float x, float z) => InfiniteWorldManager.GetSampledTerrainHeight(x, z);

        [Test]
        public void ASeed_MakesItsOwnRelief_AndTheSameSeedTheSame()
        {
            var points = new List<Vector2>();
            for (int i = 0; i < 24; i++) points.Add(new Vector2(150f + i * 97f, -300f + i * 61f));
            WorldSettings.Set(0, 0f);
            var fixedWorld = points.ConvertAll(p => H(p.x, p.y));
            Assert.AreEqual(Vector2.zero, WorldSettings.Shift, "seed 0 is the world of before");

            WorldSettings.Set(12345, 0f);
            var a = points.ConvertAll(p => H(p.x, p.y));
            int differ = 0;
            for (int i = 0; i < points.Count; i++) if (Mathf.Abs(a[i] - fixedWorld[i]) > 1f) differ++;
            Assert.Greater(differ, points.Count / 2, "another seed, another relief");
            WorldSettings.Set(12345, 0f);
            for (int i = 0; i < points.Count; i++) Assert.AreEqual(a[i], H(points[i].x, points[i].y), 1e-4f, "the same seed, the same world");
            Assert.AreNotEqual(WorldSettings.ChunkSeed(new Vector2Int(3, 4)), SeedOf(0, 3, 4), "the chunks' content too");
        }

        private static int SeedOf(int seed, int x, int y) { WorldSettings.Set(seed, 0f); return WorldSettings.ChunkSeed(new Vector2Int(x, y)); }

        [Test]
        public void ABoundedWorld_HasAMountainWall_AndNothingGoesPastIt()
        {
            WorldSettings.Set(7, 4000f);
            float half = WorldSettings.PlayableHalf;
            Assert.AreEqual(2000f - WorldSettings.EdgeBand, half, 1e-3f);
            Assert.AreEqual(0f, WorldSettings.EdgeHeight(half - 1f, 0f), 1e-4f, "nothing inside");
            Assert.Greater(WorldSettings.EdgeHeight(2000f, 300f), WorldSettings.EdgeRise * 0.7f, "a wall at the edge");
            Assert.Greater(H(1990f, 0f) - H(half - 50f, 0f), 80f, "the ground rises into it");
            Vector3 p = WorldSettings.ClampInside(new Vector3(5000f, 3f, -5000f));
            Assert.AreEqual(half - 2f, p.x, 1e-3f);
            Assert.AreEqual(-(half - 2f), p.z, 1e-3f);
            Assert.IsFalse(WorldSettings.Inside(new Vector3(half + 5f, 0f, 0f)));
            WorldSettings.Set(7, 0f);
            Assert.IsTrue(WorldSettings.Inside(new Vector3(1e6f, 0f, 0f)), "an endless world has no edge");
        }

        /// <summary>The author asked for 2 and 3 km worlds (2026-11-22): the wall a tenth of the side, a camp for every hero
        /// the setup lets one choose there (thirty in 2 km, fifty-one in 3 km), whatever the seed.</summary>
        [TestCase(2000f)]
        [TestCase(3000f)]
        public void ASmallWorld_HasAThinnerWall_AndACampForEveryHero(float size)
        {
            Assert.Contains(size, SaveLoad.CampaignSetup.Sizes, "the setup offers it");
            int others = SaveLoad.CampaignSetup.MaxHeroes(size) - 1;
            foreach (int seed in new[] { 2024, 7, 31337, 555, 90210 })
            {
                WorldSettings.Set(seed, size);
                Assert.AreEqual(size * 0.1f, WorldSettings.EdgeBand, 1e-3f);
                Assert.AreEqual(size * 0.4f, WorldSettings.PlayableHalf, 1e-3f, "four fifths of the side to walk in");
                Assert.Greater(WorldSettings.EdgeHeight(size * 0.5f, 0f), WorldSettings.EdgeRise * 0.7f, "still a wall at the edge");
                List<Vector3> sites = StartSites.Choose(others);
                float minApart = float.MaxValue;
                for (int i = 0; i < sites.Count; i++)
                {
                    Assert.IsTrue(WorldSettings.Inside(sites[i], 20f), "every camp inside the wall");
                    for (int j = 0; j < i; j++) minApart = Mathf.Min(minApart, Vector3.Distance(sites[i], sites[j]));
                }
                TestContext.WriteLine($"{size / 1000f:0} km, seed {seed}: {sites.Count} of {others} sites, at least {minApart:0} m apart");
                Assert.AreEqual(others, sites.Count, $"a camp for every hero (seed {seed})");
            }
        }

        [Test]
        public void TheHeroCount_StaysWithinWhatASmallWorldHolds()
        {
            var counts = SaveLoad.CampaignSetup.HeroCounts;
            int at16 = System.Array.IndexOf(counts, 16), at51 = counts.Length - 1;
            Assert.AreEqual(counts.Length - 1, SaveLoad.CampaignSetup.StepHeroes(at51 - 1, 1, 3000f), "3 km: up to 51");
            int top = SaveLoad.CampaignSetup.FitHeroes(at51, 2000f);
            Assert.AreEqual(30, counts[top], "2 km: 51 comes down to 30");
            Assert.AreEqual(0, SaveLoad.CampaignSetup.StepHeroes(top, 1, 2000f), "past 30 round to the start");
            Assert.AreEqual(top, SaveLoad.CampaignSetup.StepHeroes(0, -1, 2000f), "back from the start to 30");
            Assert.AreEqual(at16, SaveLoad.CampaignSetup.FitHeroes(at16, 2000f), "16 stays");
        }

        [Test]
        public void ABigWorld_KeepsItsWall()
        {
            foreach (float size in SaveLoad.CampaignSetup.Sizes)
            {
                if (size < 4000f) continue;
                WorldSettings.Set(7, size);
                Assert.AreEqual(WorldSettings.MaxEdgeBand, WorldSettings.EdgeBand, $"{size / 1000f:0} km");
            }
            Assert.IsFalse(System.Array.Exists(SaveLoad.CampaignSetup.Sizes, s => s > 16000f), "no 24 km world any more");
        }

        [Test]
        public void TheScenesOwnObjects_LandOnTheNewGround()
        {
            WorldSettings.Set(0, 0f);
            var tree = new GameObject("BakedTree").transform;
            tree.position = new Vector3(120f, H(120f, -40f) + 0.3f, -40f); // baked on the fixed world, 0.3 m above it
            WorldSettings.Set(999, WorldSettings.DefaultSize);
            WorldSettings.Reground(new List<Transform> { tree });
            Assert.AreEqual(H(120f, -40f) + 0.3f, tree.position.y, 1e-3f, "on this world's ground, as high above it");
            Object.DestroyImmediate(tree.gameObject);
        }
    }
}
