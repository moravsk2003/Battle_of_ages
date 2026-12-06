using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.RTS;

namespace BattleOfAges.Combat
{
    /// <summary>What a unit sees a target as, for its priorities (docs/GAME_DESIGN.md §11.5).</summary>
    public enum TargetKind { Worker, Warrior, Archer, Knight, General, Hero }

    /// <summary>The weapon side of a kind of troops (more to come: cavalry, spearmen — new columns).</summary>
    public enum WeaponKind { Melee, Bow }

    /// <summary>
    /// One set of a kind of troops' priorities: how much the walk counts, how much a crowd round a target puts them off,
    /// whether they go for the weak or the strong, and each kind of target from "avoid" (-2) to "first" (+2).
    /// </summary>
    [Serializable]
    public class PrioritySet
    {
        public const int Kinds = 6, MinKind = -2, MaxKind = 2;
        public const float MaxWeight = 2f, Step = 0.25f;

        /// <summary>Weight of a metre of walk (0..2).</summary>
        public float Distance = 1f;
        /// <summary>Weight of each one already fighting the target (0..2; times GameBalance.TargetCrowdMetres).</summary>
        public float Crowd = 1f;
        /// <summary>-1: finish the weak off; +1: go for the strong.</summary>
        public float Strength;
        /// <summary>Per TargetKind, -2..+2.</summary>
        public int[] Kind = new int[Kinds];

        public PrioritySet Clone()
        {
            var c = (PrioritySet)MemberwiseClone();
            c.Kind = Kind != null ? (int[])Kind.Clone() : new int[Kinds];
            return c;
        }

        /// <summary>Nothing about the target but where it is and who fights it counts (no need to look at it).</summary>
        public bool Plain
        {
            get
            {
                if (Strength != 0f) return false;
                for (int i = 0; i < Kind.Length; i++) if (Kind[i] != 0) return false;
                return true;
            }
        }

        public int KindOf(TargetKind k) => Kind != null && (int)k < Kind.Length ? Kind[(int)k] : 0;

        public bool SameAs(PrioritySet o)
        {
            if (o == null || Distance != o.Distance || Crowd != o.Crowd || Strength != o.Strength) return false;
            for (int i = 0; i < Kinds; i++) if (KindOf((TargetKind)i) != o.KindOf((TargetKind)i)) return false;
            return true;
        }

        /// <summary>Back in range after a save or a command from elsewhere.</summary>
        public void Clamp()
        {
            Distance = Mathf.Clamp(Distance, 0f, MaxWeight);
            Crowd = Mathf.Clamp(Crowd, 0f, MaxWeight);
            Strength = Mathf.Clamp(Strength, -1f, 1f);
            if (Kind == null || Kind.Length != Kinds) { var k = new int[Kinds]; if (Kind != null) Array.Copy(Kind, k, Mathf.Min(Kinds, Kind.Length)); Kind = k; }
            for (int i = 0; i < Kinds; i++) Kind[i] = Mathf.Clamp(Kind[i], MinKind, MaxKind);
        }
    }

    /// <summary>
    /// A side's priorities: one set for everyone, and cells of the table "rank × weapon" that differ from it. A cell
    /// that is not set takes the common set (inherits it).
    /// </summary>
    [Serializable]
    public class PriorityTable
    {
        public const int Ranks = 5, Weapons = 2;

        [Serializable]
        public class Cell
        {
            public int Rank, Weapon;
            public PrioritySet Set = new PrioritySet();
        }

        public PrioritySet Common = new PrioritySet();
        /// <summary>Only the cells that differ (JsonUtility keeps no nulls in an array).</summary>
        public List<Cell> Cells = new List<Cell>();

        private Cell Find(UnitRank rank, WeaponKind weapon)
        {
            for (int i = 0; i < Cells.Count; i++)
                if (Cells[i].Rank == (int)rank && Cells[i].Weapon == (int)weapon) return Cells[i];
            return null;
        }

        public PrioritySet For(UnitRank rank, WeaponKind weapon) => Find(rank, weapon)?.Set ?? Common;

        public bool Overridden(UnitRank rank, WeaponKind weapon) => Find(rank, weapon) != null;

        /// <summary>This cell gets a set of its own (a copy of the given one).</summary>
        public void Set(UnitRank rank, WeaponKind weapon, PrioritySet set)
        {
            Cell c = Find(rank, weapon);
            if (c == null) Cells.Add(c = new Cell { Rank = (int)rank, Weapon = (int)weapon });
            c.Set = set.Clone();
            c.Set.Clamp();
        }

        /// <summary>Back to the common set.</summary>
        public void Reset(UnitRank rank, WeaponKind weapon) => Cells.RemoveAll(c => c.Rank == (int)rank && c.Weapon == (int)weapon);

        public PriorityTable Clone() => FromJson(JsonUtility.ToJson(this));

