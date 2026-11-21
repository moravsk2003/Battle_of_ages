using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.RTS;
using BattleOfAges.Utils;

namespace BattleOfAges.AI
{
    /// <summary>
    /// An envoy in the player's reception hall (docs/GAME_DESIGN.md §22.12): a real person with its kingdom's banner. It comes
    /// in from the road through the door, stands before the dais facing the door until the hero speaks to it (E: UI.EnvoyOfferUI)
    /// or its time runs out, then walks out and is gone. No side fights it (it is in no unit grid), but the hero can strike it
    /// down - and every kingdom remembers that (Diplomacy.EnvoyKilled). Its offer lives in Diplomacy's state (DiplomacyEnvoy):
    /// the person is only that record's body, made again after a load.
    /// </summary>
    public sealed class EnvoyUnit : MonoBehaviour
    {
        private static readonly List<EnvoyUnit> all = new List<EnvoyUnit>();
        public static IReadOnlyList<EnvoyUnit> All => all;
        private static float syncClock;

        public int EnvoyId { get; private set; }
        /// <summary>Standing in the hall, its offer still open: the hero can speak to it.</summary>
        public bool Waiting => arrived && !leaving && Diplomacy.Envoy(EnvoyId) is DiplomacyEnvoy e && e.Waiting;
        public DiplomacyEnvoy Record => Diplomacy.Envoy(EnvoyId);

        private readonly List<Vector3> way = new List<Vector3>();
        private int next;
        private bool arrived, leaving;
        private Vector3 facing;
        private float floor;
        private HealthComponent health;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { all.Clear(); syncClock = 0f; }

        private void OnEnable() { if (!all.Contains(this)) all.Add(this); }
        private void OnDisable() => all.Remove(this);

        /// <summary>
        /// Twice a second (WorldClockDriver): every envoy waiting for the player has its body in the hall, and a body whose
        /// offer is gone (answered, run out, the hall lost) walks out.
        /// </summary>
        public static void Sync(float dt)
        {
            syncClock -= dt;
            if (syncClock > 0f) return;
            syncClock = 0.5f;
            if (!Diplomacy.Active && all.Count == 0) return;
            ReceptionHallNode hall = ReceptionHallNode.Current;
            foreach (DiplomacyEnvoy e in Diplomacy.State.Envoys)
            {
                if (!e.Waiting || e.To != UnitSpatialGrid.TeamPlayer || hall == null) continue;
                bool there = false;
                foreach (EnvoyUnit u in all) if (u != null && u.EnvoyId == e.Id) { there = true; break; }
                if (!there) Spawn(e, hall);
            }
            foreach (EnvoyUnit u in all.ToArray())
                if (u != null && !u.leaving && (hall == null || u.Record == null || !u.Record.Waiting)) u.Leave();
        }

        /// <summary>The way in: from the road in front of the door, through it, to the dais (the hall's frame: its door is at −Z).</summary>
        public static List<Vector3> WayIn(ReceptionHallNode hall)
        {
            Transform t = hall.transform;
            float hl = ZoneBuildingBuilder.HallLength * 0.5f, floor = t.position.y + 0.32f;
            Vector3 Ground(Vector3 local) { Vector3 p = t.TransformPoint(local); p.y = RtsUnit.GetTerrainHeight(p); return p; }
            Vector3 Floor(Vector3 local) { Vector3 p = t.TransformPoint(local); p.y = floor; return p; }
            return new List<Vector3>
            {
                Ground(new Vector3(0f, 0f, -hl - 30f)),
                Ground(new Vector3(0f, 0f, -hl - 3f)),
                Floor(new Vector3(0f, 0f, -hl + 1.5f)),
                Floor(new Vector3(0f, 0f, hl - 6f))
            };
        }

