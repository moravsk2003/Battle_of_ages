using System;
using System.Collections;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using BattleOfAges.Combat;
using BattleOfAges.UI;

namespace BattleOfAges.PlayModeTests
{
    /// <summary>
    /// Balance tool (not a regular test), docs/GAME_DESIGN.md §8.1, §11.1. In real fights (BattleSim):
    /// 1. ranks: how many of a weaker rank it takes to beat one of a stronger one (no gear);
    /// 2. hero classes one on one: every class against every class (hero generals, sword I / archer bow I);
    /// 3. a hero of each class against every rank: the biggest pack it still beats.
    /// Writes balance_report.md to CAPTURE_DIR.
    /// </summary>
    [Explicit("Balance tool, run on demand")]
    public class BalanceProbe
    {
        private const float MaxSeconds = 600f;
        private const int MaxPack = 40;
        private const int MaxHorde = 300; // a hero against weak ranks
        private static readonly UnitRank[] Ranks = { UnitRank.Person, UnitRank.Warrior, UnitRank.Knight, UnitRank.General };
        private static readonly HeroClass[] Classes = { HeroClass.None, HeroClass.Tank, HeroClass.Archer, HeroClass.Mage, HeroClass.Dd };
        private readonly BattleSim sim = new BattleSim();
        private readonly StringBuilder report = new StringBuilder();
        private int heroLevel = 1;

        [UnityTest, Timeout(3600000)] // a long run of fights
        public IEnumerator PlayBalance()
        {
            LogAssert.ignoreFailingMessages = true;
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Directory.GetCurrentDirectory();
            Directory.CreateDirectory(dir);
            // BALANCE_GEAR=1: everyone in a weapon and armour of that level (default: no gear)
            int.TryParse(Environment.GetEnvironmentVariable("BALANCE_GEAR"), out int gearLevel);
            sim.GearLevel = gearLevel;
            Time.timeScale = 50f; // steps stay small: maximumDeltaTime
            Time.maximumDeltaTime = 0.1f;

            report.AppendLine("# Баланс: ранги й класи в бою\n");
            report.AppendLine($"Замах {GameBalance.MeleeWindup} с (лук {GameBalance.BowWindup}, маг {GameBalance.MageWindup}), " +
                              $"сповільнення {GameBalance.MeleeSlowSeconds} с, зупинка стрільців {GameBalance.RangedRootSeconds} с. " +
                              "Відкрите поле, усі можуть дістати ціль (без строю й тісноти). " +
                              (gearLevel > 0 ? $"Спорядження: у всіх меч (Лучник — лук) і броня рівня {gearLevel}.\n" : "Без спорядження (герої — меч I, Лучник — лук I).\n"));

            // 1. ranks ---------------------------------------------------------------------------------------------
            string gearNote = gearLevel > 0 ? $"спорядження {gearLevel}" : "без спорядження";
            report.AppendLine($"## 1. Скільки слабших перемагають одного сильнішого ({gearNote})\n");
            report.AppendLine("| Слабші | проти 1 | потрібно, шт | HP переможців лишилось | для порівняння: бойова вага (HP × шкода) |\n|---|---|---|---|---|");
            for (int s = 1; s < Ranks.Length; s++)
                for (int w = 0; w < s; w++)
                {
                    int need = -1; float left = 0f;
                    UnitRank weak = Ranks[w], strong = Ranks[s];
                    yield return Smallest(n => Fight(n, weak, 1, strong), (n, r) => { need = n; left = r.HpLeft[0]; });
                    float weight = (float)(UnitRanks.Health(Ranks[s]) * UnitRanks.Strength(Ranks[s])) /
                                   (UnitRanks.Health(Ranks[w]) * UnitRanks.Strength(Ranks[w]));
                    report.AppendLine($"| {HeroUI.RankName(Ranks[w])} | {HeroUI.RankName(Ranks[s])} | {(need > 0 ? need.ToString() : $"> {MaxPack}")} | {left * 100f:0}% | ×{weight:0.#} (Ланчестер √: {Mathf.Sqrt(weight):0.#}) |");
                }

            yield return DuelTable("2. Класи героїв 1 на 1 (герої-генерали)");
            yield return RanksTable($"3. Скількох юнітів кожного рангу ({gearNote}) перемагає герой-генерал");

            Time.timeScale = 1f;
            Time.maximumDeltaTime = 1f / 3f;
            File.WriteAllText(Path.Combine(dir, "balance_report.md"), report.ToString(), new UTF8Encoding(true));
        }

