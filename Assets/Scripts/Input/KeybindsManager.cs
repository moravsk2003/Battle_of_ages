using System;
using System.Collections.Generic;
using UnityEngine;

namespace BattleOfAges.InputSystem
{
    public enum KeyAction
    {
        WorkerCommandUI,
        Inventory,
        BuildMenu,
        ToggleGameMode,
        InteractGather,
        ChopTree,
        Equipment,
        Hero,
        Ability,
        Ability2,
        Alarm,
        IdleWorker,
        AlertJump,
        UseFullHeal,
        UseLightning,
        AutoWalk,
        PlayerList,
        WorldMap,
        StopUnits,
        SelectFighters,
        CenterSelection,
        /// <summary>Held: walk while auto-run is on, run while it is off (MoveSettings.AutoRun).</summary>
        RunWalk,
        /// <summary>Held: in first person every unit in view gets its side's marker, rank and side written (UI.HudUnitMarkers).</summary>
        ShowMarkers,
        /// <summary>The diplomacy window (UI.DiplomacyUI, §22.12): stances, attitudes, declaring war or a weakening.</summary>
        Diplomacy,
        /// <summary>Third and fourth class active skills (Multiclass: Q, R, 3, 4).</summary>
        Ability3,
        Ability4
    }

    /// <summary>
    /// Centralized Keybindings Manager supporting runtime key rebinding,
    /// PlayerPrefs persistence, and notification events.
    /// Default key for WorkerCommandUI is set to 'K'.
    /// </summary>
    public static class KeybindsManager
    {
        private static readonly Dictionary<KeyAction, KeyCode> defaultKeybinds = new Dictionary<KeyAction, KeyCode>
        {
            { KeyAction.WorkerCommandUI, KeyCode.K },
            { KeyAction.Inventory,        KeyCode.I },
            { KeyAction.BuildMenu,        KeyCode.B },
            { KeyAction.ToggleGameMode,   KeyCode.M },
            { KeyAction.InteractGather,   KeyCode.E },
            { KeyAction.ChopTree,         KeyCode.F },
            { KeyAction.Equipment,       KeyCode.C },
            { KeyAction.Hero,            KeyCode.H },
            { KeyAction.Ability,         KeyCode.Q },
            { KeyAction.Ability2,        KeyCode.R },
            { KeyAction.Alarm,           KeyCode.T },
            { KeyAction.IdleWorker,      KeyCode.Period },
            { KeyAction.AlertJump,       KeyCode.Space },
            { KeyAction.UseFullHeal,     KeyCode.Alpha1 },
            { KeyAction.UseLightning,    KeyCode.Alpha2 },
            { KeyAction.AutoWalk,        KeyCode.V },
            { KeyAction.PlayerList,      KeyCode.Tab },
            { KeyAction.WorldMap,        KeyCode.N },
            { KeyAction.StopUnits,       KeyCode.X },
            { KeyAction.SelectFighters,  KeyCode.G },
            { KeyAction.CenterSelection, KeyCode.L },
            { KeyAction.RunWalk,         KeyCode.LeftShift },
            { KeyAction.ShowMarkers,     KeyCode.LeftAlt },
            { KeyAction.Diplomacy,       KeyCode.J },
            { KeyAction.Ability3,        KeyCode.Alpha3 },
            { KeyAction.Ability4,        KeyCode.Alpha4 }
        };

