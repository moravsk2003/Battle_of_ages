using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.InputSystem;
using BattleOfAges.Managers;
using BattleOfAges.RTS;
using BattleOfAges.SaveLoad;

namespace BattleOfAges.UI
{
    /// <summary>
    /// The diplomacy window (J, or from the world map; docs/GAME_DESIGN.md §22.12): every kingdom, nearest first, with where
    /// we stand; the chosen one's attitude to us with its reasons, the grounds either side has, and what can be done from
    /// here without the hall - declare war or a weakening (a messenger from the map), call our weakening off. Peace and
    /// treaties are signed in the reception hall. Each action goes as a Net.DiplomacyCommand.
    /// </summary>
    public sealed class DiplomacyUI : MonoBehaviour
    {
        private const int Rows = 12;
        private const float PanelW = 1100f, PanelH = 840f;
        private const float Left = 24f, RowW = 360f, RowH = 50f, RowGap = 4f, Top = -84f;
        private const float RightX = Left + RowW + 24f, RightW = PanelW - RightX - Left;
        private const float CardH = 584f, ActionsY = -680f, ActionsH = 54f, OffersY = -746f, OffersH = 62f, ButtonGap = 10f;
        private static DiplomacyUI instance;
        public static bool IsVisible => instance != null && instance.window != null && instance.window.activeSelf;

        private GameObject window;
        private RectTransform panel;
        private readonly Button[] rows = new Button[Rows];
        private Button prevPage, nextPage, warButton, weakenButton, endButton, endTreatyButton, embassyButton;
        private static readonly OfferKind[] Offers = { OfferKind.Peace, OfferKind.PeaceWithPayment, OfferKind.Pact, OfferKind.Embassies, OfferKind.Alliance };
        private readonly Button[] offerButtons = new Button[Offers.Length];
        private OfferKind endKind;
        private TMP_Text details, pageText;
        private List<Diplomacy.Side> sides = new List<Diplomacy.Side>();
        private int page, chosenTeam = -1;
        private float refresh;
        private readonly List<AttitudePart> parts = new List<AttitudePart>();

        /// <summary>The words of the chosen kingdom's card (tests).</summary>
        public static string DetailsText => instance != null && instance.details != null ? instance.details.text : "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (instance == null) instance = new GameObject("DiplomacyUI").AddComponent<DiplomacyUI>();
        }

        private void Awake()
        {
            if (instance != null && instance != this) { Destroy(gameObject); return; }
            instance = this;
            DontDestroyOnLoad(gameObject);
            Build();
            window.SetActive(false);
        }

        private void OnDestroy() { if (instance == this) instance = null; }

        public static void Open(int team = -1)
        {
            if (instance == null) Boot();
            instance.Show(team);
        }

        public static void CloseWindow() { if (instance != null) instance.Close(); }

