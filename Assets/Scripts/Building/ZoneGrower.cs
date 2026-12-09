using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Resources;
using BattleOfAges.UI;
using BattleOfAges.Utils;
using BattleOfAges.World;

namespace BattleOfAges.Building
{
    /// <summary>
    /// Makes the marked zones grow (docs/GAME_DESIGN.md §10.1, §18.3, M5 step 4): as long as a zone holds fewer buildings
    /// than its size calls for and the stock pays, it sets out a building site on a free spot of the zone, nearest the
    /// hall first; workers do the rest (ConstructionSite). A few sites at a time, so the stock and the hands are not
    /// spread thin.
    /// </summary>
    public sealed class ZoneGrower : MonoBehaviour
    {
        private float clock;
        private readonly Dictionary<ZoneType, float> saidShort = new Dictionary<ZoneType, float>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (FindFirstObjectByType<ZoneGrower>() != null) return;
            var go = new GameObject("ZoneGrower");
            DontDestroyOnLoad(go);
            go.AddComponent<ZoneGrower>();
        }

        public static BuildingType BuildingOf(ZoneType zone)
        {
            switch (zone)
            {
                case ZoneType.Housing: return BuildingType.WorkerHouse;
                case ZoneType.Fields: return BuildingType.Field;
                case ZoneType.Forest: return BuildingType.Sawmill;
                case ZoneType.Crafts: return BuildingType.Workbench;
                case ZoneType.Mining: return BuildingType.Mine;
                default: return BuildingType.Market;
            }
        }

        /// <summary>Marked cells per building of the zone.</summary>
        public static int CellsPerBuilding(ZoneType zone)
        {
            switch (zone)
            {
                case ZoneType.Housing: return GameBalance.ZoneCellsHouse;
                case ZoneType.Fields: return GameBalance.ZoneCellsField;
                case ZoneType.Forest: return GameBalance.ZoneCellsSawmill;
                case ZoneType.Crafts: return GameBalance.ZoneCellsBench;
                case ZoneType.Mining: return GameBalance.ZoneCellsMine;
                default: return GameBalance.ZoneCellsMarket;
            }
        }

        /// <summary>How many buildings this many cells call for (the first as soon as a zone has a few).</summary>
        public static int Wanted(ZoneType zone, int cells) => Mathf.FloorToInt((cells + CellsPerBuilding(zone) - 1) / (float)CellsPerBuilding(zone));

        private void Update()
        {
            if (!WorldSettings.Bounded || !SaveLoad.SaveSystem.InGame) return;
            clock -= Time.deltaTime;
            if (clock > 0f) return;
            clock = 1.5f;
            Tick();
            Caravans.Tick();
        }

        /// <summary>Sets out what the zones and the stock allow now.</summary>
        public void Tick()
        {
            stalls.Clear();
            var halls = TownHall.All;
            if (halls.Count <= 1) { TickFor(halls.Count == 1 ? halls[0] : null); return; }
            foreach (TownHall hall in halls) TickFor(hall);
        }

        /// <summary>How a zone of a settlement stands: cells marked, buildings they call for, those there (sites among them), the sites.</summary>
        public static void Progress(ZoneType zone, TownHall hall, out int cells, out int wanted, out int have, out int sites)
        {
            cells = ZoneMap.CountFor(zone, hall);
            wanted = Wanted(zone, cells);
            have = sites = 0;
            BuildingType type = BuildingOf(zone);
            bool several = hall != null && TownHall.All.Count > 1;
            foreach (BuildingNode b in BuildingNode.Active)
            {
                if (b == null || b.Type != type || !StandsIn(b.transform.position, zone)) continue;
                if (several && TownHall.Nearest(b.transform.position) != hall) continue;
                have++;
                if (b.GetComponent<ConstructionSite>() != null) sites++;
            }
        }

