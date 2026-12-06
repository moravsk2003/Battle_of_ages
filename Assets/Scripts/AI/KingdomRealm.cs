using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.SaveLoad;
using BattleOfAges.World;

namespace BattleOfAges.AI
{
    /// <summary>
    /// Every NPC hero of a campaign (M1 steps 4-5, docs/GAME_DESIGN.md §18.2): kings and free heroes on their start
    /// sites. A kingdom is real (NpcKingdom, people and a hall) when it is one of the few nearest the player's home or
    /// the hero comes near; otherwise it is only its state (the save's KingdomState), and it grows by formula once a game
    /// hour on the same numbers as a real one (work, births, promotions, the hall): the first small piece of the
    /// abstract layer (§6.2, M6). Coming near makes it real from its state; leaving folds it back. The endless seed-0
    /// world keeps M0's three kings at hand and does not use this.
    /// </summary>
    public sealed class KingdomRealm : MonoBehaviour
    {
        private static readonly List<KingdomState> far = new List<KingdomState>();
        private static KingdomRealm instance;
        private float hourClock, syncClock;
        /// <summary>People of a kingdom made real that come into the scene each frame.</summary>
        public const int ArrivalsPerFrame = 2;

        public static bool Active => WorldSettings.Bounded;
        /// <summary>The kingdoms that are only data now.</summary>
        public static IReadOnlyList<KingdomState> Far => far;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { far.Clear(); instance = null; }

        /// <summary>Forgets every far kingdom (a new campaign, back to the menu): the next campaign founds its own.</summary>
        public static void Clear() => far.Clear();

        /// <summary>A kingdom joins the far ones (it turns real on the next look if it should).</summary>
        public static void AddFar(KingdomState s)
        {
            Ensure();
            far.Add(s.EnsureIds());
        }

        /// <summary>Takes this far kingdom out of the world (it has gone back to its player).</summary>
        public static bool RemoveFar(KingdomState s) => far.Remove(s);

        private static void Ensure()
        {
            if (instance == null) instance = new GameObject("KingdomRealm").AddComponent<KingdomRealm>();
        }

        /// <summary>Is any kingdom against the player still standing out of sight (no victory yet)?</summary>
        public static bool AnyStandingFar()
        {
            foreach (KingdomState s in far) if (!s.Defeated && !s.Free) return true;
            return false;
        }

        /// <summary>
        /// The nearest kingdom against the player still standing, near or far (no free band): false when there is none.
        /// It is what the minimap points at until the world map of §5.4 is there: the world is kilometres wide and
        /// nothing else tells the player which way to go.
        /// </summary>
        public static bool NearestEnemy(Vector3 from, out string name, out Vector3 at)
        {
            string bestName = null;
            Vector3 bestAt = from;
            float best = float.MaxValue;
            void Consider(string n, Vector3 p)
            {
                float d = Flat(from, p);
                if (d < best) { best = d; bestName = n; bestAt = p; }
            }
            foreach (KingdomState s in far) if (!s.Defeated && !s.Free) Consider(s.Name, s.Home);
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && !k.IsDefeated && !k.Free && k.AgainstPlayer) Consider(k.KingdomName, k.Home);
            name = bestName;
            at = bestAt;
            return name != null;
        }

        // ------------------------------------------------------------------ a new campaign

