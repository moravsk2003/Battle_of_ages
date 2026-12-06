using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using BattleOfAges.Managers;
using BattleOfAges.SaveLoad;
using TMPro;

namespace BattleOfAges.UI
{
    /// <summary>
    /// Start screen (MainMenu scene): Continue (the latest save), New game, Load (slot list), Settings (sensitivity,
    /// volume) and Quit, on a painted dusk sky with the title. Built in code with UiTheme.
    /// </summary>
    public sealed class MainMenuUI : MonoBehaviour
    {
        private RectTransform menu;
        private SettingsWindowUI settingsWindow;
        private GameObject langPrompt;
        private CampaignSetupUI campaign;
        private Button continueButton;
        private TMP_Text continueInfo;

        private void Start()
        {
            Time.timeScale = 1f;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (FindFirstObjectByType<EventSystem>() == null)
#if ENABLE_INPUT_SYSTEM
                new GameObject("EventSystem", typeof(EventSystem), typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
#else
                new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
#endif
            if (SettingsManager.Instance == null) new GameObject("SettingsManager").AddComponent<SettingsManager>();
            Build();
            RefreshContinue();
            Loc.Changed += OnLanguageChanged;
            if (!Application.isBatchMode && !Loc.HasChosen && langPrompt != null)
                langPrompt.SetActive(true);
            ResumeNetworkLobby();
            if (!string.IsNullOrEmpty(Net.NetSession.MenuNotice))
            {
                // Why a game with others ended here (the host left, the link was lost)
                ShowJoin(true);
                joinStatus.text = Loc.Tr(Net.NetSession.MenuNotice);
                Net.NetSession.MenuNotice = null;
            }
        }

        /// <summary>Back from a game to its lobby (NetSession.HostBackToLobby): the host opens it with the autosave, a guest joins its host again.</summary>
        private void ResumeNetworkLobby()
        {
            if (Net.NetSession.PendingLobbySave != null)
            {
                SaveData save = Net.NetSession.PendingLobbySave;
                string name = Net.NetSession.PendingLobbyName ?? "";
                Net.NetSession.PendingLobbySave = null;
                HostLobby(null, save, name);
                return;
            }
            string address = Net.NetSession.PendingRejoin;
            if (string.IsNullOrEmpty(address)) return;
            Net.NetSession.PendingRejoin = null;
            StartCoroutine(Rejoin(address));
        }

        private System.Collections.IEnumerator Rejoin(string address)
        {
            ShowJoin(true);
            joinAddress.text = address;
            joinStatus.text = "Хост повертає всіх у лобі…";
            // The host saves and opens its lobby a few seconds after; till then its old game still answers
            yield return new WaitForSecondsRealtime(6f);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                JoinGame();
                float until = Time.realtimeSinceStartup + 16f;
                while (joining && Time.realtimeSinceStartup < until) yield return null;
                if (Net.NetSession.Current != null && Net.NetSession.Current.Seated) yield break;
                yield return new WaitForSecondsRealtime(2f);
            }
        }

        private void RefreshContinue()
        {
            int slot = SaveSystem.LatestSlot();
            continueButton.interactable = slot >= 0;
            if (slot >= 0)
            {
                SaveMeta m = SaveSystem.Meta(slot);
                continueInfo.text = m.Exists ? $"{SaveSystem.SlotName(slot)}  ·  {m.SavedAt:dd.MM HH:mm}" : "";
            }
            else continueInfo.text = Loc.Pick("Збережень ще немає", "No saves yet");
        }

        private void OnLanguageChanged()
        {
            RefreshContinue();
            campaign?.Refresh();
            networkCampaign?.Refresh();
        }

        private void Continue()
        {
            int slot = SaveSystem.LatestSlot();
            if (slot >= 0) SaveSystem.Load(slot);
        }

        /// <summary>The new campaign screen (M1): its world and hero are chosen before it starts.</summary>
        private void ShowCampaign(bool show)
        {
            menu.gameObject.SetActive(!show);
            campaign.Panel.gameObject.SetActive(show);
        }

        private RectTransform joinPanel;
        private TMP_InputField joinAddress;
        private TMP_Text joinStatus;
        private CampaignSetupUI networkCampaign;
        private LobbyUI lobby;
        private bool joining;

        private void ShowJoin(bool show)
        {
            menu.gameObject.SetActive(!show);
            joinPanel.gameObject.SetActive(show);
            if (show) joinStatus.text = "";
        }