        /// <summary>
        /// The order the zones are looked at in: the mines first, they bring the ore every other zone pays with (a tester's
        /// houses took the last ore, and the mining zone stood empty with nothing to send workers to).
        /// </summary>
        public static readonly ZoneType[] Order = { ZoneType.Mining, ZoneType.Housing, ZoneType.Fields, ZoneType.Forest, ZoneType.Crafts, ZoneType.Trade };

        /// <summary>Why a marked zone of a settlement sets out nothing now, and where to say it (the zone's cell nearest its hall).</summary>
        public struct Stall { public ZoneType Zone; public TownHall Hall; public Vector3 At; public string Why; }

        private static readonly List<Stall> stalls = new List<Stall>();
        /// <summary>The zones that want a building and set out none in the last look (the map shows why over each).</summary>
        public static IReadOnlyList<Stall> Stalls => stalls;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => stalls.Clear();

        /// <summary>A settlement's zones grow by its own stock and hands, a few sites at a time (null: the one there is, no hall yet).</summary>
        private void TickFor(TownHall hall)
        {
            ResourceManager rm = ResourceManager.Instance;
            if (rm == null) return;
            SettlementStock stock = hall != null ? hall.Stock : rm.Main;
            bool Ours(Vector3 p) => TownHall.All.Count <= 1 || TownHall.Nearest(p) == hall;
            int sites = 0;
            foreach (ConstructionSite s in ConstructionSite.All) if (s != null && StandsInAny(s.transform.position) && Ours(s.transform.position)) sites++;
            // The first mine's price, kept back from the other zones while the stock cannot pay it yet: without a mine no
            // ore comes in, and the houses would eat each piece picked up before the mine had its two
            int keepWood = 0, keepOre = 0;
            foreach (ZoneType zone in Order)
            {
                int cells = ZoneMap.CountFor(zone, hall);
                if (cells == 0) continue;
                BuildingType type = BuildingOf(zone);
                int have = 0;
                foreach (BuildingNode b in BuildingNode.Active)
                    if (b != null && b.Type == type && StandsIn(b.transform.position, zone) && Ours(b.transform.position)) have++;
                if (have >= Wanted(zone, cells)) continue;
                BuildingDefinition def = BuildingData.GetDefinition(type);
                if (sites >= GameBalance.ZoneSitesAtOnce)
                {
                    Stalled(zone, hall, Loc.Pick($"{ZoneMap.Name(zone)}: чекає, поки добудують {sites} ділянки", $"{ZoneMap.Name(zone)}: waits for the {sites} sites under way"));
                    continue;
                }
                if (!Affordable(def, stock, keepWood, keepOre) || (hall == null && TakesTheHallsShare(def, stock)))
                {
                    SayShort(zone, def);
                    Stalled(zone, hall, ShortText(zone, def, stock, keepWood, keepOre));
                    if (zone == ZoneType.Mining && have == 0 && HasRoomFor(zone, hall)) { keepWood += def.WoodCost; keepOre += def.OreCost; }
                    continue;
                }
                if (!TryFindSpot(zone, def, out Vector3 spot, hall))
                {
                    Stalled(zone, hall, Loc.Pick($"{ZoneMap.Name(zone)}: немає вільного місця на «{def.DisplayName}»", $"{ZoneMap.Name(zone)}: no free room for its next building"));
                    continue;
                }
                Pay(def, stock);
                GameObject building = BuildingPlacementSystem.CreateBuilding(type);
                if (building == null) continue;
                building.transform.SetPositionAndRotation(spot, Quaternion.Euler(0f, Mathf.Round(spot.x * 7f) % 4 * 90f, 0f));
                ConstructionSite.Begin(building, type);
                sites++;
            }
        }


        private static bool Affordable(BuildingDefinition def, SettlementStock rm, int keepWood = 0, int keepOre = 0)
        {
            return rm != null && (CentralEmpire.Active || (rm.WoodCount - keepWood >= def.WoodCost && rm.GetOreCountAtLeast(def.OreTierRequired) - keepOre >= def.OreCost));
        }