        /// <summary>The same with heroes of level 2, 5 and 10, points spent the usual way (BattleSim.Develop), skills used.</summary>
        [UnityTest, Timeout(7200000)] // three long runs of fights
        public IEnumerator PlayLevels()
        {
            LogAssert.ignoreFailingMessages = true;
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Directory.GetCurrentDirectory();
            Directory.CreateDirectory(dir);
            int.TryParse(Environment.GetEnvironmentVariable("BALANCE_GEAR"), out int gearLevel);
            sim.GearLevel = gearLevel;
            Time.timeScale = 50f;
            Time.maximumDeltaTime = 0.1f;
            report.AppendLine("# Баланс: герої різних рівнів з навиками\n");
            report.AppendLine("Очки: Танк — усе в HP, без класу — почергово, решта — у силу. Навики: Танк — Відхіл до краю, далі Регенерація; " +
                              "Лучник — Далекий постріл; Маг — Вогняне віяло; ДД — Ривок. Бот користується вміннями (Танк лікується нижче половини HP, " +
                              "Маг кидає віяло в ціль у дальності, ДД робить ривок до далекої цілі). " +
                              (gearLevel > 0 ? $"Спорядження: у всіх меч (Лучник — лук) і броня рівня {gearLevel}." : "Без спорядження.") + "\n");
            foreach (int level in new[] { 2, 5, 10 })
            {
                heroLevel = level;
                yield return DuelTable($"Рівень {level}: класи 1 на 1");
                yield return RanksTable($"Рівень {level}: скількох юнітів кожного рангу перемагає герой-генерал");
            }
            heroLevel = 1;
            Time.timeScale = 1f;
            Time.maximumDeltaTime = 1f / 3f;
            File.WriteAllText(Path.Combine(dir, "balance_levels.md"), report.ToString(), new UTF8Encoding(true));
        }

        /// <summary>Every class against every class, both ways round (heroes of heroLevel).</summary>
        private IEnumerator DuelTable(string title)
        {
            report.AppendLine($"\n## {title}\n");
            var header = new StringBuilder("| Рядок проти стовпця |");
            var line = new StringBuilder("|---|");
            foreach (HeroClass c in Classes) { header.Append($" {HeroClassRules.Name(c)} |"); line.Append("---|"); }
            report.AppendLine(header.ToString()).AppendLine(line.ToString());
            foreach (HeroClass a in Classes)
            {
                var row = new StringBuilder($"| **{HeroClassRules.Name(a)}** |");
                foreach (HeroClass b in Classes)
                {
                    if (a == b) { row.Append(" — |"); continue; }
                    // Both ways round: who moves first in a frame must not decide a close fight
                    BattleSim.Result first = default, second = default;
                    AddHero(0, a); AddHero(1, b);
                    yield return sim.Run(MaxSeconds, x => first = x);
                    AddHero(0, b); AddHero(1, a);
                    yield return sim.Run(MaxSeconds, x => second = x);
                    row.Append($" {Duel(first, 0, second, 1)} |");
                }
                report.AppendLine(row.ToString());
            }
            report.AppendLine("\nКожна пара грає двічі, помінявшись сторонами. ✅ N% — рядок переміг обидва рази (у середньому лишилось N% HP); " +
                              "❌ — програв обидва; ≈ — по-різному (дуже близький бій); 💀 — обидва загинули (обмін ударами); ⏱ — вийшов час.");
        }

