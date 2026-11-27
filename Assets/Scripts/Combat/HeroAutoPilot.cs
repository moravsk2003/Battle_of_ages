using UnityEngine;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// How a hero not led by a player grows and fights (NPC kings, the balance sims; docs/GAME_DESIGN.md §8.1, §12).
    /// Attributes: the tank all into HP, the classless hero by turns, the others all into strength. Skills: the tank
    /// Regeneration (start and a point), Instant heal to the top, then Regeneration; the archer Long shot, then Piercing
    /// arrow; the mage Fire fan, then Meteor; the DD Dash, then Critical hit.
    /// </summary>
    public static class HeroAutoPilot
    {
        /// <summary>Spends every free attribute and skill point the usual way of its class.</summary>
        public static void SpendPoints(GameObject go)
        {
            HeroProgress hero = go.GetComponent<HeroProgress>();
            HeroSkills skills = go.GetComponent<HeroSkills>();
            if (hero == null) return;
            HeroClass cls = hero.Class;
            bool pureTank = cls == HeroClass.Tank;
            bool alternating = cls == HeroClass.None || (HeroClassRules.IsMulticlass(cls) && HeroClassRules.Has(cls, HeroClass.Tank));
            for (int i = hero.StrengthPoints + hero.HealthPoints; hero.AttributePoints > 0; i++)
            {
                bool health = pureTank || (alternating && i % 2 == 1);
                if (!(health ? hero.SpendOnHealth() : hero.SpendOnStrength())) break;
            }
            if (skills == null) return;
            for (int guard = 0; hero.SkillPoints > 0 && guard < 50; guard++)
            {
                bool learnt =
                    (HeroClassRules.Has(cls, HeroClass.Mage) && (skills.LearnFireFan() || skills.LearnMeteor()))
                    || (HeroClassRules.Has(cls, HeroClass.Archer) && (skills.LearnLongShot() || skills.LearnPierce()))
                    || (HeroClassRules.HasSkillBranch(cls, HeroClass.Dd) && (skills.LearnDash() || skills.LearnCriticalHit()))
                    || (HeroClassRules.Has(cls, HeroClass.Tank) && (skills.LearnRegenStart() || (!skills.CanLearnHeal && skills.LearnRegenMax()) || skills.LearnHeal() || skills.LearnRegenMax()));
                if (!learnt) break;
            }
        }

        /// <summary>Triggers consumable artifacts (FullHeal below 30% HP, Lightning when an enemy is in range).</summary>
        public static void UseArtifacts(CombatUnit me, HealthComponent self, HealthComponent target)
        {
            if (me == null || self == null || !self.IsAlive || !me.TryGetComponent(out HeroArtifacts bag)) return;
            if (bag.Has(ArtifactType.FullHeal) && self.CurrentHealth <= Mathf.Max(1, Mathf.RoundToInt(self.MaxHealth * 0.30f)))
                bag.Use(ArtifactType.FullHeal);
            if (bag.Has(ArtifactType.Lightning) && target != null && target.IsAlive
                && (target.transform.position - me.transform.position).sqrMagnitude <= GameBalance.LightningRange * GameBalance.LightningRange)
                bag.Use(ArtifactType.Lightning);
        }

        /// <summary>
        /// The class's active skill when it pays, against this target: the tank heals below half HP, the mage casts at a
        /// target in range (the meteor, else the fan), the archer makes its next shot a piercing one, the DD dashes at a
        /// target still far away and makes its next swing critical.
        /// </summary>
        public static void UseSkills(CombatUnit me, HealthComponent self, HealthComponent target)
        {
            if (me == null || target == null || !target.IsAlive) return;
            UseArtifacts(me, self, target);
            HeroSkills skills = me.GetComponent<HeroSkills>();
            HeroProgress hero = me.GetComponent<HeroProgress>();
            if (skills == null || hero == null || !skills.HasActive) return;
            Vector3 to = target.transform.position - me.transform.position;
            float d = to.magnitude, reach = me.AttackRange;
            if (self != null && self.CurrentHealth < self.MaxHealth / 2) skills.UseActiveKind(ActiveSkillKind.Heal, to);
            if (d > reach + 3f) skills.UseActiveKind(ActiveSkillKind.Dash, to);
            if (d <= reach + 0.5f && me.CanAttack)
            {
                skills.UseActiveKind(ActiveSkillKind.PiercingArrow, to);
                skills.UseActiveKind(ActiveSkillKind.CriticalHit, to);
            }
            if (d <= reach && me.CanAttack)
            {
                if (!skills.UseActiveKind(ActiveSkillKind.Meteor, to)) skills.UseActiveKind(ActiveSkillKind.FireFan, to);
            }
        }
    }
}