        private static void Stalled(ZoneType zone, TownHall hall, string why)
        {
            if (!NearestCell(zone, hall, out Vector3 at)) return;
            stalls.Add(new Stall { Zone = zone, Hall = hall, At = at, Why = why });
        }

        /// <summary>What a zone's next building lacks, and how to get it.</summary>
        private static string ShortText(ZoneType zone, BuildingDefinition def, SettlementStock rm, int keepWood, int keepOre)
        {
            int wood = rm != null ? Mathf.Max(0, def.WoodCost - (rm.WoodCount - keepWood)) : def.WoodCost;
            int ore = rm != null ? Mathf.Max(0, def.OreCost - (rm.GetOreCountAtLeast(def.OreTierRequired) - keepOre)) : def.OreCost;
            if (wood == 0 && ore == 0) // the first hall's price is kept back
                return Loc.Pick($"{ZoneMap.Name(zone)}: ресурси бережуться на ратушу", $"{ZoneMap.Name(zone)}: resources kept for the Town Hall");
            string uk = "", en = "";
            if (ore > 0) { uk = $"{ore} руди"; en = $"{ore} ore"; }
            if (wood > 0) { uk += (uk.Length > 0 ? " і " : "") + $"{wood} дерева"; en += (en.Length > 0 ? " and " : "") + $"{wood} wood"; }
            string how = ore > 0 ? Loc.Pick("робітників на «Камінці»", "workers to Pick up ore") : Loc.Pick("робітників на «Рубати»", "workers to Chop trees");
            return Loc.Pick($"{ZoneMap.Name(zone)}: на «{def.DisplayName}» бракує {uk} — пошліть {how}",
                            $"{ZoneMap.Name(zone)}: its next building lacks {en} — send {how}");
        }

        /// <summary>The middle of the zone's cell nearest the settlement's hall.</summary>
        private static bool NearestCell(ZoneType zone, TownHall hall, out Vector3 at)
        {
            TownHall home = hall != null ? hall : TownHall.Current;
            Vector3 from = home != null ? home.transform.position : Vector3.zero;
            bool several = hall != null && TownHall.All.Count > 1;
            float best = float.MaxValue;
            at = default;
            foreach (var pair in ZoneMap.Cells)
            {
                if (pair.Value != zone) continue;
                Vector3 c = ZoneMap.CenterOf(pair.Key);
                if (several && TownHall.Nearest(c) != hall) continue;
                float d = (c.x - from.x) * (c.x - from.x) + (c.z - from.z) * (c.z - from.z);
                if (d < best) { best = d; at = c; }
            }
            return best < float.MaxValue;
        }

        /// <summary>Before the first hall its price is kept back: without it no one is born, and the zones would eat the ore as it comes in.</summary>
        private static bool TakesTheHallsShare(BuildingDefinition def, SettlementStock rm)
        {
            if (rm == null || ConstructionSite.IsBuilding(BuildingType.TownHall)) return false;
            BuildingDefinition first = BuildingData.GetDefinition(BuildingType.TownHall);
            return rm.WoodCount - def.WoodCost < first.WoodCost || rm.GetOreCountAtLeast(first.OreTierRequired) - def.OreCost < first.OreCost;
        }

        private static void Pay(BuildingDefinition def, SettlementStock rm)
        {
            if (CentralEmpire.Active) return;
            if (def.WoodCost > 0) rm.ConsumeResource(ResourceType.Wood, def.WoodCost);
            if (def.OreCost > 0) rm.ConsumeOreAtLeast(def.OreTierRequired, def.OreCost);
        }

        private void SayShort(ZoneType zone, BuildingDefinition def)
        {
            if (saidShort.TryGetValue(zone, out float at) && Time.unscaledTime - at < 60f) return;
            saidShort[zone] = Time.unscaledTime;
            StrategyHud.Notify($"{ZoneMap.Name(zone)}: на «{def.DisplayName}» треба {def.WoodCost} дерева й {def.OreCost} руди");
        }

