using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Building;
using BattleOfAges.Combat;

namespace BattleOfAges.World
{
    public enum ZoneType { None, Housing, Fields, Forest, Crafts, Mining, Trade }

    /// <summary>
    /// The zones the player marks on the map (docs/GAME_DESIGN.md §10.1, §18.3, M5 step 3): cells of 8 m, each of one
    /// type. Only on dry, not too steep land inside the settlement's reach (§5.3); trade from a hall II on (the first
    /// epoch has no market). Workers raise each zone's buildings by themselves (ZoneGrower). Kept in saves.
    /// </summary>
    public static class ZoneMap
    {
        public const float CellSize = 8f;
        /// <summary>No zone on ground steeper than this (rise per metre between a cell's corners).</summary>
        public const float MaxSlope = 0.35f;
        public static readonly ZoneType[] Types = { ZoneType.Housing, ZoneType.Fields, ZoneType.Forest, ZoneType.Crafts, ZoneType.Mining, ZoneType.Trade };

        private static readonly Dictionary<Vector2Int, ZoneType> cells = new Dictionary<Vector2Int, ZoneType>();
        private static readonly int[] counts = new int[Types.Length + 1];

        /// <summary>The zones changed (the overlay redraws, the grower looks again).</summary>
        public static event Action Changed;
        public static int Version { get; private set; }
        public static IReadOnlyDictionary<Vector2Int, ZoneType> Cells => cells;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Clear(); Changed = null; }

        public static void Clear()
        {
            cells.Clear();
            Array.Clear(counts, 0, counts.Length);
            Version++;
            Changed?.Invoke();
        }

