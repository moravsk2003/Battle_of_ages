using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.SaveLoad;
using BattleOfAges.World;

namespace BattleOfAges.AI
{
    /// <summary>
    /// The world out of sight (M6 step 3, docs/GAME_DESIGN.md §6.2): once a game hour kings send raids on the same terms as
    /// real ones (NpcKingdom.Think), armies march at the pace of their slowest, battles are decided by AbstractBattle, a
    /// lost hall ends a kingdom, a dead king starts an interregnum and half the people leave; free heroes walk the world.
    /// Plain data: no object in the scene is touched; an army coming into the player's sight turns real where it is
    /// (KingdomRealm.Sync, NpcKingdom.FromState). Not modelled yet: free bands fighting on the road, heroes' levels and classes.
    /// </summary>
    public static class FarWorld
    {
        /// <summary>The player's settlement as a far king sees it: where, and how strong what guards it is (KingdomEconomy.Power).</summary>
        public struct PlayerTarget
        {
            public Vector3 Position;
            public float Guards;
            /// <summary>Whose: 0 this machine's player (the host's), else a guest's number (GuestRecord.Number).</summary>
            public int Number;
        }

        /// <summary>Where this player's base is now (null: it has none, or has left).</summary>
        private static Vector3? PlayerAt(int number, PlayerTarget? player, IReadOnlyList<PlayerTarget> guests)
        {
            if (number == 0) return player?.Position;
            if (guests != null) foreach (PlayerTarget g in guests) if (g.Number == number) return g.Position;
            return null;
        }

        /// <summary>
        /// One game hour (or several) of this kingdom against the others that are only data. player: the settlement a raid may go
        /// for; realHome: where a kingdom that is real now stands, by its id (an army on its way to one goes on).
        /// </summary>
        public static void Hour(KingdomState s, IReadOnlyList<KingdomState> world, float hours, System.Random rng, Vector3? keepOutOf = null,
                                PlayerTarget? player = null, System.Func<WorldId, Vector3?> realHome = null, IReadOnlyList<PlayerTarget> guests = null)
        {
            if (s.Defeated || hours <= 0f) return;
            for (int i = s.Armies.Count - 1; i >= 0; i--) MoveArmy(s, s.Armies[i], world, hours, rng, player, realHome, guests);
            if (s.Defeated) return;
            if (s.Free) Wander(s, hours, rng, keepOutOf);
            else if (!s.Guardian) ConsiderRaid(s, world, player, guests); // a guest's kingdom kept by a bot only guards
        }

        private static float FirstRaidAt(KingdomState s) => GameBalance.KingdomFirstRaidHours * (1f + Mathf.Repeat(KingdomTown.Seed(s.Name) * 0.618034f, 1f));

        private static float FlatDistance(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return Vector3.Distance(a, b); }

        // ------------------------------------------------------------------ strength

        private static int Gear(KingdomState s, UnitRank rank)
        {
            if (s.Empire) return rank == UnitRank.General ? GameBalance.EmpireHeroGear : rank == UnitRank.Person ? GameBalance.EmpirePersonGear : GameBalance.EmpireSoldierGear;
            return Mathf.Max(1, s.Hall - 1);
        }

        private static List<UnitGroup> Groups(KingdomState s, List<UnitState> units, bool hero)
        {
            var counts = new int[GameBalance.RankHealth.Length];
            foreach (UnitState u in units) counts[Mathf.Clamp(u.Rank, 0, counts.Length - 1)]++;
            var groups = new List<UnitGroup>();
            for (int r = 0; r < counts.Length; r++)
            {
                if (counts[r] == 0) continue;
                // Every third warrior a kingdom makes is an archer (NpcKingdom.AddSubject); the Empire's are all swords
                int archers = r == (int)UnitRank.Warrior && !s.Empire && GameBalance.KingdomArcherEvery > 0 ? counts[r] / GameBalance.KingdomArcherEvery : 0;
                if (counts[r] - archers > 0) groups.Add(new UnitGroup((UnitRank)r, Gear(s, (UnitRank)r), counts[r] - archers));
                if (archers > 0) groups.Add(new UnitGroup((UnitRank)r, Gear(s, (UnitRank)r), archers, 1f, archers: true));
            }
            if (hero) groups.Add(UnitGroup.Hero((UnitRank)Mathf.Clamp(s.King.Rank, 0, counts.Length - 1), Gear(s, (UnitRank)s.King.Rank), (HeroClass)s.KingClass));
            return groups;
        }

