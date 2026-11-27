using System;
using UnityEngine;
using BattleOfAges.Crafting;

namespace BattleOfAges.Combat
{
    [DisallowMultipleComponent]
    public class CombatUnit : MonoBehaviour
    {
        [Header("Attack Configuration")]
        [SerializeField] private int attackDamage = 10;
        [SerializeField] private float attackCooldown = 2.0f; // 2 seconds between attacks as requested
        [SerializeField] private float attackRange = 3.0f;

        private float nextAttackTime = 0f;
        private Vector3 originalLocalPos;
        private bool isPunching = false;
        private float punchProgress = 0f;

        public int AttackDamage => attackDamage;
        public float AttackCooldown => attackCooldown;
        /// <summary>Reach of its attack; a bow or the mage's bolts on a wall reach further (GameBalance.WallRangeBonus).</summary>
        public float AttackRange => OnWall && IsRanged ? attackRange * (1f + GameBalance.WallRangeBonus) : attackRange;
        /// <summary>Standing on the walls: the walls' level adds to its damage, a bow reaches further (§10.5).</summary>
        public bool OnWall { get; set; }

        [SerializeField] private float strength;
        /// <summary>Strength characteristic: the damage before the weapon (Equipment sets it; without gear = AttackDamage).</summary>
        public float Strength { get => strength > 0f ? strength : attackDamage; set { strength = value; RecalculateSpeed(); } }
        private float speedStrength;
        /// <summary>Strength the run speed follows (the mage: a fixed share of its rank, not its spell power).</summary>
        public float SpeedStrength { get => speedStrength > 0f ? speedStrength : Strength; set { speedStrength = value; RecalculateSpeed(); } }
        private float speedHealth;
        /// <summary>HP the run speed follows: the body's, without armour (Equipment sets it; without gear 10 per strength point).</summary>
        public float SpeedHealth { get => speedHealth > 0f ? speedHealth : SpeedStrength * CharacterSpeed.RankHealthPerStrength; set { speedHealth = value; RecalculateSpeed(); } }
        [SerializeField] private float speedModifier = CharacterSpeed.DefaultModifier;
        /// <summary>Speed characteristic (person 7, soldiers 6, hero 5; see UnitRanks, CharacterSpeed).</summary>
        public float SpeedModifier { get => speedModifier; set { speedModifier = value; RecalculateSpeed(); } }

        private float baseMoveSpeed;
        /// <summary>Cached base speed from stats without temporary combat modifiers.</summary>
        public float BaseMoveSpeed => baseMoveSpeed > 0f ? baseMoveSpeed : RecalculateSpeed();

        /// <summary>Forces recalculation of the cached base speed.</summary>
        public float RecalculateSpeed()
        {
            baseMoveSpeed = CharacterSpeed.Of(SpeedModifier, SpeedStrength, SpeedHealth);
            return baseMoveSpeed;
        }

        /// <summary>Global x SpeedModifier x sqrt(body), body from strength and HP; cached base speed with active combat modifiers (O(1), lazy decay).</summary>
        public float MoveSpeed
        {
            get
            {
                float speed = BaseMoveSpeed;
                if (Time.time < boostUntil) speed *= boostFactor;
                if (Time.time < recoveryUntil) speed *= recoveryFactor;
                if (Time.time < hitSlowUntil) speed *= 1f - GameBalance.MeleeHitSlowShare;
                float fatigue = KiteFatigue;
                if (fatigue > 0f) speed *= 1f - fatigue;
                return speed;
            }
        }

        private float boostFactor = 1f, boostUntil = float.NegativeInfinity;
        /// <summary>Runs this many times faster for a while (the DD's Dash).</summary>
        public void Boost(float factor, float seconds) { boostFactor = factor; boostUntil = Time.time + seconds; }

        private float recoveryFactor = 1f, recoveryUntil = float.NegativeInfinity;
        /// <summary>Speed share right after an attack: slowed after a melee hit, rooted after a ranged shot (§11.1).</summary>
        public float RecoveryFactor => Time.time < recoveryUntil ? recoveryFactor : 1f;

