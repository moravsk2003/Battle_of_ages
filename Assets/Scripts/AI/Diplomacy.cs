using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.RTS;
using BattleOfAges.SaveLoad;
using BattleOfAges.UI;

namespace BattleOfAges.AI
{
    /// <summary>Where two sides stand (docs/GAME_DESIGN.md §22.12): peace, weakening (raids at the economy) or war.</summary>
    public enum Stance { Peace = 0, Weakening = 1, War = 2 }

    /// <summary>Why a side may go to war without the debuff (§22.12), each for a while.</summary>
    public enum GroundKind { Attacked = 0, Unprovoked = 1, BrokenTreaty = 2, AllyAttacked = 3, Weakened = 4 }

    /// <summary>What an opinion is about (the breakdown's words: Diplomacy.ReasonName).</summary>
    public enum OpinionReason { WarWithoutGround = 0, WeakeningWithoutGround = 1, Raided = 2, BrokenTreaty = 3, Peace = 4, EnvoyKilled = 5, TreatyEnded = 6, EnvoySnubbed = 7, RulerSympathy = 8, RulerAntipathy = 9, BorderTrade = 10, BorderFriction = 11 }

    /// <summary>What an envoy carries (§22.12, 0.4.0): peace (plain or with a payment in resources), a pact, embassies, an alliance.</summary>
    public enum OfferKind { Peace = 0, PeaceWithPayment = 1, Pact = 2, Embassies = 3, Alliance = 4 }

    /// <summary>Two sides' standing; A &lt; B. By: who declared the war or the weakening.</summary>
    [Serializable]
    public class DiplomacyRelation
    {
        public int A, B;
        public int Stance;
        public int By = -1;
        public double Since;
        /// <summary>Game hours until which a war breaks the truce of the last peace / a pact (§22.12).</summary>
        public double TruceUntil, PactUntil;
        public bool Alliance, Embassies;
        /// <summary>When the embassies were exchanged (their slow good grows from it).</summary>
        public double EmbassiesSince;
        /// <summary>The weakening's tally: the victim's workers when it began, how many it lost, the raids sent; whether it gave the victim its ground.</summary>
        public int VictimWorkers, VictimLost, Raids;
        public bool WeakenedGround;
        /// <summary>Cooldown after finishing or calling off a weakening: until WeakeningUntil, WeakenedBy cannot re-declare without a ground.</summary>
        public double WeakeningUntil;
        public int WeakenedBy = -1;
        public bool RulersMet;
    }

    [Serializable]
    public class DiplomacyGround
    {
        public int Holder, Against, Kind;
        public double Until;
    }

    /// <summary>An opinion From of To (From -1: everyone's, the reputation), fading to nothing over FadeHours.</summary>
    [Serializable]
    public class DiplomacyOpinion
    {
        public int From = -1, To, Reason;
        public float Value;
        public double Since;
        public float FadeHours;
    }

    /// <summary>
    /// An envoy (§22.12): on the road (the abstract layer: hours by the distance) with an offer; one coming to the player
    /// waits in the reception hall (Waiting, as a unit: EnvoyUnit) until the hero speaks to it or WaitUntil passes.
    /// </summary>
    [Serializable]
    public class DiplomacyEnvoy
    {
        public int Id;
        public int From, To;
        public int Kind;
        /// <summary>A peace's payment, from the sender to the receiver (taken from the sender when it set off).</summary>
        public int Wood, Ore;
        public double ArriveAt;
        public bool Waiting;
        public double WaitUntil;
        public OfferKind Offer => (OfferKind)Kind;
    }

    /// <summary>
    /// An embassy (§22.12): Owner's building in Host's land, by the treaty "exchange of embassies". It stands from ReadyAt; its
    /// place by the host's hall is the host's to give (chosen once: Spot).
    /// </summary>
    [Serializable]
    public class DiplomacyEmbassy
    {
        public int Owner, Host;
        public double ReadyAt;
        public bool HasSpot;
        public Vector3 Spot;
        public float Yaw;
    }

    [Serializable]
    public class DiplomacyState
    {
        /// <summary>False in saves from before diplomacy: everyone at war with everyone, as it was.</summary>
        public bool Neutral;
        public List<DiplomacyRelation> Relations = new List<DiplomacyRelation>();
        public List<DiplomacyGround> Grounds = new List<DiplomacyGround>();
        public List<DiplomacyOpinion> Opinions = new List<DiplomacyOpinion>();
        public List<DiplomacyEnvoy> Envoys = new List<DiplomacyEnvoy>();
        public int NextEnvoyId = 1;
        public List<DiplomacyEmbassy> EmbassyBuildings = new List<DiplomacyEmbassy>();
    }

    /// <summary>One line of an attitude's breakdown: "+15 боїться вас".</summary>
    public struct AttitudePart
    {
        public int Value;
        public string Reason;
        public override string ToString() => (Value > 0 ? "+" : "") + Value + " " + Reason;
    }

    /// <summary>
    /// Who is at war with whom (docs/GAME_DESIGN.md §22.12), between the player's side (UnitSpatialGrid.TeamPlayer) and the
    /// NPC kingdoms (their teams). Camps, wildlife and other players' sides keep their old rules (UnitSpatialGrid.Hostile).
    /// A new game starts neutral: everyone at peace with no treaties, and kings declare war or a weakening themselves before
    /// a raid; a save from before keeps everyone at war. War and weakening are declared one-sidedly; without a ground the
    /// declarer's reputation falls with everyone. Peace and treaties come from the reception hall (later in 0.4.0).
    /// </summary>
    public static class Diplomacy
    {
        private static DiplomacyState state = new DiplomacyState();
        private static readonly Dictionary<long, DiplomacyRelation> byPair = new Dictionary<long, DiplomacyRelation>();
        private static byte[] fight = new byte[0];
        private static int dim;
        private static bool dirty = true;
        private static double lastHour = -1;

        /// <summary>A stance changed: (declarer or the first side, the other side, the new stance).</summary>
        public static event Action<int, int, Stance> Changed;

        /// <summary>A new game's rules: no record, no war. False: everyone at war (an old save, tests' scenes).</summary>
        public static bool Active => state.Neutral;
        public static DiplomacyState State => state;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Reset(false); Changed = null; }

        private static readonly HashSet<int> worldEnemies = new HashSet<int>();

        /// <summary>Marks a side (e.g. a Demon bearer) as permanently at war with every other side (§9.2).</summary>
        public static void SetWorldEnemy(int team, bool on)
        {
            int p = P(team);
            if (on) worldEnemies.Add(p);
            else worldEnemies.Remove(p);
            dirty = true;
        }

        public static bool IsWorldEnemy(int team) => worldEnemies.Count > 0 && worldEnemies.Contains(P(team));

        /// <summary>A clean slate: neutral (a new game) or everyone at war (as before diplomacy).</summary>
        public static void Reset(bool neutral)
        {
            state = new DiplomacyState { Neutral = neutral };
            worldEnemies.Clear();
            told = null;
            lastHour = -1;
            Reindex();
        }

        public static string SaveJson() => JsonUtility.ToJson(state);

        /// <summary>Back from a save (empty: a save from before diplomacy, everyone at war).</summary>
        public static void LoadJson(string json)
        {
            DiplomacyState s = null;
            if (!string.IsNullOrEmpty(json))
            {
                try { s = JsonUtility.FromJson<DiplomacyState>(json); }
                catch (ArgumentException) { s = null; }
            }
            state = s ?? new DiplomacyState { Neutral = false };
            if (state.Relations == null) state.Relations = new List<DiplomacyRelation>();
            if (state.Grounds == null) state.Grounds = new List<DiplomacyGround>();
            if (state.Opinions == null) state.Opinions = new List<DiplomacyOpinion>();
            if (state.Envoys == null) state.Envoys = new List<DiplomacyEnvoy>();
            if (state.EmbassyBuildings == null) state.EmbassyBuildings = new List<DiplomacyEmbassy>();
            lastHour = -1;
            Reindex();
        }

        private static void Reindex()
        {
            byPair.Clear();
            foreach (DiplomacyRelation r in state.Relations) byPair[Key(r.A, r.B)] = r;
            dirty = true;
        }

        private static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        /// <summary>The sides diplomacy speaks for: the players' and the NPC kingdoms' (not camps, wildlife).</summary>
        public static bool Governs(int team) => team == UnitSpatialGrid.TeamPlayer || team >= UnitSpatialGrid.TeamKingdomFirst;

