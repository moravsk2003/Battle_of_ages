using System;
using System.Collections.Generic;
using UnityEngine;
using BattleOfAges.Combat;
using BattleOfAges.Crafting;
using BattleOfAges.RTS;
using BattleOfAges.Utils;

namespace BattleOfAges.Net
{
    /// <summary>One unit in a snapshot, as it goes on the wire: position and heading quantized, health a share, what it wears. 11 bytes (§14.2).</summary>
    public struct UnitRow
    {
        public const int Bytes = 11;
        public ushort Id, X, Z;
        public byte Yaw, Health, Rank, Team, Gear;

        public void Write(byte[] b, int at)
        {
            b[at] = (byte)Id; b[at + 1] = (byte)(Id >> 8);
            b[at + 2] = (byte)X; b[at + 3] = (byte)(X >> 8);
            b[at + 4] = (byte)Z; b[at + 5] = (byte)(Z >> 8);
            b[at + 6] = Yaw; b[at + 7] = Health; b[at + 8] = Rank; b[at + 9] = Team; b[at + 10] = Gear;
        }

        public static UnitRow Read(byte[] b, int at) => new UnitRow
        {
            Id = (ushort)(b[at] | b[at + 1] << 8),
            X = (ushort)(b[at + 2] | b[at + 3] << 8),
            Z = (ushort)(b[at + 4] | b[at + 5] << 8),
            Yaw = b[at + 6], Health = b[at + 7], Rank = b[at + 8], Team = b[at + 9], Gear = b[at + 10]
        };
    }

    /// <summary>
    /// The owner's side of the snapshots (M8 step 3): ten times a second, every unit that has moved, turned or been hurt, and each
    /// of the others every RefreshSeconds (a packet may be lost, a player may have just joined), in packets that fit the fast
    /// channel. A unit gone says so a few times, with health 0.
    /// </summary>
    public sealed class UnitSnapshotWriter
    {
        public const byte Message = 1;
        public const float Interval = 0.1f, RefreshSeconds = 2f, MovedMetres = 0.2f;
        private const int Header = 1 + 4 + 2 + 2 + 1;
        /// <summary>The number a player's hero goes by (it has no place in the unit grid).</summary>
        public const ushort HeroId = 65535;
        private const int GoneRepeats = 4;
        public static readonly int RowsPerPacket = (NetLink.MaxUnreliableBytes - Header) / UnitRow.Bytes;

        /// <summary>Half the side of the square coordinates are quantized over: 16 km at 0.25 m a step.</summary>
        public const float HalfExtent = 8192f;

        private struct Known
        {
            public Component Owner;
            public ushort X, Z;
            public byte Yaw, Health, Rank, Team, Swing, Gear;
            public float SentAt;
            public int GoneLeft;
            public HealthComponent Hp;
            public CombatUnit Combat;
            public Equipment Worn;
        }

        private Known[] known = new Known[512];
        private readonly byte[] packet = new byte[NetLink.MaxUnreliableBytes];
        private float nextAt;
        private uint tick;

        public int RowsSent { get; private set; }
        /// <summary>The player whose units these are: their numbers mean something only with this.</summary>
        public byte Owner { get; set; }
        /// <summary>This player's hero, sent as well.</summary>
        public HealthComponent Hero { get; set; }
        private float heroSentAt = float.NegativeInfinity;
        private UnitRow heroLast;
        private HealthComponent heroCombatOf;
        private CombatUnit heroCombat;
        private Equipment heroWorn;
        private CharacterController heroBody;

        /// <summary>A hero's row has no team to tell (it is always its player's): its Team byte says how high its feet are above the
        /// ground instead, in LiftStep metres, so that a jump, a wall or another's head shows on the other machines.</summary>
        public const float LiftStep = 0.1f;
        public static byte LiftByte(float metres) => metres < LiftStep * 1.5f ? (byte)0 : (byte)Mathf.Clamp(Mathf.RoundToInt(metres / LiftStep), 0, 255);

