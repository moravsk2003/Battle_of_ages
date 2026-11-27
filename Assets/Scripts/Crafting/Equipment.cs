using System;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.AI;
using BattleOfAges.UI;
using BattleOfAges.Utils;

namespace BattleOfAges.Crafting
{
    /// <summary>
    /// Six worn slots (weapon, shield, helmet, chest, gloves, boots) on any fighter: the player, own units, enemies.
    /// Gear scales the unit's base stats (HealthComponent max health + damage reduction, CombatUnit damage / cooldown /
    /// range) and is shown on the character model (CharacterGear). Base stats are taken from the components the first
    /// time gear changes, or set explicitly with SetBaseStats. Enemies with DropsLoot may leave one worn piece in the
    /// armory when they die.
    /// </summary>
    [DisallowMultipleComponent]
    public class Equipment : MonoBehaviour
    {
        [SerializeField] private Item[] slots = new Item[6];

        public bool DropsLoot;
        [Range(0f, 1f)] public float LootChance = 0.35f;

        /// <summary>Raised after any change (any unit) — UI windows listen to this.</summary>
        public static event Action<Equipment> AnyChanged;
        public event Action Changed;

        private bool baseSet;
        private float baseHealth = 100f, baseDamage = 10f; // float: a kit divided out and back in gives the tuned value exactly
        private float baseCooldown = 2f, baseRange = 3f;
        private HealthComponent health;
        private CombatUnit combat;
        private IStatModifier modifier;
        private bool lootHooked;

        public Item this[EquipSlot slot] => Slots[(int)slot];
        public int BaseHealth { get { EnsureBase(); return Mathf.RoundToInt(baseHealth); } }
        /// <summary>Strength: the unit's own damage before the weapon (also sets its speed, see CharacterSpeed).</summary>
        public float Strength { get { EnsureBase(); return baseDamage; } }
        public int BaseDamage { get { EnsureBase(); return Mathf.RoundToInt(baseDamage); } }
        public float BaseCooldown { get { EnsureBase(); return baseCooldown; } }
        public float BaseRange { get { EnsureBase(); return baseRange; } }

        private Item[] Slots
        {
            get
            {
                if (slots == null || slots.Length != 6) Array.Resize(ref slots, 6);
                return slots;
            }
        }

        // ------------------------------------------------------------------ resulting stats

        public float DamageReduction
        {
            get
            {
                // The pieces worn; those under an artifact (the armour set) count as the artifact instead
                float r = 0f;
                for (int s = 0; s < Slots.Length; s++) if (!IsLocked((EquipSlot)s) && !IsForbidden((EquipSlot)s)) r += ItemStatCalculator.DamageReduction(Slots[s]);
                r = Mathf.Min(r, ItemStatCalculator.MAX_DAMAGE_REDUCTION);
                return Modifier != null ? Mathf.Min(Modifier.DamageReduction(r), Combat.GameBalance.MaxDamageReduction) : r;
            }
        }

        public int MaxHealth { get { EnsureBase(); return Mathf.RoundToInt(baseHealth * HealthFactor() * (Modifier != null ? Modifier.HealthFactor : 1f)); } }
        /// <summary>Strength in effect: the base, times what the hero's class gives (the archer's bow doubles it).</summary>
        public float EffectiveStrength { get { EnsureBase(); return baseDamage * (Modifier != null ? Modifier.StrengthFactor(HasBow) : 1f); } }
        /// <summary>Damage of a blow: strength x weapon; a crossbow's bolt always GameBalance.CrossbowDamage, whoever shoots (author's word 2026-11-22).</summary>
        public int Damage => HasCrossbow ? Combat.GameBalance.CrossbowDamage
            : Mathf.Max(1, Mathf.RoundToInt(EffectiveStrength * (Modifier != null ? Modifier.WeaponMultiplier(DamageFactor()) : DamageFactor())));
        public float Cooldown { get { EnsureBase(); return baseCooldown * CooldownFactor() * (Modifier != null ? Modifier.CooldownFactor(HasBow) : 1f); } }
        public float Range
        {
            get
            {
                EnsureBase();
                float range = HasBow || HasCrossbow ? Mathf.Max(baseRange, ItemStatCalculator.BOW_RANGE) : baseRange;
                return Modifier != null ? Modifier.Range(range, HasBow, EffectiveStrength) : range;
            }
        }