        /// <summary>
        /// The players are one side to the kings in 0.4.0 (a game with others): another player's side (Net.RemoteUnits, its bot's,
        /// Net.GuestBot) is the player's here - one war, one peace, one set of treaties for all of them. Between themselves the
        /// players fight as before. A diplomacy of each player's own comes later (§14.1).
        /// </summary>
        public static int PlayersAsOne(int team) => team >= Net.RemoteUnits.RemotePlayerTeam ? UnitSpatialGrid.TeamPlayer : team;
        private static int P(int team) => PlayersAsOne(team);

        private static double Now => WorldClock.GameHours;

        // ------------------------------------------------------------------ stances

        /// <summary>Do these two sides fight (war or weakening)? Called per unit pair by the grid: a table lookup.</summary>
        public static bool Fighting(int a, int b)
        {
            if (!state.Neutral || !Governs(a) || !Governs(b)) return true;
            a = P(a); b = P(b);
            if (a == b) return true; // two players: they fight each other as before
            if (worldEnemies.Count > 0 && (worldEnemies.Contains(a) || worldEnemies.Contains(b))) return true;
            if (dirty) Rebuild();
            return a < dim && b < dim && fight[a * dim + b] != 0;
        }

        private static void Rebuild()
        {
            int max = UnitSpatialGrid.TeamKingdomFirst + 64;
            foreach (DiplomacyRelation r in state.Relations) max = Mathf.Max(max, r.B + 1);
            dim = max;
            if (fight.Length < dim * dim) fight = new byte[dim * dim];
            else Array.Clear(fight, 0, fight.Length);
            foreach (DiplomacyRelation r in state.Relations)
            {
                if (r.Stance == (int)Stance.Peace || r.A >= dim || r.B >= dim) continue;
                fight[r.A * dim + r.B] = 1;
                fight[r.B * dim + r.A] = 1;
            }
            dirty = false;
        }

        /// <summary>The record of these two (null: none yet; makeIt: a new one at peace).</summary>
        public static DiplomacyRelation Relation(int a, int b, bool makeIt = false)
        {
            a = P(a); b = P(b); // (the players as one side)
            if (a == b) return null;
            if (byPair.TryGetValue(Key(a, b), out DiplomacyRelation r)) return r;
            if (!makeIt) return null;
            r = new DiplomacyRelation { A = Mathf.Min(a, b), B = Mathf.Max(a, b), Since = Now };
            state.Relations.Add(r);
            byPair[Key(a, b)] = r;
            return r;
        }

        public static Stance StanceOf(int a, int b)
        {
            a = P(a); b = P(b); // (the players as one side)
            if (a == b) return Stance.Peace;
            if (worldEnemies.Count > 0 && (worldEnemies.Contains(a) || worldEnemies.Contains(b))) return Stance.War;
            if (!state.Neutral) return Stance.War;
            DiplomacyRelation r = Relation(a, b);
            return r != null ? (Stance)r.Stance : Stance.Peace;
        }

        /// <summary>Who declared the stance these two are in (-1: none, or peace).</summary>
        public static int Declarer(int a, int b) { DiplomacyRelation r = Relation(a, b); return r != null && r.Stance != 0 ? r.By : -1; }

        public static bool InTruce(int a, int b) { DiplomacyRelation r = Relation(a, b); return r != null && r.TruceUntil > Now; }
        public static bool InPact(int a, int b) { DiplomacyRelation r = Relation(a, b); return r != null && r.PactUntil > Now; }
        public static bool Allied(int a, int b) { DiplomacyRelation r = Relation(a, b); return r != null && r.Alliance; }

        /// <summary>
        /// One side's declaration of war or a weakening on another (§22.12): without a ground everyone thinks less of it (war
        /// −20, weakening −10, doubled in a truce or a pact, which it breaks); the victim of a war gets a ground against it;
        /// its allies get theirs. Returns whether anything changed.
        /// </summary>
        public static bool Declare(int by, int against, Stance stance, int victimWorkers = 0)
        {
            by = P(by); against = P(against); // (the players as one side)
            if (stance == Stance.Peace || by == against || !Governs(by) || !Governs(against)) return false;
            if (!state.Neutral) return false; // (everyone is at war already)
            DiplomacyRelation r = Relation(by, against, true);
            if (r.Stance >= (int)stance) return false;
            bool ground = HasGround(by, against);
            bool breaking = r.TruceUntil > Now || r.PactUntil > Now || r.Alliance;
            if (!ground)
            {
                float hit = stance == Stance.War ? GameBalance.DiploWarWithoutGround : GameBalance.DiploWeakeningWithoutGround;
                if (breaking) hit *= 2f;
                AddOpinion(-1, by, stance == Stance.War ? OpinionReason.WarWithoutGround : OpinionReason.WeakeningWithoutGround, -hit, GameBalance.DiploDebuffHours);
            }
            if (breaking)
            {
                AddGround(against, by, GroundKind.BrokenTreaty, GameBalance.DiploBrokenTreatyHours);
                AddOpinion(against, by, OpinionReason.BrokenTreaty, -GameBalance.DiploBrokenTreatyOpinion, GameBalance.DiploDebuffHours * 2f);
            }
            r.Stance = (int)stance;
            r.By = by;
            r.Since = Now;
            r.TruceUntil = 0;
            r.PactUntil = 0;
            r.Alliance = false;
            if (stance == Stance.War && (r.Embassies || EmbassyOf(by, against) != null || EmbassyOf(against, by) != null))
            {
                r.Embassies = false;
                CloseEmbassies(by, against, Loc.Pick("війна", "war"));
            }
            if (stance == Stance.Weakening) { r.VictimWorkers = Mathf.Max(1, victimWorkers); r.VictimLost = 0; r.Raids = 0; r.WeakenedGround = false; }
            if (stance == Stance.War) AddGround(against, by, ground ? GroundKind.Attacked : GroundKind.Unprovoked, ground ? GameBalance.DiploAttackedHours : GameBalance.DiploBrokenTreatyHours);
            var allies = new List<int>();
            foreach (DiplomacyRelation a in state.Relations)
            {
                if (!a.Alliance) continue;
                int ally = a.A == against ? a.B : a.B == against ? a.A : -1;
                if (ally >= 0 && ally != by) { AddGround(ally, by, GroundKind.AllyAttacked, GameBalance.DiploAttackedHours); allies.Add(ally); }
            }
            dirty = true;
            Changed?.Invoke(by, against, stance);
            Announce(by, against, stance);
            // A king allied to the victim who thinks well of it goes to war on the attacker (with its ground: no debuff)
            foreach (int ally in allies)
                if (ally != UnitSpatialGrid.TeamPlayer && StanceOf(ally, by) != Stance.War && Attitude(ally, against) > 0)
                {
                    Declare(ally, by, Stance.War);
                    if (against == UnitSpatialGrid.TeamPlayer) StrategyHud.Notify(Loc.Pick($"Союзник «{NameOf(ally)}» вступає у війну за вас", $"Your ally “{NameOf(ally)}” goes to war for you"));
                }
            return true;
        }

        /// <summary>Peace (from the hall, or the AI's own): the fighting stops and a truce of DiploTruceHours begins.</summary>
        public static void MakePeace(int a, int b, bool truce = true)
        {
            a = P(a); b = P(b); // (the players as one side)
            if (worldEnemies.Count > 0 && (worldEnemies.Contains(a) || worldEnemies.Contains(b))) return;
            DiplomacyRelation r = Relation(a, b, true);
            if (r == null) return;
            bool was = r.Stance != 0;
            r.Stance = 0;
            r.By = -1;
            r.Since = Now;
            if (truce) r.TruceUntil = Now + GameBalance.DiploTruceHours;
            dirty = true;
            if (!was) return;
            Changed?.Invoke(a, b, Stance.Peace);
            if (a == UnitSpatialGrid.TeamPlayer || b == UnitSpatialGrid.TeamPlayer)
                StrategyHud.Notify(Loc.Pick($"Мир з «{NameOf(a == UnitSpatialGrid.TeamPlayer ? b : a)}»", $"Peace with “{NameOf(a == UnitSpatialGrid.TeamPlayer ? b : a)}”"));
        }

        /// <summary>The declarer calls its weakening off (one-sidedly, §22.12): peace without a truce, with a cooldown.</summary>
        public static bool EndWeakening(int by, int against)
        {
            by = P(by); against = P(against); // (the players as one side)
            DiplomacyRelation r = Relation(by, against);
            if (r == null || r.Stance != (int)Stance.Weakening || r.By != by) return false;
            int declarer = r.By;
            MakePeace(by, against, truce: false);
            r.WeakenedBy = declarer;
            r.WeakeningUntil = Now + GameBalance.DiploWeakeningCooldownHours;
            return true;
        }

