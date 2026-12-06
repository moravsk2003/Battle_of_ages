using UnityEngine;
using BattleOfAges.RTS;
using BattleOfAges.Combat;

namespace BattleOfAges.AI
{
    public enum AnimalType
    {
        Deer,
        Boar,
        Rabbit,
        /// <summary>Rare: does not run from people, and turns on whoever hits it (WolfHealth, WolfDamage).</summary>
        Wolf
    }

    /// <summary>
    /// AI Controller for peaceful/neutral wildlife (Deer, Boar, Rabbit, Wolf).
    /// Features wandering, grazing animations, and fleeing when player or threats approach; the rare wolf does not flee
    /// but fights back: hit, it goes for the one who hit it (and the wolves nearby with it) until one of them falls, it
    /// is left far behind, or a while has passed without a new blow.
    /// </summary>
    [DisallowMultipleComponent]
    public class PeacefulAnimalAI : AIBaseController
    {
        [Header("Animal Settings")]
        [SerializeField] private AnimalType animalType = AnimalType.Deer;
        [SerializeField] private float threatDetectionRadius = 14.0f;
        [SerializeField] private float safeDistance = 28.0f;
        [SerializeField] private float wanderRadius = 18.0f;

        private const float HerdAlertRadius = 22.0f;
        private static readonly Collider[] overlapBuffer = new Collider[64];

        private Vector3 spawnOrigin;
        private Transform cachedPlayer;
        private Transform detectedThreat;
        private Transform visualModel;
        private Transform headTransform;
        private readonly Transform[] legPivots = new Transform[4];
        private readonly Transform[] knees = new Transform[4];
        private Transform neckPivot;
        private Transform tailPivot;
        private Transform earL, earR;
        private Quaternion earLRest = Quaternion.identity, earRRest = Quaternion.identity;
        private Quaternion neckRest = Quaternion.identity;
        private Quaternion headRest = Quaternion.identity;
        private Quaternion tailRest = Quaternion.identity;
        private Transform jaw;
        private Quaternion jawRest = Quaternion.identity;
        /// <summary>The wolf's threat face, 0..1: jaw a little open over the fangs, ears pinned back (eased in and out).</summary>
        private float snarl;
        private float snarlOverride = -1f;
        private Vector3 lastAnimPos;
        private float gaitSpeed;
        private float gaitPhase;


        private float grazeTimer;

        /// <summary>The wolf: its health, bite, time between bites and reach.</summary>
        public const int WolfHealth = 40, WolfDamage = 8;
        public const float WolfBiteCooldown = 1.5f, WolfReach = 1.6f;
        /// <summary>Share of the animals a chunk spawns in the steppe and the pine forest that are wolves.</summary>
        public const float WolfChance = 0.06f;
        /// <summary>A fighting wolf gives up this far from its foe, or this long after the last blow it took.</summary>
        public const float WolfGiveUpDistance = 35f, WolfAngerSeconds = 20f;

        private HealthComponent foe;
        private float angryUntil = float.NegativeInfinity;
        private float biteStarted = float.NegativeInfinity;

        /// <summary>Hit, it turns on the one who hit it instead of fleeing (the wolf).</summary>
        public bool FightsBack => animalType == AnimalType.Wolf;
        /// <summary>Who it is fighting now (null: nobody).</summary>
        public HealthComponent Foe => foe;
        public bool IsAngry => foe != null && foe.IsAlive && Time.time < angryUntil;

        public AnimalType Type => animalType;
        public float ThreatDetectionRadius => threatDetectionRadius;
        public float SafeDistance => safeDistance;
        public float WanderRadius => wanderRadius;
        public Vector3 SpawnOrigin => spawnOrigin;
        public Transform DetectedThreat => detectedThreat;

        protected override int GridTeam => UnitSpatialGrid.TeamNeutral;

        protected override void Awake()
        {
            spawnOrigin = transform.position;
            base.Awake();
            if (Health != null) { Health.OnDeath += OnDied; Health.OnDeath += GiveFood; Health.OnTakeDamage += OnHit; }
            CacheVisualNodes();
            ConfigureAnimalStats();
        }

