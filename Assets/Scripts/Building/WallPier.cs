using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Utils;

namespace BattleOfAges.Building
{
    /// <summary>
    /// The octagonal buttress at a joint of the wall: one per joint, however many segments meet there and at whatever
    /// angle (each segment drawing its own would flicker against its neighbour's). Made when a segment ends there, gone
    /// with the last one. Not a building: no HP of its own, not saved (the segments remake them).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WallPier : MonoBehaviour
    {
        private static readonly List<WallPier> active = new List<WallPier>();
        public static IReadOnlyList<WallPier> Active => active;

        private void OnEnable() { if (!active.Contains(this)) active.Add(this); }
        private void OnDisable() => active.Remove(this);

        public static WallPier At(Vector3 p)
        {
            foreach (WallPier w in active)
            {
                if (w == null) continue;
                Vector3 d = w.transform.position - p;
                d.y = 0f;
                if (d.magnitude < WallSegment.JoinDistance) return w;
            }
            return null;
        }

        /// <summary>The pier at p, made (turned with the segment's rotation: its merlon outside) if there is none.</summary>
        public static WallPier EnsureAt(Vector3 p, Quaternion rotation)
        {
            WallPier w = At(p);
            if (w != null) return w;
            var go = new GameObject("WallPier");
            go.transform.SetPositionAndRotation(p, rotation);
            WallBuilder.AttachPier(go.transform);
            BoxCollider c = go.AddComponent<BoxCollider>();
            float a = WallBuilder.PierApothem * 2f, h = WallBuilder.WalkY + WallBuilder.PierTopRise;
            c.center = new Vector3(0f, h * 0.5f, 0f);
            c.size = new Vector3(a, h, a);
            return go.AddComponent<WallPier>();
        }

        /// <summary>
        /// The piers put back where the segments' ends are now, after walls were moved as they stood (a guest's start
        /// carried to its site: Net.NetSession.MoveBase; a scene wall placed by a save). The segments make their piers
        /// only once, at Start, so without this the old ones stand where the wall was and the moved wall has none.
        /// </summary>
        public static void Resync()
        {
            for (int i = active.Count - 1; i >= 0; i--)
            {
                WallPier w = active[i];
                if (w == null || WallSegment.HasEndNear(w.transform.position)) continue;
                w.gameObject.SetActive(false); // (out of Active at once: EnsureAt below must not find it)
                Destroy(w.gameObject);
            }
            foreach (WallSegment s in WallSegment.Active)
            {
                if (s == null) continue;
                EnsureAt(s.EndA, s.transform.rotation);
                EnsureAt(s.EndB, s.transform.rotation);
            }
        }

        /// <summary>Removes the pier at p once no segment ends there.</summary>
        public static void Prune(Vector3 p)
        {
            WallPier w = At(p);
            if (w != null && !WallSegment.HasEndNear(p)) Destroy(w.gameObject);
        }
    }
}
