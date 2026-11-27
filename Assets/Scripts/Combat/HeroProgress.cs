using System;
using UnityEngine;
using BattleOfAges.Crafting;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// A hero's level (docs/GAME_DESIGN.md §8): experience only from kills, by the victim's rank (person 3, warrior 5,
    /// knight 15, general 50; a hero victim x (1 + its level)). Going from level n to n + 1 costs 100 x n. Each level
    /// gives one attribute point (+5 strength or +50 HP) and one skill point. The hero's rank never changes (UnitProgress).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HeroProgress : MonoBehaviour, IStatModifier
    {
        [SerializeField] private int level = 1;
        [SerializeField] private int xp;
        [SerializeField] private int attributePoints, skillPoints;
        [SerializeField] private int strengthPoints, healthPoints; // attribute points spent on each
        [SerializeField] private HeroClass heroClass;

        public int Level => level;
        public int Xp => xp;
        public int AttributePoints => attributePoints;
        public int SkillPoints => skillPoints;
        public int StrengthPoints => strengthPoints;
        public int HealthPoints => healthPoints;
        public int XpToNextLevel => XpForLevelUp(level);
        public HeroClass Class => heroClass;
        /// <summary>Extra share of range for a ranged class (the archer's Long shot).</summary>
        public float RangeBonus { get; set; }

        /// <summary>Raised after any change (XP, level, points).</summary>
        public event Action<HeroProgress> Changed;
        /// <summary>Raised when the hero has gone up one level or more (UI.LevelUpBanner).</summary>
        public static event Action<HeroProgress> LeveledUp;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetLevelUpListeners() => LeveledUp = null;

        private CombatUnit combat;

        public static int XpForLevelUp(int fromLevel) => GameBalance.HeroXpPerLevel * Mathf.Max(1, fromLevel);

        /// <summary>XP for killing this unit: by its rank; a hero is worth (1 + its level) times its rank; others by their HP.</summary>
        public static int KillXp(GameObject victim)
        {
            if (victim == null) return 0;
            UnitProgress rank = victim.GetComponent<UnitProgress>();
            if (rank == null)
            {
                HealthComponent hp = victim.GetComponent<HealthComponent>();
                return hp != null ? Mathf.Max(1, hp.MaxHealth / GameBalance.WildlifeHpPerXp) : 0; // beasts: by their strength
            }
            int xp = UnitRanks.KillXp(rank.Rank);
            HeroProgress hero = victim.GetComponent<HeroProgress>();
            return hero != null ? xp * (1 + hero.Level) : xp;
        }

        private void OnEnable()
        {
            combat = GetComponent<CombatUnit>();
            if (combat != null) combat.Killed += OnKilled;
        }

        private void OnDisable()
        {
            if (combat != null) combat.Killed -= OnKilled;
        }

        private void OnKilled(HealthComponent victim) => AddXp(KillXp(victim != null ? victim.gameObject : null));

        public void AddXp(int amount)
        {
            if (amount <= 0) return;
            HeroArtifacts bag = GetComponent<HeroArtifacts>();
            if (bag != null) amount = Mathf.RoundToInt(amount * (1f + bag.XpBonus)); // the Wisdom artifact
            xp += amount;
            bool leveled = false;
            while (xp >= XpToNextLevel)
            {
                xp -= XpToNextLevel;
                level++;
                attributePoints++;
                skillPoints++;
                leveled = true;
            }
            if (leveled) ApplyStats(); // a level's own health and strength (it changed nothing by itself before)
            if (leveled && (combat == null || combat.Team == RTS.UnitSpatialGrid.TeamPlayer))
                UI.GameSound.Play2D(UI.GameSound.Kind.LevelUp);
            if (leveled) LeveledUp?.Invoke(this);
            Changed?.Invoke(this);
        }


        // ------------------------------------------------------------------ class (§8.1)

        /// <summary>
        /// Picks the class once (the player at the start, NPC heroes at random), or upgrades a single base class into a
        /// matching multiclass when the hero holds ArtifactType.Multiclass.
        /// </summary>
        public bool ChooseClass(HeroClass c)
        {
            if (c == HeroClass.None) return false;
            if (heroClass != HeroClass.None)
            {
                // Mid-game Multiclass pickup/combine: allow upgrading a single base class into a multiclass containing it
                HeroArtifacts bag = GetComponent<HeroArtifacts>();
                bool canUpgrade = !HeroClassRules.IsMulticlass(heroClass) && !HeroClassRules.IsSpecial(heroClass)
                                  && HeroClassRules.IsMulticlass(c)
                                  && HeroClassRules.Has(c, heroClass) && bag != null && bag.Has(ArtifactType.Multiclass);
                if (!canUpgrade) return false;
            }
            heroClass = c;
            // The mage (and mage multiclasses) strikes only with a staff: a plain starting sword becomes a plain staff
            Equipment gear = GetComponent<Equipment>();
            if (HeroClassRules.UsesStaff(c) && gear != null && gear[EquipSlot.Weapon].Equals(new Item(ItemType.Sword, 0))) gear.Equip(new Item(ItemType.Staff, 0));
            if (HeroClassRules.ForbidsShield(c) && gear != null && !gear[EquipSlot.Shield].IsEmpty)
            {
                Item oldShield = gear.Unequip(EquipSlot.Shield);
                if (!oldShield.IsEmpty && (combat == null || combat.Team == RTS.UnitSpatialGrid.TeamPlayer))
                    Armory.Instance?.Add(oldShield);
            }
            ApplyStats();
            GetComponent<HeroSkills>()?.ApplyPassives();
            if (combat == null || combat.Team == RTS.UnitSpatialGrid.TeamPlayer) UI.GameSound.Play2D(UI.GameSound.Kind.Promote);
            Changed?.Invoke(this);
            return true;
        }

        /// <summary>Forces the fixed Demon class (granted by ArtifactType.Demon; overrides any prior class).</summary>
        public void ForceDemonClass()
        {
            if (heroClass == HeroClass.Demon) { ApplyStats(); return; }
            heroClass = HeroClass.Demon;
            ApplyStats();
            GetComponent<HeroSkills>()?.ApplyPassives();
            Changed?.Invoke(this);
        }

        float IStatModifier.HealthFactor => HeroClassRules.HealthFactor(heroClass);
        float IStatModifier.StrengthFactor(bool bow) => HeroClassRules.StrengthFactor(heroClass, bow);
        float IStatModifier.CooldownFactor(bool bow) => HeroClassRules.CooldownFactor(heroClass, bow);

        float IStatModifier.WeaponMultiplier(float worn) { HeroArtifacts a = GetComponent<HeroArtifacts>(); return a != null ? a.WeaponMultiplier(worn, heroClass) : worn; }
        float IStatModifier.DamageReduction(float worn) { HeroArtifacts a = GetComponent<HeroArtifacts>(); return a != null ? a.DamageReduction(worn) : worn; }

        /// <summary>The mage (and mage multiclasses) runs like 70% of its rank's strength (a hero general: 35) and of its HP; its strength points go into its spells only.</summary>
        float IStatModifier.SpeedStrength(float strength)
        {
            if (!HeroClassRules.UsesStaff(heroClass)) return strength;
            UnitProgress rank = GetComponent<UnitProgress>();
            return UnitRanks.Strength(rank != null ? rank.Rank : UnitRank.General, hero: true) * GameBalance.MageBodyStrengthShare;
        }

        float IStatModifier.SpeedHealth(float health) => HeroClassRules.UsesStaff(heroClass) ? health * GameBalance.MageBodyStrengthShare : health;
        bool IStatModifier.CastsWithStaff => HeroClassRules.UsesStaff(heroClass);
        int IStatModifier.BoltCount => HeroClassRules.BoltCount(heroClass);
        bool IStatModifier.UsesMeleeTimingOnBow => HeroClassRules.UsesMeleeTimingOnBow(heroClass);
        bool IStatModifier.ForbidsShield => HeroClassRules.ForbidsShield(heroClass);

        float IStatModifier.Range(float range, bool bow, float strength)
        {
            Equipment gear = GetComponent<Equipment>();
            bool demonStaff = heroClass == HeroClass.Demon && gear != null && gear.HasStaff;
            if (!HeroClassRules.IsRanged(heroClass, bow) && !demonStaff) return range;
            if (combat == null) combat = GetComponent<CombatUnit>();
            float mod = combat != null ? combat.SpeedModifier : CharacterSpeed.HeroModifier;
            if (demonStaff)
            {
                // Demon's staff uses the standard Mage range (~25.5 m from 70% of a hero general's body), not 3x Demon's own sprint speed
                float mageStr = UnitRanks.Strength(UnitRank.General, hero: true) * GameBalance.MageBodyStrengthShare;
                float mageHp = UnitRanks.Health(UnitRank.General, hero: true) * GameBalance.MageBodyStrengthShare;
                return HeroClassRules.Range(CharacterSpeed.Of(mod, mageStr, mageHp), RangeBonus);
            }
            float health = ((IStatModifier)this).SpeedHealth(gear != null ? gear.BaseHealth : strength * CharacterSpeed.RankHealthPerStrength);
            float speed = CharacterSpeed.Of(mod, ((IStatModifier)this).SpeedStrength(strength), health);
            return HeroClassRules.Range(speed, RangeBonus);
        }

        /// <summary>Spends an attribute point on strength (+5: damage, and speed through sqrt of the body).</summary>
        public bool SpendOnStrength() => Spend(ref strengthPoints);

        /// <summary>Spends an attribute point on health (+50 HP: half the speed +5 strength gives).</summary>
        public bool SpendOnHealth() => Spend(ref healthPoints);

        /// <summary>Takes skill points (a skill learnt); false if there are not enough.</summary>
        public bool TakeSkillPoints(int count)
        {
            if (count <= 0 || skillPoints < count) return false;
            skillPoints -= count;
            Changed?.Invoke(this);
            return true;
        }

        private bool Spend(ref int bucket)
        {
            if (attributePoints <= 0) return false;
            attributePoints--;
            bucket++;
            ApplyStats();
            if (combat == null || combat.Team == RTS.UnitSpatialGrid.TeamPlayer) UI.UiSound.Play(UI.UiSound.Kind.Success);
            Changed?.Invoke(this);
            return true;
        }

        /// <summary>
        /// Base stats of the hero's rank (x2), what its levels give by themselves (HeroHealthPerLevel, HeroStrengthPerLevel for
        /// each past the first) and the spent attribute points, gear on top; the same share of HP.
        /// </summary>
        public void ApplyStats()
        {
            UnitProgress rank = GetComponent<UnitProgress>();
            Equipment gear = GetComponent<Equipment>();
            if (rank == null || gear == null) return;
            HealthComponent health = GetComponent<HealthComponent>();
            if (health != null) health.IgnoreEveryNthHit = HeroClassRules.IgnoredHitEvery(heroClass);
            float share = health != null && health.MaxHealth > 0 ? (float)health.CurrentHealth / health.MaxHealth : 1f;
            int grown = Mathf.Max(0, level - 1);
            int baseHp = heroClass == HeroClass.Demon ? GameBalance.DemonBaseHealth : UnitRanks.Health(rank.Rank, hero: true);
            int baseStr = heroClass == HeroClass.Demon ? GameBalance.DemonBaseStrength : UnitRanks.Strength(rank.Rank, hero: true);
            int hp = baseHp + healthPoints * GameBalance.HealthPerPoint + grown * GameBalance.HeroHealthPerLevel;
            int strength = baseStr + strengthPoints * GameBalance.StrengthPerPoint + grown * GameBalance.HeroStrengthPerLevel;
            gear.SetBaseStats(hp, strength, gear.BaseCooldown, gear.BaseRange);
            if (health != null && health.IsAlive) health.SetCurrentHealth(Mathf.Max(1, Mathf.RoundToInt(share * health.MaxHealth)));
        }

        /// <summary>A new hero after the old one died: level 1, no points, the class to be chosen anew (§7.2).</summary>
        public void ResetForNewHero()
        {
            level = 1;
            xp = attributePoints = skillPoints = strengthPoints = healthPoints = 0;
            heroClass = HeroClass.None;
            RangeBonus = 0f;
            ApplyStats();
            Changed?.Invoke(this);
        }

        /// <summary>A loaded save.</summary>
        public void Restore(int savedLevel, int savedXp, int freeAttributes, int freeSkills, int strengthSpent, int healthSpent, HeroClass savedClass)
        {
            heroClass = savedClass;
            level = Mathf.Max(1, savedLevel);
            xp = Mathf.Max(0, savedXp);
            attributePoints = Mathf.Max(0, freeAttributes);
            skillPoints = Mathf.Max(0, freeSkills);
            strengthPoints = Mathf.Max(0, strengthSpent);
            healthPoints = Mathf.Max(0, healthSpent);
            if (HeroClassRules.ForbidsShield(heroClass)) GetComponent<Equipment>()?.Unequip(EquipSlot.Shield);
            ApplyStats();
            Changed?.Invoke(this);
        }
    }
}
