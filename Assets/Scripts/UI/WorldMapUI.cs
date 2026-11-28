using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using BattleOfAges.AI;
using BattleOfAges.Building;
using BattleOfAges.InputSystem;
using BattleOfAges.Managers;
using BattleOfAges.Net;
using BattleOfAges.SaveLoad;
using BattleOfAges.Utils;
using BattleOfAges.World;
using TMPro;

namespace BattleOfAges.UI
{
    /// <summary>
    /// The global map (N, docs/GAME_DESIGN.md §5.4): the relief of the whole world and every kingdom on it, with the player, its
    /// settlements and the other players. For looking only for now: no orders, no fog. Closes with its key, Esc or the cross.
    /// </summary>
    public sealed class WorldMapUI : MonoBehaviour
    {
        private const float MapPx = 900f, ListWidth = 344f, RefreshEvery = 1f, HeroMark = 18f, DrawMillisecondsPerFrame = 2f;

        private static readonly Color Enemy = new Color(0.92f, 0.27f, 0.2f), EmpireColour = new Color(0.98f, 0.78f, 0.25f), Band = new Color(0.72f, 0.70f, 0.66f),
                                      Own = new Color(0.32f, 0.62f, 1f), OtherPlayer = new Color(0.35f, 0.92f, 0.85f);

        private static WorldMapUI instance;
        public static WorldMapUI Instance => instance;
        public static bool IsVisible => instance != null && instance.open;

        private GameObject window;
        private RawImage picture;
        private RectTransform marks, labelsLayer, hero, sidePanel, listContent;
        private ScrollRect listScroll;
        private TMP_Text legend, listHeader, list;
        private bool open;
        private float refresh;
        private readonly List<Mark> pool = new List<Mark>();
        private readonly List<LabelRequest> pendingLabels = new List<LabelRequest>();
        private readonly List<Rect> dotObstacles = new List<Rect>();
        private readonly List<Vector2> placedCenters = new List<Vector2>();
        private int used;

        private sealed class Mark
        {
            public RectTransform Rect;
            public Image Dot;
            public RectTransform LabelRect;
            public TMP_Text Label;
            public string Tip;
        }

        /// <summary>Input for cartographic label placement on the map.</summary>
        public struct LabelRequest
        {
            public int Index;
            public Vector2 DotPos;
            public float DotRadius;
            public Vector2 Size;
            public int Priority;
        }

        /// <summary>Marks showing now, and the words beside the map (tests).</summary>
        public int MarksShown => used;
        public string ListText => (legend != null ? legend.text + "\n\n" : "")
                                + (listHeader != null ? listHeader.text + "\n" : "")
                                + (list != null ? list.text : "");

        /// <summary>Active label rectangles in map-local coordinates (tests).</summary>
        public List<Rect> ActiveLabelRects()
        {
            var rects = new List<Rect>();
            for (int i = 0; i < used; i++)
            {
                Mark m = pool[i];
                if (m.LabelRect == null || !m.LabelRect.gameObject.activeSelf) continue;
                Vector2 c = m.LabelRect.anchoredPosition, s = m.LabelRect.sizeDelta;
                rects.Add(new Rect(c.x - s.x * 0.5f, c.y - s.y * 0.5f, s.x, s.y));
            }
            return rects;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (instance == null) instance = new GameObject("WorldMapUI").AddComponent<WorldMapUI>();
        }

        private void Awake()
        {
            if (instance != null && instance != this) { Destroy(gameObject); return; }
            instance = this;
            Build();
            window.SetActive(false);
            DontDestroyOnLoad(gameObject);
            Loc.Changed += OnLanguageChanged;
        }

        private void OnDestroy()
        {
            Loc.Changed -= OnLanguageChanged;
            if (instance == this) instance = null;
        }

        private void OnLanguageChanged() { if (open) Refresh(); }

