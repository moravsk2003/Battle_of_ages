using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using BattleOfAges.AI;
using BattleOfAges.Building;
using BattleOfAges.Combat;
using BattleOfAges.Resources;
using BattleOfAges.RTS;
using BattleOfAges.SaveLoad;
using BattleOfAges.World;

namespace BattleOfAges.Net
{
    /// <summary>What a host tells a player who has just joined: the world to generate, and its place in it.</summary>
    [Serializable]
    public sealed class NetWelcome
    {
        public int PlayerId, WorldSeed;
        /// <summary>The number it goes by in this game (kept between visits, unlike the connection's PlayerId).</summary>
        public int Number;
        public float WorldSize;
        public double GameHours;
        public Vector3 Site;
        /// <summary>Its own game from the last time (empty: it is new here).</summary>
        public string Save = "";
        /// <summary>The world as it stands: what has been felled and killed.</summary>
        public WorldSave World = new WorldSave();
        /// <summary>Everyone's marked cells: x, z, type in a row.</summary>
        public List<int> Zones = new List<int>();
        /// <summary>A new player's hero as chosen in the lobby (HeroClass 0: chosen later in the hero window).</summary>
        public int Class;
        public bool HasArtifact;
        public int Artifact;
        /// <summary>The campaign's heroes and kings (0: as this machine has them).</summary>
        public int Heroes;
        public float KingShare;
    }

    [Serializable] public sealed class NetHello { public string Token, Version, Name = ""; }
    /// <summary>Who is in the game (by their numbers: 0 is the host), their names in the same order, and what has just happened, to say on the screen.</summary>
    [Serializable] public sealed class NetRoster { public List<int> Players = new List<int>(); public List<string> Names = new List<string>(); public string Said = ""; }
    [Serializable] public sealed class NetClock { public double Hours; public int Epoch; }
    [Serializable] public sealed class NetTrees { public List<TreeSave> Trees = new List<TreeSave>(); }
    [Serializable] public sealed class NetZones { public List<int> Cells = new List<int>(); }
    [Serializable] public sealed class NetText { public string Text; }
    /// <summary>A player on the global map, by its number.</summary>
    [Serializable] public struct NetPlayerAt { public int Number; public Vector3 At; }
    /// <summary>What a guest cannot know by itself for the global map: the kingdoms (they are the host's) and where everyone is.</summary>
    [Serializable]
    public sealed class NetWorldMap
    {
        public List<WorldMapEntry> Kingdoms = new List<WorldMapEntry>();
        public List<NetPlayerAt> Players = new List<NetPlayerAt>();
    }
    /// <summary>A chunk's life: asked for (to the host), granted (from it), or free for the taking.</summary>
    [Serializable] public sealed class NetLife { public int X, Z; public bool Granted, Free; }

    /// <summary>A building of another player, as the others are told of it; Gone: it has fallen.</summary>
    [Serializable]
    public sealed class NetBuilding
    {
        public int Owner, Id, Type;
        public Vector3 Position;
        public float Yaw;
        public bool Gone;
        /// <summary>Its owner's count of its health (0: not told; a building of a save before this: full).</summary>
        public int Health, MaxHealth;
    }

    /// <summary>
    /// A game with others (M8 step 4, docs/GAME_DESIGN.md §14.2, §18.4): the host owns the campaign, a player joins by IP and gets the
    /// same world from its seed and a kingdom of its own on a free site. Each simulates what is its own and sends it; the host
    /// passes everyone's on to everyone else. Nobody else's units are simulated here, only shown (RemoteUnits).
    /// A blow lands on a body here and goes to the owner of what it stands for, who applies it. NPC kingdoms are the host's: they
    /// turn real by anyone's hero, on the host. The world is shared: what is felled and killed, marked cells, the clock; a chunk's
    /// animals and raiders have one owner, the first one there (LifeClaims). A guest's game is kept by the host (GuestBook) and comes
    /// back with it. Not yet: a swing shown, a player's kingdom going on without it.
    /// </summary>
    public sealed partial class NetSession : MonoBehaviour
    {
        public const byte WelcomeMessage = 2, HitsMessage = 3, BuildingMessage = 4, HelloMessage = 5, GuestSaveMessage = 6,
                          TreesMessage = 7, CampMessage = 8, AnimalMessage = 9, ZonesMessage = 10, ClockMessage = 11, LifeMessage = 12,
                          RefusedMessage = 13, RosterMessage = 14, WorldMapMessage = 15, LobbyMessage = 16, LobbyChoiceMessage = 17, KillMessage = 18,
                          PebbleMessage = 25;
        /// <summary>
        /// How often a guest's game goes to its host (§14.4: the bot starts from it, the guest comes back to it), by the size of
        /// the last one: a save may take a tenth of a weak upload (1 Mbit/s, so 12.8 KB/s) and gameplay keeps the rest, but it
        /// goes at least every GuestSaveMaxSeconds and no oftener than GuestSaveMinSeconds (the host's own clock goes round
        /// at 5 s). Measured with GuestSaveProbe (2026-11-15): a late settlement (105 people, 3000 felled trees) saves 201 KB
        /// for ~10 ms of the guest's frame, so every 16 s; a mid one 48 KB / 2 ms and a fresh one 4 KB, every 5 s. The
        /// frame is never the limit (0.06% at 16 s). GuestSaveSeconds above zero fixes it instead (NetDemo).
        /// </summary>
        public const int GuestSaveBytesPerSecond = 12800;
        public const float GuestSaveMinSeconds = 5f, GuestSaveMaxSeconds = 60f;
        public static float GuestSaveSeconds;

        /// <summary>Seconds to the next guest save after one of this many bytes.</summary>
        public static float GuestSaveInterval(int bytes) =>
            GuestSaveSeconds > 0f ? GuestSaveSeconds : Mathf.Clamp(bytes / (float)GuestSaveBytesPerSecond, GuestSaveMinSeconds, GuestSaveMaxSeconds);
        private const float ClockSeconds = 5f, WorldSeconds = 1f;
        /// <summary>A player's site is at least this far from every hero of the campaign.</summary>
        private const float MinSiteDistance = 600f;

        public static NetSession Current { get; private set; }
        public static bool Active => Current != null;
        public static bool IsHost => Current != null && Current.link != null && Current.link.IsHost;
        /// <summary>This machine is a guest: the world, its kingdoms and its time are the host's.</summary>
        public static bool IsGuest => Current != null && !IsHost;
        public static int PlayerId => Current != null ? Current.playerId : 0;

        /// <summary>Said once a guest has its world, or could not get in (a line for the screen).</summary>
        public static event Action<string> Failed;

        public int PeerCount => link != null ? link.PeerCount : 0;
        public RemoteUnits Remote => remote;
        public long BytesIn => link != null ? link.BytesReceived : 0;
        public long BytesOut => link != null ? link.BytesSent : 0;
        public NetWelcome Welcome { get; private set; }

        /// <summary>This game's version, which must be the same on every machine of a session.</summary>
        public static string GameVersion => VersionOverride ?? Application.version;
        /// <summary>Another version than the build's (a check of the refusal).</summary>
        public static string VersionOverride;
        public static bool SameVersion(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);

        /// <summary>Who is in the game, by number (0 is the host).</summary>
        public IReadOnlyList<int> Players => players;
        /// <summary>This machine's number among them.</summary>
        public int Number => link != null && link.IsHost ? 0 : Welcome != null ? Welcome.Number : Lobby != null ? Lobby.You : -1;

        /// <summary>A player's name by its number (empty if none is known).</summary>
        public string NameOf(int number)
        {
            int i = players.IndexOf(number);
            return i >= 0 && i < names.Count ? names[i] : "";
        }

        private readonly List<string> names = new List<string>();

        /// <summary>Everyone's hero on the global map: known here on the host, told to the guests.</summary>
        public List<NetPlayerAt> PlayersOnMap()
        {
            if (link == null || !link.IsHost) return playersTold;
            var all = new List<NetPlayerAt>();
            GameObject me = Managers.GameContext.Player;
            if (me != null) all.Add(new NetPlayerAt { Number = 0, At = me.transform.position });
            remote.ForEachHero(body =>
            {
                if (guestOf.TryGetValue(body.Owner, out GuestRecord g)) all.Add(new NetPlayerAt { Number = g.Number, At = body.transform.position });
            });
            return all;
        }

