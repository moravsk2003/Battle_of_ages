using UnityEngine;
using UnityEngine.UI;
using BattleOfAges.InputSystem;
using BattleOfAges.Managers;
using BattleOfAges.SaveLoad;
using TMPro;

namespace BattleOfAges.UI
{
    /// <summary>
    /// Manages Pause Menu UI state, settings adjustment sliders, controls keybinding configuration, and cursor lock states.
    /// Safely restores gameplay states upon resuming.
    /// </summary>
    [DisallowMultipleComponent]
    public class PauseMenuController : MonoBehaviour
    {
        public static PauseMenuController Instance { get; private set; }

        [Header("UI Panels")]
        [SerializeField] private GameObject pauseMenuPanel;
        [SerializeField] private GameObject settingsPanel;

        [Header("UI Controls")]
        [SerializeField] private Slider fpsSensSlider;
        [SerializeField] private Slider mapSensSlider;
        [SerializeField] private Slider volumeSlider;
        [SerializeField] private Button resumeButton;
        [SerializeField] private Button settingsButton;
        [SerializeField] private Button closeSettingsButton;
        [SerializeField] private Button quitButton;

        [Header("References")]
        [SerializeField] private GameModeManager gameModeManager;

        private bool isPaused = false;
        private CursorLockMode previousCursorLockMode;
        private bool previousCursorVisible;

        private SettingsWindowUI settingsWindow;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        private void Start()
        {
            InitializeReferences();
            SetupButtonListeners();
            BuildSaveButtons();
            // The menu comes from the scene (SetupPauseMenuTool): the theme's face, frames and buttons are made at run time, so
            // it takes them here, once (it used to wait for UiRestyler's pass over every canvas)
            UiTheme.RestyleTree(transform);
            if (GetComponent<UiThemed>() == null) gameObject.AddComponent<UiThemed>();

            if (pauseMenuPanel != null) pauseMenuPanel.SetActive(false);
            if (settingsPanel != null) settingsPanel.SetActive(false);
            Transform pauseWindow = pauseMenuPanel != null ? pauseMenuPanel.transform.Find("PauseWindow") : null;
            if (pauseWindow != null) PopIn.On(pauseWindow);

            if (pauseMenuPanel != null)
                foreach (TMP_Text t in pauseMenuPanel.GetComponentsInChildren<TMP_Text>(true))
                    LocText.Attach(t);
        }

        /// <summary>
        /// Save / Load / Main menu in the pause column: copies of the Settings button stacked under it, the Quit button
        /// moved to the bottom (Resume, Settings, Save, Load, Main menu, Quit).
        /// </summary>
        private void BuildSaveButtons()
        {
            if (resumeButton == null || settingsButton == null) return;
            var resume = (RectTransform)resumeButton.transform;
            var settings = (RectTransform)settingsButton.transform;
            Vector2 step = settings.anchoredPosition - resume.anchoredPosition;
            if (step.sqrMagnitude < 1f) step = new Vector2(0f, -(settings.rect.height + 12f));
            Vector2 at = settings.anchoredPosition;
            AddPauseButton("SaveButton", "Зберегти", at += step, () => SaveSlotsUI.Open(true));
            AddPauseButton("LoadButton", "Завантажити", at += step, () => SaveSlotsUI.Open(false));
            AddPauseButton("MainMenuButton", "Головне меню", at += step, SaveSystem.ToMainMenu);
            if (quitButton != null) ((RectTransform)quitButton.transform).anchoredPosition = at + step;

            // A window behind the column, from the title down to the last button
            Transform title = resume.parent.Find("Title");
            float top = (title != null ? ((RectTransform)title).anchoredPosition.y : resume.anchoredPosition.y) + 50f;
            float bottom = (at + step).y - 45f;
            RectTransform window = UiTheme.Rect(resume.parent, "PauseWindow", new Vector2(0.5f, 0.5f), new Vector2(0f, (top + bottom) * 0.5f), new Vector2(resume.rect.width + 140f, top - bottom));
            UiTheme.PanelImage(window).raycastTarget = false;
            window.SetAsFirstSibling();
        }

        private void AddPauseButton(string name, string text, Vector2 position, UnityEngine.Events.UnityAction onClick)
        {
            GameObject copy = Instantiate(settingsButton.gameObject, settingsButton.transform.parent);
            copy.name = name;
            ((RectTransform)copy.transform).anchoredPosition = position;
            Button b = copy.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent();
            b.onClick.AddListener(onClick);
            TMP_Text label = copy.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.text = text;
                LocText.SetSource(label, text);
            }
        }