        public void Open()
        {
            open = true;
            window.SetActive(true);
            UiSound.Play(UiSound.Kind.Open);
            picture.texture = WorldMapPicture.Current;
            refresh = 0f;
            Refresh();
            if (listScroll != null) listScroll.verticalNormalizedPosition = 1f;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        public void Close()
        {
            open = false;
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
            bool key = KeybindsManager.GetKeyDown(KeyAction.WorldMap);
            if (open)
            {
                if (key) { Close(); return; } // (Esc: the pause menu closes every window)
                refresh -= Time.unscaledDeltaTime;
                if (refresh <= 0f) Refresh();
                return;
            }
            if (!SaveSystem.InGame) return;
            WorldMapPicture.Advance(DrawMillisecondsPerFrame); // drawn ahead, a little each frame: the map opens at once
            if (key && !GameWindows.Paused && !GameWindows.AnyModalOpen) Open();
        }

        // ------------------------------------------------------------------ what is on it

        private void Refresh()
        {
            refresh = RefreshEvery;
            used = 0;
            pendingLabels.Clear();
            dotObstacles.Clear();
            CoarseWorldMap map = CoarseWorldMap.Current;
            GameObject player = GameContext.Player;
            Vector3 me = player != null ? player.transform.position : Vector3.zero;

            List<WorldMapEntry> kingdoms = WorldMapData.Now();
            kingdoms.Sort((a, b) => Flat(a.At, me).CompareTo(Flat(b.At, me)));

            int labeledCount = 0;
            foreach (WorldMapEntry k in kingdoms) if (k.Kind != WorldMapKind.FreeBand) labeledCount++;
            NetSession session = NetSession.Current;
            List<NetPlayerAt> others = session != null ? session.PlayersOnMap() : null;
            if (others != null)
                foreach (NetPlayerAt other in others) if (other.Number != session.Number) labeledCount++;
            int labelFontSize = labeledCount > 28 ? 13 : labeledCount > 16 ? 14 : 15;

            foreach (WorldMapEntry k in kingdoms)
            {
                bool band = k.Kind == WorldMapKind.FreeBand, empire = k.Kind == WorldMapKind.Empire;
                string label = band ? "" : Loc.Tr(k.Name);
                Show(map, k.At, band ? Band : empire ? EmpireColour : Enemy, band ? 10f : empire ? 22f : 16f, label, Describe(k, me), labelFontSize, empire ? 2 : 0);
            }
            foreach (TownHall hall in TownHall.All)
            {
                if (hall != null) Show(map, hall.transform.position, Own, 16f, "", TipText.Title(Loc.Pick("Ваше поселення", "Your settlement"), Own) + Loc.Pick($"\nРатуша: рівень {hall.Level}", $"\nTown Hall: level {hall.Level}"), labelFontSize, 0);
            }
            if (others != null)
                foreach (NetPlayerAt other in others)
                {
                    if (other.Number == session.Number) continue;
                    string name = session.NameOf(other.Number);
                    if (string.IsNullOrEmpty(name)) name = other.Number == 0 ? Loc.Pick("Хост", "Host") : Loc.Pick("Гравець ", "Player ") + other.Number;
                    Show(map, other.At, OtherPlayer, 13f, name, TipText.Title(name, OtherPlayer) + "\n" + Far(other.At, me), labelFontSize, 1);
                }
            for (int i = used; i < pool.Count; i++)
            {
                if (pool[i].Rect.gameObject.activeSelf) pool[i].Rect.gameObject.SetActive(false);
                if (pool[i].LabelRect.gameObject.activeSelf) pool[i].LabelRect.gameObject.SetActive(false);
            }

            bool here = player != null;
            if (hero.gameObject.activeSelf != here) hero.gameObject.SetActive(here);
            if (here)
            {
                Vector2 hp = OnMap(map, me);
                hero.anchoredPosition = hp;
                hero.localEulerAngles = new Vector3(0f, 0f, -player.transform.eulerAngles.y);
                hero.SetAsLastSibling();
                dotObstacles.Add(new Rect(hp.x - HeroMark * 0.6f, hp.y - HeroMark * 0.8f, HeroMark * 1.2f, HeroMark * 1.6f));
            }

            PlaceLabels(pendingLabels, dotObstacles, MapPx, placedCenters);
            for (int i = 0; i < pendingLabels.Count; i++)
                pool[pendingLabels[i].Index].LabelRect.anchoredPosition = placedCenters[i];

            UpdateSidebar(kingdoms, me);
        }

        private void UpdateSidebar(List<WorldMapEntry> kingdoms, Vector3 me)
        {
            string newLegend = LegendText();
            int standing = 0;
            foreach (WorldMapEntry k in kingdoms) if (k.Kind != WorldMapKind.FreeBand) standing++;
            string newHeader = Loc.Pick($"Королівств: {standing}", $"Kingdoms: {standing}");
            string newRows = KingdomRows(kingdoms, me, standing);

            bool changed = false;
            if (legend.text != newLegend) { legend.text = newLegend; changed = true; }
            if (listHeader.text != newHeader) { listHeader.text = newHeader; changed = true; }
            if (list.text != newRows) { list.text = newRows; changed = true; }
            if (changed)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(sidePanel);
                LayoutRebuilder.ForceRebuildLayoutImmediate(listContent);
            }
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private static Vector2 OnMap(CoarseWorldMap map, Vector3 world)
        {
            Vector2 p = WorldMapPicture.Place(map, world);
            return (p - new Vector2(0.5f, 0.5f)) * MapPx;
        }

        private void Show(CoarseWorldMap map, Vector3 at, Color color, float size, string label, string tip, int fontSize, int priority)
        {
            while (pool.Count <= used) pool.Add(NewMark());
            int index = used++;
            Mark m = pool[index];
            if (!m.Rect.gameObject.activeSelf) m.Rect.gameObject.SetActive(true);
            Vector2 pos = OnMap(map, at);
            m.Rect.anchoredPosition = pos;
            m.Rect.sizeDelta = new Vector2(size, size);
            m.Dot.color = color;
            m.Tip = tip;

            float r = size * 0.5f + 2f;
            dotObstacles.Add(new Rect(pos.x - r, pos.y - r, r * 2f, r * 2f));

            bool hasLabel = !string.IsNullOrEmpty(label);
            if (m.LabelRect.gameObject.activeSelf != hasLabel) m.LabelRect.gameObject.SetActive(hasLabel);
            if (!hasLabel) return;

            m.Label.fontSize = fontSize;
            m.Label.text = label;
            Vector2 pref = m.Label.GetPreferredValues(label);
            float w = Mathf.Clamp(Mathf.Ceil(pref.x) + 6f, 24f, 220f);
            float h = Mathf.Clamp(Mathf.Ceil(pref.y) + 2f, 16f, 28f);
            m.LabelRect.sizeDelta = new Vector2(w, h);
            pendingLabels.Add(new LabelRequest { Index = index, DotPos = pos, DotRadius = r, Size = new Vector2(w, h), Priority = priority });
        }

        /// <summary>
        /// Places map labels around their dots with minimal overlap against both other labels and marker dots,
        /// clamped inside [-mapSize/2, +mapSize/2]. Results are written parallel to <paramref name="requests"/>.
        /// </summary>
        public static void PlaceLabels(List<LabelRequest> requests, List<Rect> dots, float mapSize, List<Vector2> results)
        {
            results.Clear();
            int count = requests.Count;
            if (count == 0) return;
            for (int i = 0; i < count; i++) results.Add(Vector2.zero);

            var order = new List<int>(count);
            for (int i = 0; i < count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                LabelRequest ra = requests[a], rb = requests[b];
                int cmp = rb.Priority.CompareTo(ra.Priority);
                if (cmp != 0) return cmp;
                cmp = rb.DotPos.y.CompareTo(ra.DotPos.y);
                if (cmp != 0) return cmp;
                return ra.DotPos.x.CompareTo(rb.DotPos.x);
            });

            var placed = new List<Rect>(count);
            float half = mapSize * 0.5f;
            const float edge = 4f, gap = 3f, pad = 2f;

            for (int oi = 0; oi < count; oi++)
            {
                int idx = order[oi];
                LabelRequest req = requests[idx];
                float w = req.Size.x, h = req.Size.y;
                float minX = -half + edge + w * 0.5f, maxX = half - edge - w * 0.5f;
                float minY = -half + edge + h * 0.5f, maxY = half - edge - h * 0.5f;
                float vy = req.DotRadius + gap + h * 0.5f;
                float hx = req.DotRadius + gap + w * 0.5f;

                float bestCost = float.MaxValue;
                float bestOverlap = float.MaxValue;
                Vector2 bestCenter = req.DotPos;
                Rect bestRect = default;

                void Try(float ox, float oy, float pref)
                {
                    float cx = Mathf.Clamp(req.DotPos.x + ox, minX, maxX);
                    float cy = Mathf.Clamp(req.DotPos.y + oy, minY, maxY);
                    var r = new Rect(cx - w * 0.5f, cy - h * 0.5f, w, h);
                    var padded = new Rect(r.x - pad, r.y - pad, r.width + pad * 2f, r.height + pad * 2f);
                    float labelOv = 0f;
                    for (int j = 0; j < placed.Count; j++) labelOv += OverlapArea(padded, placed[j]);
                    float dotOv = 0f;
                    for (int j = 0; j < dots.Count; j++) dotOv += OverlapArea(r, dots[j]);
                    float clampShift = Mathf.Abs(cx - (req.DotPos.x + ox)) + Mathf.Abs(cy - (req.DotPos.y + oy));
                    float cost = labelOv * 1000f + dotOv * 250f + pref + clampShift * 0.05f;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestOverlap = labelOv + dotOv;
                        bestCenter = new Vector2(cx, cy);
                        bestRect = r;
                    }
                }

                // Primary canonical positions around the dot (below, above, right, left, shifted, diagonals, second row)
                Try(0f, -vy, 0f);
                if (bestOverlap > 0f)
                {
                    Try(0f, vy, 1f);
                    Try(hx, 0f, 2f);
                    Try(-hx, 0f, 2.5f);
                    Try(w * 0.35f, -vy, 3.2f);
                    Try(-w * 0.35f, -vy, 3.4f);
                    Try(w * 0.35f, vy, 3.6f);
                    Try(-w * 0.35f, vy, 3.8f);
                    Try(hx, -vy * 0.65f, 4.5f);
                    Try(-hx, -vy * 0.65f, 4.6f);
                    Try(hx, vy * 0.65f, 4.7f);
                    Try(-hx, vy * 0.65f, 4.8f);
                    Try(0f, -vy - h * 0.95f, 6.0f);
                    Try(0f, vy + h * 0.95f, 6.2f);
                    Try(w * 0.6f, -vy, 6.5f);
                    Try(-w * 0.6f, -vy, 6.6f);
                    Try(w * 0.6f, vy, 6.7f);
                    Try(-w * 0.6f, vy, 6.8f);
                }

                // Local grid fallback for very dense clusters (40-50 kingdoms in a small world)
                if (bestOverlap > 0f)
                {
                    for (int gy = -4; gy <= 4; gy++)
                        for (int gx = -3; gx <= 3; gx++)
                        {
                            float ox = gx * (w * 0.28f), oy = gy * (h * 0.62f);
                            float dist = Mathf.Sqrt(ox * ox + oy * oy);
                            Try(ox, oy, 10f + dist * 0.08f);
                        }
                }

                results[idx] = bestCenter;
                placed.Add(bestRect);
            }
        }

