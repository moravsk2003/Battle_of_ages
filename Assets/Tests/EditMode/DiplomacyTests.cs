using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.RTS;
using BattleOfAges.SaveLoad;
using BattleOfAges.World;

namespace BattleOfAges.Tests
{
    /// <summary>
    /// Diplomacy 0.4.0 (docs/GAME_DESIGN.md §22.12): a neutral start, war and weakening declared one-sidedly, grounds and the
    /// debuff without one, attitudes with their reasons, kings choosing a stance, peace by weariness and by envoys, saves.
    /// </summary>
    public class DiplomacyTests
    {
        private const int Me = UnitSpatialGrid.TeamPlayer, A = UnitSpatialGrid.TeamKingdomFirst, B = A + 1, C = A + 2;
        private readonly List<GameObject> extra = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            UnitSpatialGrid.Clear();
            Random.InitState(7);
            WorldClock.GameHours = 0;
            Diplomacy.Reset(neutral: true);
        }

        [TearDown]
        public void TearDown()
        {
            NpcKingdom.RemoveAll();
            foreach (GameObject go in extra) if (go != null) Object.DestroyImmediate(go);
            extra.Clear();
            foreach (HostileMobAI m in Object.FindObjectsByType<HostileMobAI>(FindObjectsSortMode.None)) Object.DestroyImmediate(m.gameObject);
            UnitSpatialGrid.Clear();
            Diplomacy.Reset(neutral: false);
            WorldClock.GameHours = 0;
            WorldSettings.Set(0, 0f);
        }

        private static int OpinionsOf(int to)
        {
            int n = 0;
            foreach (DiplomacyOpinion o in Diplomacy.State.Opinions) if (o.To == to) n++;
            return n;
        }

        [Test]
        public void AnOldSave_IsAllAtWar_ANewGame_AllAtPeace_CampsAsBefore()
        {
            Diplomacy.Reset(neutral: false);
            Assert.IsTrue(UnitSpatialGrid.Hostile(A, B), "before diplomacy every king fought every king");
            Assert.IsTrue(UnitSpatialGrid.Hostile(A, Me));
            Diplomacy.LoadJson("");
            Assert.IsFalse(Diplomacy.Active, "a save without diplomacy keeps its wars");

            Diplomacy.Reset(neutral: true);
            Assert.IsFalse(UnitSpatialGrid.Hostile(A, B), "a new game: peace with no treaties");
            Assert.IsFalse(UnitSpatialGrid.Hostile(A, Me));
            Assert.IsTrue(UnitSpatialGrid.Hostile(UnitSpatialGrid.TeamHostile, Me), "camps are always enemies");
            Assert.IsFalse(UnitSpatialGrid.Hostile(UnitSpatialGrid.TeamHostile, A), "and leave the kings alone");
            Assert.IsTrue(UnitSpatialGrid.Hostile(Me, Net.RemoteUnits.RemotePlayerTeam + 1), "other players' sides: as before");
        }

