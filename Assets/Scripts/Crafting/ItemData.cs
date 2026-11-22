using System;
using UnityEngine;

namespace BattleOfAges.Crafting
{
    public enum ItemType
    {
        Sword,    // Меч
        Bow,      // Лук
        Armor,    // Броня
        Axe,      // Сокира
        Pickaxe,  // Кайло
        Shield,   // Щит
        Helmet,   // Шолом
        Gloves,   // Рукавиці
        Boots,    // Чоботи
        Staff,    // Посох (the mage's weapon; added last so saved items keep their numbers)
        Backpack, // Рюкзак (in the chest slot instead of armour: a worker carries its level more, GameBalance.CarryBase)
        Crossbow  // Арбалет (opened by the first world epoch; no levels: GameBalance.CrossbowDamage whoever shoots)
    }

    /// <summary>Where an item is worn. Weapon holds the sword, bow, crossbow, staff, axe or pickaxe; Chest the armour or a backpack.</summary>
    public enum EquipSlot { Weapon, Shield, Helmet, Chest, Gloves, Boots }

    /// <summary>An item: type + level (0..5; level 0 is the hero's plain starting sword). default(Item) = an empty slot.</summary>
    [Serializable]
    public struct Item : IEquatable<Item>
    {
        public ItemType Type;
        public int Level;
        public bool Present;

        public Item(ItemType type, int level) { Type = type; Level = Mathf.Clamp(level, 0, ItemStatCalculator.MAX_LEVEL); Present = true; }
        public static readonly Item None = default;
        public bool IsEmpty => !Present;
        public EquipSlot Slot => ItemTypeNames.SlotOf(Type);
        public bool Equals(Item o) => Present == o.Present && (!Present || (Type == o.Type && Level == o.Level));
        public override bool Equals(object o) => o is Item i && Equals(i);
        public override int GetHashCode() => Present ? (int)Type * 16 + Level + 1 : 0;
        public override string ToString() => IsEmpty ? "—" : ItemTypeNames.HasLevels(Type) ? ItemTypeNames.Display(Type) + " " + ItemTypeNames.Roman(Level) : ItemTypeNames.Display(Type);
    }

    public static class ItemTypeNames
    {
        public static readonly ItemType[] All =
            { ItemType.Sword, ItemType.Bow, ItemType.Staff, ItemType.Axe, ItemType.Pickaxe, ItemType.Shield, ItemType.Helmet, ItemType.Armor, ItemType.Gloves, ItemType.Boots, ItemType.Backpack, ItemType.Crossbow };

        /// <summary>A crossbow is one item with no levels (it is always made and kept at level I).</summary>
        public static bool HasLevels(ItemType t) => t != ItemType.Crossbow;

        /// <summary>The workbench can make it now: the crossbow from the first world epoch (§10.4), the rest always.</summary>
        public static bool Open(ItemType t) => t != ItemType.Crossbow || Combat.CentralEmpire.WorldEpoch >= Combat.GameBalance.CrossbowEpoch;

        /// <summary>The item's name as cards and tips write it: material, type and level (a crossbow just its name).</summary>
        public static string FullName(ItemType t, int level) => HasLevels(t)
            ? $"{MaterialName(t, level)} {Display(t).ToLowerInvariant()} {Roman(level)}"
            : Display(t);
        public static readonly EquipSlot[] Slots =
            { EquipSlot.Weapon, EquipSlot.Shield, EquipSlot.Helmet, EquipSlot.Chest, EquipSlot.Gloves, EquipSlot.Boots };