        private static readonly Dictionary<KeyAction, string> actionNamesUk = new Dictionary<KeyAction, string>
        {
            { KeyAction.WorkerCommandUI, "Розподіл робіт" },
            { KeyAction.Inventory,        "Інвентар" },
            { KeyAction.BuildMenu,        "Меню будівництва" },
            { KeyAction.ToggleGameMode,   "Зміна режиму (RTS / FPS)" },
            { KeyAction.InteractGather,   "Збір / Взаємодія" },
            { KeyAction.ChopTree,         "Рубання дерев" },
            { KeyAction.Equipment,       "Спорядження" },
            { KeyAction.Hero,            "Герой" },
            { KeyAction.Ability,         "Уміння класу" },
            { KeyAction.Ability2,        "Друге вміння класу" },
            { KeyAction.Alarm,           "Тривога (захист поселення)" },
            { KeyAction.IdleWorker,      "Наступний робітник без діла" },
            { KeyAction.AlertJump,       "До місця нападу (мапа)" },
            { KeyAction.UseFullHeal,     "Артефакт: повне зцілення" },
            { KeyAction.UseLightning,    "Артефакт: блискавка" },
            { KeyAction.AutoWalk,        "Автоходьба" },
            { KeyAction.PlayerList,      "Хто в грі (утримувати)" },
            { KeyAction.WorldMap,        "Мапа світу" },
            { KeyAction.StopUnits,       "Обраним: стій (мапа)" },
            { KeyAction.SelectFighters,  "Обрати всіх бійців (мапа)" },
            { KeyAction.CenterSelection, "Камера до обраних (мапа)" },
            { KeyAction.RunWalk,         "Ходьба / біг (утримувати)" },
            { KeyAction.ShowMarkers,     "Свої й чужі: позначки всіх (утримувати)" },
            { KeyAction.Diplomacy,       "Дипломатія" },
            { KeyAction.Ability3,        "Третє вміння класу" },
            { KeyAction.Ability4,        "Четверте вміння класу" }
        };

        private static readonly Dictionary<KeyAction, string> actionNamesEn = new Dictionary<KeyAction, string>
        {
            { KeyAction.WorkerCommandUI, "Worker Assignment" },
            { KeyAction.Inventory,        "Inventory" },
            { KeyAction.BuildMenu,        "Build Menu" },
            { KeyAction.ToggleGameMode,   "Switch Mode (RTS / FPS)" },
            { KeyAction.InteractGather,   "Gather / Interact" },
            { KeyAction.ChopTree,         "Chop Tree" },
            { KeyAction.Equipment,       "Equipment" },
            { KeyAction.Hero,            "Hero" },
            { KeyAction.Ability,         "Class Skill 1" },
            { KeyAction.Ability2,        "Class Skill 2" },
            { KeyAction.Alarm,           "Alarm (Defend Settlement)" },
            { KeyAction.IdleWorker,      "Next Idle Worker" },
            { KeyAction.AlertJump,       "Jump to Attack (Map)" },
            { KeyAction.UseFullHeal,     "Artifact: Full Heal" },
            { KeyAction.UseLightning,    "Artifact: Lightning" },
            { KeyAction.AutoWalk,        "Auto-Walk" },
            { KeyAction.PlayerList,      "Player List (Hold)" },
            { KeyAction.WorldMap,        "World Map" },
            { KeyAction.StopUnits,       "Stop Selected (Map)" },
            { KeyAction.SelectFighters,  "Select All Fighters (Map)" },
            { KeyAction.CenterSelection, "Center Camera on Selected" },
            { KeyAction.RunWalk,         "Walk / Run (hold)" },
            { KeyAction.ShowMarkers,     "Own and foreign: mark everyone (hold)" },
            { KeyAction.Diplomacy,       "Diplomacy" },
            { KeyAction.Ability3,        "Class Skill 3" },
            { KeyAction.Ability4,        "Class Skill 4" }
        };

        private static readonly Dictionary<KeyAction, KeyCode> currentKeybinds = new Dictionary<KeyAction, KeyCode>();

        public static event Action OnKeybindsChanged;

        static KeybindsManager()
        {
            LoadAllKeybinds();
        }

        public static void LoadAllKeybinds()
        {
            currentKeybinds.Clear();
            HashSet<KeyCode> assignedKeys = new HashSet<KeyCode>();

            foreach (KeyAction action in Enum.GetValues(typeof(KeyAction)))
            {
                KeyCode defaultKey = defaultKeybinds[action];
                string prefKey = GetPrefKey(action);
                KeyCode targetKey = defaultKey;

                if (PlayerPrefs.HasKey(prefKey))
                {
                    string savedStr = PlayerPrefs.GetString(prefKey, defaultKey.ToString());
                    if (Enum.TryParse<KeyCode>(savedStr, out var parsedKey) && parsedKey != KeyCode.None)
                    {
                        targetKey = parsedKey;
                    }
                }

                // If another action is already using targetKey, fall back to unique defaultKey
                if (assignedKeys.Contains(targetKey))
                {
                    targetKey = defaultKey;
                    if (assignedKeys.Contains(targetKey))
                    {
                        targetKey = KeyCode.None;
                    }
                    PlayerPrefs.SetString(prefKey, targetKey.ToString());
                }

                if (targetKey != KeyCode.None)
                {
                    assignedKeys.Add(targetKey);
                }
                currentKeybinds[action] = targetKey;
            }

            PlayerPrefs.Save();
        }

