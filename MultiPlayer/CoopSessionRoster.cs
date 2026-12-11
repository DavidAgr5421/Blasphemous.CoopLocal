using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Blasphemous.CoopLocal.MultiPlayer;

// Pure (Unity/Steam-free) logic of the online session: round-trip ping packets, the session roster the host broadcasts
// to its clients (players list of the in-match menu), the room-capacity check done when joining and the validation of
// the input devices chosen by the local players of one PC. Linked into the Tests project.

/// <summary>Packet ids of this file (same values as the matching <see cref="CoopPacketType"/> members).</summary>
public static class CoopSessionPackets
{
    /// <summary>Host -> client: RTT probe (sequence + host timestamp). The client echoes it as <see cref="PacketRttPong"/>.</summary>
    public const byte PacketRttPing = 50;
    /// <summary>Client -> host: echo of an <see cref="PacketRttPing"/> with the same payload.</summary>
    public const byte PacketRttPong = 51;
    /// <summary>Host -> client: every player of the session (see <see cref="CoopRosterCodec"/>).</summary>
    public const byte PacketRoster = 52;
}

/// <summary>Kind of input device shown in the players list.</summary>
public enum RosterDevice : byte
{
    None = 0,
    Keyboard = 1,
    Gamepad = 2,
    /// <summary>Keyboard and first gamepad together (OnlineLocalDevice.Auto).</summary>
    KeyboardAndPad = 3
}

/// <summary>One player of the online session as shown in the in-match players list.</summary>
public sealed class RosterEntry
{
    /// <summary>Ping value meaning "not applicable" (players of the host PC).</summary>
    public const ushort NoPing = ushort.MaxValue;

    public byte Slot;
    public string Name = "";
    public byte ColorIndex;
    public RosterDevice Device;
    /// <summary>1-based gamepad number for <see cref="RosterDevice.Gamepad"/> (0 = unknown).</summary>
    public byte PadNumber;
    /// <summary>True for players that play on the host's PC (P1 and its local co-op players).</summary>
    public bool IsHostPc;
    /// <summary>PC the player belongs to: 0 = host PC, 1..n = order in which the client PCs joined.</summary>
    public byte PcIndex;
    /// <summary>Round-trip time of the player's PC in ms, or <see cref="NoPing"/>.</summary>
    public ushort PingMs = NoPing;
}

/// <summary>Serializer of the session roster packet (host -> clients).</summary>
public static class CoopRosterCodec
{
    public const int MaxEntries = 4;

    public static byte[] Serialize(IList<RosterEntry> entries)
    {
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
        {
            w.Write(CoopSessionPackets.PacketRoster);
            int n = entries == null ? 0 : Math.Min(entries.Count, MaxEntries);
            w.Write((byte)n);
            for (int i = 0; i < n; i++)
            {
                RosterEntry e = entries[i];
                w.Write(e.Slot);
                w.Write(e.Name ?? "");
                w.Write(e.ColorIndex);
                w.Write((byte)e.Device);
                w.Write(e.PadNumber);
                w.Write(e.IsHostPc);
                w.Write(e.PcIndex);
                w.Write(e.PingMs);
            }
            return ms.ToArray();
        }
    }

    public static List<RosterEntry> Deserialize(byte[] data)
    {
        List<RosterEntry> result = new List<RosterEntry>();
        using (MemoryStream ms = new MemoryStream(data))
        using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
        {
            r.ReadByte(); // packet type
            int n = Math.Min((int)r.ReadByte(), MaxEntries);
            for (int i = 0; i < n; i++)
            {
                RosterEntry e = new RosterEntry();
                e.Slot = r.ReadByte();
                e.Name = r.ReadString();
                e.ColorIndex = r.ReadByte();
                e.Device = (RosterDevice)r.ReadByte();
                e.PadNumber = r.ReadByte();
                e.IsHostPc = r.ReadBoolean();
                e.PcIndex = r.ReadByte();
                e.PingMs = r.ReadUInt16();
                result.Add(e);
            }
        }
        return result;
    }

    /// <summary>Players-list device tag (text, the game font has no keyboard / gamepad glyphs).</summary>
    public static string DeviceLabel(RosterDevice device, byte padNumber)
    {
        switch (device)
        {
            case RosterDevice.Keyboard: return "[TECLADO]";
            case RosterDevice.Gamepad: return padNumber > 0 ? "[MANDO " + padNumber + "]" : "[MANDO]";
            case RosterDevice.KeyboardAndPad: return "[TECLADO+MANDO]";
        }
        return "[ -- ]";
    }