        public static ushort Quantize(float v) => (ushort)Mathf.Clamp(Mathf.RoundToInt((v + HalfExtent) / (2f * HalfExtent) * 65535f), 0, 65535);
        public static float Unquantize(ushort q) => q / 65535f * 2f * HalfExtent - HalfExtent;

        /// <summary>Sends what is due to everyone on the link, when it is due.</summary>
        public void Tick(NetLink link, float now)
        {
            if (now < nextAt) return;
            nextAt = now + Interval;
            tick++;
            if (known.Length < UnitSpatialGrid.Capacity) Array.Resize(ref known, Mathf.Max(UnitSpatialGrid.Capacity, known.Length * 2));
            int rows = 0;
            for (int id = 0; id < UnitSpatialGrid.Capacity; id++)
            {
                if (!Due(id, now, out UnitRow row)) continue;
                row.Write(packet, Header + rows * UnitRow.Bytes);
                RowsSent++;
                if (++rows == RowsPerPacket) { Flush(link, rows, now); rows = 0; }
            }
            if (Hero != null && HeroDue(now, out UnitRow hero))
            {
                hero.Write(packet, Header + rows * UnitRow.Bytes);
                RowsSent++;
                rows++;
            }
            if (rows > 0) Flush(link, rows, now);
        }

        private bool HeroDue(float now, out UnitRow row)
        {
            Vector3 p = Hero.transform.position;
            row = new UnitRow
            {
                Id = HeroId, X = Quantize(p.x), Z = Quantize(p.z), Yaw = (byte)Mathf.RoundToInt(Mathf.Repeat(Hero.transform.eulerAngles.y, 360f) / 360f * 255f),
                Health = Hero.IsAlive ? (byte)Mathf.Clamp(Mathf.CeilToInt((float)Hero.CurrentHealth / Mathf.Max(1, Hero.MaxHealth) * 200f), 1, 200) : (byte)0,
                Rank = (byte)UnitRank.General
            };
            if (heroCombatOf != Hero)
            {
                heroCombatOf = Hero;
                heroCombat = Hero.GetComponent<CombatUnit>();
                heroWorn = Hero.GetComponent<Equipment>();
                heroBody = Hero.GetComponent<CharacterController>();
            }
            float feet = heroBody != null ? Hero.transform.TransformPoint(heroBody.center).y - heroBody.height * 0.5f * Hero.transform.lossyScale.y : p.y;
            row.Team = LiftByte(feet - RtsUnit.GetTerrainHeight(p));
            if (heroCombat != null && (heroCombat.AttacksStarted & 1) != 0) row.Rank |= SwingBit;
            row.Rank |= PackOf(heroWorn, row.Rank);
            bool same = row.X == heroLast.X && row.Z == heroLast.Z && row.Yaw == heroLast.Yaw && row.Health == heroLast.Health && row.Rank == heroLast.Rank && row.Team == heroLast.Team;
            if (same && now - heroSentAt < RefreshSeconds) return false;
            row.Gear = GearOf(heroWorn);
            heroLast = row;
            heroSentAt = now;
            return true;
        }

        /// <summary>What a row's Rank byte says beyond a rank: a camp's raider or an animal has a look of its own.</summary>
        public const byte MobLook = 16, AnimalLook = 64;
        /// <summary>The Rank byte's top bit: flips with each swing the unit begins, so that a swing shows on the other machines.</summary>
        public const byte SwingBit = 128;
        /// <summary>
        /// A person's Rank byte (below MobLook: ranks 0..3 take two bits) with this set: what is on its chest is a backpack,
        /// not armour (the Gear byte has one bit for the chest and no room for more). Rows stay 11 bytes.
        /// </summary>
        public const byte PackBit = 8;

