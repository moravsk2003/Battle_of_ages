using UnityEngine;
using BattleOfAges.Crafting;
using BattleOfAges.RTS;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// The world-changing Central Empire artifact on the player's hero (docs/GAME_DESIGN.md §9.1.1): every unit wears
    /// gear by its rank (hero 5, warriors and up 4, people 3), nobody works, building and town hall upgrades are free.
    /// The bearer's death destroys the empire: a new world epoch begins (§10.4).
    /// </summary>
    public static class CentralEmpire
    {
        /// <summary>The player's kingdom is the Central Empire now.</summary>
        public static bool Active { get; private set; }
        /// <summary>World epochs opened so far (each fall of the empire opens one).</summary>
        public static int WorldEpoch { get; set; }

        /// <summary>The highest level the world starts with: gear V (ore IV), town hall V, walls V.</summary>
        public const int FirstLevel = 5;
        /// <summary>The highest absolute level anything may reach (arrays and clamps are this long).</summary>
        public const int TopLevel = ItemStatCalculator.MAX_LEVEL;

        /// <summary>
        /// The highest gear, town hall and wall level the world's epoch opens (§10.4, the author's word 2026-11-22):
        /// V at the start, each fall of the empire one more (epoch 1: VI — gear on ore V, hall VI, walls VI).
        /// </summary>
        public static int OpenLevel => Mathf.Clamp(FirstLevel + WorldEpoch, FirstLevel, TopLevel);

        /// <summary>Why the next level is shut (empty when it is open).</summary>
        public static string ShutReason(int level) => level <= OpenLevel ? "" : level > TopLevel
            ? UI.Loc.Pick("Найвищий рівень", "Maximum level")
            : UI.Loc.Pick($"Рівень {ItemTypeNames.Roman(level)} відкриє нова епоха світу (падіння Центральної імперії)",
                          $"Level {ItemTypeNames.Roman(level)} opens with a new world epoch (the fall of the Central Empire)");

        /// <summary>The empire fell (its emperor died, the player's or an NPC's): a new world epoch, one level more.</summary>
        public static void OpenNewEpoch()
        {
            WorldEpoch++;
            UI.GameSound.Play2D(UI.GameSound.Kind.RaiderHorn);
            UI.StrategyHud.Notify(EpochNews());
        }

        /// <summary>A guest takes its host's epoch (the host's world is the one that counts).</summary>
        public static void TakeEpoch(int epoch)
        {
            if (epoch <= WorldEpoch) return;
            WorldEpoch = epoch;
            UI.GameSound.Play2D(UI.GameSound.Kind.RaiderHorn);
            UI.StrategyHud.Notify(EpochNews());
        }

        private static string EpochNews()
        {
            string lvl = ItemTypeNames.Roman(OpenLevel);
            return UI.Loc.Pick($"Центральну імперію знищено — настала нова епоха світу ({WorldEpoch}): відкрито рівень {lvl} спорядження, ратуші й стін",
                               $"The Central Empire has fallen — a new world epoch ({WorldEpoch}): level {lvl} gear, town halls and walls are open");
        }

        public static void SetActive(bool on, GameObject hero)
        {
            if (on == Active) return;
            Active = on;
            if (on)
            {
                if (hero != null) Outfit(hero, GameBalance.EmpireHeroGear);
                foreach (RtsUnit u in UnitRegistry.ActiveUnits) if (u != null) ApplyTo(u.gameObject);
                UI.GameSound.Play2D(UI.GameSound.Kind.Fanfare);
                UI.StrategyHud.Notify("Центральна імперія: усе військо в спорядженні, будівництво безкоштовне");
                Conquests = 0; EpochByConquest = false; // a new empire (made whole from shards) counts its own (a save sets them after)
            }
            else EmpireFell();
        }

        // ------------------------------------------------------------------ the two triggers of an epoch (§9.1.1)

        /// <summary>Kingdoms the empire of now (the player's or an NPC's) has destroyed.</summary>
        public static int Conquests { get; set; }
        /// <summary>This empire's conquests opened the epoch already: its fall opens none more (both triggers, whichever first).</summary>
        public static bool EpochByConquest { get; set; }

        /// <summary>Kingdoms the empire must destroy for a new epoch: GameBalance.EmpireConquestShare of the world's (at least one).</summary>
        public static int ConquestsForEpoch(int worldKingdoms) => Mathf.Max(1, Mathf.CeilToInt(GameBalance.EmpireConquestShare * worldKingdoms - 0.0001f));

        /// <summary>The empire destroyed a kingdom: at 20% of the world's (worldKingdoms, the empire not counted) a new epoch begins.</summary>
        public static void EmpireConquered(int worldKingdoms)
        {
            Conquests++;
            if (EpochByConquest || Conquests < ConquestsForEpoch(worldKingdoms)) return;
            EpochByConquest = true;
            WorldEpoch++;
            UI.GameSound.Play2D(UI.GameSound.Kind.RaiderHorn);
            string lvl = ItemTypeNames.Roman(OpenLevel);
            UI.StrategyHud.Notify(UI.Loc.Pick($"Центральна імперія знищила {Conquests} королівств — настала нова епоха світу ({WorldEpoch}): відкрито рівень {lvl}",
                                              $"The Central Empire has destroyed {Conquests} kingdoms — a new world epoch ({WorldEpoch}): level {lvl} is open"));
        }

        /// <summary>The empire fell: a new epoch, unless its conquests opened one already; the next empire counts afresh.</summary>
        public static void EmpireFell()
        {
            if (!EpochByConquest) OpenNewEpoch();
            Conquests = 0;
            EpochByConquest = false;
        }

        /// <summary>A unit of the empire: gear by its rank, and it does not work.</summary>
        public static void ApplyTo(GameObject unit)
        {
            if (!Active || unit == null) return;
            UnitProgress p = unit.GetComponent<UnitProgress>();
            Outfit(unit, p != null && p.Rank != UnitRank.Person ? GameBalance.EmpireSoldierGear : GameBalance.EmpirePersonGear);
            NpcResourceGatherer job = unit.GetComponent<NpcResourceGatherer>();
            if (job != null) job.SetGatherDirective(GatherDirective.Idle);
        }

        private static void Outfit(GameObject unit, int level)
        {
            Equipment gear = unit.GetComponent<Equipment>();
            if (gear == null) return;
            gear.LoadSlots(new[]
            {
                new Item(ItemType.Sword, level), new Item(ItemType.Shield, level), new Item(ItemType.Helmet, level),
                new Item(ItemType.Armor, level), new Item(ItemType.Gloves, level), new Item(ItemType.Boots, level)
            });
        }

        /// <summary>The world's empire under an NPC emperor fell: a new epoch, as with the player's (§9.1.1).</summary>
        public static void NpcEmpireFell() => EmpireFell();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Active = false; WorldEpoch = 0; Conquests = 0; EpochByConquest = false; }
    }
}