        public bool HasBow => !this[EquipSlot.Weapon].IsEmpty && this[EquipSlot.Weapon].Type == ItemType.Bow;
        public bool HasCrossbow => !this[EquipSlot.Weapon].IsEmpty && this[EquipSlot.Weapon].Type == ItemType.Crossbow;
        /// <summary>A bow or a crossbow: shoots, held and drawn like a bow.</summary>
        public bool HasShooter => HasBow || HasCrossbow;
        /// <summary>Wood or ore its wearer carries per trip (GameBalance.CarryBase, a backpack its level more).</summary>
        public int CarryCapacity => ItemStatCalculator.CarryCapacity(this[EquipSlot.Chest]);
        public bool HasStaff => !this[EquipSlot.Weapon].IsEmpty && this[EquipSlot.Weapon].Type == ItemType.Staff;
        /// <summary>A hero's class changes what the gear gives (none on ordinary units).</summary>
        private IStatModifier Modifier { get { Resolve(); return modifier; } }

        private float HealthFactor() => IsLocked(EquipSlot.Chest) ? 1f : 1f + ItemStatCalculator.HealthBonus(this[EquipSlot.Chest]);
        private float DamageFactor() => ItemStatCalculator.WeaponDamageMultiplier(this[EquipSlot.Weapon]);
        private float CooldownFactor() => ItemStatCalculator.CooldownMultiplier(this[EquipSlot.Weapon]) * (IsLocked(EquipSlot.Gloves) ? 1f : ItemStatCalculator.CooldownMultiplier(this[EquipSlot.Gloves]));

        /// <summary>The resulting stats if this item were worn instead of what is in its slot (nothing changes).</summary>
        public (int health, int damage, float cooldown, float reduction, float range) StatsWith(Item item)
        {
            EnsureBase();
            int s = (int)item.Slot;
            Item old = Slots[s];
            if (!item.IsEmpty && !IsLocked(item.Slot) && !IsForbidden(item.Slot)) Slots[s] = item;
            var stats = (MaxHealth, Damage, Cooldown, DamageReduction, Range);
            Slots[s] = old;
            return stats;
        }

        /// <summary>The same stats with the slot empty (what taking the piece off leaves).</summary>
        public (int health, int damage, float cooldown, float reduction, float range) StatsWithout(EquipSlot slot)
        {
            EnsureBase();
            Item old = Slots[(int)slot];
            if (!IsLocked(slot)) Slots[(int)slot] = Item.None;
            var stats = (MaxHealth, Damage, Cooldown, DamageReduction, Range);
            Slots[(int)slot] = old;
            return stats;
        }

        /// <summary>Level of the item of this type when it is worn, else 0.</summary>
        public int LevelOf(ItemType type)
        {
            Item i = this[ItemTypeNames.SlotOf(type)];
            return !i.IsEmpty && i.Type == type ? i.Level : 0;
        }

        // ------------------------------------------------------------------ changing gear

        /// <summary>Stats without any gear; reapplies the worn gear on top.</summary>
        public void SetBaseStats(int health, int damage, float cooldown, float range)
        {
            baseSet = true;
            baseHealth = Mathf.Max(1, health);
            baseDamage = Mathf.Max(1, damage);
            baseCooldown = cooldown;
            baseRange = range;
            Apply();
        }

        /// <summary>
        /// Starting kit for a unit whose current stats were tuned with this kit in mind: the stats stay as they are
        /// (the base is the current value with the kit divided out; the kit's armour still absorbs its share of each hit);
        /// later changes are relative to that base.
        /// </summary>
        public void InitLoadout(params Item[] items)
        {
            Resolve();
            for (int s = 0; s < 6; s++) Slots[s] = Item.None;
            foreach (Item i in items) if (!i.IsEmpty) Slots[(int)i.Slot] = i;
            baseSet = true;
            baseHealth = Mathf.Max(1f, (health != null ? health.MaxHealth : baseHealth) / HealthFactor());
            baseDamage = Mathf.Max(1f, (combat != null ? combat.AttackDamage : baseDamage) / DamageFactor());
            baseCooldown = (combat != null ? combat.AttackCooldown : baseCooldown) / CooldownFactor();
            baseRange = combat != null ? combat.AttackRange : baseRange;
            if (HasShooter) baseRange = Mathf.Min(baseRange, 3f);
            Apply();
        }