        protected override void Start()
        {
            base.Start();

            // Spawners create the animal at the world origin and move it afterwards,
            // so the home point is re-captured here and the first wander target re-picked.
            spawnOrigin = transform.position;
            if (CurrentStateType == AIStateType.Wander) ChangeState(AIStateType.Wander);
        }

        public void InitializeAnimal(AnimalType type)
        {
            animalType = type;
            ConfigureAnimalStats();
            CacheVisualNodes();
        }

        private void ConfigureAnimalStats()
        {
            if (animalType == AnimalType.Boar)
            {
                if (healthComponent != null) healthComponent.InitializeHealth(120);
                moveSpeed = 4.0f;
                threatDetectionRadius = 10.0f;
            }
            else if (animalType == AnimalType.Wolf)
            {
                if (healthComponent != null) healthComponent.InitializeHealth(WolfHealth);
                moveSpeed = 6.0f;
                threatDetectionRadius = 0f; // it does not run from people
                if (combatUnit == null) combatUnit = GetComponent<CombatUnit>();
                if (combatUnit == null) combatUnit = gameObject.AddComponent<CombatUnit>();
                combatUnit.InitializeCombatStats(WolfDamage, WolfBiteCooldown, WolfReach);
                combatUnit.Team = UnitSpatialGrid.TeamNeutral;
                combatUnit.OnAttackStarted -= OnBite;
                combatUnit.OnAttackStarted += OnBite;
            }
            else if (animalType == AnimalType.Rabbit)
            {
                if (healthComponent != null) healthComponent.InitializeHealth(30);
                moveSpeed = 6.5f;
                threatDetectionRadius = 16.0f;
            }
            else // Deer
            {
                if (healthComponent != null) healthComponent.InitializeHealth(80);
                moveSpeed = 5.2f;
                threatDetectionRadius = 14.0f;
            }
        }

        private void CacheVisualNodes()
        {
            visualModel = transform.Find("VisualModel");
            if (visualModel == null) return;

            // Rest rotations are captured only when a joint is first found, never from an already animated pose.
            Transform neck = visualModel.Find("NeckPivot");
            if (neck != neckPivot && neck != null) neckRest = neck.localRotation;
            neckPivot = neck;
            Transform head = neckPivot != null ? neckPivot.Find("Head") : visualModel.Find("Head");
            if (head != headTransform && head != null) headRest = head.localRotation;
            headTransform = head;
            Transform tail = visualModel.Find("TailPivot");
            if (tail != tailPivot && tail != null) tailRest = tail.localRotation;
            tailPivot = tail;
            Transform el = headTransform != null ? headTransform.Find("Ear_L") : null, er = headTransform != null ? headTransform.Find("Ear_R") : null;
            if (el != earL && el != null) earLRest = el.localRotation;
            if (er != earR && er != null) earRRest = er.localRotation;
            earL = el; earR = er;
            Transform j = headTransform != null ? headTransform.Find("Jaw") : null; // the Blender wolf's lower jaw
            if (j != jaw && j != null) jawRest = j.localRotation;
            jaw = j;
            for (int i = 0; i < 4; i++)
            {
                legPivots[i] = visualModel.Find("LegPivot_" + i);
                knees[i] = legPivots[i] != null ? legPivots[i].Find("Knee_" + i) : null;
            }
            lastAnimPos = transform.position;
        }

        protected override void RegisterStates()
        {
            states[AIStateType.Idle] = new AnimalIdleState();
            states[AIStateType.Wander] = new AnimalWanderState();
            states[AIStateType.Flee] = new AnimalFleeState();
            states[AIStateType.Attack] = new AnimalFightState();

            ChangeState(AIStateType.Wander);
        }

        public void SetDetectedThreat(Transform threat)
        {
            detectedThreat = threat;
        }

        /// <summary>A blow: the wolf turns on whoever struck it, and the wolves nearby join in.</summary>
        private void OnHit(int damage)
        {
            if (!FightsBack || Health == null || !Health.IsAlive) return;
            CombatUnit attacker = Health.LastAttacker;
            HealthComponent attackerHp = attacker != null ? attacker.GetComponent<HealthComponent>() : null;
            if (attackerHp == null || !attackerHp.IsAlive || attackerHp == Health) return;
            Fight(attackerHp);
            int count = Physics.OverlapSphereNonAlloc(transform.position, HerdAlertRadius, overlapBuffer);
            for (int i = 0; i < count; i++)
            {
                PeacefulAnimalAI pack = overlapBuffer[i].GetComponentInParent<PeacefulAnimalAI>();
                if (pack != null && pack != this && pack.FightsBack && !pack.IsAngry && pack.Health != null && pack.Health.IsAlive) pack.Fight(attackerHp);
            }
        }