        private void InitializeReferences()
        {
            if (gameModeManager == null)
            {
                gameModeManager = Managers.GameContext.Modes;
            }
        }

        private void SetupButtonListeners()
        {
            if (resumeButton != null) resumeButton.onClick.AddListener(ResumeGame);
            if (settingsButton != null) settingsButton.onClick.AddListener(OpenSettings);
            if (closeSettingsButton != null) closeSettingsButton.onClick.AddListener(CloseSettings);
            if (quitButton != null) quitButton.onClick.AddListener(QuitGame);
        }

        private void Update()
        {
            if (Time.time < 0.5f) return;

            if (settingsWindow != null && settingsWindow.IsRebinding)
            {
                return;
            }

            if (UniversalInput.GetKeyDownEscape())
            {
                if (GameWindows.AnyModalOpen)
                {
                    GameWindows.CloseAllModals();
                    return;
                }
                if (ZonePainter.Painting)
                {
                    ZonePainter.Stop(); // the brush goes down, the map stays
                    return;
                }
                // Escape cancels a building being placed (BuildingPlacementSystem) and takes the map back to the first
                // person view; only there it pauses
                var placement = Building.BuildingPlacementSystem.Instance;
                if (placement != null && (placement.IsPlacing || placement.CancelledFrame == Time.frameCount)) return;
                if (!isPaused && gameModeManager != null && gameModeManager.CurrentMode == GameMode.RtsMap)
                {
                    // First Esc lets go of those chosen, the next leaves the map
                    RTS.RtsUnitCommander commander = Managers.GameContext.Commander;
                    if (commander != null && commander.SelectedUnits.Count > 0) { commander.DeselectAll(); return; }
                    if (commander != null && commander.SelectedBuilding != null) { commander.SelectBuilding(null); return; }
                    gameModeManager.SetGameMode(GameMode.FirstPerson);
                    return;
                }


                TogglePause();
            }
        }

        public void TogglePause()
        {
            if (isPaused)
            {
                ResumeGame();
            }
            else
            {
                PauseGame();
            }
        }

        public void PauseGame()
        {
            isPaused = true;
            Time.timeScale = 0f;

            previousCursorLockMode = Cursor.lockState;
            previousCursorVisible = Cursor.visible;

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            if (pauseMenuPanel != null) pauseMenuPanel.SetActive(true);
            if (settingsPanel != null) settingsPanel.SetActive(false);
        }

        public void ResumeGame()
        {
            isPaused = false;
            Time.timeScale = 1f;

            settingsWindow?.CancelRebind();
            if (pauseMenuPanel != null) pauseMenuPanel.SetActive(false);
            if (settingsPanel != null) settingsPanel.SetActive(false);

            if (gameModeManager != null)
            {
                gameModeManager.SetGameMode(gameModeManager.CurrentMode);
            }
            else
            {
                Cursor.lockState = previousCursorLockMode;
                Cursor.visible = previousCursorVisible;
            }
        }

        public void OpenSettings()
        {
            if (pauseMenuPanel != null) pauseMenuPanel.SetActive(false);
            if (settingsPanel != null) settingsPanel.SetActive(true);

            BuildSettingsUI();
            settingsWindow?.Refresh();
        }

        public void CloseSettings()
        {
            settingsWindow?.CancelRebind();
            if (settingsPanel != null) settingsPanel.SetActive(false);
            if (pauseMenuPanel != null) pauseMenuPanel.SetActive(true);
        }

        private void BuildSettingsUI()
        {
            if (settingsPanel == null || settingsWindow != null) return;
            foreach (Transform child in settingsPanel.transform)
                child.gameObject.SetActive(false);
            settingsWindow = SettingsWindowUI.Build(settingsPanel.transform, "SettingsWindow", Vector2.zero, CloseSettings);
        }

        /// <summary>Opens a category's page (its key-reset button only with the keys).</summary>
        public void ShowSettingsTab(int index)
        {
            settingsWindow?.ShowTab(index);
        }

        public void OnFpsSensChanged(float val)
        {
            if (SettingsManager.Instance != null)
            {
                SettingsManager.Instance.SetFpsSensitivity(val);
            }
        }

        public void OnMapSensChanged(float val)
        {
            if (SettingsManager.Instance != null)
            {
                SettingsManager.Instance.SetMapSensitivity(val);
            }
        }

        public void OnVolumeChanged(float val)
        {
            if (SettingsManager.Instance != null)
            {
                SettingsManager.Instance.SetMasterVolume(val);
            }
        }

        public void QuitGame()
        {
            Time.timeScale = 1f;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        public bool IsPaused() => isPaused;
    }
}
