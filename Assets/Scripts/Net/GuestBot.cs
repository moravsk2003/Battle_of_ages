using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.RTS;
using BattleOfAges.SaveLoad;

namespace BattleOfAges.Net
{
    /// <summary>
    /// The bot that keeps an absent player's kingdom on the host (docs/GAME_DESIGN.md §14.4): a "guardian". The host raises
    /// the kingdom from the guest's last save as an NPC kingdom that only guards: far from everyone in numbers (FarWorld),
    /// near someone as real units (KingdomRealm.Sync). Its people work on and defend their home, its hero stands by the hall
    /// and fights only when attacked; it never grows, builds, raids, spends or falls. When the player comes back the bot
    /// gives the kingdom up, and the player's save loses whom the bot lost.
    /// </summary>
    public static class GuestBot
    {
        /// <summary>The bot's kingdom of this guest, far or real (null: none).</summary>
        public static KingdomState FarOf(GuestRecord guest)
        {
            foreach (KingdomState s in KingdomRealm.Far) if (Keeps(s.GuestToken, guest)) return s;
            return null;
        }

        public static NpcKingdom RealOf(GuestRecord guest)
        {
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && Keeps(k.GuestToken, guest)) return k;
            return null;
        }

        public static KingdomState FarOf(string token) => FarOf(new GuestRecord { Token = token });
        public static NpcKingdom RealOf(string token) => RealOf(new GuestRecord { Token = token });
        public static bool Has(string token) => Has(new GuestRecord { Token = token });

        /// <summary>Whether a bot kept under this token is the guest's: its token, or the one its place had before the host gave it on.</summary>
        private static bool Keeps(string kept, GuestRecord guest) =>
            guest != null && !string.IsNullOrEmpty(kept) && (kept == guest.Token || kept == guest.FormerToken);

        /// <summary>How far round its place a bot's worker walks, and the chance a second it swings its tool when it stands there.</summary>
        public const float WorkRadius = 3f, SwingChance = 0.35f;

        /// <summary>
        /// A bot's people at work over these game hours (§14.4: they work on while their player is away), at the rates of an
        /// NPC kingdom's people (GameBalance.Kingdom*PerWorkerHour): wood, ore and food made, less the food everyone eats. Food
        /// never goes under nothing: the player's own stock is not eaten into. What they make goes into the player's save
        /// when the bot gives the kingdom back (Patch).
        /// </summary>
        public static void Work(ref float wood, ref float ore, ref float food, float hours, int workers, int population)
        {
            if (hours <= 0f) return;
            workers = Mathf.Max(0, workers);
            wood += workers * GameBalance.KingdomWoodPerWorkerHour * hours;
            ore += workers * GameBalance.KingdomOrePerWorkerHour * hours;
            food = Mathf.Max(0f, food + workers * GameBalance.KingdomFoodPerWorkerHour * hours - BattleOfAges.Resources.ResourceManager.Eaten(Mathf.Max(0, population), hours));
        }

        /// <summary>Building kinds a guest's people work at.</summary>
        private static bool WorkPlace(BuildingType t) =>
            t == BuildingType.Field || t == BuildingType.Sawmill || t == BuildingType.Mine || t == BuildingType.Workbench
            || t == BuildingType.StorageChest || t == BuildingType.Market;

        /// <summary>Ore made by the bot's people, by tier as a mine gives it: 80% tier 0, 18% tier I, the rest tier II.</summary>
        public static void SplitOre(int ore, out int tier0, out int tier1, out int tier2)
        {
            tier2 = Mathf.FloorToInt(ore * 0.02f);
            tier1 = Mathf.FloorToInt(ore * 0.18f);
            tier0 = Mathf.Max(0, ore - tier1 - tier2);
        }

        /// <summary>A bot's side: hostile to everyone else, apart from the live players' sides (RemoteUnits.TeamOf goes by connection).</summary>
        public static int TeamOf(int guestNumber) => RemoteUnits.RemotePlayerTeam + 500 + Mathf.Max(0, guestNumber);

        /// <summary>The hit owner of a bot's shown buildings: blows at them go nowhere (an absent player's base stands, §14.4).</summary>
        public static int BuildingOwner(int guestNumber) => BotOwnerFirst + Mathf.Clamp(guestNumber, 0, 255 - BotOwnerFirst);
        public const int BotOwnerFirst = 200;

        public static bool Has(GuestRecord guest) => guest != null && (FarOf(guest) != null || RealOf(guest) != null);

        /// <summary>The guest's kingdom now kept by a bot (none if it is kept already or there is no save to raise it from).</summary>
        public static KingdomState Raise(GuestRecord guest)
        {
            if (guest == null || string.IsNullOrEmpty(guest.Save) || Has(guest)) return null;
            SaveData save = JsonUtility.FromJson<SaveData>(guest.Save);
            if (save == null) return null;
            BattleOfAges.SaveLoad.SaveSystem.Migrate(save); // (a guest's save from before the captain: its ranks move up)
            KingdomState s = FromSave(save, guest);
            KingdomRealm.AddFar(s);
            return s;
        }

        /// <summary>The bot gives the kingdom back: it leaves the world, and the guest's save loses whom it lost. False: no bot kept it.</summary>
        public static bool Retire(GuestRecord guest)
        {
            if (guest == null) return false;
            KingdomState kept = FarOf(guest);
            if (kept != null) KingdomRealm.RemoveFar(kept);
            else
            {
                NpcKingdom real = RealOf(guest);
                if (real == null) return false;
                kept = real.ToState();
                real.Dissolve();
            }
            if (string.IsNullOrEmpty(guest.Save)) return true;
            SaveData save = JsonUtility.FromJson<SaveData>(guest.Save);
            if (save == null) return true;
            BattleOfAges.SaveLoad.SaveSystem.Migrate(save);
            Patch(save, kept);
            guest.Save = JsonUtility.ToJson(save);
            return true;
        }