        private static float OverlapArea(Rect a, Rect b)
        {
            float ox = Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin);
            if (ox <= 0f) return 0f;
            float oy = Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin);
            return oy > 0f ? ox * oy : 0f;
        }

        private Mark NewMark()
        {
            RectTransform r = UiTheme.Rect(marks, "Mark", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(16f, 16f));
            var m = new Mark { Rect = r };
            RectTransform edge = UiTheme.Child(r, "Edge", Vector2.zero, Vector2.one, new Vector2(-2f, -2f), new Vector2(2f, 2f));
            Image outline = edge.gameObject.AddComponent<Image>();
            outline.sprite = UiTheme.RoundSprite;
            outline.color = new Color(0.05f, 0.04f, 0.03f, 0.9f);
            outline.raycastTarget = false;
            RectTransform inner = UiTheme.Child(r, "Dot", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            m.Dot = inner.gameObject.AddComponent<Image>();
            m.Dot.sprite = UiTheme.RoundSprite;
            m.LabelRect = UiTheme.Rect(labelsLayer, "Name", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(140f, 20f));
            m.Label = UiTheme.Label(m.LabelRect, "Text", "", 14, TextAnchor.MiddleCenter, Color.white, FontStyle.Bold);
            LocText.Detach(m.Label);
            Tooltip.Set(inner.gameObject, () => m.Tip);
            return m;
        }

        /// <summary>A kingdom in words: what it is, how big, how far.</summary>
        public static string Describe(WorldMapEntry k, Vector3 from)
        {
            string kind = k.Kind == WorldMapKind.Empire ? Loc.Pick("Центральна імперія", "Central Empire")
                        : k.Kind == WorldMapKind.FreeBand ? Loc.Pick("Вільна ватага, без ратуші", "Free warband, no town hall")
                        : Loc.Pick("Королівство", "Kingdom");
            Color color = k.Kind == WorldMapKind.Empire ? EmpireColour : k.Kind == WorldMapKind.FreeBand ? Band : Enemy;
            string title = Loc.Tr(k.Name);
            var b = new StringBuilder(TipText.Title(title, color));
            if (title != kind) b.Append('\n').Append(TipText.Dim(kind));
            if (k.Kind != WorldMapKind.FreeBand) b.Append('\n').Append(k.Hall > 0 ? Loc.Pick($"Ратуша: рівень {k.Hall}", $"Town Hall: level {k.Hall}") : Loc.Pick("Ратуші ще немає", "No Town Hall yet"));
            b.Append(Loc.Pick($"\nЛюдей: {k.People}\n", $"\nPeople: {k.People}\n")).Append(Far(k.At, from));
            return b.ToString();
        }

        /// <summary>How far, as a player reads it.</summary>
        public static string Far(Vector3 at, Vector3 from)
        {
            float metres = Flat(at, from);
            return metres < 1000f
                ? Loc.Pick($"До вас: {Mathf.RoundToInt(metres / 10f) * 10} м", $"Distance: {Mathf.RoundToInt(metres / 10f) * 10} m")
                : Loc.Pick($"До вас: {metres / 1000f:0.0} км", $"Distance: {metres / 1000f:0.0} km");
        }

        /// <summary>What the colours mean, pinned above the scrollable kingdoms list.</summary>
        private static string LegendText()
        {
            var b = new StringBuilder();
            b.Append(Colour(Enemy)).Append(Loc.Pick("● королівство</color>\n", "● kingdom</color>\n"));
            b.Append(Colour(EmpireColour)).Append(Loc.Pick("● Центральна імперія</color>\n", "● Central Empire</color>\n"));
            b.Append(Colour(Band)).Append(Loc.Pick("● вільна ватага</color>\n", "● free warband</color>\n"));
            b.Append(Colour(Own)).Append(Loc.Pick("● ваше поселення</color>\n", "● your settlement</color>\n"));
            if (NetSession.Active) b.Append(Colour(OtherPlayer)).Append(Loc.Pick("● інший гравець</color>\n", "● other player</color>\n"));
            b.Append(Loc.Pick("<color=#ffffff>▲ ви</color>", "<color=#ffffff>▲ you</color>"));
            return b.ToString();
        }

        /// <summary>Standing kingdoms from the nearest, shown inside the scroll area.</summary>
        private static string KingdomRows(List<WorldMapEntry> kingdoms, Vector3 me, int standing)
        {
            var b = new StringBuilder();
            if (standing == 0)
                return NetSession.IsGuest ? Loc.Pick("Хост ще не сказав, де вони.", "Host hasn't sent their locations yet.") : Loc.Pick("У цьому світі їх немає.", "None in this world.");
            foreach (WorldMapEntry k in kingdoms)
            {
                if (k.Kind == WorldMapKind.FreeBand) continue;
                float km = Flat(k.At, me) / 1000f;
                string name = Loc.Tr(k.Name);
                if (k.Kind == WorldMapKind.Empire) b.Append(Colour(EmpireColour)).Append(name).Append("</color>");
                else b.Append(name);
                b.Append(": ").Append(km.ToString("0.0")).Append(Loc.Pick(" км, людей ", " km, people ")).Append(k.People).Append('\n');
            }
            return b.ToString().TrimEnd('\n');
        }

        private static string Colour(Color c) => "<color=#" + ColorUtility.ToHtmlStringRGB(c) + ">";

        // ------------------------------------------------------------------ the window

        private void Build()
        {
            Canvas canvas = UiTheme.CreateCanvas("WorldMapCanvas", 125);
            canvas.transform.SetParent(transform, false); // survives scene loads with this object
            window = canvas.gameObject;
            var size = new Vector2(MapPx + ListWidth + 58f, MapPx + 92f);
            RectTransform panel = UiTheme.Rect(canvas.transform, "Window", new Vector2(0.5f, 0.5f), Vector2.zero, size);
            PopIn.On(panel);
            UiTheme.PanelImage(panel);

            RectTransform head = UiTheme.Rect(panel, "Title", new Vector2(0.5f, 1f), new Vector2(0f, -10f), new Vector2(600f, 48f));
            UiTheme.Label(head, "Text", "Мапа світу", 30, TextAnchor.MiddleCenter, UiTheme.Gold, FontStyle.Bold);
            UiTheme.TextButton(panel, "Close", "×", new Vector2(1f, 1f), new Vector2(-14f, -12f), new Vector2(46f, 44f), Close, 28);
            // The messenger from the map (§22.12): war and weakening are declared from here, peace in the hall
            UiTheme.TextButton(panel, "Diplomacy", "Дипломатія (J)", new Vector2(0f, 1f), new Vector2(22f, -12f), new Vector2(200f, 44f), () => { Close(); DiplomacyUI.Open(); }, 17);

            RectTransform view = UiTheme.Rect(panel, "Map", new Vector2(0f, 0f), new Vector2(22f, 22f), new Vector2(MapPx, MapPx));
            view.gameObject.AddComponent<RectMask2D>();
            picture = view.gameObject.AddComponent<RawImage>();
            picture.raycastTarget = false;
            marks = UiTheme.Rect(view, "Marks", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(MapPx, MapPx));
            labelsLayer = UiTheme.Rect(view, "Labels", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(MapPx, MapPx));

            hero = UiTheme.Rect(view, "Hero", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(HeroMark, HeroMark * 1.5f));
            Image arrow = hero.gameObject.AddComponent<Image>();
            arrow.sprite = HeroArrow;
            arrow.raycastTarget = false;

            sidePanel = UiTheme.Rect(panel, "List", new Vector2(1f, 1f), new Vector2(-18f, -70f), new Vector2(ListWidth, MapPx));
            VerticalLayoutGroup sideLayout = sidePanel.gameObject.AddComponent<VerticalLayoutGroup>();
            sideLayout.spacing = 10f;
            sideLayout.childControlWidth = true;
            sideLayout.childControlHeight = true;
            sideLayout.childForceExpandWidth = true;
            sideLayout.childForceExpandHeight = false;

            legend = SideText(sidePanel, "Legend", 17, FontStyle.Normal, 8f);
            listHeader = SideText(sidePanel, "ListHeader", 18, FontStyle.Bold, 0f);

            var scrollGo = new GameObject("ScrollView", typeof(RectTransform));
            scrollGo.transform.SetParent(sidePanel, false);
            LayoutElement scrollLayout = scrollGo.AddComponent<LayoutElement>();
            scrollLayout.flexibleHeight = 1f;
            scrollLayout.minHeight = 100f;
            listScroll = scrollGo.AddComponent<ScrollRect>();
            listScroll.horizontal = false;
            listScroll.vertical = true;
            listScroll.scrollSensitivity = 35f;
            listScroll.movementType = ScrollRect.MovementType.Clamped;

            RectTransform viewport = UiTheme.Child(scrollGo.transform, "Viewport", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            viewport.gameObject.AddComponent<RectMask2D>();
            viewport.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            listScroll.viewport = viewport;

            RectTransform barRect = UiTheme.Child(scrollGo.transform, "Scrollbar", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-10f, 0f), Vector2.zero);
            Image track = UiTheme.PanelImage(barRect, UiTheme.BarSprite, new Color(0.03f, 0.025f, 0.02f, 0.9f));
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
            listScroll.verticalScrollbar = bar;
            listScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            listScroll.verticalScrollbarSpacing = 6f;

            listContent = UiTheme.Child(viewport, "Content", new Vector2(0f, 1f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero);
            listContent.pivot = new Vector2(0.5f, 1f);
            VerticalLayoutGroup contentLayout = listContent.gameObject.AddComponent<VerticalLayoutGroup>();
            contentLayout.childControlWidth = true;
            contentLayout.childControlHeight = true;
            contentLayout.childForceExpandWidth = true;
            contentLayout.childForceExpandHeight = false;
            contentLayout.padding = new RectOffset(0, 2, 0, 8);
            listContent.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            listScroll.content = listContent;

            list = SideText(listContent, "Text", 16, FontStyle.Normal, 12f);
        }

        private static TMP_Text SideText(Transform parent, string name, int size, FontStyle style, float lineSpacing)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            UiTheme.Dress(t, size, TextAnchor.UpperLeft, UiTheme.Ink, style);
            t.textWrappingMode = TextWrappingModes.Normal;
            t.richText = true;
            t.lineSpacing = lineSpacing;
            t.raycastTarget = false;
            return t;
        }

        private static Sprite heroArrow;

        /// <summary>A white arrowhead, up, dark round the edge: it reads on any ground.</summary>
        private static Sprite HeroArrow
        {
            get
            {
                if (heroArrow != null) return heroArrow;
                const int w = 28, h = 42;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        float half = (1f - (y + 0.5f) / h) * (w * 0.5f), off = Mathf.Abs(x + 0.5f - w * 0.5f);
                        float notch = y < h * 0.22f ? (h * 0.22f - y) / (h * 0.22f) * w * 0.32f : 0f;
                        bool inside = off < half && off >= notch;
                        bool core = off < half - 3f && off >= notch + 1.5f && y > 3 && y < h - 6;
                        tex.SetPixel(x, y, !inside ? Color.clear : core ? Color.white : new Color(0.05f, 0.04f, 0.03f));
                    }
                tex.Apply();
                heroArrow = Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f));
                return heroArrow;
            }
        }
    }
}
