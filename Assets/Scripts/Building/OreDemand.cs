using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Resources;

namespace BattleOfAges.Building
{
    /// <summary>
    /// What ore a settlement is after (docs/KNOWN_ISSUES.md 15/16, 2026-12-06): its hall's next step asks for so many
    /// pieces of a minimum tier, and lower ore counts toward it as what it melts into at the workbench (SmeltRatio to one).
    /// Miners on their own go down while that is short (or while there is hardly any ore at all) and come out once it is
    /// covered; a bench in a Crafts zone melts the stock up toward it, burning wood. Before this miners went only under
    /// MineWantOre and left at MineEnoughOre, so ore sat in between and the hall stood at II for want of ore II.
    /// </summary>
    public static class OreDemand
    {
        /// <summary>How many tiers below the goal still count: ten times less each, so six down is a millionth.</summary>
        private const int TiersCounted = 6;

        private struct Cached { public int Frame; public bool Short; public bool Plenty; }
        private static readonly Dictionary<TownHall, Cached> cache = new Dictionary<TownHall, Cached>();
        private static Cached noHall;
        private static readonly int[] counts = new int[OreTierHelper.MAX_TIERS];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { cache.Clear(); noHall = default; }

        /// <summary>The ore the hall's next step asks for: pieces and their minimum tier (0 pieces at the top level, without a hall, for the Central Empire).</summary>
        public static void HallGoal(TownHall hall, out int pieces, out int tier)
        {
            pieces = 0;
            tier = 0;
            if (hall == null || hall.Level >= TownHall.MaxLevel || CentralEmpire.Active) return;
            TownHall.UpgradeCost(hall.Level + 1, out _, out pieces, out tier);
        }

        /// <summary>
        /// Pieces of at least this tier the ore makes, the lower tiers melted up (SmeltRatio of one tier for one of the next).
        /// counts[t] is the ore of tier t.
        /// </summary>
        public static float Worth(IReadOnlyList<int> counts, int tier)
        {
            float worth = 0f;
            for (int t = Mathf.Max(0, tier - TiersCounted); t < counts.Count; t++)
            {
                if (counts[t] <= 0) continue;
                worth += t >= tier ? counts[t] : counts[t] / Mathf.Pow(GameBalance.SmeltRatio, tier - t);
            }
            return worth;
        }

        /// <summary>
        /// The next melt toward goalTier: the highest tier below it with SmeltRatio pieces in stock, as many pieces of the
        /// next tier as are wanted there (missing ones at the goal, times SmeltRatio for each tier further down) and as the
        /// stock and the wood (woodToSpend) allow. False: nothing to melt (or no wood).
        /// </summary>
        public static bool NextSmelt(IReadOnlyList<int> stock, int goalTier, int missing, int woodToSpend, out int fromTier, out int count)
        {
            fromTier = -1;
            count = 0;
            long wanted = missing; // pieces wanted at tier t + 1
            for (int t = goalTier - 1; t >= 0 && t >= goalTier - TiersCounted && wanted > 0; t--)
            {
                int have = t < stock.Count ? stock[t] : 0;
                if (have >= GameBalance.SmeltRatio)
                {
                    int wood = GameBalance.SmeltWood(t + 1);
                    long n = System.Math.Min(wanted, have / GameBalance.SmeltRatio);
                    if (wood > 0) n = System.Math.Min(n, woodToSpend / wood);
                    if (n <= 0) return false;
                    fromTier = t;
                    count = (int)n;
                    return true;
                }
                wanted = wanted * GameBalance.SmeltRatio - have;
            }
            return false;
        }

        /// <summary>Ore of each tier the settlement at this place has: its stock, and with mines also what waits in its mines. The array is reused.</summary>
        public static int[] Counts(Vector3 at, bool mines)
        {
            System.Array.Clear(counts, 0, counts.Length);
            ResourceManager rm = ResourceManager.Instance;
            if (rm != null)
            {
                SettlementStock stock = rm.For(at);
                foreach (var pair in stock.OreTiers()) counts[Mathf.Clamp(pair.Key, 0, counts.Length - 1)] += pair.Value;
            }
            if (mines)
            {
                TownHall hall = TownHall.Nearest(at);
                foreach (MineNode m in MineNode.ActiveMines)
                {
                    if (m == null || m.AccumulatedOreCount <= 0 || TownHall.Nearest(m.transform.position) != hall) continue;
                    for (int t = 0; t < counts.Length; t++) counts[t] += m.OreOfTier(t);
                }
            }
            return counts;
        }

        /// <summary>
        /// Ore runs short for the settlement at this place: under MineWantOre in all, or less than its hall's next step asks
        /// for (lower ore counted as what it melts into). Miners on their own go down then.
        /// </summary>
        public static bool Short(Vector3 at) => Get(at).Short;

        /// <summary>Plenty: the hall's next step covered and at least MineEnoughOre in all. Miners on their own come out.</summary>
        public static bool Plenty(Vector3 at) => Get(at).Plenty;

        private static Cached Get(Vector3 at)
        {
            TownHall hall = TownHall.Nearest(at);
            Cached c = hall != null ? (cache.TryGetValue(hall, out Cached got) ? got : default) : noHall;
            if (c.Frame == Time.frameCount && c.Frame != 0) return c;
            int[] ore = Counts(at, true);
            int all = 0;
            for (int t = 0; t < ore.Length; t++) all += ore[t];
            HallGoal(hall, out int pieces, out int tier);
            bool hallShort = pieces > 0 && Worth(ore, tier) < pieces;
            c = new Cached
            {
                Frame = Mathf.Max(1, Time.frameCount),
                Short = all < GameBalance.MineWantOre || hallShort,
                Plenty = !hallShort && all >= GameBalance.MineEnoughOre,
            };
            if (hall != null)
            {
                if (cache.Count > 64) cache.Clear(); // halls that fell
                cache[hall] = c;
            }
            else noHall = c;
            return c;
        }
    }
}