        public static PriorityTable FromJson(string json)
        {
            PriorityTable t = null;
            if (!string.IsNullOrEmpty(json)) { try { t = JsonUtility.FromJson<PriorityTable>(json); } catch (ArgumentException) { t = null; } }
            if (t == null) t = new PriorityTable();
            if (t.Common == null) t.Common = new PrioritySet();
            t.Common.Clamp();
            if (t.Cells == null) t.Cells = new List<Cell>();
            t.Cells.RemoveAll(c => c == null || c.Set == null || c.Rank < 0 || c.Rank >= Ranks || c.Weapon < 0 || c.Weapon >= Weapons);
            foreach (Cell c in t.Cells) c.Set.Clamp();
            return t;
        }
    }

    /// <summary>
    /// Choosing a target by its price, not just the nearest enemy (§11.5): price = walk × weight + those already fighting
    /// it × crowd (not for a hero) − strength − the kind's priority. No hard cap on attackers: the crowd only spreads
    /// over free enemies when there are some near. The player's side uses its table while a military headquarters stands;
    /// everyone else (and the player without one) uses the balanced set.
    /// </summary>
    public static class TargetPriorities
    {
        /// <summary>The ready-made sets: balanced, hunting the hero, archers on archers, sparing workers.</summary>
        public enum Preset { Balanced, HeroHunt, ArchersOnArchers, SpareWorkers, HuntWorkers }

        public static readonly PrioritySet Balanced = new PrioritySet();
        /// <summary>A weakening's raiders (§22.12): workers first, then archers, fighters last, and not all on one.</summary>
        public static readonly PrioritySet HuntWorkers = TableOf(Preset.HuntWorkers).Common;

        private static PriorityTable player = new PriorityTable();
        private static readonly int[] buffer = new int[128];

        /// <summary>The player side's table (kept while the headquarters is down; used only while one stands).</summary>
        public static PriorityTable Player => player;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            player = new PriorityTable();
            System.Array.Clear(kindOwner, 0, kindOwner.Length);
        }

        // Each grid agent's kind and strength as a target, looked up (three GetComponent) at most twice a second rather
        // than for every candidate of every pick: a rank, a hero's crown or new gear shows within half a second
        private const float KindKeepSeconds = 0.5f;
        private const int KindKeepFrames = 30;
        private static Component[] kindOwner = new Component[256];
        private static TargetKind[] kindOf = new TargetKind[256];
        private static float[] strengthOf = new float[256], kindTime = new float[256];
        private static int[] kindFrame = new int[256];

        /// <summary>KindOf the grid agent id, kept a little while for its owner.</summary>
        private static TargetKind KindOfAgent(int id, out float strength)
        {
            Component owner = UnitSpatialGrid.Owner(id);
            if ((object)owner == null) return KindOf(owner, out strength);
            if (id >= kindOwner.Length)
            {
                int n = Mathf.NextPowerOfTwo(id + 1);
                System.Array.Resize(ref kindOwner, n);
                System.Array.Resize(ref kindOf, n);
                System.Array.Resize(ref strengthOf, n);
                System.Array.Resize(ref kindTime, n);
                System.Array.Resize(ref kindFrame, n);
            }
            float now = Time.realtimeSinceStartup;
            int frame = Time.frameCount;
            if (ReferenceEquals(kindOwner[id], owner) && now - kindTime[id] < KindKeepSeconds && frame - kindFrame[id] < KindKeepFrames)
            {
                strength = strengthOf[id];
                return kindOf[id];
            }
            TargetKind kind = KindOf(owner, out strength);
            kindOwner[id] = owner;
            kindOf[id] = kind;
            strengthOf[id] = strength;
            kindTime[id] = now;
            kindFrame[id] = frame;
            return kind;
        }

        public static void SetPlayerTable(PriorityTable table) => player = table != null ? table.Clone() : new PriorityTable();

        public static string SaveJson() => JsonUtility.ToJson(player);
        public static void LoadJson(string json) => player = PriorityTable.FromJson(json);

        /// <summary>A ready-made table (the set for every cell; archers on archers: only the bow column differs).</summary>
        public static PriorityTable TableOf(Preset preset)
        {
            var t = new PriorityTable();
            switch (preset)
            {
                case Preset.HeroHunt:
                    t.Common.Kind[(int)TargetKind.Hero] = 2;
                    t.Common.Kind[(int)TargetKind.General] = 1;
                    t.Common.Strength = 0.5f;
                    break;
                case Preset.ArchersOnArchers:
                    var bows = new PrioritySet();
                    bows.Kind[(int)TargetKind.Archer] = 2;
                    for (int r = 0; r < PriorityTable.Ranks; r++) t.Set((UnitRank)r, WeaponKind.Bow, bows);
                    break;
                case Preset.SpareWorkers:
                    t.Common.Kind[(int)TargetKind.Worker] = -2;
                    break;
                case Preset.HuntWorkers:
                    t.Common.Kind[(int)TargetKind.Worker] = 2;
                    t.Common.Kind[(int)TargetKind.Archer] = 1;
                    t.Common.Strength = -0.5f;
                    break;
            }
            return t;
        }

        /// <summary>The table this side uses now.</summary>
        public static PriorityTable TableFor(int team) =>
            team == UnitSpatialGrid.TeamPlayer && Building.MilitaryHqNode.Stands ? player : null;