        /// <summary>A hero of each class (of heroLevel) against packs of every rank: the biggest pack it beats.</summary>
        private IEnumerator RanksTable(string title)
        {
            report.AppendLine($"\n## {title}\n");
            var head3 = new StringBuilder("| Клас |");
            var line3 = new StringBuilder("|---|");
            foreach (UnitRank rank in Ranks) { head3.Append($" {HeroUI.RankName(rank)} |"); line3.Append("---|"); }
            report.AppendLine(head3.ToString()).AppendLine(line3.ToString());
            foreach (HeroClass c in Classes)
            {
                var row = new StringBuilder($"| {HeroClassRules.Name(c)} |");
                foreach (UnitRank rank in Ranks)
                {
                    HeroClass cls = c; UnitRank enemy = rank;
                    // The smallest pack that beats the hero; the hero beats one fewer
                    int beaten = -1;
                    yield return Smallest(k => HeroFight(cls, k, enemy), (k, r) => beaten = k, sideWins: 1, max: MaxHorde);
                    int best = beaten > 0 ? beaten - 1 : MaxHorde;
                    float left = 0f;
                    if (best > 0) { BattleSim.Result r = default; yield return HeroFight(cls, best, enemy, x => r = x); left = r.HpLeft[0]; }
                    row.Append(beaten > 0 ? $" {best} ({left * 100f:0}% HP) |" : $" ≥ {MaxHorde} |");
                }
                report.AppendLine(row.ToString());
            }
            report.AppendLine("\nN (M% HP) — герой перемагає N юнітів цього рангу, у нього лишається M% HP; N + 1 його вбивають.");
        }

        /// <summary>One cell of the duel table from the two fights (the row's hero was on side1, then on side2).</summary>
        private static string Duel(BattleSim.Result r1, int side1, BattleSim.Result r2, int side2)
        {
            string Mark(BattleSim.Result r, int side) =>
                r.Winner == side ? "✅" : r.Winner == 1 - side ? "❌" : r.Alive[0] == 0 && r.Alive[1] == 0 ? "💀" : "⏱";
            string m1 = Mark(r1, side1), m2 = Mark(r2, side2);
            if (m1 == "✅" && m2 == "✅") return $"✅ {(r1.HpLeft[side1] + r2.HpLeft[side2]) * 50f:0}%";
            if (m1 == m2) return m1;
            return $"≈ ({m1}/{m2})";
        }

        // ------------------------------------------------------------------ fights and the search

        /// <summary>n units of rank a (side 0) against m of rank b (side 1).</summary>
        private IEnumerator Fight(int n, UnitRank a, int m, UnitRank b, Action<BattleSim.Result> done = null)
        {
            for (int i = 0; i < n; i++) sim.Add(0, a);
            for (int i = 0; i < m; i++) sim.Add(1, b);
            BattleSim.Result r = default;
            yield return sim.Run(MaxSeconds, x => r = x);
            last = r;
            done?.Invoke(r);
        }

        /// <summary>A hero of the class (side 0) against n units of a rank (side 1).</summary>
        private IEnumerator HeroFight(HeroClass c, int n, UnitRank enemy, Action<BattleSim.Result> done = null)
        {
            AddHero(0, c);
            for (int i = 0; i < n; i++) sim.Add(1, enemy);
            BattleSim.Result r = default;
            yield return sim.Run(MaxSeconds, x => r = x);
            last = r;
            done?.Invoke(r);
        }

        private BattleSim.Result last;

