using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Utils;

namespace BattleOfAges.Combat
{
    /// <summary>
    /// An artifact (or a shard) lying on the ground (docs/GAME_DESIGN.md §9.3). A whole artifact keeps to its fallen
    /// hero's kingdom: nobody may take it during the interregnum, then only the new hero; if that hero dies without it
    /// (or the kingdom is over), nobody may take it any more and it turns into a shard, which anyone may pick up.
    /// </summary>
    public sealed class ArtifactPickup : MonoBehaviour
    {
        private const float PickupDistance = 2.5f, CheckInterval = 0.25f;
        private static readonly List<ArtifactPickup> active = new List<ArtifactPickup>();
        public static IReadOnlyList<ArtifactPickup> Active => active;

        [SerializeField] private ArtifactType type;
        [SerializeField] private bool isShard;
        private HeroSuccession owner; // the kingdom it keeps to (null: free)
        private float checkTimer, baseY;
        private Transform visual;

        public ArtifactType Type => type;
        public bool IsShard => isShard;
        public HeroSuccession Owner => owner;

        // ---- a game with others (Net/NetArtifacts.cs): each machine tells the others what fell on it, the host says who takes it
        /// <summary>Its number in the session (0: not told yet).</summary>
        [System.NonSerialized] public int NetId;
        /// <summary>Shown here for the machine that made it (a player's hero fell there, or the host's king): not saved here.</summary>
        [System.NonSerialized] public bool Remote;
        /// <summary>A shown whole artifact: the player whose kingdom it waits for (-1: anyone's).</summary>
        [System.NonSerialized] public int RemoteOwner = -1;
        /// <summary>
        /// Set in a game with others: a hero here wants it. True: the host decides (asked, or taken there and told). False: taken
        /// here at once (no session).
        /// </summary>
        public static System.Func<ArtifactPickup, HeroSuccession, bool> AskToTake;
        /// <summary>Taken here by a hero (the host tells the others it is gone).</summary>
        public static event System.Action<ArtifactPickup> TakenHere;
        private float askedUntil;

        public static ArtifactPickup Spawn(ArtifactType type, Vector3 position, bool shard, HeroSuccession owner)
        {
            var go = new GameObject(shard ? "ArtifactShard" : "Artifact");
            go.transform.position = position;
            var p = go.AddComponent<ArtifactPickup>();
            p.type = type;
            p.owner = shard ? null : owner;
            p.baseY = position.y;
            p.SetShard(shard);
            return p;
        }

        /// <summary>Who may take it now.</summary>
        public bool MayTake(HeroSuccession taker)
        {
            if (isShard) return true;
            if (Remote) return RemoteOwner < 0; // another player's: only its own next hero, on its machine
            if (owner == null) return true;
            if (owner.InInterregnum) return false;  // nobody during the interregnum
            return taker == owner;                  // only the new hero of that kingdom
        }

        private void OnEnable()
        {
            active.Add(this);
            HeroSuccession.HeroDied += OnHeroDied;
            HeroSuccession.GameOver += OnKingdomOver;
        }

        private void OnDisable()
        {
            active.Remove(this);
            HeroSuccession.HeroDied -= OnHeroDied;
            HeroSuccession.GameOver -= OnKingdomOver;
        }

        // The new hero died without taking it, or there is no hero left: nobody may take it whole any more
        private void OnHeroDied(HeroSuccession s, Vector3 where) { if (!isShard && s == owner && Time.time > spawnTime) SetShard(true); }
        private void OnKingdomOver(HeroSuccession s) { if (!isShard && s == owner) SetShard(true); }

        private float spawnTime;

        private void Start() => spawnTime = Time.time;

        /// <summary>Its machine says nobody may take it whole any more.</summary>
        public void TurnShard() { if (!isShard) SetShard(true); }

        private void SetShard(bool shard)
        {
            isShard = shard;
            if (shard) owner = null;
            name = shard ? "ArtifactShard" : "Artifact";
            if (visual != null) Destroy(visual.gameObject);
            Material look = RuntimeShaders.UnlitMaterial(Artifacts.Tier(type) == ArtifactTier.WorldChanging ? new Color(0.8f, 0.2f, 1f)
                                                       : Artifacts.Tier(type) == ArtifactTier.Legendary ? new Color(1f, 0.75f, 0.2f)
                                                       : new Color(0.6f, 0.9f, 1f));
            if (look == null) return; // still picked up, just not drawn
            GameObject v = GameObject.CreatePrimitive(shard ? PrimitiveType.Cube : PrimitiveType.Sphere);
            v.name = "Look";
            Collider c = v.GetComponent<Collider>();
            if (c != null) { if (Application.isPlaying) Destroy(c); else DestroyImmediate(c); }
            v.transform.SetParent(transform, false);
            v.transform.localScale = Vector3.one * (shard ? 0.3f : 0.45f);
            var r = v.GetComponent<MeshRenderer>();
            r.sharedMaterial = look;
            visual = v.transform;
        }

        private void Update()
        {
            if (visual != null)
            {
                visual.localPosition = Vector3.up * (1f + 0.15f * Mathf.Sin(Time.time * 2f));
                visual.Rotate(0f, 90f * Time.deltaTime, 0f);
            }
            checkTimer -= Time.deltaTime;
            if (checkTimer > 0f) return;
            checkTimer = CheckInterval;

            // Heroes (the player's for now) pick it up by walking over it
            foreach (HeroSuccession hero in HeroSuccession.All)
            {
                if (hero == null || hero.InInterregnum || hero.IsGameOver) continue;
                Vector3 d = hero.transform.position - transform.position;
                d.y = 0f;
                if (d.sqrMagnitude > PickupDistance * PickupDistance || !MayTake(hero)) continue;
                if (AskToTake != null)
                {
                    if (Time.time < askedUntil) return; // the host has not answered yet
                    askedUntil = Time.time + 2f;
                    if (AskToTake(this, hero)) return;
                }
                TakeBy(hero);
                return;
            }
        }

        public void TakeBy(HeroSuccession hero)
        {
            if (!Give(hero, type, isShard, transform.position)) return;
            TakenHere?.Invoke(this);
            Destroy(gameObject);
        }

        /// <summary>Puts it in the hero's bag, with its sound and line (also for one the host gave this machine's hero). False: no bag.</summary>
        public static bool Give(HeroSuccession hero, ArtifactType type, bool shard, Vector3 where)
        {
            HeroArtifacts bag = hero != null ? hero.GetComponent<HeroArtifacts>() : null;
            if (bag == null) return false;
            if (shard) bag.AddShard(type);
            else bag.Add(type);
            HeroClass cls = bag.TryGetComponent(out HeroProgress bearer) ? bearer.Class : HeroClass.None;
            UI.GameSound.At(UI.GameSound.Kind.Artifact, where);
            UI.StrategyHud.Notify(shard ? $"Осколок: {Artifacts.Name(type, cls)}" : $"Артефакт: {Artifacts.Name(type, cls)}");
            return true;
        }
    }
}