        /// <summary>PackBit when a person wears a backpack (rank: the Rank byte so far; animals and camp raiders wear none).</summary>
        public static byte PackOf(Equipment worn, byte rank)
        {
            if (worn == null || (rank & ~SwingBit) >= MobLook) return 0;
            Item chest = worn[EquipSlot.Chest];
            return !chest.IsEmpty && chest.Type == ItemType.Backpack ? PackBit : (byte)0;
        }

        /// <summary>Takes PackBit out of a person's Rank byte (SwingBit already out): whether it wears a backpack.</summary>
        public static bool TakePack(ref UnitRow row)
        {
            if (row.Rank >= MobLook || (row.Rank & PackBit) == 0) return false;
            row.Rank = (byte)(row.Rank & ~PackBit);
            return true;
        }
        /// <summary>A gone row's Yaw: it fell in battle (else it only left, a far army folding up).</summary>
        public const byte FellYaw = 1;

        // The Gear byte: the weapon in the low three bits, then a bit for each other slot
        private const int WeaponMask = 7, ShieldBit = 8, HelmetBit = 16, ChestBit = 32, GlovesBit = 64, BootsBit = 128;
        private static readonly ItemType[] Weapons = { ItemType.Sword, ItemType.Bow, ItemType.Staff, ItemType.Axe, ItemType.Pickaxe, ItemType.Crossbow };
        /// <summary>A level for what is shown: the level changes the stats, which stay with the owner.</summary>
        private const int ShownLevel = 1;

        /// <summary>What a unit wears, in the byte that goes with it.</summary>
        public static byte GearOf(Equipment worn)
        {
            if (worn == null) return 0;
            int gear = 0;
            Item weapon = worn[EquipSlot.Weapon];
            if (!weapon.IsEmpty) gear = Array.IndexOf(Weapons, weapon.Type) + 1;
            if (!worn[EquipSlot.Shield].IsEmpty) gear |= ShieldBit;
            if (!worn[EquipSlot.Helmet].IsEmpty) gear |= HelmetBit;
            if (!worn[EquipSlot.Chest].IsEmpty) gear |= ChestBit;
            if (!worn[EquipSlot.Gloves].IsEmpty) gear |= GlovesBit;
            if (!worn[EquipSlot.Boots].IsEmpty) gear |= BootsBit;
            return (byte)gear;
        }

        /// <summary>The same byte read: the pieces to show.</summary>
        public static void ReadGear(byte gear, bool withHelmet, List<Item> into, bool backpack = false)
        {
            into.Clear();
            int weapon = gear & WeaponMask;
            if (weapon > 0 && weapon <= Weapons.Length) into.Add(new Item(Weapons[weapon - 1], ShownLevel));
            if ((gear & ShieldBit) != 0) into.Add(new Item(ItemType.Shield, ShownLevel));
            if ((gear & HelmetBit) != 0 || withHelmet) into.Add(new Item(ItemType.Helmet, ShownLevel));
            if ((gear & ChestBit) != 0) into.Add(new Item(backpack ? ItemType.Backpack : ItemType.Armor, ShownLevel));
            if ((gear & GlovesBit) != 0) into.Add(new Item(ItemType.Gloves, ShownLevel));
            if ((gear & BootsBit) != 0) into.Add(new Item(ItemType.Boots, ShownLevel));
        }

        private static byte Look(Component owner)
        {
            if (owner is AI.PeacefulAnimalAI animal) return (byte)(AnimalLook + (int)animal.Type);
            if (owner is AI.HostileMobAI mob && mob.Kingdom == null) return (byte)(MobLook + (int)mob.MobType);
            UnitProgress p = owner.GetComponent<UnitProgress>();
            return p != null ? (byte)p.Rank : (byte)0;
        }