        /// <summary>
        /// The smallest n (1..MaxPack) for which the fight is won by sideWins: doubling, then halving the gap
        /// (a few fights instead of one per n). Calls found(n, result of that fight), or nothing if none wins.
        /// </summary>
        private IEnumerator Smallest(Func<int, IEnumerator> fight, Action<int, BattleSim.Result> found, int sideWins = 0, int max = MaxPack)
        {
            int lo = 0, hi = 1;
            BattleSim.Result hiResult = default;
            while (true)
            {
                yield return fight(hi);
                if (last.Winner == sideWins) { hiResult = last; break; }
                lo = hi;
                if (hi >= max) yield break;
                hi = Mathf.Min(hi * 2, max);
            }
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                yield return fight(mid);
                if (last.Winner == sideWins) { hi = mid; hiResult = last; } else lo = mid;
            }
            found(hi, hiResult);
        }

        /// <summary>
        /// Multiclass balance at levels 1, 5 and 10: 6x6 multiclass duels, 6x4 multiclass vs base classes, and each
        /// multiclass against packs of every rank. Writes balance_multiclass.md to CAPTURE_DIR.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator PlayMulticlass()
        {
            LogAssert.ignoreFailingMessages = true;
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Directory.GetCurrentDirectory();
            Directory.CreateDirectory(dir);
            int gearLevel = 2;
            string gearEnv = Environment.GetEnvironmentVariable("BALANCE_GEAR");
            if (!string.IsNullOrEmpty(gearEnv)) int.TryParse(gearEnv, out gearLevel);
            int heroGear = 3;
            string heroGearEnv = Environment.GetEnvironmentVariable("BALANCE_HERO_GEAR");
            if (!string.IsNullOrEmpty(heroGearEnv)) int.TryParse(heroGearEnv, out heroGear);
            sim.GearLevel = gearLevel;
            sim.HeroGearLevel = heroGear;
            sim.EquipFullHeroKit = heroGear > 0;
            Time.timeScale = 50f;
            Time.maximumDeltaTime = 0.1f;

            HeroClass[] multis = HeroClassRules.Multiclasses;
            HeroClass[] bases = HeroClassRules.BaseClasses;

            report.Clear();
            report.AppendLine("# Баланс мультикласів: рівні 1, 5 і 10\n");
            report.AppendLine($"Спорядження героїв: повний комплект рівня {heroGear} (зброя, шолом, нагрудник, рукавиці, чоботи і щит де дозволено класом); не-герої (загони): зброя й нагрудник рівня {gearLevel}.\n");

            foreach (int level in new[] { 1, 5, 10 })
            {
                heroLevel = level;
                yield return DuelMatrix($"Рівень {level}: мультикласи 1 на 1 (6 × 6)", multis, multis);
                yield return DuelMatrix($"Рівень {level}: мультикласи проти базових класів (6 × 4)", multis, bases);
                yield return RanksTableFor($"Рівень {level}: скількох бійців кожного рангу перемагає мультиклас", multis,
                    new[] { UnitRank.Warrior, UnitRank.Knight, UnitRank.General }, maxPack: 80, maxSec: 180f);
                File.WriteAllText(Path.Combine(dir, "balance_multiclass.md"), report.ToString(), new UTF8Encoding(true));
            }

            heroLevel = 1;
            sim.HeroGearLevel = 0;
            sim.EquipFullHeroKit = false;
            Time.timeScale = 1f;
            Time.maximumDeltaTime = 1f / 3f;
            File.WriteAllText(Path.Combine(dir, "balance_multiclass.md"), report.ToString(), new UTF8Encoding(true));
        }

