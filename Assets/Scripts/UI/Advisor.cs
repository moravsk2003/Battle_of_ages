using System;
using UnityEngine;
using UnityEngine.UI;
using BattleOfAges.Building;
using BattleOfAges.Crafting;
using BattleOfAges.InputSystem;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using TMPro;

namespace BattleOfAges.UI
{
    /// <summary>
    /// "First steps" (docs/GAME_DESIGN.md §21, stage 1.8): the next goal of the opening in the corner — what to do and
    /// how (keys) — with how many are done. Goals already met are skipped; the × hides it (settings bring it back).
    /// </summary>
    public sealed class Advisor : MonoBehaviour
    {
        private const string HiddenKey = "Settings_AdvisorHidden";
        private const float PanelWidth = 400f, MarginX = 16f, TextWidth = PanelWidth - MarginX * 2f;
        private const float TitleTop = 36f, TitleGap = 6f, BottomPad = 16f, MinHeight = 136f;

        public static bool Hidden
        {
            get => PlayerPrefs.GetInt(HiddenKey, 0) == 1;
            set { PlayerPrefs.SetInt(HiddenKey, value ? 1 : 0); if (instance != null) instance.Refresh(); }
        }

        private static Advisor instance;
        private RectTransform panel, titleRect, hintRect;
        private TMP_Text title, hint, count;
        private string shownTitle, shownHint;
        private float timer;

        private static string K(KeyAction a) => TipText.Key(HudTips.Key(a));
        /// <summary>"M (мапа) → B (будівництво) →": where every building starts.</summary>
        private static string ToBuild() => $"{K(KeyAction.ToggleGameMode)} {Loc.Pick("мапа", "map")} → {K(KeyAction.BuildMenu)} {Loc.Pick("будівництво", "build")} →";
        private static bool Has(BuildingType t) { foreach (BuildingNode b in BuildingNode.Active) if (b != null && b.Type == t) return true; return false; }

        /// <summary>The goals in order: (what to do, how, done?).</summary>
        public static (string goal, Func<string> how, Func<bool> done)[] Goals => World.WorldSettings.Bounded ? (Loc.En ? CampaignGoalsEn : CampaignGoals) : (Loc.En ? FixedGoalsEn : FixedGoals);