        private static void Announce(int by, int against, Stance stance)
        {
            if (by != UnitSpatialGrid.TeamPlayer && against != UnitSpatialGrid.TeamPlayer) return;
            string what = stance == Stance.War ? Loc.Pick("війну", "war") : Loc.Pick("ослаблення", "a weakening");
            if (by == UnitSpatialGrid.TeamPlayer) StrategyHud.Notify(Loc.Pick($"Ви оголосили {what} «{NameOf(against)}»", $"You declared {what} on “{NameOf(against)}”"));
            else StrategyHud.Notify(Loc.Pick($"«{NameOf(by)}» оголошує вам {what}!", $"“{NameOf(by)}” declares {what} on you!"));
        }

        // ------------------------------------------------------------------ grounds and opinions

        public static void AddGround(int holder, int against, GroundKind kind, float hours)
        {
            holder = P(holder); against = P(against); // (the players as one side)
            foreach (DiplomacyGround g in state.Grounds)
                if (g.Holder == holder && g.Against == against && g.Kind == (int)kind) { g.Until = Math.Max(g.Until, Now + hours); return; }
            state.Grounds.Add(new DiplomacyGround { Holder = holder, Against = against, Kind = (int)kind, Until = Now + hours });
        }

        /// <summary>A ground of holder against that side, still in time (§22.12).</summary>
        public static bool HasGround(int holder, int against)
        {
            holder = P(holder); against = P(against); // (the players as one side)
            foreach (DiplomacyGround g in state.Grounds) if (g.Holder == holder && g.Against == against && g.Until > Now) return true;
            return false;
        }

        public static IEnumerable<DiplomacyGround> GroundsOf(int holder, int against)
        {
            holder = P(holder); against = P(against); // (the players as one side)
            foreach (DiplomacyGround g in state.Grounds) if (g.Holder == holder && g.Against == against && g.Until > Now) yield return g;
        }

        /// <summary>An opinion (from -1: everyone's); a fresh one of the same kind adds to it, up to the cap, and starts fading anew.</summary>
        public static void AddOpinion(int from, int to, OpinionReason reason, float value, float fadeHours, float cap = 100f)
        {
            from = P(from); to = P(to); // (the players as one side)
            foreach (DiplomacyOpinion o in state.Opinions)
            {
                if (o.From != from || o.To != to || o.Reason != (int)reason) continue;
                o.Value = Mathf.Clamp(Current(o) + value, -cap, cap);
                o.Since = Now;
                o.FadeHours = fadeHours;
                return;
            }
            state.Opinions.Add(new DiplomacyOpinion { From = from, To = to, Reason = (int)reason, Value = Mathf.Clamp(value, -cap, cap), Since = Now, FadeHours = fadeHours });
        }

        /// <summary>What an opinion is worth now: it fades evenly to nothing.</summary>
        public static float Current(DiplomacyOpinion o)
        {
            if (o.FadeHours <= 0f) return o.Value;
            float left = 1f - (float)((Now - o.Since) / o.FadeHours);
            return left <= 0f ? 0f : o.Value * left;
        }

        public static string ReasonName(OpinionReason r) => r switch
        {
            OpinionReason.WarWithoutGround => Loc.Pick("війна без підстави", "war without a ground"),
            OpinionReason.WeakeningWithoutGround => Loc.Pick("ослаблення без підстави", "weakening without a ground"),
            OpinionReason.Raided => Loc.Pick("набіги на нас", "raids on us"),
            OpinionReason.BrokenTreaty => Loc.Pick("порушена угода", "a broken treaty"),
            OpinionReason.EnvoyKilled => Loc.Pick("убитий посол", "a murdered envoy"),
            OpinionReason.TreatyEnded => Loc.Pick("розірвана угода", "a treaty called off"),
            OpinionReason.EnvoySnubbed => Loc.Pick("посла не прийняли", "an envoy left waiting"),
            OpinionReason.RulerSympathy => Loc.Pick("приязнь королів", "royal goodwill"),
            OpinionReason.RulerAntipathy => Loc.Pick("неприязнь королів", "royal dislike"),
            OpinionReason.BorderTrade => Loc.Pick("прикордонна торгівля", "border trade"),
            OpinionReason.BorderFriction => Loc.Pick("прикордонна суперечка", "a border dispute"),
            _ => Loc.Pick("недавній мир", "a recent peace")
        };

        public static string GroundName(GroundKind k) => k switch
        {
            GroundKind.Attacked => Loc.Pick("напад на нас", "they attacked us"),
            GroundKind.Unprovoked => Loc.Pick("війна проти нас без підстави", "an unprovoked war on us"),
            GroundKind.BrokenTreaty => Loc.Pick("порушена угода", "a broken treaty"),
            GroundKind.AllyAttacked => Loc.Pick("напад на союзника", "they attacked an ally"),
            _ => Loc.Pick("ослаблення вбило багато наших", "their weakening killed many of ours")
        };

        // ------------------------------------------------------------------ the fighting

        /// <summary>
        /// Someone fell (HealthComponent): a kill in a weakening counts towards its victim's ground (over a quarter of its
        /// workers dead, §22.12); a kill on someone's side sours its opinion of the killer's.
        /// </summary>
        public static void OnKilled(HealthComponent victim)
        {
            if (!state.Neutral || victim == null) return;
            CombatUnit killer = victim.LastAttacker;
            if (killer == null) return;
            int by = P(killer.Team), of = P(TeamOf(victim));
            if (by == of || !Governs(by) || !Governs(of)) return;
            AddOpinion(of, by, OpinionReason.Raided, -GameBalance.DiploRaidOpinionPerKill, GameBalance.DiploRaidOpinionHours, GameBalance.DiploRaidOpinionCap);
            UnitProgress p = victim.GetComponent<UnitProgress>();
            if (p == null || p.Rank == UnitRank.Person) CountKills(by, of, 1); // the tally counts workers
        }

        /// <summary>Workers of `of` killed by `by` (a real kill, or far away: FarWorld): a weakening's tally (§22.12).</summary>
        public static void CountKills(int by, int of, int workers)
        {
            by = P(by); of = P(of); // (the players as one side)
            if (!state.Neutral || workers <= 0) return;
            DiplomacyRelation r = Relation(by, of);
            if (r == null || r.Stance != (int)Stance.Weakening || r.By != by) return;
            r.VictimLost += workers;
            if (!r.WeakenedGround && r.VictimLost > r.VictimWorkers * GameBalance.DiploWeakenedShare)
            {
                r.WeakenedGround = true;
                AddGround(of, by, GroundKind.Weakened, GameBalance.DiploAttackedHours);
                if (of == UnitSpatialGrid.TeamPlayer)
                    StrategyHud.Notify(Loc.Pick($"Ослаблення «{NameOf(by)}» забрало багато ваших людей: є підстава для війни", $"“{NameOf(by)}”'s weakening took many of your people: you have a ground for war"));
            }
        }

        /// <summary>A side of this unit: its CombatUnit's, the grid's, else the player's (its hero and workers).</summary>
        public static int TeamOf(HealthComponent h)
        {
            if (h == null) return -1;
            int id = TargetPriorities.GridIdOf(h);
            if (id >= 0) return UnitSpatialGrid.Team(id);
            CombatUnit c = h.GetComponent<CombatUnit>();
            return c != null ? c.Team : UnitSpatialGrid.TeamPlayer;
        }

        // ------------------------------------------------------------------ the sides

        /// <summary>What diplomacy knows of a side: its name, home and strength (KingdomEconomy.Power).</summary>
        [Serializable]
        public struct Side
        {
            public int Team;
            public string Name;
            public Vector3 Home;
            public float Power;
            public bool Empire, Free, Defeated;
        }

        private static readonly int[] buffer = new int[256];

        /// <summary>A guest's view: the kingdoms as its host told them (they live on the host), with its diplomacy (Told).</summary>
        private static List<Side> told;

        /// <summary>A kingdom of the players (its own, or a guest's kept by a bot: Net.GuestBot), not a king's.</summary>
        private static bool Players(int team) => team == UnitSpatialGrid.TeamPlayer || team >= Net.RemoteUnits.RemotePlayerTeam;