        /// <summary>The campaign's heroes on their sites: heroes - 1 of them (the player is one), a share kings, the rest free.</summary>
        public static void FoundCampaign(int heroes = -1, float kingShare = -1f)
        {
            if (heroes < 0) heroes = GameBalance.CampaignHeroes;
            if (kingShare < 0f) kingShare = GameBalance.CampaignKingShare;
            NpcKingdom.RemoveAll();
            far.Clear();
            List<Vector3> sites = StartSites.Choose(Mathf.Max(0, heroes - 1));
            int kings = Mathf.RoundToInt(sites.Count * kingShare);
            var rng = new System.Random(WorldSettings.Seed ^ 0x4B49);
            int empire = CentralEmpire.Active ? -1 : EmpireSite(sites);
            int demon = DemonMode.Active ? -1 : DemonSite(sites, empire, kings);
            int nameIndex = 0;
            for (int i = 0; i < sites.Count; i++)
            {
                bool isDemon = i == demon;
                bool free = isDemon || (i >= kings && i != empire);
                bool multi = i != empire && !isDemon && rng.NextDouble() < GameBalance.NpcMulticlassChance;
                HeroClass forced = isDemon ? HeroClass.Demon
                    : multi ? HeroClassRules.Multiclasses[rng.Next(HeroClassRules.Multiclasses.Length)] : HeroClass.None;
                float squadFactor = i == empire ? GameBalance.EmpireStartSquadFactor : multi ? GameBalance.MulticlassStartSquadFactor : 1f;
                int minU = multi ? GameBalance.MulticlassStartPeopleMin : -1;
                int maxU = multi ? GameBalance.MulticlassStartPeopleMax : -1;
                string name;
                if (isDemon) name = "Демон";
                else if (i == empire) name = "Центральна імперія";
                else
                {
                    string baseName = NpcKingdom.CampaignNameAt(nameIndex++);
                    name = free ? "Ватага: " + baseName : baseName;
                }
                KingdomState state = NewState(sites[i], name, free, RTS.UnitSpatialGrid.TeamKingdomFirst + i, rng,
                                              squadFactor, forced, minU, maxU);
                if (i == empire)
                {
                    state.Empire = true;
                    state.Hall = 1;
                    state.HallHealth = GameBalance.TownHallHealth[1];
                }
                else if (isDemon)
                {
                    state.Demon = true;
                    state.Subjects.Clear();
                    state.Wood = 0f;
                    Diplomacy.SetWorldEnemy(state.Team, true);
                }
                far.Add(state);
            }
            Ensure();
            instance.Sync();
        }

        /// <summary>Site for the world's wandering NPC Demon: furthest from the player's start other than the Empire (preferring a free-hero slot).</summary>
        private static int DemonSite(List<Vector3> sites, int empire, int kings)
        {
            int best = -1;
            float bestSqr = -1f;
            for (int pass = 0; pass < 2 && best < 0; pass++)
                for (int i = 0; i < sites.Count; i++)
                {
                    if (i == empire) continue;
                    if (pass == 0 && i < kings) continue; // prefer a free-hero slot first
                    float d = sites[i].x * sites[i].x + sites[i].z * sites[i].z;
                    if (d > bestSqr) { bestSqr = d; best = i; }
                }
            return best;
        }

        /// <summary>
        /// Every world has its Central Empire (§9.1.1), unless the player's hero is its bearer: placed in the central inner
        /// ring (closest site outside the immediate RealKingdomsNearHome neighbours and the starting buffer, scaled down on
        /// small worlds) instead of the outer edge, now that diplomacy (§22) keeps it neutral at the start.
        /// </summary>
        public static int EmpireSite(List<Vector3> sites)
        {
            if (sites == null || sites.Count == 0) return -1;
            var order = new List<(float sqr, int index)>(sites.Count);
            for (int i = 0; i < sites.Count; i++)
                order.Add((sites[i].x * sites[i].x + sites[i].z * sites[i].z, i));
            order.Sort((a, b) => a.sqr.CompareTo(b.sqr));

            float minRadius = WorldSettings.Bounded
                ? Mathf.Min(GameBalance.MaterializeRadius, WorldSettings.PlayableHalf * 0.5f)
                : GameBalance.MaterializeRadius;
            float minSqr = minRadius * minRadius;
            int skip = sites.Count > GameBalance.RealKingdomsNearHome ? GameBalance.RealKingdomsNearHome : 0;

            for (int i = skip; i < order.Count; i++)
                if (order[i].sqr >= minSqr) return order[i].index;
            return order[skip].index;
        }

