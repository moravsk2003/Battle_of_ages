using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.RTS;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// A hero's artifacts (docs/GAME_DESIGN.md §9): one at the start, any number later, effects add up. The sword and the
    /// armour take their gear slot (their numbers replace the worn piece); the rest work from the inventory. One-shot
    /// artifacts are used up. On the hero's death every other artifact falls where it died (ArtifactPickup) and waits
    /// for the new hero; one nobody may pick up any more turns into a shard, and any two shards make one of their two
    /// artifacts (50/50). A second world-changing artifact blows its bearer up.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HeroArtifacts : MonoBehaviour
    {
        [SerializeField] private List<ArtifactType> held = new List<ArtifactType>();
        [SerializeField] private List<ArtifactType> shards = new List<ArtifactType>();
        [SerializeField] private bool startChosen;

        public IReadOnlyList<ArtifactType> Held => held;
        public IReadOnlyList<ArtifactType> Shards => shards;
        /// <summary>The starting artifact has been picked (once, with the class).</summary>
        public bool StartChosen => startChosen;

        public event Action<HeroArtifacts> Changed;

        public bool Has(ArtifactType a) => held.Contains(a);
        public float LifeSteal => Has(ArtifactType.Vampiric) ? GameBalance.VampiricShare : 0f;
        public int LifeStealFlat => Has(ArtifactType.Vampiric) ? GameBalance.VampiricFlat : 0;
        public float XpBonus => Has(ArtifactType.Wisdom) ? GameBalance.WisdomXpBonus : 0f;

        /// <summary>The weapon multiplier with the artifact sword taking the weapon slot (×3.4 melee, ×3 archer/mage).</summary>
        public float WeaponMultiplier(float worn, HeroClass cls = HeroClass.None) =>
            Has(ArtifactType.SwordX5)
                ? (HeroClassRules.IsRangedClass(cls) ? GameBalance.RangedArtifactMultiplier : GameBalance.SwordArtifactMultiplier)
                : worn;
        /// <summary>The damage reduction: the artifact armour set (helmet, chest, gloves, boots, shield) locks all defensive slots at −70%.</summary>
        public float DamageReduction(float wornElsewhere) => Has(ArtifactType.Armor90) ? GameBalance.ArmorArtifactReduction : wornElsewhere;

        /// <summary>The artifact sword and armour set hold their slots: nothing else goes there and they cannot be taken off.</summary>
        public bool LocksSlot(Crafting.EquipSlot slot) =>
            (slot == Crafting.EquipSlot.Weapon && Has(ArtifactType.SwordX5)) || (IsArmourSetSlot(slot) && Has(ArtifactType.Armor90));

        /// <summary>The slots the artifact armour set covers (including the shield: no separate shield can be worn).</summary>
        public static bool IsArmourSetSlot(Crafting.EquipSlot slot) =>
            slot == Crafting.EquipSlot.Helmet || slot == Crafting.EquipSlot.Chest
            || slot == Crafting.EquipSlot.Gloves || slot == Crafting.EquipSlot.Boots
            || slot == Crafting.EquipSlot.Shield;

        private void OnEnable() => HeroSuccession.HeroDied += OnHeroDied;
        private void OnDisable() => HeroSuccession.HeroDied -= OnHeroDied;

        /// <summary>The starting artifact (once).</summary>
        public bool ChooseStart(ArtifactType a)
        {
            if (startChosen) return false;
            startChosen = true;
            Add(a);
            return true;
        }

        /// <summary>Takes an artifact; a second world-changing one blows the bearer up (§9.2).</summary>
        public void Add(ArtifactType a)
        {
            // The ×5 weapon takes the slot and stays: an archer's is a bow, a mage's a staff, whatever it holds now
            if (a == ArtifactType.SwordX5 && !held.Contains(a) && TryGetComponent(out HeroProgress bearer))
                Crafting.StartingKits.GiveClassWeapon(GetComponent<Crafting.Equipment>(), bearer.Class);
            bool newlyMulticlass = a == ArtifactType.Multiclass && !held.Contains(a);
            bool secondWorld = Artifacts.Tier(a) == ArtifactTier.WorldChanging && held.Exists(h => Artifacts.Tier(h) == ArtifactTier.WorldChanging);
            held.Add(a);
            ApplyEffects();
            Changed?.Invoke(this);
            if (newlyMulticlass && TryGetComponent(out HeroProgress hp) && hp.Class != HeroClass.None && !HeroClassRules.IsMulticlass(hp.Class) && !HeroClassRules.IsSpecial(hp.Class)
                && GetComponent<HeroSuccession>() != null)
            {
                UI.StrategyHud.Notify(UI.Loc.Pick("Мультиклас: оберіть другий клас у вікні героя (H)", "Multiclass: choose a second class in the Hero window (H)"));
            }
            if (secondWorld)
            {
                UI.GameSound.At(UI.GameSound.Kind.MeteorImpact, transform.position);
                UI.StrategyHud.Notify("Два світозмінні артефакти — герой вибухнув!");
                GetComponent<HealthComponent>()?.TakeDamage(int.MaxValue / 2, ignoreArmor: true);
            }
        }

        public void AddShard(ArtifactType origin) { shards.Add(origin); Changed?.Invoke(this); }

        /// <summary>Two shards make one of the two artifacts they came from, at random (50/50).</summary>
        public bool CombineShards()
        {
            if (shards.Count < 2) return false;
            ArtifactType a = shards[0], b = shards[1];
            shards.RemoveRange(0, 2);
            Add(UnityEngine.Random.value < 0.5f ? a : b);
            UI.GameSound.Play2D(UI.GameSound.Kind.Artifact);
            return true;
        }

        /// <summary>Uses a one-shot artifact: Full heal (all HP and a moment of invulnerability) or Lightning (magic damage to the nearest enemy).</summary>
        public bool Use(ArtifactType a)
        {
            if (!Artifacts.IsConsumable(a) || !held.Contains(a)) return false;
            HealthComponent hp = GetComponent<HealthComponent>();
            if (hp == null || !hp.IsAlive) return false;
            if (a == ArtifactType.FullHeal)
            {
                hp.Heal(hp.MaxHealth);
                hp.InvulnerableUntil = Time.time + GameBalance.FullHealInvulnerableSeconds; // and a moment nothing hurts
                UI.GameSound.At(UI.GameSound.Kind.Heal, transform.position);
            }
            else
            {
                CombatUnit combat = GetComponent<CombatUnit>();
                int enemy = UnitSpatialGrid.FindNearestEnemy(transform.position, GameBalance.LightningRange,
                                                        combat != null ? combat.Team : UnitSpatialGrid.TeamPlayer);
                if (enemy < 0) { UI.StrategyHud.Notify("Немає ворога поблизу"); return false; }
                HealthComponent target = UnitSpatialGrid.Health(enemy);
                LightningStrike.Show(target.transform.position); // magic: from the sky, through any armour
                if (combat != null) combat.DeliverHit(target, GameBalance.LightningDamage, ignoreArmor: true);
                else target.TakeDamage(GameBalance.LightningDamage, ignoreArmor: true);
            }
            held.Remove(a);
            ApplyEffects();
            Changed?.Invoke(this);
            return true;
        }

        /// <summary>Pushes the effects onto the hero (gear numbers, life steal, Central Empire).</summary>
        public void ApplyEffects()
        {
            CombatUnit combat = GetComponent<CombatUnit>();
            if (combat != null)
            {
                combat.LifeSteal = LifeSteal;
                combat.LifeStealFlat = LifeStealFlat;
            }
            GetComponent<HeroProgress>()?.ApplyStats();
            if (GetComponent<HeroSuccession>() != null)
            {
                CentralEmpire.SetActive(Has(ArtifactType.CentralEmpire), gameObject);
                DemonMode.SetActive(Has(ArtifactType.Demon), gameObject);
            }
        }

        private void OnHeroDied(HeroSuccession s, Vector3 where)
        {
            if (s == null || s.gameObject != gameObject) return;
            int i = 0;
            foreach (ArtifactType a in held)
            {
                if (Artifacts.IsConsumable(a)) continue; // used up with the hero
                Vector3 p = where + Quaternion.Euler(0f, i++ * 72f, 0f) * Vector3.forward * 1.2f;
                // World-changing artifacts (Central Empire, Demon) turn into a shard at once (§9.3)
                bool world = Artifacts.Tier(a) == ArtifactTier.WorldChanging;
                ArtifactPickup.Spawn(a, p, shard: world, owner: world ? null : s);
            }
            held.Clear();
            ApplyEffects();
            Changed?.Invoke(this);
        }

        /// <summary>A loaded save.</summary>
        public void Restore(List<int> savedHeld, List<int> savedShards, bool chosen)
        {
            held.Clear(); shards.Clear();
            if (savedHeld != null) foreach (int a in savedHeld) held.Add((ArtifactType)a);
            if (savedShards != null) foreach (int a in savedShards) shards.Add((ArtifactType)a);
            startChosen = chosen;
            ApplyEffects();
            Changed?.Invoke(this);
        }
    }
}
