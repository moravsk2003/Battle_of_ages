using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.RTS;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// A whole M0 session played by bots (docs/GAME_DESIGN.md §18, §19 p.8): a kingdom on the player's side (the same rules
    /// and AI as the NPC kings, its king a general hero like the player) against KingdomCount NPC kings around it, for up to
    /// SIM_HOURS game hours (default 60 = a one-hour session). Writes session_report.md to CAPTURE_DIR: growth, raids, kings'
    /// deaths, falls. SIM_SPEED (default 20) is the time scale, SIM_CLASS the player king's class, SIM_SEED the random seed.
    /// </summary>
    [Explicit("Balance probe, run on demand")]
    public class SessionSim
    {
        private static readonly Vector3 Centre = new Vector3(5000f, 0f, 5000f);
        private readonly List<GameObject> spawned = new List<GameObject>();
        private float origMaxDelta;

        [SetUp]
        public void SetUp() => origMaxDelta = Time.maximumDeltaTime;

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
            Time.maximumDeltaTime = origMaxDelta > 0f ? origMaxDelta : 1f / 3f;
            Diplomacy.Reset(neutral: false);
            World.WorldSettings.Set(0, 0f);
            WorldClock.GameHours = 0;
            NpcKingdom.RemoveAll();
            foreach (EmbassyBuilding b in UnityEngine.Object.FindObjectsByType<EmbassyBuilding>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(b.gameObject);
            foreach (HostileMobAI m in UnityEngine.Object.FindObjectsByType<HostileMobAI>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(m.gameObject);
            foreach (GameObject go in spawned) if (go != null) UnityEngine.Object.Destroy(go);
            spawned.Clear();
        }

        private static string Env(string name, string fallback) { string v = Environment.GetEnvironmentVariable(name); return string.IsNullOrEmpty(v) ? fallback : v; }

        private static string Line(NpcKingdom k)
        {
            if (k.IsDefeated) return "впало";
            int soldiers = 0;
            foreach (HostileMobAI m in k.Subjects) if (m.GetComponent<UnitProgress>().Rank != UnitRank.Person) soldiers++;
            HeroProgress hero = k.King != null && k.King.Health.IsAlive ? k.King.GetComponent<HeroProgress>() : null;
            string king = hero != null ? $"король {hero.Class} рів. {hero.Level}" : k.InInterregnum ? "міжцар'я" : "без короля";
            return $"{k.Population} / {k.Economy.HallLevel} / {soldiers} ({king}{(k.Raiding ? ", у набігу" : "")})";
        }

        [UnityTest, Timeout(7200000)]
        public IEnumerator PlaySession()
        {
            float hours = float.Parse(Env("SIM_HOURS", "60"), System.Globalization.CultureInfo.InvariantCulture);
            float speed = float.Parse(Env("SIM_SPEED", "20"), System.Globalization.CultureInfo.InvariantCulture);
            var cls = (HeroClass)Enum.Parse(typeof(HeroClass), Env("SIM_CLASS", "Archer"));
            UnityEngine.Random.InitState(int.Parse(Env("SIM_SEED", "1")));
            string dir = Env("CAPTURE_DIR", System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "session"));
            System.IO.Directory.CreateDirectory(dir);

            var ground = new GameObject("Ground");
            BoxCollider box = ground.AddComponent<BoxCollider>();
            box.center = new Vector3(Centre.x, -0.5f, Centre.z);
            box.size = new Vector3(4000f, 1f, 4000f);
            spawned.Add(ground);

            NpcKingdom player = NpcKingdom.Found(Centre, "Гравець", kingClass: cls, team: UnitSpatialGrid.TeamPlayer);
            var kings = new List<NpcKingdom>();
            for (int i = 0; i < GameBalance.KingdomCount; i++)
            {
                float a = (i * 360f / GameBalance.KingdomCount + 30f) * Mathf.Deg2Rad;
                kings.Add(NpcKingdom.Found(Centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * GameBalance.KingdomDistance, $"Король {i + 1}"));
            }
            var all = new List<NpcKingdom>(kings) { player };

            var log = new StringBuilder();
            var events = new StringBuilder();
            float Now() => player.Age;
            Action<NpcKingdom, HealthComponent> onRaid = (k, t) => events.AppendLine($"- {Now():0.0} год: **{k.KingdomName}** іде в набіг ({k.Raiders.Count}) на {t.name}");
            Action<NpcKingdom> onFall = k => events.AppendLine($"- {Now():0.0} год: **{k.KingdomName} впало**");
            NpcKingdom.RaidStarted += onRaid;
            NpcKingdom.Defeated += onFall;
            var lastKing = new Dictionary<NpcKingdom, HostileMobAI>();
            var raidWas = new Dictionary<NpcKingdom, bool>();
            foreach (NpcKingdom k in all) { lastKing[k] = k.King; raidWas[k] = false; }

            Time.timeScale = speed;
            float nextSnapshot = 0f;
            float realStart = Time.realtimeSinceStartup;
            while (player.Age < hours && !player.IsDefeated && !kings.TrueForAll(k => k.IsDefeated))
            {
                foreach (NpcKingdom k in all)
                {
                    if (k.King != lastKing[k])
                    {
                        if (!ReferenceEquals(lastKing[k], null)) events.AppendLine($"- {Now():0.0} год: король **{k.KingdomName}** загинув");
                        lastKing[k] = k.King;
                    }
                    if (raidWas[k] && !k.Raiding) events.AppendLine($"- {Now():0.0} год: набіг {k.KingdomName} закінчився, вдома {k.Population}");
                    raidWas[k] = k.Raiding;
                }
                if (player.Age >= nextSnapshot)
                {
                    log.Append($"| {nextSnapshot:0} |");
                    foreach (NpcKingdom k in all) log.Append($" {Line(k)} |");
                    log.AppendLine();
                    nextSnapshot += 5f;
                }
                yield return null;
            }
            NpcKingdom.RaidStarted -= onRaid;
            NpcKingdom.Defeated -= onFall;

            var report = new StringBuilder();
            report.AppendLine("# Сесія M0 ботами");
            report.AppendLine();
            report.AppendLine($"Гравець — таке саме королівство під ботом (король-генерал {cls}), проти {kings.Count} NPC-королів за {GameBalance.KingdomDistance:0} м. " +
                              $"Зіграно {player.Age:0.0} ігрових год ({(Time.realtimeSinceStartup - realStart) / 60f:0.0} хв реального часу при ×{speed}).");
            string end = player.IsDefeated ? "**гравець програв**" : kings.TrueForAll(k => k.IsDefeated) ? "**гравець переміг усіх**"
                : $"нічия за часом, впало сусідів: {kings.FindAll(k => k.IsDefeated).Count}";
            report.AppendLine($"Підсумок: {end}.");
            report.AppendLine();
            report.AppendLine("Формат: люди / ратуша / солдати (король).");
            report.AppendLine();
            report.Append("| год |");
            foreach (NpcKingdom k in all) report.Append($" {k.KingdomName} |");
            report.AppendLine();
            report.Append("|---|");
            foreach (NpcKingdom k in all) report.Append("---|");
            report.AppendLine();
            report.Append(log);
            report.Append($"| кінець |");
            foreach (NpcKingdom k in all) report.Append($" {Line(k)} |");
            report.AppendLine();
            report.AppendLine();
            report.AppendLine("## Події");
            report.AppendLine();
            report.Append(events.Length > 0 ? events.ToString() : "- нічого\n");
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "session_report.md"), report.ToString());
            Debug.Log(report.ToString());
            Assert.Pass(end);
        }

        /// <summary>
        /// Two NPC kingdoms on a small map (4000 m) with diplomacy on: watches stances, envoys, embassies, treaties,
        /// border events, weakening and wars, and writes diplomacy_2k_report.md to CAPTURE_DIR.
        /// </summary>
        [UnityTest, Timeout(7200000)]
        public IEnumerator PlayTwoKingdomsDiplomacy()
        {
            float hours = float.Parse(Env("SIM_HOURS", "120"), System.Globalization.CultureInfo.InvariantCulture);
            float speed = float.Parse(Env("SIM_SPEED", "40"), System.Globalization.CultureInfo.InvariantCulture);
            float dist = float.Parse(Env("SIM_DIST", "800"), System.Globalization.CultureInfo.InvariantCulture);
            int seed = int.Parse(Env("SIM_SEED", "7"));
            UnityEngine.Random.InitState(seed);
            string dir = Env("CAPTURE_DIR", System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "session"));
            System.IO.Directory.CreateDirectory(dir);

            World.WorldSettings.Set(seed, SaveLoad.CampaignSetup.FirstSize);
            WorldClock.GameHours = 0;
            Diplomacy.Reset(neutral: true);
            if (UnityEngine.Object.FindAnyObjectByType<WorldClockDriver>() == null)
                spawned.Add(new GameObject("WorldClock", typeof(WorldClockDriver)));

            var ground = new GameObject("Ground");
            BoxCollider box = ground.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, -0.5f, 0f);
            box.size = new Vector3(5000f, 1f, 5000f);
            spawned.Add(ground);

            Vector3 p1 = new Vector3(-dist * 0.5f, 0f, 0f);
            Vector3 p2 = new Vector3(dist * 0.5f, 0f, 0f);
            for (int i = 0; i < 12 && (World.Lakes.InWater(p1.x, p1.z, 30f) || World.Lakes.InWater(p2.x, p2.z, 30f)); i++)
            {
                float a = i * 30f * Mathf.Deg2Rad;
                p1 = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (-dist * 0.5f);
                p2 = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (dist * 0.5f);
            }
            NpcKingdom k1 = NpcKingdom.Found(p1, "Королівство 1");
            NpcKingdom k2 = NpcKingdom.Found(p2, "Королівство 2");

            var events = new StringBuilder();
            var table = new StringBuilder();
            void LogEvent(string msg) => events.AppendLine($"- {WorldClock.GameHours:0.0} год: {msg}");

            Action<int, int, Stance> onChanged = (a, b, st) =>
                LogEvent($"**Зміна стану**: {Diplomacy.NameOf(a)} → {Diplomacy.NameOf(b)} = **{Diplomacy.StanceName(st)}**");
            Action<NpcKingdom, HealthComponent> onRaid = (k, t) =>
                LogEvent($"**Набіг{(k.RaidIsWeakening ? " (ослаблення)" : "")}**: {k.KingdomName} ({k.Raiders.Count} бійців) вирушив на {t.name}");
            Action<NpcKingdom> onFall = k => LogEvent($"**Падіння**: {k.KingdomName} впало");
            Diplomacy.Changed += onChanged;
            NpcKingdom.RaidStarted += onRaid;
            NpcKingdom.Defeated += onFall;

            var seenEnvoys = new Dictionary<int, string>();
            var seenOpinions = new HashSet<string>();
            var seenGrounds = new HashSet<string>();
            var seenEmbassies = new HashSet<string>();
            bool wasEmbassies = false, wasAlliance = false;
            double prevPactUntil = 0;
            HostileMobAI lastKing1 = k1.King, lastKing2 = k2.King;
            bool wasRaid1 = false, wasRaid2 = false;

            string AttStr(int from, int to)
            {
                var parts = new List<AttitudePart>();
                int val = Diplomacy.Attitude(from, to, parts);
                var pText = new List<string>(parts.Count);
                foreach (AttitudePart p in parts) pText.Add($"{(p.Value > 0 ? "+" : "")}{p.Value} {p.Reason}");
                return $"{val} ({(pText.Count > 0 ? string.Join(", ", pText) : "—")})";
            }

            string TreatiesStr()
            {
                DiplomacyRelation r = Diplomacy.Relation(k1.Team, k2.Team);
                if (r == null) return "—";
                var list = new List<string>();
                if (r.TruceUntil > WorldClock.GameHours) list.Add($"перемир'я ({r.TruceUntil - WorldClock.GameHours:0.#}г)");
                if (r.PactUntil > WorldClock.GameHours) list.Add($"пакт ({r.PactUntil - WorldClock.GameHours:0.#}г)");
                if (r.Embassies) list.Add("посольства");
                if (r.Alliance) list.Add("союз");
                if (r.WeakeningUntil > WorldClock.GameHours) list.Add($"кд ослабл. ({r.WeakeningUntil - WorldClock.GameHours:0.#}г)");
                return list.Count > 0 ? string.Join(", ", list) : "—";
            }

            Time.maximumDeltaTime = 0.5f;
            Time.timeScale = speed;
            float nextSnapshot = 0f;
            float realStart = Time.realtimeSinceStartup;

            while (WorldClock.GameHours < hours && !k1.IsDefeated && !k2.IsDefeated)
            {
                // Track dynamic diplomacy events
                var activeEnvoyIds = new HashSet<int>();
                foreach (DiplomacyEnvoy e in Diplomacy.State.Envoys)
                {
                    activeEnvoyIds.Add(e.Id);
                    if (!seenEnvoys.ContainsKey(e.Id))
                    {
                        string desc = $"{Diplomacy.NameOf(e.From)} → {Diplomacy.NameOf(e.To)}: {Diplomacy.OfferName(e.Offer, e.Wood, e.Ore)} (приб. {e.ArriveAt:0.0}г)";
                        seenEnvoys[e.Id] = desc;
                        LogEvent($"**Посол виїхав**: {desc}");
                    }
                }
                foreach (var kv in new List<KeyValuePair<int, string>>(seenEnvoys))
                    if (!activeEnvoyIds.Contains(kv.Key)) { LogEvent($"Посол прибув/розглянутий: {kv.Value}"); seenEnvoys.Remove(kv.Key); }

                foreach (DiplomacyOpinion o in Diplomacy.State.Opinions)
                {
                    string key = $"{o.From}>{o.To}:{o.Reason}:{o.Since:0.0}";
                    if (seenOpinions.Add(key))
                    {
                        string fromName = o.From == -1 ? "Усі" : Diplomacy.NameOf(o.From);
                        LogEvent($"Думка: {fromName} → {Diplomacy.NameOf(o.To)} ({(o.Value > 0 ? "+" : "")}{o.Value:0.#} {Diplomacy.ReasonName((OpinionReason)o.Reason)})");
                    }
                }
                foreach (DiplomacyGround g in Diplomacy.State.Grounds)
                {
                    string key = $"{g.Holder}>{g.Against}:{g.Kind}";
                    if (seenGrounds.Add(key))
                        LogEvent($"Підстава: {Diplomacy.NameOf(g.Holder)} проти {Diplomacy.NameOf(g.Against)} — {Diplomacy.GroundName((GroundKind)g.Kind)}");
                }
                foreach (DiplomacyEmbassy eb in Diplomacy.State.EmbassyBuildings)
                {
                    string key = $"{eb.Owner}@{eb.Host}";
                    if (seenEmbassies.Add(key))
                        LogEvent($"Будується посольство: {Diplomacy.NameOf(eb.Owner)} у {Diplomacy.NameOf(eb.Host)} (готове о {eb.ReadyAt:0.0}г)");
                }
                DiplomacyRelation rel = Diplomacy.Relation(k1.Team, k2.Team);
                if (rel != null)
                {
                    if (rel.Embassies != wasEmbassies) { LogEvent(rel.Embassies ? "**Укладено: Обмін посольствами**" : "**Розірвано: Посольства**"); wasEmbassies = rel.Embassies; }
                    if (rel.Alliance != wasAlliance) { LogEvent(rel.Alliance ? "**Укладено: Союз**" : "**Розірвано: Союз**"); wasAlliance = rel.Alliance; }
                    if (rel.PactUntil > WorldClock.GameHours && rel.PactUntil != prevPactUntil) { LogEvent("**Укладено: Пакт про ненапад**"); prevPactUntil = rel.PactUntil; }
                }
                if (k1.King != lastKing1) { if (!ReferenceEquals(lastKing1, null)) LogEvent(k1.King == null ? "Король Королівства 1 загинув (міжцар'я)" : "У Королівства 1 новий король"); lastKing1 = k1.King; }
                if (k2.King != lastKing2) { if (!ReferenceEquals(lastKing2, null)) LogEvent(k2.King == null ? "Король Королівства 2 загинув (міжцар'я)" : "У Королівства 2 новий король"); lastKing2 = k2.King; }
                if (wasRaid1 && !k1.Raiding) LogEvent($"Набіг Королівства 1 завершився (вдома {k1.Population})");
                if (wasRaid2 && !k2.Raiding) LogEvent($"Набіг Королівства 2 завершився (вдома {k2.Population})");
                wasRaid1 = k1.Raiding; wasRaid2 = k2.Raiding;

                if (WorldClock.GameHours >= nextSnapshot)
                {
                    Stance st = Diplomacy.StanceOf(k1.Team, k2.Team);
                    int decl = Diplomacy.Declarer(k1.Team, k2.Team);
                    string stStr = st == Stance.Peace ? "мир" : $"{Diplomacy.StanceName(st)} ({Diplomacy.NameOf(decl)})";
                    int p1Att = Diplomacy.Attitude(k1.Team, k2.Team), p2Att = Diplomacy.Attitude(k2.Team, k1.Team);
                    Diplomacy.TrySide(k1.Team, out Diplomacy.Side s1);
                    Diplomacy.TrySide(k2.Team, out Diplomacy.Side s2);
                    table.AppendLine($"| {nextSnapshot:0} | {Line(k1)} / {s1.Power:0} | {Line(k2)} / {s2.Power:0} | {stStr} | {TreatiesStr()} | {p1Att} / {p2Att} |");
                    nextSnapshot += 5f;
                }
                yield return null;
            }

            Diplomacy.Changed -= onChanged;
            NpcKingdom.RaidStarted -= onRaid;
            NpcKingdom.Defeated -= onFall;

            var report = new StringBuilder();
            report.AppendLine("# Тест дипломатії: 2 королівства на малій карті (4000 м)");
            report.AppendLine();
            report.AppendLine($"- Сід: `{seed}`, дистанція: `{Vector3.Distance(k1.Home, k2.Home):0}` м, симуляція `{WorldClock.GameHours:0.0}` ігр. год ({(Time.realtimeSinceStartup - realStart):0.0} с реального часу при ×{speed}).");
            report.AppendLine($"- Фінальне ставлення `К1 → К2`: **{AttStr(k1.Team, k2.Team)}**");
            report.AppendLine($"- Фінальне ставлення `К2 → К1`: **{AttStr(k2.Team, k1.Team)}**");
            report.AppendLine($"- Фінальний стан: **{Diplomacy.StanceName(Diplomacy.StanceOf(k1.Team, k2.Team))}**, угоди: **{TreatiesStr()}**.");
            report.AppendLine();
            report.AppendLine("| год | Королівство 1 / сила | Королівство 2 / сила | Стан | Угоди | Ставл. 1→2 / 2→1 |");
            report.AppendLine("|---|---|---|---|---|---|");
            report.Append(table);
            report.AppendLine();
            report.AppendLine("## Хроніка дипломатії");
            report.AppendLine();
            report.Append(events.Length > 0 ? events.ToString() : "- без подій\n");

            string outPath = System.IO.Path.Combine(dir, "diplomacy_2k_report.md");
            System.IO.File.WriteAllText(outPath, report.ToString(), new UTF8Encoding(true));
            Debug.Log(report.ToString());
            Assert.Pass($"Done: {WorldClock.GameHours:0.0}h, report at {outPath}");
        }

        /// <summary>
        /// All 6 pairs of hero classes (Tank, Archer, Mage, Dd) in hostile 2-kingdom battles on a small map (4000 m):
        /// shows paper PowerOf ratios, natural raids, forced clash at 25 h if neither raided, king kills and winner.
        /// Writes hero_classes_2k_report.md to CAPTURE_DIR.
        /// </summary>
        [UnityTest, Timeout(7200000)]
        public IEnumerator PlayTwoKingdomsHeroClasses()
        {
            float hours = float.Parse(Env("SIM_HOURS", "45"), System.Globalization.CultureInfo.InvariantCulture);
            float speed = float.Parse(Env("SIM_SPEED", "50"), System.Globalization.CultureInfo.InvariantCulture);
            float dist = float.Parse(Env("SIM_DIST", "400"), System.Globalization.CultureInfo.InvariantCulture);
            int seed = int.Parse(Env("SIM_SEED", "7"));
            string dir = Env("CAPTURE_DIR", System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "session"));
            System.IO.Directory.CreateDirectory(dir);

            HeroClass[] classes = { HeroClass.Tank, HeroClass.Archer, HeroClass.Mage, HeroClass.Dd };
            var summary = new StringBuilder();
            summary.AppendLine("# Тест балансу класів героїв: 2 ворожі королівства на малій карті (4000 м)");
            summary.AppendLine();
            summary.AppendLine($"Дистанція: `{dist:0}` м, ліміт на пару: `{hours:0}` ігр. год (при ×{speed}), дипломатія вимкнена (ворожі зі старту).");
            summary.AppendLine();
            summary.AppendLine("| Пара (К1 vs К2) | Старт сила (К1 / К2) | Співвід. набіг/охорона (25г або старт) | Природній набіг? | Результат | Тривалість | Стан в кінці (К1 vs К2) |");
            summary.AppendLine("|---|---|---|---|---|---|---|");

            var details = new StringBuilder();
            float WholePower(NpcKingdom k)
            {
                var u = new List<HealthComponent>();
                foreach (HostileMobAI m in k.Subjects) if (m != null && m.Health != null) u.Add(m.Health);
                if (k.King != null && k.King.Health != null) u.Add(k.King.Health);
                return NpcKingdom.PowerOf(u);
            }
            float PartyPower(NpcKingdom k) => NpcKingdom.PowerOf(k.RaidParty().ConvertAll(m => m.Health));
            float GuardPower(NpcKingdom attacker, NpcKingdom defender)
            {
                HealthComponent t = defender.Economy.HallLevel > 0 ? defender.Hall : defender.King != null ? defender.King.Health : null;
                return t != null ? NpcKingdom.PowerOf(attacker.GuardsOf(t.transform.position, defender.Team)) : 0f;
            }

            for (int i = 0; i < classes.Length; i++)
            {
                for (int j = i + 1; j < classes.Length; j++)
                {
                    // Clean slate between pairs
                    Time.timeScale = 1f;
                    NpcKingdom.RemoveAll();
                    foreach (HostileMobAI m in UnityEngine.Object.FindObjectsByType<HostileMobAI>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(m.gameObject);
                    foreach (ArrowShot a in UnityEngine.Object.FindObjectsByType<ArrowShot>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(a.gameObject);
                    foreach (MageBolt b in UnityEngine.Object.FindObjectsByType<MageBolt>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(b.gameObject);
                    foreach (MeteorStrike ms in UnityEngine.Object.FindObjectsByType<MeteorStrike>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ms.gameObject);
                    foreach (FireFanEffect ff in UnityEngine.Object.FindObjectsByType<FireFanEffect>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ff.gameObject);
                    foreach (UnitCorpse uc in UnityEngine.Object.FindObjectsByType<UnitCorpse>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(uc.gameObject);
                    PendingHits.FlushAll();
                    yield return null;
                    UnitSpatialGrid.Clear();

                    HeroClass c1 = classes[i], c2 = classes[j];
                    string n1 = HeroClassRules.Name(c1), n2 = HeroClassRules.Name(c2);
                    UnityEngine.Random.InitState(seed);
                    World.WorldSettings.Set(seed, SaveLoad.CampaignSetup.FirstSize);
                    WorldClock.GameHours = 0;
                    Diplomacy.Reset(neutral: false);
                    if (UnityEngine.Object.FindAnyObjectByType<WorldClockDriver>() == null)
                        spawned.Add(new GameObject("WorldClock", typeof(WorldClockDriver)));
                    if (GameObject.Find("Ground") == null)
                    {
                        var ground = new GameObject("Ground");
                        BoxCollider box = ground.AddComponent<BoxCollider>();
                        box.center = new Vector3(0f, -0.5f, 0f);
                        box.size = new Vector3(5000f, 1f, 5000f);
                        spawned.Add(ground);
                    }

                    Vector3 p1 = new Vector3(-dist * 0.5f, 0f, 0f);
                    Vector3 p2 = new Vector3(dist * 0.5f, 0f, 0f);
                    for (int k = 0; k < 12 && (World.Lakes.InWater(p1.x, p1.z, 30f) || World.Lakes.InWater(p2.x, p2.z, 30f)); k++)
                    {
                        float a = k * 30f * Mathf.Deg2Rad;
                        p1 = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (-dist * 0.5f);
                        p2 = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (dist * 0.5f);
                    }
                    NpcKingdom k1 = NpcKingdom.Found(p1, $"К1 ({n1})", kingClass: c1);
                    NpcKingdom k2 = NpcKingdom.Found(p2, $"К2 ({n2})", kingClass: c2);
                    k1.FirstRaidAt = GameBalance.KingdomFirstRaidHours;
                    k2.FirstRaidAt = GameBalance.KingdomFirstRaidHours;
                    yield return null;

                    float startP1 = WholePower(k1), startP2 = WholePower(k2);
                    float r1Start = PartyPower(k1) / Mathf.Max(1f, GuardPower(k1, k2));
                    float r2Start = PartyPower(k2) / Mathf.Max(1f, GuardPower(k2, k1));

                    var pairLog = new StringBuilder();
                    void LogPair(string msg) => pairLog.AppendLine($"- {WorldClock.GameHours:0.0} год: {msg}");
                    LogPair($"Старт: **{n1}** сила {startP1:0} (партія/охоронець = ×{r1Start:0.00}) vs **{n2}** сила {startP2:0} (×{r2Start:0.00})");

                    bool anyNaturalRaid = false, forcedClash = false;
                    float forcedRatio1 = r1Start, forcedRatio2 = r2Start;
                    string firstRaider = "немає";
                    Action<NpcKingdom, HealthComponent> onRaid = (rk, rt) =>
                    {
                        if (!forcedClash)
                        {
                            anyNaturalRaid = true;
                            if (firstRaider == "немає") firstRaider = $"{rk.KingdomName} ({WorldClock.GameHours:0.0}г)";
                        }
                        LogPair($"Набіг: **{rk.KingdomName}** ({rk.Raiders.Count} бійців) на {rt.name}");
                    };
                    Action<NpcKingdom> onFall = fk => LogPair($"**{fk.KingdomName} впало!**");
                    NpcKingdom.RaidStarted += onRaid;
                    NpcKingdom.Defeated += onFall;

                    HostileMobAI lastKing1 = k1.King, lastKing2 = k2.King;
                    bool wasR1 = false, wasR2 = false;
                    Time.maximumDeltaTime = 0.33f;
                    Time.timeScale = speed;

                    while (WorldClock.GameHours < hours && !k1.IsDefeated && !k2.IsDefeated)
                    {
                        if (k1.King != lastKing1) { if (!ReferenceEquals(lastKing1, null)) LogPair(k1.King == null ? $"Король {k1.KingdomName} загинув" : $"Новий король {k1.KingdomName} (рів. {k1.King.GetComponent<HeroProgress>()?.Level ?? 1})"); lastKing1 = k1.King; }
                        if (k2.King != lastKing2) { if (!ReferenceEquals(lastKing2, null)) LogPair(k2.King == null ? $"Король {k2.KingdomName} загинув" : $"Новий король {k2.KingdomName} (рів. {k2.King.GetComponent<HeroProgress>()?.Level ?? 1})"); lastKing2 = k2.King; }
                        if (wasR1 && !k1.Raiding) LogPair($"Набіг {k1.KingdomName} завершився (вдома {k1.Population})");
                        if (wasR2 && !k2.Raiding) LogPair($"Набіг {k2.KingdomName} завершився (вдома {k2.Population})");
                        wasR1 = k1.Raiding; wasR2 = k2.Raiding;

                        if (!anyNaturalRaid && !forcedClash && WorldClock.GameHours >= 25f && !k1.Raiding && !k2.Raiding)
                        {
                            forcedClash = true;
                            float w1 = WholePower(k1), w2 = WholePower(k2);
                            forcedRatio1 = PartyPower(k1) / Mathf.Max(1f, GuardPower(k1, k2));
                            forcedRatio2 = PartyPower(k2) / Mathf.Max(1f, GuardPower(k2, k1));
                            NpcKingdom attacker = w1 >= w2 ? k1 : k2;
                            NpcKingdom defender = attacker == k1 ? k2 : k1;
                            HealthComponent target = defender.Economy.HallLevel > 0 ? defender.Hall : (defender.King != null ? defender.King.Health : null);
                            LogPair($"До 25 год природнього набігу не було (співвідн. ×{forcedRatio1:0.00} / ×{forcedRatio2:0.00}; сили {w1:0} vs {w2:0}). Примусовий штурм: **{attacker.KingdomName}** атакує!");
                            if (target != null && target.IsAlive) attacker.StartRaid(attacker.RaidParty(), target);
                        }
                        yield return null;
                    }

                    NpcKingdom.RaidStarted -= onRaid;
                    NpcKingdom.Defeated -= onFall;
                    Time.timeScale = 1f;

                    string outcome = k2.IsDefeated ? $"**{n1}** переміг" : k1.IsDefeated ? $"**{n2}** переміг" : "нічия (час)";
                    string ratioCell = forcedClash ? $"25г: ×{forcedRatio1:0.00} / ×{forcedRatio2:0.00}" : $"0г: ×{r1Start:0.00} / ×{r2Start:0.00}";
                    summary.AppendLine($"| {n1} vs {n2} | {startP1:0} / {startP2:0} | {ratioCell} | {firstRaider} | {outcome} | {WorldClock.GameHours:0.0} г | {Line(k1)} vs {Line(k2)} |");
                    details.AppendLine($"## {n1} vs {n2} — {outcome} ({WorldClock.GameHours:0.0} год)").AppendLine();
                    details.Append(pairLog).AppendLine($"- Фінал: {Line(k1)} | {Line(k2)}").AppendLine();
                }
            }

            summary.AppendLine().Append(details);
            string outPath = System.IO.Path.Combine(dir, "hero_classes_2k_report.md");
            System.IO.File.WriteAllText(outPath, summary.ToString(), new UTF8Encoding(true));
            Debug.Log(summary.ToString());
            Assert.Pass($"Done 6 class pairs, report at {outPath}");
        }
    }
}