        /// <summary>
        /// Discrete heterogeneous Lanchester power: 0.5 * (H_tot * D_tot + sum(H_i * D_i)), zero list/array allocations,
        /// synced with NpcKingdom.PowerOf including the king's level/skills from KingTotalXp.
        /// </summary>
        public static float Power(KingdomState s, List<UnitState> units, bool hero)
        {
            int c0 = 0, c1 = 0, c2 = 0, c3 = 0, c4 = 0;
            for (int i = 0; i < units.Count; i++)
            {
                int r = units[i].Rank;
                if (r <= 0) c0++;
                else if (r == 1) c1++;
                else if (r == 2) c2++;
                else if (r == 3) c3++;
                else c4++;
            }
            float health = 0f, dps = 0f, selfPower = 0f;
            void Add(UnitRank rank, int count, bool archers = false)
            {
                if (count <= 0) return;
                UnitStats.Of(new UnitGroup(rank, Gear(s, rank), count, 1f, archers)).EvaluateForPower(HeroClass.None, 1f, out float ehp, out float edps);
                health += ehp * count;
                dps += edps * count;
                selfPower += ehp * edps * count;
            }
            Add(UnitRank.Person, c0);
            if (c1 > 0)
            {
                int archers = !s.Empire && GameBalance.KingdomArcherEvery > 0 ? c1 / GameBalance.KingdomArcherEvery : 0;
                Add(UnitRank.Warrior, c1 - archers, false);
                Add(UnitRank.Warrior, archers, true);
            }
            Add(UnitRank.Knight, c2);
            Add(UnitRank.Captain, c3);
            Add(UnitRank.General, c4);
            if (hero)
            {
                UnitRank kr = (UnitRank)Mathf.Clamp(s.King.Rank, 0, GameBalance.RankHealth.Length - 1);
                HeroClass cls = (HeroClass)s.KingClass;
                int level = UnitStats.HeroLevelFromXp(s.KingTotalXp);
                UnitStats.Of(UnitGroup.Hero(kr, Gear(s, kr), cls)).EvaluateForPower(cls, 1f, level, out float ehp, out float edps);
                health += ehp;
                dps += edps;
                selfPower += ehp * edps;
            }
            return 0.5f * (KingdomEconomy.Power(health, dps) + selfPower);
        }

        private static float DpsOf(KingdomState s, List<UnitState> units, bool hero)
        {
            float dps = 0f;
            foreach (UnitGroup g in Groups(s, units, hero)) dps += UnitStats.Of(g).Dps * g.Count;
            return dps;
        }

