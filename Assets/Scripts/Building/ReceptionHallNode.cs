using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;

namespace BattleOfAges.Building
{
    /// <summary>
    /// The reception hall (docs/GAME_DESIGN.md §22.12): one a kingdom, from town hall II, dearer than the headquarters.
    /// A large hall with room inside, the hero walks in in first person; empty for now (its builder comes later). Peace and
    /// treaties are signed only here: while a finished one stands the player's envoys can set off from it (AI.Diplomacy);
    /// without it only war and a weakening can be declared, from the map.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ReceptionHallNode : MonoBehaviour
    {
        private static readonly List<ReceptionHallNode> all = new List<ReceptionHallNode>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => all.Clear();

        private void OnEnable() { if (!all.Contains(this)) all.Add(this); World.GrassFieldRenderer.ForgetTiles(); }
        private void OnDisable() { all.Remove(this); World.GrassFieldRenderer.ForgetTiles(); }

        /// <summary>Its floor is clear: no boulder in the door or the hall (as a field clears its land).</summary>
        private void Start()
        {
            GameObject stones = GameObject.Find("StylizedBoulders");
            if (stones == null) return;
            foreach (Transform t in stones.transform)
                if (Inside(t.position.x, t.position.z, 4f))
                {
                    t.gameObject.SetActive(false);
                    World.SolidProps.Remove(t);
                }
        }

        /// <summary>This point is within the hall's walls (and margin metres round them).</summary>
        public bool Inside(float x, float z, float margin = 0f)
        {
            Vector3 p = transform.InverseTransformPoint(new Vector3(x, transform.position.y, z));
            return Mathf.Abs(p.x) < Utils.ZoneBuildingBuilder.HallWidth * 0.5f + margin && Mathf.Abs(p.z) < Utils.ZoneBuildingBuilder.HallLength * 0.5f + margin;
        }

        /// <summary>A hall (or its site) stands here: no grass grows through its floor.</summary>
        public static bool IsHallAt(float x, float z)
        {
            for (int i = 0; i < all.Count; i++) if (all[i] != null && all[i].Inside(x, z, 0.5f)) return true;
            return false;
        }

        /// <summary>One is placed (finished or going up).</summary>
        public static bool Any
        {
            get
            {
                for (int i = 0; i < all.Count; i++) if (all[i] != null) return true;
                return false;
            }
        }

        /// <summary>A finished one stands (not a site still being built).</summary>
        public static bool Stands => Current != null;

        /// <summary>The finished one (null: none).</summary>
        public static ReceptionHallNode Current
        {
            get
            {
                for (int i = 0; i < all.Count; i++)
                    if (all[i] != null && all[i].GetComponent<ConstructionSite>() == null) return all[i];
                return null;
            }
        }

        /// <summary>May one be placed now: none yet, and a town hall of level GameBalance.ReceptionHallLevel or higher.</summary>
        public static bool MayPlace(out string reason)
        {
            reason = null;
            if (Any) { reason = UI.Loc.Pick("Прийомний зал уже є: один на королівство", "There is a reception hall already: one per kingdom"); return false; }
            int level = 0;
            foreach (TownHall h in TownHall.All) if (h != null) level = Mathf.Max(level, h.Level);
            if (level < GameBalance.ReceptionHallLevel)
            {
                string roman = Crafting.ItemTypeNames.Roman(GameBalance.ReceptionHallLevel);
                reason = UI.Loc.Pick($"Прийомний зал — від ратуші {roman}", $"The reception hall needs Town Hall {roman}");
                return false;
            }
            return true;
        }
    }
}