    public static string PingLabel(ushort pingMs)
    {
        return pingMs == RosterEntry.NoPing ? "—" : pingMs + " ms";
    }

    /// <summary>Roster device of a client's local player (<see cref="OnlineLocalDevice"/> as sent in the handshake).</summary>
    public static RosterDevice FromOnlineDevice(byte onlineDevice, out byte padNumber)
    {
        padNumber = 0;
        switch ((OnlineLocalDevice)onlineDevice)
        {
            case OnlineLocalDevice.Auto: padNumber = 1; return RosterDevice.KeyboardAndPad;
            case OnlineLocalDevice.Keyboard: return RosterDevice.Keyboard;
            case OnlineLocalDevice.Pad1: padNumber = 1; return RosterDevice.Gamepad;
            case OnlineLocalDevice.Pad2: padNumber = 2; return RosterDevice.Gamepad;
            case OnlineLocalDevice.Pad3: padNumber = 3; return RosterDevice.Gamepad;
        }
        return RosterDevice.None;
    }

    /// <summary>Clamps a measured RTT into the wire range (NoPing is reserved).</summary>
    public static ushort ClampPing(int ms)
    {
        if (ms < 0) return RosterEntry.NoPing;
        return (ushort)Math.Min(ms, RosterEntry.NoPing - 1);
    }
}

/// <summary>RTT probe packets: the host sends (sequence, host ms); the client echoes them unchanged.</summary>
public static class CoopRttCodec
{
    public static byte[] Serialize(byte packetType, uint sequence, uint sentMs)
    {
        byte[] b = new byte[9];
        b[0] = packetType;
        WriteUInt(b, 1, sequence);
        WriteUInt(b, 5, sentMs);
        return b;
    }

    public static bool TryDeserialize(byte[] data, out uint sequence, out uint sentMs)
    {
        sequence = 0;
        sentMs = 0;
        if (data == null || data.Length < 9) return false;
        sequence = ReadUInt(data, 1);
        sentMs = ReadUInt(data, 5);
        return true;
    }

    /// <summary>Client side: the pong that answers <paramref name="ping"/> (same payload, pong packet id), or null.</summary>
    public static byte[] PongFor(byte[] ping)
    {
        if (!TryDeserialize(ping, out uint seq, out uint sent)) return null;
        return Serialize(CoopSessionPackets.PacketRttPong, seq, sent);
    }

    /// <summary>RTT in ms between a probe sent at <paramref name="sentMs"/> and <paramref name="nowMs"/> (wrap-safe).</summary>
    public static int RoundTripMs(uint sentMs, uint nowMs)
    {
        uint diff = unchecked(nowMs - sentMs);
        return diff > int.MaxValue ? -1 : (int)diff;
    }

    /// <summary>Smoothed ping: first sample as is, then an exponential moving average.</summary>
    public static int Smooth(int previous, int sample)
    {
        if (sample < 0) return previous;
        if (previous < 0) return sample;
        return (int)Math.Round(previous * 0.7 + sample * 0.3);
    }

    /// <summary>Samples above this are discarded (a probe answered this late was queued during loading or a stall).</summary>
    public const int MaxSampleMs = 2000;
    /// <summary>Number of most recent accepted samples the reported ping is the median of.</summary>
    public const int SampleWindow = 5;
    /// <summary>Probes kept per client while waiting for their pong; older unanswered probes are dropped.</summary>
    public const int MaxPendingProbes = 32;

    /// <summary>Host: remembers a probe sent to a client so its pong can be matched to it.</summary>
    public static void TrackProbe(List<KeyValuePair<uint, uint>> pending, uint sequence, uint sentMs)
    {
        pending.Add(new KeyValuePair<uint, uint>(sequence, sentMs));
        if (pending.Count > MaxPendingProbes) pending.RemoveAt(0);
    }