        /// <summary>Goes for this one (the wolf): bites it until one of them falls, it gets away or the anger passes.</summary>
        public void Fight(HealthComponent target)
        {
            if (!FightsBack || target == null) return;
            foe = target;
            angryUntil = Time.time + WolfAngerSeconds;
            if (CurrentStateType != AIStateType.Attack) ChangeState(AIStateType.Attack);
        }

        /// <summary>The fight is over: back to roaming round its home.</summary>
        public void CalmDown()
        {
            foe = null;
            angryUntil = float.NegativeInfinity;
        }

        private void OnBite() => biteStarted = Time.time;

        /// <summary>Switches to fleeing when a threat is near; true if it did.</summary>
        public bool FleeIfThreatened()
        {
            Transform threat = FindThreatNearby();
            if (threat == null) return false;
            SetDetectedThreat(threat);
            ChangeState(AIStateType.Flee);
            return true;
        }

        public Transform FindThreatNearby()
        {
            if (FightsBack) return null; // a wolf does not run
            if (cachedPlayer == null)
            {
                GameObject player = Managers.GameContext.Player;
                if (player != null) cachedPlayer = player.transform;
            }

            if (cachedPlayer != null)
            {
                float dist = Vector3.Distance(transform.position, cachedPlayer.position);
                if (dist <= threatDetectionRadius)
                {
                    return cachedPlayer;
                }
            }
            return null;
        }

        internal override bool CrowdWantsEveryFrame => true;
        protected internal override void CrowdEveryFrame(float dt) => AnimateProceduralVisuals(dt);

        /// <summary>Gait from the measured ground speed: phase advances one cycle per stride length.</summary>
        private void AnimateProceduralVisuals(float dt)
        {
            if (visualModel == null || dt <= 0f) return;

            Vector3 d = transform.position - lastAnimPos;
            d.y = 0f;
            lastAnimPos = transform.position;
            float measured = d.magnitude / dt;
            if (measured > 30f) measured = 0f; // teleport / respawn
            gaitSpeed = Mathf.Lerp(gaitSpeed, measured, 1f - Mathf.Exp(-8f * dt));

            float stride = animalType == AnimalType.Rabbit ? 0.7f : (animalType == AnimalType.Boar ? 0.9f : (animalType == AnimalType.Wolf ? 1.1f : 1.5f));
            gaitPhase = Mathf.Repeat(gaitPhase + dt * gaitSpeed / stride * Mathf.PI * 2f, Mathf.PI * 2f);
            grazeTimer += dt;
            ApplyGaitPose(gaitPhase, Mathf.Clamp01(gaitSpeed / 1.2f));
        }

        /// <summary>Freezes the animal at a gait phase (0..1) and movement amount (0 idle .. 1 moving); for previews.
        /// graze: 0 head up .. 1 head in the grass; below 0 the animal's own grazing cycle. snarl: the wolf's threat
        /// face 0..1 (below 0: as its anger has it).</summary>
        public void PoseGait(float phase01, float move, float graze = -1f, float snarl = -1f)
        {
            CacheVisualNodes();
            snarlOverride = snarl;
            ApplyGaitPose(phase01 * Mathf.PI * 2f, move, graze);
        }

        /// <summary>Freezes the animal standing with its head fully down in the grass; for previews.</summary>
        public void PoseGrazing()
        {
            CacheVisualNodes();
            ApplyGaitPose(0f, 0f, 1f);
        }

