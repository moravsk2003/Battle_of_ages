using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;

namespace BattleOfAges.AI
{
    /// <summary>
    /// Units of one kind in an army that is only data (docs/GAME_DESIGN.md §6.2): how many, of what rank and gear, how whole;
    /// archers (a bow instead of sword and shield), or a hero of a class (one).
    /// </summary>
    [Serializable]
    public struct UnitGroup
    {
        public int Rank, Gear, Count;
        /// <summary>Share of their full health they have, 0..1.</summary>
        public float Health;
        public bool Archers, IsHero;
        /// <summary>A hero's class (HeroClass).</summary>
        public int HeroClass;

        public UnitGroup(UnitRank rank, int gear, int count, float health = 1f, bool archers = false)
        {
            Rank = (int)rank;
            Gear = gear;
            Count = count;
            Health = health;
            Archers = archers;
            IsHero = false;
            HeroClass = 0;
        }

        /// <summary>A hero of a class, as a kingdom crowns its king (NpcKingdom.Crown).</summary>
        public static UnitGroup Hero(UnitRank rank, int gear, Combat.HeroClass cls, float health = 1f) =>
            new UnitGroup(rank, gear, 1, health) { IsHero = true, HeroClass = (int)cls };
    }

    /// <summary>What a unit of a rank and gear level can do: the numbers a real unit of an NPC kingdom has with the same kit.</summary>
    public readonly struct UnitStats
    {
        public readonly float Health, Damage, Cooldown, Reduction, Range;
        /// <summary>Shoots (a bow, a mage's bolts): it strikes from behind the front, and before the sides meet.</summary>
        public readonly bool Ranged;
        /// <summary>A mage's bolts go through armour.</summary>
        public readonly bool PiercesArmour;
        /// <summary>A tank lets every 10th blow by: in a battle its health goes a ninth further.</summary>
        public readonly bool Tank;
        public float EffectiveHealth => Tank ? Health * 10f / 9f : Health;

        private UnitStats(float health, float damage, float cooldown, float reduction, float range, bool ranged = false, bool pierces = false, bool tank = false)
        {
            Tank = tank;
            Health = health;
            Damage = damage;
            Cooldown = cooldown;
            Reduction = reduction;
            Range = range;
            Ranged = ranged;
            PiercesArmour = pierces;
        }

        public float Dps => Damage / Mathf.Max(0.05f, Cooldown);

        /// <summary>
        /// Effective health and effective DPS of a unit in a mixed-squad fight (NpcKingdom.PowerOf, FarWorld.Power), accounting for
        /// armour reduction, tank's 10th-hit ignore & heal, ranged approach/uptime, mage homing bolts & AoE skills, and melee uptime.
        /// </summary>
        public static void EvaluateForPower(float currentHealth, float maxHealth, float reduction, int ignoreEveryNthHit,
                                            float rawDps, bool ranged, float range, bool piercesArmour, HeroClass cls,
                                            HeroSkills skills, out float ehp, out float edps)
        {
            float healShare = skills != null && skills.HealLevel > 0 ? skills.HealShare : 0f;
            int dashLevel = skills != null ? skills.DashLevel : 0;
            bool crit = skills != null && skills.CriticalHit;
            bool fireFan = skills != null && skills.FireFan;
            bool meteor = skills != null && skills.Meteor;
            bool longShot = skills != null && skills.LongShot;
            bool pierceArrow = skills != null && skills.PiercingArrow;
            EvaluateForPower(currentHealth, maxHealth, reduction, ignoreEveryNthHit, rawDps, ranged, range, piercesArmour, cls,
                             healShare, dashLevel, crit, fireFan, meteor, longShot, pierceArrow, out ehp, out edps);
        }

        private static void EvaluateForPower(float currentHealth, float maxHealth, float reduction, int ignoreEveryNthHit,
                                             float rawDps, bool ranged, float range, bool piercesArmour, HeroClass cls,
                                             float healShare, int dashLevel, bool crit, bool fireFan, bool meteor,
                                             bool longShot, bool pierceArrow, out float ehp, out float edps)
        {
            ehp = Mathf.Max(0f, currentHealth);
            if (ignoreEveryNthHit > 1) ehp *= ignoreEveryNthHit / (ignoreEveryNthHit - 1f);
            if (HeroClassRules.Has(cls, HeroClass.Tank))
            {
                ehp *= GameBalance.PowerTankHealthFactor;
                if (healShare > 0f) ehp += maxHealth * healShare;
            }
            float dr = Mathf.Clamp(reduction * GameBalance.PowerArmorWeight, 0f, GameBalance.MaxDamageReduction);
            ehp /= 1f - dr;

            edps = Mathf.Max(0f, rawDps);
            if (ranged)
            {
                if (cls == HeroClass.None)
                {
                    edps *= GameBalance.PowerBowDpsFactor;
                }
                else
                {
                    float reachBonus = 1f + GameBalance.PowerRangePerMetre * Mathf.Max(0f, range - ItemStatCalculator.BOW_RANGE);
                    edps *= GameBalance.PowerRangedDpsFactor * reachBonus;
                }
            }
            if (piercesArmour) edps *= GameBalance.PowerPiercingDpsFactor;
            if (HeroClassRules.HasSkillBranch(cls, HeroClass.Dd))
            {
                if (!ranged && HeroClassRules.Has(cls, HeroClass.Dd)) edps *= GameBalance.PowerDdDpsFactor;
                if (dashLevel > 0) edps *= 1f + 0.03f * dashLevel;
                if (crit) edps *= 1.05f;
            }
            if (HeroClassRules.Has(cls, HeroClass.Mage))
            {
                if (fireFan) edps *= 1f + GameBalance.PowerMageFanBonus;
                if (meteor) edps *= 1f + GameBalance.PowerMageMeteorBonus;
            }
            if (HeroClassRules.Has(cls, HeroClass.Archer))
            {
                if (longShot) edps *= 1.05f;
                if (pierceArrow) edps *= 1.08f;
            }
        }

        /// <summary>Hero level corresponding to cumulative XP (same curve as HeroProgress.AddXp; zero allocations).</summary>
        public static int HeroLevelFromXp(int totalXp)
        {
            int level = 1, xp = totalXp;
            while (xp >= HeroProgress.XpForLevelUp(level))
            {
                xp -= HeroProgress.XpForLevelUp(level);
                level++;
            }
            return level;
        }

        public void EvaluateForPower(HeroClass cls, float healthShare, out float ehp, out float edps) =>
            EvaluateForPower(cls, healthShare, 1, out ehp, out edps);

        /// <summary>Evaluates abstract UnitStats with optional hero level & standard HeroAutoPilot build (zero allocations).</summary>
        public void EvaluateForPower(HeroClass cls, float healthShare, int heroLevel, out float ehp, out float edps)
        {
            float hp = Health, dps = Dps, range = Range;
            float healShare = 0f;
            int dashLevel = 0;
            bool crit = false, fireFan = false, meteor = false, longShot = false, pierceArrow = false;
            int grown = Mathf.Max(0, heroLevel - 1);
            if (grown > 0 && cls != HeroClass.None)
            {
                // HeroProgress.ApplyStats + HeroAutoPilot.SpendPoints growth on top of level-1 General hero stats
                float baseHp0 = cls == HeroClass.Demon ? GameBalance.DemonBaseHealth : UnitRanks.Health(UnitRank.General, hero: true);
                float baseStr0 = cls == HeroClass.Demon ? GameBalance.DemonBaseStrength : UnitRanks.Strength(UnitRank.General, hero: true);
                bool pureTank = cls == HeroClass.Tank;
                bool tankHybrid = HeroClassRules.IsMulticlass(cls) && HeroClassRules.Has(cls, HeroClass.Tank);
                int hpPts = pureTank ? grown : tankHybrid ? grown / 2 : 0;
                int strPts = grown - hpPts;
                float addHp = grown * GameBalance.HeroHealthPerLevel + hpPts * GameBalance.HealthPerPoint;
                float addStr = grown * GameBalance.HeroStrengthPerLevel + strPts * GameBalance.StrengthPerPoint;
                hp *= (baseHp0 + addHp) / Mathf.Max(1f, baseHp0);
                dps *= (baseStr0 + addStr) / Mathf.Max(1f, baseStr0);
                int sp = grown;
                if (HeroClassRules.Has(cls, HeroClass.Mage) && sp > 0)
                {
                    if (sp >= 1) { fireFan = true; sp--; }
                    if (sp >= 1) { meteor = true; sp--; }
                }
                if (HeroClassRules.Has(cls, HeroClass.Archer) && sp >= GameBalance.LongShotCost)
                {
                    longShot = true; sp -= GameBalance.LongShotCost;
                    range *= 1f + GameBalance.LongShotRangeBonus;
                    if (sp >= 1) { pierceArrow = true; sp--; }
                }
                if (HeroClassRules.HasSkillBranch(cls, HeroClass.Dd) && sp > 0)
                {
                    dashLevel = Mathf.Min(sp, GameBalance.DashMaxLevel); sp -= dashLevel;
                    if (sp >= 1) { crit = true; sp--; }
                }
                if (HeroClassRules.Has(cls, HeroClass.Tank) && sp >= 3)
                {
                    int hl = Mathf.Clamp(sp - 2, 0, GameBalance.HealMaxLevel);
                    if (hl > 0) healShare = GameBalance.HealFirst + GameBalance.HealStep * (hl - 1);
                }
            }
            EvaluateForPower(hp * healthShare, hp, Reduction, Tank ? GameBalance.TankIgnoreEveryNthHit : 0,
                             dps, Ranged, range, PiercesArmour, cls,
                             healShare, dashLevel, crit, fireFan, meteor, longShot, pierceArrow, out ehp, out edps);
        }

        /// <summary>The kit of an NPC kingdom's unit: a person's axe; a soldier's sword, armour and shield of the gear level.</summary>
        public static Item[] Kit(UnitRank rank, int gear)
        {
            // By slot, as Equipment.LoadSlots reads it (in a row, the armour lay in the shield's slot and gave no health)
            var kit = new Item[6];
            void Put(Item item) => kit[(int)item.Slot] = item;
            if (rank == UnitRank.Person) { Put(new Item(ItemType.Axe, 1)); return kit; }
            Put(new Item(ItemType.Sword, gear));
            Put(new Item(ItemType.Armor, gear));
            Put(new Item(ItemType.Shield, gear));
            return kit;
        }

        /// <summary>The same kit for an archer: a bow of the sword's level (a melee weapon's, at least 1) instead, no shield (a bow takes both hands).</summary>
        public static Item[] ArcherKit(Item[] kit)
        {
            var archer = new Item[6];
            int level = 1;
            for (int i = 0; i < 6 && kit != null && i < kit.Length; i++)
            {
                Item item = kit[i];
                if (item.IsEmpty) continue;
                if (item.Slot == EquipSlot.Weapon) { level = Mathf.Max(1, item.Level); continue; }
                if (item.Slot == EquipSlot.Shield) continue;
                archer[(int)item.Slot] = item;
            }
            var bow = new Item(ItemType.Bow, level);
            archer[(int)bow.Slot] = bow;
            return archer;
        }

        /// <summary>The Central Empire's kit (§9.1.1): every piece, of the level its rank has.</summary>
        public static Item[] EmpireKit(UnitRank rank)
        {
            int level = rank == UnitRank.General ? GameBalance.EmpireHeroGear : rank == UnitRank.Person ? GameBalance.EmpirePersonGear : GameBalance.EmpireSoldierGear;
            var kit = new Item[6];
            foreach (ItemType type in new[] { ItemType.Sword, ItemType.Shield, ItemType.Helmet, ItemType.Armor, ItemType.Gloves, ItemType.Boots })
            {
                var item = new Item(type, level);
                kit[(int)item.Slot] = item;
            }
            return kit;
        }

        public static UnitStats Of(UnitRank rank, int gear) => Of(new UnitGroup(rank, gear, 1));

        /// <summary>
        /// A group's unit as the game makes it: its kit (a bow for archers; a king's sword turned into a bow or a staff by its
        /// class), a hero's doubled numbers and its class's rules (HeroClassRules: health, strength with a bow, speed of blows;
        /// a tank lets every 10th blow by, a mage's bolts pierce armour).
        /// </summary>
        public static UnitStats Of(UnitGroup g)
        {
            var rank = (UnitRank)g.Rank;
            var cls = g.IsHero ? (HeroClass)g.HeroClass : HeroClass.None;
            Item[] kit = Kit(g.IsHero && rank == UnitRank.Person ? UnitRank.Warrior : rank, g.Gear);
            if (g.Archers) kit = ArcherKit(kit);
            if (HeroClassRules.UsesBow(cls) || HeroClassRules.UsesStaff(cls))
            {
                // NpcKingdom.Crown: a bow or a staff of the sword's level in the sword's place
                int level = Mathf.Max(1, kit[(int)EquipSlot.Weapon].IsEmpty ? 1 : kit[(int)EquipSlot.Weapon].Level);
                kit[(int)EquipSlot.Weapon] = new Item(HeroClassRules.UsesBow(cls) ? ItemType.Bow : ItemType.Staff, level);
            }
            if (HeroClassRules.ForbidsShield(cls)) kit[(int)EquipSlot.Shield] = Item.None;
            bool bow = !kit[(int)EquipSlot.Weapon].IsEmpty && kit[(int)EquipSlot.Weapon].Type == ItemType.Bow;
            float health = cls == HeroClass.Demon ? GameBalance.DemonBaseHealth : UnitRanks.Health(rank, g.IsHero);
            float strength = cls == HeroClass.Demon ? GameBalance.DemonBaseStrength : UnitRanks.Strength(rank, g.IsHero);
            float damage = 1f, cooldown = GameBalance.UnitBaseCooldown, reduction = 0f, healthBonus = 0f;
            foreach (Item it in kit)
            {
                damage = Mathf.Max(damage, ItemStatCalculator.WeaponDamageMultiplier(it));
                cooldown *= ItemStatCalculator.CooldownMultiplier(it);
                reduction += ItemStatCalculator.DamageReduction(it);
                healthBonus += ItemStatCalculator.HealthBonus(it);
            }
            health = Mathf.Round(health * (1f + healthBonus) * HeroClassRules.HealthFactor(cls));
            strength *= HeroClassRules.StrengthFactor(cls, bow);
            cooldown *= HeroClassRules.CooldownFactor(cls, bow);
            bool usesStaff = HeroClassRules.UsesStaff(cls);
            bool ranged = bow || usesStaff;
            float range = 3f;
            if (g.IsHero && HeroClassRules.IsRanged(cls, bow))
            {
                float speedStr = usesStaff ? UnitRanks.Strength(rank, true) * GameBalance.MageBodyStrengthShare : strength;
                float speedHp = usesStaff ? UnitRanks.Health(rank, true) * GameBalance.MageBodyStrengthShare : UnitRanks.Health(rank, true);
                range = HeroClassRules.Range(CharacterSpeed.Of(CharacterSpeed.HeroModifier, speedStr, speedHp));
            }
            else if (bow) range = ItemStatCalculator.BOW_RANGE;
            // Archer+Mage fires 10 bolts at 20% = 200% damage per volley (and cooldown ×2)
            float volleyFactor = usesStaff ? HeroClassRules.BoltCount(cls) * GameBalance.MageBoltShare : 1f;
            return new UnitStats(health, Mathf.Max(1f, Mathf.Round(strength * damage * volleyFactor)), cooldown, Mathf.Min(reduction, ItemStatCalculator.MAX_DAMAGE_REDUCTION), range, ranged, usesStaff, HeroClassRules.Has(cls, HeroClass.Tank));
        }
    }

