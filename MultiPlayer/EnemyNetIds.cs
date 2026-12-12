using System;
using System.Collections.Generic;
using System.IO;

namespace Blasphemous.CoopLocal.MultiPlayer;

// Pure (Unity-free) enemy-sync helpers so they can be unit tested: net id computation and the
// EnemySpawnClone packet codec. Host and client MUST compute identical ids for the same scene data.

/// <summary>Identity of one EnemySpawnPoint as seen by the id computation (positions in centi-units).</summary>
public sealed class EnemySpawnKey
{
    public string Scene = "";
    public int XCenti;
    public int YCenti;
    /// <summary>Hierarchy path made of GameObject names only (primary tie-break inside a position group).</summary>
    public string NamePath = "";
    /// <summary>Hierarchy path made of sibling indices (secondary tie-break, only for identical name paths).</summary>
    public string SiblingPath = "";
}

public static class EnemyNetIds
{
    public const uint FnvOffset = 0x811C9DC5u;
    private const uint CloneSalt = 0x9E3779B9u;

    public static uint Fnv1a(uint hash, string s)
    {
        if (s == null) s = "";
        for (int i = 0; i < s.Length; i++)
        {
            hash ^= s[i];
            hash *= 16777619u;
        }
        return hash;
    }

    public static uint Fnv1aInt(uint hash, int v)
    {
        for (int i = 0; i < 4; i++)
        {
            hash ^= (uint)((v >> (i * 8)) & 0xFF);
            hash *= 16777619u;
        }
        return hash;
    }

    /// <summary>Hash of (scene, rounded position): spawn points sharing it are told apart by an ordinal.</summary>
    public static uint PositionHash(string scene, int xCenti, int yCenti)
    {
        uint h = Fnv1a(FnvOffset, scene);
        h = Fnv1aInt(h, xCenti);
        h = Fnv1aInt(h, yCenti);
        return h;
    }

    public static uint SpawnNetId(uint positionHash, int ordinal) => Fnv1aInt(positionHash, ordinal);

    /// <summary>Deterministic net id for the scaling clone #cloneIndex of the enemy with net id origNetId. Never 0.</summary>
    public static uint CloneNetId(uint origNetId, int cloneIndex)
    {
        uint h = Fnv1aInt(FnvOffset ^ CloneSalt, unchecked((int)origNetId));
        h = Fnv1aInt(h, cloneIndex);
        return h == 0 ? 1u : h;
    }

    /// <summary>
    /// Orders spawn points that share a position hash by (NamePath, SiblingPath) using ordinal string comparison,
    /// so the ordinal (and therefore the net id) does not depend on registration order. Returns ids parallel to keys.
    /// </summary>
    public static uint[] AssignSpawnNetIds(IList<EnemySpawnKey> keys)
    {
        if (keys == null) return new uint[0];
        var ids = new uint[keys.Count];
        var groups = new Dictionary<uint, List<int>>();
        var hashes = new uint[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            EnemySpawnKey k = keys[i];
            uint h = PositionHash(k.Scene, k.XCenti, k.YCenti);
            hashes[i] = h;
            if (!groups.TryGetValue(h, out List<int> list)) groups[h] = list = new List<int>();
            list.Add(i);
        }
        foreach (var kv in groups)
        {
            List<int> list = kv.Value;
            list.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(keys[a].NamePath ?? "", keys[b].NamePath ?? "");
                if (c != 0) return c;
                c = string.CompareOrdinal(keys[a].SiblingPath ?? "", keys[b].SiblingPath ?? "");
                return c != 0 ? c : a.CompareTo(b);
            });
            for (int ord = 0; ord < list.Count; ord++) ids[list[ord]] = SpawnNetId(kv.Key, ord);
        }
        return ids;
    }

    // ---- scene-placed enemies (bosses, enemies not created by a spawn point) ----

    private const uint ScenePlacedSalt = 0x5CE9E9ACu;

    /// <summary>Top byte reserved for host-assigned runtime (dynamic) ids; hashed scene-placed ids never use it.</summary>
    public const uint DynamicIdPrefix = 0xFE000000u;
    public const uint DynamicIdMask = 0xFF000000u;
    public const uint DynamicCounterMask = 0x00FFFFFFu;

    public static bool IsDynamicId(uint netId) => (netId & DynamicIdMask) == DynamicIdPrefix;

    /// <summary>Host counter (1-based) -> dynamic net id. Never 0 and always inside the dynamic range.</summary>
    public static uint DynamicNetId(uint counter)
    {
        uint c = counter & DynamicCounterMask;
        if (c == 0) c = 1;
        return DynamicIdPrefix | c;
    }

    /// <summary>Hash of (scene, hierarchy name path): scene-placed enemies sharing it are told apart by an ordinal.</summary>
    public static uint ScenePlacedGroupHash(string scene, string namePath)
    {
        uint h = Fnv1a(FnvOffset ^ ScenePlacedSalt, scene);
        h = Fnv1a(h, "|");
        return Fnv1a(h, namePath);
    }

    /// <summary>Maps a hashed id out of 0 and out of the dynamic range (deterministic).</summary>
    public static uint ClampHashedId(uint id)
    {
        if (id == 0) return 1u;
        if (IsDynamicId(id)) return (id & DynamicCounterMask) | 0x01000000u;
        return id;
    }

    /// <summary>
    /// Deterministic ids for enemies placed directly in the scene. The position is NOT part of the hash (an enemy may
    /// move a few frames before registration); enemies sharing (scene, NamePath) are ordered by SiblingPath, then by
    /// rounded position, using ordinal comparison, so the result does not depend on input order. Returns ids parallel
    /// to keys; ids are never 0 and never inside the dynamic range.
    /// </summary>
    public static uint[] AssignScenePlacedNetIds(IList<EnemySpawnKey> keys)
    {
        if (keys == null) return new uint[0];
        var ids = new uint[keys.Count];
        var groups = new Dictionary<uint, List<int>>();
        for (int i = 0; i < keys.Count; i++)
        {
            EnemySpawnKey k = keys[i];
            uint h = ScenePlacedGroupHash(k.Scene, k.NamePath);
            if (!groups.TryGetValue(h, out List<int> list)) groups[h] = list = new List<int>();
            list.Add(i);
        }
        foreach (var kv in groups)
        {
            List<int> list = kv.Value;
            list.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(keys[a].SiblingPath ?? "", keys[b].SiblingPath ?? "");
                if (c != 0) return c;
                c = keys[a].XCenti.CompareTo(keys[b].XCenti);
                if (c != 0) return c;
                c = keys[a].YCenti.CompareTo(keys[b].YCenti);
                return c != 0 ? c : a.CompareTo(b);
            });
            for (int ord = 0; ord < list.Count; ord++) ids[list[ord]] = ClampHashedId(Fnv1aInt(kv.Key, ord));
        }
        return ids;
    }

    /// <summary>16-bit name hash used to verify part / animator / renderer matching between host and client.</summary>
    public static ushort NameHash16(string s)
    {
        uint h = Fnv1a(FnvOffset, s ?? "");
        return (ushort)((h >> 16) ^ (h & 0xFFFF));
    }

    /// <summary>Prefab key of a runtime-instantiated object: its name without "(Clone)" suffixes, trimmed.</summary>
    public static string PrefabKey(string objectName)
    {
        string s = objectName ?? "";
        const string clone = "(Clone)";
        int idx;
        while ((idx = s.IndexOf(clone, StringComparison.Ordinal)) >= 0) s = s.Remove(idx, clone.Length);
        s = s.Trim();
        if (s.Length > EnemyDynamicCodec.MaxKeyLength) s = s.Substring(0, EnemyDynamicCodec.MaxKeyLength);
        return s;
    }
}