        private bool Due(int id, float now, out UnitRow row)
        {
            row = default;
            ref Known k = ref known[id];
            bool alive = UnitSpatialGrid.IsAlive(id);
            if (!alive)
            {
                if (k.GoneLeft <= 0) return false;
                k.GoneLeft--;
                byte fell = k.Hp != null && !k.Hp.IsAlive ? FellYaw : (byte)0;
                if (k.GoneLeft == 0) k.Owner = null;
                row = new UnitRow { Id = (ushort)id, X = k.X, Z = k.Z, Yaw = fell, Health = 0, Rank = k.Rank, Team = k.Team };
                return true;
            }
            Component owner = UnitSpatialGrid.Owner(id);
            if (owner == null || owner is RemoteBody) return false; // only what is simulated here
            if (k.Owner != owner)
            {
                // A new unit (a number is used again when one dies)
                k = default;
                k.Owner = owner;
                k.Rank = Look(owner);
                k.Team = (byte)Mathf.Clamp(UnitSpatialGrid.Team(id), 0, 255);
                k.SentAt = float.NegativeInfinity;
                k.Health = 255;
                k.Combat = owner.GetComponent<CombatUnit>();
                k.Worn = owner.GetComponent<Equipment>();
            }
            Vector3 p3 = UnitSpatialGrid.Position(id);
            ushort x = Quantize(p3.x), z = Quantize(p3.z);
            byte yaw = (byte)Mathf.RoundToInt(Mathf.Repeat(owner.transform.eulerAngles.y, 360f) / 360f * 255f);
            HealthComponent hp = UnitSpatialGrid.Health(id);
            byte health = (byte)Mathf.Clamp(Mathf.CeilToInt((float)hp.CurrentHealth / Mathf.Max(1, hp.MaxHealth) * 200f), 1, 200);
            float step = MovedMetres / (2f * HalfExtent) * 65535f;
            byte swing = k.Combat != null && (k.Combat.AttacksStarted & 1) != 0 ? SwingBit : (byte)0;
            bool changed = Mathf.Abs(x - k.X) > step || Mathf.Abs(z - k.Z) > step || Mathf.Abs(yaw - k.Yaw) > 4 || health != k.Health || swing != k.Swing;
            if (!changed && now - k.SentAt < RefreshSeconds) return false;
            k.X = x; k.Z = z; k.Yaw = yaw; k.Health = health; k.Swing = swing; k.SentAt = now; k.GoneLeft = GoneRepeats;
            k.Hp = hp;
            k.Gear = GearOf(k.Worn);
            row = new UnitRow { Id = (ushort)id, X = x, Z = z, Yaw = yaw, Health = health, Rank = (byte)(k.Rank | swing | PackOf(k.Worn, k.Rank)), Team = k.Team, Gear = k.Gear };
            return true;
        }

        private void Flush(NetLink link, int rows, float now)
        {
            packet[0] = Message;
            packet[1] = (byte)tick; packet[2] = (byte)(tick >> 8); packet[3] = (byte)(tick >> 16); packet[4] = (byte)(tick >> 24);
            ushort millis = (ushort)Mathf.RoundToInt(Mathf.Repeat(now, 60f) * 1000f);
            packet[5] = (byte)millis; packet[6] = (byte)(millis >> 8);
            packet[7] = (byte)rows; packet[8] = (byte)(rows >> 8);
            packet[9] = Owner;
            link.SendAll(NetChannel.Fast, packet, Header + rows * UnitRow.Bytes);
        }

        /// <summary>Whose units a snapshot packet tells of.</summary>
        public static byte OwnerOf(byte[] b) => b[9];

        /// <summary>The rows of a snapshot packet into the visitor; false if it is not one or is cut short.</summary>
        public static bool Read(byte[] b, int length, Action<UnitRow> visit)
        {
            if (length < Header || b[0] != Message) return false;
            int rows = b[7] | b[8] << 8;
            if (Header + rows * UnitRow.Bytes > length) return false;
            for (int i = 0; i < rows; i++) visit(UnitRow.Read(b, Header + i * UnitRow.Bytes));
            return true;
        }
    }

