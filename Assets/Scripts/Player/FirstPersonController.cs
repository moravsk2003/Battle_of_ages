using UnityEngine;
using BattleOfAges.InputSystem;
using BattleOfAges.Managers;
using BattleOfAges.UI;
using BattleOfAges.RTS;
using BattleOfAges.Combat;

namespace BattleOfAges.Player
{
    /// <summary>
    /// First-person character controller providing smooth movement and mouse look.
    /// Subscribes to SettingsManager events for live sensitivity tuning and dynamically resolves camera references.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterController))]
    public class FirstPersonController : MonoBehaviour
    {
        private const float GROUND_STICK_FORCE = -2.0f;

        [Header("Movement Configuration")]
        [SerializeField] private float moveSpeed = 12.0f;
        private CombatUnit combat;
        [SerializeField] private float gravity = -9.81f;
        [SerializeField] private float jumpHeight = 1.2f;

        [Header("Look Configuration")]
        [SerializeField] private Transform cameraTransform;
        [SerializeField] private float mouseSensitivity = 1.0f;
        /// <summary>
        /// Degrees per mouse unit (0.1 of a pixel) at sensitivity 1: 0.06° per pixel, a full turn in ~10 cm at 1600 DPI
        /// (about CS 1.4 / Valorant 0.45). It was 0.75° per pixel: a tester spun "like a helicopter" even at 0.2.
        /// </summary>
        private const float LookScale = 0.6f;
        [SerializeField] private float minPitchAngle = -85.0f;
        [SerializeField] private float maxPitchAngle = 85.0f;

        private CharacterController characterController;
        private Vector3 velocity;
        private Vector3 lastMovedPos = new Vector3(1e9f, 1e9f, 1e9f);
        private float pitch = 0.0f;
        private bool isGrounded;
        private bool wasGrounded = true;
        private float stepTimer;
        private bool isControlEnabled = true;
        private bool combatChecked;

        private void Awake()
        {
            characterController = GetComponent<CharacterController>();
            combat = GetComponent<CombatUnit>();
            combatChecked = true;
            EnsureCameraTransform();
        }

        private void Start()
        {
            EnsureCameraTransform();
            SnapToGround();

            if (SettingsManager.Instance != null)
            {
                mouseSensitivity = SettingsManager.Instance.FpsSensitivity;
                SettingsManager.Instance.OnFpsSensitivityChanged += OnSensitivityChanged;
            }
        }

        public void SnapToGround()
        {
            float groundY = RtsUnit.GetTerrainHeight(transform.position);
            transform.position = new Vector3(transform.position.x, groundY + 1.0f, transform.position.z);
        }

        private void OnDestroy()
        {
            if (SettingsManager.Instance != null)
            {
                SettingsManager.Instance.OnFpsSensitivityChanged -= OnSensitivityChanged;
            }
        }

        private void EnsureCameraTransform()
        {
            if (cameraTransform == null)
            {
                Camera childCam = GetComponentInChildren<Camera>();
                if (childCam != null)
                {
                    cameraTransform = childCam.transform;
                }
                else if (Camera.main != null)
                {
                    cameraTransform = Camera.main.transform;
                }
            }
        }

        private void OnSensitivityChanged(float newSensitivity)
        {
            mouseSensitivity = newSensitivity;
        }

        private void Update()
        {
            // Gravity goes on while a window is open or the map is up (the player used to hang in the air); only the
            // input stops. A pause freezes the time, so the fall too.
            bool input = isControlEnabled && !GameWindows.BlockGameplay;
            HandleMovement(input);
            RestoreUnitCollisions();
            if (input) HandleMouseLook();
        }

        /// <summary>Walks forward by itself where the hero looks: on with its key, off with it, with walking back, or on the map.</summary>
        public bool AutoWalking { get; set; }
        /// <summary>Ran (not walked) in the last step (MoveSettings).</summary>
        public bool Running { get; private set; } = true;

