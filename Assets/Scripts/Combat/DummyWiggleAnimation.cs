using UnityEngine;

namespace BattleOfAges.Combat
{
    [DisallowMultipleComponent]
    public class DummyWiggleAnimation : MonoBehaviour
    {
        private HealthComponent healthComponent;
        private Transform visualPivot;

        private float wobbleAngle = 0f;
        private float wobbleVelocity = 0f;
        private Quaternion restRotation;

        private void Awake()
        {
            healthComponent = GetComponent<HealthComponent>();
        }

        // In Start: DummyTargetNode.Awake may swap the visual for the Blender model first
        private void Start()
        {
            Transform visual = transform.Find("VisualModel");
            // The Blender model rocks its post (pivot at the pole's foot) while the earth mound stays; the old one rocks whole
            Transform post = visual != null ? visual.Find("TrainingDummy_Post") : null;
            visualPivot = post != null ? post : visual != null ? visual : transform;
            restRotation = visualPivot.localRotation;
        }

        private void OnEnable()
        {
            if (healthComponent == null) healthComponent = GetComponent<HealthComponent>();
            if (healthComponent != null)
            {
                healthComponent.OnTakeDamage += HandleHitWobble;
            }
        }

        private void OnDisable()
        {
            if (healthComponent != null)
            {
                healthComponent.OnTakeDamage -= HandleHitWobble;
            }
        }

        private void HandleHitWobble(int damage)
        {
            // Trigger physical spring wobble on hit
            wobbleVelocity = 28f;
            wobbleAngle = 18f;
        }

        private void Update()
        {
            if (Mathf.Abs(wobbleAngle) > 0.05f || Mathf.Abs(wobbleVelocity) > 0.05f)
            {
                // Spring physics simulation
                float springForce = -wobbleAngle * 40f;
                float damping = -wobbleVelocity * 6.0f;
                wobbleVelocity += (springForce + damping) * Time.deltaTime;
                wobbleAngle += wobbleVelocity * Time.deltaTime;

                if (visualPivot != null)
                {
                    visualPivot.localRotation = restRotation * Quaternion.Euler(wobbleAngle, 0f, wobbleAngle * 0.6f);
                }
            }
            else
            {
                wobbleAngle = 0f;
                wobbleVelocity = 0f;
                if (visualPivot != null) visualPivot.localRotation = restRotation;
            }
        }
    }
}