    /// <summary>
    /// Someone else's unit or building here: it can be struck, by units through the grid or by a hero's blow, but its health is its
    /// owner's. A hit goes to the owner (NetSession.SendHit); what comes back in the snapshots is the truth. It never dies here.
    /// </summary>
    public sealed class RemoteBody : MonoBehaviour
    {
        public int Owner;
        public int Id;
        public bool IsBuilding;
        /// <summary>A building its owner cannot lose (a house, a bot's): blows reach the owner, but its bar here stays whole.</summary>
        public bool Unbreakable;
        public HealthComponent Health { get; private set; }

        public void Setup(int owner, int id, bool building, int health)
        {
            Owner = owner;
            Id = id;
            IsBuilding = building;
            Health = gameObject.AddComponent<HealthComponent>();
            Health.InitializeHealth(health);
            Health.OnTakeDamage += OnHit;
        }

        private void OnHit(int damage)
        {
            NetSession.Current?.SendHit(Owner, Id, IsBuilding, damage, Health.LastAttacker);
            if (Unbreakable) Health.SetCurrentHealth(Health.MaxHealth);
            else if (Health.CurrentHealth < 1) Health.SetCurrentHealth(1); // its owner decides when it falls
        }

        private void OnDestroy() { if (Health != null) Health.OnTakeDamage -= OnHit; }

        /// <summary>Its owner says it has fallen: it falls here too, and lies as the fallen do.</summary>
        public void Fall()
        {
            Health.OnTakeDamage -= OnHit;
            UnitCorpse.AttachTo(gameObject);
            Health.FallNow();
        }
    }

    /// <summary>
    /// A player's view of units it does not simulate (M8 step 3): a body for each, a little behind the snapshots so it moves between
    /// two known places. No AI: what it looks like and wears, its swing and its fall, and something to strike.
    /// </summary>
    public sealed class RemoteUnits : MonoBehaviour
    {
        private const float RenderDelay = 0.15f, ForgetAfter = 6f;
        private const int SpawnsPerFrame = 40;
        private const float BodyRadius = 0.45f;

        private sealed class Body
        {
            public Transform Root;
            public Vector3 From, To;
            public float FromAt, ToAt, FromYaw, ToYaw, LastHeard;
            public byte Rank, Team, Health, Gear, Swing;
            public bool Pack; // a backpack on its chest (UnitSnapshotWriter.PackBit)
            public RemoteBody Mark;
            public CharacterAnimationDriver Driver;
            public int GridId = -1;
        }

        /// <summary>The side of another player's units here (each player's own are TeamPlayer on its machine).</summary>
        public static int TeamOf(int rowTeam, int owner) => rowTeam == UnitSpatialGrid.TeamPlayer ? RemotePlayerTeam + owner : rowTeam;
        public const int RemotePlayerTeam = 1000;

        /// <summary>Other players' heroes as they are here.</summary>
        public void ForEachHero(System.Action<RemoteBody> visit)
        {
            foreach (KeyValuePair<int, Body> kv in bodies)
                if ((kv.Key & 0xFFFF) == UnitSnapshotWriter.HeroId && kv.Value.Mark != null) visit(kv.Value.Mark);
        }

        private readonly Dictionary<int, Body> bodies = new Dictionary<int, Body>();
        private readonly Dictionary<int, UnitRow> waiting = new Dictionary<int, UnitRow>();
        private readonly List<int> forget = new List<int>();
        private readonly List<Item> worn = new List<Item>(6);
        private Action<UnitRow> onRow;
        private int owner;

        /// <summary>A body's key: a unit's number means something only with its owner.</summary>
        public static int Key(int owner, ushort id) => owner << 16 | id;

        /// <summary>This player: its own units, should they come back to it, are not shown twice.</summary>
        public byte? Self { get; set; }