        /// <summary>The set a unit of this side, rank and weapon fights by.</summary>
        public static PrioritySet SetFor(int team, UnitRank rank, bool ranged)
        {
            PriorityTable t = TableFor(team);
            return t != null ? t.For(rank, ranged ? WeaponKind.Bow : WeaponKind.Melee) : Balanced;
        }

        public static PrioritySet SetFor(int team, UnitProgress progress, CombatUnit combat) =>
            SetFor(team, progress != null ? progress.Rank : UnitRank.Person, combat != null && combat.IsRanged);

        /// <summary>The price of a target, in metres of walk; the cheapest one is taken.</summary>
        public static float Cost(PrioritySet s, float distance, int attackers, TargetKind kind, float strengthRatio)
        {
            float c = distance * s.Distance;
            if (kind != TargetKind.Hero) c += attackers * s.Crowd * GameBalance.TargetCrowdMetres;
            c -= s.KindOf(kind) * GameBalance.TargetKindMetres;
            if (s.Strength != 0f && strengthRatio > 0f) c -= s.Strength * Mathf.Log(strengthRatio, 2f) * GameBalance.TargetStrengthMetres;
            return c;
        }

        /// <summary>What a body in the world is, as a target, and how strong (its strength; 1 when it fights not).</summary>
        public static TargetKind KindOf(Component owner, out float strength)
        {
            strength = 1f;
            if (owner == null) return TargetKind.Warrior;
            CombatUnit combat = owner.GetComponent<CombatUnit>();
            if (combat != null) strength = Mathf.Max(0.01f, combat.Strength);
            UnitProgress progress = owner.GetComponent<UnitProgress>();
            if ((owner is RtsUnit r && r.IsHero) || (progress != null && progress.IsHero) || owner.GetComponent<HeroProgress>() != null) return TargetKind.Hero;
            if (combat != null && combat.IsRanged) return TargetKind.Archer;
            if (progress == null) return TargetKind.Warrior;
            switch (progress.Rank)
            {
                case UnitRank.Person: return TargetKind.Worker;
                case UnitRank.Knight:
                case UnitRank.Captain: return TargetKind.Knight; // heavy plate, as a knight's: struck as one
                case UnitRank.General: return TargetKind.General;
                default: return TargetKind.Warrior;
            }
        }

        /// <summary>The grid id of the unit this health belongs to (-1: none, the player's character, a building).</summary>
        public static int GridIdOf(HealthComponent h)
        {
            if (h == null) return -1;
            if (h.TryGetComponent(out RtsUnit u)) return u.GridId;
            if (h.TryGetComponent(out AI.AIBaseController a)) return a.GridId;
            return -1;
        }

        /// <summary>
        /// The cheapest enemy of this side within radius (-1: none), and its price. keep: the one fought now — kept unless
        /// another is GameBalance.TargetSwitchMargin cheaper (its own place among the attackers is not counted against it).
        /// </summary>
        /// <param name="noHalls">A weakening's raider (§22.12): not a kingdom's hall, which stands in the grid too.</param>
        public static int Pick(Vector3 point, float radius, int myTeam, PrioritySet set, float myStrength, out float cost, int excludeId = -1, int keep = -1, bool noHalls = false)
        {
            cost = float.MaxValue;
            if (set == null) set = Balanced;
            int n = UnitSpatialGrid.QueryEnemies(point, radius, myTeam, buffer, excludeId);
            bool plain = set.Plain;
            float mine = Mathf.Max(0.01f, myStrength);
            int best = -1;
            float keepCost = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                int id = buffer[i];
                if (noHalls && UnitSpatialGrid.Owner(id) is AI.NpcKingdom) continue;
                Vector3 d = UnitSpatialGrid.Position(id) - point;
                float distance = Mathf.Sqrt(d.x * d.x + d.z * d.z);
                int attackers = UnitSpatialGrid.Attackers(id);
                if (id == keep && attackers > 0) attackers--;
                TargetKind kind = TargetKind.Warrior;
                float ratio = 1f;
                if (!plain) { kind = KindOfAgent(id, out float strength); ratio = strength / mine; }
                float c = Cost(set, distance, attackers, kind, ratio);
                if (id == keep) keepCost = c;
                if (c < cost) { cost = c; best = id; }
            }
            if (keep >= 0 && keepCost < float.MaxValue && keepCost <= cost + GameBalance.TargetSwitchMargin) { cost = keepCost; return keep; }
            return best;
        }

        /// <summary>The price of a body that is not in the grid (the player's character): its walk, its kind, no crowd.</summary>
        public static float CostOf(PrioritySet set, Vector3 from, float myStrength, HealthComponent target)
        {
            if (set == null) set = Balanced;
            Vector3 d = target.transform.position - from;
            float distance = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            if (set.Plain) return Cost(set, distance, 0, TargetKind.Hero, 1f);
            TargetKind kind = KindOf(target, out float strength);
            return Cost(set, distance, 0, kind, strength / Mathf.Max(0.01f, myStrength));
        }
    }
}