        [Test]
        public void ThePlayers_AreOneSideToTheKings_AndFightEachOtherAsBefore()
        {
            int guest = Net.RemoteUnits.RemotePlayerTeam + 2, bot = Net.GuestBot.TeamOf(2);
            Assert.IsFalse(UnitSpatialGrid.Hostile(A, guest), "at peace with the players: with a guest too");
            Assert.IsFalse(UnitSpatialGrid.Hostile(A, bot), "and with its bot");
            Diplomacy.Declare(guest, A, Stance.War);
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(Me, A), "a guest's war is the players' war");
            Assert.IsTrue(UnitSpatialGrid.Hostile(A, Me) && UnitSpatialGrid.Hostile(A, guest) && UnitSpatialGrid.Hostile(A, bot));
            Assert.IsTrue(UnitSpatialGrid.Hostile(Me, guest), "players fight each other as before");
            Assert.AreEqual(Stance.War, Diplomacy.AiStance(A, bot, 1f, 1f, false));
        }

        [Test]
        public void AWarWithoutAGround_SoursEveryone_AndGivesTheVictimAGround()
        {
            Assert.IsTrue(Diplomacy.Declare(A, B, Stance.War));
            Assert.IsTrue(UnitSpatialGrid.Hostile(A, B) && UnitSpatialGrid.Hostile(B, A), "one side declares, both fight");
            Assert.IsFalse(UnitSpatialGrid.Hostile(A, C));
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(B, A));
            Assert.AreEqual(A, Diplomacy.Declarer(A, B));
            Assert.IsTrue(Diplomacy.HasGround(B, A), "the victim has a ground");
            Assert.IsFalse(Diplomacy.HasGround(A, B));

            var parts = new List<AttitudePart>();
            Assert.AreEqual(-(int)GameBalance.DiploWarWithoutGround, Diplomacy.Attitude(C, A, parts), "everyone thinks less of it");
            Assert.AreEqual(Diplomacy.ReasonName(OpinionReason.WarWithoutGround), parts[0].Reason, "and says why");
            Assert.AreEqual(-(int)(GameBalance.DiploWarWithoutGround + GameBalance.DiploWarOpinion), Diplomacy.Attitude(B, A), "the victim: the debuff and the war");

            Diplomacy.AddGround(C, A, GroundKind.Attacked, 10f);
            Assert.IsTrue(Diplomacy.Declare(C, A, Stance.War));
            Assert.AreEqual(0, OpinionsOf(C), "with a ground: no debuff");
        }

        [Test]
        public void AWeakening_HalfTheDebuff_AQuarterOfTheWorkersGivesAGround_OnlyItsDeclarerCallsItOff()
        {
            Assert.IsTrue(Diplomacy.Declare(A, Me, Stance.Weakening, victimWorkers: 8));
            Assert.AreEqual(Stance.Weakening, Diplomacy.StanceOf(Me, A));
            Assert.IsTrue(UnitSpatialGrid.Hostile(A, Me), "a weakening is fought");
            Assert.AreEqual(-(int)GameBalance.DiploWeakeningWithoutGround, Diplomacy.Attitude(C, A));
            Assert.IsFalse(Diplomacy.HasGround(Me, A), "a weakening alone gives no ground");

            Diplomacy.CountKills(A, Me, 2);
            Assert.IsFalse(Diplomacy.HasGround(Me, A), "a quarter is not more than a quarter");
            Diplomacy.CountKills(A, Me, 1);
            Assert.IsTrue(Diplomacy.HasGround(Me, A), "3 of 8 workers: a ground for war");

            Assert.IsFalse(Diplomacy.EndWeakening(Me, A), "the victim cannot call it off");
            Assert.IsTrue(Diplomacy.EndWeakening(A, Me));
            Assert.AreEqual(Stance.Peace, Diplomacy.StanceOf(A, Me));
            Assert.IsFalse(Diplomacy.InTruce(A, Me), "called off: no truce");
        }

        [Test]
        public void AWarInATruce_BreaksIt_DoublesTheDebuff()
        {
            Diplomacy.Declare(A, B, Stance.War);
            Diplomacy.MakePeace(A, B);
            Assert.IsFalse(UnitSpatialGrid.Hostile(A, B));
            Assert.IsTrue(Diplomacy.InTruce(A, B));
            Diplomacy.Declare(A, B, Stance.War);
            Assert.AreEqual(-(int)(GameBalance.DiploWarWithoutGround * 3f), Diplomacy.Attitude(C, A), "the first war's −20 and the truce-breaker's −40");
            bool broken = false;
            foreach (DiplomacyGround g in Diplomacy.GroundsOf(B, A)) broken |= g.Kind == (int)GroundKind.BrokenTreaty;
            Assert.IsTrue(broken, "a broken treaty is a ground");
            Assert.IsFalse(Diplomacy.InTruce(A, B));
        }

        [Test]
        public void Opinions_Fade_AndGroundsRunOut()
        {
            Diplomacy.Declare(A, B, Stance.War);
            WorldClock.GameHours = GameBalance.DiploDebuffHours * 0.5f;
            Assert.AreEqual(-(int)(GameBalance.DiploWarWithoutGround * 0.5f), Diplomacy.Attitude(C, A), "half-way: half of it");
            WorldClock.GameHours = GameBalance.DiploBrokenTreatyHours + 1f;
            Assert.IsFalse(Diplomacy.HasGround(B, A), "a ground holds for a while");
            WorldClock.GameHours = GameBalance.DiploDebuffHours + 1f;
            Diplomacy.Tick();
            Assert.AreEqual(0, OpinionsOf(A), "a faded opinion goes");
        }

        [Test]
        public void Diplomacy_SurvivesASave()
        {
            Diplomacy.Declare(A, B, Stance.Weakening, 5);
            Diplomacy.AddGround(C, A, GroundKind.Attacked, 50f);
            string json = Diplomacy.SaveJson();
            Diplomacy.Reset(neutral: true);
            Assert.IsFalse(UnitSpatialGrid.Hostile(A, B));
            Diplomacy.LoadJson(json);
            Assert.IsTrue(Diplomacy.Active);
            Assert.IsTrue(UnitSpatialGrid.Hostile(A, B));
            Assert.AreEqual(Stance.Weakening, Diplomacy.StanceOf(B, A));
            Assert.AreEqual(A, Diplomacy.Declarer(A, B));
            Assert.IsTrue(Diplomacy.HasGround(C, A));
        }

        [Test]
        public void Kings_ChooseWarWeakeningOrNothing()
        {
            Assert.IsNull(Diplomacy.AiStance(A, B, 10f, 10f, false), "no grudge, no ground: left alone");
            Assert.AreEqual(Stance.War, Diplomacy.AiStance(A, B, 31f, 10f, false), "far stronger: war");
            Diplomacy.AddGround(A, B, GroundKind.Attacked, 10f);
            Assert.AreEqual(Stance.War, Diplomacy.AiStance(A, B, 13f, 10f, false), "a ground and a little stronger: war");
            Assert.IsNull(Diplomacy.AiStance(A, B, 100f, 10f, true), "the Empire only answers");

            Diplomacy.AddOpinion(A, C, OpinionReason.Raided, -20f, 100f);
            Assert.AreEqual(Stance.Weakening, Diplomacy.AiStance(A, C, 10f, 10f, false), "a grudge, no strength for war: a weakening");
            Diplomacy.Declare(A, C, Stance.War);
            Diplomacy.MakePeace(A, C);
            Assert.IsNull(Diplomacy.AiStance(A, C, 10f, 10f, false), "a truce is kept");

            Diplomacy.Reset(neutral: false);
            Assert.AreEqual(Stance.War, Diplomacy.AiStance(A, B, 1f, 10f, false), "an old save: war as before");
        }

        [Test]
        public void TiredKings_MakePeace_AnEnvoyIsRefusedWhileTheyAreNot()
        {
            Diplomacy.Declare(A, B, Stance.War);
            Assert.IsTrue(Diplomacy.SendPeaceEnvoy(B, A, out _), "a king needs no hall of the player's");
            Assert.IsNotNull(Diplomacy.EnvoyOnWay(B, A));
            Assert.IsFalse(Diplomacy.SendPeaceEnvoy(B, A, out _), "one at a time");
            Diplomacy.Declare(Me, C, Stance.War);
            Assert.IsFalse(Diplomacy.SendPeaceEnvoy(Me, C, out string why), "the player: only from a reception hall");
            StringAssert.Contains(Loc(), why);

            WorldClock.GameHours = GameBalance.EnvoyMinHours + 1f;
            Diplomacy.Tick();
            Assert.IsNull(Diplomacy.EnvoyOnWay(B, A), "it got there");
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(A, B), "not tired yet: refused");

            WorldClock.GameHours = 5 * 24f;
            Assert.Greater(Diplomacy.PeaceAcceptance(A, B, 0f), 0, "five days of war: weary");
            Diplomacy.Tick();
            Assert.AreEqual(Stance.Peace, Diplomacy.StanceOf(A, B), "two weary kings make peace");
            Assert.IsTrue(Diplomacy.InTruce(A, B));
        }

        private static string Loc() => UI.Loc.Pick("залу", "hall");

        // ------------------------------------------------------------------ treaties (part two)

        [Test]
        public void Treaties_PactAtPeaceOnly_EmbassiesFromNeutral_AllianceTakesTrust()
        {
            Assert.IsTrue(Diplomacy.CanOffer(A, B, OfferKind.Pact, out _));
            Assert.IsFalse(Diplomacy.CanOffer(A, B, OfferKind.Peace, out _), "no peace to make at peace");
            Assert.Greater(Diplomacy.Acceptance(B, A, OfferKind.Embassies, 0, 0), 0, "embassies from a neutral attitude");
            Assert.LessOrEqual(Diplomacy.Acceptance(B, A, OfferKind.Pact, 0, 0), 0, "a pact needs some good will");
            Assert.LessOrEqual(Diplomacy.Acceptance(B, A, OfferKind.Alliance, 0, 0), 0, "an alliance takes trust");

            Diplomacy.AddOpinion(B, A, OpinionReason.Peace, 40f, 1000f);
            Assert.Greater(Diplomacy.Acceptance(B, A, OfferKind.Pact, 0, 0), 0);
            Assert.Greater(Diplomacy.Acceptance(B, A, OfferKind.Alliance, 0, 0), 0, "with 40 of good will");
            Diplomacy.Sign(A, B, OfferKind.Pact);
            Assert.IsTrue(Diplomacy.InPact(A, B));
            Assert.IsFalse(Diplomacy.CanOffer(A, B, OfferKind.Pact, out _), "signed already");
            Diplomacy.Sign(A, B, OfferKind.Embassies);
            int before = Diplomacy.Attitude(B, A);
            WorldClock.GameHours = 5 * 24f;
            Assert.Greater(Diplomacy.Attitude(B, A), before - 15, "embassies grow while the old good will fades");
            Assert.IsNull(Diplomacy.AiStance(A, B, 100f, 10f, false), "a pact is kept");
        }

        [Test]
        public void AnAlly_GoesToWarForTheVictim_WithoutTheDebuff_AndCanBeLeft()
        {
            Diplomacy.Sign(A, B, OfferKind.Alliance);
            Assert.IsTrue(Diplomacy.Allied(A, B));
            Diplomacy.Declare(C, A, Stance.War);
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(B, C), "the ally joins in");
            Assert.AreEqual(0, OpinionsOf(B), "with its ground: no debuff");

            int allied = Diplomacy.Attitude(A, B);
            Assert.IsTrue(Diplomacy.EndTreaty(B, A, OfferKind.Alliance));
            Assert.IsFalse(Diplomacy.Allied(A, B));
            Assert.AreEqual(allied - (int)GameBalance.DiploAllianceOpinion - (int)GameBalance.DiploTreatyEndOpinion, Diplomacy.Attitude(A, B),
                            "the alliance's good gone, and the one left behind remembers");
        }

        [Test]
        public void AnEmbassy_ByTheTreatyOnly_PaidAndBuilt_ShortensTheRoad_WinsTheHost_ClosesInWar()
        {
            NpcKingdom k1 = NpcKingdom.Found(Vector3.zero, "K1", 0, 10);
            NpcKingdom k2 = NpcKingdom.Found(new Vector3(3000f, 0f, 0f), "K2", 0, 10);
            int a = k1.Team, b = k2.Team;
            k1.Economy.Wood = 100f; k1.Economy.Ore = 20f;
            Assert.IsFalse(Diplomacy.BuildEmbassy(a, b, out _), "not without the treaty");
            Diplomacy.Sign(a, b, OfferKind.Embassies);
            Assert.IsTrue(Diplomacy.BuildEmbassy(a, b, out string why), why);
            Assert.AreEqual(100f - GameBalance.EmbassyWood, k1.Economy.Wood, 1e-3, "the builder pays");
            Assert.IsFalse(Diplomacy.BuildEmbassy(a, b, out _), "one there");
            Assert.IsFalse(Diplomacy.EmbassyStands(a, b), "going up");

            int before = Diplomacy.Attitude(b, a);
            WorldClock.GameHours = GameBalance.EmbassyBuildHours + 5 * 24f;
            Assert.IsTrue(Diplomacy.EmbassyStands(a, b));
            Assert.Greater(Diplomacy.Attitude(b, a), before, "an embassy at court wins the host over");

            Diplomacy.Declare(a, b, Stance.War);
            Assert.IsTrue(Diplomacy.SendEnvoy(a, b, OfferKind.Peace, 0, 0, out _));
            Assert.Greater(Diplomacy.EnvoyOnWay(a, b).ArriveAt - WorldClock.GameHours, 2.0, "war closed it: the long road again (3 km)");
            Assert.IsNull(Diplomacy.EmbassyOf(a, b), "a war closes the embassy");
            Assert.IsFalse(Diplomacy.Relation(a, b).Embassies);
            Assert.GreaterOrEqual(k2.Economy.Wood, GameBalance.EmbassyWood, "the building goes to the host");
        }

        [Test]
        public void AStandingEmbassy_IsTheRoad_EnvoysSignWithinTheHour()
        {
            NpcKingdom k1 = NpcKingdom.Found(Vector3.zero, "K1", 0, 10);
            NpcKingdom k2 = NpcKingdom.Found(new Vector3(3000f, 0f, 0f), "K2", 0, 10);
            k1.Economy.Wood = 100f; k1.Economy.Ore = 20f;
            Diplomacy.Sign(k1.Team, k2.Team, OfferKind.Embassies);
            Diplomacy.BuildEmbassy(k1.Team, k2.Team, out _);
            WorldClock.GameHours = GameBalance.EmbassyBuildHours + 1f;
            Assert.IsTrue(Diplomacy.SendEnvoy(k1.Team, k2.Team, OfferKind.Pact, 0, 0, out _));
            Assert.AreEqual(GameBalance.DiploEmbassyEnvoyHours, Diplomacy.EnvoyOnWay(k1.Team, k2.Team).ArriveAt - WorldClock.GameHours, 1e-3, "no road: through the embassy");
        }

        [Test]
        public void APeacesPayment_GoesWithTheEnvoy_BackIfRefused_ToTheReceiverIfTaken()
        {
            NpcKingdom k1 = NpcKingdom.Found(Vector3.zero, "K1", 0, 10);
            NpcKingdom k2 = NpcKingdom.Found(new Vector3(300f, 0f, 0f), "K2", 0, 10);
            Diplomacy.Declare(k1.Team, k2.Team, Stance.War);
            k1.Economy.Wood = 600f;
            float wood2 = k2.Economy.Wood;

            Assert.IsTrue(Diplomacy.SendEnvoy(k1.Team, k2.Team, OfferKind.PeaceWithPayment, 50, 0, out string why), why);
            Assert.AreEqual(550f, k1.Economy.Wood, 1e-3, "the payment leaves with the envoy");
            WorldClock.GameHours = 10f;
            Diplomacy.Tick();
            Assert.AreEqual(Stance.War, Diplomacy.StanceOf(k1.Team, k2.Team), "fresh from a war: refused");
            Assert.AreEqual(600f, k1.Economy.Wood, 1e-3, "and the payment comes back");

            Assert.IsTrue(Diplomacy.SendEnvoy(k1.Team, k2.Team, OfferKind.PeaceWithPayment, 500, 0, out why), why);
            WorldClock.GameHours = 20f;
            Diplomacy.Tick();
            Assert.AreEqual(Stance.Peace, Diplomacy.StanceOf(k1.Team, k2.Team), "a rich payment buys it");
            Assert.AreEqual(wood2 + 500f, k2.Economy.Wood, 1e-3, "the receiver has it");
            Assert.AreEqual(100f, k1.Economy.Wood, 1e-3);
        }

        // ------------------------------------------------------------------ kings in the world

        private HealthComponent PlayerUnit(Vector3 at, UnitRank rank, int count = 1)
        {
            HealthComponent first = null;
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject("Worker", typeof(HealthComponent), typeof(CombatUnit));
                go.transform.position = at + Vector3.right * i;
                go.AddComponent<Equipment>();
                UnitProgress.Setup(go, rank);
                HealthComponent hp = go.GetComponent<HealthComponent>();
                hp.InitializeHealth(hp.MaxHealth);
                UnitSpatialGrid.Register(go.GetComponent<CombatUnit>(), hp, Me, 0.4f);
                extra.Add(go);
                if (first == null) first = hp;
            }
            UnitSpatialGrid.Refresh();
            return first;
        }

        [Test]
        public void AKingAtPeace_LeavesThePlayerBe_WithAGrudge_SendsAFewAtTheWorkers()
        {
            NpcKingdom k = NpcKingdom.Found(Vector3.zero, "Test", 0, 10);
            for (int i = 0; i < 12; i++) k.AddSubject(UnitRank.Warrior, k.Spot(), withModel: false);
            HealthComponent worker = PlayerUnit(new Vector3(300f, 0f, 0f), UnitRank.Person, 2);
            Assert.IsFalse(k.ConsiderRaid(worker), "at peace and no grudge: no raid");
            Assert.IsFalse(UnitSpatialGrid.Hostile(k.Team, Me));

            Diplomacy.AddOpinion(k.Team, Me, OpinionReason.Raided, -20f, 100f);
            Assert.IsTrue(k.ConsiderRaid(worker), "a grudge: a weakening");
            Assert.AreEqual(Stance.Weakening, Diplomacy.StanceOf(k.Team, Me), "declared before the raid");
            Assert.IsTrue(k.RaidIsWeakening);
            int few = Mathf.Max(GameBalance.DiploWeakeningMinParty, Mathf.RoundToInt(12 * GameBalance.DiploWeakeningShare));
            Assert.AreEqual(few, k.Raiders.Count, "a small party, not the army");
            foreach (HostileMobAI m in k.Raiders)
            {
                Assert.AreNotSame(k.King, m, "the king stays home");
                Assert.IsTrue(m.Harrier, "they hunt workers");
            }
            k.EndRaid(retreat: false);
            foreach (HostileMobAI m in k.Subjects) Assert.IsFalse(m.Harrier);
        }

        [Test]
        public void FarAway_AWeakening_KillsAtWork_LeavesTheHall()
        {
            WorldSettings.Set(2024, WorldSettings.DefaultSize);
            KingdomState a = Far("Перше", new Vector3(0f, 0f, 3000f), A, 30, 10);
            KingdomState b = Far("Друге", new Vector3(0f, 0f, 3600f), B, 26, 14);
            var world = new List<KingdomState> { a, b };
            Diplomacy.AddOpinion(A, B, OpinionReason.Raided, -20f, 1000f);
            Assert.IsTrue(FarWorld.ConsiderRaid(a, world));
            ArmyState army = a.Armies[0];
            Assert.IsTrue(army.Weakening, "a weakening's raid");
            Assert.IsFalse(army.WithHero, "the king stays home");
            Assert.AreEqual(Stance.Weakening, Diplomacy.StanceOf(A, B));
            int hall = b.HallHealth;
            var rng = new System.Random(5);
            for (int h = 0; h < 40; h++)
            {
                a.Age += 1f;
                FarWorld.Hour(a, world, 1f, rng);
            }
            Assert.AreEqual(hall, b.HallHealth, "the hall is not touched");
            Assert.IsFalse(b.Defeated);
            Assert.IsTrue(b.HasKing, "nor the king");
            Assert.Less(b.Subjects.Count, 40, "some at work fell");
        }

        [Test]
        public void TwoNpcKings_ExchangeEnvoys_BuildEmbassies_SignPactAndAlliance_AndBreakWhenSoured()
        {
            NpcKingdom k1 = NpcKingdom.Found(Vector3.zero, "K1", 4, 200);
            NpcKingdom k2 = NpcKingdom.Found(new Vector3(2000f, 0f, 0f), "K2", 4, 200);
            k1.Economy.Ore = 50f;
            k2.Economy.Ore = 50f;
            DiplomacyRelation rel = Diplomacy.Relation(k1.Team, k2.Team, true);
            rel.RulersMet = true; // deterministic starting attitude = 0

            // Envoys between NPCs sign Embassies and build them automatically
            for (int h = 0; h < 200 && !rel.Embassies; h++)
            {
                WorldClock.GameHours += 1.0;
                Diplomacy.Tick();
            }
            Assert.IsTrue(rel.Embassies, "NPC kings should exchange embassies on their own");
            Assert.IsNotNull(Diplomacy.EmbassyOf(k1.Team, k2.Team));
            Assert.IsNotNull(Diplomacy.EmbassyOf(k2.Team, k1.Team));

            // Once embassies stand and warm relations, kings sign Pact, and with goodwill an Alliance
            WorldClock.GameHours += GameBalance.EmbassyBuildHours + 10 * 24.0;
            for (int h = 0; h < 200 && !Diplomacy.InPact(k1.Team, k2.Team); h++)
            {
                WorldClock.GameHours += 1.0;
                Diplomacy.Tick();
            }
            Assert.IsTrue(Diplomacy.InPact(k1.Team, k2.Team), "NPC kings should sign a pact as relations grow");

            Diplomacy.AddOpinion(k1.Team, k2.Team, OpinionReason.Peace, 30f, 1000f);
            Diplomacy.AddOpinion(k2.Team, k1.Team, OpinionReason.Peace, 30f, 1000f);
            for (int h = 0; h < 200 && !Diplomacy.Allied(k1.Team, k2.Team); h++)
            {
                WorldClock.GameHours += 1.0;
                Diplomacy.Tick();
            }
            Assert.IsTrue(Diplomacy.Allied(k1.Team, k2.Team), "friendly NPC kings should form an alliance");

            // Soured attitude breaks alliance and then embassies
            Diplomacy.AddOpinion(k1.Team, k2.Team, OpinionReason.Raided, -100f, 200f);
            Diplomacy.AddOpinion(k1.Team, k2.Team, OpinionReason.BrokenTreaty, -50f, 200f);
            WorldClock.GameHours += 1.0;
            Diplomacy.Tick();
            Assert.IsFalse(Diplomacy.Allied(k1.Team, k2.Team), "soured king breaks the alliance");
            WorldClock.GameHours += 1.0;
            Diplomacy.Tick();
            Assert.IsFalse(rel.Embassies, "deeply soured king closes the embassies");

            // War peace with payment between NPCs
            Diplomacy.Reset(neutral: true);
            DiplomacyRelation warRel = Diplomacy.Relation(k1.Team, k2.Team, true);
            warRel.RulersMet = true;
            Diplomacy.Declare(k1.Team, k2.Team, Stance.War);
            k1.Economy.Wood = 200f; k1.Economy.Ore = 50f;
            float k2OreBefore = k2.Economy.Ore;
            Diplomacy.AddOpinion(k1.Team, k2.Team, OpinionReason.Peace, 80f, 200f); // k1 wants peace strongly
            Diplomacy.AddOpinion(k2.Team, k1.Team, OpinionReason.Peace, 15f, 200f); // k2 needs a payment to accept (+20 from 50 wood + 10 ore)
            Assert.LessOrEqual(Diplomacy.Acceptance(k2.Team, k1.Team, OfferKind.Peace, 0, 0), 0);
            Assert.Greater(Diplomacy.Acceptance(k2.Team, k1.Team, OfferKind.PeaceWithPayment, GameBalance.DiploPaymentWood, GameBalance.DiploPaymentOre), 0);

            float oldChance = GameBalance.DiploAiOfferChancePerHour;
            GameBalance.DiploAiOfferChancePerHour = 1f;
            try
            {
                for (int h = 0; h < 250 && Diplomacy.StanceOf(k1.Team, k2.Team) != Stance.Peace; h++)
                {
                    WorldClock.GameHours += 1.0;
                    Diplomacy.Tick();
                }
            }
            finally { GameBalance.DiploAiOfferChancePerHour = oldChance; }
            Assert.AreEqual(Stance.Peace, Diplomacy.StanceOf(k1.Team, k2.Team), "NPC king buys peace with payment");
            Assert.AreEqual(k2OreBefore + GameBalance.DiploPaymentOre, k2.Economy.Ore, 1e-3f);
        }

        [Test]
        public void RealKingdoms_CanStartWeakeningAgainstEachOther_AndCooldownStopsLoop()
        {
            NpcKingdom k1 = NpcKingdom.Found(Vector3.zero, "K1", 6, 10);
            NpcKingdom k2 = NpcKingdom.Found(new Vector3(400f, 0f, 0f), "K2", 6, 10);
            for (int i = 0; i < 6; i++)
            {
                k1.AddSubject(UnitRank.Warrior, k1.Spot(), withModel: false);
                k2.AddSubject(UnitRank.Warrior, k2.Spot(), withModel: false);
            }
            UnitSpatialGrid.Refresh();
            Diplomacy.AddOpinion(k1.Team, k2.Team, OpinionReason.Raided, -25f, 500f);

            Assert.IsTrue(k1.ConsiderRaid(), "real kingdom starts weakening despite enemy king at home");
            Assert.AreEqual(Stance.Weakening, Diplomacy.StanceOf(k1.Team, k2.Team));
            Assert.IsTrue(k1.RaidIsWeakening);
            k1.EndRaid(retreat: false);

            for (int i = 1; i < GameBalance.DiploWeakeningRaids; i++) Diplomacy.CountRaid(k1.Team, k2.Team);
            WorldClock.GameHours += 1.0;
            Diplomacy.Tick();
            Assert.AreEqual(Stance.Peace, Diplomacy.StanceOf(k1.Team, k2.Team), "weakening ends after max raids");
            Assert.IsNull(Diplomacy.AiStance(k1.Team, k2.Team, 100f, 100f, false), "cooldown stops immediate re-weakening");

            WorldClock.GameHours += GameBalance.DiploWeakeningCooldownHours + 1.0;
            Assert.AreEqual(Stance.Weakening, Diplomacy.AiStance(k1.Team, k2.Team, 100f, 100f, false), "after cooldown can weaken again if still angry");
        }

        [Test]
        public void Rulers_RollPersonalAffinity_AndSuccessionRerollsIt()
        {
            Random.InitState(42);
            NpcKingdom k1 = NpcKingdom.Found(Vector3.zero, "K1", 2, 10);
            NpcKingdom k2 = NpcKingdom.Found(new Vector3(2000f, 0f, 0f), "K2", 2, 10);
            WorldClock.GameHours += 1.0;
            Diplomacy.Tick();

            DiplomacyRelation rel = Diplomacy.Relation(k1.Team, k2.Team);
            Assert.IsNotNull(rel);
            Assert.IsTrue(rel.RulersMet);
            int rulerOps = 0;
            foreach (DiplomacyOpinion o in Diplomacy.State.Opinions)
                if (o.Reason == (int)OpinionReason.RulerSympathy || o.Reason == (int)OpinionReason.RulerAntipathy)
                {
                    rulerOps++;
                    Assert.AreEqual(0f, o.FadeHours, "ruler affinity lasts while the king lives");
                }
            Assert.Greater(rulerOps, 0, "rulers should roll personal affinity");

            WorldClock.GameHours += 500.0;
            Diplomacy.Tick();
            int afterWait = 0;
            foreach (DiplomacyOpinion o in Diplomacy.State.Opinions)
                if (o.Reason == (int)OpinionReason.RulerSympathy || o.Reason == (int)OpinionReason.RulerAntipathy) afterWait++;
            Assert.AreEqual(rulerOps, afterWait, "ruler affinity does not fade over time");

            Random.InitState(99);
            int oldA = Diplomacy.Attitude(k1.Team, k2.Team), oldB = Diplomacy.Attitude(k2.Team, k1.Team);
            Diplomacy.OnNewRuler(k1.Team);
            Assert.IsTrue(rel.RulersMet, "new ruler re-rolls against neighbors");
            Assert.IsTrue(Diplomacy.Attitude(k1.Team, k2.Team) != oldA || Diplomacy.Attitude(k2.Team, k1.Team) != oldB, "succession changes personal ruler affinity");
        }

        private static KingdomState Far(string name, Vector3 at, int team, int warriors, int people)
        {
            var s = new KingdomState { Name = name, Home = at, Hall = 2, HallHealth = GameBalance.TownHallHealth[2], HasKing = true, Team = team };
            s.King = new UnitState { Rank = (int)UnitRank.General, Position = at };
            s.KingClass = (int)HeroClass.Tank;
            for (int i = 0; i < warriors; i++) s.Subjects.Add(new UnitState { Rank = (int)UnitRank.Warrior, Position = at });
            for (int i = 0; i < people; i++) s.Subjects.Add(new UnitState { Rank = (int)UnitRank.Person, Position = at });
            s.Age = 100f;
            return s.EnsureIds();
        }
    }
}