        /// <summary>Localized display name of an item type.</summary>
        public static string Display(ItemType t)
        {
            switch (t)
            {
                case ItemType.Sword: return UI.Loc.Pick("Меч", "Sword");
                case ItemType.Bow: return UI.Loc.Pick("Лук", "Bow");
                case ItemType.Staff: return UI.Loc.Pick("Посох", "Staff");
                case ItemType.Armor: return UI.Loc.Pick("Нагрудник", "Chestplate");
                case ItemType.Axe: return UI.Loc.Pick("Сокира", "Axe");
                case ItemType.Pickaxe: return UI.Loc.Pick("Кайло", "Pickaxe");
                case ItemType.Shield: return UI.Loc.Pick("Щит", "Shield");
                case ItemType.Helmet: return UI.Loc.Pick("Шолом", "Helmet");
                case ItemType.Gloves: return UI.Loc.Pick("Рукавиці", "Gloves");
                case ItemType.Backpack: return UI.Loc.Pick("Рюкзак", "Backpack");
                case ItemType.Crossbow: return UI.Loc.Pick("Арбалет", "Crossbow");
                default: return UI.Loc.Pick("Чоботи", "Boots");
            }
        }

        public static string SlotName(EquipSlot s)
        {
            switch (s)
            {
                case EquipSlot.Weapon: return UI.Loc.Pick("Зброя", "Weapon");
                case EquipSlot.Shield: return UI.Loc.Pick("Щит", "Shield");
                case EquipSlot.Helmet: return UI.Loc.Pick("Шолом", "Helmet");
                case EquipSlot.Chest: return UI.Loc.Pick("Нагрудник", "Chest");
                case EquipSlot.Gloves: return UI.Loc.Pick("Рукавиці", "Gloves");
                default: return UI.Loc.Pick("Чоботи", "Boots");
            }
        }

        public static EquipSlot SlotOf(ItemType t)
        {
            switch (t)
            {
                case ItemType.Shield: return EquipSlot.Shield;
                case ItemType.Helmet: return EquipSlot.Helmet;
                case ItemType.Armor: case ItemType.Backpack: return EquipSlot.Chest;
                case ItemType.Gloves: return EquipSlot.Gloves;
                case ItemType.Boots: return EquipSlot.Boots;
                default: return EquipSlot.Weapon;
            }
        }

