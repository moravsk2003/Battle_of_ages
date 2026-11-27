using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.Building;
using BattleOfAges.Utils;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>The caravan's cart from Blender (Art/Blender/Props/CaravanCart.py): it stands where the code-built one did, its wheels are parts on the axle.</summary>
    public class CaravanCartTests
    {
        [UnityTest]
        public IEnumerator BlenderCart_StandsBehindTheMule_WheelsOnTheAxle()
        {
            ImportedModel model = ImportedModel.Load("Props", "CaravanCart");
            Assert.IsNotNull(model, "Assets/Resources/Models/Props/CaravanCart.asset (Convert Blender Models)");
            Assert.IsNotNull(model.FindPart("CaravanCart_WheelL"));
            Assert.IsNotNull(model.FindPart("CaravanCart_WheelR"));
            Assert.LessOrEqual(model.NearTriangles, 2000, "prop budget");
            Assert.LessOrEqual(model.FarTriangles, 300, "prop budget, far");
            Assert.IsNotNull(model.BaseMap, "baked maps");

            Caravan c = Caravan.Create(new Vector3(500f, 0f, 500f), null, null, CaravanGood.Food, 5);
            c.enabled = false;
            yield return null;
            Transform cart = c.transform.Find("CartModel");
            Assert.IsNotNull(cart, "the Blender cart, not the boxes");
            Assert.AreEqual(-0.8f, cart.localPosition.z, 1e-4f, "where the code-built bed was");
            foreach (string w in new[] { "CaravanCart_WheelL", "CaravanCart_WheelR" })
            {
                Transform t = ImportedModel.Find(cart.gameObject, w);
                Assert.IsNotNull(t, w);
                Vector3 p = c.transform.InverseTransformPoint(t.position);
                Assert.AreEqual(0.45f, p.y, 0.01f, w + " on the axle (its pivot)");
                Assert.AreEqual(0.75f, Mathf.Abs(p.x), 0.01f, w + " at the side");
                Assert.AreEqual(-0.8f, p.z, 0.01f, w);
            }
            Assert.Less(ImportedModel.Find(cart.gameObject, "CaravanCart_WheelL").position.x - c.transform.position.x, 0f,
                "WheelL on the cart's left (Blender +X = Unity -X)");
            Object.Destroy(c.gameObject);
        }
    }
}
