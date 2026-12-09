using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;

namespace BattleOfAges.Net
{
    /// <summary>An artifact or a shard on the ground, as the others are told of it; Gone: taken (by Taker, a player; -1: none) or no more.</summary>
    [Serializable]
    public sealed class NetArtifact
    {
        public int Id, Type, Owner = -1, Taker = -1;
        public Vector3 Position;
        public bool Shard, Gone;
    }

    /// <summary>
    /// Artifacts on the ground in a game with others (docs/GAME_DESIGN.md §9.3): one falls on the machine where its hero (or the
    /// host's king) died, and that machine tells the others, which show it (ArtifactPickup.Remote, not saved there). Its machine
    /// also tells when it turns into a shard or goes. Who takes it is the host's word, so two heroes never take one: a guest's
    /// hero asks, the host gives it to the first who asks and may (a shard: anyone; a whole one: the player whose kingdom it
    /// waits for) and tells everyone it is gone, and to whom. The host's own hero takes at once and the host tells the rest.
    /// </summary>
    public sealed partial class NetSession
    {
        public const byte ArtifactMessage = 28, ArtifactTakeMessage = 29;
        /// <summary>Numbers this machine gives its own: (player + 1) in the high bits, a count in the low 20.</summary>
        private static int artifactCount;
        /// <summary>This machine's own, as last told to the others, by number.</summary>
        private readonly Dictionary<int, NetArtifact> artifactsTold = new Dictionary<int, NetArtifact>();
        private readonly Dictionary<int, ArtifactPickup> artifactsMine = new Dictionary<int, ArtifactPickup>();
        /// <summary>A guest: which of its heroes asked for which.</summary>
        private readonly Dictionary<int, HeroSuccession> artifactAsked = new Dictionary<int, HeroSuccession>();

        /// <summary>Others' artifacts and shards shown here (tests).</summary>
        public static int RemoteArtifactCount
        {
            get
            {
                int n = 0;
                foreach (ArtifactPickup p in ArtifactPickup.Active) if (p != null && p.Remote) n++;
                return n;
            }
        }

        private static int OriginOf(int id) => (id >> 20) - 1;

        private void ListenArtifacts()
        {
            ArtifactPickup.AskToTake = AskToTakeArtifact;
            ArtifactPickup.TakenHere -= OnArtifactTakenHere;
            ArtifactPickup.TakenHere += OnArtifactTakenHere;
        }

        private void StopListeningArtifacts()
        {
            ArtifactPickup.AskToTake = null;
            ArtifactPickup.TakenHere -= OnArtifactTakenHere;
            foreach (ArtifactPickup p in new List<ArtifactPickup>(ArtifactPickup.Active))
                if (p != null && p.Remote) { p.gameObject.SetActive(false); Destroy(p.gameObject); }
        }

        private NetArtifact Describe(ArtifactPickup p) => new NetArtifact
        {
            Id = p.NetId, Type = (int)p.Type, Position = p.transform.position, Shard = p.IsShard,
            Owner = p.IsShard ? -1 : p.Remote ? p.RemoteOwner : p.Owner != null ? playerId : -1
        };

        /// <summary>Each WorldSeconds: what fell here, turned into a shard or went without a hero taking it (a load) is told.</summary>
        private void TellArtifacts()
        {
            foreach (ArtifactPickup p in ArtifactPickup.Active)
            {
                if (p == null || p.Remote) continue;
                if (p.NetId == 0) p.NetId = ((playerId + 1) << 20) | (++artifactCount & 0xFFFFF);
                if (artifactsTold.TryGetValue(p.NetId, out NetArtifact was) && was.Shard == p.IsShard) continue;
                NetArtifact told = Describe(p);
                artifactsTold[p.NetId] = told;
                artifactsMine[p.NetId] = p;
                BroadcastText(ArtifactMessage, JsonUtility.ToJson(told));
            }
            List<int> gone = null;
            foreach (KeyValuePair<int, ArtifactPickup> kv in artifactsMine)
                if (kv.Value == null || !kv.Value.isActiveAndEnabled) (gone ?? (gone = new List<int>())).Add(kv.Key);
            if (gone == null) return;
            foreach (int id in gone)
            {
                artifactsTold.Remove(id);
                artifactsMine.Remove(id);
                BroadcastText(ArtifactMessage, JsonUtility.ToJson(new NetArtifact { Id = id, Gone = true }));
            }
        }

        /// <summary>A new guest: what lies on the ground now (not its own: it has none here yet).</summary>
        private void SendArtifactsTo(int peer)
        {
            foreach (ArtifactPickup p in ArtifactPickup.Active)
                if (p != null && p.NetId != 0 && OriginOf(p.NetId) != peer) Send(peer, ArtifactMessage, JsonUtility.ToJson(Describe(p)));
        }

