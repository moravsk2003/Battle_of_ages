using NUnit.Framework;
using UnityEngine;
using BattleOfAges.Building;
using BattleOfAges.World;

namespace BattleOfAges.Tests
{
    public class GroundSurfaceTests
    {
        [Test]
        public void Is_RecognisesGroundSurfaceAndChunk_NotObjectNames()
        {
            var marked = new GameObject("SomeFloor");
            BoxCollider markedCol = marked.AddComponent<BoxCollider>();
            marked.AddComponent<GroundSurface>();

            var namedOnly = new GameObject("Ground");
            BoxCollider namedOnlyCol = namedOnly.AddComponent<BoxCollider>();

            var namedSteppe = new GameObject("SteppeTerrain");
            BoxCollider namedSteppeCol = namedSteppe.AddComponent<BoxCollider>();

            var chunk = new GameObject("Chunk_0_0");
            chunk.AddComponent<ProceduralBiomeChunk>();
            Collider chunkCol = chunk.GetComponent<Collider>();

            var chunkTree = new GameObject("TreeOnChunk");
            chunkTree.transform.SetParent(chunk.transform, false);
            BoxCollider treeCol = chunkTree.AddComponent<BoxCollider>();

            try
            {
                Assert.IsTrue(GroundSurface.Is(markedCol), "collider with GroundSurface is ground");
                Assert.IsTrue(GroundSurface.Is(chunkCol), "ProceduralBiomeChunk collider is ground");
                Assert.IsTrue(BuildingPlacementSystem.IsTerrainCollider(markedCol), "placement helper delegates to GroundSurface");
                Assert.IsTrue(BuildingPlacementSystem.IsTerrainCollider(chunkCol), "placement helper recognises chunk ground");

                Assert.IsFalse(GroundSurface.Is(namedOnlyCol), "name 'Ground' alone does not make an obstacle terrain");
                Assert.IsFalse(GroundSurface.Is(namedSteppeCol), "name 'SteppeTerrain' alone does not make an obstacle terrain");
                Assert.IsFalse(GroundSurface.Is(treeCol), "child prop under a chunk is an obstacle, not terrain");
                Assert.IsFalse(BuildingPlacementSystem.IsTerrainCollider(treeCol), "placement must not treat a chunk child prop as terrain");
            }
            finally
            {
                Object.DestroyImmediate(chunk);
                Object.DestroyImmediate(namedSteppe);
                Object.DestroyImmediate(namedOnly);
                Object.DestroyImmediate(marked);
            }
        }

        [Test]
        public void TryRaycastHeight_FindsMarkedGroundWithoutNameLookup()
        {
            var slab = new GameObject("ArbitrarySlab");
            BoxCollider box = slab.AddComponent<BoxCollider>();
            box.center = new Vector3(1200f, 4.5f, -1200f);
            box.size = new Vector3(20f, 1f, 20f);
            GroundSurface gs = slab.AddComponent<GroundSurface>();
            gs.IsBaseGround = true;
            Physics.SyncTransforms();

            try
            {
                Assert.AreSame(gs, GroundSurface.Base, "base ground is found via GroundSurface.Base");
                Assert.IsTrue(GroundSurface.TryRaycastHeight(new Vector3(1200f, 0f, -1200f), out float h));
                Assert.AreEqual(5f, h, 0.05f, "top of the 1 m box centred at y=4.5 is y=5");
            }
            finally
            {
                Object.DestroyImmediate(slab);
            }
        }
    }
}
