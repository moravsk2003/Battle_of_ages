using System.Collections.Generic;
using UnityEngine;

namespace BattleOfAges.World
{
    /// <summary>
    /// Marks a walkable ground / terrain collider (the base SteppeTerrain mesh, test ground boxes, etc.) so AI probes,
    /// building placement and terrain height lookups tell ground apart from props without checking object names.
    /// ProceduralBiomeChunk colliders and Unity TerrainColliders are also recognised as ground by <see cref="Is"/>.
    /// </summary>
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public sealed class GroundSurface : MonoBehaviour
    {
        private static readonly List<GroundSurface> active = new List<GroundSurface>();
        private static readonly Dictionary<int, bool> known = new Dictionary<int, bool>();

        /// <summary>True on the scene's baked base terrain (SteppeTerrain).</summary>
        [SerializeField] private bool isBaseGround;
        public bool IsBaseGround { get => isBaseGround; set => isBaseGround = value; }

        public static IReadOnlyList<GroundSurface> Active => active;

        /// <summary>The baked base terrain surface in the active scene, if any.</summary>
        public static GroundSurface Base
        {
            get
            {
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    GroundSurface g = active[i];
                    if (g == null) { active.RemoveAt(i); continue; }
                    if (g.isBaseGround) return g;
                }
                return null;
            }
        }

        private Collider cachedCollider;
        public Collider Collider => cachedCollider != null ? cachedCollider : cachedCollider = GetComponent<Collider>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            active.Clear();
            known.Clear();
        }

        private void OnEnable()
        {
            if (!active.Contains(this)) active.Add(this);
            Invalidate(GetComponent<Collider>());
        }

        private void OnDisable()
        {
            active.Remove(this);
            Invalidate(cachedCollider != null ? cachedCollider : GetComponent<Collider>());
        }

        /// <summary>Clears the cached ground classification for a collider (e.g. if a collider is added after GroundSurface).</summary>
        public static void Invalidate(Collider c)
        {
            if (c != null) known.Remove(c.GetInstanceID());
        }

        /// <summary>
        /// True if this collider belongs to walkable ground (a Unity TerrainCollider, a ProceduralBiomeChunk mesh, or an
        /// object marked with GroundSurface). Results are cached per collider instance ID so hot AI probe loops allocate nothing.
        /// </summary>
        public static bool Is(Collider c)
        {
            if (c == null) return false;
            if (c is TerrainCollider) return true;
            int id = c.GetInstanceID();
            if (known.TryGetValue(id, out bool isGround)) return isGround;
            GameObject go = c.gameObject;
            isGround = go.TryGetComponent(out GroundSurface _) || go.TryGetComponent(out ProceduralBiomeChunk _);
            known[id] = isGround;
            return isGround;
        }

        /// <summary>
        /// Raycasts down against active GroundSurface colliders (used by RtsUnit.GetTerrainHeight when no
        /// InfiniteWorldManager is loaded, e.g. in isolated PlayMode tests).
        /// </summary>
        public static bool TryRaycastHeight(Vector3 worldPos, out float height)
        {
            Ray ray = new Ray(new Vector3(worldPos.x, 300f, worldPos.z), Vector3.down);
            for (int i = active.Count - 1; i >= 0; i--)
            {
                GroundSurface g = active[i];
                if (g == null) { active.RemoveAt(i); continue; }
                Collider col = g.Collider;
                if (col != null && col.enabled && col.Raycast(ray, out RaycastHit hit, 500f))
                {
                    height = hit.point.y;
                    return true;
                }
            }
            height = 0f;
            return false;
        }
    }
}