// ---------------------------------------------------------------- EnemySpawnDynamic

public struct EnemySpawnDynamicEntry
{
    public uint NetId;
    public string PrefabKey;
    public float X;
    public float Y;
    public bool FacingLeft;
    public bool IsBoss;
    /// <summary>Registered enemy (usually a boss) that spawned it, 0 if unknown.</summary>
    public uint OwnerNetId;
}

public class EnemySpawnDynamicData
{
    public ushort SceneHash;
    public EnemySpawnDynamicEntry[] Spawns = new EnemySpawnDynamicEntry[0];
}

/// <summary>Host -> client reliable packet: enemies created at runtime on the host (minions / summons).</summary>
public static class EnemyDynamicCodec
{
    /// <summary>Packet type byte (appended after EnemySpawnClone).</summary>
    public const byte PacketSpawnDynamic = 44;
    public const int MaxSpawnsPerPacket = 256;
    public const int MaxKeyLength = 64;

    private const byte FlagFacingLeft = 1;
    private const byte FlagBoss = 2;

    public static byte[] Serialize(EnemySpawnDynamicData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketSpawnDynamic);
            w.Write(d.SceneHash);
            int count = d.Spawns != null ? Math.Min(d.Spawns.Length, MaxSpawnsPerPacket) : 0;
            w.Write((ushort)count);
            for (int i = 0; i < count; i++)
            {
                EnemySpawnDynamicEntry e = d.Spawns[i];
                string key = e.PrefabKey ?? "";
                if (key.Length > MaxKeyLength) key = key.Substring(0, MaxKeyLength);
                w.Write(e.NetId);
                w.Write(key);
                w.Write(e.X);
                w.Write(e.Y);
                byte flags = 0;
                if (e.FacingLeft) flags |= FlagFacingLeft;
                if (e.IsBoss) flags |= FlagBoss;
                w.Write(flags);
                w.Write(e.OwnerNetId);
            }
            return ms.ToArray();
        }
    }

    public static EnemySpawnDynamicData Deserialize(byte[] data)
    {
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            var d = new EnemySpawnDynamicData();
            d.SceneHash = r.ReadUInt16();
            int count = Math.Min((int)r.ReadUInt16(), MaxSpawnsPerPacket);
            d.Spawns = new EnemySpawnDynamicEntry[count];
            for (int i = 0; i < count; i++)
            {
                var e = new EnemySpawnDynamicEntry();
                e.NetId = r.ReadUInt32();
                e.PrefabKey = r.ReadString();
                if (e.PrefabKey.Length > MaxKeyLength) e.PrefabKey = e.PrefabKey.Substring(0, MaxKeyLength);
                e.X = r.ReadSingle();
                e.Y = r.ReadSingle();
                byte flags = r.ReadByte();
                e.FacingLeft = (flags & FlagFacingLeft) != 0;
                e.IsBoss = (flags & FlagBoss) != 0;
                e.OwnerNetId = r.ReadUInt32();
                d.Spawns[i] = e;
            }
            return d;
        }
    }
}

// ---------------------------------------------------------------- EnemyBossParts

public struct BossAnimatorPart
{
    public ushort NameHash;
    public int StateHash;
    /// <summary>Normalized time of the current state (fractional part) scaled to 0..255.</summary>
    public byte NormTime;
    public bool Enabled;
}

public struct BossChildPart
{
    public ushort NameHash;
    public bool Active;
}

public struct BossRendererPart
{
    public ushort NameHash;
    public bool Enabled;
    public bool FlipX;
}

/// <summary>One boss: every non-root animator, the active state of its direct children and its child sprite renderers.</summary>
public class BossPartsData
{
    public ushort SceneHash;
    public ushort Sequence;
    public uint NetId;
    /// <summary>Host Life.Final (clamped), so the client's boss bar uses the same maximum.</summary>
    public ushort LifeMax;
    public BossAnimatorPart[] Animators = new BossAnimatorPart[0];
    public BossChildPart[] Children = new BossChildPart[0];
    public BossRendererPart[] Renderers = new BossRendererPart[0];
}

/// <summary>Host -> client unreliable packet (one boss per packet, always below 1200 bytes).</summary>
public static class BossPartsCodec
{
    public const byte PacketBossParts = 45;
    public const int MaxAnimators = 24;
    public const int MaxChildren = 32;
    public const int MaxRenderers = 32;

    /// <summary>Upper bound of a serialized packet (type + header + max parts).</summary>
    public const int MaxPacketBytes = 1 + 2 + 2 + 4 + 2 + 1 + MaxAnimators * 8 + 1 + MaxChildren * 3 + 1 + MaxRenderers * 3;

