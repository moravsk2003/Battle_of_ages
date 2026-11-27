using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.RTS;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// The world-changing Demon artifact on the player's hero (docs/GAME_DESIGN.md §9.1.1):
    /// fixed class (HeroClass.Demon), 1000 base HP &amp; 100 base strength, Duelist skills, can use every weapon (staff
    /// fires 5 homing bolts) and a shield; no starting units, no settlement or building; at permanent war with everyone.
    /// When the player does not pick it, one wandering NPC Demon spawns in the world (KingdomRealm).
    /// </summary>
    public static class DemonMode
    {
        /// <summary>The player's hero holds the Demon artifact now (no country, no building, global war).</summary>
        public static bool Active { get; private set; }

        public static void SetActive(bool on, GameObject hero)
        {
            if (on == Active)
            {
                if (on)
                {
                    Diplomacy.SetWorldEnemy(UnitSpatialGrid.TeamPlayer, true);
                    if (hero != null) hero.GetComponent<HeroProgress>()?.ForceDemonClass();
                }
                return;
            }
            Active = on;
            Diplomacy.SetWorldEnemy(UnitSpatialGrid.TeamPlayer, on);
            if (on)
            {
                if (hero != null) hero.GetComponent<HeroProgress>()?.ForceDemonClass();
                UI.GameSound.Play2D(UI.GameSound.Kind.RaiderHorn);
                UI.StrategyHud.Notify(UI.Loc.Pick(
                    "Демон: 1000 HP і 100 сили, без країни — увесь світ проти вас!",
                    "Demon: 1000 HP and 100 strength, no country — the entire world is against you!"));
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Active = false; }
    }
}