        private static readonly string[] RomanNumerals =
            { "0", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII", "XIII", "XIV", "XV", "XVI", "XVII", "XVIII", "XIX", "XX" };

        /// <summary>A level (and an ore tier) in Roman numerals, 0 .. XX (the levels world epochs can open); empty above (callers write digits).</summary>
        public static string Roman(int level) => level >= 0 && level < RomanNumerals.Length ? RomanNumerals[level] : "";

        /// <summary>What a level is made of (the look on the model follows it).</summary>
        public static string MaterialName(ItemType t, int level)
        {
            bool wood = t == ItemType.Bow || t == ItemType.Shield || t == ItemType.Staff || t == ItemType.Crossbow;
            if (t == ItemType.Backpack) return BackpackMaterial(level);
            int lvl = Mathf.Clamp(level, 0, ItemStatCalculator.MAX_LEVEL);
            if (UI.Loc.En)
            {
                switch (lvl)
                {
                    case 0: return "Plain";
                    case 1: return wood ? "Simple" : t == ItemType.Armor || t == ItemType.Helmet || t == ItemType.Gloves || t == ItemType.Boots ? "Leather" : "Bronze";
                    case 2: return "Iron";
                    case 3: return "Steel";
                    case 4: return "Blackened Steel";
                    case 5: return "Gilded";
                    case 6: return "Adamantite";
                    default: return "Runic";
                }
            }
            string stem;
            switch (lvl)
            {
                case 0: stem = "Звичайн"; break; // the hero's plain iron sword
                case 1: stem = wood ? "Прост" : t == ItemType.Armor || t == ItemType.Helmet || t == ItemType.Gloves || t == ItemType.Boots ? "Шкірян" : "Бронзов"; break;
                case 2: stem = "Залізн"; break;
                case 3: stem = "Сталев"; break;
                case 4: stem = "Воронован"; break;
                case 5: stem = "Позолочен"; break;
                case 6: stem = "Адамантитов"; break; // level VI: ore V, adamantite (the first new epoch)
                default: stem = "Рунічн"; break;
            }
            // agrees with the noun: сокира (f), кайло (n), рукавиці / чоботи (pl), the rest (m)
            string ending = t == ItemType.Axe ? "а" : t == ItemType.Pickaxe ? "е" : t == ItemType.Gloves || t == ItemType.Boots ? "і" : "ий";
            return stem + ending;
        }

        /// <summary>A backpack is sewn, not forged: canvas, leather, then leather bound in the level's metal.</summary>
        private static string BackpackMaterial(int level)
        {
            if (UI.Loc.En) return level <= 1 ? "Canvas" : level == 2 ? "Leather" : level == 3 ? "Iron-bound" : level == 4 ? "Steel-bound" : level == 5 ? "Gilded" : level == 6 ? "Adamantite" : "Runic";
            return level <= 1 ? "Полотняний" : level == 2 ? "Шкіряний" : level == 3 ? "Окутий" : level == 4 ? "Сталевий" : level == 5 ? "Позолочений" : level == 6 ? "Адамантитовий" : "Рунічний";
        }

        /// <summary>One line of what the item gives, for tooltips and recipe cards.</summary>
        public static string Describe(Item item)
        {
            int l = ItemStatCalculator.ClampLevel(item.Level);
            if (item.Type == ItemType.Backpack)
                return UI.Loc.Pick($"робітник носить {ItemStatCalculator.CarryCapacity(item)} замість {Combat.GameBalance.CarryBase} (дерево, руда); замість нагрудника",
                                   $"a worker carries {ItemStatCalculator.CarryCapacity(item)} instead of {Combat.GameBalance.CarryBase} (wood, ore); worn instead of a chestplate");
            if (item.Type == ItemType.Crossbow)
                return UI.Loc.Pick($"завжди {Combat.GameBalance.CrossbowDamage} шкоди, хоч би хто стріляв; дальність {ItemStatCalculator.BOW_RANGE:0} м, перезарядка повільна",
                                   $"always {Combat.GameBalance.CrossbowDamage} damage whoever shoots; range {ItemStatCalculator.BOW_RANGE:0} m, slow to reload");
            if (UI.Loc.En)
            {
                switch (item.Type)
                {
                    case ItemType.Sword: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% damage, fast strikes";
                    case ItemType.Bow: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% damage, range {ItemStatCalculator.BOW_RANGE:0} m";
                    case ItemType.Staff: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% damage; mage attacks with a staff only";
                    case ItemType.Axe: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% damage, chopping ×{ItemStatCalculator.CalculateToolEfficiency(l):0.##}";
                    case ItemType.Pickaxe: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% damage, mining ×{ItemStatCalculator.CalculateToolEfficiency(l):0.##}" + (l >= 3 ? ", ×2 ore from surface pebbles" : "");
                    case ItemType.Armor: return $"-{Pct(ItemStatCalculator.DamageReduction(item))}% incoming damage, +{Pct(ItemStatCalculator.HealthBonus(item))}% health";
                    case ItemType.Gloves: return $"-{Pct(ItemStatCalculator.DamageReduction(item))}% incoming damage, strikes {Pct(1f - ItemStatCalculator.CooldownMultiplier(item))}% faster";
                    default: return $"-{Pct(ItemStatCalculator.DamageReduction(item))}% incoming damage";
                }
            }
            switch (item.Type)
            {
                case ItemType.Sword: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% шкоди, швидкі удари";
                case ItemType.Bow: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% шкоди, дальність {ItemStatCalculator.BOW_RANGE:0} м";
                case ItemType.Staff: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% шкоди; маг б'є лише з посохом";
                case ItemType.Axe: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% шкоди, рубка ×{ItemStatCalculator.CalculateToolEfficiency(l):0.##}";
                case ItemType.Pickaxe: return $"+{Pct(ItemStatCalculator.WeaponDamageMultiplier(item) - 1f)}% шкоди, видобуток ×{ItemStatCalculator.CalculateToolEfficiency(l):0.##}" + (l >= 3 ? ", камінці на землі ×2" : "");
                case ItemType.Armor: return $"-{Pct(ItemStatCalculator.DamageReduction(item))}% шкоди, +{Pct(ItemStatCalculator.HealthBonus(item))}% здоров'я";
                case ItemType.Gloves: return $"-{Pct(ItemStatCalculator.DamageReduction(item))}% шкоди, удари швидші на {Pct(1f - ItemStatCalculator.CooldownMultiplier(item))}%";
                default: return $"-{Pct(ItemStatCalculator.DamageReduction(item))}% шкоди";
            }
        }

        private static int Pct(float f) => Mathf.RoundToInt(f * 100f);
    }

    /// <summary>
    /// Pure mathematical calculation engine for Item Scaling (Levels 1 to 5) and Combat Defense.
    /// Fully covered by EditMode Unit Tests.
    /// </summary>
    public static class ItemStatCalculator
    {
        public const int MIN_LEVEL = 1;
        /// <summary>The absolute cap of item levels; what can be made now is Combat.CentralEmpire.OpenLevel (V, +1 an epoch).</summary>
        public const int MAX_LEVEL = 20;
        /// <summary>The highest level the world's epoch lets anyone make (§10.4).</summary>
        public static int OpenMaxLevel => Combat.CentralEmpire.OpenLevel;

        // Sword: +20% damage per level (+0.20 * level)
        public const float SWORD_BASE_DAMAGE = 25.0f;
        public const float SWORD_SCALING_PER_LEVEL = 0.20f;

        // Armor: 10% damage reduction per level (10% * level)
        public const float ARMOR_SCALING_PER_LEVEL = 0.10f;

        // Bow: +20% damage per level (+0.20 * level)
        public const float BOW_BASE_DAMAGE = 20.0f;
        public const float BOW_SCALING_PER_LEVEL = 0.20f;

        // Tools: +25% efficiency per level (+0.25 * level)
        public const float TOOL_BASE_EFFICIENCY = 1.0f;
        public const float TOOL_SCALING_PER_LEVEL = 0.25f;

        public static int ClampLevel(int level)
        {
            return Mathf.Clamp(level, MIN_LEVEL, MAX_LEVEL);
        }

        public static float CalculateSwordDamage(int level, float baseDamage = SWORD_BASE_DAMAGE)
        {
            int lvl = ClampLevel(level);
            return baseDamage * (1.0f + SWORD_SCALING_PER_LEVEL * lvl);
        }

        public static float CalculateArmorReductionPercent(int level)
        {
            int lvl = ClampLevel(level);
            return Mathf.Clamp(ARMOR_SCALING_PER_LEVEL * lvl, 0.0f, 0.80f);
        }

        public static float CalculateBowDamage(int level, float baseDamage = BOW_BASE_DAMAGE)
        {
            int lvl = ClampLevel(level);
            return baseDamage * (1.0f + BOW_SCALING_PER_LEVEL * lvl);
        }

        public static float CalculateToolEfficiency(int level, float baseEfficiency = TOOL_BASE_EFFICIENCY)
        {
            int lvl = ClampLevel(level);
            return baseEfficiency * (1.0f + TOOL_SCALING_PER_LEVEL * lvl);
        }

        public static int CalculateWoodCost(ItemType type, int level)
        {
            if (PricedAsSword(type, out float factor)) return Mathf.CeilToInt(CalculateWoodCost(ItemType.Sword, level) * factor);
            int lvl = ClampLevel(level);
            int baseCost;
            switch (type)
            {
                case ItemType.Sword: case ItemType.Armor: baseCost = 3; break;
                case ItemType.Helmet: case ItemType.Gloves: case ItemType.Boots: baseCost = 2; break;
                case ItemType.Shield: baseCost = 6; break;
                case ItemType.Backpack: baseCost = 3; break;
                case ItemType.Crossbow: return Combat.GameBalance.CrossbowWood;
                default: baseCost = 5; break; // axe, pickaxe
            }
            return (baseCost + (lvl - 1) * 2) * Combat.GameBalance.WoodPrice; // (wood doubled for everything, GameBalance.WoodPrice)
        }

        public static int CalculateOreCost(ItemType type, int level)
        {
            if (PricedAsSword(type, out float factor)) return Mathf.CeilToInt(CalculateOreCost(ItemType.Sword, level) * factor);
            // The same at every level (the author's word, 2026-11-15): a higher level asks for a higher tier of ore, not more of it
            switch (type)
            {
                case ItemType.Sword: return 3;
                case ItemType.Helmet: return 5;
                case ItemType.Shield: return 2;
                case ItemType.Armor: return 6;
                case ItemType.Gloves: case ItemType.Boots: return 4;
                case ItemType.Backpack: return 2;
                case ItemType.Crossbow: return Combat.GameBalance.CrossbowOre1; // (and CrossbowOre0 of any tier: Recipe)
                default: return 3; // axe, pickaxe
            }
        }

        /// <summary>
        /// What making the item takes: wood, ore pieces of a minimum tier, and for the crossbow a second line of ore
        /// (author's word 2026-11-22: 5 wood, 3 ore of tier I+, 2 ore of any tier). Pay the higher tier first.
        /// </summary>
        public struct Cost { public int Wood, Ore, Tier, Ore2, Tier2; }

        public static Cost Recipe(ItemType type, int level)
        {
            if (type == ItemType.Crossbow)
                return new Cost { Wood = Combat.GameBalance.CrossbowWood, Ore = Combat.GameBalance.CrossbowOre1, Tier = 1, Ore2 = Combat.GameBalance.CrossbowOre0, Tier2 = 0 };
            return new Cost { Wood = CalculateWoodCost(type, level), Ore = CalculateOreCost(type, level), Tier = CalculateRequiredOreTier(level), Ore2 = 0, Tier2 = 0 };
        }

        /// <summary>The stock covers the cost (the second line may also be paid with ore left of the first's tier).</summary>
        public static bool Covers(Resources.ResourceManager rm, Cost c) =>
            rm == null || (rm.WoodCount >= c.Wood && rm.GetOreCountAtLeast(c.Tier) >= c.Ore
                           && (c.Ore2 <= 0 || rm.GetOreCountAtLeast(c.Tier2) >= c.Ore2 + (c.Tier2 <= c.Tier ? c.Ore : 0)));

        public static void Pay(Resources.ResourceManager rm, Cost c)
        {
            if (rm == null) return;
            rm.ConsumeResource(Resources.ResourceType.Wood, c.Wood);
            rm.ConsumeOreAtLeast(c.Tier, c.Ore);
            if (c.Ore2 > 0) rm.ConsumeOreAtLeast(c.Tier2, c.Ore2);
        }

        public static void Refund(Resources.ResourceManager rm, Cost c)
        {
            if (rm == null) return;
            rm.AddResource(Resources.ResourceType.Wood, c.Wood);
            rm.AddOre(c.Tier, c.Ore);
            if (c.Ore2 > 0) rm.AddOre(c.Tier2, c.Ore2);
        }

        /// <summary>Wood or ore a worker carries per trip: GameBalance.CarryBase, a backpack its level more.</summary>
        public static int CarryCapacity(Item chest) =>
            Combat.GameBalance.CarryBase + (!chest.IsEmpty && chest.Type == ItemType.Backpack ? Mathf.Max(1, chest.Level) : 0);

        /// <summary>A bow costs 1.5 swords, a staff 2 (GameBalance.BowCostFactor / StaffCostFactor).</summary>
        private static bool PricedAsSword(ItemType type, out float factor)
        {
            factor = type == ItemType.Bow ? Combat.GameBalance.BowCostFactor : type == ItemType.Staff ? Combat.GameBalance.StaffCostFactor : 1f;
            return type == ItemType.Bow || type == ItemType.Staff;
        }

        // ------------------------------------------------------------------ equipment effects (Equipment component)

        public const float SWORD_DAMAGE_PER_LEVEL = 0.2f;
        public const float BOW_RANGE = 12f;
        public const float MAX_DAMAGE_REDUCTION = 0.6f;

        /// <summary>Attack damage multiplier of the item in the weapon slot (1 for anything else).</summary>
        public static float WeaponDamageMultiplier(Item item)
        {
            if (item.IsEmpty) return 1f;
            int l = ClampLevel(item.Level);
            switch (item.Type)
            {
                case ItemType.Sword: case ItemType.Staff: return 1f + SWORD_DAMAGE_PER_LEVEL * Mathf.Clamp(item.Level, 0, MAX_LEVEL); // +20% per level: 0 = x1, V = x2
                case ItemType.Bow: return 1.1f + 0.1f * l;      // +20% .. +60%, at range
                case ItemType.Axe: return 1.15f + 0.05f * l;    // +20% .. +40%
                case ItemType.Pickaxe: return 1.1f + 0.05f * l; // +15% .. +35%
                default: return 1f;
            }
        }

        /// <summary>Attack cooldown multiplier: light weapons and gloves speed the swings up.</summary>
        public static float CooldownMultiplier(Item item)
        {
            if (item.IsEmpty) return 1f;
            int l = ClampLevel(item.Level);
            switch (item.Type)
            {
                case ItemType.Sword: return 0.85f;
                case ItemType.Bow: return 1.7f; // twice as slow as a sword for everyone (docs/GAME_DESIGN.md §8.1)
                case ItemType.Crossbow: return Combat.GameBalance.CrossbowCooldown; // twice the bow's: slow to reload
                case ItemType.Gloves: return 1f - 0.03f * l;
                default: return 1f;
            }
        }

        /// <summary>Share of every incoming hit an armour piece absorbs; pieces add up (capped at MAX_DAMAGE_REDUCTION).</summary>
        public static float DamageReduction(Item item)
        {
            if (item.IsEmpty) return 0f;
            int l = ClampLevel(item.Level);
            switch (item.Type)
            {
                case ItemType.Armor: return 0.04f * l;  // up to 20%
                case ItemType.Shield: return 0.03f * l; // up to 15%
                case ItemType.Helmet: return 0.02f * l; // up to 10%
                case ItemType.Gloves: return 0.01f * l;
                case ItemType.Boots: return 0.01f * l;
                default: return 0f;
            }
        }

        /// <summary>Extra max health (share of the base) from the chest piece.</summary>
        public static float HealthBonus(Item item) => item.IsEmpty || item.Type != ItemType.Armor ? 0f : 0.06f * ClampLevel(item.Level);

        public static int CalculateRequiredOreTier(int level)
        {
            int lvl = ClampLevel(level);
            return lvl - 1; // Lvl 1: Tier 0, Lvl 2: Tier 1 ... Lvl 5: Tier 4 (any higher ore also counts)
        }

        public static float CalculateCraftTime(ItemType type, int level)
        {
            int lvl = ClampLevel(level);
            float baseTime = 3.0f;
            return baseTime + (lvl - 1) * 1.5f;
        }

        /// <summary>
        /// Calculates damage received after armor defense reduction:
        /// DamageReduction = 10% * ArmorLevel (e.g. Lvl 1 = 10%, Lvl 2 = 20%, ..., Lvl 5 = 50%)
        /// EffectiveDamage = max(1, RawDamage * (1 - 0.10 * ArmorLevel))
        /// </summary>
        public static int CalculateEffectiveDamageAgainstArmorLevel(int rawDamage, int armorLevel)
        {
            if (rawDamage <= 0) return 0;
            if (armorLevel <= 0) return rawDamage;

            float reduction = CalculateArmorReductionPercent(armorLevel);
            float effective = rawDamage * (1.0f - reduction);

            return Mathf.Max(1, Mathf.RoundToInt(effective));
        }

        public const float HIGH_GROUND_THRESHOLD_Y = 1.2f;
        public const float HIGH_GROUND_DAMAGE_MULTIPLIER = 1.10f; // +10% damage bonus from high ground / walls

        public static int CalculateDamageWithHighGround(int baseDamage, float attackerY, float targetY)
        {
            if (baseDamage <= 0) return 0;
            if (attackerY > targetY + HIGH_GROUND_THRESHOLD_Y)
            {
                return Mathf.RoundToInt(baseDamage * HIGH_GROUND_DAMAGE_MULTIPLIER);
            }
            return baseDamage;
        }
    }
}
