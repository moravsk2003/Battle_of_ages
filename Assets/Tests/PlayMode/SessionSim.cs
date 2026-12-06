using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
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
        private Camera disabledMainCam;

        [SetUp]
        public void SetUp() => origMaxDelta = Time.maximumDeltaTime;

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
            Time.maximumDeltaTime = origMaxDelta > 0f ? origMaxDelta : 1f / 3f;
            if (disabledMainCam != null) { disabledMainCam.enabled = true; disabledMainCam = null; }
            CentralEmpire.WorldEpoch = 0;
            CentralEmpire.Conquests = 0;
            CentralEmpire.EpochByConquest = false;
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
            ground.AddComponent<BattleOfAges.World.GroundSurface>();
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
            ground.AddComponent<BattleOfAges.World.GroundSurface>();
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
                    if (BattleOfAges.World.GroundSurface.Active.Count == 0)
                    {
                        var ground = new GameObject("Ground");
                        BoxCollider box = ground.AddComponent<BoxCollider>();
                        box.center = new Vector3(0f, -0.5f, 0f);
                        box.size = new Vector3(5000f, 1f, 5000f);
                        ground.AddComponent<BattleOfAges.World.GroundSurface>();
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

        private struct MixedSpec
        {
            public string Label;
            public int Gear, Persons, Warriors, Knights, HeroLevel;
            public HeroClass Hero;
            public bool HasHero => Hero != HeroClass.None;
        }

        /// <summary>
        /// Real PlayMode battles of mixed-rank squads ("солянка"), 1v1 hero duels (Lv1 & Lv3), and all 6 hero-class pairs leading
        /// mixed squads (Lv1 & Lv3), run at close-range 20 Hz AI LOD and fine time stepping (maxDelta = 0.04s) with ranged units
        /// shooting from behind their melee frontline. Writes mixed_power_balance_report.md to CAPTURE_DIR.
        /// </summary>
        [UnityTest, Timeout(1800000)]
        public IEnumerator PlayMixedSquadPowerBalance()
        {
            float speed = float.Parse(Env("SIM_SPEED", "10"), System.Globalization.CultureInfo.InvariantCulture);
            int repeats = int.Parse(Env("SIM_REPEATS", "3"));
            string dir = Env("CAPTURE_DIR", System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "session"));
            System.IO.Directory.CreateDirectory(dir);

            var pairs = new List<(string group, MixedSpec a, MixedSpec b)>
            {
                // Valid equal-power starting mixed squads from discrete RandomStartSquad (4..6 units, gear 1)
                ("Старт-мікси",
                    new MixedSpec { Label = "1K+2W+1P (г1)", Gear = 1, Knights = 1, Warriors = 2, Persons = 1 },
                    new MixedSpec { Label = "5W+1P (г1)", Gear = 1, Knights = 0, Warriors = 5, Persons = 1 }),
                ("Старт-мікси",
                    new MixedSpec { Label = "1K+1W+3P (г1)", Gear = 1, Knights = 1, Warriors = 1, Persons = 3 },
                    new MixedSpec { Label = "4W+2P (г1)", Gear = 1, Knights = 0, Warriors = 4, Persons = 2 }),
                ("Старт-мікси",
                    new MixedSpec { Label = "1K+5P (г1)", Gear = 1, Knights = 1, Warriors = 0, Persons = 5 },
                    new MixedSpec { Label = "4W+2P (г1)", Gear = 1, Knights = 0, Warriors = 4, Persons = 2 }),
                ("Старт-мікси",
                    new MixedSpec { Label = "1K+4P (г1)", Gear = 1, Knights = 1, Warriors = 0, Persons = 4 },
                    new MixedSpec { Label = "4W+2P (г1)", Gear = 1, Knights = 0, Warriors = 4, Persons = 2 }),
                // Scaled mid-game mixed armies (different proportions & same-bow-count check)
                ("Рівні мікси",
                    new MixedSpec { Label = "2K+2W+2P (г1)", Gear = 1, Knights = 2, Warriors = 2, Persons = 2 },
                    new MixedSpec { Label = "1K+4W+4P (г1)", Gear = 1, Knights = 1, Warriors = 4, Persons = 4 }),
                ("Рівні мікси (рівно луків)",
                    new MixedSpec { Label = "2K+3W+2P (г1)", Gear = 1, Knights = 2, Warriors = 3, Persons = 2 },
                    new MixedSpec { Label = "1K+5W+4P (г1)", Gear = 1, Knights = 1, Warriors = 5, Persons = 4 }),
                ("Рівні мікси",
                    new MixedSpec { Label = "2K+5W+4P (г2)", Gear = 2, Knights = 2, Warriors = 5, Persons = 4 },
                    new MixedSpec { Label = "1K+9W+6P (г2)", Gear = 2, Knights = 1, Warriors = 9, Persons = 6 }),
                ("Рівні мікси (різне спорядж.)",
                    new MixedSpec { Label = "1K+4W+2P (г3)", Gear = 3, Knights = 1, Warriors = 4, Persons = 2 },
                    new MixedSpec { Label = "2K+6W+4P (г1)", Gear = 1, Knights = 2, Warriors = 6, Persons = 4 }),
                // 1.5x advantage check (raid threshold)
                ("Перевага >=1.5x",
                    new MixedSpec { Label = "2K+4W+3P (г2)", Gear = 2, Knights = 2, Warriors = 4, Persons = 3 },
                    new MixedSpec { Label = "1K+3W+3P (г1)", Gear = 1, Knights = 1, Warriors = 3, Persons = 3 }),
            };

            HeroClass[] heroClasses = { HeroClass.Tank, HeroClass.Archer, HeroClass.Mage, HeroClass.Dd };
            // 1v1 hero duels (Lv 1 & Lv 3)
            for (int i = 0; i < heroClasses.Length; i++)
                for (int j = i + 1; j < heroClasses.Length; j++)
                {
                    HeroClass c1 = heroClasses[i], c2 = heroClasses[j];
                    pairs.Add(("Дуель 1v1 р.1",
                        new MixedSpec { Label = $"{HeroClassRules.Name(c1)} (1v1)", Gear = 1, Hero = c1, HeroLevel = 1 },
                        new MixedSpec { Label = $"{HeroClassRules.Name(c2)} (1v1)", Gear = 1, Hero = c2, HeroLevel = 1 }));
                }
            for (int i = 0; i < heroClasses.Length; i++)
                for (int j = i + 1; j < heroClasses.Length; j++)
                {
                    HeroClass c1 = heroClasses[i], c2 = heroClasses[j];
                    pairs.Add(("Дуель 1v1 р.3",
                        new MixedSpec { Label = $"{HeroClassRules.Name(c1)}3 (1v1)", Gear = 2, Hero = c1, HeroLevel = 3 },
                        new MixedSpec { Label = $"{HeroClassRules.Name(c2)}3 (1v1)", Gear = 2, Hero = c2, HeroLevel = 3 }));
                }
            // Hero + mixed squad ("солянка", Lv 1 & Lv 3)
            for (int i = 0; i < heroClasses.Length; i++)
                for (int j = i + 1; j < heroClasses.Length; j++)
                {
                    HeroClass c1 = heroClasses[i], c2 = heroClasses[j];
                    pairs.Add(("Герої р.1+мікс",
                        new MixedSpec { Label = $"{HeroClassRules.Name(c1)}+1K+3W+2P", Gear = 1, Knights = 1, Warriors = 3, Persons = 2, Hero = c1, HeroLevel = 1 },
                        new MixedSpec { Label = $"{HeroClassRules.Name(c2)}+1K+3W+2P", Gear = 1, Knights = 1, Warriors = 3, Persons = 2, Hero = c2, HeroLevel = 1 }));
                }
            for (int i = 0; i < heroClasses.Length; i++)
                for (int j = i + 1; j < heroClasses.Length; j++)
                {
                    HeroClass c1 = heroClasses[i], c2 = heroClasses[j];
                    pairs.Add(("Герої р.3+мікс",
                        new MixedSpec { Label = $"{HeroClassRules.Name(c1)}3+2K+5W+3P", Gear = 2, Knights = 2, Warriors = 5, Persons = 3, Hero = c1, HeroLevel = 3 },
                        new MixedSpec { Label = $"{HeroClassRules.Name(c2)}3+2K+5W+3P", Gear = 2, Knights = 2, Warriors = 5, Persons = 3, Hero = c2, HeroLevel = 3 }));
                }

            var report = new StringBuilder();
            report.AppendLine("# Тест формули `PowerOf`, дуелей 1v1 та змішаних боїв («солянка»)");
            report.AppendLine();
            report.AppendLine($"Повторів на пару: `{repeats}` (зі зміною сторін), прискорення ×{speed}, крок `maxDelta = 0.04 с`, близький AI LOD (20 Hz).");
            report.AppendLine();
            report.AppendLine("| Група | Сторона А | Сторона Б | Сила А / Сила Б (`PowerOf`) | Співвід. А/Б | Перемоги (А : Б : Н) | Серед. втрати А / Б | Тривалість | Зсув стрільця |");
            report.AppendLine("|---|---|---|---|---|---|---|---|---|");

            Vector3 arena = Vector3.zero;
            float spacing = 1.6f, maxBattleSec = 180f;

            void SpawnMix(MixedSpec spec, Vector3 front, Vector3 away, int team, List<HostileMobAI> list, List<HostileMobAI> heroes, List<GameObject> bag)
            {
                NpcKingdom k = NpcKingdom.FromState(new SaveLoad.KingdomState
                {
                    Name = spec.Label + "_" + team, Home = front + away * 200f, Hall = spec.Gear + 1, Wood = 0f, Team = 0
                });
                k.enabled = false;
                k.TeamForTests = team;
                bag.Add(k.gameObject);

                var spawnedUnits = new List<HostileMobAI>();
                HostileMobAI heroMob = null;
                if (spec.HasHero)
                {
                    heroMob = k.AddSubject(UnitRank.General, front, withModel: false);
                    k.Crown(heroMob, spec.Hero);
                    if (spec.HeroLevel > 1)
                    {
                        HeroProgress hp = heroMob.GetComponent<HeroProgress>();
                        for (int lvl = 1; lvl < spec.HeroLevel; lvl++) hp.AddXp(HeroProgress.XpForLevelUp(lvl));
                        HeroAutoPilot.SpendPoints(heroMob.gameObject);
                        heroMob.Health.InitializeHealth(heroMob.Health.MaxHealth);
                    }
                    heroes.Add(heroMob);
                    spawnedUnits.Add(heroMob);
                }
                for (int q = 0; q < spec.Knights; q++) spawnedUnits.Add(k.AddSubject(UnitRank.Knight, front, withModel: false));
                for (int q = 0; q < spec.Warriors; q++) spawnedUnits.Add(k.AddSubject(UnitRank.Warrior, front, withModel: false));
                for (int q = 0; q < spec.Persons; q++) spawnedUnits.Add(k.AddSubject(UnitRank.Person, front, withModel: false));

                var frontline = new List<HostileMobAI>();
                var backline = new List<HostileMobAI>();
                foreach (HostileMobAI m in spawnedUnits)
                {
                    if (m.Combat != null && m.Combat.IsRanged) backline.Add(m);
                    else frontline.Add(m);
                }

                Vector3 across = new Vector3(away.z, 0f, -away.x);
                void PlaceLine(List<HostileMobAI> rowUnits, float depthOffset)
                {
                    for (int idx = 0; idx < rowUnits.Count; idx++)
                    {
                        int colCount = Mathf.Min(rowUnits.Count - (idx / 12) * 12, 12);
                        Vector3 at = front + across * ((idx % 12 - colCount * 0.5f + 0.5f) * spacing) + away * (depthOffset + (idx / 12) * spacing);
                        at.y = 0f;
                        rowUnits[idx].transform.position = at;
                        rowUnits[idx].SetGuardOrigin(at);
                        list.Add(rowUnits[idx]);
                        bag.Add(rowUnits[idx].gameObject);
                    }
                }
                PlaceLine(frontline, 0f);
                PlaceLine(backline, frontline.Count > 0 ? 5.0f : 0f);
            }

            void OrderAttack(List<HostileMobAI> side, List<HostileMobAI> enemies)
            {
                foreach (HostileMobAI m in side)
                {
                    if (m == null || !m.Health.IsAlive || (m.CurrentCombatTarget != null && m.CurrentCombatTarget.IsAlive)) continue;
                    HostileMobAI best = null;
                    float bestSqr = float.MaxValue;
                    foreach (HostileMobAI e in enemies)
                    {
                        if (e == null || !e.Health.IsAlive) continue;
                        float d = (e.transform.position - m.transform.position).sqrMagnitude;
                        if (d < bestSqr) { bestSqr = d; best = e; }
                    }
                    if (best != null) m.OrderAttack(best.Health);
                }
            }

            float SumHp(List<HostileMobAI> side) { float h = 0f; foreach (HostileMobAI m in side) if (m != null && m.Health.IsAlive) h += m.Health.CurrentHealth; return h; }
            float MaxHp(List<HostileMobAI> side) { float h = 0f; foreach (HostileMobAI m in side) if (m != null) h += m.Health.MaxHealth; return h; }
            int AliveCount(List<HostileMobAI> side) { int n = 0; foreach (HostileMobAI m in side) if (m != null && m.Health.IsAlive) n++; return n; }

            var duel1Wins = new Dictionary<HeroClass, int> { { HeroClass.Tank, 0 }, { HeroClass.Archer, 0 }, { HeroClass.Mage, 0 }, { HeroClass.Dd, 0 } };
            var duel3Wins = new Dictionary<HeroClass, int> { { HeroClass.Tank, 0 }, { HeroClass.Archer, 0 }, { HeroClass.Mage, 0 }, { HeroClass.Dd, 0 } };
            var mix1Wins = new Dictionary<HeroClass, int> { { HeroClass.Tank, 0 }, { HeroClass.Archer, 0 }, { HeroClass.Mage, 0 }, { HeroClass.Dd, 0 } };
            var mix3Wins = new Dictionary<HeroClass, int> { { HeroClass.Tank, 0 }, { HeroClass.Archer, 0 }, { HeroClass.Mage, 0 }, { HeroClass.Dd, 0 } };
            int gamesPerClassBucket = 3 * repeats;

            foreach (var pair in pairs)
            {
                int winsA = 0, winsB = 0, draws = 0;
                float sumPowA = 0f, sumPowB = 0f, sumLossA = 0f, sumLossB = 0f, sumSec = 0f, sumRangedShift = 0f;
                int rangedShiftCount = 0;
                float apart = pair.a.HasHero || pair.b.HasHero ? 36f : 28f;

                for (int rep = 0; rep < repeats; rep++)
                {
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
                    World.WorldSettings.Set(0, 0f);
                    WorldClock.GameHours = 0;

                    var bag = new List<GameObject>();
                    if (UnityEngine.Object.FindAnyObjectByType<WorldClockDriver>() == null)
                        bag.Add(new GameObject("WorldClock", typeof(WorldClockDriver)));
                    // Keep viewer camera right over arena so AIBaseController runs at closeDistance (20 Hz, stride 1)
                    Camera mainCam = Camera.main;
                    if (mainCam != null) mainCam.transform.position = arena + new Vector3(0f, 15f, -5f);
                    else
                    {
                        var camGo = new GameObject("ArenaCam", typeof(Camera));
                        camGo.tag = "MainCamera";
                        camGo.transform.position = arena + new Vector3(0f, 15f, -5f);
                        bag.Add(camGo);
                    }
                    var ground = new GameObject("Ground");
                    BoxCollider box = ground.AddComponent<BoxCollider>();
                    box.center = new Vector3(arena.x, -0.5f, arena.z);
                    box.size = new Vector3(400f, 1f, 400f);
                    ground.AddComponent<BattleOfAges.World.GroundSurface>();
                    bag.Add(ground);

                    UnityEngine.Random.InitState(100 + rep * 17);
                    var sideA = new List<HostileMobAI>();
                    var sideB = new List<HostileMobAI>();
                    var heroes = new List<HostileMobAI>();
                    bool swap = rep % 2 == 1;
                    Vector3 posA = arena + new Vector3(0f, 0f, swap ? apart * 0.5f : -apart * 0.5f);
                    Vector3 awayA = swap ? Vector3.forward : Vector3.back;
                    Vector3 posB = arena + new Vector3(0f, 0f, swap ? -apart * 0.5f : apart * 0.5f);
                    Vector3 awayB = swap ? Vector3.back : Vector3.forward;

                    SpawnMix(pair.a, posA, awayA, UnitSpatialGrid.TeamKingdomFirst, sideA, heroes, bag);
                    SpawnMix(pair.b, posB, awayB, UnitSpatialGrid.TeamKingdomFirst + 1, sideB, heroes, bag);
                    yield return null;
                    UnitSpatialGrid.Refresh();

                    sumPowA += NpcKingdom.PowerOf(sideA.ConvertAll(m => m.Health));
                    sumPowB += NpcKingdom.PowerOf(sideB.ConvertAll(m => m.Health));

                    // Track how far ranged heroes step forward toward the center during the first 6 s of the clash
                    var rangedStarts = new List<(HostileMobAI mob, Vector3 startPos, Vector3 fwd)>();
                    foreach (HostileMobAI h in heroes)
                    {
                        if (h == null || h.Combat == null || !h.Combat.IsRanged) continue;
                        Vector3 fwd = sideA.Contains(h) ? -awayA : -awayB;
                        rangedStarts.Add((h, h.transform.position, fwd));
                    }
                    float maxForwardShift = 0f;

                    float maxA = MaxHp(sideA), maxB = MaxHp(sideB);
                    float start = Time.time, nextOrder = 0f, lastA = maxA, lastB = maxB, lastChange = start;
                    Time.maximumDeltaTime = 0.04f;
                    Time.timeScale = speed;

                    while (Time.time - start < maxBattleSec && AliveCount(sideA) > 0 && AliveCount(sideB) > 0 && Time.time - lastChange < 20f)
                    {
                        if (Time.time >= nextOrder)
                        {
                            nextOrder = Time.time + 0.15f;
                            OrderAttack(sideA, sideB);
                            OrderAttack(sideB, sideA);
                            foreach (HostileMobAI h in heroes)
                                if (h != null && h.Health.IsAlive) HeroAutoPilot.UseSkills(h.Combat, h.Health, h.CurrentCombatTarget);
                            if (Time.time - start <= 6f)
                                foreach (var rs in rangedStarts)
                                    if (rs.mob != null && rs.mob.Health.IsAlive)
                                        maxForwardShift = Mathf.Max(maxForwardShift, Vector3.Dot(rs.mob.transform.position - rs.startPos, rs.fwd));
                            float ha = SumHp(sideA), hb = SumHp(sideB);
                            if (ha < lastA - 0.5f || hb < lastB - 0.5f) lastChange = Time.time;
                            lastA = ha; lastB = hb;
                        }
                        yield return null;
                    }
                    Time.timeScale = 1f;
                    yield return new WaitForSeconds(0.1f);

                    if (rangedStarts.Count > 0) { sumRangedShift += maxForwardShift; rangedShiftCount++; }
                    float lossA = 1f - SumHp(sideA) / Mathf.Max(1f, maxA);
                    float lossB = 1f - SumHp(sideB) / Mathf.Max(1f, maxB);
                    sumLossA += lossA;
                    sumLossB += lossB;
                    sumSec += Time.time - start;

                    int aliveA = AliveCount(sideA), aliveB = AliveCount(sideB);
                    Dictionary<HeroClass, int> bucket = pair.group == "Дуель 1v1 р.1" ? duel1Wins
                        : pair.group == "Дуель 1v1 р.3" ? duel3Wins
                        : pair.group == "Герої р.1+мікс" ? mix1Wins
                        : pair.group == "Герої р.3+мікс" ? mix3Wins : null;
                    if (aliveA > 0 && aliveB == 0) { winsA++; if (bucket != null && pair.a.HasHero) bucket[pair.a.Hero]++; }
                    else if (aliveB > 0 && aliveA == 0) { winsB++; if (bucket != null && pair.b.HasHero) bucket[pair.b.Hero]++; }
                    else draws++;

                    foreach (GameObject go in bag) if (go != null) UnityEngine.Object.Destroy(go);
                    NpcKingdom.RemoveAll();
                    PendingHits.FlushAll();
                    yield return null;
                }

                float avgPowA = sumPowA / repeats, avgPowB = sumPowB / repeats;
                float ratio = avgPowA / Mathf.Max(1f, avgPowB);
                string shiftCol = rangedShiftCount > 0 ? $"+{sumRangedShift / rangedShiftCount:0.0} м" : "—";
                report.AppendLine($"| {pair.group} | {pair.a.Label} | {pair.b.Label} | {avgPowA:0} / {avgPowB:0} | ×{ratio:0.00} | {winsA} : {winsB} : {draws} | {sumLossA / repeats * 100f:0}% / {sumLossB / repeats * 100f:0}% | {sumSec / repeats:0.0} с | {shiftCol} |");
            }

            report.AppendLine();
            report.AppendLine("## Зведення перемог класів героїв");
            report.AppendLine("| Клас | Дуель 1v1 р.1 | Дуель 1v1 р.3 | Мікс р.1 | Мікс р.3 | Разом |");
            report.AppendLine("|---|---|---|---|---|---|");
            foreach (HeroClass c in heroClasses)
            {
                int tot = duel1Wins[c] + duel3Wins[c] + mix1Wins[c] + mix3Wins[c];
                int maxTot = gamesPerClassBucket * 4;
                report.AppendLine($"| **{HeroClassRules.Name(c)}** | {duel1Wins[c]}/{gamesPerClassBucket} ({100f * duel1Wins[c] / gamesPerClassBucket:0}%) | {duel3Wins[c]}/{gamesPerClassBucket} ({100f * duel3Wins[c] / gamesPerClassBucket:0}%) | {mix1Wins[c]}/{gamesPerClassBucket} ({100f * mix1Wins[c] / gamesPerClassBucket:0}%) | {mix3Wins[c]}/{gamesPerClassBucket} ({100f * mix3Wins[c] / gamesPerClassBucket:0}%) | {tot}/{maxTot} ({100f * tot / maxTot:0}%) |");
            }

            string outPath = System.IO.Path.Combine(dir, "mixed_power_balance_report.md");
            System.IO.File.WriteAllText(outPath, report.ToString(), new UTF8Encoding(true));
            Debug.Log(report.ToString());
            Assert.Pass($"Done mixed-squad + 1v1 duels probe, report at {outPath}");
        }

        private struct ArtifactSideSpec
        {
            public string Label;
            public int Gear;
            public HeroClass Hero;
            public int HeroLevel;
            public int Knights, Warriors, Persons;
            public bool HasArtifact;
            public ArtifactType Artifact;
            public bool Empire;
        }

        private struct ArtifactMatchup
        {
            public string Group;
            public string Bucket; // "vs_base_1v1", "rr_1v1", "vs_base_mix", "rr_mix", "early_1v1", "late_1v1"
            public ArtifactSideSpec A, B;
            public ArtifactType SubjectArtifact, OpponentArtifact;
            public bool IsRoundRobin;
            public int Repeats;
        }

        private struct ArtifactJob
        {
            public int MatchupIndex, Rep;
        }

        private class ArtifactMatchupAccum
        {
            public int Runs, WinsA, WinsB, Draws, ProcA, ProcB;
            public float SumPowA, SumPowB, SumLossA, SumLossB, SumSec;
        }

        private class ActiveArena
        {
            public ArtifactJob Job;
            public List<HostileMobAI> SideA = new List<HostileMobAI>();
            public List<HostileMobAI> SideB = new List<HostileMobAI>();
            public List<HostileMobAI> Heroes = new List<HostileMobAI>();
            public List<GameObject> Objects = new List<GameObject>();
            public HostileMobAI HeroA, HeroB;
            public HeroArtifacts ArtBagA, ArtBagB;
            public bool TrackConsA, TrackConsB, ConsAUsed, ConsBUsed, Done;
            public float MaxA, MaxB, LastA, LastB, LastChange;
        }

        [UnityTest, Timeout(1800000)]
        public IEnumerator PlayArtifactBalance()
        {
            LogAssert.ignoreFailingMessages = true;
            float speed = float.Parse(Env("SIM_SPEED", "10"), System.Globalization.CultureInfo.InvariantCulture);
            int batchSize = Mathf.Clamp(int.Parse(Env("SIM_BATCH", "16")), 1, 32);
            string shardEnv = Env("SIM_SHARD", "");
            int shardIdx = 0, shardTotal = 1;
            if (!string.IsNullOrEmpty(shardEnv))
            {
                string[] parts = shardEnv.Split('/');
                if (parts.Length == 2 && int.TryParse(parts[0], out int si) && int.TryParse(parts[1], out int st) && st > 1 && si >= 0 && si < st)
                {
                    shardIdx = si;
                    shardTotal = st;
                }
            }
            string dir = Env("CAPTURE_DIR", System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), ".agent_vision", "artifacts"));
            System.IO.Directory.CreateDirectory(dir);

            // Disable MainCamera during batch simulation so AIBaseController runs at closeDistance (10 m < 25 m -> 20 Hz, stride 1)
            // for every parallel arena and HudMinimap skips RenderTexture creation in headless -nographics mode.
            disabledMainCam = Camera.main;
            if (disabledMainCam != null) disabledMainCam.enabled = false;

            HeroClass[] allClasses = { HeroClass.Tank, HeroClass.Archer, HeroClass.Mage, HeroClass.Dd };
            ArtifactType[] allArtifacts = Artifacts.All;
            ArtifactType[] directArtifacts = { ArtifactType.Vampiric, ArtifactType.SwordX5, ArtifactType.Armor90, ArtifactType.FullHeal, ArtifactType.Lightning };
            var matchups = new List<ArtifactMatchup>();

            string ArtTag(ArtifactType a) => Artifacts.Name(a);

            // Block 1: 1v1 Hero Duels vs No-Artifact Baseline (Lv 3, Gear 2, all 4 classes)
            foreach (HeroClass cls in allClasses)
            {
                foreach (ArtifactType art in allArtifacts)
                {
                    bool isWisdom = art == ArtifactType.Wisdom;
                    bool isEmpire = art == ArtifactType.CentralEmpire;
                    int lvlA = isWisdom ? 4 : 3;
                    string lblA = isWisdom ? $"{ArtTag(art)} (р.4)" : isEmpire ? $"{ArtTag(art)} (5/4/3)" : $"{ArtTag(art)}";
                    matchups.Add(new ArtifactMatchup
                    {
                        Group = "1v1 vs База (р.3, г.2)",
                        Bucket = "vs_base_1v1",
                        SubjectArtifact = art,
                        Repeats = 3,
                        A = new ArtifactSideSpec { Label = lblA, Gear = 2, Hero = cls, HeroLevel = lvlA, HasArtifact = !isEmpire, Artifact = art, Empire = isEmpire },
                        B = new ArtifactSideSpec { Label = "Без артефакта", Gear = 2, Hero = cls, HeroLevel = 3, HasArtifact = false }
                    });
                }
            }

            // Block 2: 1v1 Direct Artifact-vs-Artifact Round-Robin (Lv 3, Gear 2, Tank/Mage/Dd)
            HeroClass[] rrDuelClasses = { HeroClass.Tank, HeroClass.Mage, HeroClass.Dd };
            foreach (HeroClass cls in rrDuelClasses)
            {
                for (int i = 0; i < directArtifacts.Length; i++)
                {
                    for (int j = i + 1; j < directArtifacts.Length; j++)
                    {
                        ArtifactType a1 = directArtifacts[i], a2 = directArtifacts[j];
                        matchups.Add(new ArtifactMatchup
                        {
                            Group = "1v1 Арт vs Арт (р.3, г.2)",
                            Bucket = "rr_1v1",
                            SubjectArtifact = a1,
                            OpponentArtifact = a2,
                            IsRoundRobin = true,
                            Repeats = 3,
                            A = new ArtifactSideSpec { Label = ArtTag(a1), Gear = 2, Hero = cls, HeroLevel = 3, HasArtifact = true, Artifact = a1 },
                            B = new ArtifactSideSpec { Label = ArtTag(a2), Gear = 2, Hero = cls, HeroLevel = 3, HasArtifact = true, Artifact = a2 }
                        });
                    }
                }
            }

            // Block 3: Mixed-Squad ("солянка": Hero Lv 3 + 2K + 5W + 3P, full Gear 2) Artifact vs None
            foreach (HeroClass cls in allClasses)
            {
                foreach (ArtifactType art in allArtifacts)
                {
                    bool isWisdom = art == ArtifactType.Wisdom;
                    bool isEmpire = art == ArtifactType.CentralEmpire;
                    int lvlA = isWisdom ? 4 : 3;
                    string lblA = isWisdom ? $"{ArtTag(art)} (р.4)" : isEmpire ? $"{ArtTag(art)} (5/4/3)" : $"{ArtTag(art)}";
                    matchups.Add(new ArtifactMatchup
                    {
                        Group = "Мікс+герой vs База (р.3, г.2)",
                        Bucket = "vs_base_mix",
                        SubjectArtifact = art,
                        Repeats = 3,
                        A = new ArtifactSideSpec { Label = lblA, Gear = 2, Hero = cls, HeroLevel = lvlA, Knights = 2, Warriors = 5, Persons = 3, HasArtifact = !isEmpire, Artifact = art, Empire = isEmpire },
                        B = new ArtifactSideSpec { Label = "Без артефакта", Gear = 2, Hero = cls, HeroLevel = 3, Knights = 2, Warriors = 5, Persons = 3, HasArtifact = false }
                    });
                }
            }

            // Block 4: Mixed-Squad Artifact-vs-Artifact Round-Robin (Tank/Mage, Hero Lv 3 + 2K + 5W + 3P, full Gear 2)
            HeroClass[] rrMixClasses = { HeroClass.Tank, HeroClass.Mage };
            foreach (HeroClass cls in rrMixClasses)
            {
                for (int i = 0; i < directArtifacts.Length; i++)
                {
                    for (int j = i + 1; j < directArtifacts.Length; j++)
                    {
                        ArtifactType a1 = directArtifacts[i], a2 = directArtifacts[j];
                        matchups.Add(new ArtifactMatchup
                        {
                            Group = "Мікс Арт vs Арт (р.3, г.2)",
                            Bucket = "rr_mix",
                            SubjectArtifact = a1,
                            OpponentArtifact = a2,
                            IsRoundRobin = true,
                            Repeats = 3,
                            A = new ArtifactSideSpec { Label = ArtTag(a1), Gear = 2, Hero = cls, HeroLevel = 3, Knights = 2, Warriors = 5, Persons = 3, HasArtifact = true, Artifact = a1 },
                            B = new ArtifactSideSpec { Label = ArtTag(a2), Gear = 2, Hero = cls, HeroLevel = 3, Knights = 2, Warriors = 5, Persons = 3, HasArtifact = true, Artifact = a2 }
                        });
                    }
                }
            }

            // Block 5: Early (Lv 1, Gear 1) vs Late (Lv 5, Gear 4) Scaling on Tank & Mage
            HeroClass[] scaleClasses = { HeroClass.Tank, HeroClass.Mage };
            foreach (HeroClass cls in scaleClasses)
            {
                foreach (ArtifactType art in directArtifacts)
                {
                    matchups.Add(new ArtifactMatchup
                    {
                        Group = "Рано 1v1 (р.1, г.1)",
                        Bucket = "early_1v1",
                        SubjectArtifact = art,
                        Repeats = 2,
                        A = new ArtifactSideSpec { Label = ArtTag(art), Gear = 1, Hero = cls, HeroLevel = 1, HasArtifact = true, Artifact = art },
                        B = new ArtifactSideSpec { Label = "Без артефакта", Gear = 1, Hero = cls, HeroLevel = 1, HasArtifact = false }
                    });
                    matchups.Add(new ArtifactMatchup
                    {
                        Group = "Пізно 1v1 (р.5, г.4)",
                        Bucket = "late_1v1",
                        SubjectArtifact = art,
                        Repeats = 2,
                        A = new ArtifactSideSpec { Label = ArtTag(art), Gear = 4, Hero = cls, HeroLevel = 5, HasArtifact = true, Artifact = art },
                        B = new ArtifactSideSpec { Label = "Без артефакта", Gear = 4, Hero = cls, HeroLevel = 5, HasArtifact = false }
                    });
                }
            }

            var jobs = new List<ArtifactJob>();
            var accums = new ArtifactMatchupAccum[matchups.Count];
            for (int mi = 0; mi < matchups.Count; mi++)
            {
                accums[mi] = new ArtifactMatchupAccum();
                for (int rep = 0; rep < matchups[mi].Repeats; rep++)
                    if (shardTotal == 1 || jobs.Count % shardTotal == shardIdx)
                        jobs.Add(new ArtifactJob { MatchupIndex = mi, Rep = rep });
            }
            if (shardTotal > 1)
            {
                jobs.Clear();
                int globalIdx = 0;
                for (int mi = 0; mi < matchups.Count; mi++)
                    for (int rep = 0; rep < matchups[mi].Repeats; rep++)
                        if (globalIdx++ % shardTotal == shardIdx)
                            jobs.Add(new ArtifactJob { MatchupIndex = mi, Rep = rep });
            }

            float spacing = 1.6f, arenaSep = 400f, maxBattleSec = 180f;

            HostileMobAI SpawnArtifactSide(ArtifactSideSpec spec, Vector3 front, Vector3 away, int team, List<HostileMobAI> list, List<HostileMobAI> heroes, List<GameObject> objBag)
            {
                NpcKingdom k = NpcKingdom.FromState(new SaveLoad.KingdomState
                {
                    Name = spec.Label + "_" + team,
                    Home = front + away * 80f,
                    Hall = spec.Gear + 1,
                    Wood = 5000f,
                    Ore = 2000f,
                    Empire = spec.Empire,
                    Team = team
                });
                k.enabled = false;
                objBag.Add(k.gameObject);

                var spawnedUnits = new List<HostileMobAI>();
                HostileMobAI heroMob = k.AddSubject(UnitRank.General, front, withModel: false);
                k.Crown(heroMob, spec.Hero);
                if (spec.HasArtifact && !spec.Empire)
                {
                    HeroArtifacts bagComp = heroMob.gameObject.AddComponent<HeroArtifacts>();
                    if (spec.Artifact == ArtifactType.Armor90)
                    {
                        Equipment hg = heroMob.GetComponent<Equipment>();
                        hg.Unequip(EquipSlot.Helmet);
                        hg.Unequip(EquipSlot.Chest);
                        hg.Unequip(EquipSlot.Gloves);
                        hg.Unequip(EquipSlot.Boots);
                        hg.Unequip(EquipSlot.Shield);
                    }
                    bagComp.Add(spec.Artifact);
                }
                if (spec.HeroLevel > 1)
                {
                    HeroProgress hp = heroMob.GetComponent<HeroProgress>();
                    while (hp.Level < spec.HeroLevel) hp.AddXp(hp.XpToNextLevel);
                    HeroAutoPilot.SpendPoints(heroMob.gameObject);
                }
                heroes.Add(heroMob);
                spawnedUnits.Add(heroMob);

                for (int q = 0; q < spec.Knights; q++) spawnedUnits.Add(k.AddSubject(UnitRank.Knight, front, withModel: false));
                for (int q = 0; q < spec.Warriors; q++) spawnedUnits.Add(k.AddSubject(UnitRank.Warrior, front, withModel: false));
                for (int q = 0; q < spec.Persons; q++) spawnedUnits.Add(k.AddSubject(UnitRank.Person, front, withModel: false));

                k.CraftGearFor(spawnedUnits, reserveHallUpgrade: false);
                foreach (HostileMobAI u in spawnedUnits) u.Health.InitializeHealth(u.Health.MaxHealth);

                var frontline = new List<HostileMobAI>();
                var backline = new List<HostileMobAI>();
                foreach (HostileMobAI m in spawnedUnits)
                {
                    if (m.Combat != null && m.Combat.IsRanged) backline.Add(m);
                    else frontline.Add(m);
                }

                Vector3 across = new Vector3(away.z, 0f, -away.x);
                void PlaceLine(List<HostileMobAI> rowUnits, float depthOffset)
                {
                    for (int idx = 0; idx < rowUnits.Count; idx++)
                    {
                        int colCount = Mathf.Min(rowUnits.Count - (idx / 12) * 12, 12);
                        Vector3 at = front + across * ((idx % 12 - colCount * 0.5f + 0.5f) * spacing) + away * (depthOffset + (idx / 12) * spacing);
                        at.y = 0f;
                        rowUnits[idx].transform.position = at;
                        rowUnits[idx].SetGuardOrigin(at);
                        list.Add(rowUnits[idx]);
                        objBag.Add(rowUnits[idx].gameObject);
                    }
                }
                PlaceLine(frontline, 0f);
                PlaceLine(backline, frontline.Count > 0 ? 5.0f : 0f);
                return heroMob;
            }

            void OrderAttack(List<HostileMobAI> side, List<HostileMobAI> enemies)
            {
                foreach (HostileMobAI m in side)
                {
                    if (m == null || !m.Health.IsAlive || (m.CurrentCombatTarget != null && m.CurrentCombatTarget.IsAlive)) continue;
                    HostileMobAI best = null;
                    float bestSqr = float.MaxValue;
                    foreach (HostileMobAI e in enemies)
                    {
                        if (e == null || !e.Health.IsAlive) continue;
                        float d = (e.transform.position - m.transform.position).sqrMagnitude;
                        if (d < bestSqr) { bestSqr = d; best = e; }
                    }
                    if (best != null) m.OrderAttack(best.Health);
                }
            }

            float SumHp(List<HostileMobAI> side) { float h = 0f; foreach (HostileMobAI m in side) if (m != null && m.Health.IsAlive) h += m.Health.CurrentHealth; return h; }
            float MaxHp(List<HostileMobAI> side) { float h = 0f; foreach (HostileMobAI m in side) if (m != null) h += m.Health.MaxHealth; return h; }
            int AliveCount(List<HostileMobAI> side) { int n = 0; foreach (HostileMobAI m in side) if (m != null && m.Health.IsAlive) n++; return n; }

            var vsBase1v1 = new Dictionary<(ArtifactType, HeroClass), (int w, int n)>();
            var vsBaseMix = new Dictionary<(ArtifactType, HeroClass), (int w, int n)>();
            var earlyStats = new Dictionary<(ArtifactType, HeroClass), (int w, int n)>();
            var lateStats = new Dictionary<(ArtifactType, HeroClass), (int w, int n)>();
            var rr1v1 = new Dictionary<(ArtifactType, HeroClass), (int w, int n)>();
            var rrMix = new Dictionary<(ArtifactType, HeroClass), (int w, int n)>();

            void AddStat(Dictionary<(ArtifactType, HeroClass), (int w, int n)> dict, ArtifactType art, HeroClass cls, bool won)
            {
                dict.TryGetValue((art, cls), out var cur);
                dict[(art, cls)] = (cur.w + (won ? 1 : 0), cur.n + 1);
            }

            float wallStart = Time.realtimeSinceStartup;
            float apart = 36f;

            for (int bStart = 0; bStart < jobs.Count; bStart += batchSize)
            {
                int bCount = Mathf.Min(batchSize, jobs.Count - bStart);
                Time.timeScale = 1f;
                CentralEmpire.WorldEpoch = 0;
                CentralEmpire.Conquests = 0;
                CentralEmpire.EpochByConquest = false;
                NpcKingdom.RemoveAll();
                foreach (HostileMobAI mob in UnityEngine.Object.FindObjectsByType<HostileMobAI>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(mob.gameObject);
                foreach (ArrowShot a in UnityEngine.Object.FindObjectsByType<ArrowShot>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(a.gameObject);
                foreach (MageBolt mb in UnityEngine.Object.FindObjectsByType<MageBolt>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(mb.gameObject);
                foreach (MeteorStrike ms in UnityEngine.Object.FindObjectsByType<MeteorStrike>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ms.gameObject);
                foreach (FireFanEffect ff in UnityEngine.Object.FindObjectsByType<FireFanEffect>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ff.gameObject);
                foreach (LightningStrike ls in UnityEngine.Object.FindObjectsByType<LightningStrike>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ls.gameObject);
                foreach (ArtifactPickup ap in UnityEngine.Object.FindObjectsByType<ArtifactPickup>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ap.gameObject);
                foreach (UnitCorpse uc in UnityEngine.Object.FindObjectsByType<UnitCorpse>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(uc.gameObject);
                PendingHits.FlushAll();
                yield return null;
                UnitSpatialGrid.Clear();
                World.WorldSettings.Set(0, 0f);
                WorldClock.GameHours = 0;

                var batchGlobals = new List<GameObject>();
                if (UnityEngine.Object.FindAnyObjectByType<WorldClockDriver>() == null)
                    batchGlobals.Add(new GameObject("WorldClock", typeof(WorldClockDriver)));
                var ground = new GameObject("Ground");
                BoxCollider box = ground.AddComponent<BoxCollider>();
                box.center = new Vector3(1000f, -0.5f, 1000f);
                box.size = new Vector3(5000f, 1f, 5000f);
                ground.AddComponent<BattleOfAges.World.GroundSurface>();
                batchGlobals.Add(ground);

                int cols = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(bCount)));
                var batch = new List<ActiveArena>(bCount);
                for (int bi = 0; bi < bCount; bi++)
                {
                    ArtifactJob job = jobs[bStart + bi];
                    ArtifactMatchup m = matchups[job.MatchupIndex];
                    var ar = new ActiveArena { Job = job };
                    Vector3 center = new Vector3((bi % cols) * arenaSep, 0f, (bi / cols) * arenaSep);
                    bool swap = job.Rep % 2 == 1;
                    Vector3 posA = center + new Vector3(0f, 0f, swap ? apart * 0.5f : -apart * 0.5f);
                    Vector3 awayA = swap ? Vector3.forward : Vector3.back;
                    Vector3 posB = center + new Vector3(0f, 0f, swap ? -apart * 0.5f : apart * 0.5f);
                    Vector3 awayB = swap ? Vector3.back : Vector3.forward;

                    int teamA = UnitSpatialGrid.TeamKingdomFirst + bi * 2;
                    int teamB = teamA + 1;
                    UnityEngine.Random.InitState(500 + job.Rep * 23);
                    ar.HeroA = SpawnArtifactSide(m.A, posA, awayA, teamA, ar.SideA, ar.Heroes, ar.Objects);
                    ar.HeroB = SpawnArtifactSide(m.B, posB, awayB, teamB, ar.SideB, ar.Heroes, ar.Objects);
                    ar.ArtBagA = ar.HeroA != null ? ar.HeroA.GetComponent<HeroArtifacts>() : null;
                    ar.ArtBagB = ar.HeroB != null ? ar.HeroB.GetComponent<HeroArtifacts>() : null;
                    ar.TrackConsA = m.A.HasArtifact && Artifacts.IsConsumable(m.A.Artifact);
                    ar.TrackConsB = m.B.HasArtifact && Artifacts.IsConsumable(m.B.Artifact);
                    batch.Add(ar);
                }

                yield return null;
                UnitSpatialGrid.Refresh();

                float batchStart = Time.time, nextOrder = 0f;
                foreach (ActiveArena ar in batch)
                {
                    ArtifactMatchupAccum ac = accums[ar.Job.MatchupIndex];
                    ac.SumPowA += NpcKingdom.PowerOf(ar.SideA.ConvertAll(u => u.Health));
                    ac.SumPowB += NpcKingdom.PowerOf(ar.SideB.ConvertAll(u => u.Health));
                    ar.MaxA = MaxHp(ar.SideA);
                    ar.MaxB = MaxHp(ar.SideB);
                    ar.LastA = ar.MaxA;
                    ar.LastB = ar.MaxB;
                    ar.LastChange = batchStart;
                }

                Time.maximumDeltaTime = 0.04f;
                Time.timeScale = speed;
                int activeCount = batch.Count;

                while (activeCount > 0 && Time.time - batchStart < maxBattleSec)
                {
                    if (Time.time >= nextOrder)
                    {
                        nextOrder = Time.time + 0.15f;
                        for (int bi = 0; bi < batch.Count; bi++)
                        {
                            ActiveArena ar = batch[bi];
                            if (ar.Done) continue;

                            ArtifactMatchup m = matchups[ar.Job.MatchupIndex];
                            OrderAttack(ar.SideA, ar.SideB);
                            OrderAttack(ar.SideB, ar.SideA);
                            foreach (HostileMobAI h in ar.Heroes)
                                if (h != null && h.Health.IsAlive) HeroAutoPilot.UseSkills(h.Combat, h.Health, h.CurrentCombatTarget);
                            if (ar.TrackConsA && ar.HeroA != null && ar.HeroA.Health.IsAlive && ar.ArtBagA != null && !ar.ArtBagA.Has(m.A.Artifact)) ar.ConsAUsed = true;
                            if (ar.TrackConsB && ar.HeroB != null && ar.HeroB.Health.IsAlive && ar.ArtBagB != null && !ar.ArtBagB.Has(m.B.Artifact)) ar.ConsBUsed = true;

                            float ha = SumHp(ar.SideA), hb = SumHp(ar.SideB);
                            if (ha < ar.LastA - 0.5f || hb < ar.LastB - 0.5f) ar.LastChange = Time.time;
                            ar.LastA = ha;
                            ar.LastB = hb;

                            int aliveA = AliveCount(ar.SideA), aliveB = AliveCount(ar.SideB);
                            if (aliveA == 0 || aliveB == 0 || Time.time - ar.LastChange >= 20f || Time.time - batchStart >= maxBattleSec)
                            {
                                ar.Done = true;
                                activeCount--;
                                ArtifactMatchupAccum ac = accums[ar.Job.MatchupIndex];
                                ac.Runs++;
                                if (ar.ConsAUsed) ac.ProcA++;
                                if (ar.ConsBUsed) ac.ProcB++;
                                ac.SumLossA += 1f - ha / Mathf.Max(1f, ar.MaxA);
                                ac.SumLossB += 1f - hb / Mathf.Max(1f, ar.MaxB);
                                ac.SumSec += Time.time - batchStart;

                                bool aWon = aliveA > 0 && aliveB == 0;
                                bool bWon = aliveB > 0 && aliveA == 0;
                                if (aWon) ac.WinsA++;
                                else if (bWon) ac.WinsB++;
                                else ac.Draws++;

                                if (m.Bucket == "vs_base_1v1") AddStat(vsBase1v1, m.SubjectArtifact, m.A.Hero, aWon);
                                else if (m.Bucket == "vs_base_mix") AddStat(vsBaseMix, m.SubjectArtifact, m.A.Hero, aWon);
                                else if (m.Bucket == "early_1v1") AddStat(earlyStats, m.SubjectArtifact, m.A.Hero, aWon);
                                else if (m.Bucket == "late_1v1") AddStat(lateStats, m.SubjectArtifact, m.A.Hero, aWon);
                                else if (m.Bucket == "rr_1v1") { AddStat(rr1v1, m.SubjectArtifact, m.A.Hero, aWon); AddStat(rr1v1, m.OpponentArtifact, m.B.Hero, bWon); }
                                else if (m.Bucket == "rr_mix") { AddStat(rrMix, m.SubjectArtifact, m.A.Hero, aWon); AddStat(rrMix, m.OpponentArtifact, m.B.Hero, bWon); }

                                foreach (GameObject go in ar.Objects) if (go != null) go.SetActive(false);
                            }
                        }
                    }
                    yield return null;
                }

                // Finalize any arena that hit maxBattleSec right on the last frame
                for (int bi = 0; bi < batch.Count; bi++)
                {
                    ActiveArena ar = batch[bi];
                    if (ar.Done) continue;
                    ar.Done = true;
                    ArtifactMatchup m = matchups[ar.Job.MatchupIndex];
                    ArtifactMatchupAccum ac = accums[ar.Job.MatchupIndex];
                    float ha = SumHp(ar.SideA), hb = SumHp(ar.SideB);
                    int aliveA = AliveCount(ar.SideA), aliveB = AliveCount(ar.SideB);
                    ac.Runs++;
                    if (ar.ConsAUsed) ac.ProcA++;
                    if (ar.ConsBUsed) ac.ProcB++;
                    ac.SumLossA += 1f - ha / Mathf.Max(1f, ar.MaxA);
                    ac.SumLossB += 1f - hb / Mathf.Max(1f, ar.MaxB);
                    ac.SumSec += Time.time - batchStart;
                    bool aWon = aliveA > 0 && aliveB == 0;
                    bool bWon = aliveB > 0 && aliveA == 0;
                    if (aWon) ac.WinsA++;
                    else if (bWon) ac.WinsB++;
                    else ac.Draws++;
                    if (m.Bucket == "vs_base_1v1") AddStat(vsBase1v1, m.SubjectArtifact, m.A.Hero, aWon);
                    else if (m.Bucket == "vs_base_mix") AddStat(vsBaseMix, m.SubjectArtifact, m.A.Hero, aWon);
                    else if (m.Bucket == "early_1v1") AddStat(earlyStats, m.SubjectArtifact, m.A.Hero, aWon);
                    else if (m.Bucket == "late_1v1") AddStat(lateStats, m.SubjectArtifact, m.A.Hero, aWon);
                    else if (m.Bucket == "rr_1v1") { AddStat(rr1v1, m.SubjectArtifact, m.A.Hero, aWon); AddStat(rr1v1, m.OpponentArtifact, m.B.Hero, bWon); }
                    else if (m.Bucket == "rr_mix") { AddStat(rrMix, m.SubjectArtifact, m.A.Hero, aWon); AddStat(rrMix, m.OpponentArtifact, m.B.Hero, bWon); }
                }

                Time.timeScale = 1f;
                foreach (ActiveArena ar in batch) foreach (GameObject go in ar.Objects) if (go != null) UnityEngine.Object.Destroy(go);
                foreach (GameObject go in batchGlobals) if (go != null) UnityEngine.Object.Destroy(go);
                NpcKingdom.RemoveAll();
                PendingHits.FlushAll();
                yield return null;
            }

            float wallElapsed = Time.realtimeSinceStartup - wallStart;
            if (disabledMainCam != null) { disabledMainCam.enabled = true; disabledMainCam = null; }

            var report = new StringBuilder();
            report.AppendLine("# Тест балансу артефактів (`PlayArtifactBalance`)");
            report.AppendLine();
            report.AppendLine($"Армія в мікс-боях («солянка»): `Герой + 2K + 5W + 3P`, повне ковальське спорядження через `CraftGearFor` (6 слотів, включаючи щит/шолом/рукавиці/чоботи та меч для селян). Батч: `{batchSize}` арен одночасно{(shardTotal > 1 ? $", шард `{shardIdx}/{shardTotal}`" : "")}, боїв: `{jobs.Count}`, реальний час: `{wallElapsed:0.1} с`, прискорення ×{speed}, крок `maxDelta = 0.04 с`, близький AI LOD (20 Hz).");
            report.AppendLine();
            report.AppendLine("| Група | Клас | Сторона А | Сторона Б | Сила А / Б (`PowerOf`) | Перемоги (А : Б : Н) | Серед. втрати А / Б | Тривалість | Спрац. А/Б |");
            report.AppendLine("|---|---|---|---|---|---|---|---|---|");

            for (int mi = 0; mi < matchups.Count; mi++)
            {
                ArtifactMatchupAccum ac = accums[mi];
                if (ac.Runs == 0) continue;
                ArtifactMatchup m = matchups[mi];
                float avgPowA = ac.SumPowA / ac.Runs, avgPowB = ac.SumPowB / ac.Runs;
                string procCol = $"{(m.A.HasArtifact && Artifacts.IsConsumable(m.A.Artifact) ? $"{ac.ProcA}/{ac.Runs}" : "—")} / {(m.B.HasArtifact && Artifacts.IsConsumable(m.B.Artifact) ? $"{ac.ProcB}/{ac.Runs}" : "—")}";
                report.AppendLine($"| {m.Group} | {HeroClassRules.Name(m.A.Hero)} | {m.A.Label} | {m.B.Label} | {avgPowA:0} / {avgPowB:0} | {ac.WinsA} : {ac.WinsB} : {ac.Draws} | {ac.SumLossA / ac.Runs * 100f:0}% / {ac.SumLossB / ac.Runs * 100f:0}% | {ac.SumSec / ac.Runs:0.0} с | {procCol} |");
            }

            string FmtStat(Dictionary<(ArtifactType, HeroClass), (int w, int n)> d, ArtifactType a, params HeroClass[] classes)
            {
                int w = 0, n = 0;
                foreach (HeroClass c in classes) if (d.TryGetValue((a, c), out var s)) { w += s.w; n += s.n; }
                return n > 0 ? $"{w}/{n} ({100f * w / n:0}%)" : "—";
            }

            report.AppendLine();
            report.AppendLine("## Зведення 1: Артефакти проти «Без артефакта»");
            report.AppendLine("| Артефакт | Тір | 1v1 Танк | 1v1 Лучник | 1v1 Маг | 1v1 Дуелянт | 1v1 Усього | Мікс (солянка) | Рано (р.1/г.1) | Пізно (р.5/г.4) |");
            report.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            foreach (ArtifactType art in allArtifacts)
            {
                report.AppendLine($"| **{Artifacts.Name(art)}** | {Artifacts.Tier(art)} | {FmtStat(vsBase1v1, art, HeroClass.Tank)} | {FmtStat(vsBase1v1, art, HeroClass.Archer)} | {FmtStat(vsBase1v1, art, HeroClass.Mage)} | {FmtStat(vsBase1v1, art, HeroClass.Dd)} | {FmtStat(vsBase1v1, art, allClasses)} | {FmtStat(vsBaseMix, art, allClasses)} | {FmtStat(earlyStats, art, scaleClasses)} | {FmtStat(lateStats, art, scaleClasses)} |");
            }

            report.AppendLine();
            report.AppendLine("## Зведення 2: Прямі бої Артефакт vs Артефакт (круговий турнір, р.3, г.2)");
            report.AppendLine("| Артефакт | Тір | 1v1 Танк | 1v1 Маг | 1v1 Дуелянт | 1v1 Усього | Мікс Танк | Мікс Маг | Мікс Усього |");
            report.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (ArtifactType art in directArtifacts)
            {
                report.AppendLine($"| **{Artifacts.Name(art)}** | {Artifacts.Tier(art)} | {FmtStat(rr1v1, art, HeroClass.Tank)} | {FmtStat(rr1v1, art, HeroClass.Mage)} | {FmtStat(rr1v1, art, HeroClass.Dd)} | {FmtStat(rr1v1, art, rrDuelClasses)} | {FmtStat(rrMix, art, HeroClass.Tank)} | {FmtStat(rrMix, art, HeroClass.Mage)} | {FmtStat(rrMix, art, rrMixClasses)} |");
            }

            CentralEmpire.WorldEpoch = 0;
            CentralEmpire.Conquests = 0;
            CentralEmpire.EpochByConquest = false;
            foreach (ArtifactPickup ap in UnityEngine.Object.FindObjectsByType<ArtifactPickup>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ap.gameObject);
            foreach (LightningStrike ls in UnityEngine.Object.FindObjectsByType<LightningStrike>(FindObjectsSortMode.None)) UnityEngine.Object.Destroy(ls.gameObject);

            string outFile = shardTotal > 1 ? $"artifact_balance_report_{shardIdx}of{shardTotal}.md" : "artifact_balance_report.md";
            string outPath = System.IO.Path.Combine(dir, outFile);
            System.IO.File.WriteAllText(outPath, report.ToString(), new UTF8Encoding(true));
            Debug.Log(report.ToString());
            Assert.Pass($"Done artifact balance probe ({jobs.Count} battles in {wallElapsed:0.1}s, batch {batchSize}), report at {outPath}");
        }
    }
}
