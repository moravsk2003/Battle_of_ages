using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.Managers;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using BattleOfAges.Utils;
using BattleOfAges.World;
using TMPro;

namespace BattleOfAges.UI
{
    /// <summary>
    /// Plates that stand over things in the world, under the rest of the HUD: over each mine its workers and stock (with
    /// a button that sends a miner out), over the town hall its level and population with the upgrade (and the walls'
    /// level under it), and health bars over the selected units on the map. In first person the plates show only near.
    /// Zoomed out on the map a plate is a one-line chip (a tester's town was buried under them); it opens in full with
    /// its buttons while the cursor is on it or on its building, or zoomed in close (CloseZoom).
    /// </summary>
    public sealed class HudWorldLabels : MonoBehaviour
    {
        private static readonly string[] Roman = { "0", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X" };

        /// <summary>On the map at this zoom (orthographic size) and closer the plates are always in full.</summary>
        public const float CloseZoom = 22f;
        private static readonly Vector2 MineFull = new Vector2(350f, 56f), MineChipSize = new Vector2(210f, 32f);
        private static readonly Vector2 HallFull = new Vector2(400f, 60f), HallChipSize = new Vector2(220f, 32f);

        private RectTransform layer;
        private MineNode hoveredMine;
        private TownHall hoveredHall;
        private bool closeUp;
        private readonly Dictionary<MineNode, (RectTransform rt, TMP_Text text, Button button)> mines = new Dictionary<MineNode, (RectTransform, TMP_Text, Button)>();
        private readonly Dictionary<MineNode, long> mineShown = new Dictionary<MineNode, long>();
        private readonly List<(RectTransform bar, RectTransform fill)> unitBars = new List<(RectTransform, RectTransform)>();
        private RectTransform hallLabel, wallRow;
        private TMP_Text hallText, hallButtonText, wallText, wallButtonText;
        private Button hallButton, wallButton;
        private Shown hallShown, hallButtonShown, wallShown, wallButtonShown;

        public static HudWorldLabels Create(RectTransform root)
        {
            RectTransform layer = UiTheme.Child(root, "WorldLabels", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            layer.SetAsFirstSibling(); // under the windows, toasts and bars
            HudWorldLabels w = layer.gameObject.AddComponent<HudWorldLabels>();
            w.layer = layer;
            return w;
        }

        private void Update()
        {
            bool map = GameContext.MapOpen;
            Camera cam = ViewCamera.Current;
            FindHovered(cam, map);
            UpdateSites(cam, map);
            UpdateStalls(cam, map);
            UpdateMines(cam, map);
            UpdateHall(cam, map);
            UpdateBuildingHealth(cam, map);
            if (map) UpdateUnitBars(cam);
            else HideUnitBars(0);
        }

        /// <summary>The building under the cursor on the map (its plate opens in full), and whether the map is zoomed in close.</summary>
        private void FindHovered(Camera cam, bool map)
        {
            hoveredMine = null; hoveredHall = null;
            closeUp = !map || cam == null || !cam.orthographic || cam.orthographicSize <= CloseZoom;
            if (closeUp) return;
            if (Physics.Raycast(cam.ScreenPointToRay(InputSystem.UniversalInput.GetMousePosition()), out RaycastHit hit, 2000f))
            {
                hoveredMine = hit.collider.GetComponentInParent<MineNode>();
                hoveredHall = hit.collider.GetComponentInParent<TownHall>();
            }
        }

        /// <summary>A plate is in full: zoomed in (or first person), its building or the plate itself under the cursor.</summary>
        private bool Full(RectTransform plate, bool buildingHovered) =>
            closeUp || buildingHovered || RectTransformUtility.RectangleContainsScreenPoint(plate, InputSystem.UniversalInput.GetMousePosition(), null);

        private static void Size(RectTransform plate, TMP_Text text, bool full, Vector2 fullSize, Vector2 chipSize, float textWidth)
        {
            plate.sizeDelta = full ? fullSize : chipSize;
            var box = (RectTransform)text.transform.parent;
            box.sizeDelta = full ? new Vector2(textWidth, fullSize.y - 6f) : new Vector2(chipSize.x - 20f, chipSize.y - 4f);
            box.anchoredPosition = new Vector2(full ? 12f : 10f, 0f);
            text.fontSize = full ? 16 : 14;
            text.alignment = UiTheme.Align(full ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter); // the chip: clear of the frame on both sides
        }

        /// <summary>Where a world point is on this layer, or false when it is behind the camera.</summary>
        private bool OnScreen(Camera cam, Vector3 world, out Vector2 local, out float depth)
        {
            Vector3 sp = cam.WorldToScreenPoint(world);
            depth = sp.z;
            local = default;
            if (sp.z <= 0f) return false;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(layer, sp, null, out local);
            return true;
        }

        // ------------------------------------------------------------------ building sites

        private readonly List<(RectTransform plate, TMP_Text text)> sitePlates = new List<(RectTransform, TMP_Text)>();

        /// <summary>Over each site: what it is, how far along, how many hands (on the map; in first person when near).</summary>
        private void UpdateSites(Camera cam, bool map)
        {
            int used = 0;
            foreach (ConstructionSite s in ConstructionSite.All)
            {
                if (s == null || cam == null) continue;
                BuildingDefinition def = BuildingData.GetDefinition(s.Type);
                if (!OnScreen(cam, s.transform.position + Vector3.up * (def.Size.y + 1.5f), out Vector2 local, out float depth) || (!map && depth > 30f)) continue;
                while (sitePlates.Count <= used)
                {
                    RectTransform rt = UiTheme.Rect(layer, "SiteLabel", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(420f, 32f));
                    rt.pivot = new Vector2(0.5f, 0f);
                    UiTheme.PanelImage(rt, UiTheme.PanelSprite, new Color(1f, 1f, 1f, 0.92f));
                    Tooltip.Set(rt.gameObject, () => TipText.Title(Loc.Pick("Будівництво", "Construction"), UiTheme.Gold)
                        + Loc.Pick($"\nРобітники «Авто» приходять самі; інших виділіть і клацніть {TipText.Key("ПКМ")} по ділянці. До {ConstructionSite.MaxBuilders} робітників, що більше — то швидше.",
                                   $"\nAutonomous workers join automatically; select others and {TipText.Key("RMB")} the site. Up to {ConstructionSite.MaxBuilders} builders—more is faster.")
                        + "\n" + TipText.Dim(Loc.Pick("Без робітників будівництво стоїть.", "Construction pauses without workers.")));
                    RectTransform tr = UiTheme.Rect(rt, "Text", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(400f, 28f));
                    TMP_Text t = UiTheme.Label(tr, "Text", "", 14, TextAnchor.MiddleCenter, UiTheme.Ink);
                    LocText.Detach(t);
                    t.richText = true;
                    sitePlates.Add((rt, t));
                }
                var (plate, text) = sitePlates[used++];
                if (!plate.gameObject.activeSelf) plate.gameObject.SetActive(true);
                plate.anchoredPosition = local;
                string hands = s.PresentBuilders == 0
                    ? Loc.Pick("<color=#DB5242>немає робітників</color>  <size=11>ПКМ виділеними — послати</size>", "<color=#DB5242>no workers</color>  <size=11>RMB selected — send</size>")
                    : Loc.Pick($"<color=#F5CC73>{s.PresentBuilders}</color> працюють", $"<color=#F5CC73>{s.PresentBuilders}</color> working");
                string said = $"{s.DisplayName} {Mathf.FloorToInt(s.Progress * 100f)}%  ·  {hands}";
                if (text.text != said)
                {
                    text.text = said;
                    // As wide as what it says (it was 420 wide for the longest, a broad empty band round a short line)
                    float wide = Mathf.Clamp(text.GetPreferredValues(said, 1000f, 28f).x + 30f, 120f, 460f);
                    plate.sizeDelta = new Vector2(wide, plate.sizeDelta.y);
                    ((RectTransform)text.transform.parent).sizeDelta = new Vector2(wide - 20f, 28f);
                }
            }
            for (int i = used; i < sitePlates.Count; i++) if (sitePlates[i].plate.gameObject.activeSelf) sitePlates[i].plate.gameObject.SetActive(false);
            UpdatePlaces(cam, map);
        }

        // ------------------------------------------------------------------ the health of buildings

        /// <summary>How long after a hit a building shows its health in first person, and how far from the viewer.</summary>
        public const float HitShowSeconds = 5f, FirstPersonHealthRange = 45f, MapHealthRange = 110f;

        private readonly List<(RectTransform plate, TMP_Text text)> healthPlates = new List<(RectTransform, TMP_Text)>();

        /// <summary>
        /// Whether a building's health shows: on the map all in sight (a wall or a field only once hit, there are too many of
        /// them), in first person only for a while after a hit.
        /// </summary>
        public static bool ShowsHealth(bool map, bool plentiful, bool damaged, float sinceHit, float distance)
        {
            if (map) return distance <= MapHealthRange && (!plentiful || damaged);
            return sinceHit <= HitShowSeconds && distance <= FirstPersonHealthRange;
        }

        private void UpdateBuildingHealth(Camera cam, bool map)
        {
            int used = 0;
            if (cam != null)
            {
                foreach (BuildingNode b in BuildingNode.Active)
                {
                    if (b == null || BuildGhost.Is(b) || !b.TryGetComponent(out HealthComponent hp) || !hp.IsAlive) continue;
                    bool plentiful = b.Type == BuildingType.Field || b.Type == BuildingType.CastleWall || b.Type == BuildingType.WallStairs || b.Type == BuildingType.WallGate;
                    // A site's health goes under its plate, not over it (both hung at nearly the same height)
                    float below = b.TryGetComponent(out ConstructionSite _) ? SitePlateHeight + 4f : 0f;
                    used = HealthPlate(used, cam, map, hp, plentiful, BuildingData.GetDefinition(b.Type).Size.y + 0.8f, below);
                }
                foreach (AI.NpcKingdom k in AI.NpcKingdom.All)
                    if (k != null && k.Hall != null && k.Hall.IsAlive && k.Economy.HallLevel > 0) used = HealthPlate(used, cam, map, k.Hall, false, 6.5f);
            }
            for (int i = used; i < healthPlates.Count; i++) if (healthPlates[i].plate.gameObject.activeSelf) healthPlates[i].plate.gameObject.SetActive(false);
        }

        private const float SitePlateHeight = 32f;

        private int HealthPlate(int used, Camera cam, bool map, HealthComponent hp, bool plentiful, float height, float below = 0f)
        {
            Vector3 at = hp.transform.position + Vector3.up * height;
            float distance = Vector3.Distance(cam.transform.position, at);
            if (!ShowsHealth(map, plentiful, hp.CurrentHealth < hp.MaxHealth, Time.time - hp.LastHitAt, distance)) return used;
            if (!OnScreen(cam, at, out Vector2 local, out _)) return used;
            while (healthPlates.Count <= used)
            {
                RectTransform rt = UiTheme.Rect(layer, "HealthLabel", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(112f, 24f));
                rt.pivot = new Vector2(0.5f, 0f);
                UiTheme.PanelImage(rt, UiTheme.PanelSprite, new Color(1f, 1f, 1f, 0.85f));
                rt.GetComponent<Image>().raycastTarget = false;
                RectTransform tr = UiTheme.Rect(rt, "Text", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(106f, 20f));
                TMP_Text t = UiTheme.Label(tr, "Text", "", 13, TextAnchor.MiddleCenter, UiTheme.Ink);
                t.raycastTarget = false;
                healthPlates.Add((rt, t));
            }
            var (plate, text) = healthPlates[used];
            if (!plate.gameObject.activeSelf) plate.gameObject.SetActive(true);
            plate.anchoredPosition = local - new Vector2(0f, below);
            text.color = hp.CurrentHealth * 3 < hp.MaxHealth ? UiTheme.Bad : UiTheme.Ink;
            text.text = $"HP {hp.CurrentHealth}/{hp.MaxHealth}";
            return used + 1;
        }

        private readonly List<(RectTransform plate, TMP_Text text)> placePlates = new List<(RectTransform, TMP_Text)>();

        /// <summary>On the map, with units selected: over each field or sawmill with room, that a right-click sends them there.</summary>
        private void UpdatePlaces(Camera cam, bool map)
        {
            int used = 0;
            RtsUnitCommander commander = GameContext.Commander;
            if (map && cam != null && commander != null && commander.SelectedUnits.Count > 0)
                foreach (WorkPlace p in WorkPlace.All)
                {
                    if (p == null || p.WorkerCount >= p.Slots || BuildGhost.Is(p) || !OnScreen(cam, p.transform.position + Vector3.up * 2.5f, out Vector2 local, out _)) continue;
                    while (placePlates.Count <= used)
                    {
                        RectTransform rt = UiTheme.Rect(layer, "PlaceLabel", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(300f, 28f));
                        rt.pivot = new Vector2(0.5f, 0f);
                        UiTheme.PanelImage(rt, UiTheme.PanelSprite, new Color(1f, 1f, 1f, 0.85f));
                        RectTransform tr = UiTheme.Rect(rt, "Text", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(290f, 24f));
                        TMP_Text t = UiTheme.Label(tr, "Text", "", 13, TextAnchor.MiddleCenter, UiTheme.Ink);
                        LocText.Detach(t);
                        t.raycastTarget = false;
                        rt.GetComponent<Image>().raycastTarget = false;
                        placePlates.Add((rt, t));
                    }
                    var (plate, text) = placePlates[used++];
                    if (!plate.gameObject.activeSelf) plate.gameObject.SetActive(true);
                    plate.anchoredPosition = local;
                    string placeName = p is FieldNode ? Loc.Pick("Поле", "Field") : Loc.Pick("Лісопилка", "Sawmill");
                    text.text = Loc.Pick($"{placeName} {p.WorkerCount}/{p.Slots}  ·  ПКМ — послати сюди", $"{placeName} {p.WorkerCount}/{p.Slots}  ·  RMB — assign here");
                }
            for (int i = used; i < placePlates.Count; i++) if (placePlates[i].plate.gameObject.activeSelf) placePlates[i].plate.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ zones that stand

        private readonly List<(RectTransform plate, TMP_Text text)> stallPlates = new List<(RectTransform, TMP_Text)>();

        /// <summary>
        /// On the map, over a marked zone that sets out nothing: why (short of ore or wood, no room, other sites first). A
        /// tester's mining zone stood empty with no word, and with no mine there was nothing to send workers to.
        /// </summary>
        private void UpdateStalls(Camera cam, bool map)
        {
            int used = 0;
            if (map && cam != null)
                foreach (ZoneGrower.Stall s in ZoneGrower.Stalls)
                {
                    if (ZoneMap.Count(s.Zone) == 0 || !OnScreen(cam, s.At + Vector3.up * 1.5f, out Vector2 local, out _)) continue;
                    while (stallPlates.Count <= used)
                    {
                        RectTransform rt = UiTheme.Rect(layer, "ZoneStallLabel", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(300f, 28f));
                        rt.pivot = new Vector2(0.5f, 0f);
                        UiTheme.PanelImage(rt, UiTheme.PanelSprite, new Color(1f, 1f, 1f, 0.88f));
                        rt.GetComponent<Image>().raycastTarget = false;
                        RectTransform tr = UiTheme.Rect(rt, "Text", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(290f, 24f));
                        TMP_Text t = UiTheme.Label(tr, "Text", "", 13, TextAnchor.MiddleCenter, UiTheme.Ink);
                        LocText.Detach(t);
                        t.raycastTarget = false;
                        stallPlates.Add((rt, t));
                    }
                    var (plate, text) = stallPlates[used++];
                    if (!plate.gameObject.activeSelf) plate.gameObject.SetActive(true);
                    plate.anchoredPosition = local;
                    if (text.text != s.Why)
                    {
                        text.text = s.Why;
                        float wide = Mathf.Clamp(text.GetPreferredValues(s.Why, 1000f, 24f).x + 30f, 120f, 560f);
                        plate.sizeDelta = new Vector2(wide, plate.sizeDelta.y);
                        ((RectTransform)text.transform.parent).sizeDelta = new Vector2(wide - 16f, 24f);
                    }
                }
            for (int i = used; i < stallPlates.Count; i++) if (stallPlates[i].plate.gameObject.activeSelf) stallPlates[i].plate.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ mines

        private void UpdateMines(Camera cam, bool map)
        {
            foreach (MineNode mine in MineNode.ActiveMines)
            {
                if (mine == null) continue;
                if (!mines.TryGetValue(mine, out var label)) mines[mine] = label = MineLabel(mine);
                bool show = cam != null && mine.gameObject.activeInHierarchy && !BuildGhost.Is(mine);
                Vector2 local = default;
                show = show && OnScreen(cam, mine.transform.position + Vector3.up * 4.6f, out local, out float depth) && (map || depth < 30f);
                if (label.rt.gameObject.activeSelf != show) label.rt.gameObject.SetActive(show);
                if (!show) continue;
                label.rt.anchoredPosition = local;
                bool full = Full(label.rt, hoveredMine == mine);
                Size(label.rt, label.text, full, MineFull, MineChipSize, 250f);
                bool canRelease = full && map && mine.AssignedWorkerCount > 0;
                if (label.button.gameObject.activeSelf != canRelease) label.button.gameObject.SetActive(canRelease);
                // only when something on it changed: the form, workers, rate, stock and its two best tiers
                long key = Shown.Key(full ? 1 : 0, mine.AssignedWorkerCount, Mathf.RoundToInt(mine.OrePerSecond * 10f), mine.AccumulatedOreCount);
                key = Shown.Key(key, mine.MaxAccumulatedOre, Loc.En ? 1 : 0);
                for (int t = mine.HighestTierInStock, n2 = 0; t >= 1 && n2 < 2; t--) { int n = mine.OreOfTier(t); if (n > 0) { key = Shown.Key(key, t * 100000L + n); n2++; } }
                if (mineShown.TryGetValue(mine, out long was) && was == key) continue;
                mineShown[mine] = key;
                label.text.text = full ? MineText(mine) : MineChip(mine);
            }
            if (mines.Count > MineNode.ActiveMines.Count + 4) PruneMines();
        }

        private static string MineText(MineNode mine)
        {
            // the two best tiers above the common ore ("III·1  I·7")
            string tiers = "";
            for (int t = mine.HighestTierInStock, shown = 0; t >= 1 && shown < 2; t--)
            {
                int n = mine.OreOfTier(t);
                if (n <= 0) continue;
                tiers += (shown++ == 0 ? "  " : " ") + (t < Roman.Length ? Roman[t] : t.ToString()) + "·" + n;
            }
            if (tiers.Length > 0) tiers = "<size=15><color=#c9b89a>" + tiers + "</color></size>";
            string c = mine.AccumulatedOreCount >= mine.MaxAccumulatedOre ? "#DB5242" : "#F5CC73";
            return Loc.Pick(
                $"Шахта  ·  робітники <color=#F5CC73>{mine.AssignedWorkerCount}/{MineNode.MAX_WORKERS}</color>  ·  {mine.OrePerSecond:0.#}/с\nруда <color={c}>{mine.AccumulatedOreCount}/{mine.MaxAccumulatedOre}</color>{tiers}",
                $"Mine  ·  workers <color=#F5CC73>{mine.AssignedWorkerCount}/{MineNode.MAX_WORKERS}</color>  ·  {mine.OrePerSecond:0.#}/s\nore <color={c}>{mine.AccumulatedOreCount}/{mine.MaxAccumulatedOre}</color>{tiers}");
        }

        /// <summary>The chip zoomed out: workers and the stock (red when full: haulers needed).</summary>
        private static string MineChip(MineNode mine)
        {
            string c = mine.AccumulatedOreCount >= mine.MaxAccumulatedOre ? "#DB5242" : "#F5CC73";
            return Loc.Pick(
                $"Шахта <color=#F5CC73>{mine.AssignedWorkerCount}/{MineNode.MAX_WORKERS}</color>  ·  руда <color={c}>{mine.AccumulatedOreCount}</color>",
                $"Mine <color=#F5CC73>{mine.AssignedWorkerCount}/{MineNode.MAX_WORKERS}</color>  ·  ore <color={c}>{mine.AccumulatedOreCount}</color>");
        }

        private static string MineHowTo() =>
            TipText.Title(Loc.Pick("Як працює шахта", "How the Mine Works"), UiTheme.Gold) +
            Loc.Pick("\n1. На мапі виділіть робітників і клацніть " + TipText.Key("ПКМ") + " по шахті: вони заходять усередину (до " + MineNode.MAX_WORKERS + ").",
                     "\n1. On the map, select workers and " + TipText.Key("RMB") + " the mine: they enter inside (up to " + MineNode.MAX_WORKERS + ").") +
            Loc.Pick("\n2. Кожен копає 1 руду/с, з кайлом більше. Руда складається в шахті (число тут, на табличці).",
                     "\n2. Each mines 1 ore/s (more with a pickaxe). Ore piles up inside the mine (count shown on this plate).") +
            Loc.Pick("\n3. Інші робітники з наказом «Шахта» або «Самостійно» носять її в скриню — лише тоді вона у ваших запасах.",
                     "\n3. Workers on \"Mine\" or \"Autonomous\" carry ore to the chest—only then does it enter your stock.") +
            Loc.Pick("\n4. Зрідка трапляється руда вищого рангу (I, II…): з неї кують кращу зброю й броню.",
                     "\n4. Higher-tier ore (I, II…) spawns rarely: it crafts stronger weapons and armor.") +
            "\n" + TipText.Dim(Loc.Pick("«Вивести» — забрати одного робітника з шахти. Повна шахта (червоне число) стоїть: потрібні носії.",
                                        "\"Release\" sends one miner back out. A full mine (red number) halts until haulers empty it."));

        private (RectTransform, TMP_Text, Button) MineLabel(MineNode mine)
        {
            RectTransform rt = UiTheme.Rect(layer, "MineLabel", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(350f, 56f));
            rt.pivot = new Vector2(0.5f, 0f);
            UiTheme.PanelImage(rt, UiTheme.PanelSprite, new Color(1f, 1f, 1f, 0.92f));
            Tooltip.Set(rt.gameObject, MineHowTo); // a tester could not make out how the ore comes about: the whole chain on hover
            RectTransform tr = UiTheme.Rect(rt, "Text", new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(250f, 50f));
            TMP_Text text = UiTheme.Label(tr, "Text", "", 16, TextAnchor.MiddleLeft, UiTheme.Ink);
            LocText.Detach(text);
            text.richText = true;
            Button b = UiTheme.TextButton(rt, "Release", "Вивести", new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(84f, 38f), () => mine.ReleaseOneWorker(), 15);
            Tooltip.Set(b.gameObject, () =>
                TipText.Title(Loc.Pick("Вивести робітника", "Release Worker"), UiTheme.Gold)
                + "\n" + Loc.Pick("Виводить одного гірника з шахти на поверхню для інших завдань.",
                                  "Sends one miner back out of the mine for other tasks."));
            return (rt, text, b);
        }

        private void PruneMines()
        {
            var gone = new List<MineNode>();
            foreach (var pair in mines) if (pair.Key == null) { Destroy(pair.Value.rt.gameObject); gone.Add(pair.Key); }
            foreach (MineNode m in gone) { mines.Remove(m); mineShown.Remove(m); }
        }

        // ------------------------------------------------------------------ town hall and walls

        /// <summary>Over the town hall: level, population against its cap, and the upgrade with its ore requirement.</summary>
        private void UpdateHall(Camera cam, bool map)
        {
            TownHall hall = TownHall.Viewed;
            Vector2 local = default;
            bool show = hall != null && cam != null && OnScreen(cam, hall.transform.position + Vector3.up * 7.5f, out local, out float depth) && (map || depth < 40f);
            if (hallLabel == null)
            {
                if (!show) return;
                BuildHallLabel();
            }
            if (hallLabel.gameObject.activeSelf != show) hallLabel.gameObject.SetActive(show);
            if (!show) return;
            hallLabel.anchoredPosition = local;
            bool full = Full(hallLabel, hoveredHall == hall) || wallRow != null && wallRow.gameObject.activeSelf && Full(wallRow, false);
            Size(hallLabel, hallText, full, HallFull, HallChipSize, 200f);
            UpdateWallRow(map && full);
            int pop = hall.People, cap = hall.Cap;
            string popText = $"<color={(pop >= cap ? "#DB5242" : "#F5CC73")}>{pop}/{cap}</color>";
            bool several = TownHall.All.Count > 1;
            string who = several ? Loc.Tr(hall.Title) : Loc.Pick("Ратуша", "Town Hall");
            long hallKey = Shown.Key((full ? 1 : 0) + (several ? 2 + 2L * hall.GetInstanceID() : 0L), hall.Level, pop, cap);
            if (hallShown.Changed(Shown.Key(hallKey, Loc.En ? 1 : 0)))
                hallText.text = full
                    ? Loc.Pick($"{who} <color=#F5CC73>{ItemTypeNames.Roman(hall.Level)}</color>\nнаселення {popText}", $"{who} <color=#F5CC73>{ItemTypeNames.Roman(hall.Level)}</color>\npopulation {popText}")
                    : Loc.Pick($"{who} <color=#F5CC73>{ItemTypeNames.Roman(hall.Level)}</color>  ·  люди {popText}", $"{who} <color=#F5CC73>{ItemTypeNames.Roman(hall.Level)}</color>  ·  pop. {popText}");
            bool canShowButton = full && map && hall.Level < TownHall.MaxLevel;
            if (hallButton.gameObject.activeSelf != canShowButton) hallButton.gameObject.SetActive(canShowButton);
            if (!canShowButton) return;
            TownHall.UpgradeCost(hall.Level + 1, out int wood, out int ore, out int tier);
            long btnKey = Shown.Key(Shown.Key(hall.Level, wood), ore, tier * 2L + (Loc.En ? 1L : 0L));
            if (hallButtonShown.Changed(btnKey))
                hallButtonText.text = Loc.Pick(
                    $"Покращити до {ItemTypeNames.Roman(hall.Level + 1)}\n<size=11>{wood} дер.  ·  {ore} руди {ItemTypeNames.Roman(tier)}+</size>",
                    $"Upgrade to {ItemTypeNames.Roman(hall.Level + 1)}\n<size=11>{wood} wood  ·  {ore} ore {ItemTypeNames.Roman(tier)}+</size>");
            hallButton.interactable = hall.CanUpgrade(out _);
        }

        private void BuildHallLabel()
        {
            hallLabel = UiTheme.Rect(layer, "HallLabel", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(400f, 60f));
            hallLabel.pivot = new Vector2(0.5f, 0f);
            UiTheme.PanelImage(hallLabel, UiTheme.PanelSprite, new Color(1f, 1f, 1f, 0.94f));
            Tooltip.Set(hallLabel.gameObject, HallTip);
            RectTransform tr = UiTheme.Rect(hallLabel, "Text", new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(200f, 52f));
            hallText = UiTheme.Label(tr, "Text", "", 16, TextAnchor.MiddleLeft, UiTheme.Ink);
            LocText.Detach(hallText);
            hallText.richText = true;
            hallButton = UiTheme.TextButton(hallLabel, "Upgrade", "", new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(176f, 46f), () => { if (TownHall.Viewed != null) Net.CommandBus.Submit(new Net.UpgradeHallCommand { Hall = Net.WorldEntity.IdOf(TownHall.Viewed).Value }); }, 13);
            Tooltip.Set(hallButton.gameObject, HallUpgradeTip);
            hallButtonText = hallButton.GetComponentInChildren<TMP_Text>();
            LocText.Detach(hallButtonText);
            hallButtonText.richText = true;
            hallButtonText.textWrappingMode = TextWrappingModes.Normal;
            hallLabel.SetAsFirstSibling();
        }

        /// <summary>Under the hall's label on the map, once there are walls: their level and the button to raise it (§10.5).</summary>
        private void UpdateWallRow(bool map)
        {
            bool show = map && WallSegment.Active.Count > 0;
            if (wallRow == null)
            {
                if (!show) return;
                wallRow = UiTheme.Rect(hallLabel, "WallRow", new Vector2(0.5f, 0f), new Vector2(0f, -4f), new Vector2(400f, 56f));
                wallRow.pivot = new Vector2(0.5f, 1f);
                UiTheme.PanelImage(wallRow, UiTheme.PanelSprite, new Color(1f, 1f, 1f, 0.94f));
                Tooltip.Set(wallRow.gameObject, WallTip);
                RectTransform tr = UiTheme.Rect(wallRow, "Text", new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(200f, 50f));
                wallText = UiTheme.Label(tr, "Text", "", 16, TextAnchor.MiddleLeft, UiTheme.Ink);
                LocText.Detach(wallText);
                wallText.richText = true;
                wallButton = UiTheme.TextButton(wallRow, "UpgradeWalls", "", new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(176f, 44f), () => Net.CommandBus.Submit(new Net.UpgradeWallsCommand()), 13);
                Tooltip.Set(wallButton.gameObject, WallUpgradeTip);
                wallButtonText = wallButton.GetComponentInChildren<TMP_Text>();
                LocText.Detach(wallButtonText);
                wallButtonText.richText = true;
                wallButtonText.textWrappingMode = TextWrappingModes.Normal;
            }
            if (wallRow.gameObject.activeSelf != show) wallRow.gameObject.SetActive(show);
            if (!show) return;
            int level = Fortifications.Level;
            if (wallShown.Changed(Shown.Key(level, Loc.En ? 1 : 0)))
                wallText.text = Loc.Pick(
                    $"Стіни <color=#F5CC73>{ItemTypeNames.Roman(level)}</color>\nшкода зі стін <color=#F5CC73>+{Mathf.RoundToInt(Fortifications.DamageBonus * 100f)}%</color>",
                    $"Walls <color=#F5CC73>{ItemTypeNames.Roman(level)}</color>\nwall damage <color=#F5CC73>+{Mathf.RoundToInt(Fortifications.DamageBonus * 100f)}%</color>");
            bool max = level >= Fortifications.MaxLevel;
            if (wallButton.gameObject.activeSelf == max) wallButton.gameObject.SetActive(!max);
            if (max) return;
            Fortifications.UpgradeCost(level + 1, out int wood, out int ore, out int tier);
            long wallBtnKey = Shown.Key(Shown.Key(level, wood), ore, tier * 2L + (Loc.En ? 1L : 0L));
            if (wallButtonShown.Changed(wallBtnKey))
                wallButtonText.text = Loc.Pick(
                    $"Стіни до {ItemTypeNames.Roman(level + 1)}\n<size=11>{wood} дер.  ·  {ore} руди {ItemTypeNames.Roman(tier)}+</size>",
                    $"Walls to {ItemTypeNames.Roman(level + 1)}\n<size=11>{wood} wood  ·  {ore} ore {ItemTypeNames.Roman(tier)}+</size>");
            wallButton.interactable = Fortifications.CanUpgrade(out _);
        }

        private static string HallTip()
        {
            TownHall hall = TownHall.Viewed;
            if (hall == null) return "";
            string name = TownHall.All.Count > 1 ? Loc.Tr(hall.Title) : Loc.Pick("Ратуша", "Town Hall");
            HealthComponent hp = hall.GetComponent<HealthComponent>();
            int curHp = hp != null ? hp.CurrentHealth : GameBalance.TownHallHealth[hall.Level];
            int maxHp = hp != null && hp.MaxHealth > 0 ? hp.MaxHealth : GameBalance.TownHallHealth[hall.Level];
            int reach = Mathf.RoundToInt(ZoneMap.Reach(hall));

            string s = TipText.Title($"{name} {ItemTypeNames.Roman(hall.Level)}", UiTheme.Gold)
                + "\n" + Loc.Pick($"Населення: {hall.People}/{hall.Cap}  ·  міцність {curHp}/{maxHp}",
                                  $"Population: {hall.People}/{hall.Cap}  ·  health {curHp}/{maxHp}")
                + "\n" + Loc.Pick($"Радіус зон поселення: {reach} м",
                                  $"Settlement zone radius: {reach} m");
            if (WorldSettings.Bounded)
                s += "\n" + Loc.Pick($"Приріст: +{TownHall.GrowthPerHour(hall.People, hall):0.##} народж./год (поки є їжа та місця)",
                                     $"Births: +{TownHall.GrowthPerHour(hall.People, hall):0.##}/h (while food & cap allow)");
            if (hall.Level < 2)
                s += "\n" + TipText.Dim(Loc.Pick("З рівня II відкриваються торгівля (Ринок і зона торгівлі) та заснування нових поселень.",
                                                 "Level II unlocks Trade (Market & Trade zone) and founding new settlements."));
            else if (hall.Level < 4)
                s += "\n" + TipText.Dim(Loc.Pick("З рівня IV будинки поселення стають кам'яними.",
                                                 "Level IV upgrades settlement houses to stone."));
            if (hall.Level >= TownHall.MaxLevel)
                s += "\n" + (hall.Level < TownHall.TopLevel
                    ? TipText.Dim(CentralEmpire.ShutReason(hall.Level + 1) + ".")
                    : TipText.Good(Loc.Pick("Найвищий рівень ратуші.", "Maximum Town Hall level.")));
            return s;
        }

        private static string HallUpgradeTip()
        {
            TownHall hall = TownHall.Viewed;
            if (hall == null || hall.Level >= TownHall.MaxLevel) return "";
            int next = hall.Level + 1;
            TownHall.UpgradeCost(next, out int wood, out int ore, out int tier);
            SettlementStock rm = hall.Stock;
            int haveWood = rm != null ? rm.WoodCount : 0;
            int haveOre = rm != null ? rm.GetOreCountAtLeast(tier) : 0;
            int curReach = Mathf.RoundToInt(ZoneMap.Reach(hall));
            int nextReach = Mathf.RoundToInt(GameBalance.ZoneReachBase * (1f + 0.6f * (next - 1)));

            string s = TipText.Title(Loc.Pick($"Покращити до {ItemTypeNames.Roman(next)}", $"Upgrade to {ItemTypeNames.Roman(next)}"), UiTheme.Gold)
                + "\n" + Loc.Pick(
                    $"Ліміт людей: {hall.Cap} → {TownHall.CapForLevel(next)}  ·  HP: {GameBalance.TownHallHealth[hall.Level]} → {GameBalance.TownHallHealth[next]}\nРадіус зон: {curReach} → {nextReach} м",
                    $"Pop. cap: {hall.Cap} → {TownHall.CapForLevel(next)}  ·  HP: {GameBalance.TownHallHealth[hall.Level]} → {GameBalance.TownHallHealth[next]}\nZone radius: {curReach} → {nextReach} m");
            if (next == 2)
                s += "\n" + TipText.Good(Loc.Pick("Відкриває торгівлю (Ринок, зона торгівлі) та нові поселення.",
                                                  "Unlocks Trade (Market, Trade zone) and founding settlements."));
            else if (next == 4)
                s += "\n" + TipText.Good(Loc.Pick("Переводить будинки поселення в кам'яну епоху.",
                                                  "Upgrades settlement houses to stone."));

            string woodLine = Loc.Pick($"Дерево: {haveWood}/{wood}", $"Wood: {haveWood}/{wood}");
            string oreLine = Loc.Pick($"Руда {ItemTypeNames.Roman(tier)}+: {haveOre}/{ore}", $"Ore {ItemTypeNames.Roman(tier)}+: {haveOre}/{ore}");
            s += "\n" + (haveWood >= wood ? TipText.Good(woodLine) : TipText.Bad(woodLine))
               + "  ·  " + (haveOre >= ore ? TipText.Good(oreLine) : TipText.Bad(oreLine));
            return s;
        }

        private static string WallTip()
        {
            int level = Fortifications.Level;
            int dmgPct = Mathf.RoundToInt(Fortifications.DamageBonus * 100f);
            int rngPct = Mathf.RoundToInt(GameBalance.WallRangeBonus * 100f);
            int tierPct = Mathf.RoundToInt(GameBalance.WallHealthPerOreTier * 100f);
            return TipText.Title(Loc.Pick($"Укріплення стін {ItemTypeNames.Roman(level)}", $"Wall Fortifications {ItemTypeNames.Roman(level)}"), UiTheme.Gold)
                + "\n" + Loc.Pick(
                    $"Шкода бійців на стінах: +{dmgPct}%  ·  дальність стріл і заклять: +{rngPct}%.\nМіцність кожного сегмента: +{tierPct}% за ранг руди, з якої він збудований.",
                    $"Damage from walls: +{dmgPct}%  ·  bow & spell range: +{rngPct}%.\nSegment HP: +{tierPct}% per tier of ore used to build it.")
                + "\n" + TipText.Dim(Loc.Pick(
                    $"Пробити стіну напряму можуть вороги із силою {GameBalance.WallBreachStrength:0}+ (слабші лізуть драбинами). Покращення діє на всі стіни одразу.",
                    $"Only enemies with {GameBalance.WallBreachStrength:0}+ strength breach walls directly (weaker ones climb ladders). Upgrades apply to all walls."));
        }

        private static string WallUpgradeTip()
        {
            int level = Fortifications.Level;
            if (level >= Fortifications.MaxLevel) return "";
            int next = level + 1;
            Fortifications.UpgradeCost(next, out int wood, out int ore, out int tier);
            ResourceManager rm = ResourceManager.Instance;
            int haveWood = rm != null ? rm.WoodCount : 0;
            int haveOre = rm != null ? rm.GetOreCountAtLeast(tier) : 0;
            int curPct = Mathf.RoundToInt(GameBalance.WallLevelDamageBonus[level] * 100f);
            int nextPct = Mathf.RoundToInt(GameBalance.WallLevelDamageBonus[next] * 100f);

            string woodLine = Loc.Pick($"Дерево: {haveWood}/{wood}", $"Wood: {haveWood}/{wood}");
            string oreLine = Loc.Pick($"Руда {ItemTypeNames.Roman(tier)}+: {haveOre}/{ore}", $"Ore {ItemTypeNames.Roman(tier)}+: {haveOre}/{ore}");
            return TipText.Title(Loc.Pick($"Покращити стіни до {ItemTypeNames.Roman(next)}", $"Upgrade Walls to {ItemTypeNames.Roman(next)}"), UiTheme.Gold)
                + "\n" + Loc.Pick($"Бонус шкоди зі стін: +{curPct}% → +{nextPct}% (для всіх сегментів).",
                                  $"Wall damage bonus: +{curPct}% → +{nextPct}% (for all segments).")
                + "\n" + (haveWood >= wood ? TipText.Good(woodLine) : TipText.Bad(woodLine))
                + "  ·  " + (haveOre >= ore ? TipText.Good(oreLine) : TipText.Bad(oreLine));
        }

        // ------------------------------------------------------------------ unit bars

        private void UpdateUnitBars(Camera cam)
        {
            RtsUnitCommander commander = GameContext.Commander;
            var selected = commander != null ? commander.SelectedUnits : null;
            int used = 0;
            if (cam != null && selected != null)
                for (int i = 0; i < selected.Count && used < 64; i++)
                {
                    RtsUnit u = selected[i];
                    HealthComponent hp = u != null ? u.GetComponent<HealthComponent>() : null;
                    if (hp == null || hp.MaxHealth <= 0) continue;
                    if (!OnScreen(cam, u.transform.position + Vector3.up * 2.3f, out Vector2 local, out _)) continue;
                    while (unitBars.Count <= used)
                    {
                        RectTransform bar = UiTheme.Rect(layer, "UnitBar", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(64f, 10f));
                        UiTheme.PanelImage(bar, UiTheme.SlotSprite);
                        RectTransform fill = UiTheme.Rect(bar, "Fill", new Vector2(0f, 0.5f), new Vector2(2f, 0f), new Vector2(60f, 6f));
                        UiTheme.PanelImage(fill, UiTheme.BarSprite, UiTheme.Good);
                        unitBars.Add((bar, fill));
                    }
                    var (b, fl) = unitBars[used++];
                    b.gameObject.SetActive(true);
                    b.anchoredPosition = local;
                    float frac = Mathf.Clamp01(hp.CurrentHealth / (float)hp.MaxHealth);
                    fl.sizeDelta = new Vector2(60f * frac, 6f);
                    fl.GetComponent<Image>().color = Color.Lerp(UiTheme.Bad, UiTheme.Good, frac);
                }
            HideUnitBars(used);
        }

        private void HideUnitBars(int from)
        {
            for (int i = from; i < unitBars.Count; i++) if (unitBars[i].bar.gameObject.activeSelf) unitBars[i].bar.gameObject.SetActive(false);
        }
    }
}
