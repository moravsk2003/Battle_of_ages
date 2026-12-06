namespace BattleOfAges.Combat
{
    /// <summary>
    /// Every tuning number of the game rules in one place (docs/GAME_DESIGN.md §16), grouped by topic. Static fields,
    /// not constants, so a balance pass or a test can change them at runtime without touching the systems.
    /// </summary>
    public static class GameBalance
    {
        /// <summary>The share of its price a building pulled down gives back (a site given up: all not yet built).</summary>
        public const float DemolishRefund = 0.5f;

        // ------------------------------------------------------------------ time (§4)

        /// <summary>Real seconds in one game hour (a game day is 24 of them).</summary>
        public static float GameHourSeconds = 60f;

        // ------------------------------------------------------------------ unit ranks (§11.1)

        /// <summary>Base HP of person, warrior, knight, captain, general (without gear).</summary>
        public static int[] RankHealth = { 25, 50, 100, 160, 250 };
        /// <summary>Base strength (damage without a weapon) of person, warrior, knight, captain, general.</summary>
        public static int[] RankStrength = { 2, 4, 10, 16, 25 };
        /// <summary>Seconds between a unit's blows before the weapon's speed.</summary>
        public static float UnitBaseCooldown = 2f;
        /// <summary>
        /// The abstract battle (§6.2), fitted to real ones (AbstractBattleCalibration, AbstractBattleTests): how many can strike
        /// at once (Base + PerRoot x root of the larger side) and the share of their damage per second that lands.
        /// </summary>
        public static float AbstractFrontBase = 6f, AbstractFrontPerRoot = 10f, AbstractDamageShare = 1.6f;
        /// <summary>
        /// Also fitted: the share of a shooter's damage per second that lands (some arrows miss), the seconds the sides close in
        /// before swords meet (only shots till then), how many swords a town's ways hold, and a hero's skills on top of its blows.
        /// Refitted 2026-11-22 after people 25 HP, warriors 50 HP and the captain (41 battles, 4 runs each): losses 11.5% off, the
        /// winner right in 28 of 33 - short of AbstractBattleTests' 10% / 90%: it still undervalues a smaller, stronger or better
        /// armoured side against a crowd (warriors gear 3 vs 1, knights, captains). Refitted 2026-12-06 on a fresh calibration
        /// (41 battles, after anti-kite and the melee creep fix) with AbstractPerTarget and AbstractArmourWeight added: losses 8.6%
        /// off, the winner right in 31 of 34, the length 27% off; the misses left are a few strong ones or archers against a crowd. Before (2026-11-15, 38 battles, 2 runs each): losses 6% off, the winner right in 35 of 36, the
        /// length 28% off (even fights: the real ones tip over by chance and end sooner). The town's ways hold 48 since 2026-12-06 (64 fits a little better but then a wall costs nothing) (24 before): a real town's
        /// people go out through them to fight, so its wall narrows the battle little.
        /// </summary>
        public static float AbstractRangedShare = 0.8f, AbstractApproachSeconds = 6f, AbstractGateFront = 48f, AbstractHeroSkillFactor = 1f;
        /// <summary>Fitted too: a side down to this many units is beaten (units die whole: the last few fall at once, not in a long tail).</summary>
        public static float AbstractLastUnits = 0.5f;
        /// <summary>
        /// Fitted too (2026-12-06): no more swords than this many per enemy can reach it at once (a crowd around a few strong ones
        /// gets in its own way), and how much armour weighs (1: as the items say; more: an armoured unit loses fewer of its own whole than the pool reckons).
        /// </summary>
        public static float AbstractPerTarget = 2.5f, AbstractArmourWeight = 1.4f;
        /// <summary>Hero XP for killing a person, warrior, knight, general (§8; was 2 / 4 / 10, the author's word 2026-11-22).</summary>
        public static int[] RankKillXp = { 3, 5, 15, 30, 50 };
        /// <summary>A hero has this many times the HP and strength of its rank (§7.1).</summary>
        public static float HeroStatMultiplier = 2f;

        // ------------------------------------------------------------------ hero levels (§8)

        /// <summary>Going from level n to n + 1 costs this x n XP.</summary>
        public static int HeroXpPerLevel = 100;
        /// <summary>What every level past the first gives a hero by itself, on top of the points to spend (the author's word, 2026-11-15).</summary>
        public static int HeroHealthPerLevel = 10, HeroStrengthPerLevel = 1;
        /// <summary>What one attribute point buys: strength or HP (10 HP : 1 strength, like every rank's base).</summary>
        public static int StrengthPerPoint = 5, HealthPerPoint = 50;
        /// <summary>Unranked beasts give 1 XP per this much of their max HP.</summary>
        public static int WildlifeHpPerXp = 10;

        // ------------------------------------------------------------------ artifacts (§9.1.1)

        public static float VampiricShare = 0.15f, SwordArtifactMultiplier = 3.4f, RangedArtifactMultiplier = 3.0f, ArmorArtifactReduction = 0.7f; // the armour: a whole set (helmet, chest, gloves, boots, shield)
        public static int VampiricFlat = 1;
        public static float WisdomXpBonus = 0.2f;
        /// <summary>Full heal: all HP back and nothing hurts the hero for this long.</summary>
        public static float FullHealInvulnerableSeconds = 1f;
        /// <summary>Lightning: magic (through any armour) on the nearest enemy within LightningRange.</summary>
        public static int LightningDamage = 250;
        public static float LightningRange = 40f;
        /// <summary>No armour stops more than this share of a hit.</summary>
        public static float MaxDamageReduction = 0.9f;
        /// <summary>Central Empire: gear levels of the hero, warriors and up, people.</summary>
        public static int EmpireHeroGear = 5, EmpireSoldierGear = 4, EmpirePersonGear = 3;
        /// <summary>Central Empire: its starting squad is picked for this many times KingdomStartSquadStrength (the author's word 2026-11-27: ×1.5 ≈ 63), up to as many times more units.</summary>
        public static float EmpireStartSquadFactor = 1.5f;
        /// <summary>A new world epoch also begins once the Central Empire has destroyed this share of the world's kingdoms (§9.1.1).</summary>
        public static float EmpireConquestShare = 0.2f;
        /// <summary>Multiclass (§9.1.1): starting squad strength factor (−15%) and unit count range (3..5 instead of 4..6).</summary>
        public static float MulticlassStartSquadFactor = 0.85f;
        public static int MulticlassStartPeopleMin = 3, MulticlassStartPeopleMax = 5;
        /// <summary>Share of non-empire NPC heroes that start with the Multiclass artifact (and its weaker starting squad).</summary>
        public static float NpcMulticlassChance = 0.15f;
        /// <summary>Demon world-changing artifact (§9.1.1): base HP and strength of a Demon hero (no country, global war).</summary>
        public static int DemonBaseHealth = 1000, DemonBaseStrength = 100;

        // ------------------------------------------------------------------ hero death (§7.2)

        /// <summary>Real seconds between the hero's death and the new hero.</summary>
        public static float InterregnumSeconds = 90f;
        /// <summary>Share of the units that desert when the hero dies.</summary>
        public static float DesertionShare = 0.5f;

        // ------------------------------------------------------------------ hero classes (§8.1)

        public static float TankHealthBonus = 0.4f, ArcherHealthPenalty = 0.2f; // Tank: +40% HP (700 HP for hero general)
        public static int TankIgnoreEveryNthHit = 10;
        /// <summary>Archer and mage shoot as far as they run in this many seconds, but never less than MinClassRange.</summary>
        public static float ClassRangeRunSeconds = 3f, MinClassRange = 12f;
        /// <summary>The mage's attack: this many homing bolts, each this share of the damage, through armour.</summary>
        public static int MageBolts = 5;
        public static float MageBoltShare = 0.2f;
        /// <summary>Archer + Mage multiclass: fires this many homing bolts per volley (at MageBoltShare each = 200% damage) with twice the attack cooldown.</summary>
        public static int ArcherMageBolts = 10;
        public static float ArcherMageCooldownFactor = 2f;
        /// <summary>
        /// The mage runs like this share of its rank's strength and of its HP; strength points add only to its spells. Its
        /// attack (the bolts) needs a staff in hand; without one it has only its skills.
        /// </summary>
        public static float MageBodyStrengthShare = 0.7f; // hero general: 35

        // ------------------------------------------------------------------ class skills (§8.1)

        /// <summary>Tank Regeneration: the start gives one step of each; every further point one more step of one.</summary>
        public static float RegenStepMax = 0.01f, RegenStepCurrent = 0.02f;
        /// <summary>Tank Instant heal: share of max HP at level 1, + step per level, up to HealMaxLevel; cooldown in seconds.</summary>
        public static float HealFirst = 0.05f, HealStep = 0.04f, HealCooldown = 12f * 60f;
        public static int HealMaxLevel = 6;
        /// <summary>Archer Long shot (passive).</summary>
        public static int LongShotCost = 2;
        public static float LongShotRangeBonus = 0.05f;
        /// <summary>Mage Fire fan: cone angle, damage share at the edge of the range, cooldown.</summary>
        public static float FireFanAngle = 60f, FireFanEdgeDamage = 0.5f, FireFanCooldown = 10f;
        /// <summary>The fan hits each target for this share of the mage's attack (at its centre).</summary>
        public static float FireFanDamageShare = 0.6f;
        /// <summary>DD Dash: x(1 + level) run speed for DashSeconds, levels 1..DashMaxLevel (x2..x5).</summary>
        public static float DashSeconds = 1f, DashCooldown = 20f;
        public static int DashMaxLevel = 4;
        /// <summary>
        /// Archer Piercing arrow (Q): the next shot hits its target for PierceShotMultiplier and goes on through, hitting the
        /// enemies behind for these shares of a normal shot in turn (100%, then 50%); "behind" is up to PierceReach past the
        /// last one hit, within PierceWidth of the line of the shot.
        /// </summary>
        public static float PierceShotMultiplier = 2f, PierceCooldown = 100f, PierceReach = 10f, PierceWidth = 1.5f;
        public static float[] PierceThrough = { 1f, 0.5f };
        /// <summary>DD Critical hit (R): the next hit deals this many times the damage; cooldown in seconds.</summary>
        public static float CritMultiplier = 2f, CritCooldown = 40f;
        /// <summary>Mage Meteor: fall time, radius, damage (x the mage's), cooldown.</summary>
        public static float MeteorDelay = 1f, MeteorRadius = 2.5f, MeteorDamageFactor = 5f, MeteorCooldown = 20f;

        // ------------------------------------------------------------------ weapon prices (§9)

        /// <summary>A bow and a staff cost this many times a sword of the same level (wood and ore alike, rounded up).</summary>
        public static float BowCostFactor = 1.5f, StaffCostFactor = 2f;
        /// <summary>
        /// The crossbow (author's word, 2026-11-22): opened by the first world epoch, no levels; every bolt does CrossbowDamage
        /// whoever shoots (a person of strength 2 as a knight of 10); bow range, CrossbowCooldown x the base pace (a bow: 1.7).
        /// Price: CrossbowWood wood, CrossbowOre0 ore of tier 0 and CrossbowOre1 of tier I.
        /// </summary>
        public static int CrossbowDamage = 4, CrossbowWood = 5, CrossbowOre0 = 2, CrossbowOre1 = 3, CrossbowEpoch = 1;
        public static float CrossbowCooldown = 3.4f;

        // ------------------------------------------------------------------ attack recovery (§11.1)

        /// <summary>
        /// After a melee hit the attacker runs at this share of its speed for a while (no hit-and-run kiting); after a
        /// ranged shot (a bow or the mage's bolts) it cannot move at all for RangedRootSeconds. The values are picked by
        /// the AttackRecoveryProbe (PlayMode) that plays hit-and-run with 0..3 s.
        /// </summary>
        public static float MeleeSlowFactor = 0.5f, MeleeSlowSeconds = 1f;
        /// <summary>Wind-up: seconds from the start of a swing to its hit (a started swing lands even if the striker falls).</summary>
        public static float MeleeWindup = 0.35f, BowWindup = 0.5f, MageWindup = 0.2f;
        /// <summary>Archers among the enemies: every this many of a camp's bandits or goblins, and of a kingdom's warriors, has a bow.</summary>
        public static int CampArcherEvery = 4, KingdomArcherEvery = 3;
        public static float RangedRootSeconds = 0.5f;
        /// <summary>The pull of a battle (BattleFront): 7% faster towards the enemy, slower away, checked this often within this radius.</summary>
        public static float BattlePull = 0.07f, BattleFrontSeconds = 10f, BattleRadius = 30f;
        /// <summary>A melee hit briefly slows its target (anti-kite, O(1) — one timestamp on CombatUnit).</summary>
        public static float MeleeHitSlowShare = 0.06f, MeleeHitSlowSeconds = 1.5f;
        /// <summary>Kite fatigue (anti-kite, O(1) lazy decay on CombatUnit): each ranged shot/spell adds a gentle run-speed slow up to KiteFatigueMax.</summary>
        public static float KiteFatiguePerShot = 0.02f, KiteFatigueMax = 0.12f, KiteFatigueDecayPerSecond = 0.004f;
        /// <summary>A hit enemy goes after its attacker for this long, past its usual leash.</summary>
        public static float ProvokedSeconds = 15f;
        /// <summary>
        /// The player's people (one kind of unit: they work and fight): a hit worker fights back unless its HP is below
        /// WorkerFleeShare (then it runs to the chest); a worker goes for an enemy within WorkerEngageRadius of it. The alarm
        /// (key T, or by itself when an enemy comes within AlarmTriggerRadius of the hall) sends everyone at the enemies
        /// within AlarmRadius of the hall, no further than AlarmChaseRadius from it, and stands down AlarmStandDownSeconds
        /// after the last one is gone.
        /// </summary>
        public static float WorkerFleeShare = 0.25f, WorkerEngageRadius = 8f;
        /// <summary>
        /// A fight a unit picked itself (not ordered by the player) ends this far from where it began: the
        /// unit lets the enemy run and goes back (a soldier to its place, a worker to its job).
        /// </summary>
        public static float UnitLeashRadius = 25f, WorkerLeashRadius = 15f;
        /// <summary>Workers at one tree at most: the rest take the next tree instead of crowding round one.</summary>
        public static int WorkersPerTree = 2;
        /// <summary>
        /// Units in each other's way: one walking gives little ground, one standing gives much, so the walker shoulders through;
        /// and held up with nothing solid straight ahead it presses on this many seconds before it tries going round.
        /// </summary>
        public static float WalkerSeparation = 3f, StandingSeparation = 8f, PressBeforeBypass = 1.5f;
        /// <summary>
        /// Workers on their own (Auto) split by need: while the wood in stock is short of the next town hall step (at least
        /// AutoWoodReserve) this share of them hauls mine ore and the rest fetch wood; with wood enough, AutoHaulShare
        /// haul (the rest wood and pebbles). Before this they all hauled while a mine had ore, and a mine always had.
        /// </summary>
        public static int AutoWoodReserve = 40;
        public static float AutoHaulShareWoodShort = 0.25f, AutoHaulShare = 0.6f;
        /// <summary>
        /// In a campaign, under this much ore (stock and mines' buffers) this share of Auto workers, at least one, goes for
        /// pebbles even with trees nearer: a tree is nearly always nearer, and without ore there is neither a hall nor a mine.
        /// </summary>
        public static int AutoPebbleOre = 15;
        public static float AutoPebbleShare = 0.4f;
        /// <summary>Ore a hauler carries from the mine to the chest per trip (3 left a mine of 10 full).</summary>
        /// <summary>What a worker carries per trip, wood or ore alike, from a tree, pebbles or a mine (author's word, 2026-11-22); a backpack adds its level.</summary>
        public static int CarryBase = 4;
        /// <summary>
        /// The workbench melts SmeltRatio ore of a tier into one of the next (a tier is ten times rarer from the mine, so
        /// the same worth), SmeltSecondsPerPiece per piece with one worker: the common ore is worth something, and the rare
        /// a known amount of digging (town hall V from ~100 000 mined ore to ~24 000; docs/GAME_DESIGN.md §13).
        /// </summary>
        public static int SmeltRatio = 10;
        /// <summary>
        /// The hero's walk against its run (Player/MoveSettings): its CharacterSpeed is the run, as the units' is (they
        /// march and charge at it); the walk is half, as a person's walk is about half its run.
        /// </summary>
        public static float WalkFactor = 0.5f;
        public static float SmeltSecondsPerPiece = 1f;
        /// <summary>
        /// Wood to melt one piece of ore of this tier out of the tier below: SmeltWoodBase x 2 to the power of the tier
        /// (2 to the power: the author's word, 2026-11-15; x5 since 2026-12-06, when a settlement melts up on its own for its
        /// hall and wood piled up ~21 times what was spent, docs/KNOWN_ISSUES.md 15): 0 → I takes 10, I → II 20, II → III 40,
        /// III → IV 80, IV → V 160.
        /// </summary>
        public static int SmeltWood(int toTier) => toTier <= 0 ? 0 : SmeltWoodBase << System.Math.Min(toTier, 20);
        public static int SmeltWoodBase = 5;
        public static float AlarmRadius = 60f, AlarmTriggerRadius = 40f, AlarmStandDownSeconds = 10f, AlarmGatherRadius = 25f, AlarmChaseRadius = 90f, AlarmGatherNear = 9f, AlarmGatherFar = 16f;
        public static bool AutoAlarm = true;

        // ------------------------------------------------------------------ promotions (§11.1)

        /// <summary>Battle XP to leave the rank: person -> warrior, warrior -> knight, knight -> captain, captain -> general.</summary>
        public static int[] PromotionXp = { 15, 50, 120, 250 };
        public static int XpPerHit = 1, XpPerKill = 10, XpPerSurvival = 5;
        /// <summary>Survival XP is given at most once per this many seconds (one fight, not every target).</summary>
        public static float SurvivalAwardWindow = 30f;
        /// <summary>An NPC kingdom's town: one house to so many people, one field to so many, walls from this hall.</summary>
        public static int TownPeoplePerHouse = 3, TownPeoplePerField = 10, TownWallHall = 3;
        /// <summary>An NPC town's ruins (KingdomTown, KingdomEconomy): one rises again every this many game hours, for its wood;
        /// with all of a kind in ruins its people still do this share of the work by hand.</summary>
        public static float TownRepairHours = 2f, TownRuinFloor = 0.25f;
        /// <summary>
        /// Chance per game hour, by hall level, that an NPC kingdom's warrior trains into a knight, from hall III a knight into
        /// a captain, and from hall IV a captain into a general (they would otherwise rise only in battle, and a far kingdom
        /// fights none).
        /// </summary>
        public static float[] KingdomKnightTraining = { 0f, 0.002f, 0.004f, 0.006f, 0.008f, 0.01f };
        public static float[] KingdomCaptainTraining = { 0f, 0f, 0f, 0.001f, 0.002f, 0.003f };
        public static float[] KingdomGeneralTraining = { 0f, 0f, 0f, 0f, 0.001f, 0.002f };
        /// <summary>Chance per worked game hour that a working unit moves up a rank, by its rank: person -> warrior 1%,
        /// warrior -> knight 0.5%, knight -> general 0.25% (the author's word, 2026-11-22).</summary>
        public static float[] WorkPromotionPerHour = { 0.01f, 0.005f, 0.0025f, 0.00125f }; // knight -> captain 0.25%, captain -> general 0.125% (captain added 2026-11-22)

        /// <summary>The work chance for this rank (0 for a general: the top rank).</summary>
        public static float WorkPromotion(UnitRank rank) =>
            (int)rank >= 0 && (int)rank < WorkPromotionPerHour.Length ? WorkPromotionPerHour[(int)rank] : 0f;

        /// <summary>Seconds between attacks for every unit and hero: only the weapon, gloves and class change it (§8).</summary>
        public static float BaseAttackCooldown = 2f;

        // ------------------------------------------------------------------ speed (§11.1)

        /// <summary>
        /// speed = SpeedGlobal x modifier x sqrt(body / SpeedStrengthDivisor + SpeedBodyFlat) + SpeedFlat, metres per second, where
        /// body = (strength + HP / SpeedHealthPerStrength) / SpeedBodyDivisor (a rank, 10 HP per strength point: its
        /// strength x 0.75; +5 strength adds 2.5 to the body, +50 HP 1.25).
        /// </summary>
        public static float SpeedGlobal = 0.3f, SpeedStrengthDivisor = 2f, SpeedFlat = 3f, SpeedHealthPerStrength = 20f, SpeedBodyDivisor = 2f, SpeedBodyFlat = 0.5f;
        public static float SpeedModifierPerson = 7f;
        public static float SpeedModifierSoldier = 6f; // warrior, knight, general
        public static float SpeedModifierHero = 5f;

        // ------------------------------------------------------------------ healing (§11.2)

        /// <summary>Natural regeneration of every unit and hero: share of the current HP per game hour.</summary>
        public static float NaturalRegenCurrentPerHour = 0.01f;

        // ------------------------------------------------------------------ population (§10.3)

        /// <summary>Births per settlement per game hour: base + per-capita share of the population.</summary>
        public static float GrowthBasePerHour = 0.5f;
        public static float GrowthPerCapitaPerHour = 0.0080f;

        // ------------------------------------------------------------------ town hall (§10.4)

        /// <summary>Population cap without a hall (index 0) and for hall levels I..V; VI+ (opened by world epochs, §10.4) x1.35 each.</summary>
        public static int[] TownHallCaps = Grow(new[] { 6, 15, 25, 40, 60, 85 }, (prev, l) => Round(prev * 1.35f, 5));
        /// <summary>Wood to build the hall (level I) and to upgrade to levels II..V; VI+ x1.4 each (VI: 450).</summary>
        public static int[] TownHallWood = Grow(new[] { 0, 20, 60, 120, 200, 320 }, (prev, l) => Round(prev * 1.4f, 10));
        /// <summary>Ore pieces for the same steps; the minimum ore tier is level - 1. VI+ +5 each (VI: 25 of ore V+).</summary>
        public static int[] TownHallOre = Grow(new[] { 0, 5, 10, 12, 15, 20 }, (prev, l) => prev + 5);
        /// <summary>HP of the hall of level I..V, the player's and an NPC king's alike (index 0: no hall; an NPC camp cannot be destroyed); +750 a level.</summary>
        public static int[] TownHallHealth = Grow(new[] { 0, 1500, 2250, 3000, 3750, 4500 }, (prev, l) => prev + 750);

        /// <summary>The design table (levels 0..V) carried on to CentralEmpire.TopLevel by a rule for the levels the epochs open.</summary>
        private static int[] Grow(int[] head, System.Func<int, int, int> next)
        {
            var all = new int[CentralEmpire.TopLevel + 1];
            for (int l = 0; l < all.Length; l++) all[l] = l < head.Length ? head[l] : next(all[l - 1], l);
            return all;
        }

        private static int Round(float v, int step) => (int)System.Math.Round(v / step) * step;

        // ------------------------------------------------------------------ walls (§10.5)

        /// <summary>A wall's HP is its type's MaxHealth x (1 + this x the tier of the ore it is built of).</summary>
        public static float WallHealthPerOreTier = 0.5f;
        /// <summary>Walls may stand on ground rising this much across them (their foundation goes deeper than a house's).</summary>
        public static float WallMaxGroundRise = 1.6f;
        /// <summary>A new segment snaps to a free end of a wall within this of the cursor; turns go in these steps.</summary>
        public static float WallSnapRadius = 4.2f, WallTurnStep = 15f;
        /// <summary>Wood and ore pieces to raise the settlement's walls to levels II..V; the minimum ore tier is level - 1. VI+ (epochs): wood x1.45, ore +8 (VI: 380 + 32 of ore V+).</summary>
        public static int[] WallLevelWood = Grow(new[] { 0, 0, 40, 90, 160, 260 }, (prev, l) => Round(prev * 1.45f, 10));
        public static int[] WallLevelOre = Grow(new[] { 0, 0, 8, 12, 16, 24 }, (prev, l) => prev + 8);
        /// <summary>Extra damage of a unit fighting from a wall of level I..V and on, +10% a level (on top of the height bonus).</summary>
        public static float[] WallLevelDamageBonus = WallBonuses();

        private static float[] WallBonuses()
        {
            var all = new float[CentralEmpire.TopLevel + 1];
            for (int l = 1; l < all.Length; l++) all[l] = 0.1f * l;
            return all;
        }
        /// <summary>The gate opens for own units and the player within this.</summary>
        public static float GateOpenRadius = 5f;
        /// <summary>A blow harms a wall only from this strength up (a knight); siege engines will not need it (§11.3).</summary>
        public static float WallBreachStrength = 10f;
        /// <summary>A bow (or the mage's bolts) on the walls reaches this much further.</summary>
        public static float WallRangeBonus = 0.3f;
        /// <summary>
        /// Ladders: the first attacker at a spot sets one up in LadderSetupSeconds; the attackers then go up one at a time
        /// at LadderClimbSpeed m/s, over the breastwork onto the walkway and down inside. A ladder nobody used for
        /// LadderLingerSeconds is taken away.
        /// </summary>
        public static float LadderSetupSeconds = 4f, LadderClimbSpeed = 1.1f, LadderLingerSeconds = 60f;

        // ------------------------------------------------------------------ NPC kingdoms (§12, M0)

        /// <summary>NPC kings around the player at a new game, this far from the player's start.</summary>
        /// <summary>
        /// Bandit raids on a campaign's settlement (BanditRaids): the game hour of the first, the hours between them (from
        /// when the last one's over at the earliest), the band's size, how far off it appears. Camps: one chunk in so many
        /// (M0's world: one in five), none this near the base.
        /// </summary>
        public static float BanditFirstRaidHours = 6f, BanditRaidEveryHours = 6f, BanditSpawnDistance = 220f;
        public static int BanditRaidFirst = 3, BanditRaidGrowth = 2, BanditRaidMax = 20;
        public static int CampaignCampEvery = 20;
        public static float CampaignCampClearance = 300f;
        /// <summary>Food (§10.3, a campaign): eaten per person per game day; the stock of a new campaign; "running low" under this many days.</summary>
        public static float FoodPerPersonPerDay = 1f, FoodStart = 40f, FoodLowDays = 1f;
        /// <summary>Food an animal killed by the player's side brings in (to the nearest settlement's stock).</summary>
        public static float FoodPerAnimal = 1f;
        /// <summary>Building by workers (ConstructionSite): one worker's seconds for a building, and more per wood or ore it costs; how far Auto workers come from.</summary>
        /// <summary>
        /// Wood prices were doubled for everything (the author's word, 2026-11-15: a settlement made ~48 times the wood it
        /// spent): buildings, the hall, the walls, a new settlement and every crafted thing, tools first of all. The time
        /// to build counts the old wood price (WoodCost / WoodPrice), so the dearer wood does not slow the builders.
        /// </summary>
        public const int WoodPrice = 2;
        public static float BuildBaseSeconds = 8f, BuildSecondsPerResource = 2f, BuildersComeFrom = 400f;
        /// <summary>How far from its hall a settlement marks zones at hall I (§5.3; +60% each hall level).</summary>
        public static float ZoneReachBase = 300f;
        /// <summary>
        /// Zones (ZoneGrower, WorkPlace): marked cells per building; sites at once; farmers and food (a farmer feeds a dozen);
        /// the food days under which Auto workers go to the fields, and over which they leave; sawyers and wood; births per
        /// game hour a house adds (§10.3).
        /// </summary>
        public static int ZoneCellsHouse = 1, ZoneCellsField = 4, ZoneCellsSawmill = 3, ZoneCellsBench = 2, ZoneCellsMine = 2, ZoneCellsMarket = 3, ZoneSitesAtOnce = 2;
        public static int FieldFarmers = 2, SawmillWorkers = 2, SawmillWantWood = 150, SawmillEnoughWood = 300;
        /// <summary>In a campaign workers on their own go down a mine, this many to each, while the ore (stock and mines' buffers) is under Want, and come out at Enough.</summary>
        public static int MineAutoMiners = 2, MineWantOre = 60, MineEnoughOre = 200;

        /// <summary>
        /// A new settlement (M5 step 7): a hall of this level at home, this far from the player's halls and from any
        /// king's; it costs FoundingWood and FoundingOre at the settlement that pays, and starts with FoundingStart* (settlers' load).
        /// </summary>
        public static int FoundingHallLevel = 2, FoundingWood = 400, FoundingOre = 30, FoundingStartWood = 60, FoundingStartFood = 20;
        public static float FoundingFromOwn = 500f, FoundingFromKing = 300f;
        /// <summary>
        /// A settlement's land (§5.3): round a king's home no one else builds anything, round one's own hall no king does.
        /// Half the least distance between a hall and a king's home (FoundingFromKing), so two lands never overlap.
        /// </summary>
        public static float TerritoryRadius => FoundingFromKing * 0.5f;
        /// <summary>...and this many chunks (64 m) clear of a raiders' camp.</summary>
        public static int FoundingFromCampChunks = 3;

        /// <summary>Caravans: m/s; at most one a route, each CaravanEveryHours; sent when the other runs under Short and this one stays over Spare.</summary>
        public static float CaravanSpeed = 5f, CaravanEveryHours = 1f, CaravanFoodShortDays = 2f, CaravanFoodSpareDays = 4f;
        public static int CaravanWoodShort = 100, CaravanWoodSpare = 300, CaravanOreShort = 30, CaravanOreSpare = 100;
        public static int CaravanLoadWood = 100, CaravanLoadFood = 40, CaravanLoadOre = 40;
        public static float FarmerFoodPerHour = 0.5f, FoodWantDays = 3f, FoodEnoughDays = 6f, SawyerWoodPerHour = 25f, HouseBirthsPerHour = 0.1f;
        public static int KingdomCount = 3;
        /// <summary>
        /// A campaign (M1, a bounded world): heroes in the world, the player's included, and the share of the others that
        /// are kings (the rest free heroes); the kingdoms nearest the player's home that are always real (their raids);
        /// any other is real while the hero is within MaterializeRadius of it, and folds back into its state past
        /// DematerializeRadius (KingdomRealm).
        /// </summary>
        public static int CampaignHeroes = 16;
        public static float CampaignKingShare = 0.75f;
        public static int RealKingdomsNearHome = 3;
        public static float MaterializeRadius = 1200f, DematerializeRadius = 1700f;
        /// <summary>
        /// Of those by a player, only the nearest this many are real at once (fifty kingdoms in a 4 km world put thirty within
        /// MaterializeRadius); one stays real while it is among the nearest this many and two more.
        /// </summary>
        public static int RealKingdomsByPlayers = 8;
        /// <summary>A far army this near a real kingdom it goes for turns real to fight it.</summary>
        public static float ArmyMeetsRealRadius = 150f;
        public static float KingdomDistance = 600f;
        /// <summary>The start of every NPC king and player: a hero (a general) and 4..6 mixed-rank people with ~equal squad strength (±10%), plus starting wood, no hall.</summary>
        public static int KingdomStartPeople = 5, KingdomStartPeopleMin = 4, KingdomStartPeopleMax = 6, KingdomStartWood = 20; // (wood doubled: a king builds hall I at once, as before)
        public static float KingdomStartSquadStrength = 42f, KingdomStartSquadTolerance = 0.1f;
        /// <summary>
        /// Combat power evaluation weights (NpcKingdom.PowerOf, FarWorld.Power, UnitStats): share of armour reduction counted in EHP,
        /// non-hero bow factor vs ranged hero uptime/approach bonus (plus extra reach past bow range), mage homing armor-piercing
        /// bolts & AoE skills, tank frontline durability, and duelist melee target-switching/overkill factor in mixed-squad battles.
        /// </summary>
        public static float PowerArmorWeight = 1.0f, PowerBowDpsFactor = 1.0f, PowerRangedDpsFactor = 1.15f, PowerRangePerMetre = 0.012f;
        public static float PowerPiercingDpsFactor = 1.25f, PowerDdDpsFactor = 0.90f, PowerTankHealthFactor = 1.00f;
        public static float PowerMageFanBonus = 0.25f, PowerMageMeteorBonus = 0.35f;
        /// <summary>What one person of an NPC kingdom brings in per game hour of work at home (no walking to the trees).</summary>
        public static float KingdomWoodPerWorkerHour = 2f, KingdomOrePerWorkerHour = 0.5f, KingdomFoodPerWorkerHour = 0.10f;
        /// <summary>People within this of the hall work; enemies within DefendRadius are fought by everyone at home.</summary>
        public static float KingdomHomeRadius = 30f, KingdomDefendRadius = 40f;
        /// <summary>
        /// A raid goes when the army (warriors and up and the hero) is this many times stronger than what guards the
        /// target (strength = total HP x total damage per second, as in Lanchester's square law), not before
        /// KingdomFirstRaidHours and RaidCooldownHours after the last one; everyone goes (one kind of unit: people fight
        /// too) but this share, the weakest, who stay home; a raid that lost RaidRetreatLosses turns back. The hall is
        /// raised once the people nearly fill it (KingdomHallRoom places left), as a player would.
        /// </summary>
        public static float KingdomRaidPowerRatio = 1.5f, KingdomFirstRaidHours = 8f, KingdomRaidCooldownHours = 4f, KingdomGarrisonShare = 0.3f, KingdomRaidRetreatLosses = 0.5f;
        /// <summary>Raiders look for something to fight this far from where they are; the guards of a target count within GuardRadius.</summary>
        public static float KingdomRaidSearchRadius = 40f, KingdomGuardRadius = 40f;
        public static int KingdomHallRoom = 2;
        /// <summary>A raider on the march turns on any enemy this near. Choosing a raid's target, the player counts as this share of its distance.</summary>
        public static float RaidEngageRadius = 15f, KingdomPlayerTargetFactor = 0.5f;
        /// <summary>The far world's share of a frame, ms (KingdomRealm). A free hero's walk: metres to the next camp, hours at each, how far it stays from the player's base.</summary>
        public static float FarTickBudgetMs = 2f;
        public static float FreeHeroWalkMin = 300f, FreeHeroWalkMax = 1200f, FreeHeroCampHoursMin = 6f, FreeHeroCampHoursMax = 18f, FreeHeroKeepOut = 500f;
        /// <summary>A felled tree in a Forest zone stands again after so many game hours; a master in a Crafts zone leaves the stock this much.</summary>
        public static float ForestRegrowHours = 12f;
        public static int CraftsKeepWood = 100, CraftsKeepOre = 30;
        /// <summary>With an empty larder one person of the settlement dies every so many game hours.</summary>
        public static float StarveEveryHours = 3f;
        /// <summary>
        /// Where the world puts settlements (BuildSite): a kingdom looks this far round its spot for ground rising at most
        /// SiteMaxRise across its 7 m hall; a raider camp looks within its chunk across 14 m, and is not made if none is level.
        /// </summary>
        public static float KingdomSiteSearchRadius = 150f, KingdomSiteMaxRise = 1.2f, CampSiteSearchRadius = 24f, CampSiteMaxRise = 1.6f;

        // ------------------------------------------------------------------ choosing a target (§11.5)
        /// <summary>
        /// A target's price, in metres (TargetPriorities.Cost): each one already fighting it counts as CrowdMetres of a
        /// balanced set's walk (not for a hero: him they go for together); a step of a target kind's priority (-2..+2) is
        /// KindMetres; strength 1 (all the way to "go for the strong") is StrengthMetres for a target twice as strong.
        /// A unit fighting one keeps it unless another is this many metres cheaper.
        /// </summary>
        public static float TargetCrowdMetres = 3f, TargetKindMetres = 5f, TargetStrengthMetres = 6f, TargetSwitchMargin = 4f;
        /// <summary>The military headquarters: one a kingdom, from this town-hall level; its cost.</summary>
        public static int HqHallLevel = 2, HqWood = 40, HqOre = 15;
        /// <summary>The reception hall (§22.12): one a kingdom, from this town-hall level; its cost (dearer than the headquarters).</summary>
        public static int ReceptionHallLevel = 2, ReceptionHallWood = 90, ReceptionHallOre = 30;
        /// <summary>An envoy's pace across the world (metres a game hour) and the least hours a mission takes.</summary>
        public static float EnvoyMetresPerHour = 100f, EnvoyMinHours = 2f;
        /// <summary>Treaties (§22.12): a pact's days; what a pact, embassies and an alliance ask of the attitude (an alliance: above AllianceNeed).</summary>
        public static float DiploPactHours = 240f, DiploPactBonus = 5f, DiploEmbassyBonus = 8f, DiploAllianceNeed = 30f;
        /// <summary>Embassies: their good grows by PerDay up to GrowthCap more.</summary>
        public static float DiploEmbassyPerDay = 1f, DiploEmbassyGrowthCap = 10f;
        /// <summary>An envoy waits this long in the player's hall; leaving unheard costs SnubOpinion; a killed one: everyone's KilledOpinion.</summary>
        public static float DiploEnvoyWaitHours = 48f, DiploSnubOpinion = 5f, DiploEnvoyKilledOpinion = 40f, DiploTreatyEndOpinion = 10f;
        /// <summary>A king sends the player an offer with this chance an hour when it would sign it itself by more than the margin.</summary>
        public static float DiploAiOfferChancePerHour = 0.04f, DiploAiOfferMargin = 5f;
        /// <summary>A peace's payment (the player's one offer of it) and what it is worth: a point of acceptance for so much wood or ore.</summary>
        public static int DiploPaymentWood = 50, DiploPaymentOre = 10;
        public static float DiploWoodPerPoint = 5f, DiploOrePerPoint = 1f;
        /// <summary>An envoy walks at this pace (m/s) from the road into the hall.</summary>
        public static float EnvoyWalkSpeed = 1.6f;
        /// <summary>An embassy (§22.12): what it costs its builder, how long it goes up, and an envoy's way through a standing one (game hours).</summary>
        public static int EmbassyWood = 60, EmbassyOre = 15;
        public static float EmbassyBuildHours = 24f, DiploEmbassyEnvoyHours = 1f;

        // ------------------------------------------------------------------ diplomacy (docs/GAME_DESIGN.md §22.12, 0.4.0)

        /// <summary>Everyone's opinion of a declarer without a ground (war, weakening; doubled in a truce or a pact), fading over DebuffHours (10 days).</summary>
        public static float DiploWarWithoutGround = 20f, DiploWeakeningWithoutGround = 10f, DiploDebuffHours = 240f;
        /// <summary>How long grounds hold: attacked (3 days), an unprovoked war or a broken treaty (5 days); the victim's opinion of a breaker.</summary>
        public static float DiploAttackedHours = 72f, DiploBrokenTreatyHours = 120f, DiploBrokenTreatyOpinion = 30f;
        /// <summary>The truce after a peace (§22.5), game hours.</summary>
        public static float DiploTruceHours = 120f;
        /// <summary>A kill on a side sours it on the killer's: this much each, up to the cap, fading over the hours.</summary>
        public static float DiploRaidOpinionPerKill = 1f, DiploRaidOpinionCap = 30f, DiploRaidOpinionHours = 120f;
        /// <summary>A weakening that killed over this share of its victim's workers gives the victim a ground for war.</summary>
        public static float DiploWeakenedShare = 0.25f;
        /// <summary>Attitude: a shared border (homes nearer than BorderMetres: up to −BorderOpinion), fear (+) of a side FearRatio times as strong, contempt (−) of one as weak.</summary>
        public static float DiploBorderMetres = 1500f, DiploBorderOpinion = 15f, DiploFearRatio = 2f, DiploFearOpinion = 15f, DiploContemptOpinion = 10f;
        /// <summary>Attitude: the stance and the treaties.</summary>
        public static float DiploWarOpinion = 30f, DiploAllianceOpinion = 25f, DiploPactOpinion = 10f, DiploEmbassyOpinion = 5f, DiploCommonEnemyOpinion = 10f;
        /// <summary>Peace: weariness per day of a war (up to the cap) and the distrust every offer meets.</summary>
        public static float DiploWearinessPerDay = 8f, DiploWearinessCap = 30f, DiploPeaceRisk = 10f;
        /// <summary>
        /// Kings: war on a side they have a ground against when their whole army is WarRatioWithGround its strength, without one
        /// at WarRatio; a weakening on a neighbour they think worse of than WeakenBelow; called off after WeakeningRaids raids
        /// with CooldownHours pause; two kings make peace no sooner than MinWarHours into a war.
        /// </summary>
        public static float DiploAiWarRatioWithGround = 1.2f, DiploAiWarRatio = 3f, DiploAiWeakenBelow = -8f, DiploAiMinWarHours = 48f;
        public static float DiploWeakeningCooldownHours = 72f;
        public static int DiploWeakeningRaids = 4;
        /// <summary>Natural relations (§22): personal affinity between rulers (−max..+max), random border events and treaty-break thresholds.</summary>
        public static float DiploRulerAffinityMax = 15f;
        public static float DiploEventChancePerHour = 0.03f, DiploEventMin = 6f, DiploEventMax = 14f, DiploEventHours = 120f;
        public static float DiploAiBreakAllianceBelow = 0f, DiploAiBreakEmbassyBelow = -15f;
        /// <summary>A weakening's raid: this share of the army (at least WeakeningMinParty), back after losing RetreatLosses of it or killing KillGoal times its number.</summary>
        public static float DiploWeakeningShare = 0.2f, DiploWeakeningRetreatLosses = 0.4f, DiploWeakeningKillGoal = 1f;
        public static int DiploWeakeningMinParty = 3;
        /// <summary>Far away a weakening meets only those at work: this share of the victim's people.</summary>
        public static float DiploWeakeningGuardShare = 0.3f;
        /// <summary>The player's army as diplomacy weighs it: units within this of the hall.</summary>
        public static float DiploPlayerArmyRadius = 120f;
        /// <summary>Weakening raiders may burn work buildings (fields, mines, sawmills) this far from the town hall, not nearer.</summary>
        public static float DiploOutlyingMetres = 35f;
    }
}
