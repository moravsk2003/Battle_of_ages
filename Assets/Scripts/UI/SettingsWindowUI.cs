using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using BattleOfAges.CameraSystem;
using BattleOfAges.InputSystem;
using BattleOfAges.Managers;
using BattleOfAges.Player;
using TMPro;

namespace BattleOfAges.UI
{
    /// <summary>
    /// Shared 5-tab settings window (Controls, Audio, Graphics, Keybinds, Game) used by both
    /// the Main Menu and the in-game Pause Menu so every setting stays available and in sync.
    /// </summary>
    public sealed class SettingsWindowUI : MonoBehaviour
    {
        private const int SettingsTabCount = 5;
        private const float ChoiceButtonWidth = 360f;

        public RectTransform Panel { get; private set; }
        public bool IsRebinding => activeRebindAction.HasValue || lastRebindFrame == Time.frameCount;

        private Action onClose;
        private readonly List<(GameObject page, Image tab)> settingsTabs = new List<(GameObject, Image)>();
        private readonly List<Action> refreshers = new List<Action>();
        private readonly Dictionary<KeyAction, TMP_Text> keybindButtonTexts = new Dictionary<KeyAction, TMP_Text>();
        private readonly Dictionary<KeyAction, TMP_Text> keybindLabelTexts = new Dictionary<KeyAction, TMP_Text>();
        private RectTransform backButtonRt;
        private GameObject resetKeysButton;
        private KeyAction? activeRebindAction;
        private int lastRebindFrame = -1;

        public static SettingsWindowUI Build(Transform parent, string name, Vector2 anchoredPosition, Action onClose)
        {
            RectTransform win = UiTheme.Rect(parent, name, new Vector2(0.5f, 0.5f), anchoredPosition, new Vector2(1040f, 640f));
            SettingsWindowUI ui = win.gameObject.AddComponent<SettingsWindowUI>();
            ui.Panel = win;
            ui.onClose = onClose;
            ui.BuildContents();
            return ui;
        }

        private void OnEnable()
        {
            activeRebindAction = null;
            KeybindsManager.OnKeybindsChanged -= RefreshKeybindButtonTexts;
            KeybindsManager.OnKeybindsChanged += RefreshKeybindButtonTexts;
            Loc.Changed -= OnLanguageChanged;
            Loc.Changed += OnLanguageChanged;
            Refresh();
        }

        private void OnDisable()
        {
            activeRebindAction = null;
            KeybindsManager.OnKeybindsChanged -= RefreshKeybindButtonTexts;
            Loc.Changed -= OnLanguageChanged;
            SettingsManager.Instance?.SavePendingSettings();
        }

        private void Update()
        {
            if (activeRebindAction != null)
            {
                CheckForRebindKeyPress();
            }
        }

        public void CancelRebind()
        {
            if (activeRebindAction != null)
            {
                activeRebindAction = null;
                RefreshKeybindButtonTexts();
            }
        }

        public void Refresh()
        {
            for (int i = 0; i < refreshers.Count; i++)
                refreshers[i]?.Invoke();
            RefreshKeybindButtonTexts();
        }

        private void OnLanguageChanged()
        {
            Refresh();
        }

        /// <summary>Opens a category's page (its key-reset button only with the keys).</summary>
        public void ShowTab(int index)
        {
            activeRebindAction = null;
            for (int i = 0; i < settingsTabs.Count; i++)
            {
                bool open = i == index;
                settingsTabs[i].page.SetActive(open);
                settingsTabs[i].tab.color = open ? Color.white : new Color(0.62f, 0.6f, 0.58f);
                TMP_Text label = settingsTabs[i].tab.GetComponentInChildren<TMP_Text>();
                if (label != null) label.color = open ? UiTheme.Gold : UiTheme.InkDim;
            }
            bool keys = index == 3;
            if (resetKeysButton != null) resetKeysButton.SetActive(keys);
            if (backButtonRt != null)
                backButtonRt.anchoredPosition = new Vector2(keys ? -145f : 0f, 24f);
            RefreshKeybindButtonTexts();
        }

