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
    /// A player hero's exact pose on the wire (29 bytes): full-precision world feet position, facing angle, sender timestamp and
    /// monotonic sequence number. Sent on its own fast packet at 20 Hz so heroes move smoothly without 0.25 m grid steps or waiting
    /// behind multi-packet NPC bursts.
    /// </summary>
    public struct HeroPose
    {
        public const int Bytes = 29;
        public byte Owner;
        public uint Seq;
        public float Time;
        public Vector3 Position;
        public float Yaw;
        public byte Health, Flags, Gear;

        public void Write(byte[] b)
        {
            b[0] = UnitSnapshotWriter.HeroMessage;
            b[1] = Owner;
            WriteUInt(b, 2, Seq);
            WriteFloat(b, 6, Time);
            WriteFloat(b, 10, Position.x);
            WriteFloat(b, 14, Position.y);
            WriteFloat(b, 18, Position.z);
            WriteFloat(b, 22, Yaw);
            b[26] = Health;
            b[27] = Flags;
            b[28] = Gear;
        }

        public static bool TryRead(byte[] b, int length, out HeroPose pose)
        {
            pose = default;
            if (length < Bytes || b[0] != UnitSnapshotWriter.HeroMessage) return false;
            pose = new HeroPose
            {
                Owner = b[1],
                Seq = ReadUInt(b, 2),
                Time = ReadFloat(b, 6),
                Position = new Vector3(ReadFloat(b, 10), ReadFloat(b, 14), ReadFloat(b, 18)),
                Yaw = ReadFloat(b, 22),
                Health = b[26],
                Flags = b[27],
                Gear = b[28]
            };
            return true;
        }

        private static void WriteUInt(byte[] b, int at, uint v)
        {
            b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); b[at + 2] = (byte)(v >> 16); b[at + 3] = (byte)(v >> 24);
        }

        private static uint ReadUInt(byte[] b, int at) =>
            (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));

        private static void WriteFloat(byte[] b, int at, float v) => WriteUInt(b, at, (uint)BitConverter.SingleToInt32Bits(v));
        private static float ReadFloat(byte[] b, int at) => BitConverter.Int32BitsToSingle((int)ReadUInt(b, at));
    }

    /// <summary>
    /// The owner's side of the snapshots (M8 step 3): ten times a second, every unit that has moved, turned or been hurt, and each
    /// of the others every RefreshSeconds (a packet may be lost, a player may have just joined), in packets that fit the fast
    /// channel. A unit gone says so a few times, with health 0. The player's hero goes on its own 20 Hz full-precision packet.
    /// </summary>
    public sealed class UnitSnapshotWriter
    {
        public const byte Message = 1;
        /// <summary>Dedicated high-rate hero pose message (added after NetSession's DiplomacyOrderMessage = 23).</summary>
        public const byte HeroMessage = 24;
        public const float Interval = 0.1f, RefreshSeconds = 2f, MovedMetres = 0.2f;
        public const float HeroInterval = 0.05f, HeroRefreshSeconds = 0.5f;
        private const int Header = 1 + 4 + 2 + 2 + 1;
        /// <summary>The number a player's hero goes by (it has no place in the unit grid).</summary>
        public const ushort HeroId = 65535;
        private const int GoneRepeats = 4, HeroTailRepeats = 4;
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
        private readonly byte[] heroPacket = new byte[HeroPose.Bytes];
        private float nextAt, heroNextAt;
        private uint tick, heroSeq;

        public int RowsSent { get; private set; }
        /// <summary>The player whose units these are: their numbers mean something only with this.</summary>
        public byte Owner { get; set; }
        /// <summary>This player's hero, sent as well.</summary>
        public HealthComponent Hero { get; set; }
        private float heroSentAt = float.NegativeInfinity;
        private bool heroHasLast;
        private Vector3 heroLastPos;
        private float heroLastYaw;
        private byte heroLastHealth, heroLastFlags, heroLastGear;
        private int heroTailLeft;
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
            TickHero(link, now);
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
            if (rows > 0) Flush(link, rows, now);
        }

        private void TickHero(NetLink link, float now)
        {
            if (Hero == null || now < heroNextAt) return;
            heroNextAt = heroNextAt <= 0f || now - heroNextAt > HeroInterval * 2f ? now + HeroInterval : heroNextAt + HeroInterval;
            if (heroCombatOf != Hero)
            {
                heroCombatOf = Hero;
                heroCombat = Hero.GetComponent<CombatUnit>();
                heroWorn = Hero.GetComponent<Equipment>();
                heroBody = Hero.GetComponent<CharacterController>();
            }
            Vector3 p = Hero.transform.position;
            float feetY = heroBody != null ? Hero.transform.TransformPoint(heroBody.center).y - heroBody.height * 0.5f * Hero.transform.lossyScale.y : p.y;
            Vector3 feetPos = new Vector3(p.x, feetY, p.z);
            float yaw = Mathf.Repeat(Hero.transform.eulerAngles.y, 360f);
            byte health = Hero.IsAlive ? (byte)Mathf.Clamp(Mathf.CeilToInt((float)Hero.CurrentHealth / Mathf.Max(1, Hero.MaxHealth) * 200f), 1, 200) : (byte)0;
            byte flags = 0;
            if (heroCombat != null && (heroCombat.AttacksStarted & 1) != 0) flags |= SwingBit;
            flags |= PackOf(heroWorn, (byte)UnitRank.General);
            byte gear = GearOf(heroWorn);

            bool changed = !heroHasLast
                || (feetPos - heroLastPos).sqrMagnitude > 2.5e-5f
                || Mathf.Abs(Mathf.DeltaAngle(yaw, heroLastYaw)) > 0.25f
                || health != heroLastHealth || flags != heroLastFlags || gear != heroLastGear;
            if (changed) heroTailLeft = HeroTailRepeats;
            else if (heroTailLeft > 0) heroTailLeft--;
            else if (health == 0 || now - heroSentAt < HeroRefreshSeconds) return;

            heroHasLast = true;
            heroLastPos = feetPos;
            heroLastYaw = yaw;
            heroLastHealth = health;
            heroLastFlags = flags;
            heroLastGear = gear;
            heroSentAt = now;

            var pose = new HeroPose
            {
                Owner = Owner,
                Seq = ++heroSeq,
                Time = now,
                Position = feetPos,
                Yaw = yaw,
                Health = health,
                Flags = flags,
                Gear = gear
            };
            pose.Write(heroPacket);
            RowsSent++;
            link.SendAll(NetChannel.Fast, heroPacket, HeroPose.Bytes);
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
    /// A player's view of units it does not simulate (M8 step 3): a body for each, buffered behind the snapshots in sender time so
    /// jitter and short packet loss play out smoothly instead of freezing and teleporting. No AI: what it looks like and wears, its
    /// swing and its fall, and something to strike.
    /// </summary>
    public sealed class RemoteUnits : MonoBehaviour
    {
        private const float ForgetAfter = 6f;
        private const float HeroBaseDelay = 0.09f, HeroMaxDelay = 0.25f;
        private const float UnitBaseDelay = 0.12f, UnitMaxDelay = 0.30f;
        private const float MaxExtrapolate = 0.15f, MaxExtrapolateSpeed = 45f, TeleportDistance = 15f;
        private const int SampleCapacity = 12;
        private const int SpawnsPerFrame = 40;
        private const float BodyRadius = 0.45f;

        private struct Sample
        {
            public float Time;
            public Vector3 Pos;
            public float Yaw;
        }

        private struct WaitingRow
        {
            public UnitRow Row;
            public float Time;
            public uint Tick;
        }

        private sealed class OwnerClock
        {
            public ushort LastMillis;
            public double Time;
        }

        private sealed class Body
        {
            public Transform Root;
            public readonly Sample[] Samples = new Sample[SampleCapacity];
            public int SampleCount;
            public bool IsHero, HasClock, Extrapolating;
            public uint LastTick;
            public float ClockOffset, Jitter, RenderDelay, PlayTime, LastHeard;
            public Vector3 Correction;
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
        private readonly Dictionary<int, WaitingRow> waiting = new Dictionary<int, WaitingRow>();
        private readonly Dictionary<int, HeroPose> waitingHeroes = new Dictionary<int, HeroPose>();
        private readonly Dictionary<int, uint> lastHeroSeq = new Dictionary<int, uint>();
        private readonly Dictionary<int, OwnerClock> ownerClocks = new Dictionary<int, OwnerClock>();
        private readonly List<int> forget = new List<int>();
        private readonly List<Item> worn = new List<Item>(6);
        private Action<UnitRow> onRow;
        private int owner;
        private uint packetTick;
        private float packetTime;

        /// <summary>A body's key: a unit's number means something only with its owner.</summary>
        public static int Key(int owner, ushort id) => owner << 16 | id;

        /// <summary>This player: its own units, should they come back to it, are not shown twice.</summary>
        public byte? Self { get; set; }

        /// <summary>Show the bodies (false: numbers only, for tests of the wire).</summary>
        public bool WithModels { get; set; } = true;
        public int Count => bodies.Count;

        /// <summary>A snapshot packet has come (unit batch or dedicated hero pose).</summary>
        public bool Apply(byte[] data, int length)
        {
            if (length < 1) return false;
            if (data[0] == UnitSnapshotWriter.HeroMessage) return ApplyHero(data, length);
            if (onRow == null) onRow = OnRow;
            if (length < 10) return false;
            owner = UnitSnapshotWriter.OwnerOf(data);
            if (Self.HasValue && owner == Self.Value) return true;
            packetTick = (uint)(data[1] | (data[2] << 8) | (data[3] << 16) | (data[4] << 24));
            ushort millis = (ushort)(data[5] | (data[6] << 8));
            packetTime = UnwrapOwnerTime(owner, packetTick, millis, Time.unscaledTime);
            return UnitSnapshotWriter.Read(data, length, onRow);
        }

        private float UnwrapOwnerTime(int who, uint tick, ushort millis, float now)
        {
            if (tick == 0 && millis == 0) return now; // synthetic packet with no clock
            if (!ownerClocks.TryGetValue(who, out OwnerClock clock))
            {
                clock = new OwnerClock { LastMillis = millis, Time = now };
                ownerClocks[who] = clock;
                return now;
            }
            int diff = millis - clock.LastMillis;
            if (diff < -30000) diff += 60000;
            else if (diff > 30000) diff -= 60000;
            double sample = clock.Time + diff * 0.001;
            if (diff > 0)
            {
                clock.LastMillis = millis;
                clock.Time = sample;
            }
            return (float)sample;
        }

        private bool ApplyHero(byte[] data, int length)
        {
            if (!HeroPose.TryRead(data, length, out HeroPose pose)) return false;
            if (Self.HasValue && pose.Owner == Self.Value) return true;
            if (pose.Seq != 0 && lastHeroSeq.TryGetValue(pose.Owner, out uint seen) && pose.Seq <= seen) return true;
            if (pose.Seq != 0) lastHeroSeq[pose.Owner] = pose.Seq;

            int key = Key(pose.Owner, UnitSnapshotWriter.HeroId);
            if (pose.Health == 0)
            {
                waitingHeroes.Remove(key);
                waiting.Remove(key);
                Remove(key);
                return true;
            }
            if (bodies.TryGetValue(key, out Body gone) && gone.Root == null) Remove(key); // (lost to a scene load)
            if (bodies.TryGetValue(key, out Body b))
            {
                PushSample(b, pose.Time, pose.Position, pose.Yaw, Time.unscaledTime, UnitSnapshotWriter.HeroInterval);
                b.Health = pose.Health;
                HealthComponent hp = b.Mark.Health;
                hp.SetCurrentHealth(Mathf.Max(1, Mathf.RoundToInt(pose.Health / 200f * hp.MaxHealth)));
                byte swing = (byte)(pose.Flags & UnitSnapshotWriter.SwingBit);
                if (swing != b.Swing)
                {
                    b.Swing = swing;
                    if (b.Driver != null) b.Driver.PlaySwing();
                }
                bool pack = (pose.Flags & UnitSnapshotWriter.PackBit) != 0;
                if (pose.Gear != b.Gear || pack != b.Pack)
                {
                    b.Gear = pose.Gear;
                    b.Pack = pack;
                    Wear(b, UnitSnapshotWriter.HeroId);
                }
            }
            else
            {
                waitingHeroes[key] = pose;
            }
            return true;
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
                if (bodies.TryGetValue(key, out Body cur) && packetTick != 0 && cur.LastTick != 0 && packetTick < cur.LastTick) return;
                waiting.Remove(key);
                if (row.Yaw == UnitSnapshotWriter.FellYaw && row.Id != UnitSnapshotWriter.HeroId && row.Rank < UnitSnapshotWriter.AnimalLook) Fall(key);
                else Remove(key);
                return;
            }
            if (bodies.TryGetValue(key, out Body gone) && gone.Root == null) Remove(key); // (lost to a scene load)
            if (bodies.TryGetValue(key, out Body b) && b.Rank == row.Rank && b.Team == row.Team)
            {
                if (packetTick != 0 && b.LastTick != 0 && packetTick < b.LastTick) return; // stale out-of-order tick
                if (packetTick != 0) b.LastTick = packetTick;
                Retarget(b, row, lift, packetTime);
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
                waiting[key] = new WaitingRow { Row = raw, Time = packetTime, Tick = packetTick }; // a few a frame (a sudden army was a hitch)
            }
        }

        private void Retarget(Body b, UnitRow row, float lift, float sampleTime)
        {
            PushSample(b, sampleTime, PlaceOf(row, lift), row.Yaw / 255f * 360f, Time.unscaledTime, UnitSnapshotWriter.Interval);
            b.Health = row.Health;
            HealthComponent hp = b.Mark.Health;
            hp.SetCurrentHealth(Mathf.Max(1, Mathf.RoundToInt(row.Health / 200f * hp.MaxHealth)));
        }

        private static void PushSample(Body b, float sampleTime, Vector3 pos, float yaw, float now, float expectedInterval)
        {
            b.LastHeard = now;
            float baseDelay = b.IsHero ? HeroBaseDelay : UnitBaseDelay;
            float maxDelay = b.IsHero ? HeroMaxDelay : UnitMaxDelay;
            float rawOffset = sampleTime - now;
            if (!b.HasClock)
            {
                b.HasClock = true;
                b.ClockOffset = rawOffset;
                b.Jitter = 0f;
                b.RenderDelay = baseDelay;
                b.PlayTime = sampleTime - baseDelay;
            }
            else
            {
                float diff = rawOffset - b.ClockOffset;
                if (Mathf.Abs(diff) > 0.75f)
                {
                    b.ClockOffset = rawOffset;
                    b.PlayTime = sampleTime - b.RenderDelay;
                }
                else
                {
                    float absDiff = Mathf.Abs(diff);
                    b.Jitter = Mathf.Lerp(b.Jitter, absDiff, absDiff > b.Jitter ? 0.25f : 0.05f);
                    float targetDelay = Mathf.Clamp(baseDelay + b.Jitter * 2f, baseDelay, maxDelay);
                    b.RenderDelay = Mathf.Lerp(b.RenderDelay, targetDelay, 0.12f);
                    b.ClockOffset = Mathf.Lerp(b.ClockOffset, rawOffset, diff > 0f ? 0.25f : 0.04f);
                }
            }

            if (b.SampleCount > 0)
            {
                ref Sample last = ref b.Samples[b.SampleCount - 1];
                if (sampleTime <= last.Time)
                {
                    if (Mathf.Abs(sampleTime - last.Time) < 1e-4f)
                    {
                        last.Pos = pos;
                        last.Yaw = yaw;
                    }
                    return;
                }
                // After an idle gap, insert a standstill anchor right before movement starts so the body launches smoothly instead of jumping
                bool wasIdle = b.SampleCount == 1 || (last.Pos - b.Samples[b.SampleCount - 2].Pos).sqrMagnitude < 0.01f;
                float gap = sampleTime - last.Time;
                if (wasIdle && gap > expectedInterval * 1.8f && (pos - last.Pos).sqrMagnitude > 0.01f)
                {
                    float anchorTime = sampleTime - expectedInterval;
                    if (anchorTime > last.Time) AppendSample(b, new Sample { Time = anchorTime, Pos = last.Pos, Yaw = last.Yaw });
                }
            }
            AppendSample(b, new Sample { Time = sampleTime, Pos = pos, Yaw = yaw });
        }

        private static void AppendSample(Body b, Sample s)
        {
            if (b.SampleCount == SampleCapacity)
            {
                Array.Copy(b.Samples, 1, b.Samples, 0, SampleCapacity - 1);
                b.SampleCount = SampleCapacity - 1;
            }
            b.Samples[b.SampleCount++] = s;
        }

        private static void StepBody(Body b, float now, float dt)
        {
            if (b.SampleCount == 0) return;
            float desired = now + b.ClockOffset - b.RenderDelay;
            float err = desired - b.PlayTime;
            if (Mathf.Abs(err) > 0.5f) b.PlayTime = desired;
            else b.PlayTime += dt * Mathf.Clamp(1f + err * 2.5f, 0.85f, 1.15f);

            Sample oldest = b.Samples[0];
            Sample newest = b.Samples[b.SampleCount - 1];
            Vector3 targetPos;
            float targetYaw;
            bool teleported = false;
            bool nowExtrap = false;

            if (b.SampleCount == 1 || b.PlayTime <= oldest.Time)
            {
                targetPos = oldest.Pos;
                targetYaw = oldest.Yaw;
            }
            else if (b.PlayTime <= newest.Time)
            {
                int i = b.SampleCount - 2;
                while (i > 0 && b.Samples[i].Time > b.PlayTime) i--;
                Sample a = b.Samples[i], c = b.Samples[i + 1];
                if ((c.Pos - a.Pos).sqrMagnitude > TeleportDistance * TeleportDistance)
                {
                    targetPos = c.Pos;
                    targetYaw = c.Yaw;
                    teleported = true;
                }
                else
                {
                    float span = c.Time - a.Time;
                    float u = span > 1e-4f ? Mathf.Clamp01((b.PlayTime - a.Time) / span) : 1f;
                    targetPos = Vector3.Lerp(a.Pos, c.Pos, u);
                    targetYaw = Mathf.LerpAngle(a.Yaw, c.Yaw, u);
                }
            }
            else
            {
                nowExtrap = true;
                float extra = Mathf.Min(b.PlayTime - newest.Time, MaxExtrapolate);
                Sample prev = b.Samples[b.SampleCount - 2];
                float span = newest.Time - prev.Time;
                if (span > 1e-3f && span <= 0.35f && (newest.Pos - prev.Pos).sqrMagnitude <= TeleportDistance * TeleportDistance)
                {
                    Vector3 vel = (newest.Pos - prev.Pos) / span;
                    float speed = vel.magnitude;
                    if (speed > MaxExtrapolateSpeed) vel *= MaxExtrapolateSpeed / speed;
                    targetPos = newest.Pos + vel * extra;
                    float ground = RtsUnit.GetTerrainHeight(targetPos);
                    if (targetPos.y < ground && newest.Pos.y >= ground - 0.1f) targetPos.y = ground;
                }
                else targetPos = newest.Pos;
                targetYaw = newest.Yaw;
            }

            if (teleported || (targetPos - b.Root.position).sqrMagnitude > TeleportDistance * TeleportDistance)
                b.Correction = Vector3.zero;
            else if (b.Extrapolating && !nowExtrap)
                b.Correction = Vector3.ClampMagnitude(b.Root.position - targetPos, 5f);
            b.Extrapolating = nowExtrap;

            if (b.Correction.sqrMagnitude > 1e-6f)
            {
                b.Correction *= Mathf.Exp(-14f * dt);
                if (b.Correction.sqrMagnitude < 1e-5f) b.Correction = Vector3.zero;
            }
            Vector3 at = targetPos + b.Correction;
            if (b.IsHero) at.y = NotUnderGround(at, b.Root);
            b.Root.SetPositionAndRotation(at, Quaternion.Euler(0f, targetYaw, 0f));
        }

        private static readonly RaycastHit[] GroundHits = new RaycastHit[8];
        private const float GroundProbeAbove = 0.6f;

        /// <summary>
        /// A hero's feet come at its owner's exact height, which is its owner's ground: where the ground here stands higher
        /// (half a metre was seen), the body was sunk in it and its foot IK folded the legs up to the knees. It is lifted onto
        /// the ground here, never pulled down (a jump, a wall, someone's head stay). The probe starts just above the feet, so a
        /// roof over the hero is not taken for its ground.
        /// </summary>
        private static float NotUnderGround(Vector3 at, Transform self)
        {
            float y = at.y;
            Vector3 from = new Vector3(at.x, y + GroundProbeAbove, at.z);
            int count = Physics.RaycastNonAlloc(from, Vector3.down, GroundHits, GroundProbeAbove + 0.05f, ~0, QueryTriggerInteraction.Ignore);
            float ground = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                Collider c = GroundHits[i].collider;
                if (c is CharacterController || c.transform.IsChildOf(self)) continue; // (people, its own capsule)
                ground = Mathf.Max(ground, GroundHits[i].point.y);
            }
            if (ground == float.NegativeInfinity)
            {
                // Deeper than the probe: the relief here is the floor
                float terrain = RtsUnit.GetTerrainHeight(at);
                if (y < terrain - GroundProbeAbove) ground = terrain;
            }
            return Mathf.Max(y, ground);
        }

        private static Vector3 PlaceOf(UnitRow row, float lift = 0f)
        {
            float x = UnitSnapshotWriter.Unquantize(row.X), z = UnitSnapshotWriter.Unquantize(row.Z);
            // Its owner may have no such tree loaded (a kingdom far from the host walks where no chunk is): it shows beside it, not in it
            if (World.SolidProps.Inside(new Vector3(x, 0f, z), BodyRadius, out Vector3 way)) { x += way.x; z += way.z; }
            return new Vector3(x, RtsUnit.GetTerrainHeight(new Vector3(x, 0f, z)) + lift, z);
        }

        private void SpawnHero(int key, HeroPose pose)
        {
            bool pack = (pose.Flags & UnitSnapshotWriter.PackBit) != 0;
            byte swing = (byte)(pose.Flags & UnitSnapshotWriter.SwingBit);
            var row = new UnitRow { Id = UnitSnapshotWriter.HeroId, Rank = (byte)UnitRank.General, Team = UnitSpatialGrid.TeamPlayer, Health = pose.Health, Gear = pose.Gear };
            var go = new GameObject("Remote_" + UnitSnapshotWriter.HeroId);
            go.transform.SetPositionAndRotation(pose.Position, Quaternion.Euler(0f, pose.Yaw, 0f));
            if (WithModels) DressBody(go, row);
            float now = Time.unscaledTime;
            var b = new Body
            {
                Root = go.transform, IsHero = true, Rank = row.Rank, Team = row.Team,
                Health = pose.Health, Gear = pose.Gear, Swing = swing, Pack = pack, LastHeard = now
            };
            b.Driver = go.GetComponentInChildren<CharacterAnimationDriver>();
            int who = key >> 16;
            int rank = Mathf.Clamp((int)UnitRank.General, 0, GameBalance.RankHealth.Length - 1);
            b.Mark = go.AddComponent<RemoteBody>();
            b.Mark.Setup(who, UnitSnapshotWriter.HeroId, false, GameBalance.RankHealth[rank] * 3);
            if (WithModels)
            {
                CharacterController cc = go.AddComponent<CharacterController>();
                cc.height = 2f; cc.radius = BodyRadius; cc.center = new Vector3(0f, 1f, 0f);
            }
            b.GridId = UnitSpatialGrid.Register(b.Mark, b.Mark.Health, TeamOf(row.Team, who), BodyRadius);
            if (WithModels) Wear(b, UnitSnapshotWriter.HeroId);
            PushSample(b, pose.Time, pose.Position, pose.Yaw, now, UnitSnapshotWriter.HeroInterval);
            bodies[key] = b;
        }

        private void Spawn(int key, WaitingRow item)
        {
            UnitRow row = item.Row;
            // Each a root of its own: a thousand moving children of one parent all go through one hierarchy
            bool pack = UnitSnapshotWriter.TakePack(ref row);
            float lift = LiftOf(ref row);
            var go = new GameObject("Remote_" + row.Id);
            Vector3 pos = PlaceOf(row, lift);
            float yaw = row.Yaw / 255f * 360f;
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
            if (WithModels) DressBody(go, row);
            float now = Time.unscaledTime;
            var b = new Body
            {
                Root = go.transform, IsHero = row.Id == UnitSnapshotWriter.HeroId, LastTick = item.Tick,
                Rank = row.Rank, Team = row.Team, Health = row.Health, Gear = row.Gear, Pack = pack, LastHeard = now
            };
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
            PushSample(b, item.Time, pos, yaw, now, UnitSnapshotWriter.Interval);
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
            // A knight took a bow or a staff (or put it down): his sculpt holds the other weapon
            GameObject model = HumanoidModelBuilder.CreateHumanoidModel(gear.Type, gear.name, gear.HoldsBow, gear.HoldsStaff);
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
            forget.Clear();
            foreach (int key in waitingHeroes.Keys) if (key >> 16 == who) forget.Add(key);
            foreach (int key in forget) waitingHeroes.Remove(key);
            lastHeroSeq.Remove(who);
            ownerClocks.Remove(who);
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
            if (waitingHeroes.Count > 0)
            {
                forget.Clear();
                foreach (KeyValuePair<int, HeroPose> w in waitingHeroes)
                {
                    SpawnHero(w.Key, w.Value);
                    forget.Add(w.Key);
                }
                foreach (int id in forget) waitingHeroes.Remove(id);
            }
            if (waiting.Count > 0)
            {
                int spawned = 0;
                forget.Clear();
                foreach (KeyValuePair<int, WaitingRow> w in waiting)
                {
                    if (spawned++ >= SpawnsPerFrame) break;
                    Spawn(w.Key, w.Value);
                    forget.Add(w.Key);
                }
                foreach (int id in forget) waiting.Remove(id);
            }
            float now = Time.unscaledTime;
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
            forget.Clear();
            foreach (KeyValuePair<int, Body> kv in bodies)
            {
                Body b = kv.Value;
                // (a body made before a scene load went with the old scene: forgotten, it comes again with the next row)
                if (now - b.LastHeard > ForgetAfter || b.Root == null) { forget.Add(kv.Key); continue; }
                StepBody(b, now, dt);
            }
            foreach (int id in forget) Remove(id);
        }
    }
}