        private float hitSlowUntil = float.NegativeInfinity;
        /// <summary>Speed share while slowed by an incoming melee hit (GameBalance.MeleeHitSlowShare).</summary>
        public float MeleeHitSlowFactor => Time.time < hitSlowUntil ? 1f - GameBalance.MeleeHitSlowShare : 1f;
        /// <summary>Briefly slows this unit after being struck in melee (O(1), no Update).</summary>
        public void ApplyMeleeHitSlow()
        {
            if (GameBalance.MeleeHitSlowShare > 0f && GameBalance.MeleeHitSlowSeconds > 0f)
                hitSlowUntil = Mathf.Max(hitSlowUntil, Time.time + GameBalance.MeleeHitSlowSeconds);
        }

        private float kiteFatigue, kiteFatigueAt;
        /// <summary>Current gentle run-speed slow from repeated ranged shots/spells (lazy decay, O(1)).</summary>
        public float KiteFatigue => kiteFatigue <= 0f ? 0f
            : Mathf.Max(0f, kiteFatigue - GameBalance.KiteFatigueDecayPerSecond * Mathf.Max(0f, Time.time - kiteFatigueAt));
        /// <summary>Stacks a gentle slow on ranged shots/spells so continuous kiting gradually loses pace.</summary>
        public void AddKiteFatigue()
        {
            if (GameBalance.KiteFatiguePerShot <= 0f || GameBalance.KiteFatigueMax <= 0f) return;
            kiteFatigue = Mathf.Min(GameBalance.KiteFatigueMax, KiteFatigue + GameBalance.KiteFatiguePerShot);
            kiteFatigueAt = Time.time;
        }
        /// <summary>Shoots from afar: the mage's bolts or a bow's reach.</summary>
        public bool IsRanged => FiresBolts || attackRange >= ItemStatCalculator.BOW_RANGE - 0.01f;
        public bool CanAttack => Time.time >= nextAttackTime;
        /// <summary>Seconds left before the next attack or mage spell can start.</summary>
        public float AttackCooldownLeft => Mathf.Max(0f, nextAttackTime - Time.time);
        /// <summary>Consumes the unit's attack turn (used by mage spells so skills and auto-attack cannot fire at once).</summary>
        public void ConsumeAttackTurn() => nextAttackTime = Time.time + attackCooldown;
        /// <summary>Clears the attack cooldown immediately (for EditMode unit tests).</summary>
        public void ResetAttackCooldown() => nextAttackTime = 0f;

        /// <summary>Raised when an attack swing starts (rigged characters play their attack clip).</summary>
        public event Action OnAttackStarted;
        /// <summary>How many swings it has begun (a swing is told to the other players by this changing).</summary>
        public int AttacksStarted { get; private set; }
        /// <summary>Raised when one of this unit's hits killed the target.</summary>
        public event Action<HealthComponent> Killed;
        private UnitProgress progress;

        private void Awake()
        {
            originalLocalPos = transform.localPosition;
            RecalculateSpeed();
        }

        // Every fighter heals naturally on the world clock (builders may add the HealthComponent after this one: Start retries)
        private void OnEnable() => WorldClock.RegisterFighter(GetComponent<HealthComponent>());
        private void Start() => WorldClock.RegisterFighter(GetComponent<HealthComponent>());
        private void OnDisable() => WorldClock.UnregisterFighter(GetComponent<HealthComponent>());

        public void InitializeCombatStats(int damage, float cooldown = 2.0f, float range = 3.0f)
        {
            attackDamage = damage;
            attackCooldown = cooldown;
            attackRange = range;
        }

        /// <summary>The shot's time and stance with no target: the arrow goes on its own (the hero's, at nothing).</summary>
        public void StartLooseShot()
        {
            nextAttackTime = Time.time + attackCooldown;
            bool rangedRecovery = IsRanged && !MeleeTimingOnBow;
            recoveryFactor = rangedRecovery ? 0f : GameBalance.MeleeSlowFactor;
            recoveryUntil = Time.time + Windup + (rangedRecovery ? GameBalance.RangedRootSeconds : GameBalance.MeleeSlowSeconds);
            if (IsRanged) AddKiteFatigue();
        }