        /// <summary>Show the bodies (false: numbers only, for tests of the wire).</summary>
        public bool WithModels { get; set; } = true;
        public int Count => bodies.Count;

        /// <summary>A snapshot packet has come.</summary>
        public bool Apply(byte[] data, int length)
        {
            if (onRow == null) onRow = OnRow;
            if (length < 10) return false;
            owner = UnitSnapshotWriter.OwnerOf(data);
            if (Self.HasValue && owner == Self.Value) return true;
            return UnitSnapshotWriter.Read(data, length, onRow);
        }

        /// <summary>A hero's row: how high it is (its Team byte), and its team put back.</summary>
        private static float LiftOf(ref UnitRow row)
        {
            if (row.Id != UnitSnapshotWriter.HeroId) return 0f;
            float lift = row.Team * UnitSnapshotWriter.LiftStep;
            row.Team = UnitSpatialGrid.TeamPlayer;
            return lift;
        }

        private void OnRow(UnitRow row)
        {
            int key = Key(owner, row.Id);
            byte swing = (byte)(row.Rank & UnitSnapshotWriter.SwingBit);
            row.Rank &= unchecked((byte)~UnitSnapshotWriter.SwingBit);
            UnitRow raw = row; // (a hero's lift and its backpack still in it, for its spawn)
            bool pack = UnitSnapshotWriter.TakePack(ref row);
            float lift = LiftOf(ref row);
            if (row.Health == 0)
            {
                waiting.Remove(key);
                if (row.Yaw == UnitSnapshotWriter.FellYaw && row.Id != UnitSnapshotWriter.HeroId && row.Rank < UnitSnapshotWriter.AnimalLook) Fall(key);
                else Remove(key);
                return;
            }
            if (bodies.TryGetValue(key, out Body gone) && gone.Root == null) Remove(key); // (lost to a scene load)
            if (bodies.TryGetValue(key, out Body b) && b.Rank == row.Rank && b.Team == row.Team)
            {
                Retarget(b, row, lift);
                if (swing != b.Swing)
                {
                    b.Swing = swing;
                    if (b.Driver != null) b.Driver.PlaySwing();
                }
                if (row.Gear != b.Gear || pack != b.Pack)
                {
                    b.Gear = row.Gear;
                    b.Pack = pack;
                    Wear(b, row.Id);
                }
            }
            else
            {
                if (b != null) Remove(key); // the number has passed to another unit
                waiting[key] = raw; // a few a frame (a sudden army was a hitch)
            }
        }

        private void Retarget(Body b, UnitRow row, float lift)
        {
            float now = Time.time;
            b.From = b.Root.position;
            b.FromYaw = b.Root.eulerAngles.y;
            b.FromAt = now;
            b.To = PlaceOf(row, lift);
            b.ToYaw = row.Yaw / 255f * 360f;
            b.ToAt = now + RenderDelay;
            b.LastHeard = now;
            b.Health = row.Health;
            HealthComponent hp = b.Mark.Health;
            hp.SetCurrentHealth(Mathf.Max(1, Mathf.RoundToInt(row.Health / 200f * hp.MaxHealth)));
        }

        private static Vector3 PlaceOf(UnitRow row, float lift = 0f)
        {
            float x = UnitSnapshotWriter.Unquantize(row.X), z = UnitSnapshotWriter.Unquantize(row.Z);
            // Its owner may have no such tree loaded (a kingdom far from the host walks where no chunk is): it shows beside it, not in it
            if (World.SolidProps.Inside(new Vector3(x, 0f, z), BodyRadius, out Vector3 way)) { x += way.x; z += way.z; }
            return new Vector3(x, RtsUnit.GetTerrainHeight(new Vector3(x, 0f, z)) + lift, z);
        }

