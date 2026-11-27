using UnityEngine;
using BattleOfAges.RTS;

namespace BattleOfAges.Combat
{
    /// <summary>An active class skill in a hero's bar (up to 4 with ArtifactType.Multiclass: Q, R, 3, 4).</summary>
    public enum ActiveSkillKind { None, Heal, PiercingArrow, FireFan, Meteor, Dash, CriticalHit }

    /// <summary>
    /// The class skills of a hero (docs/GAME_DESIGN.md §8.1), learnt with skill points. Each class has two skills in a
    /// branch: the second can be learnt only after the first. A multiclass hero has both branches of its two classes.
    /// tank - 1. Regeneration (passive; start: +1% max and +2% current HP per game hour, each further point +1% max or
    ///           +2% current); 2. Instant heal (5% of max HP, +4% per point up to 25%; every 12 minutes) - after the
    ///           start of Regeneration and at least one point in one of its branches;
    /// archer - 1. Long shot (passive, 2 points: +5% range); 2. Piercing arrow (the next shot hits for 200% and goes on
    ///           through: 100% to the enemy behind, 50% to the next — or ×2 bolt volley for Archer+Mage; every 100 s);
    /// mage - 1. Fire fan (a 60° cone, 60% of the mage's damage to each target falling to half at the edge, through
    ///           armour; every 10 s); 2. Meteor (falls on the nearest enemy in range after 1 s, 5x the mage's damage to
    ///           everyone within 2.5 m, through armour; every 20 s). Both are cast like an attack: a wind-up before, standing after;
    /// DD - 1. Dash (1 s of x2 run speed, +1 per point up to x5; every 20 s); 2. Critical hit (the next hit deals
    ///           double damage; every 40 s).
    /// Active skills sit in fixed slots Q, R, 3, 4 in canonical class order (Tank, Archer, Mage, DD).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HeroSkills : MonoBehaviour
    {
        public const int MaxActiveSlots = 4;

        [SerializeField] private bool regenStart;
        [SerializeField] private int regenMaxPoints, regenCurrentPoints;
        [SerializeField] private int healLevel;     // 0..6
        [SerializeField] private bool longShot;
        [SerializeField] private bool piercingArrow;
        [SerializeField] private bool fireFan;
        [SerializeField] private bool meteor;
        [SerializeField] private int dashLevel;     // 0..4: x2..x5
        [SerializeField] private bool criticalHit;
        private readonly float[] readyAt = new float[7]; // Time.time when each ActiveSkillKind can be used again

        public bool RegenStart => regenStart;
        public int RegenMaxPoints => regenMaxPoints;
        public int RegenCurrentPoints => regenCurrentPoints;
        public int HealLevel => healLevel;
        public bool LongShot => longShot;
        public bool PiercingArrow => piercingArrow;
        public bool FireFan => fireFan;
        public bool Meteor => meteor;
        public int DashLevel => dashLevel;
        public bool CriticalHit => criticalHit;

        private HeroProgress hero;
        private HeroProgress Hero => hero != null ? hero : hero = GetComponent<HeroProgress>();
        public HeroClass Class => Hero != null ? Hero.Class : HeroClass.None;
        private CombatUnit combat;
        private CombatUnit Combat => combat != null ? combat : combat = GetComponent<CombatUnit>();

        // ------------------------------------------------------------------ learning

        /// <summary>The tank's Instant heal needs the start of Regeneration and a point in one of its branches.</summary>
        public bool CanLearnHeal => regenStart && regenMaxPoints + regenCurrentPoints > 0;

        /// <summary>A skill by its name (Net.HeroCommand): "RegenStart", "Heal", "LongShot", ... as the Learn methods are called.</summary>
        public bool Learn(string skill)
        {
            switch (skill)
            {
                case "RegenStart": return LearnRegenStart();
                case "RegenMax": return LearnRegenMax();
                case "RegenCurrent": return LearnRegenCurrent();
                case "Heal": return LearnHeal();
                case "LongShot": return LearnLongShot();
                case "Pierce": return LearnPierce();
                case "FireFan": return LearnFireFan();
                case "Meteor": return LearnMeteor();
                case "Dash": return LearnDash();
                case "CriticalHit": return LearnCriticalHit();
                default: return false;
            }
        }

        public bool LearnRegenStart() => HeroClassRules.Has(Class, HeroClass.Tank) && !regenStart && Pay(1) && Set(() => regenStart = true);
        public bool LearnRegenMax() => HeroClassRules.Has(Class, HeroClass.Tank) && regenStart && Pay(1) && Set(() => regenMaxPoints++);
        public bool LearnRegenCurrent() => HeroClassRules.Has(Class, HeroClass.Tank) && regenStart && Pay(1) && Set(() => regenCurrentPoints++);
        public bool LearnHeal() => HeroClassRules.Has(Class, HeroClass.Tank) && CanLearnHeal && healLevel < GameBalance.HealMaxLevel && Pay(1) && Set(() => healLevel++);
        public bool LearnLongShot() => HeroClassRules.Has(Class, HeroClass.Archer) && !longShot && Pay(GameBalance.LongShotCost) && Set(() => longShot = true);
        public bool LearnPierce() => HeroClassRules.Has(Class, HeroClass.Archer) && longShot && !piercingArrow && Pay(1) && Set(() => piercingArrow = true);
        public bool LearnFireFan() => HeroClassRules.Has(Class, HeroClass.Mage) && !fireFan && Pay(1) && Set(() => fireFan = true);
        public bool LearnMeteor() => HeroClassRules.Has(Class, HeroClass.Mage) && fireFan && !meteor && Pay(1) && Set(() => meteor = true);
        public bool LearnDash() => HeroClassRules.HasSkillBranch(Class, HeroClass.Dd) && dashLevel < GameBalance.DashMaxLevel && Pay(1) && Set(() => dashLevel++);
        public bool LearnCriticalHit() => HeroClassRules.HasSkillBranch(Class, HeroClass.Dd) && dashLevel > 0 && !criticalHit && Pay(1) && Set(() => criticalHit = true);

        private bool Pay(int points) => Hero != null && Hero.TakeSkillPoints(points);
        private bool Set(System.Action change)
        {
            change();
            ApplyPassives();
            if (Combat == null || Combat.Team == UnitSpatialGrid.TeamPlayer) UI.UiSound.Play(UI.UiSound.Kind.Success);
            return true;
        }

        // ------------------------------------------------------------------ passives

        /// <summary>Extra regeneration per game hour: shares of max and of current HP.</summary>
        public float RegenMaxShare => regenStart ? GameBalance.RegenStepMax * (1 + regenMaxPoints) : 0f;
        public float RegenCurrentShare => regenStart ? GameBalance.RegenStepCurrent * (1 + regenCurrentPoints) : 0f;
        public float HealShare => healLevel <= 0 ? 0f : GameBalance.HealFirst + GameBalance.HealStep * (healLevel - 1);
        public float DashFactor => dashLevel <= 0 ? 1f : 1f + dashLevel;

        public void ApplyPassives()
        {
            HealthComponent health = GetComponent<HealthComponent>();
            if (health != null) { health.RegenMaxPerHour = RegenMaxShare; health.RegenCurrentPerHour = RegenCurrentShare; }
            if (Combat != null)
            {
            }
            if (Hero != null)
            {
                Hero.RangeBonus = longShot ? GameBalance.LongShotRangeBonus : 0f;
                Hero.ApplyStats(); // range follows
            }
        }

        // ------------------------------------------------------------------ the active skills (Q, R, 3, 4)

        /// <summary>The active skill assigned to this slot (0: Q, 1: R, 2: 3, 3: 4) for the hero's class, whether learned yet or not.</summary>
        public ActiveSkillKind SlotKind(int slot)
        {
            if (slot < 0 || slot >= MaxActiveSlots) return ActiveSkillKind.None;
            if (Class == HeroClass.Demon)
                return slot == 0 ? ActiveSkillKind.Dash : slot == 1 ? ActiveSkillKind.CriticalHit : ActiveSkillKind.None;
            int idx = 0;
            HeroClassRules.Parts(Class, out HeroClass first, out HeroClass second);
            for (int p = 0; p < 2; p++)
            {
                HeroClass part = p == 0 ? first : second;
                switch (part)
                {
                    case HeroClass.Tank:
                        if (idx++ == slot) return ActiveSkillKind.Heal;
                        break;
                    case HeroClass.Archer:
                        if (idx++ == slot) return ActiveSkillKind.PiercingArrow;
                        break;
                    case HeroClass.Mage:
                        if (idx++ == slot) return ActiveSkillKind.FireFan;
                        if (idx++ == slot) return ActiveSkillKind.Meteor;
                        break;
                    case HeroClass.Dd:
                        if (idx++ == slot) return ActiveSkillKind.Dash;
                        if (idx++ == slot) return ActiveSkillKind.CriticalHit;
                        break;
                }
            }
            return ActiveSkillKind.None;
        }

        /// <summary>The slot index (0..3) of this active skill for the hero's class, or -1 if this class does not have it.</summary>
        public int SlotOf(ActiveSkillKind kind)
        {
            if (kind == ActiveSkillKind.None) return -1;
            for (int i = 0; i < MaxActiveSlots; i++) if (SlotKind(i) == kind) return i;
            return -1;
        }

        /// <summary>True when this active skill has been learnt.</summary>
        public bool IsLearned(ActiveSkillKind kind)
        {
            switch (kind)
            {
                case ActiveSkillKind.Heal: return healLevel > 0;
                case ActiveSkillKind.PiercingArrow: return piercingArrow;
                case ActiveSkillKind.FireFan: return fireFan;
                case ActiveSkillKind.Meteor: return meteor;
                case ActiveSkillKind.Dash: return dashLevel > 0;
                case ActiveSkillKind.CriticalHit: return criticalHit;
                default: return false;
            }
        }

        /// <summary>The learnt active skill in this slot (0..3), or None.</summary>
        public ActiveSkillKind ActiveKind(int slot)
        {
            ActiveSkillKind kind = SlotKind(slot);
            return IsLearned(kind) ? kind : ActiveSkillKind.None;
        }

        /// <summary>Has a learnt active skill in the slot (0: Q, 1: R, 2: 3, 3: 4).</summary>
        public bool HasActiveIn(int slot) => ActiveKind(slot) != ActiveSkillKind.None;

        public bool HasActive
        {
            get
            {
                for (int i = 0; i < MaxActiveSlots; i++) if (HasActiveIn(i)) return true;
                return false;
            }
        }

        public float CooldownLeft => CooldownLeftIn(0);
        public float CooldownLeftIn(int slot) => CooldownLeftOf(ActiveKind(slot));
        public float CooldownLeftOf(ActiveSkillKind kind) => kind == ActiveSkillKind.None ? 0f : Mathf.Max(0f, readyAt[(int)kind] - Time.time);

        /// <summary>The full recharge of the skill in the slot (the HUD's cooldown ring), 0 without one.</summary>
        public float CooldownOf(int slot)
        {
            switch (ActiveKind(slot))
            {
                case ActiveSkillKind.Heal: return GameBalance.HealCooldown;
                case ActiveSkillKind.FireFan: return GameBalance.FireFanCooldown;
                case ActiveSkillKind.Meteor: return GameBalance.MeteorCooldown;
                case ActiveSkillKind.PiercingArrow: return GameBalance.PierceCooldown;
                case ActiveSkillKind.Dash: return GameBalance.DashCooldown;
                case ActiveSkillKind.CriticalHit: return GameBalance.CritCooldown;
                default: return 0f;
            }
        }

        /// <summary>The name of the skill in the slot (0: Q, 1: R, 2: 3, 3: 4), or null.</summary>
        public string ActiveName(int slot)
        {
            switch (ActiveKind(slot))
            {
                case ActiveSkillKind.Heal: return UI.Loc.Pick("Миттєвий відхіл", "Instant Heal");
                case ActiveSkillKind.FireFan: return UI.Loc.Pick("Вогняне віяло", "Fire Fan");
                case ActiveSkillKind.Meteor: return UI.Loc.Pick("Метеор", "Meteor");
                case ActiveSkillKind.PiercingArrow: return UI.Loc.Pick("Пробивна стріла", "Piercing Arrow");
                case ActiveSkillKind.Dash: return UI.Loc.Pick("Ривок", "Dash");
                case ActiveSkillKind.CriticalHit: return UI.Loc.Pick("Критичний удар", "Critical Hit");
                default: return null;
            }
        }

        /// <summary>Full description of the active skill in the slot (0..3) with current level and numbers, or null.</summary>
        public string ActiveDescription(int slot)
        {
            switch (ActiveKind(slot))
            {
                case ActiveSkillKind.Heal:
                    return UI.Loc.Pick(
                        $"Миттєво відновлює {Mathf.RoundToInt(HealShare * 100f)}% макс. HP (рівень {healLevel}/{GameBalance.HealMaxLevel}). Перезарядка {GameBalance.HealCooldown / 60f:0} хв.",
                        $"Instantly restores {Mathf.RoundToInt(HealShare * 100f)}% max HP (level {healLevel}/{GameBalance.HealMaxLevel}). Cooldown {GameBalance.HealCooldown / 60f:0} min.");
                case ActiveSkillKind.FireFan:
                    return UI.Loc.Pick(
                        $"Віяло вогню ({GameBalance.FireFanAngle:0}° перед собою): {Mathf.RoundToInt(GameBalance.FireFanDamageShare * 100f)}% шкоди мага поблизу (до {Mathf.RoundToInt(GameBalance.FireFanDamageShare * GameBalance.FireFanEdgeDamage * 100f)}% на краю дальності), крізь броню. Перезарядка {GameBalance.FireFanCooldown:0} с.",
                        $"Cone of fire ({GameBalance.FireFanAngle:0}° ahead): {Mathf.RoundToInt(GameBalance.FireFanDamageShare * 100f)}% mage damage up close (down to {Mathf.RoundToInt(GameBalance.FireFanDamageShare * GameBalance.FireFanEdgeDamage * 100f)}% at max range), ignores armor. Cooldown {GameBalance.FireFanCooldown:0}s.");
                case ActiveSkillKind.Meteor:
                    return UI.Loc.Pick(
                        $"За {GameBalance.MeteorDelay:0.#} с обрушує метеор на найближчого ворога в дальності: {GameBalance.MeteorDamageFactor:0.#}× шкоди мага всім у радіусі {GameBalance.MeteorRadius:0.#} м, крізь броню. Перезарядка {GameBalance.MeteorCooldown:0} с.",
                        $"Drops a meteor on the nearest enemy in range after {GameBalance.MeteorDelay:0.#}s: {GameBalance.MeteorDamageFactor:0.#}× mage damage in a {GameBalance.MeteorRadius:0.#} m radius, ignores armor. Cooldown {GameBalance.MeteorCooldown:0}s.");
                case ActiveSkillKind.PiercingArrow:
                    return Class == HeroClass.ArcherMage
                        ? UI.Loc.Pick(
                            $"Наступний залп куль завдає {Mathf.RoundToInt(GameBalance.PierceShotMultiplier * 100f)}% шкоди (крізь броню). Перезарядка {GameBalance.PierceCooldown:0} с.",
                            $"Next bolt volley deals {Mathf.RoundToInt(GameBalance.PierceShotMultiplier * 100f)}% damage (ignores armor). Cooldown {GameBalance.PierceCooldown:0}s.")
                        : UI.Loc.Pick(
                            $"Наступна стріла завдає {Mathf.RoundToInt(GameBalance.PierceShotMultiplier * 100f)}% шкоди й прошиває ворогів позаду (100% і 50% шкоди). Перезарядка {GameBalance.PierceCooldown:0} с.",
                            $"Next arrow deals {Mathf.RoundToInt(GameBalance.PierceShotMultiplier * 100f)}% damage and pierces enemies behind (100% and 50% damage). Cooldown {GameBalance.PierceCooldown:0}s.");
                case ActiveSkillKind.Dash:
                    return UI.Loc.Pick(
                        $"На {GameBalance.DashSeconds:0.#} с прискорює біг у ×{DashFactor:0} разів (рівень {dashLevel}/{GameBalance.DashMaxLevel}). Перезарядка {GameBalance.DashCooldown:0} с.",
                        $"Multiplies run speed by ×{DashFactor:0} for {GameBalance.DashSeconds:0.#}s (level {dashLevel}/{GameBalance.DashMaxLevel}). Cooldown {GameBalance.DashCooldown:0}s.");
                case ActiveSkillKind.CriticalHit:
                    return UI.Loc.Pick(
                        $"Наступний удар завдає ×{GameBalance.CritMultiplier:0} шкоди. Перезарядка {GameBalance.CritCooldown:0} с.",
                        $"Next hit deals ×{GameBalance.CritMultiplier:0} damage. Cooldown {GameBalance.CritCooldown:0}s.");
                default: return null;
            }
        }

        /// <summary>Uses the class's first active skill (Q).</summary>
        public bool UseActive(Vector3 forward) => UseActive(0, forward);

        /// <summary>Uses an active skill in the given slot (0: Q, 1: R, 2: 3, 3: 4); false if there is none, it is recharging, or it has no target.</summary>
        public bool UseActive(int slot, Vector3 forward) => UseActiveKind(ActiveKind(slot), forward);

        /// <summary>Uses a specific learnt active skill by kind.</summary>
        public bool UseActiveKind(ActiveSkillKind kind, Vector3 forward)
        {
            if (kind == ActiveSkillKind.None || !IsLearned(kind) || CooldownLeftOf(kind) > 0f) return false;
            HealthComponent health = GetComponent<HealthComponent>();
            if (health != null && !health.IsAlive) return false;
            switch (kind)
            {
                case ActiveSkillKind.Heal:
                    health.Heal(Mathf.Max(1, Mathf.RoundToInt(health.MaxHealth * HealShare)));
                    UI.GameSound.At(UI.GameSound.Kind.Heal, transform.position);
                    readyAt[(int)kind] = Time.time + GameBalance.HealCooldown;
                    return true;
                case ActiveSkillKind.FireFan:
                    if (Combat == null || !Combat.CanAttack) return false;
                    Vector3 dir = forward;
                    CastLikeAnAttack(() => CastFireFan(dir));
                    readyAt[(int)kind] = Time.time + GameBalance.FireFanCooldown;
                    return true;
                case ActiveSkillKind.Meteor:
                    if (Combat == null || !Combat.CanAttack) return false;
                    int enemy = UnitSpatialGrid.FindNearestEnemy(transform.position, Combat.AttackRange, Combat.Team);
                    if (enemy < 0) return false;
                    Vector3 spot = UnitSpatialGrid.Position(enemy);
                    CastLikeAnAttack(() => MeteorStrike.Drop(Combat, spot));
                    readyAt[(int)kind] = Time.time + GameBalance.MeteorCooldown;
                    return true;
                case ActiveSkillKind.PiercingArrow:
                    if (Combat == null) return false;
                    Combat.NextShotPiercing = true; // the next arrow (or Archer+Mage volley): x2
                    UI.GameSound.At(UI.GameSound.Kind.PiercingShot, transform.position);
                    readyAt[(int)kind] = Time.time + GameBalance.PierceCooldown;
                    return true;
                case ActiveSkillKind.Dash:
                    if (Combat == null) return false;
                    Combat.Boost(DashFactor, GameBalance.DashSeconds);
                    UI.GameSound.At(UI.GameSound.Kind.Dash, transform.position);
                    readyAt[(int)kind] = Time.time + GameBalance.DashCooldown;
                    return true;
                case ActiveSkillKind.CriticalHit:
                    if (Combat == null) return false;
                    Combat.NextHitCritical = true;
                    UI.GameSound.At(UI.GameSound.Kind.OrderAttack, transform.position);
                    readyAt[(int)kind] = Time.time + GameBalance.CritCooldown;
                    return true;
            }
            return false;
        }

        /// <summary>A spell is cast like the mage's attack: it goes off after the wind-up and the mage stands meanwhile and a moment after.</summary>
        private void CastLikeAnAttack(System.Action effect)
        {
            float windup = GameBalance.MageWindup;
            Combat.ConsumeAttackTurn();
            Combat.Recover(windup + GameBalance.RangedRootSeconds, rooted: true);
            Combat.AddKiteFatigue();
            Combat.TriggerAttackAnimation();
            if (windup <= 0f || !Application.isPlaying) { effect(); return; }
            PendingHits.AddAction(windup, () => { if (this != null && Combat != null) effect(); });
        }

        private static readonly int[] found = new int[256];

        /// <summary>Hits every enemy in the cone in front: the mage's damage, less towards the edge of its range.</summary>
        public int CastFireFan(Vector3 forward)
        {
            if (Combat == null) return 0;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : transform.forward;
            float range = Combat.AttackRange;
            int n = UnitSpatialGrid.QueryEnemies(transform.position, range, Combat.Team, found); // the caster's enemies, whichever side it is on
            int hits = 0;
            for (int i = 0; i < n; i++)
            {
                HealthComponent target = UnitSpatialGrid.Health(found[i]);
                if (target == null || !target.IsAlive) continue;
                Vector3 to = target.transform.position - transform.position;
                to.y = 0f;
                float d = to.magnitude;
                if (d > range || (d > 0.01f && Vector3.Angle(forward, to) > GameBalance.FireFanAngle * 0.5f)) continue;
                float falloff = GameBalance.FireFanDamageShare * (1f - (1f - GameBalance.FireFanEdgeDamage) * Mathf.Clamp01(d / range));
                Combat.DeliverHit(target, Mathf.Max(1, Mathf.RoundToInt(Combat.AttackDamage * falloff)), ignoreArmor: true);
                hits++;
            }
            FireFanEffect.Spawn(transform.position + Vector3.up * 1.2f, forward, range);
            UI.GameSound.At(UI.GameSound.Kind.FireFan, transform.position);
            return hits;
        }

        // ------------------------------------------------------------------ saves

        public void Restore(bool start, int maxPts, int currentPts, int heal, bool shot, bool fan, int dash,
                            int pierce = 0, bool meteorLearnt = false, bool crit = false)
        {
            regenStart = start; regenMaxPoints = Mathf.Max(0, maxPts); regenCurrentPoints = Mathf.Max(0, currentPts);
            healLevel = Mathf.Clamp(heal, 0, GameBalance.HealMaxLevel); longShot = shot; fireFan = fan;
            dashLevel = Mathf.Clamp(dash, 0, GameBalance.DashMaxLevel);
            piercingArrow = pierce > 0; meteor = meteorLearnt; criticalHit = crit;
            ApplyPassives();
        }
    }
}