    /// <summary>
    /// A battle of two armies that are only data (§6.2), by Lanchester's law: each side deals its living units' damage per
    /// second to the other, through its armour; as many with swords as can reach fight (a front that widens with the root of
    /// the numbers, narrowed to the ways through when one side stands behind a town's wall), those who shoot all of them and
    /// already while the sides close in. A side may give up at a share of its losses (a raid's retreat). The coefficients are
    /// not guessed: AbstractBattleCalibration plays real battles and AbstractBattleFit fits them to those.
    /// </summary>
    public static class AbstractBattle
    {
        /// <summary>How the battle is fought: B behind a town's wall, the losses at which each side gives up (1: never).</summary>
        public struct Terms
        {
            public bool BWalled;
            public float RetreatA, RetreatB;
            public static Terms Open => new Terms { RetreatA = 1f, RetreatB = 1f };
        }

        public struct Outcome
        {
            /// <summary>0, 1, or -1: neither fell in the time.</summary>
            public int Winner;
            /// <summary>Share of each side's starting health lost.</summary>
            public float LossA, LossB;
            public float Seconds;
            /// <summary>The loser gave up before it was wiped out.</summary>
            public bool Retreated;
        }

        private sealed class Side
        {
            public List<UnitGroup> Groups;
            public float[] Pool;
            public float[] Unit;
            public float[] Dps;
            public float[] Reduction;
            public bool[] Ranged, Pierces;
            public float StartHealth;