        /// <summary>To a host by its address: its lobby comes once it answers (or the world, to one coming back to a game on).</summary>
        private void JoinGame()
        {
            string address = joinAddress.text.Trim();
            if (string.IsNullOrEmpty(address)) { joinStatus.text = "Вкажіть адресу хоста"; return; }
            Net.NetSession.Failed -= OnJoinFailed;
            Net.NetSession.Failed += OnJoinFailed;
            joining = Net.NetSession.Join(address);
            joinStatus.text = joining ? "З'єднання…" : "Адреса не схожа на IP, наприклад 192.168.0.5";
        }

        private void OnJoinFailed(string why)
        {
            joining = false;
            if (joinStatus != null) joinStatus.text = why;
        }

        private void OnDestroy()
        {
            Net.NetSession.Failed -= OnJoinFailed;
            Loc.Changed -= OnLanguageChanged;
        }

        private void Update()
        {
            // A guest in: to the lobby (one coming back to a game on goes straight into the world instead)
            Net.NetSession s = Net.NetSession.Current;
            if (joining && s != null && s.Seated) { joining = false; ShowLobby(); }
            if (settingsWindow != null && settingsWindow.Panel.gameObject.activeSelf && !settingsWindow.IsRebinding
                && InputSystem.UniversalInput.GetKeyDownEscape())
            {
                ShowSettings(false);
            }
        }

        /// <summary>A lobby of one's own: a new network campaign's choices, or a save (§14.4).</summary>
        private void HostLobby(CampaignSetup setup, SaveData save, string saveName)
        {
            networkCampaign.Panel.gameObject.SetActive(false);
            if (!Net.NetSession.HostLobby(setup, save, saveName)) { ShowJoin(true); joinStatus.text = $"Порт {Net.NetLink.DefaultPort} зайнятий"; return; }
            ShowLobby();
        }

        private void HostFromSave()
        {
            SaveSlotsUI.OpenToPick(slot =>
            {
                SaveData d = SaveSystem.ReadSlot(slot);
                if (d == null) { joinStatus.text = "Збереження не читається"; return; }
                HostLobby(null, d, SaveSystem.SlotName(slot));
            });
        }

        private void ShowLobby()
        {
            menu.gameObject.SetActive(false);
            joinPanel.gameObject.SetActive(false);
            lobby.Open();
        }

        private void LobbyClosed(string why)
        {
            ShowJoin(true);
            joinStatus.text = why ?? "";
        }