        private void Spawn(int key, UnitRow row)
        {
            // Each a root of its own: a thousand moving children of one parent all go through one hierarchy
            bool pack = UnitSnapshotWriter.TakePack(ref row);
            float lift = LiftOf(ref row);
            var go = new GameObject("Remote_" + row.Id);
            go.transform.SetPositionAndRotation(PlaceOf(row, lift), Quaternion.Euler(0f, row.Yaw / 255f * 360f, 0f));
            if (WithModels) DressBody(go, row);
            var b = new Body { Root = go.transform, Rank = row.Rank, Team = row.Team, Health = row.Health, Gear = row.Gear, Pack = pack, LastHeard = Time.time };
            b.Driver = go.GetComponentInChildren<CharacterAnimationDriver>();
            int who = key >> 16;
            int rank = row.Rank < UnitSnapshotWriter.MobLook ? Mathf.Clamp(row.Rank, 0, GameBalance.RankHealth.Length - 1) : 1;
            b.Mark = go.AddComponent<RemoteBody>();
            b.Mark.Setup(who, row.Id, false, GameBalance.RankHealth[rank] * (row.Id == UnitSnapshotWriter.HeroId ? 3 : 1));
            if (WithModels)
            {
                // Solid and hittable the way units are: a capsule the probes pass by and a blow finds
                CharacterController cc = go.AddComponent<CharacterController>();
                cc.height = 2f; cc.radius = BodyRadius; cc.center = new Vector3(0f, 1f, 0f);
            }
            b.GridId = UnitSpatialGrid.Register(b.Mark, b.Mark.Health, TeamOf(row.Team, who), BodyRadius);
            if (WithModels) Wear(b, row.Id);
            b.To = b.From = go.transform.position;
            b.ToYaw = b.FromYaw = go.transform.eulerAngles.y;
            b.ToAt = b.FromAt = Time.time;
            bodies[key] = b;
        }

        /// <summary>What it is known to wear, on its model. A hero always has its helmet: under it the model has a bare head with no hair.</summary>
        private void Wear(Body b, ushort id)
        {
            CharacterGear gear = b.Root != null ? b.Root.GetComponentInChildren<CharacterGear>() : null;
            if (gear == null) return;
            UnitSnapshotWriter.ReadGear(b.Gear, id == UnitSnapshotWriter.HeroId, worn, b.Pack);
            gear.Show(worn);
            if (!gear.WrongSculpt) return;
            // A knight took a bow (or put it down): his sculpt holds the other weapon
            GameObject model = HumanoidModelBuilder.CreateHumanoidModel(gear.Type, gear.name, gear.HoldsBow);
            model.transform.SetParent(gear.transform.parent, false);
            model.transform.localPosition = gear.transform.localPosition;
            model.transform.localRotation = gear.transform.localRotation;
            gear.gameObject.SetActive(false);
            gear.transform.SetParent(null, false);
            Destroy(gear.gameObject);
            b.Driver = model.GetComponentInChildren<CharacterAnimationDriver>();
            model.GetComponentInChildren<CharacterGear>().Show(worn);
        }

        private static void DressBody(GameObject go, UnitRow row)
        {
            if (row.Rank >= UnitSnapshotWriter.AnimalLook)
            {
                // Its model off a real animal, whose works go at once
                GameObject real = AnimalModelBuilder.CreateAnimalPrefab((AI.AnimalType)(row.Rank - UnitSnapshotWriter.AnimalLook), "RemoteAnimal");
                while (real.transform.childCount > 0) real.transform.GetChild(0).SetParent(go.transform, false);
                DestroyImmediate(real);
                return;
            }
            HumanoidModelBuilder.HumanType look;
            if (row.Id == UnitSnapshotWriter.HeroId) look = HumanoidModelBuilder.HumanType.HeroPlayer;
            else if (row.Rank >= UnitSnapshotWriter.MobLook)
            {
                var mob = (AI.HostileMobType)(row.Rank - UnitSnapshotWriter.MobLook);
                look = mob == AI.HostileMobType.WarlordGuard ? HumanoidModelBuilder.HumanType.Warlord : mob == AI.HostileMobType.Goblin ? HumanoidModelBuilder.HumanType.Goblin : HumanoidModelBuilder.HumanType.Bandit;
            }
            else look = ModelFor((UnitRank)row.Rank);
            GameObject model = HumanoidModelBuilder.CreateHumanoidModel(look, "VisualModel");
            model.transform.SetParent(go.transform, false);
        }

