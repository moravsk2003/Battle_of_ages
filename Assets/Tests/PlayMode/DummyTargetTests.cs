using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.Combat;
using BattleOfAges.Utils;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// The training dummy (docs/MODELS.md, Art/Blender/Props/TrainingDummy.py): built like the scene's one, it takes the
    /// Blender model when imported, and a hit rocks its post while the earth mound at its foot stays.
    /// </summary>
    public class DummyTargetTests
    {
        private GameObject dummy;

        [TearDown]
        public void TearDown()
        {
            if (dummy != null) Object.Destroy(dummy);
        }

        [UnityTest]
        public IEnumerator Hit_RocksThePost_TheMoundStays()
        {
            dummy = new GameObject("Test_Dummy");
            dummy.transform.position = new Vector3(400f, 0f, 400f);
            dummy.AddComponent<CapsuleCollider>();
            var old = new GameObject("VisualModel"); // as SetupSteppeEnvironmentTool leaves it on the scene
            old.transform.SetParent(dummy.transform, false);
            GameObject.CreatePrimitive(PrimitiveType.Cylinder).transform.SetParent(old.transform, false);
            dummy.AddComponent<HealthComponent>();
            dummy.AddComponent<DummyTargetNode>();
            dummy.AddComponent<DummyWiggleAnimation>();
            yield return null;
            yield return null;

            Transform visual = dummy.transform.Find("VisualModel");
            Assert.IsNotNull(visual);
            bool imported = ImportedModel.Load("Props", "TrainingDummy") != null;
            Transform post = visual.Find("TrainingDummy_Post");
            if (imported)
            {
                Assert.IsTrue(old == null, "the scene's primitives gave way to the Blender model");
                Assert.IsNotNull(post, "the rocking part");
            }

            dummy.GetComponent<HealthComponent>().TakeDamage(5);
            for (int i = 0; i < 6; i++) yield return null;

            Transform rocking = post != null ? post : visual;
            Assert.Greater(Quaternion.Angle(rocking.localRotation, Quaternion.identity), 1f, "a hit rocks the dummy");
            if (post != null)
                Assert.AreEqual(0f, Quaternion.Angle(visual.localRotation, Quaternion.identity), 0.01f, "the mound stays");
        }
    }
}