        public static Vector2Int CellOf(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x / CellSize), Mathf.FloorToInt(p.z / CellSize));
        public static Vector3 CenterOf(Vector2Int c)
        {
            var p = new Vector3((c.x + 0.5f) * CellSize, 0f, (c.y + 0.5f) * CellSize);
            p.y = InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z);
            return p;
        }

        public static ZoneType At(Vector3 p) => cells.TryGetValue(CellOf(p), out ZoneType t) ? t : ZoneType.None;

        private static readonly Dictionary<Vector2Int, ZoneType> foreign = new Dictionary<Vector2Int, ZoneType>();

        /// <summary>Another player's marked cells: nothing grows here for them, but the land is cleared alike, or a tree would stand on one machine and not the other.</summary>
        public static int ForeignCount => foreign.Count;
        public static ZoneType ForeignAt(Vector3 p) => foreign.TryGetValue(CellOf(p), out ZoneType t) ? t : ZoneType.None;

        public static IReadOnlyDictionary<Vector2Int, ZoneType> ForeignCells => foreign;
        public static void ClearForeign() => foreign.Clear();

        public static void SetForeign(Vector2Int cell, ZoneType type)
        {
            if (type == ZoneType.None) foreign.Remove(cell);
            else
            {
                foreign[cell] = type;
                if (type != ZoneType.Forest) SaveLoad.WorldPersistence.ClearLiveTreesInCell(cell);
            }
        }
        public static int Count(ZoneType type) => counts[(int)type];

        /// <summary>Cells of this type in a settlement (the nearest hall's); null or a single hall: all of them.</summary>
        public static int CountFor(ZoneType type, TownHall hall)
        {
            if (hall == null || TownHall.All.Count <= 1) return Count(type);
            int n = 0;
            foreach (var pair in cells) if (pair.Value == type && TownHall.Nearest(CenterOf(pair.Key)) == hall) n++;
            return n;
        }

        /// <summary>How far from its hall a settlement marks zones (§5.3 without the population term: R = 300 m, more with each epoch).</summary>
        public static float Reach() => Reach(TownHall.Current);

        public static float Reach(TownHall hall)
        {
            int level = hall != null ? hall.Level : 1;
            return GameBalance.ZoneReachBase * (1f + 0.6f * (level - 1));
        }

        /// <summary>Why a cell cannot be of this type, or null if it can.</summary>
        public static string Forbidden(Vector2Int c, ZoneType type)
        {
            Vector3 p = CenterOf(c);
            TownHall hall = TownHall.Nearest(p);
            if (type == ZoneType.Trade && (hall == null || hall.Level < 2)) return UI.Loc.Pick("Торгівля — від ратуші II", "Trade requires Town Hall II");
            if (!WorldSettings.Inside(p, CellSize)) return UI.Loc.Pick("Тут край світу", "Edge of the world");
            Vector3 flat = p - (hall != null ? hall.transform.position : Vector3.zero); flat.y = 0f;
            if (flat.magnitude > Reach(hall)) return UI.Loc.Pick("Надто далеко від поселення: покращте ратушу", "Too far from settlement: upgrade Town Hall");
            if (Lakes.InWater(p.x, p.z, CellSize * 0.5f)) return UI.Loc.Pick("На воді не можна", "Cannot build on water");
            float half = CellSize * 0.5f;
            float rise = Mathf.Max(
                Mathf.Abs(InfiniteWorldManager.GetSampledTerrainHeight(p.x + half, p.z) - InfiniteWorldManager.GetSampledTerrainHeight(p.x - half, p.z)),
                Mathf.Abs(InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z + half) - InfiniteWorldManager.GetSampledTerrainHeight(p.x, p.z - half))) / CellSize;
            return rise > MaxSlope ? UI.Loc.Pick("Надто круто", "Too steep") : null;
        }

        /// <summary>Sets a cell without the checks (a save, tests); None clears it.</summary>
        public static void SetRaw(Vector2Int c, ZoneType type)
        {
            if (cells.TryGetValue(c, out ZoneType was)) { counts[(int)was]--; cells.Remove(c); }
            if (type != ZoneType.None) { cells[c] = type; counts[(int)type]++; }
            Version++;
        }

        /// <summary>Marks the cells within a brush round a point; returns how many changed, and why any was refused.</summary>
        public static int Paint(Vector3 at, float radius, ZoneType type, out string refused)
        {
            refused = null;
            int changed = 0, r = Mathf.CeilToInt(radius / CellSize);
            Vector2Int mid = CellOf(at);
            for (int dz = -r; dz <= r; dz++)
                for (int dx = -r; dx <= r; dx++)
                {
                    var c = new Vector2Int(mid.x + dx, mid.y + dz);
                    Vector3 p = new Vector3((c.x + 0.5f) * CellSize, at.y, (c.y + 0.5f) * CellSize);
                    if ((p - at).sqrMagnitude > radius * radius) continue;
                    if (cells.TryGetValue(c, out ZoneType was) && was == type) continue;
                    string why = Forbidden(c, type);
                    if (why != null) { refused = why; continue; }
                    SetRaw(c, type);
                    changed++;
                }
            if (changed > 0) Changed?.Invoke();
            return changed;
        }

        /// <summary>The cells within a brush round a point (into the list given).</summary>
        public static void CellsIn(Vector3 at, float radius, List<Vector2Int> into)
        {
            into.Clear();
            int r = Mathf.CeilToInt(radius / CellSize);
            Vector2Int mid = CellOf(at);
            for (int dz = -r; dz <= r; dz++)
                for (int dx = -r; dx <= r; dx++)
                {
                    var c = new Vector2Int(mid.x + dx, mid.y + dz);
                    Vector3 p = new Vector3((c.x + 0.5f) * CellSize, at.y, (c.y + 0.5f) * CellSize);
                    if ((p - at).sqrMagnitude <= radius * radius) into.Add(c);
                }
        }

        /// <summary>
        /// The square brush (ZonePainter): size x size cells round a point - 1: the cell under it; 3: that cell and the ring
        /// round it; 2: the four cells round the cell corner nearest to it. Into the list given.
        /// </summary>
        public static void SquareCells(Vector3 at, int size, List<Vector2Int> into)
        {
            into.Clear();
            Vector2Int start = SquareStart(at, size);
            for (int dz = 0; dz < size; dz++)
                for (int dx = 0; dx < size; dx++)
                    into.Add(new Vector2Int(start.x + dx, start.y + dz));
        }

        /// <summary>The lower corner cell of the square brush round a point.</summary>
        public static Vector2Int SquareStart(Vector3 at, int size)
        {
            size = Mathf.Max(1, size);
            return new Vector2Int(Mathf.FloorToInt(at.x / CellSize - size * 0.5f + 0.5f), Mathf.FloorToInt(at.z / CellSize - size * 0.5f + 0.5f));
        }

        private static readonly List<Vector2Int> square = new List<Vector2Int>(9);

        /// <summary>Marks the square brush's cells with this zone (as Paint); returns how many changed.</summary>
        public static int PaintSquare(Vector3 at, int size, ZoneType type, out string refused)
        {
            refused = null;
            int changed = 0;
            SquareCells(at, size, square);
            foreach (Vector2Int c in square)
            {
                if (cells.TryGetValue(c, out ZoneType was) && was == type) continue;
                string why = Forbidden(c, type);
                if (why != null) { refused = why; continue; }
                SetRaw(c, type);
                changed++;
            }
            if (changed > 0) Changed?.Invoke();
            return changed;
        }

        /// <summary>Clears the square brush's cells; returns how many.</summary>
        public static int EraseSquare(Vector3 at, int size)
        {
            int changed = 0;
            SquareCells(at, size, square);
            foreach (Vector2Int c in square)
            {
                if (!cells.ContainsKey(c)) continue;
                SetRaw(c, ZoneType.None);
                changed++;
            }
            if (changed > 0) Changed?.Invoke();
            return changed;
        }

        /// <summary>Clears the cells within a brush; returns how many.</summary>
        public static int Erase(Vector3 at, float radius)
        {
            int changed = 0, r = Mathf.CeilToInt(radius / CellSize);
            Vector2Int mid = CellOf(at);
            for (int dz = -r; dz <= r; dz++)
                for (int dx = -r; dx <= r; dx++)
                {
                    var c = new Vector2Int(mid.x + dx, mid.y + dz);
                    Vector3 p = new Vector3((c.x + 0.5f) * CellSize, at.y, (c.y + 0.5f) * CellSize);
                    if ((p - at).sqrMagnitude > radius * radius || !cells.ContainsKey(c)) continue;
                    SetRaw(c, ZoneType.None);
                    changed++;
                }
            if (changed > 0) Changed?.Invoke();
            return changed;
        }

        public static string Name(ZoneType t)
        {
            switch (t)
            {
                case ZoneType.Housing: return UI.Loc.Pick("Житло", "Housing");
                case ZoneType.Fields: return UI.Loc.Pick("Поля", "Fields");
                case ZoneType.Forest: return UI.Loc.Pick("Ліс", "Forest");
                case ZoneType.Crafts: return UI.Loc.Pick("Ремесла", "Crafts");
                case ZoneType.Mining: return UI.Loc.Pick("Рудня", "Mining");
                case ZoneType.Trade: return UI.Loc.Pick("Торгівля", "Trade");
                default: return "—";
            }
        }

        public static string Description(ZoneType t)
        {
            if (UI.Loc.En)
            {
                switch (t)
                {
                    case ZoneType.Housing: return "Houses: each speeds up population growth";
                    case ZoneType.Fields: return "Fields and farmers: food";
                    case ZoneType.Forest: return "Sawmills: wood, more in dense forest. Chopped trees regrow here";
                    case ZoneType.Crafts: return "Workbenches: weapons, armor, smelting. Crafters melt ore up for the next Town Hall level, then make goods when stock allows";
                    case ZoneType.Mining: return "Mines: ore, richer on mineral veins";
                    case ZoneType.Trade: return "Market: trade resources (requires Town Hall II)";
                    default: return "";
                }
            }
            switch (t)
            {
                case ZoneType.Housing: return "Хати: кожна прискорює приріст населення";
                case ZoneType.Fields: return "Поля й селяни на них: їжа";
                case ZoneType.Forest: return "Лісопилки: дерево, більше в густому лісі. Зрубані дерева тут відростають";
                case ZoneType.Crafts: return "Верстаки: зброя, броня, переплавка. Майстри самі переплавляють руду для наступного рівня ратуші, потім роблять речі, коли на складі є запас";
                case ZoneType.Mining: return "Шахти: руда, багатша на жилах";
                case ZoneType.Trade: return "Ринок: обмін ресурсів (від ратуші II)";
                default: return "";
            }
        }

        public static Color Colour(ZoneType t)
        {
            switch (t)
            {
                case ZoneType.Housing: return new Color(0.95f, 0.75f, 0.3f);
                case ZoneType.Fields: return new Color(0.85f, 0.9f, 0.25f);
                case ZoneType.Forest: return new Color(0.2f, 0.75f, 0.3f);
                case ZoneType.Crafts: return new Color(0.9f, 0.45f, 0.2f);
                case ZoneType.Mining: return new Color(0.55f, 0.6f, 0.7f);
                case ZoneType.Trade: return new Color(0.75f, 0.4f, 0.9f);
                default: return Color.clear;
            }
        }

        /// <summary>The zones for a save: packed cells.</summary>
        public static List<int> Save()
        {
            var list = new List<int>(cells.Count * 3);
            foreach (var pair in cells) { list.Add(pair.Key.x); list.Add(pair.Key.y); list.Add((int)pair.Value); }
            return list;
        }

        public static void Load(List<int> saved)
        {
            cells.Clear();
            Array.Clear(counts, 0, counts.Length);
            if (saved != null)
                for (int i = 0; i + 2 < saved.Count; i += 3)
                {
                    var c = new Vector2Int(saved[i], saved[i + 1]);
                    cells[c] = (ZoneType)saved[i + 2];
                    counts[saved[i + 2]]++;
                }
            Version++;
            Changed?.Invoke();
        }
    }
}