        public static EnvoyUnit Spawn(DiplomacyEnvoy e, ReceptionHallNode hall)
        {
            List<Vector3> way = WayIn(hall);
            var go = new GameObject("Envoy_" + Diplomacy.NameOf(e.From));
            go.transform.position = way[0];
            CapsuleCollider body = go.AddComponent<CapsuleCollider>();
            body.center = new Vector3(0f, 1f, 0f);
            body.height = 2f;
            body.radius = 0.4f;
            HealthComponent hp = go.AddComponent<HealthComponent>();
            hp.InitializeHealth(150);
            EnvoyUnit u = go.AddComponent<EnvoyUnit>();
            u.EnvoyId = e.Id;
            u.health = hp;
            u.way.AddRange(way);
            u.facing = -hall.transform.forward;
            u.floor = way[way.Count - 1].y;
            hp.OnDeath += u.Died;
            if (Application.isPlaying)
            {
                GameObject visual = HumanoidModelBuilder.CreateHumanoidModel(HumanoidModelBuilder.HumanType.Villager, "VisualModel");
                visual.transform.SetParent(go.transform, false);
                Banner(go.transform, TeamMarkers.SideColour(e.From));
            }
            return u;
        }

        /// <summary>A short staff with its kingdom's colours, over the shoulder: whose envoy it is, seen from the door.</summary>
        private static void Banner(Transform body, Color colour)
        {
            GameObject pole = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(pole.GetComponent<Collider>());
            pole.name = "EnvoyStaff";
            pole.transform.SetParent(body, false);
            pole.transform.localPosition = new Vector3(0.35f, 1.4f, -0.1f);
            pole.transform.localScale = new Vector3(0.05f, 2.4f, 0.05f);
            pole.GetComponent<Renderer>().sharedMaterial = RuntimeShaders.UnlitMaterial(new Color(0.35f, 0.24f, 0.14f));
            GameObject cloth = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(cloth.GetComponent<Collider>());
            cloth.name = "EnvoyBanner";
            cloth.transform.SetParent(body, false);
            cloth.transform.localPosition = new Vector3(0.35f, 2.25f, -0.38f);
            cloth.transform.localScale = new Vector3(0.03f, 0.7f, 0.55f);
            cloth.GetComponent<Renderer>().sharedMaterial = RuntimeShaders.UnlitMaterial(colour);
        }

        /// <summary>Its offer is gone: back the way it came, and away.</summary>
        public void Leave()
        {
            if (leaving) return;
            leaving = true;
            arrived = false;
            List<Vector3> back = new List<Vector3>(way);
            back.Reverse();
            way.Clear();
            way.Add(transform.position);
            way.AddRange(back);
            next = 1;
        }

        private void Died()
        {
            CombatUnit killer = health != null ? health.LastAttacker : null;
            // (nobody else fights it: whoever struck it down was the player's side)
            if (killer == null || killer.Team == UnitSpatialGrid.TeamPlayer)
                Net.CommandBus.Submit(new Net.DiplomacyCommand { Action = Net.DiplomacyCommand.KillEnvoy, Envoy = EnvoyId }); // (a guest's goes to its host)
            leaving = true;
            Destroy(gameObject, 3f);
        }

        private void Update()
        {
            if (health != null && !health.IsAlive) return;
            if (next >= way.Count)
            {
                if (leaving) { Destroy(gameObject); return; }
                arrived = true;
                if (facing.sqrMagnitude > 0.01f) transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(facing), 4f * Time.deltaTime);
                return;
            }
            Vector3 to = way[next], p = transform.position;
            Vector3 flat = to - p;
            flat.y = 0f;
            float step = GameBalance.EnvoyWalkSpeed * Time.deltaTime;
            if (flat.magnitude <= step) { transform.position = to; next++; return; }
            Vector3 dir = flat.normalized;
            p += dir * step;
            p.y = ReceptionHallNode.IsHallAt(p.x, p.z) ? floor : RtsUnit.GetTerrainHeight(p); // the floor inside, the land outside
            transform.position = p;
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(dir), 8f * Time.deltaTime);
        }
    }
}