        private static bool Attacked(KingdomState s, IReadOnlyList<KingdomState> world)
        {
            foreach (KingdomState k in world)
            {
                if (k == s || k.Defeated) continue;
                foreach (ArmyState a in k.Armies) if (!a.Returning && a.TargetKingdomId == s.Id) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ raids

        /// <summary>The terms of NpcKingdom.Think: not before its first hour, one at a time, after the cooldown, not with an enemy on its way; at the nearest it is strong enough for.</summary>
        public static bool ConsiderRaid(KingdomState s, IReadOnlyList<KingdomState> world, PlayerTarget? player = null, IReadOnlyList<PlayerTarget> guests = null)
        {
            if (s.Free || !s.HasKing || s.Armies.Count > 0 || s.Age < FirstRaidAt(s)) return false;
            if (s.Age < s.LastRaidEnd + GameBalance.KingdomRaidCooldownHours || Attacked(s, world)) return false;

            int stay = Mathf.RoundToInt(s.Subjects.Count * GameBalance.KingdomGarrisonShare);
            var everyone = new List<UnitState>(s.Subjects);
            everyone.Sort((a, b) => b.Rank.CompareTo(a.Rank)); // the weakest stay
            List<UnitState> party = everyone.GetRange(0, everyone.Count - stay);
            float ours = Power(s, party, true);
            // A weakening's party (§22.12): the strongest share of the army, without the king
            int few = Mathf.Max(GameBalance.DiploWeakeningMinParty, Mathf.RoundToInt(s.Subjects.Count * GameBalance.DiploWeakeningShare));
            List<UnitState> harriers = party.GetRange(0, Mathf.Min(few, party.Count));
            float oursFew = Power(s, harriers, false);
            float whole = Diplomacy.Active ? Power(s, s.Subjects, s.HasKing) : 0f;

            KingdomState target = null;
            Stance targetStance = Stance.War;
            float nearest = float.MaxValue;
            foreach (KingdomState t in world)
            {
                if (t == s || t.Defeated || TakenByAnother(t, s, world)) continue;
                float d = FlatDistance(t.Home, s.Home);
                if (d >= nearest) continue;
                // What it goes at them with: the war or weakening they are in, or what it would declare (none: it leaves them be)
                Stance? stance = Diplomacy.AiStance(s.Team, t.Team, whole, Diplomacy.Active ? Power(t, t.Subjects, t.HasKing) : 0f, s.Empire);
                if (stance == null) continue;
                bool weakening = stance == Stance.Weakening;
                if (weakening ? oursFew < GameBalance.KingdomRaidPowerRatio * Power(t, AtWork(t), false)
                              : ours < GameBalance.KingdomRaidPowerRatio * Power(t, t.Subjects, t.HasKing)) continue;
                nearest = d;
                target = t;
                targetStance = stance.Value;
            }
            // The player as if nearer, as a real king weighs it (GameBalance.KingdomPlayerTargetFactor)
            // (and every guest in a game with others: the nearest one it can beat, by the same measure)
            PlayerTarget? chosen = null;
            Stance chosenStance = Stance.War;
            void Weigh(PlayerTarget p)
            {
                float d = FlatDistance(p.Position, s.Home) * GameBalance.KingdomPlayerTargetFactor;
                if (d >= nearest || TakenByAnother(p.Number, s, world)) return;
                int side = p.Number == 0 ? RTS.UnitSpatialGrid.TeamPlayer : Net.RemoteUnits.RemotePlayerTeam + p.Number;
                Stance? stance = Diplomacy.AiStance(s.Team, side, whole, p.Guards, s.Empire);
                if (stance == null) return;
                bool weakening = stance == Stance.Weakening;
                if ((weakening ? oursFew : ours) < GameBalance.KingdomRaidPowerRatio * p.Guards * (weakening ? GameBalance.DiploWeakeningGuardShare : 1f)) return;
                nearest = d;
                chosen = p;
                chosenStance = stance.Value;
            }
            if (player.HasValue) Weigh(player.Value);
            if (guests != null) foreach (PlayerTarget g in guests) Weigh(g);
            if (chosen.HasValue)
            {
                bool weakening = chosenStance == Stance.Weakening;
                if (chosen.Value.Number == 0) Diplomacy.AiGoFor(s.Team, RTS.UnitSpatialGrid.TeamPlayer, chosenStance, PlayerWorkers());
                ArmyState raid = StartRaid(s, weakening ? harriers : party, null, weakening);
                raid.TargetsPlayer = true;
                raid.TargetPlayer = chosen.Value.Number;
                return true;
            }
            if (target == null) return false;
            bool weak = targetStance == Stance.Weakening;
            Diplomacy.AiGoFor(s.Team, target.Team, targetStance, Mathf.Max(1, target.Subjects.Count));
            StartRaid(s, weak ? harriers : party, target, weak);
            return true;
        }

        /// <summary>
        /// Who a weakening meets far away (§22.12): those at work - its people (rank Person), up to DiploWeakeningGuardShare of
        /// everyone; a kingdom of soldiers only meets that share of its weakest.
        /// </summary>
        private static List<UnitState> AtWork(KingdomState t)
        {
            int n = Mathf.Clamp(Mathf.RoundToInt(t.Subjects.Count * GameBalance.DiploWeakeningGuardShare), 0, t.Subjects.Count);
            var work = t.Subjects.FindAll(u => u.Rank == (int)UnitRank.Person);
            if (work.Count >= n) return work.GetRange(0, n);
            var rest = t.Subjects.FindAll(u => u.Rank != (int)UnitRank.Person);
            rest.Sort((x, y) => x.Rank.CompareTo(y.Rank));
            work.AddRange(rest.GetRange(0, Mathf.Min(rest.Count, n - work.Count)));
            return work;
        }

        /// <summary>The player's workers (a weakening's tally against the player).</summary>
        private static int PlayerWorkers() => Mathf.Max(1, RTS.WorkerRegistry.ActiveWorkers.Count);

        /// <summary>A guest someone else is already marching on (the host keeps its own rule: as before, kings may all come for it).</summary>
        private static bool TakenByAnother(int playerNumber, KingdomState self, IReadOnlyList<KingdomState> world)
        {
            if (playerNumber == 0) return false;
            foreach (KingdomState k in world)
            {
                if (k == self || k.Defeated) continue;
                foreach (ArmyState a in k.Armies) if (!a.Returning && a.TargetsPlayer && a.TargetPlayer == playerNumber) return true;
            }
            return false;
        }

        private static bool TakenByAnother(KingdomState target, KingdomState self, IReadOnlyList<KingdomState> world)
        {
            foreach (KingdomState k in world)
            {
                if (k == self || k.Defeated) continue;
                foreach (ArmyState a in k.Armies) if (!a.Returning && a.TargetKingdomId == target.Id) return true;
            }
            return false;
        }

        public static ArmyState StartRaid(KingdomState s, List<UnitState> party, KingdomState target, bool weakening = false)
        {
            var army = new ArmyState { Position = s.Home, TargetKingdomId = target != null ? target.Id : default, WithHero = s.HasKing && !weakening, StartCount = party.Count, Weakening = weakening };
            if (weakening && target != null) Diplomacy.CountRaid(s.Team, target.Team);
            foreach (UnitState u in party) s.Subjects.Remove(u);
            army.Units.AddRange(party);
            s.Armies.Add(army);
            s.EnsureIds();
            return army;
        }

        /// <summary>The pace of its slowest (metres in an hour of the game).</summary>
        private static float MetresPerHour(KingdomState s, ArmyState army)
        {
            float slowest = float.MaxValue;
            foreach (UnitState u in army.Units) slowest = Mathf.Min(slowest, Speed(u.Rank));
            if (army.WithHero) slowest = Mathf.Min(slowest, CharacterSpeed.Of(GameBalance.SpeedModifierHero, GameBalance.RankStrength[(int)UnitRank.General]));
            return (slowest == float.MaxValue ? Speed((int)UnitRank.Person) : slowest) * GameBalance.GameHourSeconds;
        }

        private static float Speed(int rank)
        {
            int r = Mathf.Clamp(rank, 0, GameBalance.RankStrength.Length - 1);
            return CharacterSpeed.Of(r == (int)UnitRank.Person ? GameBalance.SpeedModifierPerson : GameBalance.SpeedModifierSoldier, GameBalance.RankStrength[r]);
        }

        private static KingdomState Find(IReadOnlyList<KingdomState> world, WorldId id)
        {
            foreach (KingdomState k in world) if (k.Id == id) return k;
            return null;
        }

        private static void MoveArmy(KingdomState s, ArmyState army, IReadOnlyList<KingdomState> world, float hours, System.Random rng, PlayerTarget? player,
                                     System.Func<WorldId, Vector3?> realHome, IReadOnlyList<PlayerTarget> guests)
        {
            KingdomState target = army.Returning || army.TargetsPlayer ? null : Find(world, army.TargetKingdomId);
            // Its target real now, or a player's: it marches on, and turns real itself on coming near (KingdomRealm.Sync)
            Vector3? beyond = army.Returning ? null : army.TargetsPlayer ? PlayerAt(army.TargetPlayer, player, guests) : target == null ? realHome?.Invoke(army.TargetKingdomId) : null;
            if (!army.Returning && !beyond.HasValue && (target == null || target.Defeated)) army.Returning = true;
            // Still on the way and someone is coming for the home: back to defend it (as NpcKingdom.LeadRaid)
            if (!army.Returning && !army.AtTarget && Attacked(s, world)) army.Returning = true;

            Vector3 to = army.Returning ? s.Home : beyond ?? target.Home;
            float left = FlatDistance(army.Position, to), step = MetresPerHour(s, army) * hours;
            if (left > step + GameBalance.KingdomGuardRadius)
            {
                Vector3 way = to - army.Position;
                way.y = 0f;
                army.Position += way.normalized * step;
                return;
            }
            if (!army.Returning && beyond.HasValue) return; // at the door: only real units fight there
            army.Position = to;
            if (army.Returning) ComeHome(s, army, rng);
            else
            {
                army.AtTarget = true;
                Battle(s, army, target, hours, rng);
            }
        }

        private static void ComeHome(KingdomState s, ArmyState army, System.Random rng)
        {
            foreach (UnitState u in army.Units)
            {
                u.Position = Around(s.Home, rng);
                s.Subjects.Add(u);
            }
            s.Armies.Remove(army);
            s.LastRaidEnd = s.Age;
        }

        private static Vector3 Around(Vector3 home, System.Random rng)
        {
            float a = (float)rng.NextDouble() * Mathf.PI * 2f, r = 5f + (float)rng.NextDouble() * 5f;
            Vector3 p = home + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            p.y = InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z);
            return p;
        }

        // ------------------------------------------------------------------ battle

        private static void Battle(KingdomState s, ArmyState army, KingdomState target, float hours, System.Random rng)
        {
            if (army.Weakening) { Harry(s, army, target, rng); return; }
            bool attackerHero = army.WithHero && s.HasKing, defenderHero = target.HasKing;
            List<UnitGroup> a = Groups(s, army.Units, attackerHero), b = Groups(target, target.Subjects, defenderHero);
            bool defended = b.Count > 0;
            if (defended && a.Count > 0)
            {
                // Its town's wall, if it stands (no more than a quarter of it in ruins), keeps the swords to the ways; a raid gives
                // up at the losses a real one does (NpcKingdom's raid, KingdomRaidRetreatLosses)
                var terms = new AbstractBattle.Terms { BWalled = Walled(target), RetreatA = GameBalance.KingdomRaidRetreatLosses, RetreatB = 1f };
                AbstractBattle.Outcome o = AbstractBattle.Resolve(a, b, terms);
                Kill(army.Units, o.LossA, rng);
                Kill(target.Subjects, o.LossB, rng);
                if (attackerHero && HeroFalls(o.LossA, rng)) { army.WithHero = false; KingDied(s, rng); }
                if (defenderHero && HeroFalls(o.LossB, rng)) KingDied(target, rng);
                if (o.Winner == 1 || s.Defeated || target.Defeated) army.Returning = true;
            }
            if (s.Defeated) return;

            // Nobody left to stop them: they break the hall, a hall lost ends the kingdom (NpcKingdom.OnHallDestroyed)
            bool clear = target.Subjects.Count == 0 && !target.HasKing;
            if (target.Guardian) { if (clear) army.Returning = true; } // an absent player's buildings stand till it is back (§14.4)
            else if (!army.Returning && clear && target.Hall > 0)
            {
                float damage = DpsOf(s, army.Units, army.WithHero && s.HasKing) * hours * GameBalance.GameHourSeconds;
                target.HallHealth = Mathf.Max(0, target.HallHealth - Mathf.RoundToInt(damage));
                Burn(target, damage);
                if (target.HallHealth <= 0) Fall(target, s);
            }
            else if (clear && target.Hall <= 0 && !target.Defeated) Fall(target, s); // a camp with no one in it

            if (target.Defeated || (army.StartCount > 0 && army.Units.Count <= army.StartCount * (1f - GameBalance.KingdomRaidRetreatLosses))) army.Returning = true;
            if (army.Units.Count == 0 && !army.WithHero) { s.Armies.Remove(army); s.LastRaidEnd = s.Age; }
        }

        /// <summary>
        /// A weakening's raid far away (§22.12): it meets only those at work, kills what it can of them, never touches the hall
        /// or the king, and goes home after the one fight. Peace made meanwhile: it just turns back.
        /// </summary>
        private static void Harry(KingdomState s, ArmyState army, KingdomState target, System.Random rng)
        {
            army.Returning = true;
            if (!RTS.UnitSpatialGrid.Hostile(s.Team, target.Team)) return;
            List<UnitState> atWork = AtWork(target);
            List<UnitGroup> a = Groups(s, army.Units, false), b = Groups(target, atWork, false);
            if (a.Count == 0) return;
            if (b.Count == 0) return;
            var terms = new AbstractBattle.Terms { RetreatA = GameBalance.DiploWeakeningRetreatLosses, RetreatB = 1f };
            AbstractBattle.Outcome o = AbstractBattle.Resolve(a, b, terms);
            Kill(army.Units, o.LossA, rng);
            var dead = new List<UnitState>(atWork);
            Kill(atWork, o.LossB, rng);
            foreach (UnitState u in atWork) dead.Remove(u);
            int persons = 0;
            foreach (UnitState u in dead) { target.Subjects.Remove(u); if (u.Rank == (int)UnitRank.Person) persons++; }
            Diplomacy.CountKills(s.Team, target.Team, persons);
            if (army.Units.Count == 0) { s.Armies.Remove(army); s.LastRaidEnd = s.Age; }
        }

        /// <summary>
        /// Raiders nobody stops burn the town as well as the hall (KingdomTown): with as much again as the hall took, houses
        /// first, then the sawmills and the mines, each for the health of the player's like building. The ruins hold the
        /// kingdom's work up and rise again in turn (KingdomEconomy), as a real town's broken buildings do.
        /// </summary>
        public static void Burn(KingdomState target, float damage)
        {
            if (target.Capital.Ruins == null) target.Capital.Ruins = new List<int>();
            int people = Mathf.Max(target.Subjects.Count, TownHall.CapForLevel(target.Hall)); // (the town stands for the people it had room for)
            foreach (KingdomTown.Kind kind in new[] { KingdomTown.Kind.House, KingdomTown.Kind.Sawmill, KingdomTown.Kind.Mine })
            {
                int health = Building.BuildingData.GetDefinition(kind == KingdomTown.Kind.House ? Building.BuildingType.WorkerHouse
                                                                 : kind == KingdomTown.Kind.Sawmill ? Building.BuildingType.Sawmill : Building.BuildingType.Mine).MaxHealth;
                int wanted = KingdomTown.Wanted(kind, target.Hall, people);
                for (int i = 0; i < wanted && damage >= health; i++)
                {
                    int code = KingdomTown.RuinCode(kind, i);
                    if (target.Capital.Ruins.Contains(code)) continue;
                    target.Capital.Ruins.Add(code);
                    damage -= health;
                }
            }
        }

        /// <summary>A kingdom whose town has its ring of walls up (hall III on, most of the ring standing).</summary>
        public static bool Walled(KingdomState s)
        {
            if (s.Hall < GameBalance.TownWallHall || s.Free || s.Guardian) return false;
            int down = 0;
            if (s.Capital.Ruins != null) foreach (int code in s.Capital.Ruins) if (KingdomTown.KindOf(code) == KingdomTown.Kind.Wall) down++;
            return down * 4 < KingdomTown.RingSegments;
        }

        /// <summary>The side's lost share of its health, in dead: with the group's health spread evenly the same share of people fall.</summary>
        private static void Kill(List<UnitState> units, float share, System.Random rng)
        {
            int dead = Mathf.Clamp(Mathf.RoundToInt(units.Count * share), 0, units.Count);
            for (int i = 0; i < dead; i++) units.RemoveAt(rng.Next(units.Count));
        }

        /// <summary>A hero stands in the front line, but not alone: the more of its side fell, the likelier it is among them; a side wiped out loses it for sure.</summary>
        private static bool HeroFalls(float loss, System.Random rng) => loss >= 0.999f || rng.NextDouble() < loss * loss;

        private static void KingDied(KingdomState s, System.Random rng)
        {
            s.HasKing = false;
            if (s.Guardian) return; // its player's hero: no heir, nobody leaves (it comes back with its player)
            if (s.Empire || s.Demon) { Fall(s); return; }
            s.Interregnum = GameBalance.InterregnumSeconds;
            // About half the people leave (NpcKingdom.Desert)
            int leave = Mathf.FloorToInt(s.Subjects.Count * GameBalance.DesertionShare);
            for (int i = 0; i < leave && s.Subjects.Count > 0; i++) s.Subjects.RemoveAt(rng.Next(s.Subjects.Count));
        }

        /// <summary>The kingdom falls; by: who broke it (the empire's conquests open an epoch at 20%, §9.1.1).</summary>
        private static void Fall(KingdomState s, KingdomState by = null)
        {
            s.Defeated = true;
            s.Subjects.Clear();
            s.Armies.Clear();
            if (s.Demon) Diplomacy.SetWorldEnemy(s.Team, false);
            if (!Application.isPlaying) return;
            if (s.Empire) CentralEmpire.NpcEmpireFell();
            else if (by != null && by.Empire && !s.Free && !s.Guardian) CentralEmpire.EmpireConquered(KingdomRealm.WorldKingdomCount());
            UI.StrategyHud.Notify($"{s.Name} впало далеко звідси");
        }

        // ------------------------------------------------------------------ free heroes

        /// <summary>A free hero's band walks the world (§7.4): a while at a camp, then on to another, clear of lakes, the world's edge and the player's base.</summary>
        private static void Wander(KingdomState s, float hours, System.Random rng, Vector3? keepOutOf)
        {
            if (!s.HasKing) return;
            if (!s.Walking)
            {
                s.WaitHours -= hours;
                if (s.WaitHours > 0f) return;
                float a = (float)rng.NextDouble() * Mathf.PI * 2f, r = GameBalance.FreeHeroWalkMin + (float)rng.NextDouble() * (GameBalance.FreeHeroWalkMax - GameBalance.FreeHeroWalkMin);
                Vector3 to = s.Home + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                if (Lakes.InWater(to.x, to.z, 30f) || (WorldSettings.Bounded && !WorldSettings.Inside(to, 200f))) return; // another try next hour
                if (keepOutOf.HasValue && FlatDistance(to, keepOutOf.Value) < GameBalance.FreeHeroKeepOut) return;
                s.WalkingTo = to;
                s.Walking = true;
            }
            Vector3 way = s.WalkingTo - s.Home;
            way.y = 0f;
            float step = Speed((int)UnitRank.Person) * GameBalance.GameHourSeconds * hours;
            bool there = way.magnitude <= step;
            Vector3 next = there ? s.WalkingTo : s.Home + way.normalized * step;
            next.y = InfiniteWorldManager.GetSampledTerrainHeight(next.x, next.z);
            Vector3 moved = next - s.Home;
            s.Home = next;
            s.King.Position += moved;
            foreach (UnitState u in s.Subjects) u.Position += moved;
            if (!there) return;
            s.Walking = false;
            s.WaitHours = GameBalance.FreeHeroCampHoursMin + (float)rng.NextDouble() * (GameBalance.FreeHeroCampHoursMax - GameBalance.FreeHeroCampHoursMin);
        }
    }
}