        private void HandleMovement(bool input)
        {
            isGrounded = characterController.isGrounded;
            if (isGrounded && velocity.y < 0f)
            {
                velocity.y = GROUND_STICK_FORCE;
            }

            Vector2 inputMove = input ? UniversalInput.GetMoveInput() : Vector2.zero;
            if (input && InputSystem.KeybindsManager.GetKeyDown(InputSystem.KeyAction.AutoWalk)) AutoWalking = !AutoWalking;
            if (!isControlEnabled || inputMove.y < 0f) AutoWalking = false; // the map, or walking back, ends it
            if (input && AutoWalking && inputMove.y <= 0f) inputMove.y = 1f;
            Vector3 move = transform.right * inputMove.x + transform.forward * inputMove.y;
            
            if (move.sqrMagnitude > 1.0f)
            {
                move.Normalize();
            }

            if (!combatChecked) { combat = GetComponent<CombatUnit>(); combatChecked = true; }
            float speed = combat != null ? combat.MoveSpeed : moveSpeed; // CharacterSpeed formula (hero modifier 5)
            bool jumping = input && UniversalInput.IsJumpPressed() && isGrounded;
            if (isGrounded && move.sqrMagnitude == 0f && !jumping && fallenThrough.Count == 0 && (transform.position - lastMovedPos).sqrMagnitude < 1e-4f)
            {
                return;
            }

            if (move.sqrMagnitude > 0f)
            {
                speed *= BattleFront.Factor(RTS.UnitSpatialGrid.TeamPlayer, move); // the pull of a battle
                speed *= CharacterSpeed.DirectionFactor(transform.forward, move); // back half as fast, aside 80%
                Running = MoveSettings.Running(input && InputSystem.KeybindsManager.GetKeyHeld(InputSystem.KeyAction.RunWalk));
                if (!Running) speed *= GameBalance.WalkFactor; // a walk: the hero's speed is its run
            }

            if (jumping)
            {
                velocity.y = Mathf.Sqrt(jumpHeight * -2.0f * gravity);
                GameSound.Play2D(GameSound.Kind.Jump, 0.55f);
            }
            else if (isGrounded && !wasGrounded && velocity.y <= GROUND_STICK_FORCE)
            {
                GameSound.Play2D(GameSound.Kind.Land, 0.55f);
            }
            wasGrounded = isGrounded;

            if (isGrounded && move.sqrMagnitude > 0.05f && Time.deltaTime > 0f)
            {
                stepTimer -= Time.deltaTime * Mathf.Clamp(speed / 9f, 0.8f, 2.2f);
                if (stepTimer <= 0f)
                {
                    stepTimer = 0.42f;
                    Vector3 cur = transform.position;
                    bool nearWater = World.Lakes.TryLake(cur.x, cur.z, 2.2f, out _);
                    GameSound.Play2D(nearWater ? GameSound.Kind.StepSplash : GameSound.Kind.StepGrass, 0.38f);
                }
            }
            else if (move.sqrMagnitude <= 0.05f)
            {
                stepTimer = Mathf.Min(stepTimer, 0.12f);
            }

            velocity.y += gravity * Time.deltaTime;
            characterController.Move((move * speed + velocity) * Time.deltaTime);

            // Not past the mountains round a bounded world
            Vector3 p = transform.position, inside = World.WorldSettings.ClampInside(p);
            if (inside.x != p.x || inside.z != p.z) characterController.Move(new Vector3(inside.x - p.x, 0f, inside.z - p.z));
            // Nor into a lake: back out to its shore
            if (World.Lakes.TryLake(p.x, p.z, 0.3f, out World.Lakes.Lake lake))
            {
                Vector3 outward = new Vector3(p.x - lake.Center.x, 0f, p.z - lake.Center.y).normalized;
                characterController.Move(outward * Mathf.Max(0.05f, speed * Time.deltaTime));
            }
            lastMovedPos = transform.position;
        }

