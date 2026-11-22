using UnityEngine;
using UnityEngine.UI;
using TMPro;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.InputSystem;

namespace BattleOfAges.UI
{
    /// <summary>
    /// The military headquarters' window (docs/GAME_DESIGN.md §11.5): the table "rank × weapon" of target priorities.
    /// The common set on top; a cell takes it unless it has its own (marked), "reset" gives it back. Each change goes as a
    /// PrioritiesCommand (the whole table), so a guest's edit reaches the host too.
    /// </summary>
    public sealed class PriorityEditorUI : MonoBehaviour
    {
        private static PriorityEditorUI instance;
        private GameObject window;
        private RectTransform panel;

        /// <summary>-1: the common set; else rank * Weapons + weapon.</summary>
        private int selected = -1;
        private Button commonButton;
        private readonly Button[] cellButtons = new Button[PriorityTable.Ranks * PriorityTable.Weapons];
        private TMP_Text heading, note;
        private Button resetButton;

        private enum Field { Distance, Crowd, Strength, Kind0 }
        private const int Fields = 3 + PrioritySet.Kinds;
        private readonly TMP_Text[] values = new TMP_Text[Fields];

        public static bool IsOpen => instance != null && instance.window != null && instance.window.activeSelf;

        public static void Open()
        {
            if (instance == null)
            {
                instance = new GameObject("PriorityEditorUI").AddComponent<PriorityEditorUI>();
                instance.Build();
            }
            instance.window.SetActive(true);
            PopIn.On(instance.panel);
            instance.Refresh();
        }

        public void Close() { if (window != null) window.SetActive(false); }

        public static void CloseWindow() { if (instance != null) instance.Close(); }

        private void Update()
        {
            if (!IsOpen) return;
            if (UniversalInput.GetKeyDownEscape()) Close();
        }

        // ------------------------------------------------------------------ names

        private static string RankName(int r) => (UnitRank)r switch
        {
            UnitRank.Person => Loc.Pick("Люди", "People"),
            UnitRank.Warrior => Loc.Pick("Воїни", "Warriors"),
            UnitRank.Knight => Loc.Pick("Лицарі", "Knights"),
            UnitRank.Captain => Loc.Pick("Капітани", "Captains"),
            _ => Loc.Pick("Генерали", "Generals")
        };

        private static string WeaponName(int w) => w == (int)WeaponKind.Bow ? Loc.Pick("Лук", "Bow") : Loc.Pick("Ближній бій", "Melee");

        public static string KindName(TargetKind k) => k switch
        {
            TargetKind.Worker => Loc.Pick("Робітники", "Workers"),
            TargetKind.Warrior => Loc.Pick("Воїни", "Warriors"),
            TargetKind.Archer => Loc.Pick("Лучники", "Archers"),
            TargetKind.Knight => Loc.Pick("Лицарі", "Knights"),
            TargetKind.General => Loc.Pick("Генерали", "Generals"),
            _ => Loc.Pick("Герой", "Hero")
        };

        private static string KindValue(int v) => v switch
        {
            -2 => Loc.Pick("уникати", "avoid"),
            -1 => Loc.Pick("менше", "less"),
            0 => Loc.Pick("звичайно", "normal"),
            1 => Loc.Pick("більше", "more"),
            _ => Loc.Pick("першочергово", "first")
        };

        private static string StrengthValue(float v)
        {
            if (Mathf.Abs(v) < 0.01f) return Loc.Pick("байдуже", "no matter");
            string side = v < 0f ? Loc.Pick("добивати слабких", "finish the weak") : Loc.Pick("на сильних", "go for the strong");
            return $"{side} {Mathf.Abs(v) * 100f:0}%";
        }

        private static string PresetName(TargetPriorities.Preset p) => p switch
        {
            TargetPriorities.Preset.Balanced => Loc.Pick("Збалансований", "Balanced"),
            TargetPriorities.Preset.HeroHunt => Loc.Pick("Полювання на героя", "Hunt the hero"),
            TargetPriorities.Preset.ArchersOnArchers => Loc.Pick("Лучники б'ють лучників", "Archers on archers"),
            _ => Loc.Pick("Не чіпати робітників", "Spare workers")
        };

        // ------------------------------------------------------------------ editing

        private static PriorityTable Table => TargetPriorities.Player;

        private void Cell(out UnitRank rank, out WeaponKind weapon)
        {
            rank = (UnitRank)(selected / PriorityTable.Weapons);
            weapon = (WeaponKind)(selected % PriorityTable.Weapons);
        }

        /// <summary>The set shown: the common one, or the cell's (its own or the common it inherits).</summary>
        private PrioritySet Shown()
        {
            if (selected < 0) return Table.Common;
            Cell(out UnitRank r, out WeaponKind w);
            return Table.For(r, w);
        }