        /// <summary>The host: a guest has gone, and what fell on its machine with it (it comes back from its save).</summary>
        private void ForgetArtifactsOf(int peer)
        {
            foreach (ArtifactPickup p in new List<ArtifactPickup>(ArtifactPickup.Active))
            {
                if (p == null || !p.Remote || OriginOf(p.NetId) != peer) continue;
                BroadcastText(ArtifactMessage, JsonUtility.ToJson(new NetArtifact { Id = p.NetId, Gone = true }));
                p.gameObject.SetActive(false);
                Destroy(p.gameObject);
            }
        }

        /// <summary>A hero here wants one: the host takes it at once; a guest asks the host (true: wait for its word).</summary>
        private bool AskToTakeArtifact(ArtifactPickup p, HeroSuccession hero)
        {
            if (link == null || !basePlaced || link.IsHost) return false;
            if (p.NetId == 0) return true; // not told yet (within WorldSeconds): the host does not know it
            artifactAsked[p.NetId] = hero;
            Send(0, ArtifactTakeMessage, JsonUtility.ToJson(new NetArtifact { Id = p.NetId }));
            return true;
        }

        /// <summary>The host's hero has taken one: gone for everyone (its machine's too, if it was a guest's).</summary>
        private void OnArtifactTakenHere(ArtifactPickup p)
        {
            if (link == null || p.NetId == 0) return; // never told: nobody else shows it
            artifactsTold.Remove(p.NetId);
            artifactsMine.Remove(p.NetId);
            NetArtifact told = Describe(p);
            told.Gone = true;
            told.Taker = playerId;
            BroadcastText(ArtifactMessage, JsonUtility.ToJson(told));
        }

        private static ArtifactPickup FindArtifact(int id)
        {
            if (id == 0) return null;
            foreach (ArtifactPickup p in ArtifactPickup.Active) if (p != null && p.NetId == id) return p;
            return null;
        }

        private void ReceiveArtifact(int peer, byte[] data, int length)
        {
            NetArtifact a = JsonUtility.FromJson<NetArtifact>(System.Text.Encoding.UTF8.GetString(data, 1, length - 1));
            if (a == null) return;
            if (data[0] == ArtifactTakeMessage)
            {
                if (link.IsHost) GiveArtifact(peer, a.Id);
                return;
            }
            if (link.IsHost) link.SendOthers(peer, NetChannel.Reliable, data, length); // passed on to the rest
            ArtifactPickup here = FindArtifact(a.Id);
            if (a.Gone)
            {
                artifactsTold.Remove(a.Id);
                artifactsMine.Remove(a.Id);
                bool mine = a.Taker >= 0 && a.Taker == playerId && !link.IsHost;
                if (here != null)
                {
                    if (mine) { a.Type = (int)here.Type; a.Shard = here.IsShard; a.Position = here.transform.position; }
                    here.gameObject.SetActive(false); // (off the list at once: no hero here takes it this frame)
                    Destroy(here.gameObject);
                }
                if (mine)
                {
                    artifactAsked.TryGetValue(a.Id, out HeroSuccession hero);
                    if (hero == null && Managers.GameContext.Player != null) hero = Managers.GameContext.Player.GetComponent<HeroSuccession>();
                    ArtifactPickup.Give(hero, (ArtifactType)a.Type, a.Shard, a.Position);
                }
                artifactAsked.Remove(a.Id);
                return;
            }
            if (here == null)
            {
                if (OriginOf(a.Id) == playerId) return; // this machine's own, gone here already
                here = ArtifactPickup.Spawn((ArtifactType)a.Type, a.Position, a.Shard, null);
                here.NetId = a.Id;
                here.Remote = true;
            }
            if (!here.Remote) return;
            here.RemoteOwner = a.Shard ? -1 : a.Owner;
            if (a.Shard) here.TurnShard();
        }

        /// <summary>
        /// The host: a guest's hero asks for one. The first who may gets it (a shard: anyone; a whole one: free, or the player whose
        /// kingdom it waits for); a later ask finds it gone and is not answered (the guest has heard it is gone).
        /// </summary>
        private void GiveArtifact(int peer, int id)
        {
            ArtifactPickup p = FindArtifact(id);
            if (p == null) return;
            bool may = p.IsShard || (p.Remote ? p.RemoteOwner < 0 || p.RemoteOwner == peer : p.Owner == null);
            if (!may) return;
            NetArtifact told = Describe(p);
            told.Gone = true;
            told.Taker = peer;
            artifactsTold.Remove(id);
            artifactsMine.Remove(id);
            p.gameObject.SetActive(false);
            Destroy(p.gameObject);
            BroadcastText(ArtifactMessage, JsonUtility.ToJson(told));
            ArtifactsGiven++;
        }

        /// <summary>Artifacts the host has given guests' heroes (tests).</summary>
        public static int ArtifactsGiven;
    }
}
