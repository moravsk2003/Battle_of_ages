using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.Player;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// The hero stood on the people's heads and ran across an enemy army, out of every sword's reach: a unit touched from
    /// above lets it drop into the crowd, one walked into from the side still blocks.
    /// </summary>
    public class HeroOnUnitsTests
    {
        private GameObject ground, hero, unit;

        [TearDown]
        public void TearDown()
        {
            if (hero != null) Object.Destroy(hero);
            if (unit != null) Object.Destroy(unit);
            if (ground != null) Object.Destroy(ground);
        }

        private IEnumerator Build(Vector3 heroAt, Vector3 unitAt)
        {
            Vector3 far = new Vector3(400f, 600f, -400f); // high above any terrain other tests left behind, inside the smallest world
            ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ground.transform.position = far + new Vector3(0f, -0.5f, 0f);
            ground.transform.localScale = new Vector3(40f, 1f, 40f);

            unit = new GameObject("Unit");
            unit.transform.position = far + unitAt;
            CharacterController body = unit.AddComponent<CharacterController>(); // as the people's (center 1, height 2)
            body.center = new Vector3(0f, 1f, 0f); body.height = 2f; body.radius = 0.45f;

            hero = new GameObject("Hero");
            hero.SetActive(false);
            CharacterController cc = hero.AddComponent<CharacterController>(); // as the scene's Player (pivot in the middle)
            cc.center = Vector3.zero; cc.height = 2f; cc.radius = 0.5f; cc.stepOffset = 0.3f; cc.slopeLimit = 45f;
            hero.AddComponent<FirstPersonController>();
            hero.SetActive(true);
            yield return null; // (Start snaps it to the ground)
            cc.enabled = false;
            hero.transform.position = far + heroAt;
            cc.enabled = true;
        }

        [UnityTest]
        public IEnumerator Hero_DoesNotStandOnAUnitsHead()
        {
            yield return Build(new Vector3(0.2f, 3.6f, 0f), Vector3.zero);
            FirstPersonController fp = hero.GetComponent<FirstPersonController>();
            CharacterController cc = hero.GetComponent<CharacterController>();
            for (float t = 0f; t < 1.5f; t += Time.deltaTime) yield return null;
            Assert.Less(hero.transform.position.y - ground.transform.position.y - 0.5f, 1.5f, $"it dropped to the ground, not stayed on the head (pivot ~3 m up there); let through {fp.UnitsFallenThrough}");

            // The unit stands still (as one that strikes): the hero steps out of its body by itself, and it blocks again
            Vector3 d = hero.transform.position - unit.transform.position; d.y = 0f;
            Assert.Greater(d.magnitude, 0.9f, "the hero is beside the unit, not inside it");
            Assert.AreEqual(0, fp.UnitsFallenThrough);
            Assert.IsFalse(Physics.GetIgnoreCollision(cc, unit.GetComponent<CharacterController>()), "it blocks again");

            // Straight onto the middle of a head too (no side to slide off to)
            cc.enabled = false;
            hero.transform.position = unit.transform.position + new Vector3(0f, 3.6f, 0f);
            cc.enabled = true;
            for (float t = 0f; t < 1.5f; t += Time.deltaTime) yield return null;
            d = hero.transform.position - unit.transform.position; d.y = 0f;
            Assert.Less(hero.transform.position.y - ground.transform.position.y - 0.5f, 1.5f, "dropped from the middle of a head too");
            Assert.Greater(d.magnitude, 0.9f, "and stepped out of the body");

            // A unit that walks off is let go too
            unit.transform.position += new Vector3(3f, 0f, 0f);
            for (int i = 0; i < 5; i++) yield return null;
            Assert.AreEqual(0, fp.UnitsFallenThrough);
            Assert.IsFalse(Physics.GetIgnoreCollision(cc, unit.GetComponent<CharacterController>()), "it blocks again");
        }

        [UnityTest]
        public IEnumerator Hero_WalkingIntoAUnit_IsStillBlocked()
        {
            yield return Build(new Vector3(-2.5f, 1.05f, 0f), Vector3.zero);
            FirstPersonController fp = hero.GetComponent<FirstPersonController>();
            hero.transform.rotation = Quaternion.LookRotation(Vector3.right);
            fp.AutoWalking = true;
            for (float t = 0f; t < 1f; t += Time.deltaTime) yield return null;
            fp.AutoWalking = false;
            Vector3 d = unit.transform.position - hero.transform.position; d.y = 0f;
            Assert.AreEqual(0, fp.UnitsFallenThrough, "a unit met side on is not let through");
            Assert.Greater(d.magnitude, 0.8f, "it stopped at the unit");
        }
    }
}