        private void ApplyGaitPose(float phase, float move, float grazeOverride = -1f)
        {
            bool rabbit = animalType == AnimalType.Rabbit;
            float swing = rabbit ? 40f : 28f;
            // A bite: the head lunges up and forward and snaps back (BiteSeconds); an angry wolf bares its teeth
            float bite = Time.time - biteStarted < BiteSeconds ? Mathf.Sin((Time.time - biteStarted) / BiteSeconds * Mathf.PI) : 0f;
            snarl = snarlOverride >= 0f ? snarlOverride
                : Mathf.MoveTowards(snarl, animalType == AnimalType.Wolf && IsAngry ? 1f : 0f, Time.deltaTime * 3f);
            float kneeAmp = rabbit ? 30f : 45f;

            for (int i = 0; i < 4; i++)
            {
                if (legPivots[i] == null) continue;
                // Trot: diagonal pairs (0+3, 1+2) in phase. Rabbit: bound, front pair vs hind pair.
                float off = rabbit ? (i < 2 ? 0f : Mathf.PI) : ((i == 0 || i == 3) ? 0f : Mathf.PI);
                float s = Mathf.Sin(phase + off);
                legPivots[i].localRotation = Quaternion.Euler(s * swing * move, 0f, 0f);
                if (knees[i] != null)
                {
                    float flex = Mathf.Max(0f, Mathf.Cos(phase + off)) * kneeAmp * move; // fold while the leg swings forward
                    knees[i].localRotation = Quaternion.Euler(flex, 0f, 0f);
                }
            }

            // Body: trot rises twice per cycle; rabbit hops in an arc and pitches with the jump
            float bob = rabbit ? Mathf.Max(0f, Mathf.Sin(phase)) * 0.16f : (0.5f - 0.5f * Mathf.Cos(2f * phase)) * (animalType == AnimalType.Boar ? 0.03f : 0.045f);
            visualModel.localPosition = new Vector3(0f, bob * move, 0f);
            float pitch = rabbit ? -Mathf.Sin(phase) * 10f * move : 0f;
            visualModel.localRotation = Quaternion.Euler(pitch, 0f, Mathf.Sin(phase) * 1.5f * move);

            if (neckPivot != null)
            {
                // Grazing when standing: the head goes down for a while, then up to look around
                float grazeCycle = grazeOverride >= 0f ? grazeOverride
                    : Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Mathf.Sin(grazeTimer * 0.45f + GetInstanceID() * 0.37f) * 1.6f));
                float grazeAngle = (animalType == AnimalType.Deer ? 85f : (animalType == AnimalType.Boar ? 22f : (animalType == AnimalType.Wolf ? 18f : 30f))) * grazeCycle;
                if (animalType == AnimalType.Wolf && IsAngry) grazeAngle = 8f; // head low and forward, no sniffing about
                float walkNod = Mathf.Sin(2f * phase) * 4f;
                float sniff = animalType == AnimalType.Boar ? Mathf.Sin(Time.time * 11f) * Mathf.Max(0f, Mathf.Sin(Time.time * 0.7f + GetInstanceID())) * 2.5f * (1f - move) : 0f;
                // A wolf carries its head low, a predator's carriage (on top of its rest pose, standing and trotting)
                float carriage = animalType == AnimalType.Wolf ? 16f : 0f;
                neckPivot.localRotation = neckRest * Quaternion.Euler(Mathf.Lerp(grazeAngle + sniff, walkNod, move) + carriage - 22f * bite, 0f, 0f);
                // The neck alone does not bring the muzzle to the grass: the head tips down as well (deer, hare)
                if (animalType != AnimalType.Boar && headTransform != null)
                    headTransform.localRotation = headRest * Quaternion.Euler((animalType == AnimalType.Deer ? 22f : (animalType == AnimalType.Wolf ? 10f : 26f)) * grazeCycle * (1f - move) + 14f * bite + 0.5f * carriage, 0f, 0f);
            }

            if (jaw != null)
            {
                // Snarling the mouth is a little open over the fangs, with a growl's tremble; a bite opens it wide
                float growl = Mathf.Sin(Time.time * 9f + GetInstanceID()) * 1.2f * snarl;
                jaw.localRotation = jawRest * Quaternion.Euler(10f * snarl + growl + 26f * bite, 0f, 0f);
            }

            if (tailPivot != null)
            {
                tailPivot.localRotation = tailRest * Quaternion.Euler(0f, Mathf.Sin(Time.time * 7f + GetInstanceID()) * 15f * (0.4f + move), 0f);
            }