        public bool TryAttack(HealthComponent target)
        {
            if (target == null || !target.IsAlive) return false;
            if (!CanAttack || NeedsStaff) return false;

            if (target.DistanceFrom(transform.position) > AttackRange + 1.0f) return false;
            if (!IsRanged && AI.KingdomTown.MeleeBlocked(transform.position, target)) return false; // a town's wall between: no sword reaches over it

            nextAttackTime = Time.time + attackCooldown;
            // The swing lands after its wind-up (PendingHits), so the one walked up to can swing back (docs/GAME_DESIGN.md §11.1).
            // No hit-and-run: the striker is slowed (melee or Archer+DD bow) or rooted (ranged) from the swing until a moment after it lands.
            float windup = Windup;
            bool rangedRecovery = IsRanged && !MeleeTimingOnBow;
            recoveryFactor = rangedRecovery ? 0f : GameBalance.MeleeSlowFactor;
            recoveryUntil = Time.time + windup + (rangedRecovery ? GameBalance.RangedRootSeconds : GameBalance.MeleeSlowSeconds);
            if (IsRanged) AddKiteFatigue();
            int finalDamage = ItemStatCalculator.CalculateDamageWithHighGround(
                attackDamage, transform.position.y, target.transform.position.y);
            if (OnWall) finalDamage = Mathf.RoundToInt(finalDamage * (1f + Building.Fortifications.DamageBonus)); // the walls' level
            bool critical = NextHitCritical;
            if (critical) { finalDamage = Mathf.RoundToInt(finalDamage * GameBalance.CritMultiplier); NextHitCritical = false; } // the DD's Critical hit
            bool piercingArrow = NextShotPiercing && IsRanged && !FiresBolts;
            bool piercingBolts = NextShotPiercing && FiresBolts; // Archer+Mage: empowers next bolt volley to ×2 damage
            if (piercingArrow || piercingBolts) { NextShotPiercing = false; finalDamage = Mathf.RoundToInt(finalDamage * GameBalance.PierceShotMultiplier); }
            PendingHits.Add(this, target, finalDamage, FiresBolts, windup, AttackRange, piercingArrow, critical);

            TriggerAttackAnimation();
            return true;
        }

        /// <summary>Time from the start of a swing to the hit: a sword swing, a bow draw, the mage's cast.</summary>
        /// <summary>Side in the unit grid (own units by default; hostile AI sets its own): its arrows, bolts and spells look for the sides hostile to it (UnitSpatialGrid.Hostile).</summary>
        public int Team { get; set; } = RTS.UnitSpatialGrid.TeamPlayer;

        public float Windup => FiresBolts ? GameBalance.MageWindup : (IsRanged && !MeleeTimingOnBow) ? GameBalance.BowWindup : GameBalance.MeleeWindup;

        /// <summary>The mage (§8.1): its attack is a volley of homing bolts through armour instead of a direct hit.</summary>
        public bool FiresBolts { get; set; }
        /// <summary>Bolts fired per staff volley (5 for mage, 10 for Archer+Mage; 0 if not a caster).</summary>
        public int BoltCount { get; set; }
        /// <summary>Archer + DD: shoots a bow with sword wind-up and post-hit slow instead of bow draw and root.</summary>
        public bool MeleeTimingOnBow { get; set; }
        /// <summary>A mage without a staff: no attack at all (its skills still work); Equipment sets it.</summary>
        public bool NeedsStaff { get; set; }

        /// <summary>The next arrow hits for double and goes on through (the archer's Piercing arrow, used on Q).</summary>
        public bool NextShotPiercing { get; set; }
        /// <summary>The next swing hits for double (the DD's Critical hit, used on R).</summary>
        public bool NextHitCritical { get; set; }

        /// <summary>Slowed (or rooted) for a while, as after an attack: skills cast like an attack use it.</summary>
        public void Recover(float seconds, bool rooted)
        {
            recoveryFactor = rooted ? 0f : GameBalance.MeleeSlowFactor;
            recoveryUntil = Mathf.Max(recoveryUntil, Time.time + seconds);
        }

        private static readonly int[] behind = new int[64];