            public float Health { get { float h = 0f; foreach (float p in Pool) h += p; return h; } }
            public float Units { get { float n = 0f; for (int i = 0; i < Pool.Length; i++) n += Pool[i] / Unit[i]; return n; } }
        }

        private static Side Make(List<UnitGroup> groups)
        {
            var s = new Side { Groups = groups, Pool = new float[groups.Count], Unit = new float[groups.Count], Dps = new float[groups.Count], Reduction = new float[groups.Count],
                               Ranged = new bool[groups.Count], Pierces = new bool[groups.Count] };
            for (int i = 0; i < groups.Count; i++)
            {
                UnitStats st = UnitStats.Of(groups[i]);
                s.Unit[i] = st.EffectiveHealth;
                s.Dps[i] = st.Dps * (groups[i].IsHero ? GameBalance.AbstractHeroSkillFactor : 1f); // its skills, on top
                s.Reduction[i] = st.Reduction;
                s.Ranged[i] = st.Ranged;
                s.Pierces[i] = st.PiercesArmour;
                s.Pool[i] = st.EffectiveHealth * groups[i].Count * groups[i].Health;
                s.StartHealth += s.Pool[i];
            }
            return s;
        }

        /// <summary>How many of a side of this many can strike at once, up against a side of that many (at a wall's ways: no more than they hold).</summary>
        public static float Engaged(float units, float enemies, bool walled = false)
        {
            if (units <= 0f) return 0f;
            float front = GameBalance.AbstractFrontBase + GameBalance.AbstractFrontPerRoot * Mathf.Sqrt(Mathf.Max(units, enemies));
            if (walled) front = Mathf.Min(front, GameBalance.AbstractGateFront);
            front = Mathf.Min(front, GameBalance.AbstractPerTarget * enemies); // a crowd around a few gets in its own way
            return Mathf.Min(units, front);
        }