    /// <summary>
    /// Host: accepts a pong only when it answers a probe still pending (same sequence and send time). Probes sent before it are
    /// superseded and dropped. Unknown or duplicated pongs return false.
    /// </summary>
    public static bool TryMatchProbe(List<KeyValuePair<uint, uint>> pending, uint sequence, uint sentMs)
    {
        for (int i = 0; i < pending.Count; i++)
        {
            if (pending[i].Key != sequence) continue;
            if (pending[i].Value != sentMs) return false; // forged or corrupt echo: keep the pending probe
            pending.RemoveRange(0, i + 1);
            return true;
        }
        return false;
    }

    /// <summary>Adds an accepted RTT sample, keeping only the last <see cref="SampleWindow"/> ones.</summary>
    public static void AddSample(List<int> samples, int sampleMs)
    {
        samples.Add(sampleMs);
        if (samples.Count > SampleWindow) samples.RemoveAt(0);
    }

    /// <summary>Median of the samples (mean of the two middle values for an even count), -1 when there are none.</summary>
    public static int Median(List<int> samples)
    {
        if (samples == null || samples.Count == 0) return -1;
        int[] sorted = samples.ToArray();
        Array.Sort(sorted);
        int n = sorted.Length;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
    }

    private static void WriteUInt(byte[] b, int at, uint v)
    {
        b[at] = (byte)v;
        b[at + 1] = (byte)(v >> 8);
        b[at + 2] = (byte)(v >> 16);
        b[at + 3] = (byte)(v >> 24);
    }

    private static uint ReadUInt(byte[] b, int at)
    {
        return (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));
    }
}

/// <summary>Room-capacity check done by a client right after entering the host's Steam lobby.</summary>
public static class CoopJoinCapacity
{
    /// <summary>Steam lobby data key where the host publishes its free online slots.</summary>
    public const string LobbyKeyFreeSlots = "free_slots";
    /// <summary>Steam lobby data key where the host publishes its protocol version.</summary>
    public const string LobbyKeyProtocol = "proto";

    /// <summary>Free slots published by the host, or -1 when unknown (missing / malformed lobby data).</summary>
    public static int ParseFreeSlots(string lobbyValue)
    {
        if (string.IsNullOrEmpty(lobbyValue)) return -1;
        int v;
        if (!int.TryParse(lobbyValue.Trim(), out v) || v < 0) return -1;
        return Math.Min(v, CoopHandshakeCodec.MaxPlayersPerClient);
    }

    /// <summary>True if <paramref name="localPlayers"/> fit; an unknown count (-1) is accepted (the host re-validates).</summary>
    public static bool HasRoom(int freeSlots, int localPlayers)
    {
        if (freeSlots < 0) return true;
        return freeSlots >= Math.Max(1, localPlayers);
    }

    public static string NotEnoughRoomMessage(int freeSlots)
    {
        if (freeSlots <= 0) return "La sala está llena: no tiene puestos libres.";
        return "La sala solo tiene " + freeSlots + " puesto(s) libre(s).";
    }
}

/// <summary>Validation of the devices chosen by the local players of one PC (no device may be shared).</summary>
public static class OnlineDeviceRules
{
    /// <summary>Devices a local player can pick; Auto (keyboard + first pad) only when the PC has a single player.</summary>
    public static OnlineLocalDevice[] Candidates(int localCount)
    {
        if (localCount <= 1)
            return new[] { OnlineLocalDevice.Auto, OnlineLocalDevice.Keyboard, OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad2, OnlineLocalDevice.Pad3 };
        return new[] { OnlineLocalDevice.Keyboard, OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad2, OnlineLocalDevice.Pad3 };
    }

    /// <summary>True if two devices use the same physical keyboard or gamepad (Auto uses keyboard and pad 1).</summary>
    public static bool Conflict(OnlineLocalDevice a, OnlineLocalDevice b)
    {
        if (a == b) return true;
        if (a == OnlineLocalDevice.Auto) return b == OnlineLocalDevice.Keyboard || b == OnlineLocalDevice.Pad1;
        if (b == OnlineLocalDevice.Auto) return a == OnlineLocalDevice.Keyboard || a == OnlineLocalDevice.Pad1;
        return false;
    }

    /// <summary>True if every device is a candidate for that player count and no two players share a device.</summary>
    public static bool IsValid(IList<OnlineLocalDevice> devices)
    {
        if (devices == null || devices.Count == 0 || devices.Count > OnlineLocalPlayers.Max) return false;
        OnlineLocalDevice[] candidates = Candidates(devices.Count);
        for (int i = 0; i < devices.Count; i++)
        {
            if (Array.IndexOf(candidates, devices[i]) < 0) return false;
            for (int j = i + 1; j < devices.Count; j++)
                if (Conflict(devices[i], devices[j])) return false;
        }
        return true;
    }