        /// <summary>
        /// How far apart a zone sets its own buildings: the side of the plot its cells give one (a little less, so the cells
        /// a zone was painted with still hold its count). Keeps a district spread over the ground it was given, not packed by the hall.
        /// </summary>
        public static float Spacing(ZoneType zone) => ZoneMap.CellSize * Mathf.Sqrt(CellsPerBuilding(zone)) * 0.9f;

        /// <summary>
        /// The free cell of the zone nearest the hall: no building's footprint there, no tree (a forest zone may stand among trees),
        /// and a plot's width from the zone's other buildings; if the zone's shape leaves no such cell, any free one.
        /// </summary>
        public static bool TryFindSpot(ZoneType zone, BuildingDefinition def, out Vector3 spot, TownHall hall = null)
        {
            return TryFindSpot(zone, def, out spot, hall, Spacing(zone)) || TryFindSpot(zone, def, out spot, hall, 0f);
        }

        private static bool TryFindSpot(ZoneType zone, BuildingDefinition def, out Vector3 spot, TownHall hall, float spacing)
        {
            TownHall homeHall = hall != null ? hall : TownHall.Current;
            bool several = hall != null && TownHall.All.Count > 1;
            Vector3 home = homeHall != null ? homeHall.transform.position : Vector3.zero;
            float best = float.MaxValue, reach = Mathf.Max(def.Size.x, def.Size.z) * 0.5f;
            spot = default;
            bool found = false;
            foreach (var pair in ZoneMap.Cells)
            {
                if (pair.Value != zone) continue;
                // Two places per cell: its middle, and the corner it shares with the cells above and to the right (the middle
                // of a 2 x 2 square: a field of 13 m or a market of 9 m only fits in such a square, not in one cell of 8 m)
                for (int k = 0; k < 2; k++)
                {
                    float o = k == 0 ? 0.5f : 1f;
                    Vector3 c = new Vector3((pair.Key.x + o) * ZoneMap.CellSize, 0f, (pair.Key.y + o) * ZoneMap.CellSize);
                    float d = (c - new Vector3(home.x, 0f, home.z)).sqrMagnitude;
                    if (d >= best) continue;
                    if (!FitsZone(c, def, zone, several ? hall : null)) continue;
                    c.y = InfiniteWorldManager.GetSampledTerrainHeight(c.x, c.z);
                    if (!Free(c, reach, zone) || (spacing > 0f && Crowded(c, def.Type, spacing))) continue;
                    best = d;
                    spot = c;
                    found = true;
                }
            }
            return found;
        }

        /// <summary>How much of a building's edge may hang over its cells (so one exactly a cell wide still fits one).</summary>
        private const float FootprintSlack = 0.25f;

        /// <summary>
        /// The cells a building's ground takes standing here (any quarter turn: the longer side both ways), as the first and
        /// last cell of a rectangle.
        /// </summary>
        public static void FootprintCells(Vector3 at, BuildingDefinition def, out Vector2Int first, out Vector2Int last)
        {
            float half = Mathf.Max(0.1f, Mathf.Max(def.Size.x, def.Size.z) * 0.5f - FootprintSlack);
            first = ZoneMap.CellOf(new Vector3(at.x - half, 0f, at.z - half));
            last = ZoneMap.CellOf(new Vector3(at.x + half, 0f, at.z + half));
        }

        /// <summary>
        /// Whether all the ground a building takes standing here is this zone's (and, with a hall, that settlement's): a field
        /// set in the middle of one cell spilled 2.5 m over each side of it, onto the land around.
        /// </summary>
        public static bool FitsZone(Vector3 at, BuildingDefinition def, ZoneType zone, TownHall hall = null)
        {
            FootprintCells(at, def, out Vector2Int first, out Vector2Int last);
            var cells = ZoneMap.Cells;
            for (int x = first.x; x <= last.x; x++)
                for (int y = first.y; y <= last.y; y++)
                {
                    var c = new Vector2Int(x, y);
                    if (!cells.TryGetValue(c, out ZoneType t) || t != zone) return false;
                    if (hall != null && TownHall.Nearest(ZoneMap.CenterOf(c)) != hall) return false;
                }
            return true;
        }