        private static void Strike(Side from, Side to, float seconds, bool met, bool walled)
        {
            float enemies = to.Units;
            if (enemies <= 0f) return;
            // Swords: as many as reach, once the sides have met; shots: all of them, from the start
            float melee = 0f;
            for (int i = 0; i < from.Pool.Length; i++) if (!from.Ranged[i]) melee += from.Pool[i] / from.Unit[i];
            float meleeShare = met && melee > 0f ? Engaged(melee, enemies, walled) / melee : 0f;
            float dealt = 0f, piercing = 0f;
            for (int i = 0; i < from.Pool.Length; i++)
            {
                float d = (from.Pool[i] / from.Unit[i]) * from.Dps[i] * (from.Ranged[i] ? GameBalance.AbstractRangedShare : meleeShare);
                if (from.Pierces[i]) piercing += d; else dealt += d;
            }
            dealt *= GameBalance.AbstractDamageShare * seconds;
            piercing *= GameBalance.AbstractDamageShare * seconds;
            // It falls on the groups as they stand in the mass, each through its own armour (a mage's bolts through none)
            float total = to.Health;
            for (int i = 0; i < to.Pool.Length && total > 0f; i++)
                to.Pool[i] = Mathf.Max(0f, to.Pool[i] - (dealt * (1f - Mathf.Clamp01(to.Reduction[i] * GameBalance.AbstractArmourWeight)) + piercing) * (to.Pool[i] / total));
        }