        private List<NetPlayerAt> playersTold = new List<NetPlayerAt>();
        private readonly List<int> players = new List<int> { 0 };
        private string refusedWhy;

        private NetLink link;
        private int playerId;
        private RemoteUnits remote;
        private readonly UnitSnapshotWriter writer = new UnitSnapshotWriter();
        private byte[] relay = new byte[NetLink.MaxUnreliableBytes];
        private bool joined;
        private float connectDeadline;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Current = null; Failed = null; VersionOverride = null; ArtifactsGiven = 0; artifactCount = 0; }

        /// <summary>What to tell the others: this machine's address on the local network and the port.</summary>
        public static string AddressLine()
        {
            string ip = "";
            try
            {
                foreach (System.Net.IPAddress a in System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList)
                    if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)) { ip = a.ToString(); break; }
            }
            catch (Exception) { }
            return string.IsNullOrEmpty(ip) ? $"порт {NetLink.DefaultPort}" : $"адреса {ip}, порт {NetLink.DefaultPort}";
        }

        private static NetSession Create()
        {
            Stop();
            Application.runInBackground = true; // alt-tab must not freeze network polling and drop peers
            var go = new GameObject("NetSession");
            DontDestroyOnLoad(go);
            Current = go.AddComponent<NetSession>();
            return Current;
        }

        /// <summary>
        /// Opens the game in progress to others, anyone at all coming in (the old way: NetDemo and tests; the menu goes by the
        /// lobby, HostLobby). False if the port cannot be taken.
        /// </summary>
        public static bool Host(ushort port = NetLink.DefaultPort)
        {
            NetSession s = Create();
            s.link = NetLink.Host(port);
            if (s.link == null) { Stop(); return false; }
            s.playerId = 0;
            s.joined = true;
            s.basePlaced = true;
            s.acceptNew = true;
            s.Wire();
            s.Listen();
            return true;
        }

        // ------------------------------------------------------------------ the lobby (§14.4)

        /// <summary>The lobby as last told here (the host's own view on the host); null outside a lobby.</summary>
        public NetLobby Lobby { get; private set; }
        /// <summary>Goes up each time the lobby changes (for its screen).</summary>
        public int LobbyVersion { get; private set; }
        /// <summary>A guest is in the host's lobby, waiting for the game.</summary>
        public bool Seated => seated;
        /// <summary>The host is in its lobby or starting the game from it.</summary>
        public static bool HostingLobby => IsHost && Current.lobby != null && !Current.basePlaced;

        private LobbyHost lobby;
        private CampaignSetup lobbySetup;
        private SaveData lobbySave;
        private bool seated, acceptNew;

        /// <summary>This machine's name for others (kept between games).</summary>
        public static string LocalName
        {
            get => PlayerPrefs.GetString("NetPlayerName", "");
            set { PlayerPrefs.SetString("NetPlayerName", LobbyHost.CleanName(value)); PlayerPrefs.Save(); }
        }

        /// <summary>
        /// Opens a lobby from the main menu, the game not yet begun: a new campaign of these choices, or this save (its guests
        /// come back to their kingdoms). False if the port cannot be taken.
        /// </summary>
        public static bool HostLobby(CampaignSetup setup, SaveData save, string saveName = "", ushort port = NetLink.DefaultPort)
        {
            NetSession s = Create();
            s.link = NetLink.Host(port);
            if (s.link == null) { Stop(); return false; }
            s.playerId = 0;
            s.joined = true;
            s.basePlaced = false;
            s.Wire();
            if (save != null) GuestBook.Load(save.Guests);
            else GuestBook.Clear();
            s.lobbySetup = setup ?? new CampaignSetup();
            s.lobbySave = save;
            s.lobby = new LobbyHost
            {
                FromSave = save != null,
                Campaign = save != null ? LobbyHost.CampaignLine(save, saveName) : LobbyHost.CampaignLine(s.lobbySetup)
            };
            s.lobby.Host.Name = LocalName;
            if (save != null) s.lobby.Host.Hero = LobbyHost.HeroLine(save);
            s.TellLobby();
            return true;
        }

        /// <summary>This machine's choice in the lobby: the host's is taken at once, a guest's goes to the host.</summary>
        public static void ChooseInLobby(NetLobbyChoice choice)
        {
            NetSession s = Current;
            if (s == null || s.link == null || choice == null) return;
            if (s.lobby != null) { s.lobby.ChooseHost(choice); s.TellLobby(); return; }
            if (s.seated && !s.joined) s.Send(0, LobbyChoiceMessage, JsonUtility.ToJson(choice));
        }

        /// <summary>The host sends a guest out of its lobby.</summary>
        public static void Kick(int number)
        {
            NetSession s = Current;
            if (s == null || s.lobby == null || s.basePlaced) return;
            int peer = s.lobby.PeerOf(number);
            if (peer < 0) return;
            s.Send(peer, RefusedMessage, JsonUtility.ToJson(new NetText { Text = "Хост прибрав вас із лобі" }));
            s.lobby.Leave(peer);
            s.TellLobby();
        }

        /// <summary>The host's lobby has a new player (no kingdom yet) to give a kingdom of the save to, and its name.</summary>
        public bool HostLobbyHasNewcomer => lobby != null && lobby.FirstNew(out _) != null;
        public string HostLobbyNewcomerName => lobby == null ? "" : LobbyHost.NameOf(lobby.FirstNew(out _));

        /// <summary>
        /// The host gives the kingdom of a player of the save who is not here (its place number) to the new player in the
        /// lobby with the lowest number (§14.4: another computer has another token). Null when given, else why not.
        /// </summary>
        public static string GiveSeat(int awayNumber)
        {
            NetSession s = Current;
            if (s == null || s.lobby == null || s.basePlaced) return "Лобі немає";
            string why = s.lobby.GiveSeat(awayNumber, out int peer);
            if (why != null) return why;
            s.TellLobby(peer, "Хост віддав вам королівство зі збереження");
            return null;
        }

        /// <summary>
        /// The host starts the game of its lobby. Null once it is starting, else why not: those not ready yet.
        /// </summary>
        public static string StartLobbyGame()
        {
            NetSession s = Current;
            if (s == null || s.lobby == null || s.basePlaced) return "Лобі немає";
            if (s.lobby.Starting) return null;
            List<string> waiting = s.lobby.NotReady();
            if (waiting.Count > 0) return "Не готові: " + string.Join(", ", waiting);
            s.lobby.Starting = true;
            Debug.Log($"[Net timing] {Time.realtimeSinceStartup:0.00}: the host starts its lobby's game ({(s.lobbySave != null ? "a save" : "new")})");
            s.TellLobby();
            s.Listen();
            if (s.lobbySave != null) SaveSystem.LoadFrom(s.lobbySave); // (its guests are in the book already)
            else
            {
                CampaignSetup setup = s.lobbySetup;
                setup.Class = (HeroClass)s.lobby.Host.Class;
                setup.HasArtifact = s.lobby.Host.HasArtifact;
                setup.Artifact = (ArtifactType)s.lobby.Host.Artifact;
                SaveSystem.NewGame(setup);
            }
            s.StartCoroutine(s.WelcomeWhenIn());
            return null;
        }

        /// <summary>The host's world is up: everyone of the lobby gets theirs, and the game is on.</summary>
        private IEnumerator WelcomeWhenIn()
        {
            yield return null;
            while (Managers.GameContext.Player == null || SaveSystem.SetupPending) yield return null;
            Debug.Log($"[Net timing] {Time.realtimeSinceStartup:0.00}: the host's hero is in");
            yield return new WaitForSecondsRealtime(1f); // (a save is applied once the scene is ready)
            Debug.Log($"[Net timing] {Time.realtimeSinceStartup:0.00}: the host's second of waiting is over");
            basePlaced = true;
            // Those of the lobby, and those of the save who came back while it was starting (already in guestOf)
            foreach (KeyValuePair<int, GuestRecord> g in lobby.Here) guestOf[g.Key] = g.Value;
            Lobby = null;
            foreach (KeyValuePair<int, GuestRecord> g in new List<KeyValuePair<int, GuestRecord>>(guestOf)) { RetireBot(g.Value); SendWelcome(g.Key, g.Value); }
            // Those of the save who did not come: their kingdoms are kept by bots (§14.4)
            foreach (GuestRecord absent in GuestBook.All) if (!guestOf.ContainsValue(absent)) RaiseBot(absent);
            TellRoster("Гра почалася");
            TellWorldMap();
        }

        /// <summary>The host: the lobby, to each guest as its own copy (to one of them with a word: what was not taken), and to this machine's screen.</summary>
        private void TellLobby(int saidTo = -1, string said = null)
        {
            if (lobby == null) return;
            Lobby = lobby.View(0);
            LobbyVersion++;
            foreach (KeyValuePair<int, GuestRecord> g in lobby.Here)
            {
                NetLobby view = lobby.View(g.Value.Number);
                if (g.Key == saidTo && said != null) view.Said = said;
                Send(g.Key, LobbyMessage, JsonUtility.ToJson(view));
            }
        }

        /// <summary>Goes to a host: the world comes once it answers.</summary>
        public static bool Join(string address, ushort port = NetLink.DefaultPort)
        {
            NetSession s = Create();
            LastAddress = address;
            s.link = NetLink.Join(address, port);
            if (s.link == null) { Stop(); return false; }
            s.connectDeadline = Time.realtimeSinceStartup + 15f;
            s.Wire();
            s.Listen();
            return true;
        }

        public static void Stop()
        {
            if (Current == null) return;
            NetSession s = Current;
            s.SendOwnSave(leaving: true); // the last of it, going away properly
            s.StopListening();
            ZoneMap.ClearForeign();
            WorldMapData.Tell(new List<WorldMapEntry>());
            Current = null;
            s.link?.Dispose();
            s.link = null;
            if (s.remote != null) Destroy(s.remote.gameObject);
            foreach (GameObject shown in s.shownBuildings.Values) if (shown != null) Destroy(shown);
            Destroy(s.gameObject);
        }

        private void OnDestroy()
        {
            link?.Dispose();
            link = null;
            if (Current == this) Current = null;
        }

        private void Wire()
        {
            remote = new GameObject("RemoteUnits").AddComponent<RemoteUnits>();
            DontDestroyOnLoad(remote.gameObject);
            link.Connected += OnConnected;
            link.Disconnected += OnDisconnected;
            link.Received += OnReceived;
        }

        // ------------------------------------------------------------------ joining

        /// <summary>A free place for this player's kingdom: past the sites the campaign's own heroes took, the same for a seed.</summary>
        public static Vector3 SiteFor(int playerId, int heroes)
        {
            // Choose picks differently for another count: the places are compared, not counted
            System.Collections.Generic.List<Vector3> taken = StartSites.Choose(Mathf.Max(0, heroes - 1));
            int left = playerId;
            foreach (Vector3 site in StartSites.Choose(Mathf.Max(0, heroes - 1) + playerId + 12))
            {
                bool free = true;
                foreach (Vector3 t in taken)
                    if (new Vector2(site.x - t.x, site.z - t.z).magnitude < MinSiteDistance) { free = false; break; }
                if (free && --left == 0) return site;
            }
            // A crowded world: on a ring round the base, for lack of better
            float angle = playerId * 2.399f; // (the golden angle: no two together)
            float reach = StartSites.BaseClearance + playerId * 200f;
            return new Vector3(Mathf.Cos(angle) * reach, 0f, Mathf.Sin(angle) * reach);
        }

        private void OnConnected(int peer)
        {
            if (!link.IsHost) Send(0, HelloMessage, JsonUtility.ToJson(new NetHello { Token = GuestBook.LocalToken, Version = GameVersion, Name = LocalName }));
        }

        /// <summary>Told, not thrown out: a connection cut at once could lose the reason. It goes away on hearing it.</summary>
        private void Refuse(int peer, string why) => Send(peer, RefusedMessage, JsonUtility.ToJson(new NetText { Text = why }));

        /// <summary>
        /// A guest has said who it is. In the lobby it takes its place there; in the game it gets its world: its place, its game
        /// from last time, the world as it stands. Once the game is on only those it knows come in (§14.4: new players by the lobby).
        /// </summary>
        private void Greet(int peer, NetHello who)
        {
            if (!SameVersion(who.Version, GameVersion))
            {
                string theirs = string.IsNullOrEmpty(who.Version) ? "стара" : who.Version;
                Refuse(peer, $"Різні версії гри: у хоста {GameVersion}, у вас {theirs}");
                UI.StrategyHud.Notify($"Гравець не зайшов: у нього версія {theirs}, у вас {GameVersion}");
                return;
            }
            string name = LobbyHost.CleanName(who.Name);
            if (lobby != null && !basePlaced && !lobby.Starting)
            {
                string refused = lobby.Join(peer, who.Token, name);
                if (refused != null) { Refuse(peer, refused); return; }
                TellLobby();
                return;
            }
            GuestRecord record = acceptNew ? GuestBook.Of(who.Token) : GuestBook.Find(who.Token);
            if (record == null)
            {
                Refuse(peer, "Гра вже йде: нові гравці заходять лише через лобі");
                UI.StrategyHud.Notify($"{(name.Length > 0 ? name : "Новий гравець")} не зайшов: гра вже йде");
                return;
            }
            foreach (GuestRecord inGame in guestOf.Values)
                if (inGame == record) { Refuse(peer, "Цей гравець уже в грі (той самий комп'ютер)"); return; }
            if (name.Length > 0) record.Name = name;
            guestOf[peer] = record;
            if (!basePlaced) return; // the game is starting: its world comes with everyone's (WelcomeWhenIn)
            RetireBot(record);
            SendWelcome(peer, record);
            OnGuestBack(record);
            TellRoster($"{LobbyHost.NameOf(record)} зайшов у гру");
            TellWorldMap();
        }

        private void SendWelcome(int peer, GuestRecord record)
        {
            var hello = new NetWelcome
            {
                PlayerId = peer, Number = record.Number, WorldSeed = WorldSettings.Seed, WorldSize = WorldSettings.Size, GameHours = WorldClock.GameHours,
                Site = SiteFor(record.Number, GameBalance.CampaignHeroes), Save = record.Save, World = WorldPersistence.Capture(), Zones = AllZones(),
                Class = record.Class, HasArtifact = record.HasArtifact, Artifact = record.Artifact,
                Heroes = GameBalance.CampaignHeroes, KingShare = GameBalance.CampaignKingShare
            };
            string welcome = JsonUtility.ToJson(hello);
            Send(peer, WelcomeMessage, welcome);
            Debug.Log($"[Net timing] {Time.realtimeSinceStartup:0.00}: welcome to player {record.Number}: {welcome.Length / 1024} KB (its save {(record.Save ?? "").Length / 1024} KB), buildings {sentBuildings.Count + shownBuildings.Count}");
            // What stands in the world already, its own and the others'
            foreach (NetBuilding b in sentBuildings.Values) Send(peer, BuildingMessage, JsonUtility.ToJson(b));
            foreach (NetBuilding b in shownBuildings.Keys) if (b.Owner != peer) Send(peer, BuildingMessage, JsonUtility.ToJson(b));
            SendArtifactsTo(peer); // and what lies on the ground (NetArtifacts)
        }

        /// <summary>The host: the kingdoms and everyone's place, to the guests.</summary>
        private void TellWorldMap()
        {
            var told = new NetWorldMap { Kingdoms = WorldMapData.Now(), Players = PlayersOnMap() };
            BroadcastText(WorldMapMessage, JsonUtility.ToJson(told));
        }

        /// <summary>The host: who is in the game now, to everyone, with what has just happened.</summary>
        private void TellRoster(string said)
        {
            var everyone = new List<GuestRecord>(guestOf.Values);
            everyone.Sort((a, b) => a.Number.CompareTo(b.Number));
            players.Clear();
            names.Clear();
            players.Add(0);
            names.Add(LocalName);
            foreach (GuestRecord g in everyone) { players.Add(g.Number); names.Add(g.Name ?? ""); }
            var roster = new NetRoster { Said = said };
            roster.Players.AddRange(players);
            roster.Names.AddRange(names);
            BroadcastText(RosterMessage, JsonUtility.ToJson(roster));
            UI.StrategyHud.Notify(said);
        }

        private void Send(int peer, byte kind, string text)
        {
            byte[] utf = Encoding.UTF8.GetBytes(text);
            var message = new byte[utf.Length + 1];
            message[0] = kind;
            Array.Copy(utf, 0, message, 1, utf.Length);
            link.Send(peer, NetChannel.Reliable, message, message.Length);
        }

        private void OnDisconnected(int peer)
        {
            if (link.IsHost)
            {
                if (lobby != null && lobby.Here.ContainsKey(peer) && !basePlaced)
                {
                    lobby.Leave(peer);
                    guestOf.Remove(peer);
                    TellLobby();
                    return;
                }
                remote.ForgetOwner(peer);
                ForgetBuildingsOf(peer);
                ForgetArtifactsOf(peer);
                bool wasIn = guestOf.TryGetValue(peer, out GuestRecord left);
                guestOf.Remove(peer);
                saveParts.Remove(peer);
                foreach (Vector2Int freed in claims.ReleaseAll(peer)) TellFree(freed);
                if (wasIn && basePlaced) OnGuestLeft(left); // (a bot at once, or a pause for the host's word: NetPause)
                return;
            }
            string why = joined ? "Зв'язок із хостом втрачено" : seated ? "Хост закрив лобі" : "Не вдалося приєднатися";
            if (joined && basePlaced && !lobbyReturnAsked)
            {
                // In a game: it is over for everyone without its host (§14.4); the start screen, once the poll is over
                if (gameOverWhy == null) gameOverWhy = "Зв'язок із хостом втрачено: гру закінчено";
                return;
            }
            UI.StrategyHud.Notify(why);
            Failed?.Invoke(why);
            Stop();
        }

        private void OnReceived(int peer, NetChannel channel, byte[] data, int length)
        {
            if (length == 0) return;
            if (data[0] == UnitSnapshotWriter.Message || data[0] == UnitSnapshotWriter.HeroMessage)
            {
                remote.Apply(data, length);
                // The host passes each one's units on to the others
                if (link.IsHost) link.SendOthers(peer, NetChannel.Fast, data, length);
                return;
            }
            if (data[0] == HitsMessage) { ReceiveHits(data, length); return; }
            if (data[0] == GuestSaveMessage) { ReceiveGuestSave(peer, data, length); return; }
            if (data[0] == KillMessage) { RouteKill(data, length); return; }
            if (data[0] == ArtifactMessage || data[0] == ArtifactTakeMessage) { ReceiveArtifact(peer, data, length); return; }
            if (data[0] == DiplomacyMessage || data[0] == DiplomacyOrderMessage) { ReceiveDiplomacy(peer, data[0], Encoding.UTF8.GetString(data, 1, length - 1)); return; }
            if (data[0] >= HelloMessage && data[0] <= LobbyChoiceMessage) { ReceiveWorld(peer, data, length); return; }
            if (data[0] >= PauseMessage && data[0] <= LobbyReturnMessage || data[0] == HostEndMessage || data[0] == ReadyMessage) { ReceivePause(peer, data[0], Encoding.UTF8.GetString(data, 1, length - 1)); return; }
            if (data[0] == BuildingMessage)
            {
                ReceiveBuilding(JsonUtility.FromJson<NetBuilding>(Encoding.UTF8.GetString(data, 1, length - 1)));
                if (link.IsHost) link.SendOthers(peer, NetChannel.Reliable, data, length);
                return;
            }
            if (data[0] == WelcomeMessage && !link.IsHost && !joined) Debug.Log($"[Net timing] {Time.realtimeSinceStartup:0.00}: the welcome came, {length / 1024} KB");
            if (data[0] == WelcomeMessage && !link.IsHost && !joined) Enter(JsonUtility.FromJson<NetWelcome>(Encoding.UTF8.GetString(data, 1, length - 1)));
        }

        /// <summary>A guest has its answer: the same world, its own place.</summary>
        private void Enter(NetWelcome hello)
        {
            joined = true;
            Welcome = hello;
            Lobby = null;
            playerId = hello.PlayerId;
            writer.Owner = (byte)playerId;
            remote.Self = (byte)playerId;
            bool back = !string.IsNullOrEmpty(hello.Save);
            if (back) SaveSystem.LoadFrom(JsonUtility.FromJson<SaveData>(hello.Save)); // its own game from last time
            else
                SaveSystem.NewGame(new CampaignSetup
                {
                    Seed = hello.WorldSeed, Size = hello.WorldSize,
                    Heroes = hello.Heroes > 0 ? hello.Heroes : GameBalance.CampaignHeroes, KingShare = hello.KingShare > 0f ? hello.KingShare : GameBalance.CampaignKingShare,
                    Class = (HeroClass)hello.Class, HasArtifact = hello.HasArtifact, Artifact = (ArtifactType)hello.Artifact // its hero as chosen in the lobby
                });
            // The world is the host's, as it stands now, whatever this machine last knew
            WorldPersistence.Load(hello.World);
            ZoneMap.ClearForeign();
            for (int i = 0; i + 2 < hello.Zones.Count; i += 3) ZoneMap.SetForeign(new Vector2Int(hello.Zones[i], hello.Zones[i + 1]), (ZoneType)hello.Zones[i + 2]);
            StartCoroutine(TakeItsPlace(hello, back));
        }

        private static IEnumerator TakeItsPlace(NetWelcome hello, bool back)
        {
            yield return null;
            yield return null;
            while (Managers.GameContext.Player == null || (!back && SaveSystem.SetupPending)) yield return null;
            yield return null;
            if (back) yield return new WaitForSeconds(1f); // (its save is applied when the scene is ready: it stands where it stood)
            WorldClock.GameHours = hello.GameHours;
            if (!back) MoveBase(hello.Site);
            if (Current != null)
            {
                Current.basePlaced = true;
                if (Current.link != null) Current.Send(0, ReadyMessage, "{}"); // the host lifts the pause it put while this game loaded (§14.4)
            }
            Debug.Log($"[Net timing] {Time.realtimeSinceStartup:0.00}: in the game ({(back ? "its save" : "new")})");
            UI.StrategyHud.Notify($"Ви в грі як гравець {hello.Number}. {UI.HudTips.Key(InputSystem.KeyAction.PlayerList)} — хто ще тут");
        }

        /// <summary>The start the scene gives (hero, people, chests, buildings at the origin) moved to this player's site.</summary>
        public static void MoveBase(Vector3 site)
        {
            site.y = InfiniteWorldManager.GetSampledTerrainHeight(site.x, site.z);
            GameObject player = Managers.GameContext.Player;
            Vector3 from = player != null ? player.transform.position : Vector3.zero;
            from.y = 0f;
            Vector3 Moved(Vector3 p)
            {
                Vector3 to = p - from + site;
                to.y = InfiniteWorldManager.GetSampledTerrainHeight(to.x, to.z);
                return to;
            }
            // StorageChest has both BuildingNode and StorageChestNode: track moved transforms so nothing is shifted twice
            var moved = new HashSet<Transform>();
            foreach (BuildingNode b in BuildingNode.Active)
                if (b != null && moved.Add(b.transform)) b.transform.position = Moved(b.transform.position);
            foreach (StorageChestNode c in StorageChestNode.ActiveChests)
                if (c != null && moved.Add(c.transform)) c.transform.position = Moved(c.transform.position);
            foreach (RtsUnit u in UnityEngine.Object.FindObjectsByType<RtsUnit>(FindObjectsSortMode.None))
            {
                if (u == null || u.gameObject == player || !moved.Add(u.transform)) continue;
                CharacterController ucc = u.GetComponent<CharacterController>();
                if (ucc != null) ucc.enabled = false;
                u.transform.position = Moved(u.transform.position);
                u.SnapToTerrain();
                if (ucc != null) ucc.enabled = true;
                u.StopHere();
                u.GetComponent<NpcResourceGatherer>()?.ResetForTeleport();
                u.GetComponent<NpcWander>()?.ResetOrigin(u.transform.position);
            }
            WallPier.Resync(); // (the piers at the wall's joints are not buildings: made anew at its moved ends)
            GameObject fire = GameObject.Find("Campfire");
            if (fire != null && moved.Add(fire.transform)) fire.transform.position = Moved(fire.transform.position);
            if (player != null)
            {
                CharacterController cc = player.GetComponent<CharacterController>();
                if (cc != null) cc.enabled = false;
                Vector3 at = site;
                at.y += 1f;
                player.transform.position = at;
                if (cc != null) cc.enabled = true;
            }
            Physics.SyncTransforms();
            Footprints.Refresh();
            UnitSpatialGrid.Refresh();
            InfiniteWorldManager.Instance?.RefreshAroundViewerNow();
        }

        // ------------------------------------------------------------------ the running game

        private void Update()
        {
            if (link == null) return;
            link.Poll();
            if (link == null) return; // (it may have ended in Poll)
            if (LeaveForLobbyIfAsked() || LeaveIfGameOver()) return;
            HoldTime();
            if (refusedWhy != null)
            {
                string why = refusedWhy;
                refusedWhy = null;
                Failed?.Invoke(why);
                Stop();
                return;
            }
            if (!joined)
            {
                if (seated || Time.realtimeSinceStartup < connectDeadline) return; // (in the lobby it waits as long as the host does)
                Failed?.Invoke("Хост не відповідає");
                Stop();
                return;
            }
            if (!basePlaced) return; // the host's lobby or a guest not yet moved to its site: no world/snapshots yet
            GameObject player = Managers.GameContext.Player;
            writer.Hero = player != null ? player.GetComponent<HealthComponent>() : null;
            writer.Tick(link, Time.realtimeSinceStartup);
            FlushHits();
            if (basePlaced && Time.realtimeSinceStartup >= nextBuildingCheck)
            {
                nextBuildingCheck = Time.realtimeSinceStartup + WorldSeconds;
                CheckBuildings();
                TellWorld();
                TellArtifacts();
            }
            float now = Time.realtimeSinceStartup;
            if (link.IsHost && now >= nextClock)
            {
                nextClock = now + ClockSeconds;
                BroadcastText(ClockMessage, JsonUtility.ToJson(new NetClock { Hours = WorldClock.GameHours, Epoch = Combat.CentralEmpire.WorldEpoch }));
                if (guestOf.Count > 0) TellWorldMap();
            }
            if (link.IsHost && basePlaced) TellDiplomacy(now); // the kings' diplomacy is the host's (NetDiplomacy)
            if (!link.IsHost && basePlaced && now >= nextGuestSave)
            {
                nextGuestSave = now + GuestSaveInterval(SendOwnSave());
            }
        }

        private void OnApplicationQuit() { if (Current == this) { EndForAll(); Stop(); } }

        // ------------------------------------------------------------------ the shared world

        private readonly LifeClaims claims = new LifeClaims();
        private readonly Dictionary<int, GuestRecord> guestOf = new Dictionary<int, GuestRecord>();
        private readonly HashSet<Vector2Int> lifeAsked = new HashSet<Vector2Int>(), lifeGranted = new HashSet<Vector2Int>();
        private readonly Dictionary<Vector2Int, ZoneType> toldZones = new Dictionary<Vector2Int, ZoneType>();
        private float nextClock, nextGuestSave;

        /// <summary>Chunks whose life is someone's (the host's count).</summary>
        public int LifeClaimCount => claims.Count;

        private void Listen()
        {
            WorldPersistence.ListeningToTrees = true;
            WorldPersistence.CampChanged = c => BroadcastText(CampMessage, JsonUtility.ToJson(c));
            WorldPersistence.AnimalKilled = key => BroadcastText(AnimalMessage, JsonUtility.ToJson(new NetText { Text = key }));
            WorldPersistence.PebblePicked = key => BroadcastText(PebbleMessage, JsonUtility.ToJson(new NetText { Text = key }));
            ListenArtifacts();
            nextGuestSave = Time.realtimeSinceStartup + GuestSaveInterval(0); // the first soon after the start
        }

        private void StopListening()
        {
            WorldPersistence.ListeningToTrees = false;
            WorldPersistence.CampChanged = null;
            WorldPersistence.AnimalKilled = null;
            WorldPersistence.PebblePicked = null;
            StopListeningArtifacts();
        }

        private void BroadcastText(byte kind, string text)
        {
            if (link == null) return;
            byte[] utf = Encoding.UTF8.GetBytes(text);
            var message = new byte[utf.Length + 1];
            message[0] = kind;
            Array.Copy(utf, 0, message, 1, utf.Length);
            link.SendAll(NetChannel.Reliable, message, message.Length);
        }

        /// <summary>Whether this machine may bring a chunk's animals and raiders to life. A guest asks the first time and hears back: the chunk wakes then.</summary>
        public bool MayLive(Vector2Int chunk)
        {
            if (link == null) return true;
            if (link.IsHost) return claims.TryClaim(chunk, playerId);
            if (lifeGranted.Contains(chunk)) return true;
            if (joined && lifeAsked.Add(chunk)) Send(0, LifeMessage, JsonUtility.ToJson(new NetLife { X = chunk.x, Z = chunk.y }));
            return false;
        }

        /// <summary>This machine has let a chunk go.</summary>
        public void ReleaseLife(Vector2Int chunk)
        {
            if (link == null) return;
            if (link.IsHost) { if (claims.Release(chunk, playerId)) TellFree(chunk); return; }
            lifeAsked.Remove(chunk);
            lifeGranted.Remove(chunk);
            Send(0, LifeMessage, JsonUtility.ToJson(new NetLife { X = chunk.x, Z = chunk.y, Free = true }));
        }

        private void TellFree(Vector2Int chunk)
        {
            BroadcastText(LifeMessage, JsonUtility.ToJson(new NetLife { X = chunk.x, Z = chunk.y, Free = true }));
            InfiniteWorldManager.Instance?.WakeLife(chunk);
        }

        private static List<int> AllZones()
        {
            var all = new List<int>();
            foreach (KeyValuePair<Vector2Int, ZoneType> c in ZoneMap.Cells) { all.Add(c.Key.x); all.Add(c.Key.y); all.Add((int)c.Value); }
            foreach (KeyValuePair<Vector2Int, ZoneType> c in ZoneMap.ForeignCells) { all.Add(c.Key.x); all.Add(c.Key.y); all.Add((int)c.Value); }
            return all;
        }

        /// <summary>What has changed by hand here since the last look: trees, marked cells.</summary>
        private void TellWorld()
        {
            List<TreeSave> trees = WorldPersistence.TakeChangedTrees();
            if (trees.Count > 0) BroadcastText(TreesMessage, JsonUtility.ToJson(new NetTrees { Trees = trees }));

            var cells = new NetZones();
            foreach (KeyValuePair<Vector2Int, ZoneType> c in ZoneMap.Cells)
            {
                if (toldZones.TryGetValue(c.Key, out ZoneType was) && was == c.Value) continue;
                cells.Cells.Add(c.Key.x); cells.Cells.Add(c.Key.y); cells.Cells.Add((int)c.Value);
            }
            List<Vector2Int> erased = null;
            foreach (Vector2Int c in toldZones.Keys)
                if (!ZoneMap.Cells.ContainsKey(c)) (erased ?? (erased = new List<Vector2Int>())).Add(c);
            if (erased != null)
                foreach (Vector2Int c in erased)
                {
                    toldZones.Remove(c);
                    cells.Cells.Add(c.x); cells.Cells.Add(c.y); cells.Cells.Add((int)ZoneType.None);
                }
            for (int i = 0; i + 2 < cells.Cells.Count; i += 3)
                if ((ZoneType)cells.Cells[i + 2] != ZoneType.None) toldZones[new Vector2Int(cells.Cells[i], cells.Cells[i + 1])] = (ZoneType)cells.Cells[i + 2];
            if (cells.Cells.Count > 0) BroadcastText(ZonesMessage, JsonUtility.ToJson(cells));
        }

        /// <summary>The parts of this guest's save its host has (GuestSaveParts; none at the start of a session).</summary>
        private string[] savePartsSent;
        /// <summary>A host's parts of each guest's save, by peer.</summary>
        private readonly Dictionary<int, GuestSaveParts.Assembly> saveParts = new Dictionary<int, GuestSaveParts.Assembly>();

        /// <summary>
        /// A guest's game to its host, to come back to: the parts that changed since the last (GuestSaveParts), on the Bulk
        /// line (a late settlement's save does not hold blows and orders up). Going away, on the reliable line at once. The
        /// bytes sent (0: none).
        /// </summary>
        private int SendOwnSave(bool leaving = false)
        {
            if (link == null || link.IsHost || !basePlaced || !SaveSystem.InGame) return 0;
            SaveData own = SaveSystem.Capture();
            own.Guests.Clear();
            own.KingdomStates.Clear();
            string[] parts = GuestSaveParts.Split(own);
            // Going away: whole, in case the last parts are still waiting on the Bulk line and will never go
            byte[] message = GuestSaveParts.Encode(GuestSaveMessage, parts, leaving ? null : savePartsSent);
            if (message == null) return 0;
            link.Send(0, leaving ? NetChannel.Reliable : NetChannel.Bulk, message, message.Length);
            savePartsSent = parts;
            LastGuestSaveBytes = message.Length;
            return message.Length;
        }

        /// <summary>The size of this guest's last save message (NetDemo).</summary>
        public static int LastGuestSaveBytes;

        /// <summary>The host: parts of a guest's save; the guest's record gets the whole once every part has come.</summary>
        private void ReceiveGuestSave(int peer, byte[] data, int length)
        {
            if (!link.IsHost || !guestOf.TryGetValue(peer, out GuestRecord record)) return;
            if (!saveParts.TryGetValue(peer, out GuestSaveParts.Assembly parts)) saveParts[peer] = parts = new GuestSaveParts.Assembly();
            string whole = parts.Take(data, length);
            if (whole == null) return;
            record.Save = whole;
            record.Hero = null;
        }

        private void ReceiveWorld(int peer, byte[] data, int length)
        {
            byte kind = data[0];
            string text = Encoding.UTF8.GetString(data, 1, length - 1);
            switch (kind)
            {
                case HelloMessage:
                    if (link.IsHost) Greet(peer, JsonUtility.FromJson<NetHello>(text));
                    return;
                case LobbyMessage:
                    if (link.IsHost || joined) return;
                    Lobby = JsonUtility.FromJson<NetLobby>(text);
                    seated = true;
                    LobbyVersion++;
                    return;
                case LobbyChoiceMessage:
                    if (!link.IsHost || lobby == null || basePlaced || lobby.Starting) return;
                    string refused = lobby.Choose(peer, JsonUtility.FromJson<NetLobbyChoice>(text));
                    TellLobby(peer, refused);
                    return;
                case WorldMapMessage:
                    if (link.IsHost) return;
                    NetWorldMap map = JsonUtility.FromJson<NetWorldMap>(text);
                    WorldMapData.Tell(map.Kingdoms);
                    playersTold = map.Players;
                    return;
                case RefusedMessage:
                    if (!link.IsHost) refusedWhy = JsonUtility.FromJson<NetText>(text).Text; // (seen to after the poll: it closes the link)
                    return;
                case RosterMessage:
                    if (link.IsHost) return;
                    NetRoster roster = JsonUtility.FromJson<NetRoster>(text);
                    players.Clear();
                    players.AddRange(roster.Players);
                    names.Clear();
                    if (roster.Names != null) names.AddRange(roster.Names);
                    if (!string.IsNullOrEmpty(roster.Said) && basePlaced) UI.StrategyHud.Notify(roster.Said);
                    return;
                case ClockMessage:
                    if (!link.IsHost)
                    {
                        NetClock clock = JsonUtility.FromJson<NetClock>(text);
                        WorldClock.GameHours = clock.Hours;
                        Combat.CentralEmpire.TakeEpoch(clock.Epoch); // the host's world epoch (§10.4): its levels open here too
                    }
                    return;
                case LifeMessage:
                    ReceiveLife(peer, JsonUtility.FromJson<NetLife>(text));
                    return;
                case TreesMessage:
                    foreach (TreeSave t in JsonUtility.FromJson<NetTrees>(text).Trees) WorldPersistence.ApplyTree(t);
                    break;
                case CampMessage:
                    WorldPersistence.ApplyCamp(JsonUtility.FromJson<CampSave>(text));
                    break;
                case AnimalMessage:
                    WorldPersistence.ApplyKilledAnimal(JsonUtility.FromJson<NetText>(text).Text);
                    break;
                case PebbleMessage:
                    WorldPersistence.ApplyPickedPebble(JsonUtility.FromJson<NetText>(text).Text);
                    break;
                case ZonesMessage:
                    List<int> cells = JsonUtility.FromJson<NetZones>(text).Cells;
                    for (int i = 0; i + 2 < cells.Count; i += 3) ZoneMap.SetForeign(new Vector2Int(cells[i], cells[i + 1]), (ZoneType)cells[i + 2]);
                    break;
                default:
                    return;
            }
            if (link.IsHost) link.SendOthers(peer, NetChannel.Reliable, data, length); // passed on to the rest
        }

        private void ReceiveLife(int peer, NetLife life)
        {
            var chunk = new Vector2Int(life.X, life.Z);
            if (link.IsHost)
            {
                if (life.Free) { if (claims.Release(chunk, peer)) TellFree(chunk); return; }
                if (claims.TryClaim(chunk, peer)) Send(peer, LifeMessage, JsonUtility.ToJson(new NetLife { X = life.X, Z = life.Z, Granted = true }));
                return;
            }
            if (life.Granted) lifeGranted.Add(chunk);
            else if (life.Free) lifeAsked.Remove(chunk); // come free: whoever is there may ask again
            InfiniteWorldManager.Instance?.WakeLife(chunk);
        }

        // ------------------------------------------------------------------ blows across

        /// <summary>A row: owner, building, id (4), damage (2), and who struck: its owner and its unit (2; NoAttacker: none known).</summary>
        private const int HitBytes = 11;
        public const ushort NoAttacker = 65534;
        private byte[] hitBatch = new byte[3 + HitBytes * 256];
        private int hitsWaiting;

        /// <summary>A blow on a body here: it goes to the one who owns what it stands for, in the next batch.</summary>
        public void SendHit(int owner, int id, bool building, int damage, CombatUnit attacker = null)
        {
            if (link == null || damage <= 0) return;
            ushort by = IdOf(attacker);
            int at = 3 + hitsWaiting * HitBytes;
            if (at + HitBytes > hitBatch.Length) { FlushHits(); at = 3; }
            hitBatch[at] = (byte)owner;
            hitBatch[at + 1] = building ? (byte)1 : (byte)0;
            hitBatch[at + 2] = (byte)id; hitBatch[at + 3] = (byte)(id >> 8); hitBatch[at + 4] = (byte)(id >> 16); hitBatch[at + 5] = (byte)(id >> 24);
            int d = Mathf.Min(damage, 65535);
            hitBatch[at + 6] = (byte)d; hitBatch[at + 7] = (byte)(d >> 8);
            hitBatch[at + 8] = (byte)playerId; hitBatch[at + 9] = (byte)by; hitBatch[at + 10] = (byte)(by >> 8);
            hitsWaiting++;
        }

        /// <summary>
        /// This machine's unit as the others know it: its hero, or its number in the snapshots (its grid id) — a king's man
        /// (AIBaseController) or the player's own (RtsUnit: they went unnamed, and their kills of others' units were never
        /// credited). NoAttacker for another player's body or a unit out of the grid.
        /// </summary>
        public static ushort IdOf(CombatUnit unit)
        {
            if (unit == null || unit.GetComponent<RemoteBody>() != null) return NoAttacker;
            if (unit.gameObject == Managers.GameContext.Player) return UnitSnapshotWriter.HeroId;
            AI.AIBaseController ai = unit.GetComponent<AI.AIBaseController>();
            int grid = ai != null ? ai.GridId : -1;
            if (grid < 0) { RtsUnit own = unit.GetComponent<RtsUnit>(); if (own != null) grid = own.GridId; }
            return grid >= 0 && grid < NoAttacker ? (ushort)grid : NoAttacker;
        }

        private void FlushHits()
        {
            if (hitsWaiting == 0) return;
            hitBatch[0] = HitsMessage;
            hitBatch[1] = (byte)hitsWaiting; hitBatch[2] = (byte)(hitsWaiting >> 8);
            int length = 3 + hitsWaiting * HitBytes;
            hitsWaiting = 0;
            if (link.IsHost) RouteFromHost(hitBatch, length, applyHere: false);
            else link.Send(0, NetChannel.Reliable, hitBatch, length);
        }

        private void ReceiveHits(byte[] data, int length)
        {
            if (link.IsHost) RouteFromHost(data, length, applyHere: true);
            else ApplyHits(data, length);
        }

        /// <summary>The host's own blows and those it passes on: each row to its owner, its own applied here.</summary>
        private void RouteFromHost(byte[] data, int length, bool applyHere)
        {
            int rows = data[1] | data[2] << 8;
            var one = new byte[3 + HitBytes];
            one[0] = HitsMessage;
            one[1] = 1;
            for (int i = 0; i < rows; i++)
            {
                int at = 3 + i * HitBytes;
                if (at + HitBytes > length) return;
                int owner = data[at];
                if (owner == playerId) { ApplyRow(data, at); continue; }
                if (owner >= GuestBot.BotOwnerFirst) continue; // an absent player's building kept by a bot: it stands till its player is back
                Array.Copy(data, at, one, 3, HitBytes);
                link.Send(owner, NetChannel.Reliable, one, one.Length);
            }
        }

        private void ApplyHits(byte[] data, int length)
        {
            int rows = data[1] | data[2] << 8;
            for (int i = 0; i < rows && 3 + (i + 1) * HitBytes <= length; i++) ApplyRow(data, 3 + i * HitBytes);
        }

        private void ApplyRow(byte[] b, int at)
        {
            bool building = b[at + 1] != 0;
            int id = b[at + 2] | b[at + 3] << 8 | b[at + 4] << 16 | b[at + 5] << 24;
            int damage = b[at + 6] | b[at + 7] << 8;
            int byOwner = b[at + 8];
            ushort by = (ushort)(b[at + 9] | b[at + 10] << 8);
            HealthComponent target;
            if (building) target = WorldEntity.Find<HealthComponent>(id);
            else if (id == UnitSnapshotWriter.HeroId) target = Managers.GameContext.PlayerHealth;
            else target = id >= 0 && id < UnitSpatialGrid.Capacity && UnitSpatialGrid.IsAlive(id) ? UnitSpatialGrid.Health(id) : null;
            if (target == null || !target.IsAlive) return;
            // Whoever struck, as its body here: the one struck turns on it (HostileMobAI, workers), and a kill is its own
            RemoteBody striker = by != NoAttacker ? remote.BodyOf(byOwner, by) : null;
            if (striker != null)
            {
                CombatUnit as_ = striker.GetComponent<CombatUnit>();
                if (as_ == null) as_ = striker.gameObject.AddComponent<CombatUnit>();
                target.LastAttacker = as_;
            }
            target.TakeDamage(damage);
            if (target.IsAlive) return;
            if (by != NoAttacker) { KillsSent++; SendKill(byOwner, by, HeroProgress.KillXp(target.gameObject)); }
            else DeathsByNoOne++;
        }

        // ------------------------------------------------------------------ kills across: experience to whoever struck

        /// <summary>Tells a player that its unit killed one of this machine's: it gains the battle and hero experience a kill gives.</summary>
        private void SendKill(int owner, ushort unit, int heroXp)
        {
            int xp = Mathf.Clamp(heroXp, 0, 65535);
            var message = new byte[] { KillMessage, (byte)owner, (byte)unit, (byte)(unit >> 8), (byte)xp, (byte)(xp >> 8) };
            if (link.IsHost) RouteKill(message, message.Length);
            else link.Send(0, NetChannel.Reliable, message, message.Length);
        }

        private void RouteKill(byte[] data, int length)
        {
            if (length < 6) return;
            int owner = data[1];
            if (owner == playerId) { ApplyKill((ushort)(data[2] | data[3] << 8), data[4] | data[5] << 8); return; }
            if (link.IsHost) link.Send(owner, NetChannel.Reliable, data, length);
        }

        private static void ApplyKill(ushort unit, int heroXp)
        {
            GameObject who = null;
            if (unit == UnitSnapshotWriter.HeroId) who = Managers.GameContext.Player;
            else if (unit < UnitSpatialGrid.Capacity && UnitSpatialGrid.IsAlive(unit) && UnitSpatialGrid.Owner(unit) != null) who = UnitSpatialGrid.Owner(unit).gameObject;
            KillsReceived++;
            if (who == null || who.GetComponent<RemoteBody>() != null) { KillsStrikerGone++; return; }
            UnitProgress progress = who.GetComponent<UnitProgress>();
            if (progress != null) progress.OnKill();
            HeroProgress hero = who.GetComponent<HeroProgress>();
            if (hero != null) hero.AddXp(heroXp);
            KillsCredited++;
        }

        /// <summary>Kills of others' units credited here (NetDemo, tests).</summary>
        public static int KillsCredited;
        /// <summary>Counted for NetDemo: this machine's units killed by others' blows, told to the striker or with no striker
        /// known; kills told here, and those whose striker was gone by then.</summary>
        public static int KillsSent, DeathsByNoOne, KillsReceived, KillsStrikerGone;

        // ------------------------------------------------------------------ buildings across

        private readonly System.Collections.Generic.Dictionary<int, NetBuilding> sentBuildings = new System.Collections.Generic.Dictionary<int, NetBuilding>();
        private readonly System.Collections.Generic.Dictionary<NetBuilding, GameObject> shownBuildings = new System.Collections.Generic.Dictionary<NetBuilding, GameObject>();
        private readonly System.Collections.Generic.List<int> goneBuildings = new System.Collections.Generic.List<int>();
        private readonly System.Collections.Generic.HashSet<int> seenBuildings = new System.Collections.Generic.HashSet<int>();
        private float nextBuildingCheck;
        private bool basePlaced;

        /// <summary>Others' buildings shown here.</summary>
        public int RemoteBuildingCount => shownBuildings.Count;

        /// <summary>Whatever has gone up or come down here since the last look, however it happened, is told to the others.</summary>
        private void CheckBuildings()
        {
            seenBuildings.Clear();
            foreach (BuildingNode node in BuildingNode.Active)
            {
                if (node == null || BuildGhost.Is(node)) continue;
                int id = WorldEntity.IdOf(node).Value;
                seenBuildings.Add(id);
                HealthComponent hp = node.GetComponent<HealthComponent>();
                int health = hp != null ? hp.CurrentHealth : 0, max = hp != null ? hp.MaxHealth : 0;
                if (sentBuildings.TryGetValue(id, out NetBuilding sent))
                {
                    // Its health to the others when it has changed by a step (2% of it), or come back whole, or its hall grown
                    if (hp != null && (max != sent.MaxHealth || Mathf.Abs(health - sent.Health) >= Mathf.Max(1, max / 50) || (health == max && sent.Health != max)))
                    {
                        sent.Health = health;
                        sent.MaxHealth = max;
                        Broadcast(sent);
                    }
                    continue;
                }
                var b = new NetBuilding { Owner = playerId, Id = id, Type = (int)node.Type, Position = node.transform.position, Yaw = node.transform.eulerAngles.y, Health = health, MaxHealth = max };
                sentBuildings[id] = b;
                Broadcast(b);
            }
            goneBuildings.Clear();
            foreach (int id in sentBuildings.Keys) if (!seenBuildings.Contains(id)) goneBuildings.Add(id);
            foreach (int id in goneBuildings)
            {
                NetBuilding b = sentBuildings[id];
                sentBuildings.Remove(id);
                b.Gone = true;
                Broadcast(b);
            }
        }

        private void Broadcast(NetBuilding b)
        {
            byte[] utf = Encoding.UTF8.GetBytes(JsonUtility.ToJson(b));
            var message = new byte[utf.Length + 1];
            message[0] = BuildingMessage;
            Array.Copy(utf, 0, message, 1, utf.Length);
            link.SendAll(NetChannel.Reliable, message, message.Length);
        }

        private NetBuilding FindShown(int owner, int id)
        {
            foreach (NetBuilding known in shownBuildings.Keys) if (known.Owner == owner && known.Id == id) return known;
            return null;
        }

        private void ReceiveBuilding(NetBuilding b)
        {
            if (b.Owner == playerId) return;
            NetBuilding known = FindShown(b.Owner, b.Id);
            if (b.Gone)
            {
                if (known == null) return;
                Destroy(shownBuildings[known]);
                shownBuildings.Remove(known);
                return;
            }
            if (known == null) { shownBuildings[b] = ShowBuilding(b); known = b; }
            else { known.Health = b.Health; known.MaxHealth = b.MaxHealth; }
            ShowHealth(shownBuildings[known], known);
        }

        /// <summary>The first of others' buildings shown here, struck by this unit (NetDemo); its health as shown, "-" if none.</summary>
        public string StrikeShownBuilding(int damage, CombatUnit by)
        {
            foreach (KeyValuePair<NetBuilding, GameObject> kv in shownBuildings)
            {
                RemoteBody body = kv.Value != null ? kv.Value.GetComponent<RemoteBody>() : null;
                if (body == null || body.Owner >= GuestBot.BotOwnerFirst || kv.Key.MaxHealth <= 0) continue;
                if (damage > 0) { body.Health.LastAttacker = by; body.Health.TakeDamage(damage); }
                return $"{body.Health.CurrentHealth}/{body.Health.MaxHealth} (its owner says {kv.Key.Health}/{kv.Key.MaxHealth})";
            }
            return "-";
        }

        /// <summary>A building of another's here shows the health its owner counts (the bar goes down as it is struck).</summary>
        private static void ShowHealth(GameObject shown, NetBuilding b)
        {
            RemoteBody body = shown != null ? shown.GetComponent<RemoteBody>() : null;
            if (body == null || body.Health == null) return;
            body.Unbreakable = b.MaxHealth <= 0;
            if (b.MaxHealth > 0 && body.Health.MaxHealth != b.MaxHealth) body.Health.InitializeHealth(b.MaxHealth);
            if (b.Health > 0) body.Health.SetCurrentHealth(b.Health);
        }

        // ------------------------------------------------------------------ guests as targets (far kings march on them too)

        /// <summary>The host: each guest in the game, by its number, and where its base is (its hall as shown here, else its hero).</summary>
        public List<(int Number, Vector3 At)> GuestBases()
        {
            var bases = new List<(int Number, Vector3 At)>();
            if (link == null || !link.IsHost || !basePlaced) return bases;
            foreach (KeyValuePair<int, GuestRecord> g in guestOf)
            {
                HealthComponent target = BaseOf(g.Key);
                if (target != null) bases.Add((g.Value.Number, target.transform.position));
            }
            return bases;
        }

        /// <summary>The host: what a raid on this guest goes for here (its hall's body, else its hero's); null if it is not in the game.</summary>
        public HealthComponent GuestTarget(int number)
        {
            if (link == null || !link.IsHost) return null;
            foreach (KeyValuePair<int, GuestRecord> g in guestOf) if (g.Value.Number == number) return BaseOf(g.Key);
            return null;
        }

        /// <summary>The guest's number behind this connection (0: none).</summary>
        public int NumberOfPeer(int peer) => guestOf.TryGetValue(peer, out GuestRecord g) ? g.Number : 0;

        /// <summary>The host: every connected guest's target (its hall's body, else its hero's), for shared world bandit raids.</summary>
        public List<(int Number, HealthComponent Target)> GuestTargets()
        {
            var targets = new List<(int, HealthComponent)>();
            if (link == null || !link.IsHost) return targets;
            foreach (KeyValuePair<int, GuestRecord> g in guestOf)
            {
                HealthComponent t = BaseOf(g.Key);
                if (t != null && t.IsAlive) targets.Add((g.Value.Number, t));
            }
            return targets;
        }

        private HealthComponent BaseOf(int peer)
        {
            foreach (KeyValuePair<NetBuilding, GameObject> kv in shownBuildings)
                if (kv.Key.Owner == peer && kv.Key.Type == (int)BuildingType.TownHall && kv.Value != null)
                {
                    RemoteBody body = kv.Value.GetComponent<RemoteBody>();
                    if (body != null && body.Health != null && body.Health.IsAlive) return body.Health;
                }
            HealthComponent hero = null;
            remote.ForEachHero(b => { if (b.Owner == peer && b.Health != null && b.Health.IsAlive) hero = b.Health; });
            return hero;
        }

        // ------------------------------------------------------------------ an absent player's kingdom (§14.4)

        /// <summary>The bots' shown buildings, by their player's token.</summary>
        private readonly Dictionary<string, List<NetBuilding>> botBuildings = new Dictionary<string, List<NetBuilding>>();

        /// <summary>The host: a bot keeps this absent guest's kingdom, its buildings shown to everyone. False: nothing to keep (no save yet).</summary>
        private bool RaiseBot(GuestRecord guest)
        {
            if (!link.IsHost || guest == null || string.IsNullOrEmpty(guest.Save)) return false;
            GuestBot.Raise(guest); // (none if the host's save kept it already)
            if (!GuestBot.Has(guest)) return false;
            if (botBuildings.ContainsKey(guest.Token)) return true;
            SaveData save = JsonUtility.FromJson<SaveData>(guest.Save);
            var shown = new List<NetBuilding>();
            for (int i = 0; save != null && i < save.Buildings.Count; i++)
            {
                BuildingSave b = save.Buildings[i];
                if (!string.IsNullOrEmpty(b.SceneKey)) continue; // (the scene's own: everyone has them)
                var view = new NetBuilding { Owner = GuestBot.BuildingOwner(guest.Number), Id = i, Type = b.Type, Position = b.Position, Yaw = b.Yaw };
                shownBuildings[view] = ShowBuilding(view);
                ShowHealth(shownBuildings[view], view); // (unbreakable: its player is away)
                shown.Add(view); // (not told to those here: they still show the guest's own; newcomers get them in SendWelcome)
            }
            botBuildings[guest.Token] = shown;
            return true;
        }

        /// <summary>The host: the guest is back, so its bot gives the kingdom up (its losses go into the guest's save) and its shown buildings go.</summary>
        private void RetireBot(GuestRecord guest)
        {
            if (!link.IsHost || guest == null) return;
            GuestBot.Retire(guest);
            if (!botBuildings.TryGetValue(guest.Token, out List<NetBuilding> shown)) return;
            botBuildings.Remove(guest.Token);
            foreach (NetBuilding view in shown)
            {
                if (shownBuildings.TryGetValue(view, out GameObject go) && go != null) Destroy(go);
                shownBuildings.Remove(view);
                view.Gone = true;
                Broadcast(view);
            }
        }

        private void ForgetBuildingsOf(int owner)
        {
            var leaving = new System.Collections.Generic.List<NetBuilding>();
            foreach (NetBuilding b in shownBuildings.Keys) if (b.Owner == owner) leaving.Add(b);
            foreach (NetBuilding b in leaving)
            {
                Destroy(shownBuildings[b]);
                shownBuildings.Remove(b);
            }
        }

        /// <summary>The look of a building and something to strike: its models from a real one, whose works go at once (nothing of it counts here).</summary>
        private static GameObject ShowBuilding(NetBuilding b)
        {
            var type = (BuildingType)b.Type;
            var shown = new GameObject("RemoteBuilding_" + type);
            DontDestroyOnLoad(shown);
            shown.transform.SetPositionAndRotation(b.Position, Quaternion.Euler(0f, b.Yaw, 0f));
            GameObject real = BuildingPlacementSystem.CreateBuilding(type);
            BuildingDefinition def = BuildingData.GetDefinition(type);
            if (real != null)
            {
                while (real.transform.childCount > 0) real.transform.GetChild(0).SetParent(shown.transform, false);
                DestroyImmediate(real);
            }
            BoxCollider box = shown.AddComponent<BoxCollider>();
            box.size = def.Size;
            box.center = new Vector3(0f, def.Size.y * 0.5f, 0f);
            shown.AddComponent<RemoteBody>().Setup(b.Owner, b.Id, true, Mathf.Max(1, def.MaxHealth));
            return shown;
        }
    }
}
