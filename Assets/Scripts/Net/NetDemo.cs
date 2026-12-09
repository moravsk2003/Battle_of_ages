using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
using BattleOfAges.AI;
using BattleOfAges.Combat;
using BattleOfAges.Player;
using BattleOfAges.RTS;
using BattleOfAges.SaveLoad;
using BattleOfAges.Utils;

namespace BattleOfAges.Net
{
    /// <summary>
    /// M8's check in real players, on the wire between two processes (§18, M8: two see the same battle of 500 on 500 within the budget):
    /// "-netdemo host [-netdemounits N] [-netdemolog path]" fights the battle and sends it;
    /// "-netdemo join [ip] [-netdemolog path]" only shows what comes. Each writes what it measured and quits after -netdemoseconds.
    /// Nobody plays this: it is a measuring tool, as -smokeshot is.
    /// </summary>
    public sealed class NetDemo : MonoBehaviour
    {
        private static readonly Vector3 Arena = new Vector3(150f, 0f, -40f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void StartIfAsked()
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-netdemo");
            if (i < 0 || i + 1 >= args.Length) return;
            var go = new GameObject("NetDemo");
            DontDestroyOnLoad(go);
            NetDemo demo = go.AddComponent<NetDemo>();
            string address = i + 2 < args.Length && !args[i + 2].StartsWith("-") ? args[i + 2] : "127.0.0.1";
            if (args[i + 1] == "sessionhost" || args[i + 1] == "sessionjoin") demo.StartCoroutine(demo.RunSession(args, args[i + 1] == "sessionhost", address));
            else demo.StartCoroutine(demo.Run(args, args[i + 1] == "host", address));
        }

        private static string Arg(string[] args, string name, string fallback)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        private IEnumerator Run(string[] args, bool host, string address)
        {
            string log = Arg(args, "-netdemolog", Path.Combine(Application.persistentDataPath, host ? "netdemo_host.md" : "netdemo_join.md"));
            float seconds = float.Parse(Arg(args, "-netdemoseconds", "60"), System.Globalization.CultureInfo.InvariantCulture);
            int units = int.Parse(Arg(args, "-netdemounits", "1000"));
            ushort port = ushort.Parse(Arg(args, "-netdemoport", NetLink.DefaultPort.ToString()));

            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
            Application.runInBackground = true;
            yield return SceneManager.LoadSceneAsync(SaveSystem.GameScene, LoadSceneMode.Single);
            yield return new WaitForSeconds(2f);
            GameObject player = GameObject.Find("Player");
            if (player != null)
            {
                player.GetComponent<HealthComponent>()?.InitializeHealth(100000000);
                var cc = player.GetComponent<CharacterController>();
                if (cc != null) cc.enabled = false;
                Vector3 stand = Arena + new Vector3(-45f, 0f, 0f);
                stand.y = RtsUnit.GetTerrainHeight(stand) + 1f;
                player.transform.SetPositionAndRotation(stand, Quaternion.LookRotation(Vector3.right));
                if (cc != null) cc.enabled = true;
            }
            yield return new WaitForSeconds(3f);

            NetLink link = host ? NetLink.Host(port) : NetLink.Join(address, port);
            var report = new StringBuilder();
            report.AppendLine($"# NetDemo {(host ? "host" : $"join {address}")}: {SystemInfo.processorType}");
            if (link == null)
            {
                report.AppendLine("could not open the link");
                File.WriteAllText(log, report.ToString());
                Application.Quit(2);
                yield break;
            }

            var writer = new UnitSnapshotWriter();
            RemoteUnits remote = host ? null : new GameObject("RemoteUnits").AddComponent<RemoteUnits>();
            bool peer = false;
            link.Connected += _ => peer = true;
            link.Received += (_, channel, data, length) => { if (remote != null && channel == NetChannel.Fast) remote.Apply(data, length); };

            if (host) yield return Muster(units);

            // Wait for the other side, a while at most
            float waitEnd = Time.realtimeSinceStartup + 40f;
            while (!peer && Time.realtimeSinceStartup < waitEnd)
            {
                link.Poll();
                yield return null;
            }
            report.AppendLine($"peer: {peer}, units on the host: {(host ? UnitSpatialGrid.Count.ToString() : "-")}");
            report.AppendLine();
            report.AppendLine("| s | FPS | worst ms | net in KB/s | net out KB/s | units shown / alive |");
            report.AppendLine("|---|---|---|---|---|---|");

            float start = Time.realtimeSinceStartup, nextRow = start + 5f;
            long lastIn = link.BytesReceived, lastOut = link.BytesSent;
            int frames = 0, rowFrames = 0;
            float worst = 0f, sumMs = 0f;
            float last = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup < start + seconds)
            {
                link.Poll();
                if (host) writer.Tick(link, Time.realtimeSinceStartup);
                yield return null;
                float t = Time.realtimeSinceStartup, ms = (t - last) * 1000f;
                last = t;
                frames++;
                rowFrames++;
                sumMs += ms;
                worst = Mathf.Max(worst, ms);
                if (t < nextRow) continue;
                nextRow = t + 5f;
                report.AppendLine($"| {t - start:0} | {1000f / (sumMs / rowFrames):0} | {worst:0.0} | {(link.BytesReceived - lastIn) / 5f / 1024f:0.0} | {(link.BytesSent - lastOut) / 5f / 1024f:0.0} | {(host ? UnitSpatialGrid.Count : remote.Count)} |");
                lastIn = link.BytesReceived;
                lastOut = link.BytesSent;
                sumMs = 0f;
                worst = 0f;
                rowFrames = 0;
            }
            report.AppendLine();
            report.AppendLine($"frames {frames}, rows sent {writer.RowsSent}, total in {link.BytesReceived / 1024} KB, out {link.BytesSent / 1024} KB");
            Directory.CreateDirectory(Path.GetDirectoryName(log));
            File.WriteAllText(log, report.ToString());
            link.Dispose();
            Application.Quit(0);
        }

