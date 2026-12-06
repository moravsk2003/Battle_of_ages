using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using BattleOfAges.UI;

namespace BattleOfAges.PlayModeTests
{
    public class PauseMenuTests
    {
        private GameObject host;

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
            if (host != null) Object.Destroy(host);
        }

        [UnityTest]
        public IEnumerator PauseMenu_BuildsInCodeAndTogglesPanels()
        {
            // Clean out any previous instance so this test checks standalone code-only construction
            if (PauseMenuController.Instance != null) Object.Destroy(PauseMenuController.Instance.gameObject);
            yield return null;

            host = new GameObject("PauseMenuTestHost");
            PauseMenuController menu = host.AddComponent<PauseMenuController>();
            yield return null;

            Assert.AreSame(menu, PauseMenuController.Instance);
            Assert.IsFalse(menu.IsPaused());

            Canvas canvas = menu.GetComponentInChildren<Canvas>(true);
            Assert.IsNotNull(canvas, "PauseMenuController creates its own PauseCanvas");
            Assert.IsNotNull(canvas.GetComponent<UiThemed>(), "PauseCanvas is built with UiTheme");

            string[] expectedButtons = { "ResumeButton", "SettingsButton", "SaveButton", "LoadButton", "MainMenuButton", "QuitButton" };
            Button[] buttons = menu.GetComponentsInChildren<Button>(true);
            foreach (string btnName in expectedButtons)
                Assert.IsTrue(buttons.Any(b => b.name == btnName), "Missing pause button: " + btnName);

            Transform pausePanel = menu.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "PauseMenuPanel");
            Transform settingsPanel = menu.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "SettingsPanel");
            Assert.IsNotNull(pausePanel);
            Assert.IsNotNull(settingsPanel);
            Assert.IsFalse(pausePanel.gameObject.activeSelf);
            Assert.IsFalse(settingsPanel.gameObject.activeSelf);

            menu.PauseGame();
            Assert.IsTrue(menu.IsPaused());
            Assert.AreEqual(0f, Time.timeScale, 0.001f);
            Assert.IsTrue(pausePanel.gameObject.activeSelf);
            Assert.IsFalse(settingsPanel.gameObject.activeSelf);

            menu.OpenSettings();
            Assert.IsFalse(pausePanel.gameObject.activeSelf);
            Assert.IsTrue(settingsPanel.gameObject.activeSelf);
            Assert.IsNotNull(menu.GetComponentInChildren<SettingsWindowUI>(true), "OpenSettings builds SettingsWindowUI");

            menu.ShowSettingsTab(3);
            Assert.IsTrue(menu.GetComponentsInChildren<Transform>(true).Any(t => t.name == "Row_AutoWalk"));

            menu.CloseSettings();
            Assert.IsTrue(pausePanel.gameObject.activeSelf);
            Assert.IsFalse(settingsPanel.gameObject.activeSelf);

            menu.ResumeGame();
            Assert.IsFalse(menu.IsPaused());
            Assert.AreEqual(1f, Time.timeScale, 0.001f);
            Assert.IsFalse(pausePanel.gameObject.activeSelf);
            Assert.IsFalse(settingsPanel.gameObject.activeSelf);
        }
    }
}