        /// <summary>A campaign: most buildings grow from marked zones (M5).</summary>
        private static string ToZones() => $"{K(KeyAction.ToggleGameMode)} {Loc.Pick("мапа", "map")} → {Loc.Pick("«Будівництво» угорі:", "\"Build\" at top:")}";

        private static readonly (string goal, Func<string> how, Func<bool> done)[] CampaignGoalsEn =
        {
            ("Build a Storage Chest", () => $"{ToBuild()} \"Storage Chest\", LMB to place. Auto workers build it themselves and haul wood and ore into it.", () => StorageChestNode.ActiveChests.Count > 0),
            ("Gather 20 Wood", () => $"Yourself: {K(KeyAction.ChopTree)} near a tree. Or on the map: select workers and RMB a tree.", () => ResourceManager.Instance != null && ResourceManager.Instance.WoodCount >= 20),
            ("Mark a Mining Zone", () => $"{ToZones()} \"Mining\", drag LMB to paint. Workers build a mine and work there when ore is needed; RMB it for permanent miners, or set haulers to Haul / Auto.", () => MineNode.ActiveMines.Count > 0),
            ("Mark Farm Fields", () => $"{ToZones()} \"Fields\". Food is consumed daily; when low, free villagers farm automatically. Or select workers and RMB a field.", () => Has(BuildingType.Field)),
            ("Craft Your First Item", () => $"Workbench: on the map, select a worker and RMB the workbench; LMB it to open, pick a recipe → \"Craft\". Add benches via the \"Crafts\" zone.", () => Armory.Instance.Items.Count > 0),
            ("Equip a Worker", () => $"On the map, select workers, {K(KeyAction.Equipment)} for Equipment: click a weapon or armor piece in the armory to issue one to each. Knight & General ranks come from combat.", () => ArmedVillager()),
            ("Build a Town Hall", () => $"{ToBuild()} \"Town Hall\": population only grows once you have one. Its level sets the cap; houses speed growth.", () => TownHall.Current != null),
            ("Mark a Housing Zone", () => $"{ToZones()} \"Housing\". Each house speeds up population growth.", () => Has(BuildingType.WorkerHouse)),
            ("Upgrade Town Hall to II", () => $"On the map, hover the Town Hall → \"Upgrade\". Requires {Combat.GameBalance.TownHallWood[2]} wood and {Combat.GameBalance.TownHallOre[2]} ore I+: found in mines or smelted at the workbench (10 → 1).", () => TownHall.Current != null && TownHall.Current.Level >= 2),
            ("Build Walls with a Gate", () => $"{ToBuild()} \"Wall\" and \"Gate\". Select workers and RMB a wall to post guards; {K(KeyAction.Alarm)} sounds the alarm.", () => Has(BuildingType.WallGate)),
        };

        private static readonly (string goal, Func<string> how, Func<bool> done)[] FixedGoalsEn =
        {
            ("Build a Storage Chest", () => $"{ToBuild()} \"Storage Chest\", LMB to place. Workers bring wood and ore into chests.", () => StorageChestNode.ActiveChests.Count > 0),
            ("Gather 20 Wood", () => $"Yourself: {K(KeyAction.ChopTree)} near a tree to chop, {K(KeyAction.InteractGather)} to pick branches. Or on the map: select workers and RMB a tree.", () => ResourceManager.Instance != null && ResourceManager.Instance.WoodCount >= 20),
            ("Build a Mine", () => $"{ToBuild()} \"Mine\". Select workers (LMB or box) and RMB the mine to work inside. Set others to \"Haul\" or \"Auto\" to haul ore to chests.", () => MineNode.ActiveMines.Count > 0),
            ("Build a Workbench", () => $"{ToBuild()} \"Workbench\". A worker crafts weapons and armor here for everyone.", () => WorkbenchNode.Instance != null),
            ("Craft Your First Item", () => $"On the map: select a worker, RMB the workbench to assign; LMB the workbench to open, pick a recipe → \"Craft\". (In first person: {K(KeyAction.InteractGather)} near it.)", () => Armory.Instance.Items.Count > 0),
            ("Equip a Worker", () => $"On the map, select workers, {K(KeyAction.Equipment)} for Equipment: click a sword or armor in the armory to issue one to each. Knight & General ranks come from combat.", () => ArmedVillager()),
            ("Build a Town Hall", () => $"{ToBuild()} \"Town Hall\". Raises population cap; new villagers spawn automatically.", () => TownHall.Current != null),
            ("Reach 10 Villagers", () => $"{ToBuild()} \"House\": each spawns a worker. Population keeps growing while under the cap.", () => TownHall.Population >= 10),
            ("Upgrade Town Hall to II", () => $"On the map ({K(KeyAction.ToggleGameMode)}), hover the Town Hall → \"Upgrade\". Requires {Combat.GameBalance.TownHallWood[2]} wood and {Combat.GameBalance.TownHallOre[2]} ore I+: found in mines or smelted at the workbench (10 → 1).", () => TownHall.Current != null && TownHall.Current.Level >= 2),
            ("Build Walls with a Gate", () => $"{ToBuild()} \"Wall\" and \"Gate\". Select workers and RMB a wall to post guards; {K(KeyAction.Alarm)} sounds the alarm.", () => Has(BuildingType.WallGate)),
        };

        private static readonly (string goal, Func<string> how, Func<bool> done)[] CampaignGoals =
        {
            ("Збудуйте скриню-склад", () => $"{ToBuild()} «Скриня-склад», ЛКМ — поставити. Робітники «Авто» самі її збудують; у скриню вони зносять дерево й руду.", () => StorageChestNode.ActiveChests.Count > 0),
            ("Назбирайте 20 деревини", () => $"Самі: {K(KeyAction.ChopTree)} біля дерева. Або на мапі: виділіть робітників і ПКМ по дереву.", () => ResourceManager.Instance != null && ResourceManager.Instance.WoodCount >= 20),
            ("Розмітьте рудню", () => $"{ToZones()} «Рудня», ЛКМ малює зону. Робітники зведуть шахту й самі підуть туди, коли бракуватиме руди; ПКМ по ній — шахтарі, які лишаться там, носії — наказ «Носій» або «Авто».", () => MineNode.ActiveMines.Count > 0),
            ("Розмітьте поля", () => $"{ToZones()} «Поля». Їжа витрачається щодня; коли її мало, вільні люди самі стають у поле. Або виділіть людей і ПКМ по полю: стоятимуть там, доки не пошлете деінде.", () => Has(BuildingType.Field)),
            ("Викуйте першу річ", () => $"Верстак: на мапі виділіть робітника, ПКМ по верстаку; ЛКМ по ньому — вікно, рецепт → «Виготовити». Ще верстаки — зона «Ремесла».", () => Armory.Instance.Items.Count > 0),
            ("Озбройте робітника", () => $"На мапі виділіть людей, {K(KeyAction.Equipment)} — спорядження: клік по мечу чи броні на складі дає по одній кожному. Вище за воїна (лицар, генерал) піднімають лише бої.", () => ArmedVillager()),
            ("Збудуйте ратушу", () => $"{ToBuild()} «Ратуша»: без неї населення не росте. Стелю задає її рівень, приріст прискорюють хати.", () => TownHall.Current != null),
            ("Розмітьте житло", () => $"{ToZones()} «Житло». Кожна хата прискорює приріст населення.", () => Has(BuildingType.WorkerHouse)),
            ("Покращте ратушу до II", () => $"На мапі наведіть на ратушу — кнопка «Покращити». Треба {Combat.GameBalance.TownHallWood[2]} дерева й {Combat.GameBalance.TownHallOre[2]} руди I+: з шахти зрідка або переплавкою на верстаці (10 → 1).", () => TownHall.Current != null && TownHall.Current.Level >= 2),
            ("Збудуйте стіну з воротами", () => $"{ToBuild()} «Стіна» і «Ворота». Виділені робітники ПКМ по стіні стають на пости; {K(KeyAction.Alarm)} — тривога, усі до зброї.", () => Has(BuildingType.WallGate)),
        };

        private static readonly (string goal, Func<string> how, Func<bool> done)[] FixedGoals =
        {
            ("Збудуйте скриню-склад", () => $"{ToBuild()} «Скриня», ЛКМ — поставити. У скриню робітники зносять дерево й руду.", () => StorageChestNode.ActiveChests.Count > 0),
            ("Назбирайте 20 деревини", () => $"Самі: {K(KeyAction.ChopTree)} біля дерева — рубати, {K(KeyAction.InteractGather)} — підняти гілку. Або на мапі: виділіть робітників і ПКМ по дереву.", () => ResourceManager.Instance != null && ResourceManager.Instance.WoodCount >= 20),
            ("Збудуйте шахту", () => $"{ToBuild()} «Шахта». Виділіть робітників (ЛКМ або рамкою) і ПКМ по шахті — копатимуть усередині. Носять руду в скриню інші: наказ «Носій» або «Авто».", () => MineNode.ActiveMines.Count > 0),
            ("Збудуйте верстак", () => $"{ToBuild()} «Верстак». На ньому робітник кує зброю й броню для всіх.", () => WorkbenchNode.Instance != null),
            ("Викуйте першу річ", () => $"На мапі: виділіть робітника, ПКМ по верстаку — він стане до роботи; ЛКМ по верстаку — вікно, рецепт → «Виготовити». (Від першої особи — {K(KeyAction.InteractGather)} біля верстака.)", () => Armory.Instance.Items.Count > 0),
            ("Озбройте робітника", () => $"На мапі виділіть людей, {K(KeyAction.Equipment)} — спорядження: клік по мечу чи броні на складі дає по одній кожному. Вище за воїна (лицар, генерал) піднімають лише бої.", () => ArmedVillager()),
            ("Збудуйте ратушу", () => $"{ToBuild()} «Ратуша». Вона піднімає межу населення; нові робітники народжуються самі.", () => TownHall.Current != null),
            ("Досягніть 10 жителів", () => $"{ToBuild()} «Будинок»: кожен дає ще одного робітника. Далі приріст іде сам, поки є місце.", () => TownHall.Population >= 10),
            ("Покращте ратушу до II", () => $"На мапі ({K(KeyAction.ToggleGameMode)}) наведіть на ратушу — кнопка «Покращити». Треба {Combat.GameBalance.TownHallWood[2]} дерева й {Combat.GameBalance.TownHallOre[2]} руди I+: з шахти зрідка або переплавкою на верстаці (10 → 1).", () => TownHall.Current != null && TownHall.Current.Level >= 2),
            ("Збудуйте стіну з воротами", () => $"{ToBuild()} «Стіна» і «Ворота». Виділені робітники ПКМ по стіні стають на пости; {K(KeyAction.Alarm)} — тривога, усі до зброї.", () => Has(BuildingType.WallGate)),
        };

        /// <summary>A villager (not a guard born armed) holds a sword, a bow or a staff.</summary>
        private static bool ArmedVillager()
        {
            foreach (NpcResourceGatherer w in WorkerRegistry.ActiveWorkers)
            {
                Equipment e = w != null ? w.GetComponent<Equipment>() : null;
                if (e == null) continue;
                Item held = e[EquipSlot.Weapon];
                if (!held.IsEmpty && !GearDispenser.IsTool(held.Type)) return true;
            }
            return false;
        }

        public static int DoneCount { get { int n = 0; foreach (var g in Goals) if (g.done()) n++; return n; } }

        /// <summary>The first goal not met yet, or -1 when all are.</summary>
        public static int Current
        {
            get
            {
                for (int i = 0; i < Goals.Length; i++) if (!Goals[i].done()) return i;
                return -1;
            }
        }

        public static Advisor Create(RectTransform hudRoot)
        {
            var go = new GameObject("Advisor", typeof(RectTransform));
            go.transform.SetParent(hudRoot, false);
            Advisor a = go.AddComponent<Advisor>();
            a.Build((RectTransform)go.transform);
            instance = a;
            return a;
        }

        private void Build(RectTransform root)
        {
            // The component lives on a full-screen holder so it keeps running while the panel is hidden
            root.anchorMin = Vector2.zero; root.anchorMax = Vector2.one; root.offsetMin = root.offsetMax = Vector2.zero;
            panel = UiTheme.Rect(root, "Panel", new Vector2(1f, 1f), new Vector2(-18f, -250f), new Vector2(PanelWidth, MinHeight));
            UiTheme.PanelImage(panel);
            RectTransform head = UiTheme.Rect(panel, "Head", new Vector2(0f, 1f), new Vector2(MarginX, -8f), new Vector2(240f, 24f));
            UiTheme.Label(head, "Text", "Порада", 16, TextAnchor.MiddleLeft, UiTheme.InkDim, FontStyle.Bold);
            RectTransform cnt = UiTheme.Rect(panel, "Count", new Vector2(1f, 1f), new Vector2(-46f, -8f), new Vector2(80f, 24f));
            count = UiTheme.Label(cnt, "Text", "", 16, TextAnchor.MiddleRight, UiTheme.InkDim);
            LocText.Detach(count);
            titleRect = UiTheme.Rect(panel, "Goal", new Vector2(0f, 1f), new Vector2(MarginX, -TitleTop), new Vector2(TextWidth, 30f));
            title = UiTheme.Label(titleRect, "Text", "", 22, TextAnchor.UpperLeft, UiTheme.Gold, FontStyle.Bold);
            title.textWrappingMode = TextWrappingModes.Normal;
            LocText.Detach(title);
            hintRect = UiTheme.Rect(panel, "How", new Vector2(0f, 1f), new Vector2(MarginX, -(TitleTop + 30f + TitleGap)), new Vector2(TextWidth, 96f));
            hint = UiTheme.Label(hintRect, "Text", "", 18, TextAnchor.UpperLeft, UiTheme.Ink);
            hint.textWrappingMode = TextWrappingModes.Normal;
            hint.richText = true;
            LocText.Detach(hint);
            Button close = UiTheme.TextButton(panel, "Close", "×", new Vector2(1f, 1f), new Vector2(-6f, -6f), new Vector2(30f, 28f), () => Hidden = true, 20);
            Tooltip.Set(close.gameObject, "Сховати поради" + "\n" + TipText.Dim("Повернути — у налаштуваннях"));
            Refresh();
        }

        private void Update()
        {
            timer -= Time.unscaledDeltaTime;
            if (timer > 0f) return;
            timer = 0.5f;
            Refresh();
        }

        private int shownIndex = -1;
        private float bornAt;

        private void OnEnable() => Loc.Changed += Refresh;
        private void OnDisable() => Loc.Changed -= Refresh;
        private void Start() => bornAt = Time.unscaledTime;

        private void Refresh()
        {
            int i = Current;
            bool show = !Hidden && i >= 0;
            if (panel.gameObject.activeSelf != show) panel.gameObject.SetActive(show);
            if (!show) return;
            count.text = $"{DoneCount} / {Goals.Length}";
            // (not in the first seconds: a scene or a save fills in and several goals tick at once)
            if (shownIndex >= 0 && i > shownIndex && Time.unscaledTime - bornAt > 4f) { StrategyHud.Notify("Ціль виконано!"); UiSound.Play(UiSound.Kind.Success); }
            shownIndex = i;
            string goal = Goals[i].goal, how = Goals[i].how();
            if (goal == shownTitle && how == shownHint) return;
            shownTitle = goal;
            shownHint = how;
            title.text = goal;
            hint.text = how;
            FitHeight();
        }

        /// <summary>Grows or shrinks the panel to hold the title and the hint with a clear rim around both.</summary>
        private void FitHeight()
        {
            float titleH = Mathf.Max(28f, Mathf.Ceil(title.GetPreferredValues(shownTitle, TextWidth, 2000f).y));
            titleRect.anchoredPosition = new Vector2(MarginX, -TitleTop);
            titleRect.sizeDelta = new Vector2(TextWidth, titleH);
            float hintTop = TitleTop + titleH + TitleGap;
            float hintH = Mathf.Ceil(hint.GetPreferredValues(shownHint, TextWidth, 2000f).y) + 2f;
            hintRect.anchoredPosition = new Vector2(MarginX, -hintTop);
            hintRect.sizeDelta = new Vector2(TextWidth, hintH);
            panel.sizeDelta = new Vector2(PanelWidth, Mathf.Max(MinHeight, hintTop + hintH + BottomPad));
        }
    }
}
