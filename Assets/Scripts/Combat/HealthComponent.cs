using System;
using UnityEngine;

namespace BattleOfAges.Combat
{
    [DisallowMultipleComponent]
    public class HealthComponent : MonoBehaviour
    {
        [Header("Health Settings")]
        [SerializeField] private int maxHealth = 100;
        [SerializeField] private int currentHealth;

        public int MaxHealth => maxHealth;
        public int CurrentHealth => currentHealth;
        public bool IsAlive => currentHealth > 0;
        /// <summary>Share of every incoming hit that worn armour absorbs (set by Equipment), 0..0.8.</summary>
        public float DamageReduction { get; set; }

        public event Action<int, int> OnHealthChanged; // (current, max)
        public event Action<int> OnTakeDamage;        // (damageAmount)
        /// <summary>Any unit or building took a hit (the HUD's attack alerts listen).</summary>
        public static event Action<HealthComponent, int> AnyDamaged;
        public event Action OnDeath;

        private void Awake()
        {
            currentHealth = maxHealth;
        }

        private BoxCollider body;
        private bool bodyLooked;

        /// <summary>
        /// From the middle of a building to its wall (half its box's smaller side), 0 for a unit: a building's middle is out of
        /// anyone's reach, as nobody may walk into it, and swords never touched a hall.
        /// </summary>
        public float BodyRadius
        {
            get
            {
                if (!bodyLooked)
                {
                    bodyLooked = true;
                    if (GetComponent<CharacterController>() == null && TryGetComponent(out BoxCollider box) && !box.isTrigger) body = box;
                }
                if (body == null || !body.enabled) return 0f;
                Vector3 s = body.transform.lossyScale;
                return Mathf.Min(body.size.x * Mathf.Abs(s.x), body.size.z * Mathf.Abs(s.z)) * 0.5f;
            }
        }

        /// <summary>How far a strike from this point has to go: to the wall of a building, to the middle of a unit.</summary>
        public float DistanceFrom(Vector3 point) => Mathf.Max(0f, Vector3.Distance(point, transform.position) - BodyRadius);

        /// <summary>When it last took a hit (Time.time): a building shows its health for a while after.</summary>
        public float LastHitAt { get; private set; } = float.NegativeInfinity;

        /// <summary>Sets the current health directly (a loaded save), clamped to 1..max.</summary>
        public void SetCurrentHealth(int health)
        {
            currentHealth = Mathf.Clamp(health, 1, maxHealth);
            OnHealthChanged?.Invoke(currentHealth, maxHealth);
        }

        public void InitializeHealth(int health)
        {
            maxHealth = Mathf.Max(1, health);
            currentHealth = maxHealth;
            OnHealthChanged?.Invoke(currentHealth, maxHealth);
        }

        /// <summary>Changes max health without healing: the damage already taken stays taken.</summary>
        public void SetMaxHealthKeepDamage(int health)
        {
            int missing = maxHealth - currentHealth;
            maxHealth = Mathf.Max(1, health);
            if (currentHealth > 0) currentHealth = Mathf.Clamp(maxHealth - missing, 1, maxHealth);
            OnHealthChanged?.Invoke(currentHealth, maxHealth);
        }

        /// <summary>Who landed the last hit (the provoked AI goes after it).</summary>
        public CombatUnit LastAttacker { get; set; }

        /// <summary>Every Nth hit does nothing (the tank, §8.1; 0: off). A counter, no chance.</summary>
        public int IgnoreEveryNthHit { get; set; }
        /// <summary>Until this time (Time.time) no hit harms it.</summary>
        public float InvulnerableUntil { get; set; } = float.NegativeInfinity;
        public bool IsInvulnerable => Time.time < InvulnerableUntil;
        private int hitCounter;

        /// <summary>A hit; armour (DamageReduction) absorbs its share unless the attack goes through armour (the mage).</summary>
        public void TakeDamage(int damage, bool ignoreArmor = false)
        {
            if (!IsAlive || damage <= 0) return;
            if (Time.time < InvulnerableUntil) { UI.GameSound.At(UI.GameSound.Kind.ShieldBlock, transform.position); return; } // the Full heal artifact's moment
            if (IgnoreEveryNthHit > 0 && ++hitCounter >= IgnoreEveryNthHit) { hitCounter = 0; UI.GameSound.At(UI.GameSound.Kind.ShieldBlock, transform.position); return; }
            if (!ignoreArmor && DamageReduction > 0f) damage = Mathf.Max(1, Mathf.RoundToInt(damage * (1f - Mathf.Min(DamageReduction, GameBalance.MaxDamageReduction))));

            currentHealth = Mathf.Max(0, currentHealth - damage);
            LastHitAt = Time.time;
            OnTakeDamage?.Invoke(damage);
            AnyDamaged?.Invoke(this, damage);
            OnHealthChanged?.Invoke(currentHealth, maxHealth);

            // (No per-hit Debug.Log: in a 100 vs 100 battle hundreds of hits per second each cost a stack trace.)

            if (currentHealth <= 0)
            {
                UI.GameSound.Died(this);
                AI.Diplomacy.OnKilled(this); // a weakening's tally, the victim's opinion of the killer (§22.12)
                OnDeath?.Invoke();
            }
            else if (Managers.GameContext.Player == gameObject)
            {
                UI.GameSound.Play2D(UI.GameSound.Kind.HeroHurt, 0.65f);
            }
        }

        /// <summary>Falls with no blow here: another player's unit, whose owner has said it is dead.</summary>
        public void FallNow()
        {
            if (!IsAlive) return;
            currentHealth = 0;
            OnHealthChanged?.Invoke(currentHealth, maxHealth);
            UI.GameSound.Died(this);
            OnDeath?.Invoke();
        }

        /// <summary>Extra healing per game hour as shares of max and of current HP (the tank's Regeneration, §8.1).</summary>
        public float RegenMaxPerHour { get; set; }
        public float RegenCurrentPerHour { get; set; }
        private float regenCarry; // HP is whole: fractions wait here

        /// <summary>
        /// Heals for the elapsed game hours: natural regeneration from the current HP (docs/GAME_DESIGN.md §11.2), so the
        /// badly wounded heal slowly, plus any extra regeneration. Works in battle too.
        /// </summary>
        public void Regenerate(float gameHours)
        {
            if (!IsAlive || currentHealth >= maxHealth || gameHours <= 0f) { regenCarry = 0f; return; }
            regenCarry += (currentHealth * (GameBalance.NaturalRegenCurrentPerHour + RegenCurrentPerHour)
                           + maxHealth * RegenMaxPerHour) * gameHours;
            int whole = (int)regenCarry;
            if (whole <= 0) return;
            regenCarry -= whole;
            Heal(whole);
        }

        public void Heal(int amount)
        {
            if (!IsAlive || amount <= 0) return;

            currentHealth = Mathf.Min(maxHealth, currentHealth + amount);
            OnHealthChanged?.Invoke(currentHealth, maxHealth);
        }
    }
}