    public static byte[] Serialize(BossPartsData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketBossParts);
            w.Write(d.SceneHash);
            w.Write(d.Sequence);
            w.Write(d.NetId);
            w.Write(d.LifeMax);

            int na = d.Animators != null ? Math.Min(d.Animators.Length, MaxAnimators) : 0;
            w.Write((byte)na);
            for (int i = 0; i < na; i++)
            {
                BossAnimatorPart a = d.Animators[i];
                w.Write(a.NameHash);
                w.Write(a.StateHash);
                w.Write(a.NormTime);
                w.Write((byte)(a.Enabled ? 1 : 0));
            }

            int nc = d.Children != null ? Math.Min(d.Children.Length, MaxChildren) : 0;
            w.Write((byte)nc);
            for (int i = 0; i < nc; i++)
            {
                w.Write(d.Children[i].NameHash);
                w.Write((byte)(d.Children[i].Active ? 1 : 0));
            }

            int nr = d.Renderers != null ? Math.Min(d.Renderers.Length, MaxRenderers) : 0;
            w.Write((byte)nr);
            for (int i = 0; i < nr; i++)
            {
                BossRendererPart p = d.Renderers[i];
                w.Write(p.NameHash);
                w.Write((byte)((p.Enabled ? 1 : 0) | (p.FlipX ? 2 : 0)));
            }
            return ms.ToArray();
        }
    }

    public static BossPartsData Deserialize(byte[] data)
    {
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            var d = new BossPartsData();
            d.SceneHash = r.ReadUInt16();
            d.Sequence = r.ReadUInt16();
            d.NetId = r.ReadUInt32();
            d.LifeMax = r.ReadUInt16();

            int na = Math.Min((int)r.ReadByte(), MaxAnimators);
            d.Animators = new BossAnimatorPart[na];
            for (int i = 0; i < na; i++)
            {
                d.Animators[i] = new BossAnimatorPart
                {
                    NameHash = r.ReadUInt16(),
                    StateHash = r.ReadInt32(),
                    NormTime = r.ReadByte(),
                    Enabled = r.ReadByte() != 0
                };
            }

            int nc = Math.Min((int)r.ReadByte(), MaxChildren);
            d.Children = new BossChildPart[nc];
            for (int i = 0; i < nc; i++)
                d.Children[i] = new BossChildPart { NameHash = r.ReadUInt16(), Active = r.ReadByte() != 0 };

            int nr = Math.Min((int)r.ReadByte(), MaxRenderers);
            d.Renderers = new BossRendererPart[nr];
            for (int i = 0; i < nr; i++)
            {
                ushort h = r.ReadUInt16();
                byte f = r.ReadByte();
                d.Renderers[i] = new BossRendererPart { NameHash = h, Enabled = (f & 1) != 0, FlipX = (f & 2) != 0 };
            }
            return d;
        }
    }

    /// <summary>True if the content differs (sequence/scene ignored): used for send-on-change.</summary>
    public static bool ContentEquals(BossPartsData a, BossPartsData b)
    {
        if (a == null || b == null) return false;
        if (a.NetId != b.NetId || a.LifeMax != b.LifeMax) return false;
        if (a.Animators.Length != b.Animators.Length || a.Children.Length != b.Children.Length || a.Renderers.Length != b.Renderers.Length) return false;
        for (int i = 0; i < a.Animators.Length; i++)
        {
            BossAnimatorPart x = a.Animators[i], y = b.Animators[i];
            if (x.NameHash != y.NameHash || x.StateHash != y.StateHash || x.Enabled != y.Enabled) return false;
        }
        for (int i = 0; i < a.Children.Length; i++)
            if (a.Children[i].NameHash != b.Children[i].NameHash || a.Children[i].Active != b.Children[i].Active) return false;
        for (int i = 0; i < a.Renderers.Length; i++)
        {
            BossRendererPart x = a.Renderers[i], y = b.Renderers[i];
            if (x.NameHash != y.NameHash || x.Enabled != y.Enabled || x.FlipX != y.FlipX) return false;
        }
        return true;
    }
}

public struct EnemySpawnCloneEntry
{
    public uint OrigNetId;
    public byte CloneIndex;
    public uint CloneNetId;
    public float X;
    public float Y;
}

public class EnemySpawnCloneData
{
    public ushort SceneHash;
    public EnemySpawnCloneEntry[] Clones = new EnemySpawnCloneEntry[0];
}

/// <summary>Host -> client reliable packet: enemy-scaling clones created on the host (see CoopEnemyScaling).</summary>
public static class EnemyCloneCodec
{
    /// <summary>Packet type byte (appended after the existing CoopPacketType values).</summary>
    public const byte PacketSpawnClone = 43;
    public const int MaxClonesPerPacket = 1000;

    public static byte[] Serialize(EnemySpawnCloneData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketSpawnClone);
            w.Write(d.SceneHash);
            int count = d.Clones != null ? Math.Min(d.Clones.Length, MaxClonesPerPacket) : 0;
            w.Write((ushort)count);
            for (int i = 0; i < count; i++)
            {
                EnemySpawnCloneEntry e = d.Clones[i];
                w.Write(e.OrigNetId);
                w.Write(e.CloneIndex);
                w.Write(e.CloneNetId);
                w.Write(e.X);
                w.Write(e.Y);
            }
            return ms.ToArray();
        }
    }

    public static EnemySpawnCloneData Deserialize(byte[] data)
    {
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            var d = new EnemySpawnCloneData();
            d.SceneHash = r.ReadUInt16();
            int count = Math.Min((int)r.ReadUInt16(), MaxClonesPerPacket);
            d.Clones = new EnemySpawnCloneEntry[count];
            for (int i = 0; i < count; i++)
            {
                d.Clones[i] = new EnemySpawnCloneEntry
                {
                    OrigNetId = r.ReadUInt32(),
                    CloneIndex = r.ReadByte(),
                    CloneNetId = r.ReadUInt32(),
                    X = r.ReadSingle(),
                    Y = r.ReadSingle()
                };
            }
            return d;
        }
    }
}