        /// <summary>Fights it out on open ground to the end: no one is changed, the outcome is returned.</summary>
        public static Outcome Resolve(List<UnitGroup> a, List<UnitGroup> b, float maxSeconds = 600f) => Resolve(a, b, Terms.Open, maxSeconds);

        /// <summary>Fights it out on these terms: no one is changed, the outcome is returned. One step is half a second of the battle.</summary>
        public static Outcome Resolve(List<UnitGroup> a, List<UnitGroup> b, Terms terms, float maxSeconds = 600f)
        {
            Side sa = Make(a), sb = Make(b);
            float t = 0f;
            const float step = 0.5f;
            float retreatA = terms.RetreatA <= 0f ? 1f : terms.RetreatA, retreatB = terms.RetreatB <= 0f ? 1f : terms.RetreatB;
            bool gaveUpA = false, gaveUpB = false;
            // Death is a whole unit at a time: a side down to its last few (AbstractLastUnits) is gone
            float last = Mathf.Max(0.5f, GameBalance.AbstractLastUnits);
            while (t < maxSeconds && sa.Units > last && sb.Units > last)
            {
                bool met = t >= GameBalance.AbstractApproachSeconds; // the sides close in first: only shots till then
                var snapshot = (float[])sa.Pool.Clone();
                Strike(sb, sa, step, met, terms.BWalled);
                float[] after = sa.Pool;
                sa.Pool = snapshot; // both strike with what they had at the start of the step
                Strike(sa, sb, step, met, terms.BWalled);
                sa.Pool = after;
                t += step;
                gaveUpA = 1f - sa.Health / Mathf.Max(1f, sa.StartHealth) >= retreatA;
                gaveUpB = 1f - sb.Health / Mathf.Max(1f, sb.StartHealth) >= retreatB;
                if (gaveUpA || gaveUpB) break;
            }
            bool aGone = sa.Units <= last, bGone = sb.Units <= last;
            bool aDown = aGone || gaveUpA, bDown = bGone || gaveUpB;
            return new Outcome
            {
                Winner = aDown && !bDown ? 1 : bDown && !aDown ? 0 : -1,
                LossA = aGone ? 1f : 1f - sa.Health / Mathf.Max(1f, sa.StartHealth),
                LossB = bGone ? 1f : 1f - sb.Health / Mathf.Max(1f, sb.StartHealth),
                Seconds = t,
                Retreated = (gaveUpA && !aGone) || (gaveUpB && !bGone)
            };
        }

