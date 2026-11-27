namespace BattleOfAges.Combat
{
    /// <summary>The first artifacts (docs/GAME_DESIGN.md §9.1.1); new values go at the end so saves and network keep their numbers.</summary>
    public enum ArtifactType { Vampiric, SwordX5, Armor90, FullHeal, Lightning, Wisdom, CentralEmpire, Multiclass, Demon }

    public enum ArtifactTier { Common, Legendary, WorldChanging }

    public static class Artifacts
    {
        public static readonly ArtifactType[] All =
        {
            ArtifactType.Vampiric, ArtifactType.SwordX5, ArtifactType.Armor90, ArtifactType.FullHeal,
            ArtifactType.Lightning, ArtifactType.Wisdom, ArtifactType.CentralEmpire, ArtifactType.Multiclass, ArtifactType.Demon
        };

        public static ArtifactTier Tier(ArtifactType a)
        {
            switch (a)
            {
                case ArtifactType.Vampiric: case ArtifactType.SwordX5: case ArtifactType.Armor90: case ArtifactType.Multiclass: return ArtifactTier.Legendary;
                case ArtifactType.CentralEmpire: case ArtifactType.Demon: return ArtifactTier.WorldChanging;
                default: return ArtifactTier.Common;
            }
        }

        /// <summary>Used once, then gone (and never dropped).</summary>
        public static bool IsConsumable(ArtifactType a) => a == ArtifactType.FullHeal || a == ArtifactType.Lightning;

        /// <summary>The name for a bearer of this class: the weapon takes its class's form and multiplier (×3.4 melee, ×3 archer/mage).</summary>
        public static string Name(ArtifactType a, HeroClass cls)
        {
            if (a == ArtifactType.SwordX5 && HeroClassRules.UsesBow(cls)) return UI.Loc.Pick("Лук ×3", "Bow ×3");
            if (a == ArtifactType.SwordX5 && HeroClassRules.UsesStaff(cls)) return UI.Loc.Pick("Посох ×3", "Staff ×3");
            return Name(a);
        }

        public static string Name(ArtifactType a)
        {
            switch (a)
            {
                case ArtifactType.Vampiric: return UI.Loc.Pick("Вампірський", "Vampiric");
                case ArtifactType.SwordX5: return UI.Loc.Pick("Меч ×3,4", "Sword ×3.4");
                case ArtifactType.Armor90: return UI.Loc.Pick("Броня 70%", "Armor 70%");
                case ArtifactType.FullHeal: return UI.Loc.Pick("Повне зцілення", "Full Heal");
                case ArtifactType.Lightning: return UI.Loc.Pick("Блискавка", "Lightning");
                case ArtifactType.Wisdom: return UI.Loc.Pick("Мудрості", "Wisdom");
                case ArtifactType.Multiclass: return UI.Loc.Pick("Мультиклас", "Multiclass");
                case ArtifactType.Demon: return UI.Loc.Pick("Демон", "Demon");
                default: return UI.Loc.Pick("Центральна імперія", "Central Empire");
            }
        }

        public static string Description(ArtifactType a)
        {
            if (UI.Loc.En)
            {
                switch (a)
                {
                    case ArtifactType.Vampiric: return "15% of damage dealt + 1 HP restored on hit";
                    case ArtifactType.SwordX5: return "×3.4 damage for melee, ×3 for archer/mage (occupies weapon slot, cannot be removed)";
                    case ArtifactType.Armor90: return "armor set: −70% incoming damage (helmet, chest, gloves, boots, shield; locked, no extra shield; magic pierces it)";
                    case ArtifactType.FullHeal: return "consumable: restores full HP + 1 s invulnerability";
                    case ArtifactType.Lightning: return "consumable: 250 magic damage to nearest enemy (ignores armor)";
                    case ArtifactType.Wisdom: return "+20% experience";
                    case ArtifactType.Multiclass: return "combination of 2 classes (both skill branches and passives); debuff: −15% starting squad strength and 3–5 units instead of 4–6";
                    case ArtifactType.Demon: return "world-changing: stateless hero (fixed class), 1000 HP & 100 strength, Duelist skills, any weapon (staff fires bolts) & shield; no units, settlement or building; at war with everyone";
                    default: return "starting squad ×1.5 as strong, gear 5/4/3 (hero / warriors / people), nobody works, building is free";
                }
            }
            switch (a)
            {
                case ArtifactType.Vampiric: return "15% завданої шкоди + 1 HP повертається за удар";
                case ArtifactType.SwordX5: return "шкода ×3,4 у ближньому бою, ×3 для лучника й мага (займає слот зброї, не знімається)";
                case ArtifactType.Armor90: return "комплект броні: отримувана шкода −70% (шолом, нагрудник, рукавиці, чоботи й щит; не знімається, іншого щита не вдягнути; магія її пробиває)";
                case ArtifactType.FullHeal: return "одноразовий: миттєво все HP і 1 с невразливості";
                case ArtifactType.Lightning: return "одноразовий: 250 магічної шкоди найближчому ворогу (крізь броню)";
                case ArtifactType.Wisdom: return "+20% досвіду";
                case ArtifactType.Multiclass: return "комбінація 2 класів на вибір (обидві гілки навиків і пасивок); дебаф: −15% стартової сили юнітів країни і 3–5 юнітів замість 4–6";
                case ArtifactType.Demon: return "світозмінний: герой без країни (клас не обирається), 1000 HP і 100 сили, навики Дуелянта, будь-яка зброя (посох пускає кулі) і щит; без юнітів, стоянки й будівництва; воює з усіма";
                default: return "стартовий загін ×1,5 сильніший, спорядження 5/4/3 (герой / воїни / люди), ніхто не працює, будівництво безкоштовне";
            }
        }
    }
}