/// <summary>Out-of-order filter for unreliable EnemyState packets (ushort sequence with wrap-around).</summary>
public sealed class SequenceFilter
{
    /// <summary>Backward jumps larger than this are treated as a host restart/resync, not reordering.</summary>
    public const int MaxReorderWindow = 200;

    private bool _has;
    private ushort _last;

    public void Reset() { _has = false; }

    /// <summary>True if the packet is new (and records it); false if it is a duplicate or older than the last accepted.</summary>
    public bool Accept(ushort seq)
    {
        if (!_has) { _has = true; _last = seq; return true; }
        int diff = unchecked((short)(seq - _last));
        if (diff <= 0 && diff > -MaxReorderWindow) return false;
        _last = seq;
        return true;
    }
}

// ---------------------------------------------------------------- Attack mirrors (projectiles / attack objects)

/// <summary>Flags of a mirrored attack object (spawn and update entries).</summary>
public static class AttackMirrorFlags
{
    /// <summary>Root localScale.x is negative.</summary>
    public const byte ScaleXNegative = 1;
    /// <summary>First SpriteRenderer has flipX set.</summary>
    public const byte FlipX = 2;
}

public struct AttackSpawnEntry
{
    /// <summary>Transient session id (new on every activation edge, wraps, never 0).</summary>
    public ushort Id;
    public string PrefabKey;
    public float X;
    public float Y;
    /// <summary>Z rotation in centi-degrees, normalized to [-18000, 18000].</summary>
    public short RotCenti;
    public byte Flags;
    /// <summary>Short name hash of the root animator state, 0 if none.</summary>
    public int StateHash;
    /// <summary>Normalized time of that state (fractional part) scaled to 0..255.</summary>
    public byte NormTime;
    /// <summary>Registered enemy that owns it (0 if unknown).</summary>
    public uint OwnerNetId;
}

public class AttackSpawnData
{
    public ushort SceneHash;
    public AttackSpawnEntry[] Spawns = new AttackSpawnEntry[0];
}

public struct AttackUpdateEntry
{
    public ushort Id;
    public float X;
    public float Y;
    public short RotCenti;
    public byte Flags;
    public int StateHash;
    public byte NormTime;
}

public class AttackUpdateData
{
    public ushort SceneHash;
    public ushort Sequence;
    public AttackUpdateEntry[] Updates = new AttackUpdateEntry[0];
}

public class AttackDespawnData
{
    public ushort SceneHash;
    public ushort[] Ids = new ushort[0];
}

/// <summary>
/// Host -> client codecs for mirrored enemy attack objects: reliable spawn / despawn batches and an unreliable,
/// sequenced transform + animator-state batch. All counts are bounded so a packet stays well below 1200 bytes.
/// </summary>
public static class AttackMirrorCodec
{
    public const byte PacketAttackSpawn = 46;
    public const byte PacketAttackUpdate = 47;
    public const byte PacketAttackDespawn = 48;

    public const int MaxSpawnsPerPacket = 12;
    public const int MaxUpdatesPerPacket = 48;
    public const int MaxDespawnsPerPacket = 128;
    public const int MaxKeyLength = 48;

    /// <summary>Serialized size of one update entry.</summary>
    public const int UpdateEntryBytes = 2 + 4 + 4 + 2 + 1 + 4 + 1;

    /// <summary>Rotation in degrees -> centi-degrees in [-18000, 18000].</summary>
    public static short RotToCenti(float degrees)
    {
        if (float.IsNaN(degrees) || float.IsInfinity(degrees)) return 0;
        double d = degrees % 360.0;
        if (d > 180.0) d -= 360.0;
        else if (d < -180.0) d += 360.0;
        return (short)Math.Round(d * 100.0);
    }

    public static float CentiToRot(short centi) => centi / 100f;

    /// <summary>Next transient id after <paramref name="last"/>, skipping 0.</summary>
    public static ushort NextId(ushort last)
    {
        ushort n = unchecked((ushort)(last + 1));
        return n == 0 ? (ushort)1 : n;
    }

    private static string ClampKey(string key)
    {
        string s = key ?? "";
        return s.Length > MaxKeyLength ? s.Substring(0, MaxKeyLength) : s;
    }