        /// <summary>
        /// A group list from text as the calibration writes it: "Warrior.1x20+Knight.1x5" (rank.gear x count); "@bow" after a
        /// group makes them archers, "#Tank" (a HeroClass) a hero of that class: "Warrior.1x10@bow+General.2x1#Mage".
        /// </summary>
        public static List<UnitGroup> Parse(string text)
        {
            var list = new List<UnitGroup>();
            foreach (string whole in text.Split('+'))
            {
                string part = whole;
                bool archers = part.EndsWith("@bow");
                if (archers) part = part.Substring(0, part.Length - 4);
                string hero = null;
                int hash = part.IndexOf('#');
                if (hash >= 0) { hero = part.Substring(hash + 1); part = part.Substring(0, hash); }
                string[] rankRest = part.Split('.');
                string[] gearCount = rankRest[1].Split('x');
                var rank = (UnitRank)Enum.Parse(typeof(UnitRank), rankRest[0]);
                int gear = int.Parse(gearCount[0]), count = int.Parse(gearCount[1]);
                if (hero != null) list.Add(UnitGroup.Hero(rank, gear, (HeroClass)Enum.Parse(typeof(HeroClass), hero)));
                else list.Add(new UnitGroup(rank, gear, count, 1f, archers));
            }
            return list;
        }
    }
}
