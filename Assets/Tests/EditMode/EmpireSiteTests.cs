using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.World;

namespace BattleOfAges.Tests
{
    public class EmpireSiteTests
    {
        [TearDown]
        public void TearDown() => WorldSettings.Set(0, 0f);

        [Test]
        public void LargeWorld_PicksCentralInnerRing_NotImmediateNeighbourOrOuterEdge()
        {
            WorldSettings.Set(1, 8000f); // PlayableHalf = 3600, minRadius = 1200, skip = 3
            var sites = new List<Vector3>
            {
                new Vector3(1300f, 0f, 0f),  // rank 0 (near neighbour)
                new Vector3(1500f, 0f, 0f),  // rank 1 (near neighbour)
                new Vector3(1700f, 0f, 0f),  // rank 2 (near neighbour)
                new Vector3(3400f, 0f, 0f),  // rank 5 (outer edge)
                new Vector3(1950f, 0f, 0f),  // rank 3 (central inner ring)
                new Vector3(2600f, 0f, 0f),  // rank 4
            };
            Assert.AreEqual(4, KingdomRealm.EmpireSite(sites));
        }

        [Test]
        public void SmallWorld_ScalesInnerBufferDown_PicksNearCentre()
        {
            WorldSettings.Set(1, 4000f); // PlayableHalf = 1600, minRadius = 800, skip = 3
            var sites = new List<Vector3>
            {
                new Vector3(450f, 0f, 0f),   // rank 0
                new Vector3(550f, 0f, 0f),   // rank 1
                new Vector3(650f, 0f, 0f),   // rank 2
                new Vector3(720f, 0f, 0f),   // rank 3 (still < 800)
                new Vector3(1500f, 0f, 0f),  // rank 5 (outer edge)
                new Vector3(880f, 0f, 0f),   // rank 4 (first >= 800)
            };
            Assert.AreEqual(5, KingdomRealm.EmpireSite(sites));
        }

        [Test]
        public void FewSitesInsideBuffer_FallsBackToClosestToCentre()
        {
            WorldSettings.Set(1, 2000f); // PlayableHalf = 800, minRadius = 400, skip = 0 (count <= 3)
            var sites = new List<Vector3>
            {
                new Vector3(380f, 0f, 0f),
                new Vector3(260f, 0f, 0f),
                new Vector3(320f, 0f, 0f),
            };
            Assert.AreEqual(1, KingdomRealm.EmpireSite(sites));
        }
    }
}