    public static byte[] SerializeSpawn(AttackSpawnData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketAttackSpawn);
            w.Write(d.SceneHash);
            int count = d.Spawns != null ? Math.Min(d.Spawns.Length, MaxSpawnsPerPacket) : 0;
            w.Write((byte)count);
            for (int i = 0; i < count; i++)
            {
                AttackSpawnEntry e = d.Spawns[i];
                w.Write(e.Id);
                w.Write(ClampKey(e.PrefabKey));
                w.Write(e.X);
                w.Write(e.Y);
                w.Write(e.RotCenti);
                w.Write(e.Flags);
                w.Write(e.StateHash);
                w.Write(e.NormTime);
                w.Write(e.OwnerNetId);
            }
            return ms.ToArray();
        }
    }

    public static AttackSpawnData DeserializeSpawn(byte[] data)
    {
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            var d = new AttackSpawnData();
            d.SceneHash = r.ReadUInt16();
            int count = Math.Min((int)r.ReadByte(), MaxSpawnsPerPacket);
            d.Spawns = new AttackSpawnEntry[count];
            for (int i = 0; i < count; i++)
            {
                var e = new AttackSpawnEntry();
                e.Id = r.ReadUInt16();
                e.PrefabKey = ClampKey(r.ReadString());
                e.X = r.ReadSingle();
                e.Y = r.ReadSingle();
                e.RotCenti = r.ReadInt16();
                e.Flags = r.ReadByte();
                e.StateHash = r.ReadInt32();
                e.NormTime = r.ReadByte();
                e.OwnerNetId = r.ReadUInt32();
                d.Spawns[i] = e;
            }
            return d;
        }
    }

    public static byte[] SerializeUpdate(AttackUpdateData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketAttackUpdate);
            w.Write(d.SceneHash);
            w.Write(d.Sequence);
            int count = d.Updates != null ? Math.Min(d.Updates.Length, MaxUpdatesPerPacket) : 0;
            w.Write((byte)count);
            for (int i = 0; i < count; i++)
            {
                AttackUpdateEntry e = d.Updates[i];
                w.Write(e.Id);
                w.Write(e.X);
                w.Write(e.Y);
                w.Write(e.RotCenti);
                w.Write(e.Flags);
                w.Write(e.StateHash);
                w.Write(e.NormTime);
            }
            return ms.ToArray();
        }
    }

    public static AttackUpdateData DeserializeUpdate(byte[] data)
    {
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            var d = new AttackUpdateData();
            d.SceneHash = r.ReadUInt16();
            d.Sequence = r.ReadUInt16();
            int count = Math.Min((int)r.ReadByte(), MaxUpdatesPerPacket);
            d.Updates = new AttackUpdateEntry[count];
            for (int i = 0; i < count; i++)
            {
                d.Updates[i] = new AttackUpdateEntry
                {
                    Id = r.ReadUInt16(),
                    X = r.ReadSingle(),
                    Y = r.ReadSingle(),
                    RotCenti = r.ReadInt16(),
                    Flags = r.ReadByte(),
                    StateHash = r.ReadInt32(),
                    NormTime = r.ReadByte()
                };
            }
            return d;
        }
    }

    public static byte[] SerializeDespawn(AttackDespawnData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketAttackDespawn);
            w.Write(d.SceneHash);
            int count = d.Ids != null ? Math.Min(d.Ids.Length, MaxDespawnsPerPacket) : 0;
            w.Write((byte)count);
            for (int i = 0; i < count; i++) w.Write(d.Ids[i]);
            return ms.ToArray();
        }
    }

    public static AttackDespawnData DeserializeDespawn(byte[] data)
    {
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            var d = new AttackDespawnData();
            d.SceneHash = r.ReadUInt16();
            int count = Math.Min((int)r.ReadByte(), MaxDespawnsPerPacket);
            d.Ids = new ushort[count];
            for (int i = 0; i < count; i++) d.Ids[i] = r.ReadUInt16();
            return d;
        }
    }
}

/// <summary>
/// Classifies the call stack of a pooled spawn by the namespaces of its frames (Unity-free so it can be tested).
/// </summary>
public static class AttackSpawnOrigin
{
    public const int None = 0;
    /// <summary>Spawned by enemy / boss code with no player code involved: host-authoritative attack object.</summary>
    public const int Enemy = 1;
    /// <summary>Player code is involved (attacks, hit effects caused by a player): left to each side.</summary>
    public const int Player = 2;
    /// <summary>Spawned deliberately by the co-op mod itself.</summary>
    public const int Mod = 3;

    /// <summary>Classify from frame descriptors ("Namespace.Type::Method", possibly Harmony replacement names).</summary>
    public static int Classify(IList<string> frames)
    {
        bool enemy = false;
        if (frames == null) return None;
        for (int i = 0; i < frames.Count; i++)
        {
            string f = frames[i];
            if (string.IsNullOrEmpty(f)) continue;
            if (f.IndexOf("Gameplay.GameControllers.Penitent.", StringComparison.Ordinal) >= 0) return Player;
            if (f.IndexOf("Blasphemous.CoopLocal.", StringComparison.Ordinal) >= 0
                && f.IndexOf("Blasphemous.CoopLocal.MultiPlayer.PoolManager_ReuseObject", StringComparison.Ordinal) < 0
                && f.IndexOf("Blasphemous.CoopLocal.MultiPlayer.EnemySyncAttacks", StringComparison.Ordinal) < 0)
                return Mod;
            if (f.IndexOf("Gameplay.GameControllers.Enemies.", StringComparison.Ordinal) >= 0
                || f.IndexOf("Gameplay.GameControllers.Bosses.", StringComparison.Ordinal) >= 0)
                enemy = true;
        }
        return enemy ? Enemy : None;
    }
}

/// <summary>Kinds of host -> client attack sound entries.</summary>
public static class AttackSoundKind
{
    /// <summary>FMOD event (path or "{guid}") played once, at a position when one is given.</summary>
    public const byte OneShot = 0;
    /// <summary>FMODAudioManager.PlaySfx(path, delay): 2D one-shot.</summary>
    public const byte Sfx = 1;
    /// <summary>FMODAudioManager.PlaySfxOnCatalog(key, delay): 2D one-shot by catalog key.</summary>
    public const byte CatalogSfx = 2;
    /// <summary>A persistent (non one-shot) instance started: the client starts its own copy under LoopId.</summary>
    public const byte LoopStart = 3;
    /// <summary>Position refresh / keep-alive of a running loop.</summary>
    public const byte LoopMove = 4;
    /// <summary>The loop stopped (or its instance was released) on the host.</summary>
    public const byte LoopStop = 5;

    public static bool HasEvent(byte kind) => kind <= LoopStart;
    public static bool HasLoopId(byte kind) => kind >= LoopStart && kind <= LoopStop;
    public static bool HasDelay(byte kind) => kind == Sfx || kind == CatalogSfx;
    /// <summary>Loop start / stop must not be lost (a lost stop leaves a loop running until its timeout).</summary>
    public static bool IsReliable(byte kind) => kind == LoopStart || kind == LoopStop;
}

public static class AttackSoundFlags
{
    public const byte HasPosition = 1;
}

public sealed class AttackSoundEntry
{
    public byte Kind;
    public byte Flags;
    public ushort LoopId;
    public string Event = "";
    public float X;
    public float Y;
    public ushort DelayMs;
}

public sealed class AttackSoundData
{
    public ushort SceneHash;
    public AttackSoundEntry[] Entries = new AttackSoundEntry[0];
}

/// <summary>
/// Host -> client sounds of enemy / boss attack code (one-shots, delayed 2D sfx, loop start / move / stop).
/// Variable-size entries; MaxEntriesPerPacket * worst-case entry stays below 1200 bytes.
/// </summary>
public static class AttackSoundCodec
{
    public const byte PacketSound = 49;
    public const int MaxEntriesPerPacket = 10;
    public const int MaxEventLength = 96;