            if (earL != null && earR != null)
            {
                // Ears: an occasional flick each (independent timing), laid back while running
                float t = Time.time + GetInstanceID() * 0.37f;
                float flickL = EarFlick(t), flickR = EarFlick(t * 1.13f + 2.1f);
                // a snarling wolf pins them flat back and out, and stops flicking them
                float calm = 1f - snarl, back = Mathf.Max(28f * move, 48f * snarl);
                earL.localRotation = earLRest * Quaternion.Euler(-back - 22f * flickL * calm, 0f, 14f * flickL * calm + 10f * snarl);
                earR.localRotation = earRRest * Quaternion.Euler(-back - 22f * flickR * calm, 0f, -14f * flickR * calm - 10f * snarl);
            }
        }

        // ------------------------------------------------------------------ death

        /// <summary>How long the fall onto the side takes, and the little settle after it hits the ground.</summary>
        public const float FallSeconds = 0.55f, SettleSeconds = 0.35f;
        /// <summary>How long the wolf's bite lunge of the head takes.</summary>
        private const float BiteSeconds = 0.3f;
        private bool fallen;
        /// <summary>Fallen (or falling) onto its side.</summary>
        public bool HasFallen => fallen;

        /// <summary>
        /// Shot or cut down it falls onto its side away from its killer (the corpse then lies and sinks, UnitCorpse); before,
        /// the animation just stopped and it stood dead on its legs.
        /// </summary>
        private void OnDied()
        {
            if (fallen || visualModel == null) return;
            fallen = true;
            Combat.CombatUnit killer = Health != null ? Health.LastAttacker : null;
            float side = killer != null
                ? (Vector3.Dot(transform.right, transform.position - killer.transform.position) >= 0f ? 1f : -1f)
                : ((GetInstanceID() & 1) == 0 ? 1f : -1f);
            StartCoroutine(Collapse(side)); // (runs on though the corpse switches this component off)
        }

        /// <summary>Killed by the player's side: its meat goes to the nearest settlement's stock (a campaign has food rules).</summary>
        private void GiveFood()
        {
            Combat.CombatUnit killer = Health != null ? Health.LastAttacker : null;
            if (killer == null || killer.Team != UnitSpatialGrid.TeamPlayer || !Resources.ResourceManager.FoodRules) return;
            Resources.ResourceManager rm = Resources.ResourceManager.Instance;
            if (rm == null) return;
            rm.For(transform.position).AddFood(BattleOfAges.Combat.GameBalance.FoodPerAnimal);
            UI.StrategyHud.Notify($"+{BattleOfAges.Combat.GameBalance.FoodPerAnimal:0} їжі");
        }

        /// <summary>How far the body reaches to that side of its middle (the edge it rolls over), in the animal's frame.</summary>
        private float SideExtent(float side)
        {
            float reach = 0.1f;
            foreach (MeshFilter mf in visualModel.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                Bounds b = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    Vector3 local = transform.InverseTransformPoint(mf.transform.TransformPoint(c));
                    reach = Mathf.Max(reach, local.x * side);
                }
            }
            return reach;
        }

        private System.Collections.IEnumerator Collapse(float side)
        {
            visualModel.localPosition = Vector3.zero;
            visualModel.localRotation = Quaternion.identity;
            Vector3 edge = new Vector3(SideExtent(side) * side, 0f, 0f);
            var legStart = new Quaternion[4];
            var kneeStart = new Quaternion[4];
            for (int i = 0; i < 4; i++)
            {
                legStart[i] = legPivots[i] != null ? legPivots[i].localRotation : Quaternion.identity;
                kneeStart[i] = knees[i] != null ? knees[i].localRotation : Quaternion.identity;
            }
            Quaternion neckStart = neckPivot != null ? neckPivot.localRotation : Quaternion.identity;
            for (float t = 0f; t <= FallSeconds + SettleSeconds; t += Time.deltaTime)
            {
                float k = Mathf.Clamp01(t / FallSeconds);
                k *= k; // it drops faster and faster, as a falling body does
                float settle = t > FallSeconds ? Mathf.Sin((t - FallSeconds) / SettleSeconds * Mathf.PI) * 0.05f : 0f;
                Quaternion roll = Quaternion.Euler(0f, 0f, -90f * side * (k - settle)); // that side down
                visualModel.localRotation = roll;
                visualModel.localPosition = edge + roll * -edge; // over the edge of the body, so it lies on the ground
                float relax = Mathf.Clamp01(t / (FallSeconds + SettleSeconds));
                for (int i = 0; i < 4; i++)
                {
                    // the legs go limp: the front ones a little forward, the hind ones back, the knees half bent
                    if (legPivots[i] != null) legPivots[i].localRotation = Quaternion.Slerp(legStart[i], Quaternion.Euler(i < 2 ? -14f : 18f, 0f, 0f), relax);
                    if (knees[i] != null) knees[i].localRotation = Quaternion.Slerp(kneeStart[i], Quaternion.Euler(i < 2 ? 30f : 20f, 0f, 0f), relax);
                }
                if (neckPivot != null) neckPivot.localRotation = Quaternion.Slerp(neckStart, neckRest * Quaternion.Euler(18f, 0f, 0f), relax); // the head down
                yield return null;
            }
            visualModel.localRotation = Quaternion.Euler(0f, 0f, -90f * side);
            visualModel.localPosition = edge + visualModel.localRotation * -edge;
        }

        /// <summary>0 most of the time, a quick 0..1..0 twitch for a quarter second every ~3.7 s.</summary>
        private static float EarFlick(float t)
        {
            float c = Mathf.Repeat(t, 3.7f);
            return c < 0.25f ? Mathf.Sin(c / 0.25f * Mathf.PI) : 0f;
        }

        public void AlertNearbyHerd(Transform threat)
        {
            if (threat == null) return;
            int count = Physics.OverlapSphereNonAlloc(transform.position, HerdAlertRadius, overlapBuffer);
            for (int i = 0; i < count; i++)
            {
                PeacefulAnimalAI herdAnimal = overlapBuffer[i].GetComponentInParent<PeacefulAnimalAI>();
                if (herdAnimal != null && herdAnimal != this && !herdAnimal.FightsBack && herdAnimal.CurrentStateType != AIStateType.Flee)
                {
                    herdAnimal.SetDetectedThreat(threat);
                    herdAnimal.ChangeState(AIStateType.Flee);
                }
            }
        }
    }

    public class AnimalIdleState : IAIState
    {
        public AIStateType StateType => AIStateType.Idle;
        private float idleDuration;
        private float idleTimer;

        public void Enter(AIBaseController controller)
        {
            controller.StopMovement();
            idleDuration = Random.Range(2.5f, 6.0f);
            idleTimer = 0f;
        }

        public void UpdateState(AIBaseController controller, float deltaTime)
        {
            PeacefulAnimalAI animal = controller as PeacefulAnimalAI;
            if (animal == null) return;

            if (animal.FleeIfThreatened()) return;

            idleTimer += deltaTime;
            if (idleTimer >= idleDuration)
            {
                animal.ChangeState(AIStateType.Wander);
            }
        }

        public void Exit(AIBaseController controller) { }
    }

    public class AnimalWanderState : IAIState
    {
        public AIStateType StateType => AIStateType.Wander;
        private float wanderTimer;
        private float maxWanderDuration = 10f;

        public void Enter(AIBaseController controller)
        {
            PeacefulAnimalAI animal = controller as PeacefulAnimalAI;
            if (animal == null) return;

            Vector2 randomCircle = Random.insideUnitCircle * animal.WanderRadius;
            Vector3 targetPos = animal.SpawnOrigin + new Vector3(randomCircle.x, 0f, randomCircle.y);
            targetPos.y = RtsUnit.GetTerrainHeight(targetPos);

            animal.SetMoveDestination(targetPos);
            wanderTimer = 0f;
        }

        public void UpdateState(AIBaseController controller, float deltaTime)
        {
            PeacefulAnimalAI animal = controller as PeacefulAnimalAI;
            if (animal == null) return;

            if (animal.FleeIfThreatened()) return;

            wanderTimer += deltaTime;
            // HasDestination is cleared by the movement code on (horizontal) arrival; a 3D distance
            // check here could never succeed on slopes where pivot and terrain height differ.
            if (!animal.HasDestination || wanderTimer >= maxWanderDuration)
            {
                animal.ChangeState(AIStateType.Idle);
            }
        }

        public void Exit(AIBaseController controller) { }
    }

    public class AnimalFleeState : IAIState
    {
        public AIStateType StateType => AIStateType.Flee;
        private float fleeRepathTimer;

        public void Enter(AIBaseController controller)
        {
            PeacefulAnimalAI animal = controller as PeacefulAnimalAI;
            if (animal != null && animal.DetectedThreat != null)
            {
                animal.AlertNearbyHerd(animal.DetectedThreat);
            }
            RepathFlee(controller);
            fleeRepathTimer = 0f;
        }

        public void UpdateState(AIBaseController controller, float deltaTime)
        {
            PeacefulAnimalAI animal = controller as PeacefulAnimalAI;
            if (animal == null) return;

            Transform threat = ResolveThreat(animal);
            if (threat == null)
            {
                animal.ChangeState(AIStateType.Idle);
                return;
            }

            float distToThreat = Vector3.Distance(animal.transform.position, threat.position);
            if (distToThreat >= animal.SafeDistance)
            {
                animal.SetDetectedThreat(null);
                animal.ChangeState(AIStateType.Idle);
                return;
            }

            fleeRepathTimer += deltaTime;
            if (fleeRepathTimer >= 0.5f)
            {
                fleeRepathTimer = 0f;
                RepathFlee(controller);
            }
        }

        private void RepathFlee(AIBaseController controller)
        {
            PeacefulAnimalAI animal = controller as PeacefulAnimalAI;
            if (animal == null) return;

            Transform threat = ResolveThreat(animal);
            if (threat == null) return;

            Vector3 fleeDir = (animal.transform.position - threat.position).normalized;
            if (fleeDir == Vector3.zero) fleeDir = Random.insideUnitSphere;
            fleeDir.y = 0;
            fleeDir.Normalize();

            Vector3 fleeTarget = animal.transform.position + fleeDir * 20.0f;
            fleeTarget.y = RtsUnit.GetTerrainHeight(fleeTarget);

            animal.SetMoveDestination(fleeTarget);
        }

        // Explicit == null instead of '??': the C# null-coalescing operator bypasses Unity's
        // destroyed-object check and would return a destroyed Transform.
        private static Transform ResolveThreat(PeacefulAnimalAI animal)
        {
            Transform threat = animal.DetectedThreat;
            return threat != null ? threat : animal.FindThreatNearby();
        }

        public void Exit(AIBaseController controller) { }
    }

    /// <summary>
    /// The wolf's fight: runs at its foe, bites when in reach (CombatUnit: wind-up, cooldown), stands facing it between
    /// bites; ends when either falls, the foe is WolfGiveUpDistance away, or WolfAngerSeconds pass with no new blow.
    /// </summary>
    public class AnimalFightState : IAIState
    {
        public AIStateType StateType => AIStateType.Attack;
        private float repathTimer;

        public void Enter(AIBaseController controller) { repathTimer = 0f; }

        public void UpdateState(AIBaseController controller, float deltaTime)
        {
            PeacefulAnimalAI wolf = controller as PeacefulAnimalAI;
            if (wolf == null) return;
            HealthComponent foe = wolf.Foe;
            if (!wolf.IsAngry || foe == null || foe.DistanceFrom(wolf.transform.position) > PeacefulAnimalAI.WolfGiveUpDistance)
            {
                wolf.CalmDown();
                wolf.ChangeState(AIStateType.Idle);
                return;
            }

            Vector3 to = foe.transform.position - wolf.transform.position;
            to.y = 0f;
            float dist = foe.DistanceFrom(wolf.transform.position);
            if (dist <= PeacefulAnimalAI.WolfReach)
            {
                wolf.StopMovement();
                if (to.sqrMagnitude > 0.01f)
                    wolf.transform.rotation = Quaternion.Slerp(wolf.transform.rotation, Quaternion.LookRotation(to), 12f * deltaTime);
                CombatUnit jaws = wolf.Combat;
                if (jaws != null && jaws.CanAttack) jaws.TryAttack(foe);
                return;
            }

            repathTimer -= deltaTime;
            if (repathTimer <= 0f || !wolf.HasDestination)
            {
                repathTimer = 0.25f;
                wolf.SetMoveDestination(foe.transform.position); // (movement stops its stopping distance short of it: within reach)
            }
        }

        public void Exit(AIBaseController controller) { }
    }
}