    /// <summary>
    /// Next device (in direction <paramref name="dir"/>) for player <paramref name="index"/> that no other player uses.
    /// Returns the current device when nothing else is free.
    /// </summary>
    public static OnlineLocalDevice Cycle(IList<OnlineLocalDevice> devices, int index, int dir)
    {
        OnlineLocalDevice[] candidates = Candidates(devices.Count);
        int start = Array.IndexOf(candidates, devices[index]);
        if (start < 0) start = 0;
        int step = dir < 0 ? -1 : 1;
        for (int k = 1; k <= candidates.Length; k++)
        {
            int c = ((start + step * k) % candidates.Length + candidates.Length) % candidates.Length;
            OnlineLocalDevice cand = candidates[c];
            bool used = false;
            for (int j = 0; j < devices.Count; j++)
                if (j != index && Conflict(cand, devices[j])) { used = true; break; }
            if (!used) return cand;
        }
        return devices[index];
    }

    /// <summary>
    /// Devices for <paramref name="localCount"/> players: <paramref name="preferred"/> (e.g. the saved ones) when valid,
    /// otherwise the first preset of OnlineLocalPlayers.Presets.
    /// </summary>
    public static OnlineLocalDevice[] Resolve(int localCount, IList<OnlineLocalDevice> preferred)
    {
        localCount = Math.Max(1, Math.Min(localCount, OnlineLocalPlayers.Max));
        if (preferred != null && preferred.Count >= localCount)
        {
            OnlineLocalDevice[] pick = new OnlineLocalDevice[localCount];
            for (int i = 0; i < localCount; i++) pick[i] = preferred[i];
            if (IsValid(pick)) return pick;
        }
        return (OnlineLocalDevice[])OnlineLocalPlayers.Presets(localCount)[0].Clone();
    }
}

/// <summary>
/// Control devices of the LOCAL players of a save slot (new game setup / host match config). Values are CoopDeviceType
/// codes (1 keyboard, 2..5 gamepads 1..4; anything else = not a local device). No two local players share a device.
/// </summary>
public static class LocalSlotDeviceRules
{
    public const int Keyboard = 1, FirstPad = 2, LastPad = 5;

    public static bool IsLocalDevice(int device) { return device >= Keyboard && device <= LastPad; }

    private static bool UsedByOther(IList<int> devices, int index, int device)
    {
        for (int j = 0; j < devices.Count; j++)
            if (j != index && devices[j] == device) return true;
        return false;
    }

    /// <summary>Next local device (direction <paramref name="dir"/>) for <paramref name="index"/> that no other entry uses; the current one when none is free.</summary>
    public static int Cycle(IList<int> devices, int index, int dir)
    {
        int count = LastPad - Keyboard + 1;
        int current = devices[index];
        int start = IsLocalDevice(current) ? current - Keyboard : (dir < 0 ? 0 : count - 1);
        int step = dir < 0 ? -1 : 1;
        for (int k = 1; k <= count; k++)
        {
            int cand = Keyboard + ((start + step * k) % count + count) % count;
            if (!UsedByOther(devices, index, cand)) return cand;
        }
        return current;
    }

    /// <summary>The current device if it is a local one nobody else uses, otherwise the first free local device (current when none is free).</summary>
    public static int Resolve(IList<int> devices, int index)
    {
        int current = devices[index];
        if (IsLocalDevice(current) && !UsedByOther(devices, index, current)) return current;
        for (int cand = Keyboard; cand <= LastPad; cand++)
            if (!UsedByOther(devices, index, cand)) return cand;
        return current;
    }
}

/// <summary>Client: latest session roster received from the host (players list of the in-match menu).</summary>
public static class CoopSessionRosterState
{
    private static List<RosterEntry> latest = new List<RosterEntry>();

    public static IList<RosterEntry> Latest { get { return latest; } }

    public static void Set(List<RosterEntry> entries) { latest = entries ?? new List<RosterEntry>(); }

    public static void Clear() { latest = new List<RosterEntry>(); }
}
