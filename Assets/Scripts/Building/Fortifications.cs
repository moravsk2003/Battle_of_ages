using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.Resources;
using BattleOfAges.UI;

namespace BattleOfAges.Building
{
    /// <summary>
    /// The level (I..V, then one more each world epoch, §10.4) of the settlement's walls, apart from the ore each segment is built of (that is its strength):
    /// it raises the extra damage of those fighting from the walls (§10.5). Raised for all the walls at once, like the
    /// town hall; each step costs ore of the next tier (II needs tier I, ... V needs tier IV).
    /// </summary>
    public static class Fortifications
    {
        /// <summary>The highest level the world's epoch opens (V at the start, VI after the first fall of the empire).</summary>
        public static int MaxLevel => CentralEmpire.OpenLevel;
        public const int TopLevel = CentralEmpire.TopLevel;

        private static int level = 1;
        public static int Level { get => level; set => level = Mathf.Clamp(value, 1, MaxLevel); } // (a save sets WorldEpoch first)

        /// <summary>Extra damage of a unit on the walls at their level (on top of the height bonus).</summary>
        public static float DamageBonus => GameBalance.WallLevelDamageBonus[level];

        public static void UpgradeCost(int toLevel, out int wood, out int ore, out int tier)
        {
            int l = Mathf.Clamp(toLevel, 2, TopLevel);
            wood = GameBalance.WallLevelWood[l];
            ore = GameBalance.WallLevelOre[l];
            tier = l - 1;
            if (CentralEmpire.Active) wood = ore = 0;
        }

        public static bool CanUpgrade(out string reason)
        {
            reason = null;
            if (level >= MaxLevel) { reason = CentralEmpire.ShutReason(level + 1); return false; }
            if (WallSegment.Active.Count == 0) { reason = "Спершу збудуйте стіну"; return false; }
            UpgradeCost(level + 1, out int wood, out int ore, out int tier);
            ResourceManager rm = ResourceManager.Instance;
            if (rm == null) return true;
            if (rm.WoodCount < wood) { reason = $"Потрібно {wood} деревини"; return false; }
            if (rm.GetOreCountAtLeast(tier) < ore) { reason = $"Потрібно {ore} руди {Crafting.ItemTypeNames.Roman(tier)}+ (або переплавте нижчу на верстаці)"; return false; }
            return true;
        }

        public static bool TryUpgrade()
        {
            if (!CanUpgrade(out string reason))
            {
                UiSound.Play(UiSound.Kind.Error);
                StrategyHud.Notify(reason);
                return false;
            }
            UpgradeCost(level + 1, out int wood, out int ore, out int tier);
            ResourceManager rm = ResourceManager.Instance;
            if (rm != null)
            {
                rm.ConsumeResource(ResourceType.Wood, wood);
                rm.ConsumeOreAtLeast(tier, ore);
            }
            level++;
            GameSound.Play2D(GameSound.Kind.UpgradeBuilding);
            StrategyHud.Notify($"Стіни {ItemTypeNames.Roman(level)}: +{Mathf.RoundToInt(DamageBonus * 100f)}% шкоди зі стін");
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => level = 1;
    }
}