        private static HumanoidModelBuilder.HumanType ModelFor(UnitRank rank) => RankLooks.ModelFor(rank);

        /// <summary>All of a player who has left.</summary>
        public void ForgetOwner(int who)
        {
            forget.Clear();
            foreach (int key in bodies.Keys) if (key >> 16 == who) forget.Add(key);
            foreach (int key in forget) Remove(key);
            forget.Clear();
            foreach (int key in waiting.Keys) if (key >> 16 == who) forget.Add(key);
            foreach (int key in forget) waiting.Remove(key);
        }

        /// <summary>Fallen in battle: it plays its fall and lies there, and is nobody's business any more.</summary>
        private void Fall(int id)
        {
            if (!bodies.TryGetValue(id, out Body b)) return;
            if (!WithModels || b.Root == null) { Remove(id); return; }
            bodies.Remove(id);
            if (b.GridId >= 0) UnitSpatialGrid.Unregister(b.GridId);
            b.Mark.Fall();
        }

        private void Remove(int id)
        {
            if (!bodies.TryGetValue(id, out Body b)) return;
            bodies.Remove(id);
            if (b.GridId >= 0) UnitSpatialGrid.Unregister(b.GridId);
            if (b.Root != null) Destroy(b.Root.gameObject);
        }

        private void OnDestroy()
        {
            foreach (Body b in bodies.Values)
            {
                if (b.GridId >= 0) UnitSpatialGrid.Unregister(b.GridId);
                if (b.Root != null) Destroy(b.Root.gameObject);
            }
            bodies.Clear();
        }

        /// <summary>The body here of another player's unit (null: not shown here).</summary>
        public RemoteBody BodyOf(int owner, ushort id) => bodies.TryGetValue(Key(owner, id), out Body b) && b.Root != null ? b.Mark : null;

        /// <summary>What is known of a unit now (tests).</summary>
        public bool TryGet(int owner, ushort id, out Vector3 at, out int healthShare)
        {
            at = default;
            healthShare = 0;
            if (!bodies.TryGetValue(Key(owner, id), out Body b) || b.Root == null) return false;
            at = b.Root.position;
            healthShare = b.Health;
            return true;
        }

        private void LateUpdate()
        {
            if (waiting.Count > 0)
            {
                int spawned = 0;
                forget.Clear();
                foreach (KeyValuePair<int, UnitRow> w in waiting)
                {
                    if (spawned++ >= SpawnsPerFrame) break;
                    Spawn(w.Key, w.Value);
                    forget.Add(w.Key);
                }
                foreach (int id in forget) waiting.Remove(id);
            }
            float now = Time.time;
            forget.Clear();
            foreach (KeyValuePair<int, Body> kv in bodies)
            {
                Body b = kv.Value;
                // (a body made before a scene load went with the old scene: forgotten, it comes again with the next row)
                if (now - b.LastHeard > ForgetAfter || b.Root == null) { forget.Add(kv.Key); continue; }
                float t = b.ToAt > b.FromAt ? Mathf.Clamp01((now - b.FromAt) / (b.ToAt - b.FromAt)) : 1f;
                b.Root.SetPositionAndRotation(Vector3.Lerp(b.From, b.To, t), Quaternion.Euler(0f, Mathf.LerpAngle(b.FromYaw, b.ToYaw, t), 0f));
            }
            foreach (int id in forget) Remove(id);
        }
    }
}
