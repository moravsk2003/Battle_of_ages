using UnityEngine;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// Hero classes (docs/GAME_DESIGN.md §8.1); only heroes have a class.
    /// The 6 multiclass combinations (ArtifactType.Multiclass) are appended at the end so saves and network keep existing numbers.
    /// </summary>
    public enum HeroClass
    {
        None, Tank, Archer, Mage, Dd,
        TankDd, TankArcher, TankMage, ArcherDd, MageDd, ArcherMage,
        Demon
    }

    /// <summary>The class rules as plain numbers (Equipment asks a hero for them through IStatModifier).</summary>
    public static class HeroClassRules
    {
        public static readonly HeroClass[] BaseClasses = { HeroClass.Tank, HeroClass.Archer, HeroClass.Mage, HeroClass.Dd };
        public static readonly HeroClass[] Multiclasses =
        {
            HeroClass.TankDd, HeroClass.TankArcher, HeroClass.TankMage,
            HeroClass.ArcherDd, HeroClass.MageDd, HeroClass.ArcherMage
        };

        /// <summary>True for the 6 two-class combinations unlocked by ArtifactType.Multiclass.</summary>
        public static bool IsMulticlass(HeroClass c) => c >= HeroClass.TankDd && c <= HeroClass.ArcherMage;

        /// <summary>True for special fixed classes granted by world-changing artifacts (e.g. Demon).</summary>
        public static bool IsSpecial(HeroClass c) => c == HeroClass.Demon;

        /// <summary>True when c has the skill branch of baseClass (Demon shares Duelist's Dash &amp; Critical Hit skills without its passives).</summary>
        public static bool HasSkillBranch(HeroClass c, HeroClass baseClass) =>
            Has(c, baseClass) || (c == HeroClass.Demon && baseClass == HeroClass.Dd);

        /// <summary>True when c is this base class or a multiclass containing it.</summary>
        public static bool Has(HeroClass c, HeroClass baseClass)
        {
            if (baseClass == HeroClass.None || c == HeroClass.None) return false;
            if (c == baseClass) return true;
            Parts(c, out HeroClass a, out HeroClass b);
            return a == baseClass || b == baseClass;
        }

        /// <summary>Splits a multiclass into its two base classes in canonical order (Tank, Archer, Mage, Dd); a single class returns (c, None).</summary>
        public static void Parts(HeroClass c, out HeroClass first, out HeroClass second)
        {
            switch (c)
            {
                case HeroClass.TankDd: first = HeroClass.Tank; second = HeroClass.Dd; return;
                case HeroClass.TankArcher: first = HeroClass.Tank; second = HeroClass.Archer; return;
                case HeroClass.TankMage: first = HeroClass.Tank; second = HeroClass.Mage; return;
                case HeroClass.ArcherDd: first = HeroClass.Archer; second = HeroClass.Dd; return;
                case HeroClass.MageDd: first = HeroClass.Mage; second = HeroClass.Dd; return;
                case HeroClass.ArcherMage: first = HeroClass.Archer; second = HeroClass.Mage; return;
                default: first = c; second = HeroClass.None; return;
            }
        }

        /// <summary>Combines two distinct base classes into their canonical multiclass (HeroClass.None if invalid).</summary>
        public static HeroClass Combine(HeroClass a, HeroClass b)
        {
            if (a == b || a == HeroClass.None || b == HeroClass.None || IsMulticlass(a) || IsMulticlass(b) || IsSpecial(a) || IsSpecial(b)) return HeroClass.None;
            if ((int)a > (int)b) { HeroClass t = a; a = b; b = t; }
            if (a == HeroClass.Tank && b == HeroClass.Dd) return HeroClass.TankDd;
            if (a == HeroClass.Tank && b == HeroClass.Archer) return HeroClass.TankArcher;
            if (a == HeroClass.Tank && b == HeroClass.Mage) return HeroClass.TankMage;
            if (a == HeroClass.Archer && b == HeroClass.Dd) return HeroClass.ArcherDd;
            if (a == HeroClass.Mage && b == HeroClass.Dd) return HeroClass.MageDd;
            if (a == HeroClass.Archer && b == HeroClass.Mage) return HeroClass.ArcherMage;
            return HeroClass.None;
        }

        /// <summary>Casts homing bolts with a staff (cannot attack without a staff; runs on 70% body): Mage and all Mage multiclasses.</summary>
        public static bool UsesStaff(HeroClass c) => Has(c, HeroClass.Mage);

        /// <summary>Bow-wielding archer classes (Archer, Tank+Archer, Archer+DD; Archer+Mage uses a staff instead).</summary>
        public static bool UsesBow(HeroClass c) => Has(c, HeroClass.Archer) && !UsesStaff(c);

        /// <summary>Primary class weapon is ranged (bow or staff) — sets the SwordX5 artifact form and multiplier.</summary>
        public static bool IsRangedClass(HeroClass c) => UsesStaff(c) || UsesBow(c);

        /// <summary>Homing bolts fired per staff attack: 5 for Mage / Tank+Mage / Mage+DD / Demon, 10 for Archer+Mage, 0 otherwise.</summary>
        public static int BoltCount(HeroClass c) =>
            c == HeroClass.ArcherMage ? GameBalance.ArcherMageBolts
            : UsesStaff(c) || c == HeroClass.Demon ? GameBalance.MageBolts
            : 0;

        /// <summary>Archer + DD shoots a bow with melee wind-up and post-hit slow (instead of bow draw and root).</summary>
        public static bool UsesMeleeTimingOnBow(HeroClass c) => c == HeroClass.ArcherDd;

        /// <summary>Tank +40% HP (700 HP on hero general), Archer −20% HP; Tank+Archer nets +20% HP.</summary>
        public static float HealthFactor(HeroClass c)
        {
            float f = 1f;
            if (Has(c, HeroClass.Tank)) f += GameBalance.TankHealthBonus;
            if (Has(c, HeroClass.Archer)) f -= GameBalance.ArcherHealthPenalty;
            return f;
        }

        /// <summary>The archer's strength is doubled while a bow is in hand (more damage, and faster through sqrt).</summary>
        public static float StrengthFactor(HeroClass c, bool bow) => UsesBow(c) && bow ? 2f : 1f;

        /// <summary>
        /// Attack cooldown multiplier: DD ×0.5; bow-archer without a bow ×2 (so Archer+DD with a bow is ×0.5 = sword pace,
        /// and without a bow ×1 = normal sword pace); Archer+Mage ×2 (fires 10 bolts per volley).
        /// </summary>
        public static float CooldownFactor(HeroClass c, bool bow)
        {
            if (c == HeroClass.ArcherMage) return GameBalance.ArcherMageCooldownFactor;
            float f = 1f;
            if (Has(c, HeroClass.Dd)) f *= 0.5f;
            if (UsesBow(c) && !bow) f *= 2f;
            return f;
        }

        /// <summary>Shoots from afar: a bow-archer with a bow, and any mage.</summary>
        public static bool IsRanged(HeroClass c, bool bow) => UsesStaff(c) || (UsesBow(c) && bow);

        /// <summary>Range of a ranged class: the distance it runs in 3 s, never less than a plain bow (12 m).</summary>
        public static float Range(float runSpeed, float bonus = 0f) =>
            Mathf.Max(GameBalance.MinClassRange, runSpeed * GameBalance.ClassRangeRunSeconds) * (1f + bonus);

        /// <summary>The tank (and Tank multiclasses) ignores every 10th hit (a counter, no chance).</summary>
        public static int IgnoredHitEvery(HeroClass c) => Has(c, HeroClass.Tank) ? GameBalance.TankIgnoreEveryNthHit : 0;

        /// <summary>The duelist (and all DD multiclasses) and Warden+Archer cannot wear a shield.</summary>
        public static bool ForbidsShield(HeroClass c) => Has(c, HeroClass.Dd) || c == HeroClass.TankArcher;

        /// <summary>What the class does, in a line or two (the class picker's tooltip; docs/GAME_DESIGN.md §8.1).</summary>
        public static string Description(HeroClass c)
        {
            if (UI.Loc.En)
            {
                switch (c)
                {
                    case HeroClass.Tank: return "+40% HP; ignores every 10th hit. Skills: Regeneration, Instant Heal.";
                    case HeroClass.Archer: return "−20% HP; with a bow ×2 strength (damage & run speed), range from speed (min 12 m); attacks twice as slowly without a bow. Skills: Long Shot, Piercing Arrow.";
                    case HeroClass.Mage: return "With a staff: 5 homing bolts at 20% damage each, pierces armor, never misses; cannot attack without a staff. Skills: Fire Fan, Meteor.";
                    case HeroClass.Dd: return "Attacks twice as fast; cannot wear a shield. Skills: Dash, Critical Hit.";
                    case HeroClass.TankDd: return "+40% HP; ignores every 10th hit; attacks twice as fast; cannot wear a shield. Skills: Regeneration, Instant Heal, Dash, Critical Hit.";
                    case HeroClass.TankArcher: return "+20% HP (+40%/−20%); ignores every 10th hit; bow ×2 strength & range from speed; attacks twice as slowly without a bow; cannot wear a shield. Skills: Regeneration, Instant Heal, Long Shot, Piercing Arrow.";
                    case HeroClass.TankMage: return "+40% HP; ignores every 10th hit; with a staff: 5 homing bolts through armor (cannot attack without a staff). Skills: Regeneration, Instant Heal, Fire Fan, Meteor.";
                    case HeroClass.ArcherDd: return "−20% HP; cannot wear a shield; with a bow ×2 strength, sword-speed firing & melee swing timing (no root); normal speed with a sword. Skills: Long Shot, Piercing Arrow, Dash, Critical Hit.";
                    case HeroClass.MageDd: return "Attacks twice as fast; cannot wear a shield; with a staff: 5 homing bolts through armor (cannot attack without a staff). Skills: Fire Fan, Meteor, Dash, Critical Hit.";
                    case HeroClass.ArcherMage: return "−20% HP; with a staff: 10 homing bolts (200% damage) through armor, attacks twice as slowly (cannot attack without a staff). Skills: Long Shot, Piercing Arrow (×2 volley), Fire Fan, Meteor.";
                    case HeroClass.Demon: return "Fixed class (Demon artifact): 1000 HP, 100 strength; can use every weapon (staff fires 5 homing bolts) & shield; no units or settlement; at war with everyone. Skills: Dash, Critical Hit.";
                    default: return "";
                }
            }
            switch (c)
            {
                case HeroClass.Tank: return "+40% HP; кожен 10-й удар по ньому не проходить. Навики: регенерація, миттєвий відхіл.";
                case HeroClass.Archer: return "−20% HP; з луком сила ×2 (шкода і біг), дальність від швидкості, не менше 12 м; без лука б'є вдвічі повільніше. Навики: далекий постріл, пробивна стріла.";
                case HeroClass.Mage: return "З посохом: 5 самонавідних куль по 20% шкоди, крізь броню, без промахів; без посоха не атакує. Навики: вогняне віяло, метеор.";
                case HeroClass.Dd: return "Б'є вдвічі частіше; не носить щита. Навики: ривок, критичний удар.";
                case HeroClass.TankDd: return "+40% HP; кожен 10-й удар не проходить; б'є вдвічі частіше; не носить щита. Навики: регенерація, відхіл, ривок, критичний удар.";
                case HeroClass.TankArcher: return "+20% HP (+40%/−20%); кожен 10-й удар не проходить; з луком сила ×2 і дальність від швидкості; без лука б'є вдвічі повільніше; не носить щита. Навики: регенерація, відхіл, далекий постріл, пробивна стріла.";
                case HeroClass.TankMage: return "+40% HP; кожен 10-й удар не проходить; з посохом 5 самонавідних куль крізь броню (без посоха не атакує). Навики: регенерація, відхіл, вогняне віяло, метеор.";
                case HeroClass.ArcherDd: return "−20% HP; не носить щита; з луком сила ×2, швидкість стрільби й затримки як у меча (без зупинки); з мечем звичайна швидкість. Навики: далекий постріл, пробивна стріла, ривок, критичний удар.";
                case HeroClass.MageDd: return "Б'є вдвічі частіше; не носить щита; з посохом 5 самонавідних куль крізь броню (без посоха не атакує). Навики: вогняне віяло, метеор, ривок, критичний удар.";
                case HeroClass.ArcherMage: return "−20% HP; з посохом 10 самонавідних куль (200% шкоди) крізь броню, але б'є вдвічі повільніше (без посоха не атакує). Навики: далекий постріл, пробивна стріла (×2 залп), вогняне віяло, метеор.";
                case HeroClass.Demon: return "Фіксований клас (артефакт Демон): 1000 HP, 100 сили; будь-яка зброя (посох пускає 5 самонавідних куль) і щит; без юнітів і стоянки; воює з усіма. Навики: ривок, критичний удар.";
                default: return "";
            }
        }

        public static string Name(HeroClass c)
        {
            if (IsMulticlass(c))
            {
                Parts(c, out HeroClass a, out HeroClass b);
                return Name(a) + " + " + Name(b);
            }
            switch (c)
            {
                case HeroClass.Tank: return UI.Loc.Pick("Вартовий", "Warden");
                case HeroClass.Archer: return UI.Loc.Pick("Лучник", "Archer");
                case HeroClass.Mage: return UI.Loc.Pick("Маг", "Mage");
                case HeroClass.Dd: return UI.Loc.Pick("Дуелянт", "Duelist");
                case HeroClass.Demon: return UI.Loc.Pick("Демон", "Demon");
                default: return UI.Loc.Pick("без класу", "No Class");
            }
        }
    }

    /// <summary>Something on a unit that changes what its gear gives (a hero's class).</summary>
    public interface IStatModifier
    {
        float HealthFactor { get; }
        float StrengthFactor(bool bow);
        float CooldownFactor(bool bow);
        /// <summary>Range for this strength (the run speed follows the strength), or the given range unchanged.</summary>
        float Range(float range, bool bow, float strength);
        /// <summary>The weapon multiplier (an artifact sword takes the weapon slot).</summary>
        float WeaponMultiplier(float worn);
        /// <summary>The share of a hit armour stops (artifact armour takes the armour slot).</summary>
        float DamageReduction(float worn);
        /// <summary>The strength the run speed follows (normally the strength itself).</summary>
        float SpeedStrength(float strength);
        /// <summary>The HP the run speed follows (normally the body's HP itself).</summary>
        float SpeedHealth(float health);
        /// <summary>Attacks with bolts, and only with a staff in hand (the mage and mage multiclasses).</summary>
        bool CastsWithStaff { get; }
        /// <summary>Number of homing bolts per staff volley (0 if not a caster; 5 for mage, 10 for Archer+Mage).</summary>
        int BoltCount { get; }
        /// <summary>Archer + DD shoots a bow with sword wind-up and slow instead of bow draw and root.</summary>
        bool UsesMeleeTimingOnBow { get; }
        /// <summary>Cannot wear a shield in the shield slot (the duelist, DD multiclasses, Warden+Archer).</summary>
        bool ForbidsShield { get; }
    }
}