        // ------------------------------------------------------------------ no walking on heads
        // The hero landed on the people's capsules and ran across an army over their heads, out of every sword's reach (reach
        // is measured in 3D: 3 m up from their feet against a sword's 2.5). A unit touched from above lets it through instead:
        // it drops into the crowd, and that unit blocks it again once their capsules no longer overlap.
        private readonly System.Collections.Generic.List<CharacterController> fallenThrough = new System.Collections.Generic.List<CharacterController>(4);

        /// <summary>Units the hero is falling (or fell) through, not stood on (tests).</summary>
        public int UnitsFallenThrough => fallenThrough.Count;

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            // Another character's capsule (a unit, an animal), touched on its top half: walls and buildings are not capsules
            if (!(hit.collider is CharacterController other) || other == characterController) return;
            if (hit.normal.y < 0.5f || hit.point.y < other.bounds.center.y) return; // walked into its side: it blocks
            if (fallenThrough.Contains(other)) return;
            Physics.IgnoreCollision(characterController, other, true);
            fallenThrough.Add(other);
        }

        /// <summary>How fast the hero is eased out of a unit it fell into, m/s.</summary>
        private const float OutOfUnitSpeed = 4f;

        private void RestoreUnitCollisions()
        {
            Vector3 push = Vector3.zero;
            for (int i = fallenThrough.Count - 1; i >= 0; i--)
            {
                CharacterController other = fallenThrough[i];
                if (other == null) { fallenThrough.RemoveAt(i); continue; }
                Vector3 d = transform.position - other.bounds.center; d.y = 0f;
                float apart = characterController.radius * transform.lossyScale.x + other.bounds.extents.x + 0.05f;
                if (d.sqrMagnitude < apart * apart)
                {
                    // Still inside it: blocking now would lift the hero back on top. The crowd does not part for the hero (it is
                    // not in their grid) and a unit that strikes stands still, so the hero steps out of it by itself.
                    float dist = d.magnitude;
                    Vector3 dir = dist > 1e-3f ? d / dist : -transform.forward;
                    push += dir * (apart - dist);
                    continue;
                }
                if (characterController.enabled && other.enabled) Physics.IgnoreCollision(characterController, other, false);
                fallenThrough.RemoveAt(i);
            }
            if (push.sqrMagnitude > 1e-6f && characterController.enabled && Time.deltaTime > 0f)
                characterController.Move(Vector3.ClampMagnitude(push, OutOfUnitSpeed * Time.deltaTime)); // (others still block it)
        }

        private void HandleMouseLook()
        {
            Vector2 mouseDelta = UniversalInput.GetMouseDelta();
            if (mouseDelta.sqrMagnitude == 0f) return;

            EnsureCameraTransform();
            
            float currentSens = (SettingsManager.Instance != null) ? SettingsManager.Instance.FpsSensitivity : mouseSensitivity;
            float mouseX = mouseDelta.x * currentSens * LookScale;
            float mouseY = mouseDelta.y * currentSens * LookScale;

            pitch -= mouseY;
            pitch = Mathf.Clamp(pitch, minPitchAngle, maxPitchAngle);

            if (cameraTransform != null)
            {
                cameraTransform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            }

            if (Mathf.Abs(mouseX) > 0f)
            {
                transform.Rotate(Vector3.up * mouseX);
            }
        }

        /// <summary>The view's tilt up or down, degrees (a save keeps it).</summary>
        public float Pitch
        {
            get => pitch;
            set
            {
                pitch = Mathf.Clamp(value, minPitchAngle, maxPitchAngle);
                if (cameraTransform != null) cameraTransform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            }
        }

        public void EnableControl(bool enable)
        {
            isControlEnabled = enable;
            if (!enable)
            {
                velocity = Vector3.zero;
            }
        }
    }
}