        /// <summary>A change to the shown set: an inheriting cell gets its own copy first; then the table goes as a command.</summary>
        private void Change(Field field, int kind, int sign)
        {
            PriorityTable t = Table.Clone();
            PrioritySet s;
            if (selected < 0) s = t.Common;
            else
            {
                Cell(out UnitRank r, out WeaponKind w);
                if (!t.Overridden(r, w)) t.Set(r, w, t.Common);
                s = t.For(r, w);
            }
            switch (field)
            {
                case Field.Distance: s.Distance += sign * PrioritySet.Step; break;
                case Field.Crowd: s.Crowd += sign * PrioritySet.Step; break;
                case Field.Strength: s.Strength += sign * PrioritySet.Step; break;
                default: s.Kind[kind] += sign; break;
            }
            s.Clamp();
            Send(t);
        }

        private void ResetCell()
        {
            if (selected < 0) return;
            PriorityTable t = Table.Clone();
            Cell(out UnitRank r, out WeaponKind w);
            t.Reset(r, w);
            Send(t);
        }

        private void ApplyPreset(TargetPriorities.Preset p) => Send(TargetPriorities.TableOf(p));

        private void Send(PriorityTable t)
        {
            Net.CommandBus.Submit(new Net.PrioritiesCommand { Table = JsonUtility.ToJson(t) });
            UiSound.Play(UiSound.Kind.Click);
            Refresh();
        }

        // ------------------------------------------------------------------ view

        private void Refresh()
        {
            if (window == null) return;
            Mark(commonButton, Loc.Pick("Для всіх", "Everyone"), selected < 0, false);
            for (int r = 0; r < PriorityTable.Ranks; r++)
                for (int w = 0; w < PriorityTable.Weapons; w++)
                {
                    int i = r * PriorityTable.Weapons + w;
                    bool own = Table.Overridden((UnitRank)r, (WeaponKind)w);
                    Mark(cellButtons[i], own ? Loc.Pick("свій", "own") : Loc.Pick("як для всіх", "as everyone"), selected == i, own);
                }
            if (selected < 0) heading.text = Loc.Pick("Для всіх родів військ", "For all kinds of troops");
            else
            {
                Cell(out UnitRank r, out WeaponKind w);
                heading.text = $"{RankName((int)r)} · {WeaponName((int)w)}" + (Table.Overridden(r, w) ? "" : Loc.Pick("  (успадковано)", "  (inherited)"));
            }
            resetButton.gameObject.SetActive(selected >= 0 && Table.Overridden((UnitRank)(selected / PriorityTable.Weapons), (WeaponKind)(selected % PriorityTable.Weapons)));

            PrioritySet s = Shown();
            values[(int)Field.Distance].text = $"×{s.Distance:0.##}";
            values[(int)Field.Crowd].text = $"×{s.Crowd:0.##}";
            values[(int)Field.Strength].text = StrengthValue(s.Strength);
            for (int k = 0; k < PrioritySet.Kinds; k++) values[(int)Field.Kind0 + k].text = KindValue(s.KindOf((TargetKind)k));

            note.text = MilitaryHqNode.Stands
                ? Loc.Pick("Бійці обирають ціль з найменшою ціною: відстань + ті, хто вже її б'є (крім героя) − сила − пріоритет.",
                           "Troops take the cheapest target: walk + those already fighting it (not the hero) − strength − priority.")
                : Loc.Pick("Штаб ще не готовий: поки всі б'ються як «Збалансований».", "The headquarters is not ready: everyone fights as Balanced for now.");
        }

        private static void Mark(Button b, string text, bool chosen, bool own)
        {
            TMP_Text t = b.GetComponentInChildren<TMP_Text>();
            if (t != null)
            {
                t.text = text;
                t.color = chosen ? UiTheme.Gold : own ? UiTheme.Good : UiTheme.InkDim;
            }
            Image img = b.GetComponent<Image>();
            if (img != null) img.color = chosen ? new Color(1.15f, 1.05f, 0.8f) : Color.white;
        }