        /// <summary>All six slots (weapon, shield, helmet, chest, gloves, boots), for saving.</summary>
        public Item[] SlotsCopy() => (Item[])Slots.Clone();

        /// <summary>Puts on exactly these slots (a loaded save); stats follow from the base as usual.</summary>
        public void LoadSlots(Item[] items)
        {
            EnsureBase();
            for (int s = 0; s < 6; s++) Slots[s] = items != null && s < items.Length && !IsForbidden((EquipSlot)s) ? items[s] : Item.None;
            Apply();
        }

        /// <summary>The slot is held by an artifact (the hero's sword or armour): nothing goes on or comes off there.</summary>
        public bool IsLocked(EquipSlot slot)
        {
            Combat.HeroArtifacts a = GetComponent<Combat.HeroArtifacts>();
            return a != null && a.LocksSlot(slot);
        }

        /// <summary>The hero's class forbids wearing anything in this slot (e.g. a duelist cannot wear a shield).</summary>
        public bool IsForbidden(EquipSlot slot) => slot == EquipSlot.Shield && Modifier != null && Modifier.ForbidsShield;

        /// <summary>Wears the item; returns what was in that slot before (Item.None if it was empty). A locked or forbidden slot refuses it (it comes back).</summary>
        public Item Equip(Item item)
        {
            if (item.IsEmpty) return Item.None;
            if (IsLocked(item.Slot) || IsForbidden(item.Slot)) return item;
            EnsureBase();
            int s = (int)item.Slot;
            Item old = Slots[s];
            Slots[s] = item;
            Apply();
            return old;
        }

        /// <summary>Takes off what is in the slot and returns it (nothing from a slot an artifact holds).</summary>
        public Item Unequip(EquipSlot slot)
        {
            if (IsLocked(slot)) return Item.None;
            EnsureBase();
            Item old = Slots[(int)slot];
            if (old.IsEmpty) return Item.None;
            Slots[(int)slot] = Item.None;
            Apply();
            return old;
        }

        private void Resolve()
        {
            if (modifier == null) modifier = GetComponent<IStatModifier>();
            if (health == null) health = GetComponent<HealthComponent>();
            if (combat == null) combat = GetComponent<CombatUnit>();
        }

        private void EnsureBase()
        {
            if (baseSet) return;
            Resolve();
            baseSet = true;
            if (health != null) baseHealth = health.MaxHealth;
            if (combat != null) { baseDamage = combat.AttackDamage; baseCooldown = combat.AttackCooldown; baseRange = combat.AttackRange; }
        }

        private void Apply()
        {
            Resolve();
            if (health != null)
            {
                health.SetMaxHealthKeepDamage(MaxHealth);
                health.DamageReduction = DamageReduction;
            }
            if (combat != null)
            {
                combat.Strength = EffectiveStrength; // the characteristic; damage = strength x weapon
                combat.SpeedStrength = Modifier != null ? Modifier.SpeedStrength(EffectiveStrength) : EffectiveStrength;
                combat.SpeedHealth = Modifier != null ? Modifier.SpeedHealth(baseHealth) : baseHealth; // the body's, not the armour's
                bool mustStaff = Modifier != null && Modifier.CastsWithStaff;
                bool canCastStaff = Modifier != null && Modifier.BoltCount > 0;
                combat.BoltCount = canCastStaff && HasStaff ? Modifier.BoltCount : 0;
                combat.FiresBolts = combat.BoltCount > 0;
                combat.NeedsStaff = mustStaff && !HasStaff;
                combat.MeleeTimingOnBow = HasBow && Modifier != null && Modifier.UsesMeleeTimingOnBow;
                combat.InitializeCombatStats(Damage, Cooldown, Range);
                combat.RecalculateSpeed();
            }
            CharacterGear gear = GetComponentInChildren<CharacterGear>(true);
            if (gear != null) gear.Show(this);
            Changed?.Invoke();
            AnyChanged?.Invoke(this);
        }

        /// <summary>Re-shows the gear on the model (after the model was swapped).</summary>
        public void RefreshVisuals()
        {
            CharacterGear gear = GetComponentInChildren<CharacterGear>(true);
            if (gear != null) gear.Show(this);
        }

        // ------------------------------------------------------------------ loot

