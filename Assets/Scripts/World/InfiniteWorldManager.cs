using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.RTS;
using BattleOfAges.Player;
using BattleOfAges.Managers;

namespace BattleOfAges.World
{
    public enum BiomeType
    {
        Steppe,      // Степ / Зелений Луг
        PineForest,  // Хвойний Ліс
        Desert,      // Пустеля / Скелястий Степ
        SnowyPeaks   // Сніжні Гори
    }

    [DisallowMultipleComponent]
    public class InfiniteWorldManager : MonoBehaviour
    {
        public static InfiniteWorldManager Instance { get; private set; }

        [Header("Infinite Generation Settings")]
        [SerializeField] private float chunkSize = 64f;
        [SerializeField] private int chunkResolution = 32;
        [SerializeField] private int renderDistanceRadius = 3; // 7x7 active chunks around player/camera

        [Tooltip("Main-thread time per frame spent building streamed chunks, in ms (the ground of chunks next to the viewer is built at once regardless)")]
        [SerializeField] private float streamingBudgetMs = 3f;

        [Header("Target Tracking")]
        [SerializeField] private Transform viewerTarget;

        private readonly Dictionary<Vector2Int, ProceduralBiomeChunk> activeChunks = new Dictionary<Vector2Int, ProceduralBiomeChunk>();
        private readonly HashSet<Vector2Int> requiredChunksBuffer = new HashSet<Vector2Int>();
        private readonly List<Vector2Int> chunksToRemoveBuffer = new List<Vector2Int>();
        private readonly List<ProceduralBiomeChunk> pendingChunks = new List<ProceduralBiomeChunk>(); // generation steps left
        private bool swapPending; // out-of-range chunks and the far terrain wait until every required chunk has ground

        private Vector2Int currentViewerChunk = new Vector2Int(99999, 99999);
        private Material steppeMat, forestMat, desertMat, snowMat;

        public float ChunkSize => chunkSize;
        public int ChunkResolution => chunkResolution;

        private GameObject steppeTerrainRef;
        private FarTerrainRenderer farTerrain;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            EnsurePoolManager();
            CreateBiomeMaterials();
            CreateFarTerrain();
        }

        private void EnsurePoolManager()
        {
            if (EnvironmentPoolManager.Instance == null && FindFirstObjectByType<EnvironmentPoolManager>() == null)
            {
                GameObject poolObj = new GameObject("EnvironmentPoolManager");
                poolObj.transform.SetParent(transform);
                poolObj.AddComponent<EnvironmentPoolManager>();
            }
        }

        private GameObject FindBaseTerrain()
        {
            GroundSurface gs = GroundSurface.Base;
            if (gs != null) return gs.gameObject;
            GameObject found = GameObject.Find(WorldSettings.BaseGroundName);
            if (found != null)
            {
                GroundSurface marker = found.GetComponent<GroundSurface>() ?? found.AddComponent<GroundSurface>();
                marker.IsBaseGround = true;
            }
            return found;
        }

        private void Start()
        {
            steppeTerrainRef = FindBaseTerrain();
            if (steppeTerrainRef != null && steppeTerrainRef.TryGetComponent(out MeshRenderer baseGround)) GroundTextures.Apply(baseGround.sharedMaterial); // (the scene's own material)
            FindViewerTarget();
            if (viewerTarget != null) currentViewerChunk = GetChunkCoordFromWorldPos(viewerTarget.position); // not the (99999, 99999) placeholder
            UpdateChunksAroundViewer();
            StreamChunks(unbounded: true); // the first view is built while the scene loads
        }

        public void FindViewerTarget()
        {
            if (viewerTarget == null)
            {
                GameObject player = Managers.GameContext.Player;
                if (player != null) viewerTarget = player.transform;
                else if (Camera.main != null) viewerTarget = Camera.main.transform;
            }
        }

        /// <summary>Builds the chunks around the viewer immediately and releases old ones (e.g. after teleporting a guest to its start site).</summary>
        public void RefreshAroundViewerNow()
        {
            FindViewerTarget();
            if (viewerTarget == null) return;
            currentViewerChunk = GetChunkCoordFromWorldPos(viewerTarget.position);
            settlementsKey = SettlementsKey();
            UpdateChunksAroundViewer();
            StreamChunks(unbounded: true);
        }

        private void Update()
        {
            if (viewerTarget == null)
            {
                FindViewerTarget();
                if (viewerTarget == null) return;
            }

            Vector2Int newChunkPos = GetChunkCoordFromWorldPos(viewerTarget.position);
            int settlements = SettlementsKey();
            if (newChunkPos != currentViewerChunk || settlements != settlementsKey)
            {
                currentViewerChunk = newChunkPos;
                settlementsKey = settlements;
                UpdateChunksAroundViewer();
            }
            StreamChunks(unbounded: false);
        }

