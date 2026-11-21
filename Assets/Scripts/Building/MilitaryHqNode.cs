using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;

namespace BattleOfAges.Building
{
    /// <summary>
    /// The military headquarters (docs/GAME_DESIGN.md §11.5): one a kingdom, from town hall II. While a finished one
    /// stands the player's troops fight by the priorities' table (Combat.TargetPriorities); without it — balanced, the
    /// table kept for when it stands again.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MilitaryHqNode : MonoBehaviour
    {
        private static readonly List<MilitaryHqNode> all = new List<MilitaryHqNode>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => all.Clear();

        private void OnEnable() { if (!all.Contains(this)) all.Add(this); }
        private void OnDisable() => all.Remove(this);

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
        public static bool Stands
        {
            get
            {
                for (int i = 0; i < all.Count; i++)
                    if (all[i] != null && all[i].GetComponent<ConstructionSite>() == null) return true;
                return false;
            }
        }

        /// <summary>May one be placed now: none yet, and a town hall of level GameBalance.HqHallLevel or higher.</summary>
        public static bool MayPlace(out string reason)
        {
            reason = null;
            if (Any) { reason = UI.Loc.Pick("Штаб уже є: один на королівство", "There is a headquarters already: one per kingdom"); return false; }
            int level = 0;
            foreach (TownHall h in TownHall.All) if (h != null) level = Mathf.Max(level, h.Level);
            if (level < GameBalance.HqHallLevel)
            {
                string roman = Crafting.ItemTypeNames.Roman(GameBalance.HqHallLevel);
                reason = UI.Loc.Pick($"Штаб — від ратуші {roman}", $"Headquarters need Town Hall {roman}");
                return false;
            }
            return true;
        }
    }
}