        private void Start()
        {
            RefreshVisuals();
            if (!DropsLoot || lootHooked) return;
            Resolve();
            if (health == null) return;
            health.OnDeath += DropLoot;
            lootHooked = true;
        }

        private void OnDestroy()
        {
            if (lootHooked && health != null) health.OnDeath -= DropLoot;
        }

        private void DropLoot()
        {
            if (UnityEngine.Random.value > LootChance) return;
            int worn = 0;
            foreach (Item i in Slots) if (!i.IsEmpty) worn++;
            if (worn == 0) return;
            int pick = UnityEngine.Random.Range(0, worn);
            foreach (Item i in Slots)
            {
                if (i.IsEmpty) continue;
                if (pick-- > 0) continue;
                Armory.Instance.Add(i);
                GameSound.At(GameSound.Kind.EquipGear, transform.position);
                StrategyHud.Notify("Трофей: " + i);
                return;
            }
        }
    }
}

namespace BattleOfAges.Crafting
{
    /// <summary>What each kind of unit carries when it appears (its tuned stats already include this kit).</summary>
    public static class StartingKits
    {
        private static Item I(ItemType t, int l) => new Item(t, l);

        /// <summary>The weapon a hero of this class cannot work without: the archer's bow, the mage's staff, as good as what it holds.</summary>
        public static void GiveClassWeapon(Equipment gear, Combat.HeroClass cls)
        {
            if (gear == null) return;
            int lvl = Mathf.Max(1, gear[EquipSlot.Weapon].IsEmpty ? 1 : gear[EquipSlot.Weapon].Level);
            if (Combat.HeroClassRules.UsesBow(cls) && !gear.HasBow) gear.Equip(I(ItemType.Bow, lvl));
            else if (Combat.HeroClassRules.UsesStaff(cls) && !gear.HasStaff) gear.Equip(I(ItemType.Staff, lvl));
        }

        public static Item[] For(HumanoidModelBuilder.HumanType type)
        {
            switch (type)
            {
                case HumanoidModelBuilder.HumanType.KnightGuard:
                    return new[] { I(ItemType.Sword, 1), I(ItemType.Shield, 1), Item.None, I(ItemType.Armor, 1) }; // a start, not a fortress: better gear is made or found
                case HumanoidModelBuilder.HumanType.HeroPlayer:
                    return new[] { I(ItemType.Sword, 0), I(ItemType.Shield, 1) };
                case HumanoidModelBuilder.HumanType.Bandit:
                    return new[] { I(ItemType.Sword, 1), I(ItemType.Armor, 1) };
                case HumanoidModelBuilder.HumanType.Goblin:
                    return new[] { I(ItemType.Axe, 1) };
                case HumanoidModelBuilder.HumanType.Soldier:
                    return new[] { I(ItemType.Sword, 1), I(ItemType.Armor, 1) };
                case HumanoidModelBuilder.HumanType.Captain: // between the knight's start and the general's
                    return new[] { I(ItemType.Sword, 2), I(ItemType.Shield, 2), I(ItemType.Helmet, 1), I(ItemType.Armor, 2) };
                case HumanoidModelBuilder.HumanType.General:
                case HumanoidModelBuilder.HumanType.Warlord:
                    return new[] { I(ItemType.Sword, 3), I(ItemType.Shield, 2), I(ItemType.Helmet, 2), I(ItemType.Armor, 2), I(ItemType.Boots, 1) };
                default: // Villager
                    return new[] { I(ItemType.Axe, 1) };
            }
        }

        private static int campMobs;

        /// <summary>A camp's mob: its type's kit, and every GameBalance.CampArcherEvery-th bandit or goblin an archer.</summary>
        public static Item[] ForCamp(HostileMobType type)
        {
            Item[] kit = For(type);
            if (type == HostileMobType.WarlordGuard || GameBalance.CampArcherEvery <= 0) return kit;
            campMobs++;
            return campMobs % GameBalance.CampArcherEvery == 0 ? AI.UnitStats.ArcherKit(kit) : kit;
        }

        public static Item[] For(HostileMobType type) => For(
            type == HostileMobType.WarlordGuard ? HumanoidModelBuilder.HumanType.Warlord
            : type == HostileMobType.Goblin ? HumanoidModelBuilder.HumanType.Goblin
            : HumanoidModelBuilder.HumanType.Bandit);
    }
}