        /// <summary>
        /// The piercing arrow goes on through: the nearest enemy behind the last one hit, close to the line of the shot, takes
        /// the next share of a normal shot (GameBalance.PierceThrough: 100%, then 50%).
        /// </summary>
        public void PierceBehind(HealthComponent target, int normalDamage)
        {
            Vector3 line = target.transform.position - transform.position; line.y = 0f;
            if (line.sqrMagnitude < 1e-4f) return;
            line.Normalize();
            HealthComponent last = target;
            foreach (float share in GameBalance.PierceThrough)
            {
                HealthComponent next = NextBehind(last, line);
                if (next == null) return;
                DeliverHit(next, Mathf.Max(1, Mathf.RoundToInt(normalDamage * share)), ignoreArmor: false);
                last = next;
            }
        }

        private HealthComponent NextBehind(HealthComponent from, Vector3 line)
        {
            Vector3 at = from.transform.position;
            int n = RTS.UnitSpatialGrid.QueryEnemies(at, GameBalance.PierceReach, Team, behind);
            HealthComponent next = null; float best = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                HealthComponent h = RTS.UnitSpatialGrid.Health(behind[i]);
                if (h == null || h == from || !h.IsAlive) continue;
                Vector3 off = h.transform.position - at; off.y = 0f;
                float along = Vector3.Dot(off, line);
                if (along <= 0f || (off - line * along).magnitude > GameBalance.PierceWidth) continue; // not behind, or off the line
                if (along < best) { best = along; next = h; }
            }
            return next;
        }

        /// <summary>Share of the damage dealt that heals this unit (the Vampiric artifact).</summary>
        public float LifeSteal { get; set; }
        /// <summary>Flat bonus HP restored per landed hit (the Vampiric artifact).</summary>
        public int LifeStealFlat { get; set; }

        /// <summary>Strong enough to break a wall (GameBalance.WallBreachStrength: a knight and up).</summary>
        public bool CanHarmWalls => Strength >= GameBalance.WallBreachStrength;

        /// <summary>Lands a hit of this unit (directly or from one of its bolts): damage, battle experience, kill.</summary>
        public void DeliverHit(HealthComponent target, int damage, bool ignoreArmor)
        {
            if (target == null || !target.IsAlive) return;
            if (!CanHarmWalls && (target.GetComponent<Building.WallSegment>() != null || AI.KingdomTown.IsRingWall(target))) return; // a wall is too much for it (§10.5)
            target.LastAttacker = this;
            int before = target.CurrentHealth;
            target.TakeDamage(damage, ignoreArmor);
            int dealt = before - target.CurrentHealth;
            if (dealt > 0 && (LifeSteal > 0f || LifeStealFlat > 0))
                GetComponent<HealthComponent>()?.Heal(Mathf.RoundToInt(dealt * LifeSteal) + LifeStealFlat); // the Vampiric artifact (15% + 1)

            // Battle experience (docs/GAME_DESIGN.md §11.1); heroes count kills for their own levels (Killed)
            if (progress == null) progress = GetComponent<UnitProgress>();
            if (progress != null) progress.OnHit();
            if (!target.IsAlive)
            {
                if (progress != null) progress.OnKill();
                Killed?.Invoke(target);
            }
        }

        public void TriggerAttackAnimation()
        {
            if (!isPunching)
            {
                isPunching = true;
                enabled = true; // (its Update runs only through a swing)
                AttacksStarted++;
                OnAttackStarted?.Invoke();
                punchProgress = 0f;
            }
        }

        private void Update()
        {
            // Procedural punch/swing animation for unit visual feedback. Asleep between swings: ten thousand units' empty
            // Updates were a millisecond or two a frame
            if (!isPunching) { enabled = false; return; }
            if (isPunching)
            {
                punchProgress += Time.deltaTime * 6f; // Fast punch forward and back
                if (punchProgress >= Mathf.PI)
                {
                    isPunching = false;
                    punchProgress = 0f;
                }
                else
                {
                    // A swordsman's step into the blow, about 0.47 m (who strikes from afar stays put: mages crept up to their
                    // targets); assaults on walls are timed with this step (docs/KNOWN_ISSUES.md)
                    float offset = Mathf.Sin(punchProgress) * 0.35f;
                    if (!IsRanged) transform.Translate(Vector3.forward * offset * Time.deltaTime * 4f, Space.Self);
                }
            }
        }
    }
}
