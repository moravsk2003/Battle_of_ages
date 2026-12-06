using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Utils;

namespace BattleOfAges.Resources
{
    public enum TreeState
    {
        WholeTree,
        WoodPile,
        Depleted
    }

    /// <summary>
    /// Resource node component for trees supporting Branch Gathering (1 Wood/2.5s) and Tree Chopping (fells tree into Wood Pile).
    /// Features dynamic tree wobble animation, wood chip VFX, and realistic resource yield.
    /// </summary>
    [DisallowMultipleComponent]
    public class ResourceNodeTree : MonoBehaviour
    {
        private static Shader cachedLitShader;
        private static Material cachedBarkMaterial;
        private static Material cachedWoodCutMaterial;

        [Header("Resource Configuration")]
        [SerializeField] private TreeState currentState = TreeState.WholeTree;
        [SerializeField] private int maxWoodCapacity = 10;
        [SerializeField] private int currentWoodRemaining = 10;

        private float branchTimer = 0f;
        private float fellingChopProgress = 0f;
        private float woodPileChopTimer = 0f;

        private Vector3 initialEuler;
        private float wobbleVelocity = 0f;
        private float wobbleAngle = 0f;
        private Coroutine wobbleRoutine;

        /// <summary>Trunk radius at the ground: the stump of the felled tree is sized by it (SteppeTreeBuilder).</summary>
        public float StumpRadius { get; set; } = 0.42f;

        public TreeState CurrentState => currentState;
        public int WoodRemaining => currentWoodRemaining;
        public int MaxWoodCapacity => maxWoodCapacity;
        public float BranchProgress => Mathf.Clamp01(branchTimer / 2.5f);
        public float FellingProgress => Mathf.Clamp01(fellingChopProgress / 2.8f);

        public event Action<int> OnWoodHarvested;
        public event Action OnTreeChoppedDown;
        public event Action OnTreeDepleted;

        private GameObject woodPileObj;
        private GameObject stumpObj;

        private Vector2Int gridCell;
        private bool inGrid;

        private void OnEnable() { gridCell = ResourceGrid.Add(this); inGrid = true; transform.hasChanged = false; }
        private void OnDisable()
        {
            if (inGrid) ResourceGrid.Remove(this, gridCell);
            inGrid = false;
            felled.Remove(this);
            World.SolidProps.Remove(this);
            standsSolid = false; // (back in the pool: its next place says so again)
            wobbleRoutine = null;
            wobbleAngle = 0f;
            wobbleVelocity = 0f;
        }

        private static readonly HashSet<ResourceNodeTree> felled = new HashSet<ResourceNodeTree>();
        /// <summary>The stumps in the loaded land (in a Forest zone they grow back: ZoneWork).</summary>
        public static IReadOnlyCollection<ResourceNodeTree> Felled => felled;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => felled.Clear();

        /// <summary>Moved after it was enabled (a builder makes it at the origin, then places it): into its new cell.</summary>
        public void SyncPosition()
        {
            if (!transform.hasChanged) return;
            transform.hasChanged = false;
            if (inGrid) gridCell = ResourceGrid.Move(this, gridCell);
            if (standsSolid) ShowTrunk();
        }

        private void Awake()
        {
            currentWoodRemaining = maxWoodCapacity;
            initialEuler = transform.localEulerAngles;
        }

        private void Start() => SyncPosition();

        public void ApplyHitImpulse(float strength = 3.5f)
        {
            SyncPosition();
            wobbleVelocity += UnityEngine.Random.Range(strength * 0.7f, strength * 1.3f);
            if (wobbleRoutine == null && isActiveAndEnabled)
            {
                wobbleRoutine = StartCoroutine(WobbleRoutine());
            }
        }

