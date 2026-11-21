using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using BattleOfAges.AI;
using BattleOfAges.InputSystem;
using BattleOfAges.Managers;
using BattleOfAges.RTS;

namespace BattleOfAges.UI
{
    /// <summary>
    /// Speaking to an envoy in the reception hall (E, docs/GAME_DESIGN.md §22.12): whose it is, what it offers, what its king
    /// thinks of you and why; accept or turn it down (a Net.DiplomacyCommand, so a guest's answer reaches the host too).
    /// </summary>
    public sealed class EnvoyOfferUI : MonoBehaviour
    {
        private static EnvoyOfferUI instance;
        public static bool IsVisible => instance != null && instance.window != null && instance.window.activeSelf;
        /// <summary>The words shown (tests).</summary>
        public static string Text => instance != null && instance.text != null ? instance.text.text : "";

        private GameObject window;
        private RectTransform panel;
        private TMP_Text text;
        private Button yes, no;
        private int envoyId = -1;
        private readonly List<AttitudePart> parts = new List<AttitudePart>();

        public static void Open(int envoyId)
        {
            if (instance == null)
            {
                instance = new GameObject("EnvoyOfferUI").AddComponent<EnvoyOfferUI>();
                instance.Build();
            }
            instance.envoyId = envoyId;
            instance.window.SetActive(true);
            PopIn.On(instance.panel);
            UiSound.Play(UiSound.Kind.Open);
            instance.Refresh();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        public static void CloseWindow() { if (instance != null) instance.Close(); }

        public void Close()
        {
            if (window == null || !window.activeSelf) return;
            window.SetActive(false);
            GameModeManager modes = GameContext.Modes;
            if (!GameWindows.AnyModalOpen && !GameWindows.Paused && (modes == null || modes.CurrentMode == GameMode.FirstPerson))
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private void Update()
        {
            if (!IsVisible) return;
            if (UniversalInput.GetKeyDownEscape() || Diplomacy.Envoy(envoyId) == null) Close();
        }

        private void Refresh()
        {
            DiplomacyEnvoy e = Diplomacy.Envoy(envoyId);
            if (e == null) { Close(); return; }
            int me = UnitSpatialGrid.TeamPlayer;
            var sb = new StringBuilder();
            sb.Append(Loc.Pick($"<size=125%><b>Посол «{Diplomacy.NameOf(e.From)}»</b></size>\n\n", $"<size=125%><b>The envoy of “{Diplomacy.NameOf(e.From)}”</b></size>\n\n"));
            sb.Append(Loc.Pick("Пропонує: ", "Offers: ")).Append($"<b><color=#f2cc73>{Diplomacy.OfferName(e.Offer, e.Wood, e.Ore)}</color></b>\n");
            sb.Append(e.Offer switch
            {
                OfferKind.Pact => Loc.Pick("Ніхто з вас не нападатиме на іншого; війна в цей час — порушена угода й подвійний дебаф.\n", "Neither of you attacks the other; a war meanwhile breaks it, with a double debuff.\n"),
                OfferKind.Embassies => Loc.Pick("Обидва двори знатимуть одне про одного; стосунки повільно ростуть.\n", "Both courts learn of each other; relations slowly grow.\n"),
                OfferKind.Alliance => Loc.Pick("Союзники не воюють між собою; напад на одного — підстава для другого, і король іде на війну за вас.\n", "Allies do not fight each other; an attack on one is a ground for the other, and the king goes to war for you.\n"),
                _ => Loc.Pick($"Бої припиняться, далі перемир'я на {Combat.GameBalance.DiploTruceHours / 24f:0} днів.\n", $"The fighting stops, then a truce of {Combat.GameBalance.DiploTruceHours / 24f:0} days.\n")
            });
            int att = Diplomacy.Attitude(e.From, me, parts);
            sb.Append('\n').Append(Loc.Pick("Їхнє ставлення до вас: ", "Their attitude to you: ")).Append($"<b>{(att > 0 ? "+" : "")}{att}</b>\n");
            foreach (AttitudePart p in parts) sb.Append($"  <color={(p.Value >= 0 ? "#8fd07a" : "#e07a66")}>{p}</color>\n");
            float left = (float)(e.WaitUntil - Combat.WorldClock.GameHours);
            sb.Append('\n').Append(Loc.Pick($"<color=#b8ab92>Чекатиме ще {left:0} год.</color>", $"<color=#b8ab92>Will wait {left:0} h more.</color>"));
            text.text = sb.ToString();
        }

        private void Answer(bool accept)
        {
            Net.CommandBus.Submit(new Net.DiplomacyCommand { Action = Net.DiplomacyCommand.Answer, Envoy = envoyId, Accept = accept });
            UiSound.Play(UiSound.Kind.Click);
            Close();
        }

        private void Build()
        {
            Canvas canvas = UiTheme.CreateCanvas("EnvoyCanvas", 127);
            canvas.transform.SetParent(transform, false);
            window = canvas.gameObject;
            panel = UiTheme.Rect(canvas.transform, "Window", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(640f, 600f));
            UiTheme.PanelImage(panel);
            UiTheme.TextButton(panel, "Close", "×", new Vector2(1f, 1f), new Vector2(-16f, -14f), new Vector2(46f, 44f), Close, 28);
            RectTransform body = UiTheme.Rect(panel, "Body", new Vector2(0.5f, 1f), new Vector2(0f, -24f), new Vector2(580f, 470f));
            body.pivot = new Vector2(0.5f, 1f);
            body.anchoredPosition = new Vector2(0f, -24f);
            text = UiTheme.Label(body, "Text", "", 18, TextAnchor.UpperLeft, UiTheme.Ink);
            LocText.Detach(text);
            text.richText = true;
            text.textWrappingMode = TextWrappingModes.Normal;
            yes = UiTheme.TextButton(panel, "Accept", "", new Vector2(0.5f, 0f), new Vector2(-130f, 50f), new Vector2(220f, 56f), () => Answer(true), 18);
            no = UiTheme.TextButton(panel, "Decline", "", new Vector2(0.5f, 0f), new Vector2(130f, 50f), new Vector2(220f, 56f), () => Answer(false), 18);
            TMP_Text t = yes.GetComponentInChildren<TMP_Text>(); LocText.Detach(t); t.text = Loc.Pick("Прийняти", "Accept");
            t = no.GetComponentInChildren<TMP_Text>(); LocText.Detach(t); t.text = Loc.Pick("Відмовити", "Turn down");
        }
    }
}
