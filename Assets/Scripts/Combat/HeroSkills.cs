using UnityEngine;
using BattleOfAges.RTS;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// The class skills of a hero (docs/GAME_DESIGN.md §8.1), learnt with skill points. Each class has two skills in a
    /// branch: the second can be learnt only after the first.
    /// tank - 1. Regeneration (passive; start: +1% max and +2% current HP per game hour, each further point +1% max or
    ///           +2% current); 2. Instant heal (Q; 5% of max HP, +4% per point up to 25%; every 12 minutes) - after the
    ///           start of Regeneration and at least one point in one of its branches;
    /// archer - 1. Long shot (passive, 2 points: +5% range); 2. Piercing arrow (Q: the next shot hits for 200% and goes on
    ///           through: 100% to the enemy behind, 50% to the next; every 100 s);
    /// mage - 1. Fire fan (Q: a 60° cone, 60% of the mage's damage to each target falling to half at the edge, through
    ///           armour; every 10 s); 2. Meteor (R: falls on the nearest enemy in range after 1 s, 5x the mage's damage to
    ///           everyone within 2.5 m, through armour; every 20 s). Both are cast like an attack: a wind-up before, standing after;
    /// DD - 1. Dash (Q: 1 s of x2 run speed, +1 per point up to x5; every 20 s); 2. Critical hit (R: the next hit deals
    ///           double damage; every 40 s).
    /// The first active skill is on Q, the second on R.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HeroSkills : MonoBehaviour
    {
        [SerializeField] private bool regenStart;
        [SerializeField] private int regenMaxPoints, regenCurrentPoints;
        [SerializeField] private int healLevel;     // 0..6
        [SerializeField] private bool longShot;
        [SerializeField] private bool piercingArrow;
        [SerializeField] private bool fireFan;
        [SerializeField] private bool meteor;
        [SerializeField] private int dashLevel;     // 0..4: x2..x5
        [SerializeField] private bool criticalHit;
        private readonly float[] readyAt = new float[2]; // Time.time when each active skill (Q, R) can be used again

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

        public bool LearnRegenStart() => Class == HeroClass.Tank && !regenStart && Pay(1) && Set(() => regenStart = true);
        public bool LearnRegenMax() => Class == HeroClass.Tank && regenStart && Pay(1) && Set(() => regenMaxPoints++);
        public bool LearnRegenCurrent() => Class == HeroClass.Tank && regenStart && Pay(1) && Set(() => regenCurrentPoints++);
        public bool LearnHeal() => Class == HeroClass.Tank && CanLearnHeal && healLevel < GameBalance.HealMaxLevel && Pay(1) && Set(() => healLevel++);
        public bool LearnLongShot() => Class == HeroClass.Archer && !longShot && Pay(GameBalance.LongShotCost) && Set(() => longShot = true);
        public bool LearnPierce() => Class == HeroClass.Archer && longShot && !piercingArrow && Pay(1) && Set(() => piercingArrow = true);
        public bool LearnFireFan() => Class == HeroClass.Mage && !fireFan && Pay(1) && Set(() => fireFan = true);
        public bool LearnMeteor() => Class == HeroClass.Mage && fireFan && !meteor && Pay(1) && Set(() => meteor = true);
        public bool LearnDash() => Class == HeroClass.Dd && dashLevel < GameBalance.DashMaxLevel && Pay(1) && Set(() => dashLevel++);
        public bool LearnCriticalHit() => Class == HeroClass.Dd && dashLevel > 0 && !criticalHit && Pay(1) && Set(() => criticalHit = true);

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

        // ------------------------------------------------------------------ the active skills (Q, R)

        /// <summary>Has an active skill in the slot (0: Q, 1: R).</summary>
        public bool HasActiveIn(int slot) => slot == 0
            ? (Class == HeroClass.Tank && healLevel > 0) || (Class == HeroClass.Mage && fireFan) || (Class == HeroClass.Dd && dashLevel > 0)
              || (Class == HeroClass.Archer && piercingArrow)
            : (Class == HeroClass.Mage && meteor) || (Class == HeroClass.Dd && criticalHit);
        public bool HasActive => HasActiveIn(0) || HasActiveIn(1);
        public float CooldownLeft => CooldownLeftIn(0);
        public float CooldownLeftIn(int slot) => Mathf.Max(0f, readyAt[slot] - Time.time);

        /// <summary>The full recharge of the skill in the slot (the HUD's cooldown ring), 0 without one.</summary>
        public float CooldownOf(int slot)
        {
            if (!HasActiveIn(slot)) return 0f;
            switch (Class)
            {
                case HeroClass.Tank: return GameBalance.HealCooldown;
                case HeroClass.Mage: return slot == 0 ? GameBalance.FireFanCooldown : GameBalance.MeteorCooldown;
                case HeroClass.Archer: return GameBalance.PierceCooldown;
                case HeroClass.Dd: return slot == 0 ? GameBalance.DashCooldown : GameBalance.CritCooldown;
                default: return 0f;
            }
        }

        /// <summary>The name of the skill in the slot (0: Q, 1: R), or null.</summary>
        public string ActiveName(int slot)
        {
            if (!HasActiveIn(slot)) return null;
            switch (Class)
            {
                case HeroClass.Tank: return UI.Loc.Pick("Миттєвий відхіл", "Instant Heal");
                case HeroClass.Mage: return slot == 0 ? UI.Loc.Pick("Вогняне віяло", "Fire Fan") : UI.Loc.Pick("Метеор", "Meteor");
                case HeroClass.Archer: return UI.Loc.Pick("Пробивна стріла", "Piercing Arrow");
                case HeroClass.Dd: return slot == 0 ? UI.Loc.Pick("Ривок", "Dash") : UI.Loc.Pick("Критичний удар", "Critical Hit");
                default: return null;
            }
        }

        /// <summary>Full description of the active skill in the slot (0: Q, 1: R) with current level and numbers, or null.</summary>
        public string ActiveDescription(int slot)
        {
            if (!HasActiveIn(slot)) return null;
            switch (Class)
            {
                case HeroClass.Tank:
                    return UI.Loc.Pick(
                        $"Миттєво відновлює {Mathf.RoundToInt(HealShare * 100f)}% макс. HP (рівень {healLevel}/{GameBalance.HealMaxLevel}). Перезарядка {GameBalance.HealCooldown / 60f:0} хв.",
                        $"Instantly restores {Mathf.RoundToInt(HealShare * 100f)}% max HP (level {healLevel}/{GameBalance.HealMaxLevel}). Cooldown {GameBalance.HealCooldown / 60f:0} min.");
                case HeroClass.Mage:
                    return slot == 0
                        ? UI.Loc.Pick(
                            $"Віяло вогню ({GameBalance.FireFanAngle:0}° перед собою): {Mathf.RoundToInt(GameBalance.FireFanDamageShare * 100f)}% шкоди мага поблизу (до {Mathf.RoundToInt(GameBalance.FireFanDamageShare * GameBalance.FireFanEdgeDamage * 100f)}% на краю дальності), крізь броню. Перезарядка {GameBalance.FireFanCooldown:0} с.",
                            $"Cone of fire ({GameBalance.FireFanAngle:0}° ahead): {Mathf.RoundToInt(GameBalance.FireFanDamageShare * 100f)}% mage damage up close (down to {Mathf.RoundToInt(GameBalance.FireFanDamageShare * GameBalance.FireFanEdgeDamage * 100f)}% at max range), ignores armor. Cooldown {GameBalance.FireFanCooldown:0}s.")
                        : UI.Loc.Pick(
                            $"За {GameBalance.MeteorDelay:0.#} с обрушує метеор на найближчого ворога в дальності: {GameBalance.MeteorDamageFactor:0.#}× шкоди мага всім у радіусі {GameBalance.MeteorRadius:0.#} м, крізь броню. Перезарядка {GameBalance.MeteorCooldown:0} с.",
                            $"Drops a meteor on the nearest enemy in range after {GameBalance.MeteorDelay:0.#}s: {GameBalance.MeteorDamageFactor:0.#}× mage damage in a {GameBalance.MeteorRadius:0.#} m radius, ignores armor. Cooldown {GameBalance.MeteorCooldown:0}s.");
                case HeroClass.Archer:
                    return UI.Loc.Pick(
                        $"Наступна стріла завдає {Mathf.RoundToInt(GameBalance.PierceShotMultiplier * 100f)}% шкоди й прошиває ворогів позаду (100% і 50% шкоди). Перезарядка {GameBalance.PierceCooldown:0} с.",
                        $"Next arrow deals {Mathf.RoundToInt(GameBalance.PierceShotMultiplier * 100f)}% damage and pierces enemies behind (100% and 50% damage). Cooldown {GameBalance.PierceCooldown:0}s.");
                case HeroClass.Dd:
                    return slot == 0
                        ? UI.Loc.Pick(
                            $"На {GameBalance.DashSeconds:0.#} с прискорює біг у ×{DashFactor:0} разів (рівень {dashLevel}/{GameBalance.DashMaxLevel}). Перезарядка {GameBalance.DashCooldown:0} с.",
                            $"Multiplies run speed by ×{DashFactor:0} for {GameBalance.DashSeconds:0.#}s (level {dashLevel}/{GameBalance.DashMaxLevel}). Cooldown {GameBalance.DashCooldown:0}s.")
                        : UI.Loc.Pick(
                            $"Наступний удар завдає ×{GameBalance.CritMultiplier:0} шкоди. Перезарядка {GameBalance.CritCooldown:0} с.",
                            $"Next hit deals ×{GameBalance.CritMultiplier:0} damage. Cooldown {GameBalance.CritCooldown:0}s.");
                default: return null;
            }
        }

        /// <summary>Uses the class's first active skill (Q).</summary>
        public bool UseActive(Vector3 forward) => UseActive(0, forward);

        /// <summary>Uses an active skill (0: Q, 1: R); false if there is none, it is recharging, or it has no target.</summary>
        public bool UseActive(int slot, Vector3 forward)
        {
            if (!HasActiveIn(slot) || CooldownLeftIn(slot) > 0f) return false;
            HealthComponent health = GetComponent<HealthComponent>();
            if (health != null && !health.IsAlive) return false;
            switch (Class)
            {
                case HeroClass.Tank:
                    health.Heal(Mathf.Max(1, Mathf.RoundToInt(health.MaxHealth * HealShare)));
                    UI.GameSound.At(UI.GameSound.Kind.Heal, transform.position);
                    readyAt[slot] = Time.time + GameBalance.HealCooldown;
                    return true;
                case HeroClass.Mage:
                    if (Combat == null || !Combat.CanAttack) return false;
                    if (slot == 0)
                    {
                        Vector3 dir = forward;
                        CastLikeAnAttack(() => CastFireFan(dir));
                        readyAt[slot] = Time.time + GameBalance.FireFanCooldown;
                        return true;
                    }
                    int enemy = UnitSpatialGrid.FindNearestEnemy(transform.position, Combat.AttackRange, Combat.Team);
                    if (enemy < 0) return false;
                    Vector3 spot = UnitSpatialGrid.Position(enemy);
                    CastLikeAnAttack(() => MeteorStrike.Drop(Combat, spot));
                    readyAt[slot] = Time.time + GameBalance.MeteorCooldown;
                    return true;
                case HeroClass.Archer:
                    if (Combat == null) return false;
                    Combat.NextShotPiercing = true; // the next arrow: x2 and on through
                    UI.GameSound.At(UI.GameSound.Kind.PiercingShot, transform.position);
                    readyAt[slot] = Time.time + GameBalance.PierceCooldown;
                    return true;
                case HeroClass.Dd:
                    if (Combat == null) return false;
                    if (slot == 0)
                    {
                        Combat.Boost(DashFactor, GameBalance.DashSeconds);
                        UI.GameSound.At(UI.GameSound.Kind.Dash, transform.position);
                        readyAt[slot] = Time.time + GameBalance.DashCooldown;
                    }
                    else
                    {
                        Combat.NextHitCritical = true;
                        UI.GameSound.At(UI.GameSound.Kind.OrderAttack, transform.position);
                        readyAt[slot] = Time.time + GameBalance.CritCooldown;
                    }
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