        private void BuildContents()
        {
            RectTransform win = Panel;
            UiTheme.PanelImage(win);
            UiTheme.Label(UiTheme.Rect(win, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -14f), new Vector2(600f, 50f)),
                "Text", "Налаштування", 32, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            UiTheme.Divider(win, -64f, 520f);
            PopIn.On(win);

            // Tab 0: Controls
            RectTransform control = SettingsTab(win, "Керування", 0);
            int row = 0;
            SliderRow(control, row++, "FpsSensSlider", "Миша від першої особи",
                SettingsManager.MIN_SENSITIVITY, SettingsManager.MAX_SENSITIVITY,
                () => SettingsManager.Instance != null ? SettingsManager.Instance.FpsSensitivity : 1f,
                v => SettingsManager.Instance?.SetFpsSensitivity(v),
                v => v.ToString("0.0"));
            SliderRow(control, row++, "MapSensSlider", "Перетяг мапи",
                SettingsManager.MIN_SENSITIVITY, SettingsManager.MAX_MAP_SENSITIVITY,
                () => SettingsManager.Instance != null ? SettingsManager.Instance.MapSensitivity : 1f,
                v => SettingsManager.Instance?.SetMapSensitivity(v),
                v => v.ToString("0.0"));
            SliderRow(control, row, "ZoomSlider", "Зум колесом на мапі",
                SettingsManager.MIN_ZOOM_SENSITIVITY, SettingsManager.MAX_ZOOM_SENSITIVITY,
                () => SettingsManager.Instance != null ? SettingsManager.Instance.ZoomSensitivity : 1f,
                v => SettingsManager.Instance?.SetZoomSensitivity(v),
                v => v.ToString("0.0"));

            // Tab 1: Audio
            RectTransform sound = SettingsTab(win, "Звук", 1);
            int sRow = 0;
            SliderRow(sound, sRow++, "VolSlider", "Гучність",
                SettingsManager.MIN_VOLUME, SettingsManager.MAX_VOLUME,
                () => SettingsManager.Instance != null ? SettingsManager.Instance.MasterVolume : 1f,
                v => SettingsManager.Instance?.SetMasterVolume(v),
                v => Mathf.RoundToInt(v * 100f) + "%");
            SliderRow(sound, sRow++, "MusicSlider", "Музика",
                SettingsManager.MIN_VOLUME, SettingsManager.MAX_VOLUME,
                () => SettingsManager.Instance != null ? SettingsManager.Instance.MusicVolume : 0.85f,
                v => SettingsManager.Instance?.SetMusicVolume(v),
                v => Mathf.RoundToInt(v * 100f) + "%");
            SliderRow(sound, sRow++, "SfxSlider", "Ефекти світу",
                SettingsManager.MIN_VOLUME, SettingsManager.MAX_VOLUME,
                () => SettingsManager.Instance != null ? SettingsManager.Instance.SfxVolume : 1f,
                v => SettingsManager.Instance?.SetSfxVolume(v),
                v => Mathf.RoundToInt(v * 100f) + "%");
            SliderRow(sound, sRow, "AmbienceSlider", "Оточення та інтерфейс",
                SettingsManager.MIN_VOLUME, SettingsManager.MAX_VOLUME,
                () => SettingsManager.Instance != null ? SettingsManager.Instance.AmbienceVolume : 0.9f,
                v => SettingsManager.Instance?.SetAmbienceVolume(v),
                v => Mathf.RoundToInt(v * 100f) + "%");

            // Tab 2: Graphics
            Transform screen = ScrollList(SettingsTab(win, "Графіка", 2));
            CycleRow(screen, "Row_Graphics", "Графіка", () => GraphicsQuality.CurrentName, GraphicsQuality.Cycle);
            CycleRow(screen, "Row_UiScale", "Масштаб інтерфейсу", () => DisplaySettings.ScaleName, DisplaySettings.CycleScale);
            CycleRow(screen, "Row_FullScreen", "Повний екран",
                () => DisplaySettings.FullScreen ? Loc.Pick("так", "Yes") : Loc.Pick("вікно", "Windowed"),
                DisplaySettings.ToggleFullScreen);
            CycleRow(screen, "Row_Resolution", "Роздільність", () => DisplaySettings.ResolutionName, DisplaySettings.CycleResolution);
            CycleRow(screen, "Row_VSync", "VSync",
                () => DisplaySettings.VSync ? Loc.Pick("увімк.", "On") : Loc.Pick("вимк.", "Off"),
                DisplaySettings.ToggleVSync);
            CycleRow(screen, "Row_FrameCap", "Ліміт кадрів", () => DisplaySettings.FrameCapName, DisplaySettings.CycleFrameCap);

            // Tab 3: Keybinds
            RectTransform keys = SettingsTab(win, "Клавіші", 3);
            Transform keyRows = ScrollList(keys);
            foreach (KeyAction action in Enum.GetValues(typeof(KeyAction)))
            {
                KeyAction captured = action;
                var rowTexts = CreateRowWithLabel(keyRows, $"Row_{action}", KeybindsManager.GetActionDisplayName(action), () => StartRebinding(captured));
                LocText.Detach(rowTexts.label);
                LocText.Detach(rowTexts.value);
                keybindLabelTexts[action] = rowTexts.label;
                keybindButtonTexts[action] = rowTexts.value;
            }

            // Tab 4: Game
            Transform game = ScrollList(SettingsTab(win, "Гра", 4));
            CycleRow(game, "Row_Language", "Мова", () => Loc.Name, Loc.Cycle);
            CycleRow(game, "Row_AutoRun", "Автобіг",
                () => MoveSettings.AutoRun ? Loc.Pick("увімк. (Shift — ходьба)", "On (Shift walks)") : Loc.Pick("вимк. (Shift — біг)", "Off (Shift runs)"),
                MoveSettings.ToggleAutoRun);
            CycleRow(game, "Row_MapPan", "Рух мапи",
                () => MapMouseSettings.PanWithMiddle ? Loc.Pick("середня кнопка (Shift — поворот)", "Middle button (Shift turns)") : Loc.Pick("права кнопка (середня — поворот)", "Right button (middle turns)"),
                MapMouseSettings.Toggle);
            CycleRow(game, "Row_Advisor", "Поради «Перші кроки»",
                () => Advisor.Hidden ? Loc.Pick("сховано", "Hidden") : Loc.Pick("показано", "Shown"),
                () => Advisor.Hidden = !Advisor.Hidden);

            // Bottom buttons
            Button backBtn = UiTheme.TextButton(win, "BackButton", "Назад", new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(260f, 52f), () =>
            {
                activeRebindAction = null;
                SettingsManager.Instance?.SavePendingSettings();
                onClose?.Invoke();
            }, 20);
            backButtonRt = (RectTransform)backBtn.transform;

            resetKeysButton = UiTheme.TextButton(win, "ResetDefaultsBtn", "Скинути клавіші", new Vector2(0.5f, 0f), new Vector2(145f, 24f), new Vector2(260f, 52f), () =>
            {
                activeRebindAction = null;
                KeybindsManager.ResetToDefaults();
            }, 18).gameObject;

            ShowTab(0);
            Refresh();
        }