    public static string ClampEvent(string ev)
    {
        string s = ev ?? "";
        return s.Length > MaxEventLength ? s.Substring(0, MaxEventLength) : s;
    }

    public static byte[] Serialize(AttackSoundData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketSound);
            w.Write(d.SceneHash);
            int count = d.Entries != null ? Math.Min(d.Entries.Length, MaxEntriesPerPacket) : 0;
            w.Write((byte)count);
            for (int i = 0; i < count; i++)
            {
                AttackSoundEntry e = d.Entries[i] ?? new AttackSoundEntry();
                w.Write(e.Kind);
                w.Write(e.Flags);
                if (AttackSoundKind.HasLoopId(e.Kind)) w.Write(e.LoopId);
                if (AttackSoundKind.HasEvent(e.Kind)) w.Write(ClampEvent(e.Event));
                if ((e.Flags & AttackSoundFlags.HasPosition) != 0)
                {
                    w.Write(e.X);
                    w.Write(e.Y);
                }
                if (AttackSoundKind.HasDelay(e.Kind)) w.Write(e.DelayMs);
            }
            return ms.ToArray();
        }
    }

    public static AttackSoundData Deserialize(byte[] data)
    {
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            var d = new AttackSoundData();
            d.SceneHash = r.ReadUInt16();
            int count = Math.Min((int)r.ReadByte(), MaxEntriesPerPacket);
            d.Entries = new AttackSoundEntry[count];
            for (int i = 0; i < count; i++)
            {
                var e = new AttackSoundEntry();
                e.Kind = r.ReadByte();
                e.Flags = r.ReadByte();
                if (AttackSoundKind.HasLoopId(e.Kind)) e.LoopId = r.ReadUInt16();
                if (AttackSoundKind.HasEvent(e.Kind)) e.Event = ClampEvent(r.ReadString());
                if ((e.Flags & AttackSoundFlags.HasPosition) != 0)
                {
                    e.X = r.ReadSingle();
                    e.Y = r.ReadSingle();
                }
                if (AttackSoundKind.HasDelay(e.Kind)) e.DelayMs = r.ReadUInt16();
                d.Entries[i] = e;
            }
            return d;
        }
    }
}

/// <summary>Drops repeats of the same event at (about) the same position inside a short window.</summary>
public sealed class AttackSoundDedupe
{
    public const float DefaultWindow = 0.03f;
    private const float Cell = 0.25f;
    private const int MaxEntries = 256;

    private readonly Dictionary<string, float> _last = new Dictionary<string, float>();
    private readonly float _window;
    private float _nextPrune;

    public AttackSoundDedupe(float window = DefaultWindow) { _window = window; }

    public static string Key(string ev, bool hasPosition, float x, float y)
    {
        if (!hasPosition) return ev ?? "";
        return (ev ?? "") + "@" + (int)Math.Floor(x / Cell) + "," + (int)Math.Floor(y / Cell);
    }

    /// <summary>True if the event should be sent / played; false if it repeats one accepted within the window.</summary>
    public bool Accept(string ev, bool hasPosition, float x, float y, float now)
    {
        string key = Key(ev, hasPosition, x, y);
        if (_last.TryGetValue(key, out float t) && now - t >= 0f && now - t < _window) return false;
        _last[key] = now;
        if (_last.Count > MaxEntries || now >= _nextPrune) Prune(now);
        return true;
    }

    public void Clear() => _last.Clear();

    private void Prune(float now)
    {
        _nextPrune = now + 1f;
        var stale = new List<string>();
        foreach (var kv in _last) if (now - kv.Value >= _window || now < kv.Value) stale.Add(kv.Key);
        foreach (string k in stale) _last.Remove(k);
        if (_last.Count > MaxEntries) _last.Clear();
    }
}

/// <summary>Kinds of <see cref="HitEventData"/>: who was hit.</summary>
public static class HitEventKind
{
    public const byte Enemy = 0;  // Id = enemy net id
    public const byte Player = 1; // Id = player slot (0-3)
}

public struct HitEventData
{
    public byte Kind;   // HitEventKind
    public uint Id;     // enemy net id or player slot
    public sbyte DirX;  // -1 / 0 / 1: side the hit pushed toward (away from the attacker)
    public short Hp;    // remaining health after the hit (clamped to 0..short.MaxValue)
}

/// <summary>
/// Host -> client (reliable): one hit on an enemy or a player, so the client can play hit feedback
/// (its own damage is blocked locally, see EnemySyncClient). Fixed 9-byte payload.
/// </summary>
public static class HitEventCodec
{
    public const byte PacketHitEvent = 53;
    public const int PayloadSize = 9;

    public static byte[] Serialize(HitEventData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketHitEvent);
            w.Write(d.Kind);
            w.Write(d.Id);
            w.Write(d.DirX);
            w.Write(d.Hp);
            return ms.ToArray();
        }
    }

    /// <summary>Returns false for a malformed packet or an unknown kind; DirX is clamped to -1..1.</summary>
    public static bool TryDeserialize(byte[] data, out HitEventData d)
    {
        d = default(HitEventData);
        if (data == null || data.Length != PayloadSize || data[0] != PacketHitEvent) return false;
        if (data[1] != HitEventKind.Enemy && data[1] != HitEventKind.Player) return false;
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            d.Kind = r.ReadByte();
            d.Id = r.ReadUInt32();
            d.DirX = (sbyte)Math.Max(-1, Math.Min(1, (int)r.ReadSByte()));
            d.Hp = r.ReadInt16();
            return true;
        }
    }
}

// ---------------------------------------------------------------- Client-side movement (client owns its main player's position)

/// <summary>Flags of <see cref="ClientOwnStateData"/> (everything is read from public Penitent / controller API).</summary>
[Flags]
public enum ClientOwnFlags : byte
{
    None     = 0,
    Grounded = 1 << 0,
    Crouch   = 1 << 1,
    Dash     = 1 << 2,
    Jumping  = 1 << 3,
    Dead     = 1 << 4
}