        private void BuildJoinPanel(RectTransform root)
        {
            joinPanel = UiTheme.Rect(root, "Join", new Vector2(0.5f, 0.5f), new Vector2(0f, -90f), new Vector2(640f, 530f));
            UiTheme.PanelImage(joinPanel);
            PopIn.On(joinPanel);
            UiTheme.Label(UiTheme.Rect(joinPanel, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(560f, 44f)), "Text", "Гра в мережі", 30, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            UiTheme.Divider(joinPanel, -66f, 400f);
            TMP_Text hint = UiTheme.Label(UiTheme.Rect(joinPanel, "Hint", new Vector2(0.5f, 1f), new Vector2(0f, -96f), new Vector2(580f, 56f)), "Text",
                "Адреса хоста: він бачить її у своєму лобі. Ви потрапите в лобі, оберете героя, а гра почнеться, коли хост натисне «Почати».", 16, TextAnchor.UpperCenter, UiTheme.InkDim);
            hint.textWrappingMode = TextWrappingModes.Normal;

            RectTransform f = UiTheme.Rect(joinPanel, "Address", new Vector2(0.5f, 1f), new Vector2(0f, -170f), new Vector2(380f, 46f));
            UiTheme.PanelImage(f, UiTheme.SlotSprite);
            TMP_Text text = UiTheme.Label(UiTheme.Rect(f, "Input", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(350f, 38f)), "Text", "", 20, TextAnchor.MiddleCenter, UiTheme.Ink);
            text.richText = false;
            TMP_Text placeholder = UiTheme.Label(UiTheme.Rect(f, "Placeholder", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(350f, 38f)), "Text", "192.168.0.5", 18, TextAnchor.MiddleCenter, UiTheme.InkDim, FontStyle.Italic);
            joinAddress = f.gameObject.AddComponent<TMP_InputField>();
            joinAddress.textComponent = text;
            joinAddress.textViewport = (RectTransform)text.transform.parent;
            joinAddress.placeholder = placeholder;
            joinAddress.characterLimit = 45;

            joinStatus = UiTheme.Label(UiTheme.Rect(joinPanel, "Status", new Vector2(0.5f, 1f), new Vector2(0f, -222f), new Vector2(580f, 30f)), "Text", "", 17, TextAnchor.MiddleCenter, UiTheme.Bad);
            UiTheme.TextButton(joinPanel, "JoinNow", "Приєднатися", new Vector2(0.5f, 1f), new Vector2(0f, -264f), new Vector2(300f, 52f), JoinGame, 20);

            // Top to bottom, no overlaps: the button ends at 316, the divider takes 14 below its y, the host buttons end at 448, «Назад» starts at 466
            UiTheme.Divider(joinPanel, -332f, 400f);
            UiTheme.Label(UiTheme.Rect(joinPanel, "HostHint", new Vector2(0.5f, 1f), new Vector2(0f, -356f), new Vector2(580f, 28f)), "Text",
                "Або створіть гру самі, і інші зайдуть до вас:", 16, TextAnchor.MiddleCenter, UiTheme.InkDim);
            UiTheme.TextButton(joinPanel, "HostNew", "Нова кампанія", new Vector2(0.5f, 1f), new Vector2(-150f, -396f), new Vector2(280f, 52f),
                               () => { joinPanel.gameObject.SetActive(false); networkCampaign.Panel.gameObject.SetActive(true); }, 19);
            UiTheme.TextButton(joinPanel, "HostSave", "Зі збереження", new Vector2(0.5f, 1f), new Vector2(150f, -396f), new Vector2(280f, 52f), HostFromSave, 19);
            UiTheme.TextButton(joinPanel, "Back", "Назад", new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(230f, 46f), () => { joining = false; Net.NetSession.Stop(); ShowJoin(false); }, 19);
            joinPanel.gameObject.SetActive(false);

            networkCampaign = CampaignSetupUI.Build(root, () => { networkCampaign.Panel.gameObject.SetActive(false); ShowJoin(true); },
                                                    setup => HostLobby(setup, null, ""));
            networkCampaign.Panel.gameObject.SetActive(false);
            lobby = LobbyUI.Build(root, LobbyClosed);
        }

        private void ShowSettings(bool show)
        {
            menu.gameObject.SetActive(!show);
            if (settingsWindow != null)
            {
                if (!show) settingsWindow.CancelRebind();
                settingsWindow.Panel.gameObject.SetActive(show);
            }
        }

        private static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        // ------------------------------------------------------------------ building

        private void Build()
        {
            Canvas canvas = UiTheme.CreateCanvas("MainMenuCanvas", 10);
            canvas.transform.SetParent(transform, false);
            var root = (RectTransform)canvas.transform;

            RectTransform bg = UiTheme.Rect(root, "Background", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            bg.anchorMin = Vector2.zero; bg.anchorMax = Vector2.one; bg.sizeDelta = Vector2.zero;
            var raw = bg.gameObject.AddComponent<RawImage>();
            raw.texture = Backdrop();
            raw.raycastTarget = false;

            RectTransform titleRt = UiTheme.Rect(root, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -120f), new Vector2(1200f, 120f));
            UiTheme.Label(titleRt, "Text", "Battle of Ages", 92, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            RectTransform sub = UiTheme.Rect(root, "Subtitle", new Vector2(0.5f, 1f), new Vector2(0f, -226f), new Vector2(1200f, 40f));
            UiTheme.Label(sub, "Text", "Збудуй поселення  ·  спорядь військо  ·  вистоїш проти набігів", 24, TextAnchor.MiddleCenter, UiTheme.Ink);

            menu = UiTheme.Rect(root, "Menu", new Vector2(0.5f, 0.5f), new Vector2(0f, -110f), new Vector2(460f, 604f));
            UiTheme.PanelImage(menu);
            float y = -36f;
            continueButton = Big(menu, "Продовжити", ref y, Continue);
            RectTransform ci = UiTheme.Rect(menu, "ContinueInfo", new Vector2(0.5f, 1f), new Vector2(0f, y + 14f), new Vector2(400f, 24f));
            continueInfo = UiTheme.Label(ci, "Text", "", 15, TextAnchor.MiddleCenter, UiTheme.InkDim);
            y -= 18f;
            Big(menu, "Нова гра", ref y, () => ShowCampaign(true));
            Big(menu, "Завантажити", ref y, () => SaveSlotsUI.Open(false, RefreshContinue));
            Big(menu, "Гра в мережі", ref y, () => ShowJoin(true));
            Big(menu, "Налаштування", ref y, () => ShowSettings(true));
            Big(menu, "Вихід", ref y, Quit);

            settingsWindow = SettingsWindowUI.Build(root, "Settings", new Vector2(0f, -90f), () => ShowSettings(false));
            settingsWindow.Panel.gameObject.SetActive(false);

            campaign = CampaignSetupUI.Build(root, () => ShowCampaign(false));
            campaign.Panel.gameObject.SetActive(false);
            BuildJoinPanel(root);

            UiTheme.TextButton(root, "Btn_Language", "Мова: Українська", new Vector2(0f, 0f), new Vector2(140f, 40f), new Vector2(240f, 46f), Loc.Cycle, 17);

            RectTransform ver = UiTheme.Rect(root, "Version", new Vector2(1f, 0f), new Vector2(-16f, 12f), new Vector2(400f, 24f));
            UiTheme.Label(ver, "Text", "v" + Application.version, 14, TextAnchor.LowerRight, UiTheme.InkDim);

            BuildLanguagePrompt(root);
        }

        private void BuildLanguagePrompt(RectTransform root)
        {
            RectTransform dim = UiTheme.Child(root, "LanguagePrompt", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            dim.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.72f);
            langPrompt = dim.gameObject;

            RectTransform win = UiTheme.Rect(dim, "Window", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(580f, 300f));
            UiTheme.PanelImage(win);
            PopIn.On(win);

            UiTheme.Label(UiTheme.Rect(win, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -22f), new Vector2(540f, 44f)),
                "Text", "Оберіть мову  ·  Choose Language", 26, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            UiTheme.Divider(win, -72f, 440f);

            TMP_Text note = UiTheme.Label(UiTheme.Rect(win, "Note", new Vector2(0.5f, 1f), new Vector2(0f, -100f), new Vector2(520f, 56f)),
                "Text", "Ви можете змінити мову будь-коли в меню та налаштуваннях\nYou can change the language anytime in the menu or settings", 16, TextAnchor.MiddleCenter, UiTheme.InkDim);
            note.textWrappingMode = TextWrappingModes.Normal;

            UiTheme.TextButton(win, "Choose_Uk", "Українська", new Vector2(0.5f, 0f), new Vector2(-128f, 46f), new Vector2(226f, 62f),
                () => SelectInitialLanguage(Loc.Lang.Uk), 22);
            UiTheme.TextButton(win, "Choose_En", "English", new Vector2(0.5f, 0f), new Vector2(128f, 46f), new Vector2(226f, 62f),
                () => SelectInitialLanguage(Loc.Lang.En), 22);

            langPrompt.SetActive(false);
        }

        private void SelectInitialLanguage(Loc.Lang lang)
        {
            Loc.Set(lang, save: true);
            if (langPrompt != null) langPrompt.SetActive(false);
        }

        private static Button Big(RectTransform parent, string text, ref float y, UnityEngine.Events.UnityAction onClick)
        {
            Button b = UiTheme.TextButton(parent, text, text, new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(380f, 64f), onClick, 26);
            y -= 84f;
            return b;
        }

        /// <summary>Dusk sky over dark hills, painted into a small texture.</summary>
        private static Texture2D Backdrop()
        {
            const int W = 960, H = 540;
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "MenuBackdrop" };
            var px = new Color[W * H];
            Color top = new Color(0.10f, 0.12f, 0.22f), horizon = new Color(0.85f, 0.52f, 0.30f), hillsFar = new Color(0.20f, 0.17f, 0.20f), hillsNear = new Color(0.08f, 0.07f, 0.07f);
            for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float v = y / (float)H, u = x / (float)W;
                Color c = Color.Lerp(horizon, top, Mathf.Pow(Mathf.Clamp01((v - 0.25f) / 0.75f), 0.7f));
                float sun = Mathf.Exp(-((u - 0.62f) * (u - 0.62f) * 40f + (v - 0.33f) * (v - 0.33f) * 120f));
                c = Color.Lerp(c, new Color(1f, 0.85f, 0.55f), sun * 0.8f);
                float far = 0.30f + 0.05f * Mathf.Sin(u * 9f + 1.3f) + 0.03f * Mathf.Sin(u * 23f);
                float near = 0.20f + 0.06f * Mathf.Sin(u * 5f + 0.4f) + 0.02f * Mathf.Sin(u * 31f + 2f);
                c = Color.Lerp(c, Color.Lerp(hillsFar, c, 0.25f), Mathf.Clamp01((far - v) * H / 1.5f + 0.5f));
                c = Color.Lerp(c, hillsNear, Mathf.Clamp01((near - v) * H / 1.5f + 0.5f));
                px[x + y * W] = c;
            }
            tex.SetPixels(px);
            tex.Apply(false);
            return tex;
        }
    }
}