        private RectTransform SettingsTab(RectTransform win, string title, int index)
        {
            const float w = 184f, gap = 10f;
            float x = (index - (SettingsTabCount - 1) * 0.5f) * (w + gap);
            Image tab = UiTheme.TextButton(win, "Tab_" + title, title, new Vector2(0.5f, 1f), new Vector2(x, -80f), new Vector2(w, 42f), () => ShowTab(index), 19).GetComponent<Image>();
            RectTransform page = Section(win, "Page_" + title, Vector2.zero, Vector2.one, new Vector2(28f, 96f), new Vector2(-28f, -132f));
            settingsTabs.Add((page.gameObject, tab));
            return page;
        }

        private static RectTransform Section(RectTransform win, string name, Vector2 min, Vector2 max, Vector2 offMin, Vector2 offMax)
        {
            RectTransform s = UiTheme.Child(win, name, min, max, offMin, offMax);
            UiTheme.PanelImage(s, UiTheme.SlotSprite);
            return s;
        }

        private void SliderRow(RectTransform section, int index, string sliderName, string title, float min, float max, Func<float> getter, Action<float> setter, Func<float, string> format)
        {
            const float h = 92f;
            RectTransform r = UiTheme.Child(section, "Row_" + sliderName, new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(22f, -16f - h * (index + 1)), new Vector2(-22f, -16f - h * index));
            UiTheme.Label(UiTheme.Child(r, "Name", new Vector2(0f, 0.5f), new Vector2(0.75f, 1f), Vector2.zero, Vector2.zero),
                "Text", title, 19, TextAnchor.MiddleLeft);
            TMP_Text valueText = UiTheme.Label(UiTheme.Child(r, "Value", new Vector2(0.75f, 0.5f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero),
                "Text", "", 19, TextAnchor.MiddleRight, UiTheme.Gold, FontStyle.Bold);
            LocText.Detach(valueText);

            RectTransform st = UiTheme.Child(r, sliderName, new Vector2(0f, 0.08f), new Vector2(1f, 0.46f), new Vector2(12f, 0f), new Vector2(-12f, 0f));
            Slider slider = st.gameObject.AddComponent<Slider>();

            RectTransform bg = UiTheme.Child(st, "Background", new Vector2(0f, 0.3f), new Vector2(1f, 0.7f), Vector2.zero, Vector2.zero);
            UiTheme.PanelImage(bg, UiTheme.BarSprite, new Color(0.03f, 0.025f, 0.02f, 0.95f));

            RectTransform fillArea = UiTheme.Child(st, "Fill Area", new Vector2(0f, 0.3f), new Vector2(1f, 0.7f), Vector2.zero, Vector2.zero);
            RectTransform fill = UiTheme.Child(fillArea, "Fill", Vector2.zero, new Vector2(0f, 1f), Vector2.zero, Vector2.zero);
            UiTheme.PanelImage(fill, UiTheme.BarSprite, UiTheme.Rim);

            RectTransform handleArea = UiTheme.Child(st, "Handle Slide Area", Vector2.zero, Vector2.one, new Vector2(12f, 0f), new Vector2(-12f, 0f));
            RectTransform handle = UiTheme.Child(handleArea, "Handle", new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, Vector2.zero);
            handle.sizeDelta = new Vector2(26f, 0f);
            Image handleImg = handle.gameObject.AddComponent<Image>();
            handleImg.sprite = UiTheme.RoundSprite;
            handleImg.color = UiTheme.Gold;
            handleImg.type = Image.Type.Simple;
            handleImg.preserveAspect = true;

            slider.fillRect = fill;
            slider.handleRect = handle;
            slider.targetGraphic = handleImg;
            slider.minValue = min;
            slider.maxValue = max;

            float initial = Mathf.Clamp(getter(), min, max);
            slider.SetValueWithoutNotify(initial);
            valueText.text = format(initial);

            slider.onValueChanged.AddListener(v =>
            {
                valueText.text = format(v);
                setter(v);
            });

            refreshers.Add(() =>
            {
                if (slider == null || valueText == null) return;
                float current = Mathf.Clamp(getter(), min, max);
                slider.SetValueWithoutNotify(current);
                valueText.text = format(current);
            });
        }

        private static Transform ScrollList(RectTransform section)
        {
            RectTransform scrollRect = UiTheme.Child(section, "ScrollView", Vector2.zero, Vector2.one, new Vector2(14f, 14f), new Vector2(-14f, -14f));
            ScrollRect scroll = scrollRect.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.scrollSensitivity = 30f;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            RectTransform viewportRect = UiTheme.Child(scrollRect, "Viewport", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            viewportRect.gameObject.AddComponent<RectMask2D>();
            viewportRect.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            scroll.viewport = viewportRect;

            RectTransform barRect = UiTheme.Child(scrollRect, "Scrollbar", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-12f, 0f), Vector2.zero);
            Image track = UiTheme.PanelImage(barRect, UiTheme.BarSprite, new Color(0.03f, 0.025f, 0.02f, 0.95f));
            Scrollbar bar = barRect.gameObject.AddComponent<Scrollbar>();
            RectTransform slide = UiTheme.Child(barRect, "Sliding Area", Vector2.zero, Vector2.one, new Vector2(1f, 1f), new Vector2(-1f, -1f));
            RectTransform handle = UiTheme.Child(slide, "Handle", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            Image handleImg = UiTheme.PanelImage(handle, UiTheme.BarSprite, UiTheme.Rim);
            bar.handleRect = handle;
            bar.targetGraphic = handleImg;
            bar.direction = Scrollbar.Direction.BottomToTop;
            ColorBlock cb = bar.colors;
            cb.highlightedColor = new Color(1.25f, 1.2f, 1.1f);
            cb.pressedColor = new Color(0.8f, 0.75f, 0.7f);
            cb.colorMultiplier = 1.25f;
            bar.colors = cb;
            track.raycastTarget = true;
            scroll.verticalScrollbar = bar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            scroll.verticalScrollbarSpacing = 6f;

            RectTransform contentRect = UiTheme.Child(viewportRect, "Content", new Vector2(0f, 1f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero);
            contentRect.pivot = new Vector2(0.5f, 1f);
            VerticalLayoutGroup layout = contentRect.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 8f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandHeight = false;
            layout.padding = new RectOffset(4, 4, 4, 4);
            contentRect.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = contentRect;
            return contentRect;
        }

        private void CycleRow(Transform parent, string name, string label, Func<string> value, Action next)
        {
            TMP_Text text = null;
            text = CreateRowWithLabel(parent, name, label, () =>
            {
                next();
                text.text = value();
                if (isActiveAndEnabled) StartCoroutine(RefreshNextFrame(text, value));
            }, ChoiceButtonWidth).value;
            LocText.Detach(text);
            text.text = value();
            refreshers.Add(() => { if (text != null) text.text = value(); });
        }

        private static IEnumerator RefreshNextFrame(TMP_Text text, Func<string> value)
        {
            yield return null;
            yield return null;
            if (text != null) text.text = value();
        }

        private static (TMP_Text label, TMP_Text value) CreateRowWithLabel(Transform parent, string name, string label, UnityEngine.Events.UnityAction onClick, float buttonWidth = 180f)
        {
            var row = new GameObject(name, typeof(RectTransform));
            row.transform.SetParent(parent, false);
            LayoutElement element = row.AddComponent<LayoutElement>();
            element.minHeight = element.preferredHeight = 48f;
            var rt = (RectTransform)row.transform;
            UiTheme.PanelImage(rt, UiTheme.SlotSprite, new Color(1f, 1f, 1f, 0.9f));

            TMP_Text lbl = UiTheme.Label(UiTheme.Child(rt, "Label", new Vector2(0f, 0f), new Vector2(0.62f, 1f), new Vector2(14f, 0f), Vector2.zero),
                "Text", label, 17, TextAnchor.MiddleLeft);
            Button btn = UiTheme.TextButton(rt, "KeyBtn", "", new Vector2(1f, 0.5f), new Vector2(-6f, 0f), new Vector2(buttonWidth, 36f), onClick, 17);
            TMP_Text value = btn.GetComponentInChildren<TMP_Text>();
            value.enableAutoSizing = true;
            value.fontSizeMax = value.fontSize;
            value.fontSizeMin = 11f;
            return (lbl, value);
        }

        private void StartRebinding(KeyAction action)
        {
            activeRebindAction = action;
            RefreshKeybindButtonTexts();
        }

        private void CheckForRebindKeyPress()
        {
#if ENABLE_INPUT_SYSTEM
            if (UnityEngine.InputSystem.Keyboard.current != null && UnityEngine.InputSystem.Keyboard.current.anyKey.wasPressedThisFrame)
            {
                foreach (UnityEngine.InputSystem.Controls.KeyControl keyCtrl in UnityEngine.InputSystem.Keyboard.current.allKeys)
                {
                    if (keyCtrl.wasPressedThisFrame)
                    {
                        if (Enum.TryParse<KeyCode>(keyCtrl.name, true, out var parsedKey))
                        {
                            if (parsedKey != KeyCode.Escape)
                            {
                                KeybindsManager.SetKey(activeRebindAction.Value, parsedKey);
                            }
                            activeRebindAction = null;
                            lastRebindFrame = Time.frameCount;
                            RefreshKeybindButtonTexts();
                            return;
                        }
                    }
                }
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            try
            {
                foreach (KeyCode k in Enum.GetValues(typeof(KeyCode)))
                {
                    if (k == KeyCode.None || (int)k >= (int)KeyCode.JoystickButton0) continue;
                    if (Input.GetKeyDown(k))
                    {
                        if (k != KeyCode.Escape)
                        {
                            KeybindsManager.SetKey(activeRebindAction.Value, k);
                        }
                        activeRebindAction = null;
                        lastRebindFrame = Time.frameCount;
                        RefreshKeybindButtonTexts();
                        return;
                    }
                }
            }
            catch { }
#endif
        }

        private void RefreshKeybindButtonTexts()
        {
            if (this == null) return;

            foreach (var kvp in keybindLabelTexts)
            {
                if (kvp.Value != null) kvp.Value.text = KeybindsManager.GetActionDisplayName(kvp.Key);
            }

            foreach (var kvp in keybindButtonTexts)
            {
                KeyAction action = kvp.Key;
                TMP_Text txt = kvp.Value;
                if (txt == null) continue;

                if (activeRebindAction.HasValue && activeRebindAction.Value == action)
                {
                    txt.text = "[ ? ... ]";
                    txt.color = UiTheme.Bad;
                }
                else
                {
                    KeyCode key = KeybindsManager.GetKey(action);
                    txt.text = $"[ {KeybindsManager.GetKeyDisplayString(key)} ]";
                    txt.color = UiTheme.Gold;
                }
            }
        }
    }
}
