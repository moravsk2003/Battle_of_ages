using UnityEngine;
using UnityEngine.UI;
using BattleOfAges.InputSystem;
using BattleOfAges.Managers;
using BattleOfAges.SaveLoad;

namespace BattleOfAges.UI
{
    /// <summary>
    /// In-game Pause Menu and Settings host, built in code with UiTheme (created by UiBoot for gameplay scenes).
    /// Manages Esc handling, Time.timeScale, cursor state and the shared 5-tab SettingsWindowUI.
    /// </summary>
    [DisallowMultipleComponent]
    public class PauseMenuController : MonoBehaviour
    {
        public static PauseMenuController Instance { get; private set; }

        private GameModeManager gameModeManager;
        private GameObject pauseMenuPanel;
        private GameObject settingsPanel;
        private SettingsWindowUI settingsWindow;

        private bool isPaused;
        private CursorLockMode previousCursorLockMode;
        private bool previousCursorVisible;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            Build();
        }

        private void Start()
        {
            if (gameModeManager == null) gameModeManager = GameContext.Modes;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void Build()
        {
            Canvas canvas = UiTheme.CreateCanvas("PauseCanvas", 100);
            canvas.transform.SetParent(transform, false);

            // Pause screen overlay + window
            RectTransform pauseOverlay = UiTheme.Child(canvas.transform, "PauseMenuPanel", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            pauseOverlay.gameObject.AddComponent<Image>().color = new Color(0.04f, 0.035f, 0.03f, 0.68f);
            pauseMenuPanel = pauseOverlay.gameObject;

            RectTransform window = UiTheme.Rect(pauseOverlay, "PauseWindow", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(440f, 590f));
            UiTheme.PanelImage(window);
            PopIn.On(window);

            RectTransform titleRect = UiTheme.Rect(window, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(380f, 48f));
            UiTheme.Label(titleRect, "Text", "ПАУЗА", 36, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            UiTheme.Divider(window, -72f, 340f);

            RectTransform tipRect = UiTheme.Rect(window, "Tip", new Vector2(0.5f, 1f), new Vector2(0f, -90f), new Vector2(380f, 26f));
            UiTheme.Label(tipRect, "Text", "Натисніть Esc, щоб повернутися", 15, TextAnchor.MiddleCenter, UiTheme.InkDim);

            Vector2 buttonSize = new Vector2(300f, 54f);
            float y = -138f;
            const float step = 68f;
            UiTheme.TextButton(window, "ResumeButton", "Відновити гру", new Vector2(0.5f, 1f), new Vector2(0f, y), buttonSize, ResumeGame, 20);
            UiTheme.TextButton(window, "SettingsButton", "Налаштування", new Vector2(0.5f, 1f), new Vector2(0f, y -= step), buttonSize, OpenSettings, 20);
            UiTheme.TextButton(window, "SaveButton", "Зберегти", new Vector2(0.5f, 1f), new Vector2(0f, y -= step), buttonSize, () => SaveSlotsUI.Open(true), 20);
            UiTheme.TextButton(window, "LoadButton", "Завантажити", new Vector2(0.5f, 1f), new Vector2(0f, y -= step), buttonSize, () => SaveSlotsUI.Open(false), 20);
            UiTheme.TextButton(window, "MainMenuButton", "Головне меню", new Vector2(0.5f, 1f), new Vector2(0f, y -= step), buttonSize, SaveSystem.ToMainMenu, 20);
            UiTheme.TextButton(window, "QuitButton", "Вийти з гри", new Vector2(0.5f, 1f), new Vector2(0f, y - step), buttonSize, QuitGame, 20);

            // Settings overlay (SettingsWindowUI is built lazily on first OpenSettings)
            RectTransform settingsOverlay = UiTheme.Child(canvas.transform, "SettingsPanel", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            settingsOverlay.gameObject.AddComponent<Image>().color = new Color(0.04f, 0.035f, 0.03f, 0.72f);
            settingsPanel = settingsOverlay.gameObject;

            pauseMenuPanel.SetActive(false);
            settingsPanel.SetActive(false);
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
                if (gameModeManager == null) gameModeManager = GameContext.Modes;
                if (!isPaused && gameModeManager != null && gameModeManager.CurrentMode == GameMode.RtsMap)
                {
                    // First Esc lets go of those chosen, the next leaves the map
                    RTS.RtsUnitCommander commander = GameContext.Commander;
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
            if (isPaused) ResumeGame();
            else PauseGame();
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

            if (gameModeManager == null) gameModeManager = GameContext.Modes;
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
            settingsWindow = SettingsWindowUI.Build(settingsPanel.transform, "SettingsWindow", Vector2.zero, CloseSettings);
        }

        /// <summary>Opens a category's page (its key-reset button only with the keys).</summary>
        public void ShowSettingsTab(int index)
        {
            settingsWindow?.ShowTab(index);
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