        private IEnumerator DuelMatrix(string title, HeroClass[] rowClasses, HeroClass[] colClasses)
        {
            report.AppendLine($"\n## {title}\n");
            var header = new StringBuilder("| Рядок проти стовпця |");
            var line = new StringBuilder("|---|");
            foreach (HeroClass c in colClasses) { header.Append($" {HeroClassRules.Name(c)} |"); line.Append("---|"); }
            if (rowClasses == colClasses) { header.Append(" Перемог |"); line.Append("---|"); }
            report.AppendLine(header.ToString()).AppendLine(line.ToString());
            foreach (HeroClass a in rowClasses)
            {
                var row = new StringBuilder($"| **{HeroClassRules.Name(a)}** |");
                float wins = 0f;
                int total = 0;
                foreach (HeroClass b in colClasses)
                {
                    if (a == b) { row.Append(" — |"); continue; }
                    total++;
                    BattleSim.Result first = default, second = default;
                    AddHero(0, a); AddHero(1, b);
                    yield return sim.Run(240f, x => first = x);
                    AddHero(0, b); AddHero(1, a);
                    yield return sim.Run(240f, x => second = x);
                    if (first.Winner == 0) wins += 0.5f;
                    if (second.Winner == 1) wins += 0.5f;
                    row.Append($" {Duel(first, 0, second, 1)} |");
                }
                if (rowClasses == colClasses) row.Append($" **{wins:0.#}/{total}** |");
                report.AppendLine(row.ToString());
            }
            report.AppendLine("\n✅ N% — рядок переміг обидва рази (середній залишок N% HP); ❌ — програв обидва; ≈ — 1:1; 💀 — взаємна смерть; ⏱ — тайм-аут.");
        }

        private IEnumerator RanksTableFor(string title, HeroClass[] list, UnitRank[] ranks, int maxPack = 80, float maxSec = 180f)
        {
            report.AppendLine($"\n## {title}\n");
            var head3 = new StringBuilder("| Клас |");
            var line3 = new StringBuilder("|---|");
            foreach (UnitRank rank in ranks) { head3.Append($" {HeroUI.RankName(rank)} |"); line3.Append("---|"); }
            report.AppendLine(head3.ToString()).AppendLine(line3.ToString());
            foreach (HeroClass c in list)
            {
                var row = new StringBuilder($"| **{HeroClassRules.Name(c)}** |");
                foreach (UnitRank rank in ranks)
                {
                    HeroClass cls = c; UnitRank enemy = rank;
                    int beaten = -1;
                    yield return Smallest(k => HeroFightTimed(cls, k, enemy, maxSec), (k, r) => beaten = k, sideWins: 1, max: maxPack);
                    int best = beaten > 0 ? beaten - 1 : maxPack;
                    float left = 0f;
                    if (best > 0) { BattleSim.Result r = default; yield return HeroFightTimed(cls, best, enemy, maxSec, x => r = x); left = r.HpLeft[0]; }
                    row.Append(beaten > 0 ? $" {best} ({left * 100f:0}% HP) |" : $" ≥ {maxPack} |");
                }
                report.AppendLine(row.ToString());
            }
        }

        private IEnumerator HeroFightTimed(HeroClass c, int n, UnitRank enemy, float maxSec, Action<BattleSim.Result> done = null)
        {
            AddHero(0, c);
            for (int i = 0; i < n; i++) sim.Add(1, enemy);
            BattleSim.Result r = default;
            yield return sim.Run(maxSec, x => r = x);
            last = r;
            done?.Invoke(r);
        }