        /// <summary>The kingdom as a guardian's state: its hall where the guest's stands, its people as they were, its hero at home.</summary>
        public static KingdomState FromSave(SaveData save, GuestRecord guest)
        {
            var s = new KingdomState
            {
                Name = LobbyHost.NameOf(guest) + " (бот)", GuestToken = guest.Token,
                Team = TeamOf(guest.Number),
                Age = 0f, LastRaidEnd = -1000f
            };
            Vector3 home = save.Player.Position;
            bool hall = false;
            foreach (BuildingSave b in save.Buildings)
                if (b.Type == (int)BuildingType.TownHall && !b.UnderConstruction) { home = b.Position; s.Hall = Mathf.Max(1, b.Level); s.HallHealth = b.Health; hall = true; break; }
            if (!hall && save.Units.Count > 0)
            {
                Vector3 sum = Vector3.zero;
                foreach (UnitSave u in save.Units) sum += u.Position;
                home = sum / save.Units.Count;
            }
            s.Home = home;
            // What they make while kept starts from nothing (not a kingdom's start stock); where they work
            s.Wood = 0f; s.Ore = 0f; s.Food = 0f;
            foreach (BuildingSave b in save.Buildings)
                if (!b.UnderConstruction && WorkPlace((BuildingType)b.Type)) s.WorkSpots.Add(b.Position);
            for (int i = 0; i < save.Units.Count; i++)
            {
                UnitSave u = save.Units[i];
                s.Subjects.Add(new UnitState { Rank = Mathf.Max(0, u.Rank), BattleXp = u.BattleXp, Health = u.Health, Position = u.Position, Origin = i + 1 });
            }
            // Its hero: a general (§11.1, the player's hero), its class and experience, waiting by the hall
            s.HasKing = save.Player.Health > 0;
            s.King = new UnitState { Rank = (int)UnitRank.General, Health = save.Player.Health, Position = home + new Vector3(3f, 0f, 3f) };
            s.KingClass = save.Player.Class;
            s.KingTotalXp = TotalXp(save.Player);
            return s.EnsureIds();
        }

        private static void AddOre(SaveData save, int tier, int count)
        {
            if (count <= 0) return;
            for (int i = 0; i < save.Ore.Count; i++)
                if (save.Ore[i].Tier == tier) { save.Ore[i] = new TierCount(tier, save.Ore[i].Count + count); return; }
            save.Ore.Add(new TierCount(tier, count));
        }

        /// <summary>All the experience a saved hero has had: its level's and what it has toward the next.</summary>
        public static int TotalXp(PlayerSave p)
        {
            int xp = p.Xp;
            for (int l = 1; l < p.Level; l++) xp += HeroProgress.XpForLevelUp(l);
            return xp;
        }

        /// <summary>Experience the hero won while its bot fought for it, levels and their points with it (as HeroProgress.AddXp).</summary>
        public static void GiveHeroXp(PlayerSave p, int amount)
        {
            if (amount <= 0) return;
            p.Xp += amount;
            p.Level = Mathf.Max(1, p.Level);
            while (p.Xp >= HeroProgress.XpForLevelUp(p.Level))
            {
                p.Xp -= HeroProgress.XpForLevelUp(p.Level);
                p.Level++;
                p.AttributePoints++;
                p.SkillPoints++;
            }
        }

        /// <summary>The guest's save after its bot: the fallen are gone, the hurt are hurt; its buildings and stores are as it left them.</summary>
        public static void Patch(SaveData save, KingdomState kept)
        {
            var alive = new Dictionary<int, UnitState>();
            foreach (UnitState u in kept.Subjects) if (u.Origin > 0) alive[u.Origin] = u;
            foreach (ArmyState a in kept.Armies) foreach (UnitState u in a.Units) if (u.Origin > 0) alive[u.Origin] = u;
            var units = new List<UnitSave>();
            for (int i = 0; i < save.Units.Count; i++)
            {
                if (!alive.TryGetValue(i + 1, out UnitState u)) continue;
                UnitSave saved = save.Units[i];
                if (u.Health > 0) saved.Health = saved.Health > 0 ? Mathf.Min(saved.Health, u.Health) : u.Health;
                // What it learnt fighting for the bot stays (§14.4 had it lost)
                saved.BattleXp = Mathf.Max(saved.BattleXp, u.BattleXp);
                if (u.Rank > saved.Rank) saved.Rank = u.Rank;
                units.Add(saved);
            }
            save.Units = units;
            // The hero: hurt as the bot's was; fallen, it comes back with its player barely alive (no heir takes it: §14.4)
            GiveHeroXp(save.Player, kept.KingTotalXp - TotalXp(save.Player));
            // What its people made while kept
            save.Wood += Mathf.Max(0, Mathf.FloorToInt(kept.Wood));
            SplitOre(Mathf.Max(0, Mathf.FloorToInt(kept.Ore)), out int ore0, out int ore1, out int ore2);
            AddOre(save, 0, ore0); AddOre(save, 1, ore1); AddOre(save, 2, ore2);
            if (save.Food >= 0f && kept.Food > 0f) save.Food += kept.Food;
            if (kept.HasKing && kept.King.Health > 0) save.Player.Health = save.Player.Health > 0 ? Mathf.Min(save.Player.Health, kept.King.Health) : kept.King.Health;
            else if (!kept.HasKing) save.Player.Health = 1;
        }
    }
}