        private void Show(int team)
        {
            window.SetActive(true);
            PopIn.On(panel);
            UiSound.Play(UiSound.Kind.Open);
            if (team >= 0) chosenTeam = team;
            Refresh();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        public void Close()
        {
            if (window == null || !window.activeSelf) return;
            window.SetActive(false);
            UiSound.Play(UiSound.Kind.Open);
            GameModeManager modes = GameContext.Modes;
            if (!GameWindows.AnyModalOpen && !GameWindows.Paused && (modes == null || modes.CurrentMode == GameMode.FirstPerson))
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private void Update()
        {
            bool key = KeybindsManager.GetKeyDown(KeyAction.Diplomacy);
            if (IsVisible)
            {
                if (key || UniversalInput.GetKeyDownEscape()) { Close(); return; }
                refresh -= Time.unscaledDeltaTime;
                if (refresh <= 0f) Refresh();
                return;
            }
            if (key && SaveSystem.InGame && !GameWindows.Paused && !GameWindows.AnyModalOpen) Show(-1);
        }

        // ------------------------------------------------------------------ what it shows

        private void Refresh()
        {
            refresh = 1f;
            sides = Diplomacy.Sides();
            Vector3 home = Vector3.zero;
            bool haveHome = false;
            foreach (Diplomacy.Side s in sides) if (s.Team == UnitSpatialGrid.TeamPlayer) { home = s.Home; haveHome = true; }
            sides.RemoveAll(s => s.Team == UnitSpatialGrid.TeamPlayer);
            if (haveHome) sides.Sort((a, b) => Flat(a.Home, home).CompareTo(Flat(b.Home, home)));
            int pages = Mathf.Max(1, (sides.Count + Rows - 1) / Rows);
            page = Mathf.Clamp(page, 0, pages - 1);
            if (chosenTeam < 0 && sides.Count > 0) chosenTeam = sides[0].Team;

            for (int i = 0; i < Rows; i++)
            {
                int at = page * Rows + i;
                bool shown = at < sides.Count;
                rows[i].gameObject.SetActive(shown);
                if (!shown) continue;
                Diplomacy.Side s = sides[at];
                Stance st = Diplomacy.StanceOf(UnitSpatialGrid.TeamPlayer, s.Team);
                string km = haveHome ? $"  {Flat(s.Home, home) / 1000f:0.0} км" : "";
                TMP_Text t = rows[i].GetComponentInChildren<TMP_Text>();
                t.text = $"{s.Name}{(s.Empire ? Loc.Pick(" (імперія)", " (empire)") : s.Free ? Loc.Pick(" (вільний герой)", " (free hero)") : "")}\n<size=80%>{Diplomacy.StanceName(st)}{km}</size>";
                t.color = s.Team == chosenTeam ? UiTheme.Gold : st == Stance.War ? UiTheme.Bad : st == Stance.Weakening ? new Color(0.95f, 0.6f, 0.3f) : UiTheme.Ink;
            }
            pageText.text = $"{page + 1} / {pages}";
            prevPage.interactable = page > 0;
            nextPage.interactable = page < pages - 1;
            ShowChosen();
        }

        private void ShowChosen()
        {
            int me = UnitSpatialGrid.TeamPlayer;
            Diplomacy.Side? chosen = null;
            foreach (Diplomacy.Side s in sides) if (s.Team == chosenTeam) chosen = s;
            if (chosen == null)
            {
                details.text = Loc.Pick("Королівств поруч немає.", "No kingdoms about.");
                warButton.gameObject.SetActive(false);
                weakenButton.gameObject.SetActive(false);
                endButton.gameObject.SetActive(false);
                endTreatyButton.gameObject.SetActive(false);
                embassyButton.gameObject.SetActive(false);
                foreach (Button b in offerButtons) b.gameObject.SetActive(false);
                return;
            }
            Diplomacy.Side k = chosen.Value;
            Stance st = Diplomacy.StanceOf(me, k.Team);
            var sb = new StringBuilder();
            sb.Append($"<size=130%><b>{k.Name}</b></size>\n");
            sb.Append(Loc.Pick("Стан: ", "Stance: ")).Append($"<b>{Diplomacy.StanceName(st)}</b>");
            int by = Diplomacy.Declarer(me, k.Team);
            if (st != Stance.Peace && by >= 0) sb.Append(by == me ? Loc.Pick(" (оголосили ви)", " (declared by you)") : Loc.Pick(" (оголосили вам)", " (declared on you)"));
            if (Diplomacy.InTruce(me, k.Team)) sb.Append(Loc.Pick(", перемир'я", ", truce"));
            sb.Append('\n');
            if (!Diplomacy.Active) sb.Append(Loc.Pick("<color=#d9a066>Старе збереження: усі воюють з усіма, як до дипломатії.</color>\n", "<color=#d9a066>An old save: everyone at war with everyone, as before diplomacy.</color>\n"));

            int att = Diplomacy.Attitude(k.Team, me, parts);
            sb.Append('\n').Append(Loc.Pick("Ставлення до вас: ", "Attitude to you: ")).Append($"<b>{Signed(att)}</b>\n");
            foreach (AttitudePart p in parts) sb.Append($"  <color={(p.Value >= 0 ? "#8fd07a" : "#e07a66")}>{Signed(p.Value)}</color> {p.Reason}\n");

            sb.Append('\n').Append(Loc.Pick("Ваші підстави проти них: ", "Your grounds against them: "));
            AppendGrounds(sb, me, k.Team);
            sb.Append(Loc.Pick("Їхні підстави проти вас: ", "Their grounds against you: "));
            AppendGrounds(sb, k.Team, me);
            DiplomacyRelation r = Diplomacy.Relation(me, k.Team);
            if (st == Stance.Weakening && r != null)
                sb.Append(Loc.Pick($"Ослаблення: убито робітників {r.VictimLost} з {r.VictimWorkers}, набігів {r.Raids}\n", $"Weakening: workers killed {r.VictimLost} of {r.VictimWorkers}, raids {r.Raids}\n"));

            bool ground = Diplomacy.HasGround(me, k.Team);
            sb.Append('\n');
            if (st == Stance.Peace)
            {
                sb.Append(ground ? Loc.Pick("Є підстава: війна без дебафу.", "You have a ground: war without the debuff.")
                                 : Loc.Pick($"Без підстави: війна −{GameBalance.DiploWarWithoutGround:0}, ослаблення −{GameBalance.DiploWeakeningWithoutGround:0} до стосунків з усіма.",
                                            $"Without a ground: war −{GameBalance.DiploWarWithoutGround:0}, weakening −{GameBalance.DiploWeakeningWithoutGround:0} with everyone."));
                sb.Append('\n');
            }
            // Treaties in force, and what the embassy sees there
            if (r != null)
            {
                var signed = new List<string>();
                if (r.PactUntil > WorldClock.GameHours) signed.Add(Loc.Pick($"пакт ще {(float)(r.PactUntil - WorldClock.GameHours) / 24f:0.#} дн.", $"pact, {(float)(r.PactUntil - WorldClock.GameHours) / 24f:0.#} d left"));
                if (r.Embassies) signed.Add(Loc.Pick("посольства", "embassies"));
                if (r.Alliance) signed.Add(Loc.Pick("союз", "alliance"));
                if (signed.Count > 0) sb.Append(Loc.Pick("Угоди: ", "Treaties: ")).Append(string.Join(", ", signed)).Append('\n');
                AppendEmbassy(sb, Loc.Pick("Ваше посольство в них", "Your embassy there"), Diplomacy.EmbassyOf(me, k.Team));
                AppendEmbassy(sb, Loc.Pick("Їхнє посольство у вас", "Their embassy here"), Diplomacy.EmbassyOf(k.Team, me));
                if (Diplomacy.EmbassyStands(me, k.Team))
                {
                    var wars = new List<string>();
                    foreach (Diplomacy.Side o in sides) if (o.Team != k.Team && Diplomacy.StanceOf(k.Team, o.Team) != Stance.Peace) wars.Add(o.Name);
                    float mine = Diplomacy.TrySide(me, out Diplomacy.Side us) ? us.Power : 0f;
                    string strength = mine > 0f ? Loc.Pick($"їхнє військо ×{k.Power / mine:0.##} від вашого", $"their army ×{k.Power / mine:0.##} of yours") : Loc.Pick("їхнє військо невідоме", "their army unknown");
                    sb.Append(Loc.Pick($"<color=#b8ab92>Посольство доповідає: {strength}; воюють з: {(wars.Count > 0 ? string.Join(", ", wars) : "ніким")}</color>\n",
                                       $"<color=#b8ab92>The embassy reports: {strength}; at war with: {(wars.Count > 0 ? string.Join(", ", wars) : "nobody")}</color>\n"));
                }
            }
            DiplomacyEnvoy envoy = Diplomacy.EnvoyOnWay(me, k.Team);
            DiplomacyEnvoy theirs = Diplomacy.EnvoyOnWay(k.Team, me);
            if (envoy != null) sb.Append('\n').Append(Loc.Pick($"Ваш посол у дорозі ({Diplomacy.OfferName(envoy.Offer, envoy.Wood, envoy.Ore)}): ще {(float)(envoy.ArriveAt - WorldClock.GameHours):0.#} год.", $"Your envoy is on the way ({Diplomacy.OfferName(envoy.Offer, envoy.Wood, envoy.Ore)}): {(float)(envoy.ArriveAt - WorldClock.GameHours):0.#} h more"));
            if (theirs != null && theirs.Waiting) sb.Append('\n').Append(Loc.Pick($"<color=#f2cc73>Їхній посол чекає у вашому залі: {Diplomacy.OfferName(theirs.Offer)}</color>", $"<color=#f2cc73>Their envoy waits in your hall: {Diplomacy.OfferName(theirs.Offer)}</color>"));
            sb.Append('\n').Append(Building.ReceptionHallNode.Stands
                ? Loc.Pick("<color=#b8ab92>Мир і угоди — послом із вашого прийомного залу. На кнопках: чи погодяться зараз.</color>", "<color=#b8ab92>Peace and treaties: by an envoy from your reception hall. On the buttons: would they sign now.</color>")
                : Loc.Pick("<color=#b8ab92>Мир і угоди — лише з прийомного залу (збудуйте його).</color>", "<color=#b8ab92>Peace and treaties: only from a reception hall (build one).</color>"));
            details.text = sb.ToString();

            SetText(warButton, Loc.Pick("Оголосити війну", "Declare war"));
            SetText(weakenButton, Loc.Pick("Оголосити ослаблення", "Declare a weakening"));
            SetText(endButton, Loc.Pick("Припинити ослаблення", "Call the weakening off"));
            bool canAct = Diplomacy.Active;
            warButton.gameObject.SetActive(canAct && st != Stance.War);
            weakenButton.gameObject.SetActive(canAct && st == Stance.Peace);
            endButton.gameObject.SetActive(canAct && st == Stance.Weakening && by == me);
            endKind = r != null && r.Alliance ? OfferKind.Alliance : OfferKind.Embassies;
            SetText(endTreatyButton, endKind == OfferKind.Alliance ? Loc.Pick("Розірвати союз", "End the alliance") : Loc.Pick("Розірвати посольства", "End the embassies"));
            endTreatyButton.gameObject.SetActive(canAct && r != null && (r.Alliance || r.Embassies));
            SetText(embassyButton, Loc.Pick($"Збудувати посольство\n<size=80%>{GameBalance.EmbassyWood} дер., {GameBalance.EmbassyOre} руди</size>", $"Build an embassy\n<size=80%>{GameBalance.EmbassyWood} wood, {GameBalance.EmbassyOre} ore</size>"));
            embassyButton.gameObject.SetActive(canAct && r != null && r.Embassies && Diplomacy.EmbassyOf(me, k.Team) == null && !Net.NetSession.IsGuest);
            bool hall = Building.ReceptionHallNode.Stands || Diplomacy.EmbassyStands(me, k.Team);
            for (int i = 0; i < Offers.Length; i++)
            {
                OfferKind kind = Offers[i];
                bool can = canAct && envoy == null && Diplomacy.CanOffer(me, k.Team, kind, out _)
                           && !(kind == OfferKind.PeaceWithPayment && Net.NetSession.IsGuest); // (a payment comes from the host's stock)
                offerButtons[i].gameObject.SetActive(can);
                if (!can) continue;
                int wood = kind == OfferKind.PeaceWithPayment ? GameBalance.DiploPaymentWood : 0, ore = kind == OfferKind.PeaceWithPayment ? GameBalance.DiploPaymentOre : 0;
                int yes = Diplomacy.Acceptance(k.Team, me, kind, wood, ore);
                string name = kind switch
                {
                    OfferKind.Peace => Loc.Pick("Мир", "Peace"),
                    OfferKind.PeaceWithPayment => Loc.Pick($"Мир + {wood} дер., {ore} руди", $"Peace + {wood} wood, {ore} ore"),
                    OfferKind.Pact => Loc.Pick("Пакт про ненапад", "Non-aggression pact"),
                    OfferKind.Embassies => Loc.Pick("Обмін посольствами", "Exchange embassies"),
                    _ => Loc.Pick("Союз", "Alliance")
                };
                SetText(offerButtons[i], $"{name}\n<size=80%><color={(yes > 0 ? "#8fd07a" : "#e07a66")}>{Signed(yes)} {(yes > 0 ? Loc.Pick("згодні", "yes") : Loc.Pick("ні", "no"))}</color></size>");
                offerButtons[i].interactable = hall;
            }
            LayoutRow(ActionsY, ActionsH, 220f, warButton, weakenButton, endButton, embassyButton, endTreatyButton);
            LayoutRow(OffersY, OffersH, 260f, offerButtons);
        }

        private static void AppendEmbassy(StringBuilder sb, string whose, DiplomacyEmbassy e)
        {
            if (e == null) return;
            float left = (float)(e.ReadyAt - WorldClock.GameHours);
            sb.Append(whose).Append(": ").Append(left > 0f ? Loc.Pick($"будується, ще {left:0} год.", $"going up, {left:0} h more") : Loc.Pick("стоїть", "stands")).Append('\n');
        }

        private static void AppendGrounds(StringBuilder sb, int holder, int against)
        {
            bool any = false;
            foreach (DiplomacyGround g in Diplomacy.GroundsOf(holder, against))
            {
                float hours = (float)(g.Until - WorldClock.GameHours);
                sb.Append(any ? "; " : "").Append(Diplomacy.GroundName((GroundKind)g.Kind)).Append(Loc.Pick($" ({hours / 24f:0.#} дн.)", $" ({hours / 24f:0.#} d)"));
                any = true;
            }
            sb.Append(any ? "\n" : Loc.Pick("немає\n", "none\n"));
        }

        private static string Signed(int v) => v > 0 ? "+" + v : v.ToString();
        private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        private void Act(int action, OfferKind kind = OfferKind.Peace)
        {
            if (chosenTeam < 0) return;
            var c = new Net.DiplomacyCommand { Action = action, Team = chosenTeam, Kind = (int)kind };
            if (kind == OfferKind.PeaceWithPayment) { c.Wood = GameBalance.DiploPaymentWood; c.Ore = GameBalance.DiploPaymentOre; }
            Net.CommandBus.Submit(c);
            Refresh();
        }

        // ------------------------------------------------------------------ layout

        private void Build()
        {
            Canvas canvas = UiTheme.CreateCanvas("DiplomacyCanvas", 126);
            canvas.transform.SetParent(transform, false);
            window = canvas.gameObject;
            panel = UiTheme.Rect(canvas.transform, "Window", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(PanelW, PanelH));
            UiTheme.PanelImage(panel);
            RectTransform head = UiTheme.Rect(panel, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -14f), new Vector2(600f, 44f));
            TMP_Text title = UiTheme.Label(head, "Text", "", 30, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            LocText.Detach(title);
            title.text = Loc.Pick("Дипломатія", "Diplomacy");
            UiTheme.Divider(panel, -62f, 600f);
            UiTheme.TextButton(panel, "Close", "×", new Vector2(1f, 1f), new Vector2(-16f, -14f), new Vector2(46f, 44f), Close, 28);

            for (int i = 0; i < Rows; i++)
            {
                int row = i;
                rows[i] = UiTheme.TextButton(panel, "Row" + i, "", new Vector2(0f, 1f), new Vector2(Left, Top - i * (RowH + RowGap)), new Vector2(RowW, RowH), () => Choose(row), 16);
                FitButtonLabel(rows[i], 16f, 11f);
            }
            const float pagesH = 44f;
            float pagesY = OffersY - (OffersH - pagesH) * 0.5f;
            prevPage = UiTheme.TextButton(panel, "Prev", "‹", new Vector2(0f, 1f), new Vector2(Left, pagesY), new Vector2(70f, pagesH), () => { page--; Refresh(); }, 24);
            nextPage = UiTheme.TextButton(panel, "Next", "›", new Vector2(0f, 1f), new Vector2(Left + RowW - 70f, pagesY), new Vector2(70f, pagesH), () => { page++; Refresh(); }, 24);
            RectTransform pg = UiTheme.Rect(panel, "Page", new Vector2(0f, 1f), new Vector2(Left + 76f, pagesY), new Vector2(RowW - 152f, pagesH));
            pageText = UiTheme.Label(pg, "Text", "", 18, TextAnchor.MiddleCenter, UiTheme.InkDim);
            LocText.Detach(pageText);

            RectTransform card = UiTheme.Rect(panel, "Card", new Vector2(0f, 1f), new Vector2(RightX, Top), new Vector2(RightW, CardH));
            details = UiTheme.Label(card, "Text", "", 18, TextAnchor.UpperLeft, UiTheme.Ink);
            LocText.Detach(details);
            details.richText = true;
            details.textWrappingMode = TextWrappingModes.Normal;
            details.enableAutoSizing = true;
            details.fontSizeMax = 18f;
            details.fontSizeMin = 12f;

            warButton = UiTheme.TextButton(panel, "War", "", new Vector2(0f, 1f), new Vector2(RightX, ActionsY), new Vector2(220f, ActionsH), () => Act(Net.DiplomacyCommand.War), 15);
            weakenButton = UiTheme.TextButton(panel, "Weaken", "", new Vector2(0f, 1f), new Vector2(RightX, ActionsY), new Vector2(220f, ActionsH), () => Act(Net.DiplomacyCommand.Weakening), 15);
            endButton = UiTheme.TextButton(panel, "EndWeaken", "", new Vector2(0f, 1f), new Vector2(RightX, ActionsY), new Vector2(220f, ActionsH), () => Act(Net.DiplomacyCommand.EndWeakening), 15);
            embassyButton = UiTheme.TextButton(panel, "BuildEmbassy", "", new Vector2(0f, 1f), new Vector2(RightX, ActionsY), new Vector2(220f, ActionsH), () => Act(Net.DiplomacyCommand.BuildEmbassy), 14);
            endTreatyButton = UiTheme.TextButton(panel, "EndTreaty", "", new Vector2(0f, 1f), new Vector2(RightX, ActionsY), new Vector2(220f, ActionsH), () => Act(Net.DiplomacyCommand.EndTreaty, endKind), 15);
            FitButtonLabel(warButton, 15f, 11f);
            FitButtonLabel(weakenButton, 15f, 11f);
            FitButtonLabel(endButton, 15f, 11f);
            FitButtonLabel(embassyButton, 14f, 10f);
            FitButtonLabel(endTreatyButton, 15f, 11f);
            // The offers an envoy can carry (each with whether they would sign it now)
            for (int i = 0; i < Offers.Length; i++)
            {
                OfferKind kind = Offers[i];
                offerButtons[i] = UiTheme.TextButton(panel, "Offer" + kind, "", new Vector2(0f, 1f), new Vector2(RightX, OffersY), new Vector2(216f, OffersH), () => Act(Net.DiplomacyCommand.Offer, kind), 15);
                FitButtonLabel(offerButtons[i], 15f, 11f);
            }
        }

        private static void FitButtonLabel(Button b, float maxSize, float minSize)
        {
            TMP_Text t = b.GetComponentInChildren<TMP_Text>();
            LocText.Detach(t);
            t.richText = true;
            t.margin = new Vector4(10f, 4f, 10f, 4f);
            t.enableAutoSizing = true;
            t.fontSizeMax = maxSize;
            t.fontSizeMin = minSize;
        }

        private static void LayoutRow(float y, float height, float maxButtonWidth, params Button[] buttons)
        {
            int count = 0;
            for (int i = 0; i < buttons.Length; i++)
                if (buttons[i].gameObject.activeSelf) count++;
            if (count == 0) return;
            float w = Mathf.Min(maxButtonWidth, (RightW - ButtonGap * (count - 1)) / count);
            int at = 0;
            for (int i = 0; i < buttons.Length; i++)
            {
                if (!buttons[i].gameObject.activeSelf) continue;
                RectTransform rt = (RectTransform)buttons[i].transform;
                rt.anchoredPosition = new Vector2(RightX + at * (w + ButtonGap), y);
                rt.sizeDelta = new Vector2(w, height);
                at++;
            }
        }

        private static void SetText(Button b, string text)
        {
            TMP_Text t = b.GetComponentInChildren<TMP_Text>();
            LocText.Detach(t);
            t.text = text;
        }

        private void Choose(int row)
        {
            int at = page * Rows + row;
            if (at < sides.Count) chosenTeam = sides[at].Team;
            UiSound.Play(UiSound.Kind.Click);
            Refresh();
        }
    }
}
