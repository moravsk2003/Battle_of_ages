using System.Collections;
using UnityEngine;
using BattleOfAges.RTS;
using BattleOfAges.Utils;

namespace BattleOfAges.Combat
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(HealthComponent))]
    public class DummyTargetNode : MonoBehaviour
    {
        [Header("Dummy Configuration")]
        [SerializeField] private int maxHp = 100;
        [SerializeField] private float respawnDelay = 1.5f;

        private HealthComponent healthComponent;
        private Collider dummyCollider;
        private MeshRenderer[] renderers;

        private void Awake()
        {
            healthComponent = GetComponent<HealthComponent>();
            dummyCollider = GetComponent<Collider>();
            UseImportedModel();
            renderers = GetComponentsInChildren<MeshRenderer>();
        }

        /// <summary>
        /// The Blender model (Art/Blender/Props/TrainingDummy.py: straw sheaf, burlap tabard with the target, sack head,
        /// ropes, pole) in place of the scene's primitives, when imported; DUMMY_CODE=1 keeps the old one (same-day A/B).
        /// The collider stays the scene's capsule. DummyWiggleAnimation rocks its part TrainingDummy_Post.
        /// </summary>
        private void UseImportedModel()
        {
            if (System.Environment.GetEnvironmentVariable("DUMMY_CODE") == "1") return;
            ImportedModel model = ImportedModel.Load("Props", "TrainingDummy");
            if (model == null) return;
            Transform old = transform.Find("VisualModel");
            if (old != null)
            {
                old.name = "VisualModel_Code"; // Destroy waits for the frame's end: out of the way of Find now
                old.gameObject.SetActive(false);
                Destroy(old.gameObject);
            }
            model.Spawn(transform, "VisualModel");
        }

        private void OnEnable()
        {
            if (healthComponent != null)
            {
                healthComponent.InitializeHealth(maxHp);
                healthComponent.OnDeath += HandleDeath;
            }
        }

        private void OnDisable()
        {
            if (healthComponent != null)
            {
                healthComponent.OnDeath -= HandleDeath;
            }
        }

        private void HandleDeath()
        {
            StartCoroutine(RespawnRoutine());
        }

        private IEnumerator RespawnRoutine()
        {
            // Hide visual renderers & disable collider
            SetDummyVisible(false);

            yield return new WaitForSeconds(respawnDelay);

            // Calculate random point on terrain within bounds (-40 to 40)
            Vector3 randomPos = new Vector3(
                Random.Range(-35f, 35f),
                0f,
                Random.Range(-35f, 35f)
            );
            randomPos.y = RtsUnit.GetTerrainHeight(randomPos);

            transform.position = randomPos;
            healthComponent.InitializeHealth(maxHp);

            SetDummyVisible(true);
        }

        private void SetDummyVisible(bool visible)
        {
            if (dummyCollider != null) dummyCollider.enabled = visible;
            if (renderers != null)
            {
                foreach (var r in renderers)
                {
                    if (r != null) r.enabled = visible;
                }
            }
        }
    }
}