        /// <summary>A guest takes its host's diplomacy and kingdoms (Net.NetSession): it decides nothing itself.</summary>
        public static void Told(string json, List<Side> sides)
        {
            LoadJson(json);
            told = sides;
        }

        /// <summary>This machine only shows what its host decides (a guest in a game with others).</summary>
        private static bool Guest => Net.NetSession.IsGuest;

        /// <summary>Every side there is now: the player's, then every kingdom, near and far (not the fallen ones).</summary>
        public static List<Side> Sides()
        {
            var sides = new List<Side>();
            if (TryPlayer(out Side me)) sides.Add(me);
            if (Guest && told != null)
            {
                foreach (Side t in told) if (!Players(t.Team)) sides.Add(t);
                return sides;
            }
            var seen = new HashSet<int>();
            foreach (NpcKingdom k in NpcKingdom.All)
            {
                if (k == null || k.IsDefeated || !Governs(k.Team) || Players(k.Team) || !seen.Add(k.Team)) continue;
                sides.Add(new Side { Team = k.Team, Name = k.KingdomName, Home = k.Home, Power = PowerOf(k), Empire = k.IsEmpire, Free = k.Free });
            }
            foreach (KingdomState s in KingdomRealm.Far)
            {
                if (s == null || s.Defeated || !Governs(s.Team) || Players(s.Team) || !seen.Add(s.Team)) continue;
                sides.Add(new Side { Team = s.Team, Name = s.Name, Home = s.Home, Power = FarWorld.Power(s, s.Subjects, s.HasKing), Empire = s.Empire, Free = s.Free });
            }
            return sides;
        }

        public static bool TrySide(int team, out Side side)
        {
            team = P(team); // (the players as one side)
            if (team == UnitSpatialGrid.TeamPlayer) return TryPlayer(out side);
            if (Guest && told != null)
            {
                foreach (Side t in told) if (t.Team == team) { side = t; return true; }
                side = default;
                return false;
            }
            foreach (NpcKingdom k in NpcKingdom.All)
                if (k != null && k.Team == team && !k.IsDefeated) { side = new Side { Team = team, Name = k.KingdomName, Home = k.Home, Power = PowerOf(k), Empire = k.IsEmpire, Free = k.Free }; return true; }
            foreach (KingdomState s in KingdomRealm.Far)
                if (s != null && s.Team == team && !s.Defeated) { side = new Side { Team = team, Name = s.Name, Home = s.Home, Power = FarWorld.Power(s, s.Subjects, s.HasKing), Empire = s.Empire, Free = s.Free }; return true; }
            side = default;
            return false;
        }