        private System.Collections.IEnumerator WobbleRoutine()
        {
            while (Mathf.Abs(wobbleAngle) > 0.01f || Mathf.Abs(wobbleVelocity) > 0.01f)
            {
                // Small steps: one long frame (sped-up time, a hitch) made the spring blow up to NaN rotations
                float dt = Mathf.Min(Time.deltaTime, 0.5f);
                int steps = Mathf.Max(1, Mathf.CeilToInt(dt / 0.01f));
                float h = dt / steps;
                for (int i = 0; i < steps; i++)
                {
                    float springForce = -wobbleAngle * 45f;
                    float dampingForce = -wobbleVelocity * 8f;
                    wobbleVelocity += (springForce + dampingForce) * h;
                    wobbleAngle += wobbleVelocity * h;
                }
                if (!float.IsFinite(wobbleAngle) || !float.IsFinite(wobbleVelocity)) { wobbleAngle = 0f; wobbleVelocity = 0f; break; }

                transform.localRotation = Quaternion.Euler(initialEuler.x + wobbleAngle, initialEuler.y, initialEuler.z);
                yield return null;
            }

            wobbleAngle = 0f;
            wobbleVelocity = 0f;
            transform.localRotation = Quaternion.Euler(initialEuler);
            wobbleRoutine = null;
        }

        public bool GatherBranchesProgress(float deltaTime)
        {
            if (currentState != TreeState.WholeTree) return false;

            branchTimer += deltaTime;
            if (branchTimer >= 2.5f)
            {
                branchTimer = 0f;
                ApplyHitImpulse(1.8f);
                OnWoodHarvested?.Invoke(1);
                return true;
            }
            return false;
        }

        public void CancelBranchGathering()
        {
            branchTimer = 0f;
        }

        public bool ChopWoodProgress(float deltaTime)
        {
            ApplyHitImpulse(3.2f);

            if (currentState == TreeState.WholeTree)
            {
                fellingChopProgress += deltaTime;
                if (fellingChopProgress >= 2.8f)
                {
                    fellingChopProgress = 0f;
                    ConvertToWoodPile();
                    BattleOfAges.UI.GameSound.At(BattleOfAges.UI.GameSound.Kind.TreeFall, transform.position);
                    
                    // Yield initial 4 wood on tree fell
                    int fellYield = Mathf.Min(4, currentWoodRemaining);
                    currentWoodRemaining -= fellYield;
                    SaveLoad.WorldPersistence.NoteTree(this);
                    OnWoodHarvested?.Invoke(fellYield);
                    return true;
                }
                return false;
            }

            if (currentState == TreeState.WoodPile)
            {
                woodPileChopTimer += deltaTime;
                if (woodPileChopTimer >= 0.8f)
                {
                    woodPileChopTimer = 0f;

                    int woodExtracted = Mathf.Min(2, currentWoodRemaining);
                    currentWoodRemaining -= woodExtracted;
                    SaveLoad.WorldPersistence.NoteTree(this);

                    OnWoodHarvested?.Invoke(woodExtracted);

                        if (currentWoodRemaining <= 0)
                        {
                            currentState = TreeState.Depleted;
                            felled.Add(this);
                            OnTreeDepleted?.Invoke();
                            
                            if (woodPileObj != null)
                            {
                                Destroy(woodPileObj);
                                woodPileObj = null;
                            }

                            // Disable colliders on depleted stump
                            Collider col = GetComponent<Collider>();
                            if (col != null) col.enabled = false;

                            return true;
                        }
                        return true;
                }
            }

            return false;
        }

        /// <summary>Someone else has taken from this pile (Net): how much is left.</summary>
        public void SetWood(int wood) => currentWoodRemaining = Mathf.Clamp(wood, 0, maxWoodCapacity);

        public void ConvertToWoodPile()
        {
            if (currentState != TreeState.WholeTree) return;

            currentState = TreeState.WoodPile;
            SaveLoad.WorldPersistence.NoteTree(this);
            World.SolidProps.Remove(this); // a stump and logs: walked over

            // Hide all crown / foliage clusters
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                if (child == null) continue;

                string cName = child.name.ToLower();
                if (cName.Contains("crown") || cName.Contains("foliage") || cName.Contains("leaves") || cName.Contains("trunk")) // every LOD of it
                {
                    child.gameObject.SetActive(false);
                }
            }

            CreateStumpAndWoodPileVisuals();

            // Adjust collider for stump
            CapsuleCollider capsule = GetComponent<CapsuleCollider>();
            if (capsule != null)
            {
                capsule.center = new Vector3(0f, 0.25f, 0f);
                capsule.height = 0.5f;
                capsule.radius = 0.5f;
            }

            OnTreeChoppedDown?.Invoke();
        }

