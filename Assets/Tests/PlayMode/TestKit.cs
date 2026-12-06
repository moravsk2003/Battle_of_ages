using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.RTS;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Shared helpers for the PlayMode tests: waiting for a condition instead of a fixed time, the ground under a point,
    /// distances on the ground, a test ground box and the objects a test made.
    /// Waits never fail on their own: they stop at the deadline and the test's own assert says what went wrong.
    /// </summary>
    public static class TestKit
    {
        /// <summary>Runs the game until done() holds or gameSeconds of game time (Time.time, so timeScale counts) have gone.
        /// eachFrame runs each frame the wait goes on, after the check (to watch or drive something on the way).</summary>
        public static IEnumerator Until(Func<bool> done, float gameSeconds, Action eachFrame = null)
        {
            float end = Time.time + gameSeconds;
            while (true)
            {
                if (done() || Time.time >= end) yield break;
                eachFrame?.Invoke();
                yield return null;
            }
        }

        /// <summary>As Until, by the real clock (Time.realtimeSinceStartup): for the network and for what timeScale must not hurry.</summary>
        public static IEnumerator UntilReal(Func<bool> done, float seconds, Action eachFrame = null)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (true)
            {
                if (done() || Time.realtimeSinceStartup >= end) yield break;
                eachFrame?.Invoke();
                yield return null;
            }
        }

        /// <summary>Lets the game run for gameSeconds of game time, frame by frame.</summary>
        public static IEnumerator Run(float gameSeconds)
        {
            float end = Time.time + gameSeconds;
            while (Time.time < end) yield return null;
        }

        /// <summary>p on the real ground surface: an earlier test may have left a scene with the world terrain loaded.</summary>
        public static Vector3 OnGround(Vector3 p) { p.y = RtsUnit.GetTerrainHeight(p); return p; }

        /// <summary>The distance between a and b on the ground plane (heights left out).</summary>
        public static float Flat(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

        /// <summary>A flat ground box with its top at y 0, marked with GroundSurface for RtsUnit.GetTerrainHeight and AI probes.
        /// Added to spawned when given.</summary>
        public static GameObject GroundBox(float size, Vector3 centre = default, List<GameObject> spawned = null)
        {
            var ground = new GameObject("Ground");
            BoxCollider box = ground.AddComponent<BoxCollider>();
            box.center = new Vector3(centre.x, -0.5f, centre.z);
            box.size = new Vector3(size, 1f, size);
            ground.AddComponent<BattleOfAges.World.GroundSurface>();
            spawned?.Add(ground);
            return ground;
        }

        /// <summary>Destroys what the test made (the ones still there) and empties the list.</summary>
        public static void DestroyAll(List<GameObject> spawned)
        {
            foreach (GameObject go in spawned) if (go != null) UnityEngine.Object.Destroy(go);
            spawned.Clear();
        }
    }
}