        private int settlementsKey;

        /// <summary>Changes when a campaign's settlements do (the fixed world streams round the viewer alone).</summary>
        private int SettlementsKey()
        {
            if (!WorldSettings.Bounded) return 0;
            int key = 17;
            foreach (Building.TownHall hall in Building.TownHall.All)
            {
                Vector2Int c = GetChunkCoordFromWorldPos(hall.transform.position);
                key = key * 31 + c.x * 73856093 + c.y * 19349663;
            }
            return key;
        }

        private int RingOf(Vector2Int coord) => Mathf.Max(Mathf.Abs(coord.x - currentViewerChunk.x), Mathf.Abs(coord.y - currentViewerChunk.y));

        /// <summary>
        /// Runs chunk generation steps until this frame's budget is spent: ground first (nearest chunk first), then trees,
        /// pebbles, animals and camps, nearest first. Ground next to the viewer is built regardless of the budget (after a
        /// teleport or load there would be none). Once every required chunk has ground, the out-of-range chunks go back
        /// to the pool and the far terrain moves its hole, so no gap opens at the edge while chunks stream.
        /// </summary>
        private void StreamChunks(bool unbounded)
        {
            if (pendingChunks.Count == 0 && !swapPending) return;
            var timer = System.Diagnostics.Stopwatch.StartNew();

            while (pendingChunks.Count > 0)
            {
                int best = 0, bestKey = int.MaxValue;
                for (int i = 0; i < pendingChunks.Count; i++)
                {
                    ProceduralBiomeChunk c = pendingChunks[i];
                    int key = (c.HasTerrain ? 1000 : 0) + RingOf(c.ChunkCoord);
                    if (key < bestKey) { bestKey = key; best = i; }
                }
                ProceduralBiomeChunk chunk = pendingChunks[best];
                bool urgent = !chunk.HasTerrain && RingOf(chunk.ChunkCoord) <= 1;
                if (!unbounded && !urgent && timer.Elapsed.TotalMilliseconds >= streamingBudgetMs) break;
                if (chunk == null || !chunk.Step()) pendingChunks.RemoveAt(best);
            }

            if (swapPending)
            {
                bool groundReady = true;
                for (int i = 0; i < pendingChunks.Count; i++)
                    if (pendingChunks[i] != null && !pendingChunks[i].HasTerrain) { groundReady = false; break; }
                if (groundReady)
                {
                    swapPending = false;
                    RemoveChunks(onlyWithoutGround: false);
                    if (farTerrain != null) farTerrain.Rebuild(currentViewerChunk, chunkSize, renderDistanceRadius);
                }
            }
        }

        /// <summary>Returns the chunks outside the required set to the pool (onlyWithoutGround: those not built yet, which show nothing).</summary>
        private void RemoveChunks(bool onlyWithoutGround)
        {
            chunksToRemoveBuffer.Clear();
            foreach (var kvp in activeChunks)
            {
                if (requiredChunksBuffer.Contains(kvp.Key)) continue;
                if (onlyWithoutGround && kvp.Value != null && kvp.Value.HasTerrain) continue;
                chunksToRemoveBuffer.Add(kvp.Key);
            }

            EnvironmentPoolManager pool = EnvironmentPoolManager.Instance;
            for (int i = 0; i < chunksToRemoveBuffer.Count; i++)
            {
                Vector2Int coord = chunksToRemoveBuffer[i];
                if (!activeChunks.TryGetValue(coord, out ProceduralBiomeChunk chunk)) continue;
                activeChunks.Remove(coord);
                pendingChunks.Remove(chunk);
                if (chunk == null) continue;
                if (pool != null) pool.ReturnChunk(chunk);
                else Destroy(chunk.gameObject);
            }
        }

        public Vector2Int GetChunkCoordFromWorldPos(Vector3 worldPos)
        {
            int x = Mathf.FloorToInt((worldPos.x + chunkSize * 0.5f) / chunkSize);
            int z = Mathf.FloorToInt((worldPos.z + chunkSize * 0.5f) / chunkSize);
            return new Vector2Int(x, z);
        }

        public bool IsBaseZoneChunk(Vector2Int coord)
        {
            if (steppeTerrainRef == null)
            {
                steppeTerrainRef = FindBaseTerrain();
            }
            if (steppeTerrainRef == null) return false;

            // Chunks (-1..1, -1..1) cover [-96, 96]m which is precisely rendered by SteppeTerrain (192m)
            return Mathf.Abs(coord.x) <= 1 && Mathf.Abs(coord.y) <= 1;
        }