        private void CreateStumpAndWoodPileVisuals()
        {
            // An axe-cut stump and a few chopped logs (SteppeTreeBuilder: the Blender ones with their baked maps, or code-built)
            if (stumpObj == null)
            {
                stumpObj = new GameObject("TreeStump");
                stumpObj.transform.SetParent(transform, false);
                float k = StumpRadius / 0.42f;
                stumpObj.transform.localScale = new Vector3(k, Mathf.Lerp(1f, k, 0.5f), k);
                stumpObj.AddComponent<MeshFilter>().sharedMesh = Utils.SteppeTreeBuilder.StumpMesh;
                stumpObj.AddComponent<MeshRenderer>().sharedMaterial = Utils.SteppeTreeBuilder.StumpMaterial;
            }

            if (woodPileObj == null)
            {
                woodPileObj = new GameObject("WoodPileLogs");
                woodPileObj.transform.SetParent(transform, false);
                Vector3[] logOffsets = {
                    new Vector3(0.75f, 0.17f, 0.25f),
                    new Vector3(0.75f, 0.17f, -0.12f),
                    new Vector3(-0.8f, 0.17f, 0.05f),
                    new Vector3(0.75f, 0.45f, 0.06f)
                };
                for (int i = 0; i < 4; i++)
                {
                    var log = new GameObject($"FallenLog_{i}");
                    log.transform.SetParent(woodPileObj.transform, false);
                    log.transform.localPosition = logOffsets[i];
                    log.transform.localRotation = Quaternion.Euler(0f, 75f + i * 12f + (i == 2 ? 40f : 0f), 0f);
                    log.AddComponent<MeshFilter>().sharedMesh = Utils.SteppeTreeBuilder.LogMesh;
                    log.AddComponent<MeshRenderer>().sharedMaterial = Utils.SteppeTreeBuilder.LogMaterial;
                }
            }
        }

        /// <summary>This tree has its place now: while it stands, units walk round its trunk (World.SolidProps).</summary>
        public void StandSolid()
        {
            standsSolid = true;
            SyncPosition();
            ShowTrunk();
        }

        private bool standsSolid;

        private void ShowTrunk()
        {
            if (!standsSolid || currentState != TreeState.WholeTree || !isActiveAndEnabled) return;
            CapsuleCollider trunk = GetComponent<CapsuleCollider>();
            World.SolidProps.Set(this, transform.position, (trunk != null ? trunk.radius : 0.45f) * transform.lossyScale.x);
        }

        /// <summary>Id of this tree in the world save ("chunkX,chunkY:index" or a scene path); set where it is placed.</summary>
        public string PersistentKey { get; set; }
        public bool IsUntouched => currentState == TreeState.WholeTree && currentWoodRemaining >= maxWoodCapacity;

        /// <summary>Restores a saved state (felled into a wood pile, or a bare stump) without any harvest events.</summary>
        public void ApplySavedState(TreeState state, int woodRemaining)
        {
            ResetTreeState();
            currentWoodRemaining = Mathf.Clamp(woodRemaining, 0, maxWoodCapacity);
            if (state == TreeState.WholeTree) return;
            ConvertToWoodPile();
            if (state != TreeState.Depleted) return;
            currentState = TreeState.Depleted;
            felled.Add(this);
            currentWoodRemaining = 0;
            if (woodPileObj != null) { Destroy(woodPileObj); woodPileObj = null; }
            Collider col = GetComponent<Collider>();
            if (col != null) col.enabled = false;
        }

        public void ResetTreeState()
        {
            felled.Remove(this);
            currentState = TreeState.WholeTree;
            currentWoodRemaining = maxWoodCapacity;
            branchTimer = 0f;
            fellingChopProgress = 0f;
            woodPileChopTimer = 0f;

            if (woodPileObj != null)
            {
                Destroy(woodPileObj);
                woodPileObj = null;
            }

            if (stumpObj != null)
            {
                Destroy(stumpObj);
                stumpObj = null;
            }

            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                if (child != null) child.gameObject.SetActive(true);
            }

            CapsuleCollider capsule = GetComponent<CapsuleCollider>();
            if (capsule != null)
            {
                capsule.enabled = true;
                capsule.center = new Vector3(0f, 1.7f, 0f);
                capsule.radius = 0.45f;
                capsule.height = 3.4f;
            }
            SyncPosition();
            ShowTrunk();
        }
    }
}