        /// <summary>A hero's start (§7.1): the hero, a mixed starting squad (squadFactor times as strong) and KingdomStartWood wood on level ground, no hall.</summary>
        public static KingdomState NewState(Vector3 site, string name, bool free, int team, System.Random rng, float squadFactor = 1f, HeroClass forcedClass = HeroClass.None, int minUnits = -1, int maxUnits = -1)
        {
            BuildSite.FindLevel(site, 7f, GameBalance.KingdomSiteSearchRadius, GameBalance.KingdomSiteMaxRise, out site);
            var s = new KingdomState
            {
                Name = name, Home = site, Hall = 0, Wood = GameBalance.KingdomStartWood, Food = GameBalance.FoodStart, Free = free, Team = team, HasKing = true,
                KingClass = forcedClass != HeroClass.None ? (int)forcedClass : rng.Next((int)HeroClass.Tank, (int)HeroClass.Dd + 1),
                King = new UnitState { Rank = (int)UnitRank.General, Position = Around(site, rng) }
            };
            foreach (UnitRank r in NpcKingdom.RandomStartSquad(rng, squadFactor, minUnits, maxUnits)) s.Subjects.Add(new UnitState { Rank = (int)r, Position = Around(site, rng) });
            return s.EnsureIds();
        }

        private static Vector3 Around(Vector3 home, System.Random rng)
        {
            float a = (float)rng.NextDouble() * Mathf.PI * 2f, r = 5f + (float)rng.NextDouble() * 5f;
            Vector3 p = home + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            p.y = InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z);
            return p;
        }

        // ------------------------------------------------------------------ saves

        /// <summary>
        /// The world's kingdoms, standing or fallen, real or far, for the empire's 20% (§9.1.1): not the empire itself,
        /// free bands or a player's kingdom kept by a bot.
        /// </summary>
        public static int WorldKingdomCount()
        {
            int n = 0;
            foreach (KingdomState s in far) if (s != null && !s.Empire && !s.Free && !s.Guardian) n++;
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && !k.IsEmpire && !k.Free && !k.Guardian) n++;
            return n;
        }

        /// <summary>Every kingdom for a save, real or far.</summary>
        public static List<KingdomState> AllStates()
        {
            var list = new List<KingdomState>(far);
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null) list.Add(k.ToState());
            return list;
        }

        /// <summary>A loaded campaign: all of them far first, then the ones that should be real become real.</summary>
        public static void Load(List<KingdomState> states)
        {
            NpcKingdom.RemoveAll();
            far.Clear();
            far.AddRange(states);
            foreach (KingdomState s in far) if (s != null && s.Demon && !s.Defeated) Diplomacy.SetWorldEnemy(s.Team, true);
            Ensure();
            instance.Sync();
        }

        // ------------------------------------------------------------------ near and far

        private void Update()
        {
            if (!Active) return;
            float hours = WorldClock.HoursOf(Time.deltaTime);
            hourClock += hours;
            if (hourClock >= 1f)
            {
                foreach (KingdomState s in far) s.PendingHours += hourClock;
                hourClock = 0f;
                tickCursor = 0;
            }
            guestBases = null; // (looked up once a frame, when a far king needs them)
            TickFar();
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && k.Arriving > 0) k.ArriveMore(ArrivalsPerFrame);
            syncClock -= Time.deltaTime;
            if (syncClock <= 0f) { syncClock = 1f; Sync(); }
        }

        private int tickCursor;
        private readonly System.Diagnostics.Stopwatch tickWatch = new System.Diagnostics.Stopwatch();

        /// <summary>Lives the far kingdoms' hour a few at a time, within the frame's budget (§17: at most 2 ms); the rest next frame.</summary>
        private void TickFar()
        {
            if (tickCursor >= far.Count) return;
            tickWatch.Restart();
            Vector3 home = HomeOfPlayer();
            while (tickCursor < far.Count && tickWatch.Elapsed.TotalMilliseconds < GameBalance.FarTickBudgetMs)
            {
                KingdomState s = far[tickCursor++];
                if (s.PendingHours <= 0f) continue;
                float hours = s.PendingHours;
                s.PendingHours = 0f;
                Advance(s, hours);
                FarWorld.Hour(s, far, hours, new System.Random(KingdomTown.Seed(s.Name) ^ Mathf.FloorToInt(s.Age * 7f)), home, PlayerAs(s), RealHome, GuestsAs(s));
            }
        }

        private static readonly int[] guardBuffer = new int[256];
        private static List<(int Number, Vector3 At)> guestBases;

        /// <summary>In a game with others, on the host: each guest's base as this far king weighs it (none elsewhere).</summary>
        private static List<FarWorld.PlayerTarget> GuestsAs(KingdomState s)
        {
            if (!Net.NetSession.IsHost) return null;
            if (guestBases == null) guestBases = Net.NetSession.Current.GuestBases();
            if (guestBases.Count == 0) return null;
            var targets = new List<FarWorld.PlayerTarget>(guestBases.Count);
            foreach ((int number, Vector3 at) in guestBases)
            {
                var guards = new List<HealthComponent>();
                int n = RTS.UnitSpatialGrid.QueryEnemies(at, GameBalance.KingdomGuardRadius, s.Team, guardBuffer);
                for (int i = 0; i < n; i++)
                {
                    HealthComponent h = RTS.UnitSpatialGrid.Health(guardBuffer[i]);
                    if (h != null && h.IsAlive) guards.Add(h);
                }
                targets.Add(new FarWorld.PlayerTarget { Number = number, Position = at, Guards = NpcKingdom.PowerOf(guards) });
            }
            return targets;
        }

        /// <summary>Where this player's base is: 0 the host's own, else a guest's (null: it has left).</summary>
        private static Vector3? BaseOfPlayer(int number, Vector3 home)
        {
            if (number == 0) return home;
            if (!Net.NetSession.IsHost) return null;
            if (guestBases == null) guestBases = Net.NetSession.Current.GuestBases();
            foreach ((int n, Vector3 at) in guestBases) if (n == number) return at;
            return null;
        }

        /// <summary>The player's settlement as this far king weighs it; none while the player has no hall and no hero (the same terms as RaidTargets).</summary>
        private static FarWorld.PlayerTarget? PlayerAs(KingdomState s)
        {
            if (TownHall.Current == null && Managers.GameContext.Player == null) return null;
            Vector3 at = TownHall.Current != null ? TownHall.Current.transform.position : Hero();
            var guards = new List<HealthComponent>();
            int n = RTS.UnitSpatialGrid.QueryEnemies(at, GameBalance.KingdomGuardRadius, s.Team, guardBuffer);
            for (int i = 0; i < n; i++)
            {
                HealthComponent h = RTS.UnitSpatialGrid.Health(guardBuffer[i]);
                if (h != null && h.IsAlive) guards.Add(h);
            }
            // At peace with the player (Diplomacy, §22.12) its people are no enemies yet, but they guard it all the same
            if (!RTS.UnitSpatialGrid.Hostile(s.Team, RTS.UnitSpatialGrid.TeamPlayer))
            {
                n = RTS.UnitSpatialGrid.Query(at, GameBalance.KingdomGuardRadius, RTS.UnitSpatialGrid.TeamPlayer, guardBuffer);
                for (int i = 0; i < n; i++)
                {
                    HealthComponent h = RTS.UnitSpatialGrid.Health(guardBuffer[i]);
                    if (h != null && h.IsAlive && !guards.Contains(h)) guards.Add(h);
                }
            }
            GameObject player = Managers.GameContext.Player;
            HealthComponent hero = player != null ? player.GetComponent<HealthComponent>() : null;
            if (hero != null && hero.IsAlive && !guards.Contains(hero) && Flat(hero.transform.position, at) <= GameBalance.KingdomGuardRadius) guards.Add(hero);
            return new FarWorld.PlayerTarget { Position = at, Guards = NpcKingdom.PowerOf(guards) };
        }

        private static Vector3? RealHome(WorldId id)
        {
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && !k.IsDefeated && k.StateId == id) return k.Home;
            return null;
        }

        /// <summary>An army of this far kingdom has come where it must be real: by the hero, by the player's home, or at a real kingdom it goes for.</summary>
        private static bool ArmyInSight(KingdomState s, Vector3 home, Vector3 hero)
        {
            foreach (ArmyState a in s.Armies)
            {
                if (AnyPlayerWithin(a.Position, GameBalance.MaterializeRadius)) return true;
                Vector3? whose = a.TargetsPlayer ? BaseOfPlayer(a.TargetPlayer, home) : null;
                if (whose.HasValue && Flat(a.Position, whose.Value) < GameBalance.MaterializeRadius) return true;
                if (a.Returning || a.TargetsPlayer) continue;
                Vector3? real = RealHome(a.TargetKingdomId);
                if (real.HasValue && Flat(a.Position, real.Value) < GameBalance.ArmyMeetsRealRadius) return true;
            }
            return false;
        }

        private static Vector3 HomeOfPlayer() => TownHall.Current != null ? TownHall.Current.transform.position : Vector3.zero;

        private static Vector3 Hero()
        {
            GameObject p = Managers.GameContext.Player;
            return p != null ? p.transform.position : HomeOfPlayer();
        }

        private static float Flat(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return Vector3.Distance(a, b); }

        /// <summary>A player (this one, or anyone in a game with others) is this near.</summary>
        public static bool AnyPlayerWithin(Vector3 at, float radius)
        {
            if (Flat(at, Hero()) < radius) return true;
            if (!Net.NetSession.IsHost) return false;
            bool near = false;
            Net.NetSession.Current.Remote.ForEachHero(h => { if (Flat(h.transform.position, at) < radius) near = true; });
            return near;
        }

        /// <summary>How far the nearest player's hero is.</summary>
        public static float PlayerDistance(Vector3 at)
        {
            float best = Flat(at, Hero());
            if (Net.NetSession.IsHost) Net.NetSession.Current.Remote.ForEachHero(h => best = Mathf.Min(best, Flat(h.transform.position, at)));
            return best;
        }

        /// <summary>Makes real what should be (the nearest to home, those by the hero) and folds the rest into their states.</summary>
        public void Sync()
        {
            if (!Active) return;
            Vector3 home = HomeOfPlayer(), hero = Hero();
            var standing = new List<(float d, KingdomState s, NpcKingdom k)>();
            // A far kingdom an army in sight goes for must be there when it arrives
            var wanted = new HashSet<WorldId>();
            foreach (KingdomState s in far)
                if (!s.Defeated && ArmyInSight(s, home, hero))
                {
                    wanted.Add(s.Id);
                    foreach (ArmyState a in s.Armies) if (!a.Returning && !a.TargetsPlayer) wanted.Add(a.TargetKingdomId);
                }
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && !k.IsDefeated && !k.RaidTargetId.IsNone) wanted.Add(k.RaidTargetId);
            foreach (KingdomState s in far) if (!s.Defeated) standing.Add((Flat(s.Home, home), s, null));
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && !k.IsDefeated) standing.Add((Flat(k.Home, home), null, k));
            standing.Sort((a, b) => a.d.CompareTo(b.d));
            // By the players: the nearest few only, however many stand round them
            var byPlayers = new List<(float d, int i)>(standing.Count);
            for (int i = 0; i < standing.Count; i++) byPlayers.Add((PlayerDistance(standing[i].s != null ? standing[i].s.Home : standing[i].k.Home), i));
            byPlayers.Sort((a, b) => a.d.CompareTo(b.d));
            var playerRank = new int[standing.Count];
            for (int r = 0; r < byPlayers.Count; r++) playerRank[byPlayers[r].i] = r;
            for (int i = 0; i < standing.Count; i++)
            {
                var (_, s, k) = standing[i];
                bool nearHome = i < GameBalance.RealKingdomsNearHome;
                float pd = byPlayers[playerRank[i]].d;
                if (s != null)
                {
                    bool byPlayer = pd < GameBalance.MaterializeRadius && playerRank[i] < GameBalance.RealKingdomsByPlayers;
                    if (nearHome || byPlayer || wanted.Contains(s.Id)) { far.Remove(s); NpcKingdom.FromState(s, gradual: true); }
                }
                else if (!nearHome && !wanted.Contains(k.StateId) && (pd >= GameBalance.DematerializeRadius || playerRank[i] >= GameBalance.RealKingdomsByPlayers + 2) && k.CanFold(home, hero) && !k.UnderRaid())
                {
                    far.Add(k.ToState());
                    k.Dissolve();
                }
            }
        }

        /// <summary>
        /// A far kingdom over these game hours, by the rules a real one lives by: everyone works at home, births up to the
        /// hall's cap, units rise a rank from work and the hall's training, the hall is raised when the room runs out (not a free hero's),
        /// an interregnum runs out into the strongest one's reign.
        /// </summary>
        public static void Advance(KingdomState s, float hours)
        {
            if (s.Defeated || hours <= 0f) return;
            s.Age += hours;
            if (s.Guardian)
            {
                // A player's kingdom kept by a bot: it guards and waits, it does not grow (§14.4); its people work on for their player
                int people = s.Subjects.Count + (s.HasKing ? 1 : 0);
                foreach (ArmyState a in s.Armies) people += a.Units.Count;
                float wood = s.Wood, ore = s.Ore, food = s.Food;
                Net.GuestBot.Work(ref wood, ref ore, ref food, hours, s.Subjects.Count, people);
                s.Wood = wood; s.Ore = ore; s.Food = food;
                return;
            }
            if (!s.HasKing)
            {
                s.Interregnum -= hours * GameBalance.GameHourSeconds;
                if (s.Interregnum <= 0f) Crown(s);
                return;
            }
            if (s.Capital.Ruins == null) s.Capital.Ruins = new List<int>();
            var economy = new KingdomEconomy
            {
                Wood = s.Wood, Ore = s.Ore,
                Food = s.Food >= 0f ? s.Food : GameBalance.FoodStart,
                StarveClock = s.StarveClock,
                HallLevel = s.Hall, BirthCarry = s.Births, Free = s.Empire,
                Ruins = s.Capital.Ruins, RepairClock = s.Capital.RepairClock
            };
            int away = 0;
            foreach (ArmyState a in s.Armies) away += a.Units.Count;
            int born = economy.Tick(hours, s.Empire ? 0 : s.Subjects.Count, s.Subjects.Count + away, out int starved);
            for (int k = 0; k < starved && s.Subjects.Count > 0; k++)
            {
                int victim = 0;
                for (int i = 1; i < s.Subjects.Count; i++)
                    if (s.Subjects[i].Rank < s.Subjects[victim].Rank) victim = i;
                s.Subjects.RemoveAt(victim);
            }
            var rng = new System.Random(s.Name.GetHashCode() ^ Mathf.FloorToInt(s.Age * 7f)); // (the same hour's draws: births, work, training)
            for (int i = 0; i < born; i++) s.Subjects.Add(new UnitState { Rank = (int)UnitRank.Person, Position = Around(s.Home, rng) });
            // Work and training, as a real one's (NpcKingdom.PromoteWorkers): at most one rank per unit per tick
            var chances = new double[(int)UnitRank.General];
            for (int r = 0; r < chances.Length; r++) chances[r] = NpcKingdom.PromotionChance((UnitRank)r, s.Hall, s.Empire, hours);
            foreach (UnitState u in s.Subjects)
                if (u.Rank >= 0 && u.Rank < chances.Length && rng.NextDouble() < chances[u.Rank]) u.Rank++;
            if (!s.Free && (economy.HallLevel == 0 || s.Subjects.Count >= economy.Cap - GameBalance.KingdomHallRoom) && economy.TryUpgrade())
                s.HallHealth = GameBalance.TownHallHealth[economy.HallLevel];
            s.Wood = economy.Wood; s.Ore = economy.Ore; s.Food = economy.Food; s.StarveClock = economy.StarveClock; s.Hall = economy.HallLevel; s.Births = economy.BirthCarry;
            s.Capital.RepairClock = economy.RepairClock;
        }

        /// <summary>The strongest one left reigns (§7.2); nobody left: the kingdom is gone.</summary>
        private static void Crown(KingdomState s)
        {
            if (s.Subjects.Count == 0) { s.Defeated = true; return; }
            UnitState best = s.Subjects[0];
            foreach (UnitState u in s.Subjects) if (u.Rank > best.Rank || (u.Rank == best.Rank && u.BattleXp > best.BattleXp)) best = u;
            s.Subjects.Remove(best);
            s.King = best;
            s.HasKing = true;
            s.Hero.Id = default; // another person
            s.KingClass = Random.Range((int)HeroClass.Tank, (int)HeroClass.Dd + 1);
            s.KingTotalXp = 0;
            s.Interregnum = 0f;
            s.EnsureIds();
            Diplomacy.OnNewRuler(s.Team);
        }
    }
}