        /// <summary>The side of the square of cells one building of the zone needs: 2 for a field or a market, 1 for the rest.</summary>
        public static int SideInCells(ZoneType zone)
        {
            BuildingDefinition def = BuildingData.GetDefinition(BuildingOf(zone));
            float size = Mathf.Max(def.Size.x, def.Size.z) - FootprintSlack * 2f;
            return Mathf.Max(1, Mathf.CeilToInt(size / ZoneMap.CellSize - 0.001f));
        }

        /// <summary>Whether the zone's marked cells hold anywhere one of its buildings fits (buildings and trees not counted).</summary>
        public static bool HasRoomFor(ZoneType zone, TownHall hall = null)
        {
            BuildingDefinition def = BuildingData.GetDefinition(BuildingOf(zone));
            bool several = hall != null && TownHall.All.Count > 1;
            foreach (var pair in ZoneMap.Cells)
            {
                if (pair.Value != zone) continue;
                for (int k = 0; k < 2; k++)
                {
                    float o = k == 0 ? 0.5f : 1f;
                    var c = new Vector3((pair.Key.x + o) * ZoneMap.CellSize, 0f, (pair.Key.y + o) * ZoneMap.CellSize);
                    if (several && TownHall.Nearest(c) != hall) continue;
                    if (FitsZone(c, def, zone, several ? hall : null)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Whether a building standing here is in this zone: a field or a market stands on the corner between four cells, so
        /// a step aside each way is looked at as well (the cell of the corner itself could be one erased since).
        /// </summary>
        public static bool StandsIn(Vector3 p, ZoneType zone)
        {
            if (ZoneMap.At(p) == zone) return true;
            const float step = 1f;
            return ZoneMap.At(p + new Vector3(-step, 0f, -step)) == zone || ZoneMap.At(p + new Vector3(step, 0f, -step)) == zone
                || ZoneMap.At(p + new Vector3(-step, 0f, step)) == zone || ZoneMap.At(p + new Vector3(step, 0f, step)) == zone;
        }

        private static bool StandsInAny(Vector3 p)
        {
            foreach (ZoneType zone in ZoneMap.Types) if (StandsIn(p, zone)) return true;
            return false;
        }

        private static bool Crowded(Vector3 at, BuildingType type, float spacing)
        {
            foreach (BuildingNode b in BuildingNode.Active)
            {
                if (b == null || b.Type != type) continue;
                Vector3 off = b.transform.position - at; off.y = 0f;
                if (off.sqrMagnitude < spacing * spacing) return true;
            }
            return false;
        }

        private static bool Free(Vector3 at, float reach, ZoneType zone)
        {
            foreach (BuildingNode b in BuildingNode.Active)
            {
                if (b == null) continue;
                BuildingDefinition other = BuildingData.GetDefinition(b.Type);
                float apart = reach + Mathf.Max(other.Size.x, other.Size.z) * 0.5f + 1f;
                Vector3 off = b.transform.position - at; off.y = 0f;
                if (off.sqrMagnitude < apart * apart) return false;
            }
            foreach (StorageChestNode c in StorageChestNode.ActiveChests)
            {
                if (c == null) continue;
                Vector3 off = c.transform.position - at; off.y = 0f;
                if (off.sqrMagnitude < (reach + 2f) * (reach + 2f)) return false;
            }
            if (zone == ZoneType.Forest) return true;
            foreach (Collider col in Physics.OverlapSphere(at + Vector3.up, reach))
                if (col != null && col.GetComponentInParent<ResourceNodeTree>() != null) return false;
            return true;
        }
    }
}