        private void Build()
        {
            Canvas canvas = UiTheme.CreateCanvas("PriorityCanvas", 118);
            canvas.transform.SetParent(transform, false);
            window = canvas.gameObject;
            panel = UiTheme.Rect(canvas.transform, "Window", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1080f, 700f));
            UiTheme.PanelImage(panel);
            RectTransform head = UiTheme.Rect(panel, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -14f), new Vector2(600f, 44f));
            TMP_Text title = UiTheme.Label(head, "Text", "", 30, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            LocText.Detach(title);
            title.text = Loc.Pick("Пріоритети цілей", "Target priorities");
            UiTheme.Divider(panel, -62f, 600f);
            UiTheme.TextButton(panel, "Close", "×", new Vector2(1f, 1f), new Vector2(-16f, -14f), new Vector2(46f, 44f), Close, 28);

            // The table: the common set, then rank × weapon
            const float left = 30f, colW = 170f, rowH = 54f, top = -84f;
            commonButton = UiTheme.TextButton(panel, "Common", "", new Vector2(0f, 1f), new Vector2(left + 120f, top), new Vector2(colW * 2f + 10f, 46f), () => { selected = -1; Refresh(); }, 17);
            LocText.Detach(commonButton.GetComponentInChildren<TMP_Text>());
            for (int w = 0; w < PriorityTable.Weapons; w++)
                SmallLabel(panel, "Col" + w, WeaponName(w), new Vector2(left + 120f + w * (colW + 10f), top - 56f), new Vector2(colW, 28f), UiTheme.Gold, TextAnchor.MiddleCenter);
            for (int r = 0; r < PriorityTable.Ranks; r++)
            {
                float y = top - 90f - r * rowH;
                SmallLabel(panel, "Row" + r, RankName(r), new Vector2(left, y - 8f), new Vector2(115f, 30f), UiTheme.Ink, TextAnchor.MiddleLeft);
                for (int w = 0; w < PriorityTable.Weapons; w++)
                {
                    int i = r * PriorityTable.Weapons + w;
                    cellButtons[i] = UiTheme.TextButton(panel, $"Cell{r}_{w}", "", new Vector2(0f, 1f), new Vector2(left + 120f + w * (colW + 10f), y), new Vector2(colW, 46f), () => { selected = i; Refresh(); }, 16);
                    LocText.Detach(cellButtons[i].GetComponentInChildren<TMP_Text>());
                }
            }

            // The ready-made tables
            float presetsY = top - 90f - PriorityTable.Ranks * rowH - 20f;
            SmallLabel(panel, "PresetsTitle", Loc.Pick("Шаблони (замінюють усю таблицю):", "Presets (replace the whole table):"), new Vector2(left, presetsY), new Vector2(480f, 28f), UiTheme.Gold, TextAnchor.MiddleLeft);
            for (int p = 0; p < 4; p++)
            {
                var preset = (TargetPriorities.Preset)p;
                Button b = UiTheme.TextButton(panel, "Preset" + p, PresetName(preset), new Vector2(0f, 1f), new Vector2(left + (p % 2) * 245f, presetsY - 36f - (p / 2) * 54f), new Vector2(235f, 46f), () => ApplyPreset(preset), 15);
                LocText.Detach(b.GetComponentInChildren<TMP_Text>());
            }

            // The shown set's sliders
            const float right = 560f;
            RectTransform hd = UiTheme.Rect(panel, "Heading", new Vector2(0f, 1f), new Vector2(right, top), new Vector2(500f, 34f));
            hd.pivot = new Vector2(0f, 1f);
            heading = UiTheme.Label(hd, "Text", "", 20, TextAnchor.MiddleLeft, UiTheme.Gold, FontStyle.Bold);
            LocText.Detach(heading);
            string[] names =
            {
                Loc.Pick("Відстань", "Distance"), Loc.Pick("Скупчення", "Crowding"), Loc.Pick("Сила цілі", "Target strength")
            };
            for (int f = 0; f < Fields; f++)
            {
                float y = top - 44f - f * 46f - (f >= (int)Field.Kind0 ? 16f : 0f);
                string label = f < (int)Field.Kind0 ? names[f] : KindName((TargetKind)(f - (int)Field.Kind0));
                SmallLabel(panel, "Name" + f, label, new Vector2(right, y - 4f), new Vector2(170f, 30f), UiTheme.Ink, TextAnchor.MiddleLeft);
                values[f] = SmallLabel(panel, "Value" + f, "", new Vector2(right + 230f, y - 4f), new Vector2(190f, 30f), UiTheme.Gold, TextAnchor.MiddleCenter);
                Field field = f < (int)Field.Kind0 ? (Field)f : Field.Kind0;
                int kind = f - (int)Field.Kind0;
                UiTheme.TextButton(panel, "Less" + f, "−", new Vector2(0f, 1f), new Vector2(right + 180f, y), new Vector2(44f, 38f), () => Change(field, kind, -1), 22);
                UiTheme.TextButton(panel, "More" + f, "+", new Vector2(0f, 1f), new Vector2(right + 426f, y), new Vector2(44f, 38f), () => Change(field, kind, 1), 22);
            }
            float resetY = top - 44f - Fields * 46f - 24f;
            resetButton = UiTheme.TextButton(panel, "Reset", "", new Vector2(0f, 1f), new Vector2(right + 135f, resetY), new Vector2(260f, 44f), ResetCell, 16);
            TMP_Text rt = resetButton.GetComponentInChildren<TMP_Text>();
            LocText.Detach(rt);
            rt.text = Loc.Pick("Скинути до «для всіх»", "Reset to everyone's");

            RectTransform nr = UiTheme.Rect(panel, "Note", new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(1000f, 46f));
            note = UiTheme.Label(nr, "Text", "", 15, TextAnchor.MiddleCenter, UiTheme.InkDim);
            LocText.Detach(note);
            window.SetActive(false);
        }

        private static TMP_Text SmallLabel(RectTransform parent, string name, string text, Vector2 at, Vector2 size, Color color, TextAnchor align)
        {
            RectTransform r = UiTheme.Rect(parent, name, new Vector2(0f, 1f), at, size);
            r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = at;
            TMP_Text t = UiTheme.Label(r, "Text", "", 17, align, color);
            LocText.Detach(t);
            t.text = text;
            return t;
        }
    }
}