/// <summary>Client -> host (unreliable, 30 Hz): where the client's own local Penitent is, for the slot it controls.</summary>
public struct ClientOwnStateData
{
    public byte Slot;
    public ushort Sequence;
    public float PosX;
    public float PosY;
    /// <summary>Units per second; short x100 on the wire (about +-327 units/s).</summary>
    public float VelX;
    public float VelY;
    public bool FacingRight;
    /// <summary>Animator layer 0 fullPathHash (unique per state; what Animator.Play needs on the host and the other clients).</summary>
    public int AnimFullHash;
    /// <summary>(normalizedTime % 1) * 255.</summary>
    public byte AnimNormTime;
    public ClientOwnFlags Flags;
    /// <summary>Synced animator bools (CoopAnimationStates.ReadBools bit mask), so the host can classify and rebroadcast the client's animation.</summary>
    public ulong AnimBools;
}

/// <summary>Why the host sends a <see cref="ClientCorrectionData"/>: the client must (re)place its local Penitent.</summary>
public static class ClientCorrectionReason
{
    public const byte Dead = 1;        // dead / reviving: host owns the position
    public const byte Hurt = 2;        // hit / knockback in progress on the host
    public const byte Blocked = 3;     // cutscene / input blocked / interaction on the host
    public const byte LevelChange = 4; // level transition
    public const byte Teleport = 5;    // prie-dieu or teleport driven by the host
    public const byte Divergence = 6;  // reported position too far from the host's copy for too long
    public const byte Speed = 7;       // reported movement faster than any real movement
    public const byte Resume = 8;      // a host-authoritative state ended: continue from here

    public static string Name(byte reason)
    {
        switch (reason)
        {
            case Dead: return "Dead";
            case Hurt: return "Hurt";
            case Blocked: return "Blocked";
            case LevelChange: return "LevelChange";
            case Teleport: return "Teleport";
            case Divergence: return "Divergence";
            case Speed: return "Speed";
            case Resume: return "Resume";
            default: return "Unknown" + reason;
        }
    }

    public static int Priority(byte reason)
    {
        switch (reason)
        {
            case LevelChange: return 5;
            case Teleport: return 4;
            case Dead: return 3;
            case Blocked: return 2;
            case Hurt:
            case Divergence:
            case Speed:
            case Resume:
                return 1;
            default:
                return 0;
        }
    }

    /// <summary>True if <paramref name="incomingReason"/> should replace any currently pending correction.</summary>
    public static bool ShouldReplace(bool hasPending, byte pendingReason, byte incomingReason)
    {
        return !hasPending || Priority(incomingReason) >= Priority(pendingReason);
    }
}

/// <summary>Host -> client (reliable): place the client's local Penitent of <see cref="Slot"/> at (X, Y).</summary>
public struct ClientCorrectionData
{
    public byte Slot;
    public float X;
    public float Y;
    public byte Reason;
}

/// <summary>Pure (Unity-free) serializers of the client-side movement packets. Fixed-size payloads.</summary>
public static class ClientMovementCodec
{
    public const byte PacketClientOwnState = 54;
    public const byte PacketClientCorrection = 55;
    public const int OwnStatePayloadSize = 31;
    public const int CorrectionPayloadSize = 11;

    public static short EncodeVelocity(float v)
    {
        float scaled = (float)Math.Round(v * 100f);
        if (scaled > short.MaxValue) scaled = short.MaxValue;
        if (scaled < short.MinValue) scaled = short.MinValue;
        return (short)scaled;
    }

    public static byte[] Serialize(ClientOwnStateData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketClientOwnState);
            w.Write(d.Slot);
            w.Write(d.Sequence);
            w.Write(d.PosX);
            w.Write(d.PosY);
            w.Write(EncodeVelocity(d.VelX));
            w.Write(EncodeVelocity(d.VelY));
            w.Write(d.FacingRight);
            w.Write(d.AnimFullHash);
            w.Write(d.AnimNormTime);
            w.Write((byte)d.Flags);
            w.Write(d.AnimBools);
            return ms.ToArray();
        }
    }

    /// <summary>Returns false for a malformed packet or a non-finite position.</summary>
    public static bool TryDeserialize(byte[] data, out ClientOwnStateData d)
    {
        d = default(ClientOwnStateData);
        if (data == null || data.Length != OwnStatePayloadSize || data[0] != PacketClientOwnState) return false;
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            d.Slot = r.ReadByte();
            d.Sequence = r.ReadUInt16();
            d.PosX = r.ReadSingle();
            d.PosY = r.ReadSingle();
            d.VelX = r.ReadInt16() / 100f;
            d.VelY = r.ReadInt16() / 100f;
            d.FacingRight = r.ReadBoolean();
            d.AnimFullHash = r.ReadInt32();
            d.AnimNormTime = r.ReadByte();
            d.Flags = (ClientOwnFlags)r.ReadByte();
            d.AnimBools = r.ReadUInt64();
        }
        return IsFinite(d.PosX) && IsFinite(d.PosY);
    }

    public static byte[] Serialize(ClientCorrectionData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketClientCorrection);
            w.Write(d.Slot);
            w.Write(d.X);
            w.Write(d.Y);
            w.Write(d.Reason);
            return ms.ToArray();
        }
    }

    /// <summary>Returns false for a malformed packet or a non-finite position.</summary>
    public static bool TryDeserialize(byte[] data, out ClientCorrectionData d)
    {
        d = default(ClientCorrectionData);
        if (data == null || data.Length != CorrectionPayloadSize || data[0] != PacketClientCorrection) return false;
        using (var ms = new MemoryStream(data))
        using (var r = new BinaryReader(ms))
        {
            r.ReadByte(); // packet type
            d.Slot = r.ReadByte();
            d.X = r.ReadSingle();
            d.Y = r.ReadSingle();
            d.Reason = r.ReadByte();
        }
        return IsFinite(d.X) && IsFinite(d.Y);
    }

    private static bool IsFinite(float v)
    {
        return !float.IsNaN(v) && !float.IsInfinity(v);
    }
}

