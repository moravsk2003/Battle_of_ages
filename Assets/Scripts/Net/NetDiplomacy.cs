using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.AI;

namespace BattleOfAges.Net
{
    /// <summary>The host's diplomacy for its guests: the whole state, and the kingdoms as the host sees them (they live there).</summary>
    [Serializable]
    public sealed class NetDiplomacy
    {
        public string State = "";
        public List<Diplomacy.Side> Sides = new List<Diplomacy.Side>();
    }

    /// <summary>
    /// Diplomacy in a game with others (docs/GAME_DESIGN.md §22.12, 0.4.0): the kings are the host's, so is diplomacy. The host
    /// tells every guest the whole of it when it changes (and every ClockSeconds anyway: a guest just in, or one whose new game
    /// had just begun, gets it soon); a guest decides nothing (Diplomacy.Tick runs on the host only) and sends its orders - war,
    /// a weakening, an offer, its answer to an envoy - to the host, which carries them out for the players' side. The players
    /// are one side to the kings for now (Diplomacy.PlayersAsOne).
    /// </summary>
    public sealed partial class NetSession
    {
        public const byte DiplomacyMessage = 22, DiplomacyOrderMessage = 23;
        private const float DiplomacyCheckSeconds = 0.5f;
        private string lastDiplomacy;
        private float nextDiplomacyCheck, nextDiplomacyAnyway;

        /// <summary>Guests told the diplomacy so far (tests).</summary>
        public int DiplomacyTold { get; private set; }

        /// <summary>The host, each frame: the state to its guests when it changed, or every ClockSeconds.</summary>
        private void TellDiplomacy(float now)
        {
            if (link == null || !link.IsHost || guestOf.Count == 0 || now < nextDiplomacyCheck) return;
            nextDiplomacyCheck = now + DiplomacyCheckSeconds;
            string json = Diplomacy.SaveJson();
            if (json == lastDiplomacy && now < nextDiplomacyAnyway) return;
            lastDiplomacy = json;
            nextDiplomacyAnyway = now + ClockSeconds;
            var told = new NetDiplomacy { State = json, Sides = Diplomacy.Sides() };
            BroadcastText(DiplomacyMessage, JsonUtility.ToJson(told));
            DiplomacyTold++;
        }

        private void ReceiveDiplomacy(int peer, byte kind, string text)
        {
            if (kind == DiplomacyMessage)
            {
                if (link.IsHost) return;
                NetDiplomacy told = JsonUtility.FromJson<NetDiplomacy>(text);
                string before = Diplomacy.SaveJson();
                Diplomacy.Told(told.State, told.Sides);
                SayWhatChanged(before);
                DiplomacyTold++;
                return;
            }
            if (kind == DiplomacyOrderMessage && link.IsHost)
            {
                DiplomacyCommand order = JsonUtility.FromJson<DiplomacyCommand>(text);
                order.Issuer = -1 - peer; // (not this machine's player: no sound here, no payment from the host's stock)
                CommandBus.Run(order);
                nextDiplomacyCheck = 0f; // the answer goes out at once
            }
        }

        /// <summary>A guest: this order is the host's to carry out (true: sent).</summary>
        public bool SendDiplomacyOrder(DiplomacyCommand order)
        {
            if (link == null || link.IsHost) return false;
            Send(0, DiplomacyOrderMessage, JsonUtility.ToJson(order));
            return true;
        }

        /// <summary>
        /// A guest hears of it as the host does: a war, a weakening or a peace with the players, a treaty signed, an envoy waiting
        /// (the host's own words come from Diplomacy as it happens there).
        /// </summary>
        private static void SayWhatChanged(string beforeJson)
        {
            DiplomacyState before = string.IsNullOrEmpty(beforeJson) ? null : JsonUtility.FromJson<DiplomacyState>(beforeJson);
            if (before == null || !before.Neutral) return; // (the first word from the host: nothing to compare)
            int me = RTS.UnitSpatialGrid.TeamPlayer;
            foreach (DiplomacyRelation now in Diplomacy.State.Relations)
            {
                if (now.A != me) continue;
                DiplomacyRelation was = before.Relations.Find(r => r.A == now.A && r.B == now.B);
                int wasStance = was != null ? was.Stance : 0;
                string who = Diplomacy.NameOf(now.B);
                if (now.Stance != wasStance)
                    UI.StrategyHud.Notify(now.Stance == 0 ? UI.Loc.Pick($"Мир з «{who}»", $"Peace with “{who}”")
                                          : UI.Loc.Pick($"«{who}»: {Diplomacy.StanceName((Stance)now.Stance)} з гравцями", $"“{who}”: {Diplomacy.StanceName((Stance)now.Stance)} with the players"));
                if (now.Alliance && (was == null || !was.Alliance)) UI.StrategyHud.Notify(UI.Loc.Pick($"Союз із «{who}»", $"Alliance with “{who}”"));
                if (now.Embassies && (was == null || !was.Embassies)) UI.StrategyHud.Notify(UI.Loc.Pick($"Обмін посольствами з «{who}»", $"Embassies exchanged with “{who}”"));
                if (now.PactUntil > (was != null ? was.PactUntil : 0) + 1.0) UI.StrategyHud.Notify(UI.Loc.Pick($"Пакт про ненапад із «{who}»", $"Non-aggression pact with “{who}”"));
            }
            foreach (DiplomacyEnvoy e in Diplomacy.State.Envoys)
                if (e.Waiting && e.To == me && !before.Envoys.Exists(x => x.Id == e.Id && x.Waiting))
                    UI.StrategyHud.Notify(UI.Loc.Pick($"Посол «{Diplomacy.NameOf(e.From)}» чекає в прийомному залі: {Diplomacy.OfferName(e.Offer)}",
                                                      $"An envoy of “{Diplomacy.NameOf(e.From)}” waits in the reception hall: {Diplomacy.OfferName(e.Offer)}"));
        }
    }
}