        public static KeyCode GetKey(KeyAction action)
        {
            if (currentKeybinds.TryGetValue(action, out var key))
            {
                return key;
            }
            return defaultKeybinds.TryGetValue(action, out var defKey) ? defKey : KeyCode.None;
        }

        public static void SetKey(KeyAction action, KeyCode newKey)
        {
            if (newKey == KeyCode.None || newKey == KeyCode.Escape) return;

            // Automatically resolve conflicts: if another action already uses newKey, reset it to fallback
            foreach (KeyAction otherAction in Enum.GetValues(typeof(KeyAction)))
            {
                if (otherAction != action && currentKeybinds.TryGetValue(otherAction, out var existingKey))
                {
                    if (existingKey == newKey)
                    {
                        KeyCode fallbackKey = defaultKeybinds.TryGetValue(otherAction, out var def) ? def : KeyCode.None;
                        if (fallbackKey == newKey) fallbackKey = KeyCode.None;
                        currentKeybinds[otherAction] = fallbackKey;
                        PlayerPrefs.SetString(GetPrefKey(otherAction), fallbackKey.ToString());
                    }
                }
            }

            currentKeybinds[action] = newKey;
            PlayerPrefs.SetString(GetPrefKey(action), newKey.ToString());
            PlayerPrefs.Save();

            OnKeybindsChanged?.Invoke();
        }

        public static void ResetToDefaults()
        {
            foreach (var kvp in defaultKeybinds)
            {
                currentKeybinds[kvp.Key] = kvp.Value;
                PlayerPrefs.DeleteKey(GetPrefKey(kvp.Key));
            }
            PlayerPrefs.Save();
            OnKeybindsChanged?.Invoke();
        }

        public static bool GetKeyDown(KeyAction action)
        {
            KeyCode key = GetKey(action);
            return UniversalInput.IsKeyDown(key);
        }

        public static bool GetKeyHeld(KeyAction action)
        {
            KeyCode key = GetKey(action);
            return UniversalInput.IsKeyHeld(key);
        }

        public static string GetActionDisplayName(KeyAction action)
        {
            var dict = UI.Loc.En ? actionNamesEn : actionNamesUk;
            return dict.TryGetValue(action, out var name) ? name : action.ToString();
        }

        public static string GetKeyDisplayString(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.Alpha0: return "0";
                case KeyCode.Alpha1: return "1";
                case KeyCode.Alpha2: return "2";
                case KeyCode.Alpha3: return "3";
                case KeyCode.Alpha4: return "4";
                case KeyCode.Alpha5: return "5";
                case KeyCode.Alpha6: return "6";
                case KeyCode.Alpha7: return "7";
                case KeyCode.Alpha8: return "8";
                case KeyCode.Alpha9: return "9";
                case KeyCode.Keypad0: return "Num 0";
                case KeyCode.Keypad1: return "Num 1";
                case KeyCode.Keypad2: return "Num 2";
                case KeyCode.Keypad3: return "Num 3";
                case KeyCode.Keypad4: return "Num 4";
                case KeyCode.Keypad5: return "Num 5";
                case KeyCode.Keypad6: return "Num 6";
                case KeyCode.Keypad7: return "Num 7";
                case KeyCode.Keypad8: return "Num 8";
                case KeyCode.Keypad9: return "Num 9";
                case KeyCode.Return: return "Enter";
                case KeyCode.Period: return ".";
                case KeyCode.Space: return UI.Loc.Pick("Пробіл", "Space");
                case KeyCode.LeftShift: return "LShift";
                case KeyCode.RightShift: return "RShift";
                case KeyCode.LeftControl: return "LCtrl";
                case KeyCode.RightControl: return "RCtrl";
                case KeyCode.LeftAlt: return "LAlt";
                case KeyCode.RightAlt: return "RAlt";
                default: return key.ToString();
            }
        }

        private static string GetPrefKey(KeyAction action)
        {
            return $"Settings_Keybind_{action}";
        }
    }
}