        private void UpdateChunksAroundViewer()
        {
            requiredChunksBuffer.Clear();

            for (int x = -renderDistanceRadius; x <= renderDistanceRadius; x++)
            {
                for (int z = -renderDistanceRadius; z <= renderDistanceRadius; z++)
                {
                    Vector2Int chunkCoord = new Vector2Int(currentViewerChunk.x + x, currentViewerChunk.y + z);

                    // Skip chunks that overlap the central base SteppeTerrain to prevent duplicate z-fighting on spawn
                    if (IsBaseZoneChunk(chunkCoord))
                    {
                        continue;
                    }

                    requiredChunksBuffer.Add(chunkCoord);

                    bool isLowLOD = Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)) >= 2;

                    if (!activeChunks.TryGetValue(chunkCoord, out ProceduralBiomeChunk chunk) || chunk == null)
                    {
                        activeChunks[chunkCoord] = QueueChunk(AcquireChunk(chunkCoord), chunkCoord, isLowLOD);
                    }
                    else if (chunk.IsLowLOD != isLowLOD)
                    {
                        QueueChunk(chunk, chunkCoord, isLowLOD);
                    }
                    activeChunks[chunkCoord].SetGroundShown(true);
                }
            }
            HoldSettlements();

            // Out-of-range chunks not built yet go at once; the rest (and the far terrain's hole) once the new ground is in
            RemoveChunks(onlyWithoutGround: true);
            swapPending = true;
        }

        /// <summary>
        /// A settlement goes on working while the hero is away: the land round each hall stays, trees and ore (no life:
        /// low detail, as at the edge of the view), its ground left to the far terrain, or its own beyond the far terrain's
        /// reach (trees hung in the void there once the hero had walked 1.5 km off).
        /// </summary>
        private void HoldSettlements()
        {
            if (!WorldSettings.Bounded) return;
            foreach (Building.TownHall hall in Building.TownHall.All)
            {
                Vector2Int center = GetChunkCoordFromWorldPos(hall.transform.position);
                for (int x = -renderDistanceRadius; x <= renderDistanceRadius; x++)
                {
                    for (int z = -renderDistanceRadius; z <= renderDistanceRadius; z++)
                    {
                        Vector2Int coord = new Vector2Int(center.x + x, center.y + z);
                        if (IsBaseZoneChunk(coord) || !requiredChunksBuffer.Add(coord)) continue;
                        if (!activeChunks.TryGetValue(coord, out ProceduralBiomeChunk chunk) || chunk == null)
                            activeChunks[coord] = chunk = QueueChunk(AcquireChunk(coord), coord, true);
                        else if (!chunk.IsLowLOD) QueueChunk(chunk, coord, true);
                        chunk.SetGroundShown(!FarTerrainRenderer.Covers(currentViewerChunk, coord, chunkSize));
                    }
                }
            }
        }

        /// <summary>A chunk's life may start now (Net.NetSession): if it stands here, near.</summary>
        public void WakeLife(Vector2Int coord)
        {
            if (!activeChunks.TryGetValue(coord, out ProceduralBiomeChunk chunk) || chunk == null) return;
            chunk.WakeLife(chunkSize);
            if (!pendingChunks.Contains(chunk)) pendingChunks.Add(chunk);
        }

        private void CreateFarTerrain()
        {
            GameObject farObj = new GameObject("FarTerrain");
            farObj.transform.SetParent(transform, false);
            farTerrain = farObj.AddComponent<FarTerrainRenderer>();
            farTerrain.Initialize(steppeMat);

            gameObject.AddComponent<GrassFieldRenderer>().Initialize(Shader.Find("Custom/GrassBlades"));
        }

        /// <summary>An inactive chunk object for coord (from the pool when there is one); generation activates it.</summary>
        private ProceduralBiomeChunk AcquireChunk(Vector2Int coord)
        {
            EnvironmentPoolManager pool = EnvironmentPoolManager.Instance;
            if (pool != null) return pool.GetChunk(transform, coord);

            GameObject chunkObj = new GameObject($"Chunk_{coord.x}_{coord.y}");
            chunkObj.SetActive(false);
            chunkObj.transform.SetParent(transform, false);
            return chunkObj.AddComponent<ProceduralBiomeChunk>();
        }

        /// <summary>(Re)starts the chunk's generation; StreamChunks runs its steps.</summary>
        private ProceduralBiomeChunk QueueChunk(ProceduralBiomeChunk chunk, Vector2Int coord, bool isLowLOD)
        {
            chunk.BeginGenerate(coord, chunkSize, chunkResolution, isLowLOD, steppeMat, forestMat, desertMat, snowMat);
            if (!pendingChunks.Contains(chunk)) pendingChunks.Add(chunk);
            return chunk;
        }

        private void CreateBiomeMaterials()
        {
            Shader terrainShader = Shader.Find("Custom/StylizedTerrain") 
                ?? Shader.Find("Universal Render Pipeline/Lit") 
                ?? Shader.Find("Standard");

            steppeMat = new Material(terrainShader);
            steppeMat.name = "MAT_Infinite_Steppe";
            steppeMat.SetColor("_GrassDeep", new Color(0.19f, 0.42f, 0.12f));
            steppeMat.SetColor("_GrassMid", new Color(0.28f, 0.54f, 0.16f));
            steppeMat.SetColor("_GrassLight", new Color(0.44f, 0.68f, 0.22f));
            steppeMat.SetColor("_DirtColor", new Color(0.35f, 0.24f, 0.14f));
            steppeMat.SetColor("_RockColor", new Color(0.45f, 0.43f, 0.40f));

            forestMat = new Material(terrainShader);
            forestMat.name = "MAT_Infinite_Forest";
            forestMat.SetColor("_GrassDeep", new Color(0.12f, 0.28f, 0.10f));
            forestMat.SetColor("_GrassMid", new Color(0.18f, 0.38f, 0.14f));
            forestMat.SetColor("_GrassLight", new Color(0.32f, 0.52f, 0.18f));
            forestMat.SetColor("_DirtColor", new Color(0.35f, 0.24f, 0.14f));
            forestMat.SetColor("_RockColor", new Color(0.45f, 0.43f, 0.40f));

            desertMat = new Material(terrainShader);
            desertMat.name = "MAT_Infinite_Desert";
            desertMat.SetColor("_GrassDeep", new Color(0.72f, 0.60f, 0.32f));
            desertMat.SetColor("_GrassMid", new Color(0.82f, 0.72f, 0.40f));
            desertMat.SetColor("_GrassLight", new Color(0.90f, 0.82f, 0.52f));
            desertMat.SetColor("_DirtColor", new Color(0.35f, 0.24f, 0.14f));
            desertMat.SetColor("_RockColor", new Color(0.45f, 0.43f, 0.40f));

            snowMat = new Material(terrainShader);
            snowMat.name = "MAT_Infinite_Snow";
            snowMat.SetColor("_GrassDeep", new Color(0.82f, 0.88f, 0.94f));
            snowMat.SetColor("_GrassMid", new Color(0.92f, 0.95f, 0.98f));
            snowMat.SetColor("_GrassLight", new Color(0.98f, 0.99f, 1.00f));
            snowMat.SetColor("_DirtColor", new Color(0.35f, 0.24f, 0.14f));
            snowMat.SetColor("_RockColor", new Color(0.45f, 0.43f, 0.40f));
            foreach (Material m in new[] { steppeMat, forestMat, desertMat, snowMat }) GroundTextures.Apply(m); // baked trampled soil
        }

        public BiomeType GetBiomeAtWorldPos(Vector3 worldPos) =>
            BiomeAt(worldPos.x, worldPos.z, GetSampledTerrainHeight(worldPos.x, worldPos.z));

        /// <summary>The biome at a point of the given height (the chunks and the coarse map use the same rule).</summary>
        public static BiomeType BiomeAt(float x, float z, float height)
        {
            float tempNoise = ProceduralBiomeChunk.Temperature(x, z);
            float moistureNoise = ProceduralBiomeChunk.Moisture(x, z);

            if (height > ProceduralBiomeChunk.SnowLineHeight) return BiomeType.SnowyPeaks;
            if (tempNoise > 0.65f && moistureNoise < 0.4f) return BiomeType.Desert;
            if (moistureNoise > 0.55f) return BiomeType.PineForest;

            return BiomeType.Steppe;
        }

        private const float BaseFlatRadius = 50f;
        private const float BaseBlendRadius = 85f;
        private static float? baseZoneHeight;

        /// <summary>The world changed (WorldSettings.Set): heights cached from the old one are dropped.</summary>
        public static void ResetHeightCaches() => baseZoneHeight = null;

        /// <summary>
        /// Height of the flat spawn plateau: the average natural terrain height on the outer edge of the
        /// blend ring, so the base sits level with its surroundings instead of in a pit at y = 0.
        /// </summary>
        public static float BaseZoneHeight
        {
            get
            {
                if (!baseZoneHeight.HasValue)
                {
                    const int samples = 72;
                    float sum = 0f;
                    for (int i = 0; i < samples; i++)
                    {
                        float a = i * Mathf.PI * 2f / samples;
                        sum += GetNaturalTerrainHeight(Mathf.Cos(a) * BaseBlendRadius, Mathf.Sin(a) * BaseBlendRadius);
                    }
                    baseZoneHeight = sum / samples;
                }
                return baseZoneHeight.Value;
            }
        }

        public static float GetSampledTerrainHeight(float worldX, float worldZ) =>
            Lakes.Carve(worldX, worldZ, HeightWithoutLakes(worldX, worldZ)); // the lakes' beds and banks (M1)

        private static float HeightWithoutLakes(float worldX, float worldZ)
        {
            float y = GetNaturalTerrainHeight(worldX, worldZ) + WorldSettings.EdgeHeight(worldX, worldZ); // the wall round a bounded world

            // Flat spawn base plateau within 50m radius, smooth transition to natural terrain up to 85m
            float distFromOrigin = new Vector2(worldX, worldZ).magnitude;
            if (distFromOrigin < BaseFlatRadius)
            {
                return BaseZoneHeight;
            }
            else if (distFromOrigin < BaseBlendRadius)
            {
                float t = Mathf.Clamp01((BaseBlendRadius - distFromOrigin) / (BaseBlendRadius - BaseFlatRadius));
                float smoothT = t * t * (3f - 2f * t);
                y = Mathf.Lerp(y, BaseZoneHeight, smoothT);
            }

            return y;
        }

        /// <summary>Coherent Perlin noise heightmap across all chunks (without the base plateau).</summary>
        private static float GetNaturalTerrainHeight(float worldX, float worldZ)
        {
            float sx = worldX + WorldSettings.Shift.x, sz = worldZ + WorldSettings.Shift.y; // this world's own relief (the seed)
            float continentNoise = Mathf.PerlinNoise(sx * 0.005f + 100f, sz * 0.005f + 100f) * 22.0f;
            float hillNoise = Mathf.PerlinNoise(sx * 0.02f + 300f, sz * 0.02f + 300f) * 6.5f;
            float detailNoise = Mathf.PerlinNoise(sx * 0.08f + 700f, sz * 0.08f + 700f) * 1.5f;

            return continentNoise + hillNoise + detailNoise + GetMountainHeight(worldX, worldZ); // (it shifts by itself, from the spawn distance)
        }

        /// <summary>
        /// Ridged mountain ranges: large regions (low-frequency mask) of sharp ridges (ridged noise), kept away from the
        /// spawn base so the area around it stays gentle hills. Peaks reach ~130 m and carry snow above the snow line.
        /// </summary>
        private static float GetMountainHeight(float worldX, float worldZ)
        {
            float distFromOrigin = new Vector2(worldX, worldZ).magnitude;
            float zone = ProceduralBiomeChunk.SmoothRange(260f, 560f, distFromOrigin);
            if (zone <= 0f) return 0f;

            worldX += WorldSettings.Shift.x; worldZ += WorldSettings.Shift.y; // (the spawn distance above stays unshifted)
            float region = Mathf.PerlinNoise(worldX * 0.0019f + 913f, worldZ * 0.0019f + 271f);
            float mask = ProceduralBiomeChunk.SmoothRange(0.40f, 0.70f, region) * zone;
            if (WorldSettings.Bounded) // a campaign: mountain countries some kilometres across, wide lowlands between them
                mask *= ProceduralBiomeChunk.SmoothRange(0.48f, 0.68f, Mathf.PerlinNoise(worldX * (1f / 6000f) + 377f, worldZ * (1f / 6000f) + 191f));
            if (mask <= 0f) return 0f;

            float r1 = 1f - Mathf.Abs(Mathf.PerlinNoise(worldX * 0.0065f + 55f, worldZ * 0.0065f + 77f) * 2f - 1f);
            float r2 = 1f - Mathf.Abs(Mathf.PerlinNoise(worldX * 0.017f + 12f, worldZ * 0.017f + 91f) * 2f - 1f);
            float r3 = 1f - Mathf.Abs(Mathf.PerlinNoise(worldX * 0.047f + 3f, worldZ * 0.047f + 41f) * 2f - 1f);
            float ridges = r1 * r1 * 0.64f + r2 * r2 * 0.24f + r3 * r3 * 0.12f; // r3: craggy detail
            return mask * (ridges * 105f + 12f);
        }
    }
}