        /// <summary>Where a body's bones really are: a head well below its height means a broken pose.</summary>
        private static string KnightPose(RemoteBody body)
        {
            var character = body.GetComponentInChildren<GpuSkinnedCharacter>(true);
            var animator = body.GetComponentInChildren<Animator>(true);
            var skin = animator != null ? animator.GetComponentInChildren<SkinnedMeshRenderer>(true) : null;
            float head = -1f, hips = -1f;
            foreach (Transform t in body.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "Head") head = t.position.y - body.transform.position.y;
                if (t.name == "Hips") hips = t.position.y - body.transform.position.y;
            }
            return $"gpu {(character != null ? character.IsFar.ToString() : "none")}, animator {(animator != null && animator.enabled)}, skin {(skin != null ? skin.sharedMesh != null ? skin.sharedMesh.name + " " + skin.enabled : "no mesh" : "none")}, head {head:0.00} hips {hips:0.00} m above its feet";
        }

        /// <summary>The i-th king by its side's number (host and guest count them alike).</summary>
        private static int KingByOrder(int i)
        {
            var teams = new System.Collections.Generic.List<int>();
            foreach (Diplomacy.Side side in Diplomacy.Sides()) if (side.Team >= UnitSpatialGrid.TeamKingdomFirst && side.Team < RemoteUnits.RemotePlayerTeam) teams.Add(side.Team);
            teams.Sort();
            return teams.Count > i ? teams[i] : -1;
        }

        /// <summary>The kings at war with the players, by their sides' numbers.</summary>
        private static string AtWar()
        {
            var teams = new System.Collections.Generic.List<int>();
            foreach (Diplomacy.Side side in Diplomacy.Sides())
                if (side.Team != UnitSpatialGrid.TeamPlayer && Diplomacy.StanceOf(UnitSpatialGrid.TeamPlayer, side.Team) == Stance.War) teams.Add(side.Team);
            teams.Sort();
            return string.Join(",", teams);
        }

        /// <summary>How many kings this machine's own units would fight (the grid's rule, as diplomacy has it here).</summary>
        private static int KingsHostile()
        {
            int n = 0;
            foreach (Diplomacy.Side side in Diplomacy.Sides())
                if (side.Team != UnitSpatialGrid.TeamPlayer && UnitSpatialGrid.Hostile(UnitSpatialGrid.TeamPlayer, side.Team)) n++;
            return n;
        }

        /// <summary>Two players in the same world, as the menu starts them: what each sees of the other goes in the log.</summary>
        private IEnumerator RunSession(string[] args, bool host, string address)
        {
            string log = Arg(args, "-netdemolog", Path.Combine(Application.persistentDataPath, host ? "session_host.md" : "session_join.md"));
            float seconds = float.Parse(Arg(args, "-netdemoseconds", "40"), System.Globalization.CultureInfo.InvariantCulture);
            ushort port = ushort.Parse(Arg(args, "-netdemoport", NetLink.DefaultPort.ToString()));
            Application.runInBackground = true;
            var report = new StringBuilder();
            string asVersion = Arg(args, "-netdemoversion", "");
            if (asVersion.Length > 0) NetSession.VersionOverride = asVersion;
            string saves = Arg(args, "-netdemosaves", ""); // (a folder of its own: the lobby step's autosave is not the player's)
            if (saves.Length > 0) SaveSystem.FolderOverride = saves;
            report.AppendLine($"version {NetSession.GameVersion}");
            // "-netdemolobbysave <file>" (with -netdemostep lobby): the host opens its lobby from this save straight from the menu
            string lobbySave = Arg(args, "-netdemolobbysave", "");
            if (host && lobbySave.Length > 0)
            {
                SaveData from = JsonUtility.FromJson<SaveData>(File.ReadAllText(lobbySave));
                report.AppendLine($"host opened a lobby of {lobbySave} ({new FileInfo(lobbySave).Length / 1024} KB): {NetSession.HostLobby(null, from, "demo", port)}");
            }
            else if (host)
            {
                SaveSystem.NewGame(new CampaignSetup { Seed = 777, Size = World.WorldSettings.DefaultSize, Heroes = 16, KingShare = 0.75f, Class = HeroClass.Tank });
                while (GameObject.Find("Player") == null) yield return null;
                yield return new WaitForSeconds(2f);
                report.AppendLine($"host opened: {NetSession.Host(port)}");
            }
            else
            {
                yield return new WaitForSeconds(1f);
                NetSession.Failed += why => report.AppendLine("failed: " + why);
                report.AppendLine($"joining {address}: {NetSession.Join(address, port)}");
            }
            float end = Time.realtimeSinceStartup + seconds;
            float nextRow = Time.realtimeSinceStartup + 5f;
            bool came = false, built = false;
            float nextBlow = 0f;
            int blows = 0;
            // "-netdemostep leave": a guest changes its world and goes; "back": it comes back to see what it finds
            string step = Arg(args, "-netdemostep", "fight");
            NetSession.GuestSaveSeconds = 3f;
            bool stepDone = lobbySave.Length > 0, lobbyStarted = false, guestReady = false, guestIn = false;
            string shot = Arg(args, "-netdemoshot", "");
            float knightsSeen = -1f;
            int knightStage = 0;
            // "-netdemostep duel": each side musters its own 500 by the host's hero and they fight, each simulating its own (§18.4 M8 step 5)
            int duelUnits = int.Parse(Arg(args, "-netdemounits", "500"));
            NpcKingdom duel = null;
            float duelStart = -1f;
            Vector3 duelCentre = Vector3.zero;
            float frameLast = Time.realtimeSinceStartup, frameSum = 0f, frameWorst = 0f;
            int frameCount = 0;
            int diploStage = 0; // "-netdemostep diplomacy"
            while (Time.realtimeSinceStartup < end)
            {
                yield return null;
                float frameNow = Time.realtimeSinceStartup, frameMs = (frameNow - frameLast) * 1000f;
                frameLast = frameNow;
                frameSum += frameMs;
                frameCount++;
                if (duelStart > 0f && frameNow > duelStart + 3f) frameWorst = Mathf.Max(frameWorst, frameMs);
                NetSession now = NetSession.Current;
                // "-netdemostep lobby": once the guest is in, the host sends everyone back to the lobby of an autosave; the guest joins it again
                if (host && step == "lobby" && !stepDone && now != null && now.Players.Count > 1 && frameNow > 25f)
                {
                    stepDone = true;
                    report.AppendLine($"t {frameNow:0}: the host sends everyone back to the lobby");
                    NetSession.HostBackToLobby();
                }
                // ... then the guest says it is ready, and the host starts the save's game again: the logs' "[Net timing]" lines time it
                if (step == "lobby" && stepDone && host && NetSession.HostingLobby && now.Lobby != null && now.Lobby.Seats.Count > 1 && !lobbyStarted
                    && NetSession.StartLobbyGame() == null)
                {
                    lobbyStarted = true;
                    report.AppendLine($"t {frameNow:0}: the host starts the save's game from the lobby");
                }
                if (step == "lobby" && !host && now != null && now.Seated && now.Lobby != null && now.Welcome == null && !guestReady && (lobbySave.Length > 0 || frameNow > 25f))
                {
                    guestReady = true;
                    NetSession.ChooseInLobby(new NetLobbyChoice { Name = "guest", Ready = true });
                    report.AppendLine($"t {frameNow:0}: the guest is ready in the lobby");
                }
                if (step == "lobby" && !host && guestReady && !guestIn && now != null && now.Welcome != null && now.Seated)
                {
                    guestIn = true;
                    report.AppendLine($"t {frameNow:0}: the guest has its welcome");
                }
                if (step == "duel" && now != null && duel == null)
                {
                    GameObject mine = GameObject.Find("Player");
                    if (host)
                    {
                        // Once the guest has come up: the host's 500, north of the meeting place
                        Vector3 guestAt = Vector3.zero;
                        bool seen = false;
                        now.Remote.ForEachHero(body => { guestAt = body.transform.position; seen = true; });
                        duelCentre = mine.transform.position + new Vector3(40f, 0f, 0f);
                        if (seen && (guestAt - duelCentre).magnitude < 80f && frameNow > 20f)
                        {
                            duel = MusterSide(duelCentre + new Vector3(0f, 0f, 8f), 1f, duelUnits, "Хост", -1);
                            duelStart = frameNow;
                            report.AppendLine($"t {frameNow:0}: the host's {duelUnits} mustered");
                        }
                    }
                    else if (now.Welcome != null && frameNow > 12f && now.Remote.TryGet(0, UnitSnapshotWriter.HeroId, out Vector3 hostAt, out _))
                    {
                        duelCentre = hostAt + new Vector3(40f, 0f, 0f);
                        if (!stepDone)
                        {
                            // The guest walks up to the meeting place (its chunks load round it) ...
                            stepDone = true;
                            Vector3 to = duelCentre + new Vector3(0f, 0f, -45f);
                            to.y = RtsUnit.GetTerrainHeight(to) + 1f;
                            CharacterController cc = mine.GetComponent<CharacterController>();
                            if (cc != null) cc.enabled = false;
                            mine.transform.SetPositionAndRotation(to, Quaternion.LookRotation(Vector3.forward));
                            if (cc != null) cc.enabled = true;
                            mine.GetComponent<HealthComponent>()?.InitializeHealth(100000000);
                            knightsSeen = frameNow;
                        }
                        else if (frameNow > knightsSeen + 6f)
                        {
                            // ... and musters its own 500 south of it, a side of its own (a byte in the snapshots)
                            duel = MusterSide(duelCentre + new Vector3(0f, 0f, -8f), -1f, duelUnits, "Гість", 200);
                            duelStart = frameNow;
                            report.AppendLine($"t {frameNow:0}: the guest's {duelUnits} mustered");
                        }
                    }
                }
                // "-netdemostep knights": the host raises knights 200 m from the guest; the guest sees them from afar, then walks up to them
                if (host && step == "knights" && now != null && !stepDone && NpcKingdom.All.Count > 0)
                {
                    Vector3 guestAt = Vector3.zero;
                    bool seen = false;
                    now.Remote.ForEachHero(body => { guestAt = body.transform.position; seen = true; });
                    if (seen && (guestAt - GameObject.Find("Player").transform.position).magnitude > 300f)
                    {
                        stepDone = true;
                        for (int i = 0; i < 3; i++)
                        {
                            HostileMobAI knight = NpcKingdom.All[0].AddSubject(UnitRank.Knight, guestAt + new Vector3(200f + i * 2.5f, 0f, i * 1.5f), false);
                            knight.enabled = false;
                        }
                        report.AppendLine($"t {Time.realtimeSinceStartup:0}: three knights raised 200 m from the guest at {guestAt.x:0},{guestAt.z:0}");
                    }
                }
                if (!host && step == "knights" && now != null && now.Welcome != null && knightStage < 3)
                {
                    RemoteBody nearest = null;
                    foreach (RemoteBody b in UnityEngine.Object.FindObjectsByType<RemoteBody>(FindObjectsSortMode.None))
                        if (!b.IsBuilding && b.Id != UnitSnapshotWriter.HeroId && b.GetComponentInChildren<CharacterGear>(true) != null && b.GetComponentInChildren<CharacterGear>(true).Type == HumanoidModelBuilder.HumanType.KnightGuard) nearest = b;
                    if (nearest != null && knightStage == 0)
                    {
                        knightStage = 1;
                        knightsSeen = Time.realtimeSinceStartup;
                        report.AppendLine($"t {Time.realtimeSinceStartup:0}: far: {KnightPose(nearest)}");
                    }
                    if (knightStage == 1 && Time.realtimeSinceStartup > knightsSeen + 10f)
                    {
                        knightStage = 2;
                        knightsSeen = Time.realtimeSinceStartup;
                        report.AppendLine($"t {Time.realtimeSinceStartup:0}: still far: {KnightPose(nearest)}");
                        GameObject mine = GameObject.Find("Player");
                        Vector3 to = nearest.transform.position + new Vector3(-4f, 0f, 0f);
                        to.y = RtsUnit.GetTerrainHeight(to) + 1f;
                        CharacterController cc = mine.GetComponent<CharacterController>();
                        if (cc != null) cc.enabled = false;
                        mine.transform.SetPositionAndRotation(to, Quaternion.LookRotation(Vector3.right));
                        if (cc != null) cc.enabled = true;
                    }
                    if (knightStage == 2 && Time.realtimeSinceStartup > knightsSeen + 4f)
                    {
                        knightStage = 3;
                        report.AppendLine($"t {Time.realtimeSinceStartup:0}: near: {KnightPose(nearest)}");
                        if (shot.Length > 0) ScreenCapture.CaptureScreenshot(shot);
                    }
                }
                // "-netdemostep diplomacy" (§22.12): the host declares war on one king; the guest orders war on another, which its host
                // carries out; both write what they see (the players are one side to the kings)
                if (step == "diplomacy" && now != null && diploStage == 0)
                {
                    float t = Time.realtimeSinceStartup;
                    if (host && now.Players.Count > 1 && t > 20f)
                    {
                        diploStage = 1;
                        int k = KingByOrder(0);
                        Diplomacy.Declare(UnitSpatialGrid.TeamPlayer, k, Stance.War);
                        report.AppendLine($"t {t:0}: the host declares war on {Diplomacy.NameOf(k)} ({k})");
                    }
                    if (!host && now.Welcome != null && now.DiplomacyTold > 0 && t > 28f)
                    {
                        diploStage = 1;
                        int k = KingByOrder(1);
                        CommandBus.Submit(new DiplomacyCommand { Action = DiplomacyCommand.War, Team = k });
                        report.AppendLine($"t {t:0}: the guest orders war on {Diplomacy.NameOf(k)} ({k})");
                    }
                }
                if (!host && step != "fight" && step != "diplomacy" && now != null && now.Welcome != null && Time.realtimeSinceStartup > 14f && !stepDone)
                {
                    stepDone = true;
                    came = true;
                    GameObject mine = GameObject.Find("Player");
                    if (step == "leave")
                    {
                        Resources.ResourceManager.Instance.AddResource(Resources.ResourceType.Wood, 777 - Resources.ResourceManager.Instance.WoodCount);
                        Resources.ResourceNodeTree tree = UnityEngine.Object.FindFirstObjectByType<Resources.ResourceNodeTree>();
                        string key = "";
                        foreach (Resources.ResourceNodeTree t in UnityEngine.Object.FindObjectsByType<Resources.ResourceNodeTree>(FindObjectsSortMode.None))
                            if (!string.IsNullOrEmpty(t.PersistentKey) && !t.PersistentKey.StartsWith("scene:") && t.CurrentState == Resources.TreeState.WholeTree) { tree = t; key = t.PersistentKey; break; }
                        if (tree != null) tree.ConvertToWoodPile();
                        PlayerPrefs.SetString("NetDemoTree", key);
                        PlayerPrefs.Save();
                        World.ZoneMap.SetRaw(World.ZoneMap.CellOf(mine.transform.position), World.ZoneType.Fields);
                        Vector3 to = mine.transform.position + new Vector3(40f, 0f, 25f);
                        to.y = RtsUnit.GetTerrainHeight(to) + 1f;
                        CharacterController cc = mine.GetComponent<CharacterController>();
                        if (cc != null) cc.enabled = false;
                        mine.transform.position = to;
                        if (cc != null) cc.enabled = true;
                        report.AppendLine($"t {Time.realtimeSinceStartup:0}: wood 777, felled {key}, a cell marked, standing at {to.x:0},{to.z:0}");
                    }
                    else
                    {
                        string key = PlayerPrefs.GetString("NetDemoTree", "");
                        bool known = SaveLoad.WorldPersistence.TryGetTree(key, out SaveLoad.TreeSave seen);
                        report.AppendLine($"t {Time.realtimeSinceStartup:0}: back: wood {Resources.ResourceManager.Instance.WoodCount}, at {mine.transform.position.x:0},{mine.transform.position.z:0}, its tree {key} known {known} state {(known ? seen.State : -1)}, its zones {World.ZoneMap.Cells.Count}");
                    }
                }
                // The guest walks up to the host's hero and puts up a house at home; the host strikes it when it is near
                if (!host && step == "fight" && now != null && now.Welcome != null && Time.realtimeSinceStartup > 12f && !came)
                {
                    came = true;
                    GameObject mine = GameObject.Find("Player");
                    GameObject house = Building.BuildingPlacementSystem.CreateBuilding(Building.BuildingType.WorkerHouse);
                    if (house != null) { Vector3 at = mine.transform.position + new Vector3(12f, 0f, 12f); at.y = RtsUnit.GetTerrainHeight(at); house.transform.position = at; built = true; }
                    if (now.Remote.TryGet(0, UnitSnapshotWriter.HeroId, out Vector3 hostAt, out _))
                    {
                        CharacterController cc = mine.GetComponent<CharacterController>();
                        if (cc != null) cc.enabled = false;
                        hostAt.y = RtsUnit.GetTerrainHeight(hostAt) + 1f;
                        mine.transform.position = hostAt + new Vector3(1.5f, 0f, 0f);
                        if (cc != null) cc.enabled = true;
                        report.AppendLine($"t {Time.realtimeSinceStartup:0}: walked up to the host's hero, house built {built}");
                    }
                }
                if (host && step == "fight" && now != null && Time.realtimeSinceStartup >= nextBlow)
                {
                    nextBlow = Time.realtimeSinceStartup + 1f;
                    GameObject me2 = GameObject.Find("Player");
                    now.Remote.ForEachHero(body =>
                    {
                        Vector3 off = body.transform.position - me2.transform.position;
                        off.y = 0f;
                        if (off.magnitude < 6f) { body.Health.LastAttacker = me2.GetComponent<CombatUnit>(); body.Health.TakeDamage(40); blows++; }
                    });
                    if (blows > 0) now.StrikeShownBuilding(15, me2.GetComponent<CombatUnit>()); // and the guest's house at home
                }
                if (step == "hunt" && now != null) Hunt(host, now, report);
                if (Time.realtimeSinceStartup < nextRow) continue;
                nextRow = Time.realtimeSinceStartup + 5f;
                if (step == "hunt")
                    report.AppendLine($"t {Time.realtimeSinceStartup:0}: hunt: {(host ? $"spawned {huntAnimals.Count}, died {huntDied} (by the guest's body {huntDiedByGuest}, by others: {huntOthers}), kills told {NetSession.KillsSent}, by no one {NetSession.DeathsByNoOne}" : $"strikes {huntStrikes}, bodies fell here {huntFell}, kills told here {NetSession.KillsReceived}, credited {NetSession.KillsCredited}, striker gone {NetSession.KillsStrikerGone}, hero xp gained {HeroTotalXp() - huntXp0}, level {GameObject.Find("Player")?.GetComponent<HeroProgress>()?.Level}")}");
                NetSession s = NetSession.Current;
                GameObject me = GameObject.Find("Player");
                string other = "not seen";
                if (s != null && s.Remote.TryGet(host ? 1 : 0, UnitSnapshotWriter.HeroId, out Vector3 otherAt, out int share)) other = $"at {otherAt.x:0},{otherAt.z:0} health {share}";
                if (step == "duel")
                    report.AppendLine($"t {Time.realtimeSinceStartup:0}: duel: FPS {1000f / Mathf.Max(0.01f, frameSum / Mathf.Max(1, frameCount)):0}, worst frame {frameWorst:0} ms, own alive {(duel != null ? duel.Population : 0)}, others shown {(s != null ? s.Remote.Count : -1)}, kills credited {NetSession.KillsCredited} (told {NetSession.KillsReceived}, striker gone {NetSession.KillsStrikerGone}), own killed and told {NetSession.KillsSent}, by no one {NetSession.DeathsByNoOne}");
                frameSum = 0f;
                frameCount = 0;
                frameWorst = 0f;
                if (step == "diplomacy")
                    report.AppendLine($"t {Time.realtimeSinceStartup:0}: diplomacy: active {Diplomacy.Active}, told {(s != null ? s.DiplomacyTold : -1)}, kings known {Diplomacy.Sides().Count - 1}, at war with [{AtWar()}], kings' units hostile to me {KingsHostile()}");
                if (step == "lobby")
                    report.AppendLine($"t {Time.realtimeSinceStartup:0}: lobby: session {(s != null)}, hosting a lobby {NetSession.HostingLobby}, seated {(s != null && s.Seated)}, in a game {(s != null && s.Welcome != null)}, seats {(s != null && s.Lobby != null ? s.Lobby.Seats.Count : 0)}, from a save {(s != null && s.Lobby != null && s.Lobby.FromSave)}");
                report.AppendLine($"t {Time.realtimeSinceStartup:0}: player {NetSession.PlayerId}, number {(s != null ? s.Number : -1)}, in the game [{(s != null ? string.Join(",", s.Players) : "")}], on the world map {WorldMapData.Now().Count} kingdoms {(s != null ? s.PlayersOnMap().Count : 0)} players, seed {World.WorldSettings.Seed}, size {World.WorldSettings.Size}, kingdoms real {NpcKingdom.All.Count} far {KingdomRealm.Far.Count} bots {Bots()}, " +
                                  $"me at {(me != null ? $"{me.transform.position.x:0},{me.transform.position.z:0}" : "-")}, other hero {other}, my health {(me != null ? me.GetComponent<HealthComponent>().CurrentHealth : -1)}, blows struck {blows}, struck by another player {StruckByAnother()}, kills credited {NetSession.KillsCredited}, others' buildings {(s != null ? s.RemoteBuildingCount : -1)} the first at {(s != null ? s.StrikeShownBuilding(0, null) : "-")}, trees told {SaveLoad.WorldPersistence.Capture().Trees.Count}, others' zones {World.ZoneMap.ForeignCount}, guests {GuestBook.All.Count} save {(GuestBook.All.Count > 0 ? GuestBook.All[0].Save.Length : 0)}, life claims {(s != null ? s.LifeClaimCount : -1)}, clock {WorldClock.GameHours:0.00}, bodies {(s != null ? s.Remote.Count : -1)}, in {(s != null ? s.BytesIn / 1024 : 0)} KB out {(s != null ? s.BytesOut / 1024 : 0)} KB");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(log));
            File.WriteAllText(log, report.ToString());
            NetSession.Stop();
            Application.Quit(0);
        }

        // "-netdemostep hunt": the host stands by animals of its own; the guest alone strikes them down (its hero's experience)
        private readonly System.Collections.Generic.List<HealthComponent> huntAnimals = new System.Collections.Generic.List<HealthComponent>();
        private int huntDied, huntDiedByGuest, huntStrikes, huntFell, huntXp0 = -1;
        private string huntOthers = "";
        private float huntNext;
        private readonly System.Collections.Generic.HashSet<RemoteBody> huntStruck = new System.Collections.Generic.HashSet<RemoteBody>();

        private static int HeroTotalXp()
        {
            GameObject me = GameObject.Find("Player");
            HeroProgress p = me != null ? me.GetComponent<HeroProgress>() : null;
            if (p == null) return 0;
            int xp = p.Xp;
            for (int l = 1; l < p.Level; l++) xp += HeroProgress.XpForLevelUp(l);
            return xp;
        }

        private void Hunt(bool host, NetSession now, StringBuilder report)
        {
            if (Time.realtimeSinceStartup < huntNext) return;
            huntNext = Time.realtimeSinceStartup + 0.25f;
            GameObject me = GameObject.Find("Player");
            if (me == null) return;
            if (host)
            {
                bool guestSeen = false;
                now.Remote.ForEachHero(_ => guestSeen = true);
                if (!guestSeen || huntAnimals.Count > 0) return;
                for (int i = 0; i < 12; i++)
                {
                    AnimalType type = i % 4 == 3 ? AnimalType.Wolf : AnimalType.Deer;
                    GameObject a = AnimalModelBuilder.CreateAnimalPrefab(type, $"Hunt_{type}_{i}");
                    float angle = i * Mathf.PI * 2f / 12f;
                    Vector3 at = me.transform.position + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 14f;
                    at.y = RtsUnit.GetTerrainHeight(at);
                    a.transform.position = at;
                    HealthComponent hp = a.GetComponent<HealthComponent>();
                    huntAnimals.Add(hp);
                    hp.OnDeath += () =>
                    {
                        huntDied++;
                        CombatUnit by = hp.LastAttacker;
                        if (by != null && by.GetComponent<RemoteBody>() != null) huntDiedByGuest++;
                        else huntOthers += (by != null ? by.name : "none") + ";";
                    };
                }
                report.AppendLine($"t {Time.realtimeSinceStartup:0}: hunt: 12 animals put round the host's hero");
                return;
            }
            if (huntXp0 < 0)
            {
                me.GetComponent<HeroProgress>()?.AddXp(95); // (the first kill or two take it past level 2)
                huntXp0 = HeroTotalXp();
            }
            HealthComponent mine = me.GetComponent<HealthComponent>();
            if (mine != null) mine.InvulnerableUntil = Time.time + 5f; // (wolves bite back: the count is the point, not the fight)
            foreach (RemoteBody b in huntStruck) if (b == null || !b.Health.IsAlive) huntFell++;
            huntStruck.RemoveWhere(b => b == null || !b.Health.IsAlive);
            RemoteBody best = null;
            float bestD = 80f;
            foreach (RemoteBody b in FindObjectsByType<RemoteBody>(FindObjectsSortMode.None))
            {
                if (b.Owner != 0 || b.IsBuilding || b.Id == UnitSnapshotWriter.HeroId || b.Health == null || !b.Health.IsAlive || !b.name.StartsWith("Remote_")) continue;
                if (b.GetComponentInChildren<CharacterGear>() != null) continue; // people (the host's own): only animals
                float d = Vector3.Distance(b.transform.position, me.transform.position);
                if (d < bestD) { bestD = d; best = b; }
            }
            CharacterController cc = me.GetComponent<CharacterController>();
            if (best == null)
            {
                // Not there yet: it goes up to the host's hero first (its animals are round it)
                if (!now.Remote.TryGet(0, UnitSnapshotWriter.HeroId, out Vector3 hostAt, out _) || Vector3.Distance(hostAt, me.transform.position) < 10f) return;
                hostAt += new Vector3(3f, 0f, 3f);
                hostAt.y = RtsUnit.GetTerrainHeight(hostAt) + 0.5f;
                if (cc != null) cc.enabled = false;
                me.transform.position = hostAt;
                if (cc != null) cc.enabled = true;
                return;
            }
            Vector3 to = best.transform.position + (me.transform.position - best.transform.position).normalized * 1.5f;
            to.y = RtsUnit.GetTerrainHeight(to) + 0.1f;
            if (cc != null) cc.enabled = false;
            me.transform.position = to;
            me.transform.LookAt(new Vector3(best.transform.position.x, to.y, best.transform.position.z));
            if (cc != null) cc.enabled = true;
            CombatUnit sword = me.GetComponent<CombatUnit>();
            if (sword != null && sword.TryAttack(best.Health)) { huntStrikes++; huntStruck.Add(best); }
        }

        /// <summary>This hero was last struck by another player's unit, and knows whose (its body here).</summary>
        private static bool StruckByAnother()
        {
            HealthComponent me = Managers.GameContext.PlayerHealth;
            return me != null && me.LastAttacker != null && me.LastAttacker.GetComponent<RemoteBody>() != null;
        }

        /// <summary>Absent players' kingdoms kept by bots (GuestBot): far and real.</summary>
        private static int Bots()
        {
            int n = 0;
            foreach (SaveLoad.KingdomState k in KingdomRealm.Far) if (k.Guardian) n++;
            foreach (NpcKingdom k in NpcKingdom.All) if (k != null && k.Guardian) n++;
            return n;
        }

        /// <summary>Two armies facing each other, and they mean it.</summary>
        private static IEnumerator Muster(int units)
        {
            NpcKingdom a = NpcKingdom.Found(Arena + new Vector3(0f, 0f, 45f), "Північ", 0);
            NpcKingdom b = NpcKingdom.Found(Arena + new Vector3(0f, 0f, -45f), "Південь", 0);
            a.enabled = b.enabled = false;
            for (int i = 0; i < units / 2; i++)
            {
                a.AddSubject(UnitRank.Warrior, Row(a.Home, i, units / 2, 0.4f));
                b.AddSubject(UnitRank.Warrior, Row(b.Home, i, units / 2, -0.4f));
                if (i % 25 == 24) yield return null;
            }
            yield return null;
            foreach (HostileMobAI m in a.Subjects) m.OrderAttack(b.Hall);
            foreach (HostileMobAI m in b.Subjects) m.OrderAttack(a.Hall);
        }

        /// <summary>One side of a duel: its own warriors in rows from here, going away (way: +1 north, -1 south).</summary>
        private static NpcKingdom MusterSide(Vector3 front, float way, int units, string name, int team)
        {
            NpcKingdom side = NpcKingdom.Found(front + new Vector3(0f, 0f, way * 60f), name, 0);
            side.enabled = false;
            if (team >= 0) side.TeamForTests = team;
            for (int i = 0; i < units; i++) side.AddSubject(UnitRank.Warrior, Row(front, i, units, way * 0.4f));
            return side;
        }

        private static Vector3 Row(Vector3 centre, int i, int count, float back)
        {
            int side = Mathf.CeilToInt(Mathf.Sqrt(count));
            Vector3 p = centre + new Vector3((i % side - side * 0.5f) * 1.6f, 0f, (i / side) * 1.6f * Mathf.Sign(back));
            p.y = RtsUnit.GetTerrainHeight(p);
            return p;
        }
    }
}