        /// <summary>
        /// Demon (solo, 1000 HP / 100 str, sword/staff/bow) vs each base hero with Vampiric artifact + starting squad (+1 villager),
        /// on levels 1, 5 and 10 at starting gear (I) and mid-game gear (heroes III / units II). Writes balance_demon.md.
        /// </summary>
        [UnityTest, Timeout(3600000)]
        public IEnumerator PlayDemon()
        {
            LogAssert.ignoreFailingMessages = true;
            string dir = Environment.GetEnvironmentVariable("CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Directory.GetCurrentDirectory();
            Directory.CreateDirectory(dir);
            Time.timeScale = 50f;
            Time.maximumDeltaTime = 0.1f;

            report.Clear();
            report.AppendLine("# Баланс: Демон (соло) проти героя з Вампіризмом + стартовий загін (+1 селянин)\n");

            var presets = new (string label, int unitGear, int heroGear, bool fullKit)[]
            {
                ("Старт (спорядження I, щит I на героях)", 1, 1, true),
                ("Середина гри (герої повний комплект III, загони II)", 2, 3, true)
            };
            var demonWeapons = new (string label, Crafting.ItemType wep, bool kite)[]
            {
                ("Демон (меч + щит)", Crafting.ItemType.Sword, false),
                ("Демон (посох + щит)", Crafting.ItemType.Staff, true),
                ("Демон (лук + щит)", Crafting.ItemType.Bow, true)
            };

            foreach (var preset in presets)
            {
                sim.GearLevel = preset.unitGear;
                sim.HeroGearLevel = preset.heroGear;
                sim.EquipFullHeroKit = preset.fullKit;
                report.AppendLine($"\n## {preset.label}\n");

                foreach (int level in new[] { 1, 5, 10 })
                {
                    heroLevel = level;
                    report.AppendLine($"### Рівень {level}\n");
                    report.AppendLine("| Демон \\ Суперник (Вампіризм + старт. загін + 1 людина) | Вартовий | Лучник | Маг | Дуелянт |\n|---|---|---|---|---|");
                    foreach (var dw in demonWeapons)
                    {
                        var row = new StringBuilder($"| **{dw.label}** |");
                        foreach (HeroClass opp in HeroClassRules.BaseClasses)
                        {
                            int demonWins = 0, oppWins = 0;
                            float demonHpSum = 0f, oppHpSum = 0f;
                            int seeds = 3;
                            for (int s = 1; s <= seeds; s++)
                            {
                                var rng = new System.Random(100 * level + s * 17 + (int)opp);
                                var squad = AI.NpcKingdom.RandomStartSquad(rng);
                                squad.Add(UnitRank.Person); // +1 селянин
                                // Side 0 = Demon, Side 1 = Vampiric hero + squad
                                sim.Add(0, UnitRank.General, hero: true, HeroClass.Demon, kite: dw.kite, level: level, weaponOverride: dw.wep);
                                sim.Add(1, UnitRank.General, hero: true, opp, kite: HeroClassRules.IsRangedClass(opp), level: level, artifact: ArtifactType.Vampiric);
                                int warriors = 0;
                                foreach (UnitRank r in squad)
                                {
                                    bool isBow = r == UnitRank.Warrior && GameBalance.KingdomArcherEvery > 0 && ++warriors % GameBalance.KingdomArcherEvery == 0;
                                    sim.Add(1, r, hero: false, kite: isBow, weaponOverride: isBow ? Crafting.ItemType.Bow : (Crafting.ItemType?)null);
                                }
                                BattleSim.Result res = default;
                                yield return sim.Run(240f, x => res = x);
                                if (res.Winner == 0) { demonWins++; demonHpSum += res.HpLeft[0]; }
                                else if (res.Winner == 1) { oppWins++; oppHpSum += res.HpLeft[1]; }
                            }
                            string cell = demonWins == seeds ? $"✅ Демон ({demonHpSum / demonWins * 100f:0}% HP)"
                                        : oppWins == seeds ? $"❌ Суперник ({oppHpSum / oppWins * 100f:0}% HP)"
                                        : $"≈ {demonWins}:{oppWins}";
                            row.Append($" {cell} |");
                        }
                        report.AppendLine(row.ToString());
                    }
                    report.AppendLine();
                }
            }

            heroLevel = 1;
            sim.HeroGearLevel = 0;
            sim.EquipFullHeroKit = false;
            Time.timeScale = 1f;
            Time.maximumDeltaTime = 1f / 3f;
            File.WriteAllText(Path.Combine(dir, "balance_demon.md"), report.ToString(), new UTF8Encoding(true));
        }

        /// <summary>Hero general of the class; ranged classes kite, melee stand and fight.</summary>
        private void AddHero(int side, HeroClass c) =>
            sim.Add(side, UnitRank.General, hero: true, c, kite: HeroClassRules.IsRangedClass(c), level: heroLevel);
    }
}