        /// <summary>A side's workers (a weakening's tally is a share of them): the player's gatherers, a kingdom's people.</summary>
        public static int WorkersOf(int team)
        {
            if (team == UnitSpatialGrid.TeamPlayer) return Mathf.Max(1, WorkerRegistry.ActiveWorkers.Count);
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && k.Team == team) return Mathf.Max(1, k.Population);
            foreach (KingdomState s in KingdomRealm.Far) if (s != null && s.Team == team) return Mathf.Max(1, s.Subjects.Count);
            return 1;
        }

        public static string NameOf(int team) =>
            team == UnitSpatialGrid.TeamPlayer ? Loc.Pick("Ви", "You") : TrySide(team, out Side s) ? s.Name : Loc.Pick("королівство", "a kingdom");

        private static float PowerOf(NpcKingdom k)
        {
            var units = new List<HealthComponent>();
            foreach (HostileMobAI m in k.Subjects) if (m != null) units.Add(m.Health);
            if (k.King != null) units.Add(k.King.Health);
            return NpcKingdom.PowerOf(units);
        }

        private static bool TryPlayer(out Side side)
        {
            GameObject player = Managers.GameContext.Player;
            Building.TownHall hall = Building.TownHall.Current;
            side = default;
            if (hall == null && player == null) return false;
            Vector3 home = hall != null ? hall.transform.position : player.transform.position;
            var units = new List<HealthComponent>();
            int n = UnitSpatialGrid.Query(home, GameBalance.DiploPlayerArmyRadius, UnitSpatialGrid.TeamPlayer, buffer);
            for (int i = 0; i < n; i++) { HealthComponent h = UnitSpatialGrid.Health(buffer[i]); if (h != null) units.Add(h); }
            HealthComponent hero = player != null ? player.GetComponent<HealthComponent>() : null;
            if (hero != null) units.Add(hero);
            side = new Side { Team = UnitSpatialGrid.TeamPlayer, Name = Loc.Pick("Ви", "You"), Home = home, Power = NpcKingdom.PowerOf(units) };
            return true;
        }

        // ------------------------------------------------------------------ attitude

        /// <summary>
        /// What side `from` thinks of side `to` (−100..100, §22.12 before traits): the border, strength (fear or contempt),
        /// the stance, treaties, a common enemy and the remembered opinions, with each part's reason.
        /// </summary>
        public static int Attitude(int from, int to, List<AttitudePart> parts = null)
        {
            from = P(from); to = P(to); // (the players as one side)
            parts?.Clear();
            float total = 0f;
            void Part(float v, string why)
            {
                int i = Mathf.RoundToInt(v);
                if (i == 0) return;
                total += i;
                parts?.Add(new AttitudePart { Value = i, Reason = why });
            }
            bool knowFrom = TrySide(from, out Side a), knowTo = TrySide(to, out Side b);
            if (knowFrom && knowTo)
            {
                float d = Vector2.Distance(new Vector2(a.Home.x, a.Home.z), new Vector2(b.Home.x, b.Home.z));
                if (d < GameBalance.DiploBorderMetres) Part(-GameBalance.DiploBorderOpinion * (1f - d / GameBalance.DiploBorderMetres), Loc.Pick("спільний кордон", "a shared border"));
                if (a.Power > 0f && b.Power >= a.Power * GameBalance.DiploFearRatio) Part(GameBalance.DiploFearOpinion, Loc.Pick("боїться вас", "fears you"));
                else if (b.Power > 0f && a.Power >= b.Power * GameBalance.DiploFearRatio) Part(-GameBalance.DiploContemptOpinion, Loc.Pick("зневажає вашу слабкість", "scorns your weakness"));
            }
            Stance st = StanceOf(from, to);
            if (st == Stance.War) Part(-GameBalance.DiploWarOpinion, Loc.Pick("війна", "at war"));
            else if (st == Stance.Weakening) Part(-GameBalance.DiploWarOpinion * 0.5f, Loc.Pick("ослаблення", "weakening"));
            if (state.Neutral)
            {
                DiplomacyRelation r = Relation(from, to);
                if (r != null && r.Alliance) Part(GameBalance.DiploAllianceOpinion, Loc.Pick("союз", "alliance"));
                if (r != null && r.PactUntil > Now) Part(GameBalance.DiploPactOpinion, Loc.Pick("пакт про ненапад", "non-aggression pact"));
                if (r != null && r.TruceUntil > Now) Part(GameBalance.DiploPactOpinion * 0.5f, Loc.Pick("перемир'я", "truce"));
                if (r != null && r.Embassies) Part(GameBalance.DiploEmbassyOpinion, Loc.Pick("обмін посольствами", "exchanged embassies"));
                DiplomacyEmbassy theirs = EmbassyOf(to, from); // `to`'s embassy at `from`'s court wins it over, slowly
                if (theirs != null && theirs.ReadyAt <= Now)
                    Part(Mathf.Min(GameBalance.DiploEmbassyGrowthCap, (float)((Now - theirs.ReadyAt) / 24.0) * GameBalance.DiploEmbassyPerDay), Loc.Pick("посольство при дворі", "an embassy at court"));
                if (CommonEnemy(from, to)) Part(GameBalance.DiploCommonEnemyOpinion, Loc.Pick("спільний ворог", "a common enemy"));
            }
            foreach (DiplomacyOpinion o in state.Opinions)
            {
                if (o.To != to || (o.From != from && o.From != -1)) continue;
                Part(Current(o), ReasonName((OpinionReason)o.Reason));
            }
            return Mathf.Clamp(Mathf.RoundToInt(total), -100, 100);
        }

        private static bool CommonEnemy(int a, int b)
        {
            foreach (DiplomacyRelation r in state.Relations)
            {
                if (r.Stance != (int)Stance.War) continue;
                int c = r.A == a ? r.B : r.B == a ? r.A : -1;
                if (c >= 0 && c != b && StanceOf(b, c) == Stance.War) return true;
            }
            return false;
        }

        /// <summary>
        /// Would `from` take peace with `to` (§22.12): its attitude plus what the terms give it, plus the war's weariness
        /// (the days of it) and the fear of losing it, less the risk; yes when the sum is above nothing. The parts: the breakdown.
        /// </summary>
        public static int PeaceAcceptance(int from, int to, float termsValue, List<AttitudePart> parts = null)
        {
            from = P(from); to = P(to); // (the players as one side)
            var list = parts ?? new List<AttitudePart>();
            int total = Attitude(from, to, list);
            void Part(float v, string why) { int i = Mathf.RoundToInt(v); if (i == 0) return; total += i; list.Add(new AttitudePart { Value = i, Reason = why }); }
            DiplomacyRelation r = Relation(from, to);
            if (r != null && r.Stance != 0)
            {
                // (the stance's own minus is the war itself: peace ends it, so it does not count against peace)
                Part(GameBalance.DiploWarOpinion * (r.Stance == (int)Stance.War ? 1f : 0.5f), Loc.Pick("мир закінчить бої", "peace ends the fighting"));
                float days = (float)((Now - r.Since) / 24.0);
                Part(Mathf.Min(GameBalance.DiploWearinessCap, days * GameBalance.DiploWearinessPerDay), Loc.Pick("утома від війни", "war weariness"));
            }
            if (termsValue != 0f) Part(termsValue, Loc.Pick("умови", "the terms"));
            Part(-GameBalance.DiploPeaceRisk, Loc.Pick("недовіра", "distrust"));
            return total;
        }

        // ------------------------------------------------------------------ the kings' choices

        /// <summary>
        /// What a king would go at this side with (§22.12): the stance they are in, or what it would declare - war with a ground
        /// or a far stronger army, a weakening on a neighbour it thinks ill of; null: it leaves it alone (peace it keeps,
        /// a truce, a pact, an ally, the Empire that only answers).
        /// </summary>
        public static Stance? AiStance(int us, int them, float ourPower, float theirPower, bool empire)
        {
            us = P(us); them = P(them); // (the players as one side)
            if (!state.Neutral || !Governs(us) || !Governs(them)) return Stance.War; // (other players' sides: as before)
            Stance now = StanceOf(us, them);
            DiplomacyRelation r = Relation(us, them);
            bool ground = HasGround(us, them);
            if (now == Stance.War) return Stance.War;
            if (now == Stance.Weakening)
                return ground && ourPower >= theirPower * GameBalance.DiploAiWarRatioWithGround ? Stance.War : Stance.Weakening;
            if (empire) return null; // the Empire is neutral: it answers, it does not start
            if (r != null && (r.TruceUntil > Now || r.PactUntil > Now || r.Alliance)) return null;
            if (ground && ourPower >= theirPower * GameBalance.DiploAiWarRatioWithGround) return Stance.War;
            if (theirPower > 0f && ourPower >= theirPower * GameBalance.DiploAiWarRatio) return Stance.War; // (a side it cannot weigh: not "far weaker")
            if (Attitude(us, them) >= GameBalance.DiploAiWeakenBelow) return null;
            if (r != null && r.WeakeningUntil > Now && r.WeakenedBy == us && !ground) return null;
            return Stance.Weakening;
        }

        /// <summary>A king going at this side: declares what it chose first if they are at peace (returns that stance).</summary>
        public static Stance AiGoFor(int us, int them, Stance chosen, int victimWorkers)
        {
            us = P(us); them = P(them); // (the players as one side)
            if (!state.Neutral) return Stance.War;
            if (StanceOf(us, them) < chosen) Declare(us, them, chosen, victimWorkers);
            return StanceOf(us, them);
        }

        /// <summary>A raid of a weakening went (its tally: kings call it off after DiploWeakeningRaids).</summary>
        public static void CountRaid(int by, int against)
        {
            by = P(by); against = P(against); // (the players as one side)
            DiplomacyRelation r = Relation(by, against);
            if (r != null && r.Stance == (int)Stance.Weakening && r.By == by) r.Raids++;
        }

        /// <summary>
        /// Once a game hour (the world clock): old grounds and faded opinions go; kings call off a weakening after enough
        /// raids, and two kings tired of a war between them make peace when both would take it.
        /// </summary>
        public static void Tick()
        {
            if (!state.Neutral || Guest) return; // (a guest's diplomacy is its host's: Told)
            double hour = Math.Floor(Now);
            if (hour <= lastHour) return;
            lastHour = hour;
            Envoys();
            state.Grounds.RemoveAll(g => g.Until <= Now);
            state.Opinions.RemoveAll(o => o.FadeHours > 0f && Now - o.Since >= o.FadeHours);
            RollRulers();
            RollEvents();
            foreach (DiplomacyRelation r in state.Relations.ToArray())
            {
                if (r.Stance == 0) continue;
                bool aiA = r.A != UnitSpatialGrid.TeamPlayer, aiB = r.B != UnitSpatialGrid.TeamPlayer;
                if (r.Stance == (int)Stance.Weakening && r.By >= 0 && r.By != UnitSpatialGrid.TeamPlayer && r.Raids >= GameBalance.DiploWeakeningRaids)
                {
                    int declarer = r.By;
                    MakePeace(r.A, r.B, truce: false);
                    r.WeakenedBy = declarer;
                    r.WeakeningUntil = Now + GameBalance.DiploWeakeningCooldownHours;
                    continue;
                }
                if (aiA && aiB && Now - r.Since >= GameBalance.DiploAiMinWarHours
                    && PeaceAcceptance(r.A, r.B, 0f) > 0 && PeaceAcceptance(r.B, r.A, 0f) > 0)
                    MakePeace(r.A, r.B);
            }
            KingsOffer();
            KingsBuildEmbassies();
        }

        /// <summary>A new king took the throne: clear ruler affinity involving this side and re-roll against living sides.</summary>
        public static void OnNewRuler(int team)
        {
            team = P(team);
            state.Opinions.RemoveAll(o => (o.Reason == (int)OpinionReason.RulerSympathy || o.Reason == (int)OpinionReason.RulerAntipathy) && (o.From == team || o.To == team));
            foreach (DiplomacyRelation r in state.Relations)
                if (r.A == team || r.B == team) r.RulersMet = false;
            if (state.Neutral) RollRulers();
        }

        private static void RollRulers()
        {
            if (!state.Neutral) return;
            List<Side> sides = Sides();
            int me = UnitSpatialGrid.TeamPlayer;
            for (int i = 0; i < sides.Count; i++)
            {
                if (sides[i].Free) continue;
                for (int j = i + 1; j < sides.Count; j++)
                {
                    if (sides[j].Free) continue;
                    int a = sides[i].Team, b = sides[j].Team;
                    DiplomacyRelation r = Relation(a, b, true);
                    if (r == null || r.RulersMet) continue;
                    r.RulersMet = true;
                    if (a != me) RollRulerAffinity(a, b);
                    if (b != me) RollRulerAffinity(b, a);
                }
            }
        }

        private static void RollRulerAffinity(int from, int to)
        {
            int rounded = Mathf.RoundToInt(UnityEngine.Random.Range(-GameBalance.DiploRulerAffinityMax, GameBalance.DiploRulerAffinityMax));
            if (rounded != 0) AddOpinion(from, to, rounded > 0 ? OpinionReason.RulerSympathy : OpinionReason.RulerAntipathy, rounded, 0f);
        }

        private static void RollEvents()
        {
            if (!state.Neutral) return;
            List<Side> sides = Sides();
            int me = UnitSpatialGrid.TeamPlayer;
            for (int i = 0; i < sides.Count; i++)
            {
                if (sides[i].Free) continue;
                for (int j = i + 1; j < sides.Count; j++)
                {
                    if (sides[j].Free) continue;
                    int a = sides[i].Team, b = sides[j].Team;
                    if (StanceOf(a, b) != Stance.Peace) continue;
                    if (UnityEngine.Random.value >= GameBalance.DiploEventChancePerHour) continue;
                    DiplomacyRelation r = Relation(a, b);
                    float goodChance = 0.5f;
                    if (r != null && (r.PactUntil > Now || r.Embassies || r.Alliance)) goodChance += 0.15f;
                    float d = Vector2.Distance(new Vector2(sides[i].Home.x, sides[i].Home.z), new Vector2(sides[j].Home.x, sides[j].Home.z));
                    if (d < GameBalance.DiploBorderMetres * 0.5f) goodChance -= 0.1f;
                    float val = UnityEngine.Random.Range(GameBalance.DiploEventMin, GameBalance.DiploEventMax);
                    bool good = UnityEngine.Random.value < goodChance;
                    OpinionReason reason = good ? OpinionReason.BorderTrade : OpinionReason.BorderFriction;
                    float delta = good ? val : -val;
                    AddOpinion(a, b, reason, delta, GameBalance.DiploEventHours);
                    AddOpinion(b, a, reason, delta, GameBalance.DiploEventHours);
                    if (a == me || b == me)
                    {
                        int other = a == me ? b : a;
                        StrategyHud.Notify(good
                            ? Loc.Pick($"Прикордонна торгівля з «{NameOf(other)}» поліпшила стосунки", $"Border trade with “{NameOf(other)}” improved relations")
                            : Loc.Pick($"Прикордонна суперечка з «{NameOf(other)}» зіпсувала стосунки", $"A border dispute with “{NameOf(other)}” soured relations"));
                    }
                }
            }
        }

        // ------------------------------------------------------------------ embassies (buildings)

        /// <summary>Owner's embassy in Host's land (null: none, not even going up).</summary>
        public static DiplomacyEmbassy EmbassyOf(int owner, int host)
        {
            owner = P(owner); host = P(host); // (the players as one side)
            foreach (DiplomacyEmbassy e in state.EmbassyBuildings) if (e.Owner == owner && e.Host == host) return e;
            return null;
        }

        /// <summary>Owner's embassy stands finished in Host's land: its envoys sign there with no road, its eyes see.</summary>
        public static bool EmbassyStands(int owner, int host) { DiplomacyEmbassy e = EmbassyOf(owner, host); return e != null && e.ReadyAt <= Now; }

        /// <summary>
        /// Owner builds its embassy in Host's land (§22.12): only by the treaty of embassies, one there, paid by the builder; it
        /// stands after GameBalance.EmbassyBuildHours on a plot by the host's hall.
        /// </summary>
        public static bool BuildEmbassy(int owner, int host, out string reason)
        {
            owner = P(owner); host = P(host); // (the players as one side)
            reason = null;
            DiplomacyRelation r = Relation(owner, host);
            if (!state.Neutral || r == null || !r.Embassies) { reason = Loc.Pick("Спершу угода «Обмін посольствами»", "First the treaty “exchange of embassies”"); return false; }
            if (EmbassyOf(owner, host) != null) { reason = Loc.Pick("Посольство там уже є", "There is an embassy there already"); return false; }
            if (!Pay(owner, GameBalance.EmbassyWood, GameBalance.EmbassyOre)) { reason = Loc.Pick($"Треба {GameBalance.EmbassyWood} дерева і {GameBalance.EmbassyOre} руди", $"It takes {GameBalance.EmbassyWood} wood and {GameBalance.EmbassyOre} ore"); return false; }
            state.EmbassyBuildings.Add(new DiplomacyEmbassy { Owner = owner, Host = host, ReadyAt = Now + GameBalance.EmbassyBuildHours });
            int me = UnitSpatialGrid.TeamPlayer;
            if (owner == me) StrategyHud.Notify(Loc.Pick($"Будуємо посольство в «{NameOf(host)}» ({GameBalance.EmbassyBuildHours:0} год.)", $"Building an embassy in “{NameOf(host)}” ({GameBalance.EmbassyBuildHours:0} h)"));
            else if (host == me) StrategyHud.Notify(Loc.Pick($"«{NameOf(owner)}» будує посольство біля вашої ратуші", $"“{NameOf(owner)}” builds an embassy by your town hall"));
            return true;
        }

        /// <summary>
        /// Both embassies between these two close (war, or the treaty called off): the envoys are sent home and each building
        /// goes to its host - here, the host gets what it cost.
        /// </summary>
        public static void CloseEmbassies(int a, int b, string why)
        {
            a = P(a); b = P(b); // (the players as one side)
            int me = UnitSpatialGrid.TeamPlayer;
            for (int i = state.EmbassyBuildings.Count - 1; i >= 0; i--)
            {
                DiplomacyEmbassy e = state.EmbassyBuildings[i];
                if (!((e.Owner == a && e.Host == b) || (e.Owner == b && e.Host == a))) continue;
                state.EmbassyBuildings.RemoveAt(i);
                Give(e.Host, GameBalance.EmbassyWood, GameBalance.EmbassyOre);
                if (e.Owner == me || e.Host == me)
                    StrategyHud.Notify(Loc.Pick($"Посольство «{NameOf(e.Owner)}» в «{NameOf(e.Host)}» закрито ({why}): будівля переходить господарю",
                                                $"The embassy of “{NameOf(e.Owner)}” in “{NameOf(e.Host)}” is closed ({why}): the building goes to the host"));
            }
        }

        /// <summary>Kings with the treaty of embassies build theirs as soon as they can pay for it.</summary>
        private static void KingsBuildEmbassies()
        {
            int me = UnitSpatialGrid.TeamPlayer;
            foreach (DiplomacyRelation r in state.Relations.ToArray())
            {
                if (!r.Embassies) continue;
                if (r.A != me && EmbassyOf(r.A, r.B) == null) BuildEmbassy(r.A, r.B, out _);
                if (r.B != me && EmbassyOf(r.B, r.A) == null) BuildEmbassy(r.B, r.A, out _);
            }
        }

        /// <summary>
        /// Kings send envoys (§22.12) to the player (while its reception hall stands) and to each other: peace (or with
        /// payment) when they want it, else (at peace) an alliance, a pact or embassies; and break treaties when soured.
        /// </summary>
        private static void KingsOffer()
        {
            int me = UnitSpatialGrid.TeamPlayer;
            List<Side> sides = Sides();
            foreach (Side s in sides)
            {
                if (s.Team == me || s.Free) continue;
                foreach (Side t in sides)
                {
                    if (t.Team == s.Team || t.Free) continue;
                    if (t.Team == me && !Building.ReceptionHallNode.Stands) continue;
                    Stance st = StanceOf(s.Team, t.Team);
                    if (st == Stance.Peace)
                    {
                        DiplomacyRelation rel = Relation(s.Team, t.Team);
                        if (rel != null && rel.Alliance && Attitude(s.Team, t.Team) < GameBalance.DiploAiBreakAllianceBelow)
                        {
                            EndTreaty(s.Team, t.Team, OfferKind.Alliance);
                            continue;
                        }
                        if (rel != null && rel.Embassies && Attitude(s.Team, t.Team) < GameBalance.DiploAiBreakEmbassyBelow)
                        {
                            EndTreaty(s.Team, t.Team, OfferKind.Embassies);
                            continue;
                        }
                    }
                    if (EnvoyOnWay(s.Team, t.Team) != null || EnvoyOnWay(t.Team, s.Team) != null) continue;
                    if (UnityEngine.Random.value >= GameBalance.DiploAiOfferChancePerHour) continue;
                    OfferKind? offer = null;
                    int wood = 0, ore = 0;
                    if (st != Stance.Peace)
                    {
                        if (Acceptance(s.Team, t.Team, OfferKind.Peace, 0, 0) > GameBalance.DiploAiOfferMargin)
                        {
                            if (t.Team == me || Acceptance(t.Team, s.Team, OfferKind.Peace, 0, 0) > 0)
                                offer = OfferKind.Peace;
                            else if (Acceptance(t.Team, s.Team, OfferKind.PeaceWithPayment, GameBalance.DiploPaymentWood, GameBalance.DiploPaymentOre) > 0)
                            {
                                offer = OfferKind.PeaceWithPayment;
                                wood = GameBalance.DiploPaymentWood;
                                ore = GameBalance.DiploPaymentOre;
                            }
                        }
                    }
                    else
                    {
                        foreach (OfferKind k in new[] { OfferKind.Alliance, OfferKind.Pact, OfferKind.Embassies })
                        {
                            if (!CanOffer(s.Team, t.Team, k, out _)) continue;
                            if (Acceptance(s.Team, t.Team, k, 0, 0) > GameBalance.DiploAiOfferMargin)
                            {
                                offer = k;
                                break;
                            }
                        }
                    }
                    if (offer.HasValue) SendEnvoy(s.Team, t.Team, offer.Value, wood, ore, out _);
                }
            }
        }

        // ------------------------------------------------------------------ envoys

        /// <summary>An envoy of `from` on its way to `to` (one at a time between two sides).</summary>
        public static DiplomacyEnvoy EnvoyOnWay(int from, int to)
        {
            from = P(from); to = P(to); // (the players as one side)
            foreach (DiplomacyEnvoy e in state.Envoys) if (e.From == from && e.To == to) return e;
            return null;
        }

        /// <summary>An envoy by its number (null: gone).</summary>
        public static DiplomacyEnvoy Envoy(int id)
        {
            foreach (DiplomacyEnvoy e in state.Envoys) if (e.Id == id) return e;
            return null;
        }

        /// <summary>The old call: an envoy with plain peace.</summary>
        public static bool SendPeaceEnvoy(int from, int to, out string reason) => SendEnvoy(from, to, OfferKind.Peace, 0, 0, out reason);

        /// <summary>
        /// Whether this offer can be made at all now (not whether it would be taken): peace only while they fight, treaties only
        /// at peace and not signed yet. reason: why not, for the screen.
        /// </summary>
        public static bool CanOffer(int from, int to, OfferKind kind, out string reason)
        {
            from = P(from); to = P(to); // (the players as one side)
            reason = null;
            if (!state.Neutral) { reason = Loc.Pick("Старе збереження: дипломатії немає", "An old save: no diplomacy"); return false; }
            if (from == to || !Governs(from) || !Governs(to)) { reason = "—"; return false; }
            if (worldEnemies.Count > 0 && (worldEnemies.Contains(from) || worldEnemies.Contains(to)))
            {
                reason = Loc.Pick("З Демоном неможливий мир чи угоди", "No peace or treaties with the Demon");
                return false;
            }
            Stance st = StanceOf(from, to);
            DiplomacyRelation r = Relation(from, to);
            switch (kind)
            {
                case OfferKind.Peace:
                case OfferKind.PeaceWithPayment:
                    if (st == Stance.Peace) { reason = Loc.Pick("Ви й так у мирі", "You are at peace already"); return false; }
                    break;
                default:
                    if (st != Stance.Peace) { reason = Loc.Pick("Спершу мир", "Make peace first"); return false; }
                    if (kind == OfferKind.Pact && r != null && r.PactUntil > Now) { reason = Loc.Pick("Пакт уже є", "There is a pact already"); return false; }
                    if (kind == OfferKind.Embassies && r != null && r.Embassies) { reason = Loc.Pick("Посольства вже є", "Embassies are exchanged already"); return false; }
                    if (kind == OfferKind.Alliance && r != null && r.Alliance) { reason = Loc.Pick("Союз уже є", "Allied already"); return false; }
                    break;
            }
            return true;
        }

        /// <summary>What a payment is worth to the one who gets it (points of acceptance).</summary>
        public static float PaymentValue(int wood, int ore) => wood / GameBalance.DiploWoodPerPoint + ore / GameBalance.DiploOrePerPoint;

        /// <summary>
        /// Would `receiver` sign this offer of `offerer` (§22.12): above nothing - yes. Peace: PeaceAcceptance with the payment as
        /// its terms; a pact: the attitude, the quiet border it buys, less distrust; embassies: from a neutral attitude; an
        /// alliance: the attitude above DiploAllianceNeed. Not possible now (CanOffer): far below anything.
        /// </summary>
        public static int Acceptance(int receiver, int offerer, OfferKind kind, int wood, int ore, List<AttitudePart> parts = null)
        {
            receiver = P(receiver); offerer = P(offerer); // (the players as one side)
            if (!CanOffer(offerer, receiver, kind, out _)) { parts?.Clear(); return -999; }
            var list = parts ?? new List<AttitudePart>();
            if (kind == OfferKind.Peace || kind == OfferKind.PeaceWithPayment) return PeaceAcceptance(receiver, offerer, PaymentValue(wood, ore), list);
            int total = Attitude(receiver, offerer, list);
            void Part(float v, string why) { int i = Mathf.RoundToInt(v); if (i == 0) return; total += i; list.Add(new AttitudePart { Value = i, Reason = why }); }
            switch (kind)
            {
                case OfferKind.Pact:
                    Part(GameBalance.DiploPactBonus, Loc.Pick("спокій на кордоні", "a quiet border"));
                    Part(-GameBalance.DiploPeaceRisk, Loc.Pick("недовіра", "distrust"));
                    break;
                case OfferKind.Embassies:
                    Part(GameBalance.DiploEmbassyBonus, Loc.Pick("новини з двору", "news from the court"));
                    break;
                case OfferKind.Alliance:
                    Part(-GameBalance.DiploAllianceNeed, Loc.Pick("союз — велика довіра", "an alliance takes great trust"));
                    break;
            }
            return total;
        }

        public static string OfferName(OfferKind kind, int wood = 0, int ore = 0) => kind switch
        {
            OfferKind.Peace => Loc.Pick("мир", "peace"),
            OfferKind.PeaceWithPayment => Loc.Pick($"мир і відступні ({wood} дерева, {ore} руди)", $"peace and a payment ({wood} wood, {ore} ore)"),
            OfferKind.Pact => Loc.Pick($"пакт про ненапад на {GameBalance.DiploPactHours / 24f:0} днів", $"a non-aggression pact for {GameBalance.DiploPactHours / 24f:0} days"),
            OfferKind.Embassies => Loc.Pick("обмін посольствами", "an exchange of embassies"),
            _ => Loc.Pick("союз", "an alliance")
        };

        /// <summary>
        /// Sends an envoy with an offer (§22.12): from the player's side only out of a standing reception hall, and to the player
        /// only while its hall stands (the envoy waits there). A peace's payment leaves with it (back if refused). It rides the
        /// distance between the homes; then the other side weighs it - a king at once, the player when the hero speaks to it.
        /// </summary>
        public static bool SendEnvoy(int from, int to, OfferKind kind, int wood, int ore, out string reason)
        {
            from = P(from); to = P(to); // (the players as one side)
            if (!CanOffer(from, to, kind, out reason)) return false;
            int me = UnitSpatialGrid.TeamPlayer;
            bool embassy = EmbassyStands(from, to); // signed "in their hall" through our embassy there: no road
            if (from == me && !embassy && !Building.ReceptionHallNode.Stands) { reason = Loc.Pick("Посли їдуть лише з прийомного залу (чи через ваше посольство там)", "Envoys set off only from the reception hall (or through your embassy there)"); return false; }
            if (to == me && !Building.ReceptionHallNode.Stands) { reason = Loc.Pick("Немає прийомного залу, де прийняти посла", "No reception hall to receive an envoy"); return false; }
            if (EnvoyOnWay(from, to) != null) { reason = Loc.Pick("Посол уже в дорозі", "An envoy is on the way already"); return false; }
            if (kind != OfferKind.PeaceWithPayment) { wood = 0; ore = 0; }
            if ((wood > 0 || ore > 0) && !Pay(from, wood, ore)) { reason = Loc.Pick("Не вистачає дерева чи руди на відступні", "Not enough wood or ore for the payment"); return false; }
            float hours = GameBalance.EnvoyMinHours;
            if (embassy) hours = GameBalance.DiploEmbassyEnvoyHours;
            else if (TrySide(from, out Side a) && TrySide(to, out Side b))
                hours = Mathf.Max(hours, Vector2.Distance(new Vector2(a.Home.x, a.Home.z), new Vector2(b.Home.x, b.Home.z)) / GameBalance.EnvoyMetresPerHour);
            state.Envoys.Add(new DiplomacyEnvoy { Id = state.NextEnvoyId++, From = from, To = to, Kind = (int)kind, Wood = wood, Ore = ore, ArriveAt = Now + hours });
            if (from == me)
                StrategyHud.Notify(Loc.Pick($"Посол виїхав до «{NameOf(to)}»: {OfferName(kind, wood, ore)} ({hours:0} год.)", $"An envoy rides to “{NameOf(to)}”: {OfferName(kind, wood, ore)} ({hours:0} h)"));
            return true;
        }

        /// <summary>
        /// Envoys that have got there. To a king: it weighs the offer at once. To the player: it waits in the reception hall
        /// (DiploEnvoyWaitHours), and leaves offended if nobody comes; with no hall it turns back.
        /// </summary>
        private static void Envoys()
        {
            int me = UnitSpatialGrid.TeamPlayer;
            for (int i = state.Envoys.Count - 1; i >= 0; i--)
            {
                DiplomacyEnvoy e = state.Envoys[i];
                if (e.ArriveAt > Now) continue;
                if (e.To == me)
                {
                    if (!e.Waiting)
                    {
                        if (!Building.ReceptionHallNode.Stands) { state.Envoys.RemoveAt(i); continue; }
                        e.Waiting = true;
                        e.WaitUntil = Now + GameBalance.DiploEnvoyWaitHours;
                        StrategyHud.Notify(Loc.Pick($"Посол «{NameOf(e.From)}» чекає в прийомному залі: {OfferName(e.Offer)}", $"An envoy of “{NameOf(e.From)}” waits in the reception hall: {OfferName(e.Offer)}"));
                    }
                    else if (e.WaitUntil <= Now)
                    {
                        state.Envoys.RemoveAt(i);
                        AddOpinion(e.From, me, OpinionReason.EnvoySnubbed, -GameBalance.DiploSnubOpinion, GameBalance.DiploRaidOpinionHours);
                        StrategyHud.Notify(Loc.Pick($"Посол «{NameOf(e.From)}» не дочекався й поїхав ображений", $"The envoy of “{NameOf(e.From)}” gave up waiting and left offended"));
                    }
                    continue;
                }
                state.Envoys.RemoveAt(i);
                var why = new List<AttitudePart>();
                int yes = Acceptance(e.To, e.From, e.Offer, e.Wood, e.Ore, why);
                if (yes > 0) { Sign(e.From, e.To, e.Offer, e.Wood, e.Ore); continue; }
                if (e.Wood > 0 || e.Ore > 0) Give(e.From, e.Wood, e.Ore); // the payment comes back
                if (e.From != me) continue;
                why.Sort((x, y) => x.Value.CompareTo(y.Value));
                string worst = why.Count > 0 ? why[0].ToString() : "";
                StrategyHud.Notify(Loc.Pick($"«{NameOf(e.To)}» відмовляє: {OfferName(e.Offer)} ({yes}: {worst})", $"“{NameOf(e.To)}” refuses {OfferName(e.Offer)} ({yes}: {worst})"));
            }
        }

        /// <summary>The player answers a waiting envoy (the hero spoke to it in the hall). True: something was signed.</summary>
        public static bool Answer(int envoyId, bool accept)
        {
            DiplomacyEnvoy e = Envoy(envoyId);
            if (e == null || !e.Waiting) return false;
            state.Envoys.Remove(e);
            if (!accept)
            {
                StrategyHud.Notify(Loc.Pick($"Ви відмовили послу «{NameOf(e.From)}»", $"You turned down the envoy of “{NameOf(e.From)}”"));
                return false;
            }
            if (!CanOffer(e.From, e.To, e.Offer, out string why)) { StrategyHud.Notify(why); return false; }
            Sign(e.From, e.To, e.Offer, e.Wood, e.Ore);
            return true;
        }

        /// <summary>An offer signed (§22.12): peace with its truce (and the payment to the receiver), a pact for its days, embassies, an alliance.</summary>
        public static void Sign(int offerer, int receiver, OfferKind kind, int wood = 0, int ore = 0)
        {
            offerer = P(offerer); receiver = P(receiver); // (the players as one side)
            DiplomacyRelation r = Relation(offerer, receiver, true);
            switch (kind)
            {
                case OfferKind.Peace:
                case OfferKind.PeaceWithPayment:
                    MakePeace(offerer, receiver);
                    if (wood > 0 || ore > 0) Give(receiver, wood, ore);
                    return;
                case OfferKind.Pact: r.PactUntil = Now + GameBalance.DiploPactHours; break;
                case OfferKind.Embassies: r.Embassies = true; r.EmbassiesSince = Now; break;
                case OfferKind.Alliance: r.Alliance = true; break;
            }
            int me = UnitSpatialGrid.TeamPlayer;
            if (offerer == me || receiver == me)
                StrategyHud.Notify(Loc.Pick($"Підписано з «{NameOf(offerer == me ? receiver : offerer)}»: {OfferName(kind)}", $"Signed with “{NameOf(offerer == me ? receiver : offerer)}”: {OfferName(kind)}"));
        }

        /// <summary>One side calls off an alliance or the embassies (§22.12): the other thinks less of it; a pact ends only by war.</summary>
        public static bool EndTreaty(int by, int other, OfferKind kind)
        {
            by = P(by); other = P(other); // (the players as one side)
            DiplomacyRelation r = Relation(by, other);
            if (r == null) return false;
            if (kind == OfferKind.Alliance && r.Alliance) r.Alliance = false;
            else if (kind == OfferKind.Embassies && r.Embassies) { r.Embassies = false; CloseEmbassies(by, other, Loc.Pick("угоду розірвано", "the treaty called off")); }
            else return false;
            AddOpinion(other, by, OpinionReason.TreatyEnded, -GameBalance.DiploTreatyEndOpinion, GameBalance.DiploRaidOpinionHours);
            if (by == UnitSpatialGrid.TeamPlayer || other == UnitSpatialGrid.TeamPlayer)
                StrategyHud.Notify(Loc.Pick($"Розірвано з «{NameOf(by == UnitSpatialGrid.TeamPlayer ? other : by)}»: {OfferName(kind)}", $"Called off with “{NameOf(by == UnitSpatialGrid.TeamPlayer ? other : by)}”: {OfferName(kind)}"));
            return true;
        }

        /// <summary>
        /// An envoy waiting in the player's hall was killed (§22.12): its king gets a ground, everyone thinks far less of the player.
        /// </summary>
        public static void EnvoyKilled(int envoyId)
        {
            DiplomacyEnvoy e = Envoy(envoyId);
            if (e == null) return;
            state.Envoys.Remove(e);
            AddOpinion(-1, e.To, OpinionReason.EnvoyKilled, -GameBalance.DiploEnvoyKilledOpinion, GameBalance.DiploDebuffHours * 2f);
            AddOpinion(e.From, e.To, OpinionReason.EnvoyKilled, -GameBalance.DiploEnvoyKilledOpinion, GameBalance.DiploDebuffHours * 2f);
            AddGround(e.From, e.To, GroundKind.Attacked, GameBalance.DiploBrokenTreatyHours);
            StrategyHud.Notify(Loc.Pick($"Убито посла «{NameOf(e.From)}»: усі королівства цього не забудуть", $"The envoy of “{NameOf(e.From)}” was killed: no kingdom will forget it"));
        }

        // ------------------------------------------------------------------ payments

        /// <summary>Takes a payment from a side (the player's main stock; a king's economy); false: it has not got it.</summary>
        private static bool Pay(int team, int wood, int ore)
        {
            if (team == UnitSpatialGrid.TeamPlayer)
            {
                Resources.ResourceManager rm = Resources.ResourceManager.Instance;
                if (rm == null) return false;
                Resources.SettlementStock stock = rm.Main;
                if (!stock.HasResource(Resources.ResourceType.Wood, wood) || stock.GetOreCountAtLeast(0) < ore) return false;
                if (wood > 0) stock.ConsumeResource(Resources.ResourceType.Wood, wood);
                if (ore > 0) stock.ConsumeOreAtLeast(0, ore);
                return true;
            }
            foreach (NpcKingdom k in NpcKingdom.All)
                if (k != null && k.Team == team)
                {
                    if (k.Economy.Wood < wood || k.Economy.Ore < ore) return false;
                    k.Economy.Wood -= wood; k.Economy.Ore -= ore;
                    return true;
                }
            foreach (KingdomState s in KingdomRealm.Far)
                if (s != null && s.Team == team)
                {
                    if (s.Wood < wood || s.Ore < ore) return false;
                    s.Wood -= wood; s.Ore -= ore;
                    return true;
                }
            return false;
        }

        /// <summary>Gives a side wood and ore (a payment received, or one coming back).</summary>
        private static void Give(int team, int wood, int ore)
        {
            if (team == UnitSpatialGrid.TeamPlayer)
            {
                Resources.ResourceManager rm = Resources.ResourceManager.Instance;
                if (rm == null) return;
                if (wood > 0) rm.Main.AddResource(Resources.ResourceType.Wood, wood);
                if (ore > 0) rm.Main.AddOre(0, ore);
                return;
            }
            foreach (NpcKingdom k in NpcKingdom.All)
                if (k != null && k.Team == team) { k.Economy.Wood += wood; k.Economy.Ore += ore; return; }
            foreach (KingdomState s in KingdomRealm.Far)
                if (s != null && s.Team == team) { s.Wood += wood; s.Ore += ore; return; }
        }

        /// <summary>The stance's name for the screen.</summary>
        public static string StanceName(Stance s) => s switch
        {
            Stance.War => Loc.Pick("війна", "war"),
            Stance.Weakening => Loc.Pick("ослаблення", "weakening"),
            _ => Loc.Pick("мир", "peace")
        };
    }
}
