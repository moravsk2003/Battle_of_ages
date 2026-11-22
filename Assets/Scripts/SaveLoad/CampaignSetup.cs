using BattleOfAges.Combat;
using BattleOfAges.World;

namespace BattleOfAges.SaveLoad
{
    /// <summary>
    /// What a new campaign is chosen with before it starts (docs/GAME_DESIGN.md §18.2, M1 step 6): the world (seed and
    /// size), how many heroes and how many of them kings, the player's hero class and starting artifact.
    /// </summary>
    public sealed class CampaignSetup
    {
        /// <summary>The world's side in metres: 2 and 3 km for a quick game, no more 24 km (the author's choice, 2026-11-22).</summary>
        public static readonly float[] Sizes = { 2000f, 3000f, 4000f, 8000f, 12000f, 16000f };
        /// <summary>The world the setup window offers first: a small one, the kingdoms near (the author's choice, 2026-11-05).</summary>
        public const float FirstSize = 4000f;
        public static readonly int[] HeroCounts = { 10, 13, 16, 20, 25, 30, 40, 51 }; // 51: fifty kingdoms and the player
        public static readonly float[] KingShares = { 0.5f, 0.75f, 1f };

        /// <summary>The most heroes (the player included) a world of this side has camps for: a 2 km world finds about forty
        /// places (seeds differ), so thirty; from 3 km on all fifty-one fit (WorldSettingsTests).</summary>
        public static int MaxHeroes(float size) => size < 3000f ? 30 : HeroCounts[HeroCounts.Length - 1];

        /// <summary>The hero count index after a step of d (±1) in a world of this side: past the most it holds, round to the start.</summary>
        public static int StepHeroes(int index, int d, float size)
        {
            int n = HeroCounts.Length, next = ((index + d) % n + n) % n;
            if (HeroCounts[next] <= MaxHeroes(size)) return next;
            return d > 0 ? 0 : FitHeroes(next, size);
        }

        /// <summary>The index itself, or the largest count below it that the world holds.</summary>
        public static int FitHeroes(int index, float size)
        {
            while (index > 0 && HeroCounts[index] > MaxHeroes(size)) index--;
            return index;
        }

        /// <summary>0: a random world.</summary>
        public int Seed;
        public float Size = WorldSettings.DefaultSize;
        /// <summary>Heroes in the world, the player's included.</summary>
        public int Heroes = 16;
        public float KingShare = 0.75f;
        /// <summary>None: chosen later in the hero window (as before 0.2.0).</summary>
        public HeroClass Class = HeroClass.None;
        public bool HasArtifact;
        public ArtifactType Artifact;

        public int SeedOrRandom() => Seed != 0 ? Seed : WorldSettings.NewSeed();
    }
}