/// <summary>
/// Host -> client (reliable): authoritative progression snapshot for an online guest's slot
/// (skills, owned &amp; equipped prayers/beads/relics/heart, bead slots, flasks). Applied in memory only on the client.
/// </summary>
public struct ProgressionSyncData
{
    public byte Slot;
    public string[] UnlockedSkills;
    public string[] OwnedPrayers;
    public string EquippedPrayer;
    public string[] OwnedBeads;
    public string[] EquippedBeads;
    public string[] OwnedRelics;
    public string[] EquippedRelics;
    public string[] OwnedSwords;
    public string EquippedSword;
    public byte BeadSlots;
    public byte MaxFlasks;
    public float FlaskHealthBonus;
}

/// <summary>Pure (Unity-free) serializer for <see cref="ProgressionSyncData"/>.</summary>
public static class ProgressionSyncCodec
{
    public const byte PacketProgressionSync = 56;
    public const int MaxListItems = 128;
    public const int MaxEquippedBeads = 8;
    public const int MaxEquippedRelics = 3;
    public const int MaxIdLength = 64;

    public static byte[] Serialize(ProgressionSyncData d)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketProgressionSync);
            w.Write(d.Slot);
            w.Write(d.BeadSlots);
            w.Write(d.MaxFlasks);
            w.Write(float.IsNaN(d.FlaskHealthBonus) || float.IsInfinity(d.FlaskHealthBonus) ? 0f : d.FlaskHealthBonus);
            WriteArray(w, d.UnlockedSkills, MaxListItems);
            WriteArray(w, d.OwnedPrayers, MaxListItems);
            w.Write(ClampId(d.EquippedPrayer));
            WriteArray(w, d.OwnedBeads, MaxListItems);
            WriteArray(w, d.EquippedBeads, MaxEquippedBeads);
            WriteArray(w, d.OwnedRelics, MaxListItems);
            WriteArray(w, d.EquippedRelics, MaxEquippedRelics);
            WriteArray(w, d.OwnedSwords, MaxListItems);
            w.Write(ClampId(d.EquippedSword));
            return ms.ToArray();
        }
    }

    /// <summary>Returns false for malformed, truncated, out-of-bounds, or wrong-type payloads.</summary>
    public static bool TryDeserialize(byte[] data, out ProgressionSyncData d)
    {
        d = default(ProgressionSyncData);
        if (data == null || data.Length < 10 || data[0] != PacketProgressionSync) return false;
        try
        {
            using (var ms = new MemoryStream(data))
            using (var r = new BinaryReader(ms))
            {
                r.ReadByte(); // packet type
                d.Slot = r.ReadByte();
                d.BeadSlots = r.ReadByte();
                d.MaxFlasks = r.ReadByte();
                d.FlaskHealthBonus = r.ReadSingle();
                if (float.IsNaN(d.FlaskHealthBonus) || float.IsInfinity(d.FlaskHealthBonus)) return false;

                if (!ReadArray(r, MaxListItems, out d.UnlockedSkills)) return false;
                if (!ReadArray(r, MaxListItems, out d.OwnedPrayers)) return false;
                d.EquippedPrayer = ClampId(r.ReadString());
                if (!ReadArray(r, MaxListItems, out d.OwnedBeads)) return false;
                if (!ReadArray(r, MaxEquippedBeads, out d.EquippedBeads)) return false;
                if (!ReadArray(r, MaxListItems, out d.OwnedRelics)) return false;
                if (!ReadArray(r, MaxEquippedRelics, out d.EquippedRelics)) return false;
                if (!ReadArray(r, MaxListItems, out d.OwnedSwords)) return false;
                d.EquippedSword = ClampId(r.ReadString());
                return ms.Position == ms.Length;
            }
        }
        catch (EndOfStreamException) { return false; }
        catch (IOException) { return false; }
        catch (ArgumentException) { return false; }
    }

    private static string ClampId(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        return id.Length > MaxIdLength ? id.Substring(0, MaxIdLength) : id;
    }

    private static void WriteArray(BinaryWriter w, string[] items, int max)
    {
        int count = items != null ? Math.Min(items.Length, max) : 0;
        w.Write((byte)count);
        for (int i = 0; i < count; i++) w.Write(ClampId(items[i]));
    }

    private static bool ReadArray(BinaryReader r, int max, out string[] items)
    {
        byte count = r.ReadByte();
        if (count > max)
        {
            items = null;
            return false;
        }
        items = new string[count];
        for (int i = 0; i < count; i++) items[i] = ClampId(r.ReadString());
        return true;
    }
}

/// <summary>Kinds of remote player combat/prayer visual events (<see cref="PlayerVfxEventData"/>).</summary>
public static class PlayerVfxKind
{
    public const byte SwordSlash = 1;
    public const byte ParryClash = 2;
    public const byte HealStart = 3;
    public const byte HealStop = 4;
    public const byte PrayerCast = 5;
}

/// <summary>Host -> client (reliable): visual combat/heal/prayer effect played by a remote player puppet.</summary>
public struct PlayerVfxEventData
{
    public byte Slot;
    public byte Kind;
    public int Param;
    public byte Flags; // bit 0 = FacingRight
}

/// <summary>Pure (Unity-free) serializer for <see cref="PlayerVfxEventData"/>.</summary>
public static class PlayerVfxCodec
{
    public const byte PacketPlayerVfx = 57;
    public const int PayloadSize = 8;

    public static byte[] Serialize(PlayerVfxEventData d)
    {
        using (var ms = new MemoryStream(PayloadSize))
        using (var w = new BinaryWriter(ms))
        {
            w.Write(PacketPlayerVfx);
            w.Write(d.Slot);
            w.Write(d.Kind);
            w.Write(d.Param);
            w.Write(d.Flags);
            return ms.ToArray();
        }
    }

    public static bool TryDeserialize(byte[] data, out PlayerVfxEventData d)
    {
        d = default(PlayerVfxEventData);
        if (data == null || data.Length != PayloadSize || data[0] != PacketPlayerVfx) return false;
        byte kind = data[2];
        if (kind < PlayerVfxKind.SwordSlash || kind > PlayerVfxKind.PrayerCast) return false;
        d.Slot = data[1];
        d.Kind = kind;
        d.Param = BitConverter.ToInt32(data, 3);
        d.Flags = data[7];
        return true;
    }
}
