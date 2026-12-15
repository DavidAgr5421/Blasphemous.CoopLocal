using System.Collections.Generic;
using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

// Shares the static OnlineLocalPlayers list with the other class of this collection: never run in parallel.
[Collection("OnlineLocalPlayers")]
public class CoopSessionRosterTests
{
    [Fact]
    public void Packets_AppendedAfterAttackSound_AndProtocolBumped()
    {
        Assert.Equal(AttackSoundCodec.PacketSound + 1, CoopSessionPackets.PacketRttPing);
        Assert.Equal(CoopSessionPackets.PacketRttPing + 1, CoopSessionPackets.PacketRttPong);
        Assert.Equal(CoopSessionPackets.PacketRttPong + 1, CoopSessionPackets.PacketRoster);
        Assert.Equal((byte)15, CoopHandshakeCodec.ProtocolVersion);
    }

    [Fact]
    public void Roster_RoundTrip_KeepsEveryField()
    {
        var entries = new List<RosterEntry>
        {
            new RosterEntry { Slot = 0, Name = "Anfitrión", ColorIndex = 0, Device = RosterDevice.Keyboard, IsHostPc = true, PcIndex = 0, PingMs = RosterEntry.NoPing },
            new RosterEntry { Slot = 2, Name = "Ana ñ", ColorIndex = 4, Device = RosterDevice.Gamepad, PadNumber = 2, IsHostPc = false, PcIndex = 1, PingMs = 87 },
        };

        byte[] bytes = CoopRosterCodec.Serialize(entries);
        Assert.Equal(CoopSessionPackets.PacketRoster, bytes[0]);

        List<RosterEntry> back = CoopRosterCodec.Deserialize(bytes);
        Assert.Equal(2, back.Count);
        Assert.True(back[0].IsHostPc);
        Assert.Equal(RosterEntry.NoPing, back[0].PingMs);
        Assert.Equal((byte)2, back[1].Slot);
        Assert.Equal("Ana ñ", back[1].Name);
        Assert.Equal((byte)4, back[1].ColorIndex);
        Assert.Equal(RosterDevice.Gamepad, back[1].Device);
        Assert.Equal((byte)2, back[1].PadNumber);
        Assert.False(back[1].IsHostPc);
        Assert.Equal((byte)1, back[1].PcIndex);
        Assert.Equal((ushort)87, back[1].PingMs);
    }

    [Fact]
    public void Roster_CapsAtFourEntries_AndNullNameIsEmpty()
    {
        var entries = new List<RosterEntry>();
        for (int i = 0; i < 6; i++) entries.Add(new RosterEntry { Slot = (byte)i, Name = null });
        List<RosterEntry> back = CoopRosterCodec.Deserialize(CoopRosterCodec.Serialize(entries));
        Assert.Equal(CoopRosterCodec.MaxEntries, back.Count);
        Assert.Equal("", back[0].Name);
    }

    [Fact]
    public void Roster_EmptyList_RoundTrips()
    {
        Assert.Empty(CoopRosterCodec.Deserialize(CoopRosterCodec.Serialize(new List<RosterEntry>())));
    }

    [Theory]
    [InlineData((byte)OnlineLocalDevice.Auto, RosterDevice.KeyboardAndPad, 1)]
    [InlineData((byte)OnlineLocalDevice.Keyboard, RosterDevice.Keyboard, 0)]
    [InlineData((byte)OnlineLocalDevice.Pad1, RosterDevice.Gamepad, 1)]
    [InlineData((byte)OnlineLocalDevice.Pad3, RosterDevice.Gamepad, 3)]
    [InlineData((byte)99, RosterDevice.None, 0)]
    public void FromOnlineDevice_MapsClientDevices(byte online, RosterDevice expected, int pad)
    {
        Assert.Equal(expected, CoopRosterCodec.FromOnlineDevice(online, out byte padNumber));
        Assert.Equal((byte)pad, padNumber);
    }

    [Fact]
    public void Labels_DeviceAndPing()
    {
        Assert.Equal("[TECLADO]", CoopRosterCodec.DeviceLabel(RosterDevice.Keyboard, 0));
        Assert.Equal("[MANDO 2]", CoopRosterCodec.DeviceLabel(RosterDevice.Gamepad, 2));
        Assert.Equal("—", CoopRosterCodec.PingLabel(RosterEntry.NoPing));
        Assert.Equal("42 ms", CoopRosterCodec.PingLabel(42));
        Assert.Equal(RosterEntry.NoPing, CoopRosterCodec.ClampPing(-1));
        Assert.Equal((ushort)(RosterEntry.NoPing - 1), CoopRosterCodec.ClampPing(1000000));
    }

    [Fact]
    public void Rtt_PingRoundTrip_AndPongEchoesPayload()
    {
        byte[] ping = CoopRttCodec.Serialize(CoopSessionPackets.PacketRttPing, 7u, 123456u);
        Assert.Equal(CoopSessionPackets.PacketRttPing, ping[0]);
        Assert.True(CoopRttCodec.TryDeserialize(ping, out uint seq, out uint sent));
        Assert.Equal(7u, seq);
        Assert.Equal(123456u, sent);

        byte[] pong = CoopRttCodec.PongFor(ping);
        Assert.Equal(CoopSessionPackets.PacketRttPong, pong[0]);
        Assert.True(CoopRttCodec.TryDeserialize(pong, out seq, out sent));
        Assert.Equal(7u, seq);
        Assert.Equal(123456u, sent);
    }

    [Fact]
    public void Rtt_RejectsTruncatedPackets()
    {
        Assert.False(CoopRttCodec.TryDeserialize(new byte[] { CoopSessionPackets.PacketRttPing, 1, 2 }, out _, out _));
        Assert.Null(CoopRttCodec.PongFor(null));
    }

    [Fact]
    public void Rtt_RoundTripIsWrapSafe_AndSmoothed()
    {
        Assert.Equal(50, CoopRttCodec.RoundTripMs(1000u, 1050u));
        Assert.Equal(20, CoopRttCodec.RoundTripMs(uint.MaxValue - 9, 10u));
        Assert.Equal(-1, CoopRttCodec.RoundTripMs(1050u, 1000u)); // clock went backwards: ignored
        Assert.Equal(80, CoopRttCodec.Smooth(-1, 80));
        Assert.Equal(80, CoopRttCodec.Smooth(80, -1));
        Assert.Equal(86, CoopRttCodec.Smooth(80, 100));
    }

    [Fact]
    public void Rtt_PongMatchesOnlyPendingProbe_AndPingIsMedianOfLastFive()
    {
        var pending = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<uint, uint>>();
        CoopRttCodec.TrackProbe(pending, 1u, 100u);
        CoopRttCodec.TrackProbe(pending, 2u, 200u);
        Assert.False(CoopRttCodec.TryMatchProbe(pending, 9u, 100u)); // unknown sequence
        Assert.False(CoopRttCodec.TryMatchProbe(pending, 2u, 999u)); // same sequence, different send time
        Assert.True(CoopRttCodec.TryMatchProbe(pending, 2u, 200u));
        Assert.False(CoopRttCodec.TryMatchProbe(pending, 2u, 200u)); // duplicate pong
        Assert.Empty(pending);

        var samples = new System.Collections.Generic.List<int>();
        Assert.Equal(-1, CoopRttCodec.Median(samples));
        foreach (int s in new[] { 40, 6000, 50, 60, 45, 55 }) CoopRttCodec.AddSample(samples, s);
        Assert.Equal(5, samples.Count); // the window keeps the last five
        Assert.Equal(55, CoopRttCodec.Median(samples)); // {6000,50,60,45,55} sorted: 45,50,55,60,6000 -> 55
    }

    [Fact]
    public void Capacity_ParseFreeSlots()
    {
        Assert.Equal(-1, CoopJoinCapacity.ParseFreeSlots(null));
        Assert.Equal(-1, CoopJoinCapacity.ParseFreeSlots(""));
        Assert.Equal(-1, CoopJoinCapacity.ParseFreeSlots("abc"));
        Assert.Equal(-1, CoopJoinCapacity.ParseFreeSlots("-2"));
        Assert.Equal(2, CoopJoinCapacity.ParseFreeSlots(" 2 "));
        Assert.Equal(3, CoopJoinCapacity.ParseFreeSlots("9"));
    }

    [Theory]
    [InlineData(-1, 3, true)]   // unknown: the host re-validates in the handshake
    [InlineData(0, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, false)]
    [InlineData(2, 2, true)]
    [InlineData(3, 3, true)]
    public void Capacity_HasRoom(int free, int local, bool expected)
    {
        Assert.Equal(expected, CoopJoinCapacity.HasRoom(free, local));
    }

    [Fact]
    public void Capacity_Message()
    {
        Assert.Equal("La sala solo tiene 1 puesto(s) libre(s).", CoopJoinCapacity.NotEnoughRoomMessage(1));
        Assert.Contains("llena", CoopJoinCapacity.NotEnoughRoomMessage(0));
    }

    [Fact]
    public void Allocator_CountFree_MatchesAllocate()
    {
        var reserved = new[] { false, true, false, false };
        var other = new[] { false, false, true, false };
        Assert.Equal(2, CoopSlotAllocator.CountFree(reserved, other));
        Assert.Equal(CoopSlotAllocator.Allocate(3, reserved, other).Count, CoopSlotAllocator.CountFree(reserved, other));
        // The host slot (index 0) never counts
        Assert.Equal(0, CoopSlotAllocator.CountFree(new[] { true, false, false, false }, null));
    }

    [Fact]
    public void Devices_ConflictRules()
    {
        Assert.True(OnlineDeviceRules.Conflict(OnlineLocalDevice.Keyboard, OnlineLocalDevice.Keyboard));
        Assert.True(OnlineDeviceRules.Conflict(OnlineLocalDevice.Auto, OnlineLocalDevice.Pad1));
        Assert.True(OnlineDeviceRules.Conflict(OnlineLocalDevice.Keyboard, OnlineLocalDevice.Auto));
        Assert.False(OnlineDeviceRules.Conflict(OnlineLocalDevice.Auto, OnlineLocalDevice.Pad2));
        Assert.False(OnlineDeviceRules.Conflict(OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad2));
    }

    [Fact]
    public void Devices_IsValid()
    {
        Assert.True(OnlineDeviceRules.IsValid(new[] { OnlineLocalDevice.Auto }));
        Assert.True(OnlineDeviceRules.IsValid(new[] { OnlineLocalDevice.Keyboard, OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad2 }));
        Assert.False(OnlineDeviceRules.IsValid(new[] { OnlineLocalDevice.Keyboard, OnlineLocalDevice.Keyboard }));
        Assert.False(OnlineDeviceRules.IsValid(new[] { OnlineLocalDevice.Pad2, OnlineLocalDevice.Pad2 }));
        Assert.False(OnlineDeviceRules.IsValid(new[] { OnlineLocalDevice.Auto, OnlineLocalDevice.Pad2 })); // Auto only alone
        Assert.False(OnlineDeviceRules.IsValid(new OnlineLocalDevice[0]));
    }

    [Fact]
    public void Devices_Cycle_SkipsDevicesOfOtherPlayers()
    {
        var devices = new[] { OnlineLocalDevice.Keyboard, OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad2 };
        // Player 1 (keyboard) moving forward: Pad1 and Pad2 are taken, Pad3 is free
        Assert.Equal(OnlineLocalDevice.Pad3, OnlineDeviceRules.Cycle(devices, 0, 1));
        // Player 2 (Pad1) moving backward: keyboard taken -> wraps to Pad3
        Assert.Equal(OnlineLocalDevice.Pad3, OnlineDeviceRules.Cycle(devices, 1, -1));
    }

    [Fact]
    public void Devices_Cycle_StaysWhenNothingIsFree()
    {
        var devices = new[] { OnlineLocalDevice.Keyboard, OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad2 };
        var full = new[] { OnlineLocalDevice.Keyboard, OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad3 };
        // With Pad3 taken, player 3 (Pad3) can only go to Pad2 and back
        Assert.Equal(OnlineLocalDevice.Pad2, OnlineDeviceRules.Cycle(full, 2, 1));
        Assert.Equal(OnlineLocalDevice.Pad2, OnlineDeviceRules.Cycle(full, 2, -1));
        Assert.True(OnlineDeviceRules.IsValid(devices));
    }

    [Fact]
    public void Devices_Cycle_SinglePlayerVisitsEveryDevice()
    {
        var devices = new[] { OnlineLocalDevice.Auto };
        var seen = new HashSet<OnlineLocalDevice>();
        for (int i = 0; i < 5; i++)
        {
            devices[0] = OnlineDeviceRules.Cycle(devices, 0, 1);
            seen.Add(devices[0]);
        }
        Assert.Equal(5, seen.Count);
    }

    [Fact]
    public void Devices_Resolve_UsesPreferredWhenValid_ElsePreset()
    {
        var preferred = new[] { OnlineLocalDevice.Pad2, OnlineLocalDevice.Keyboard };
        Assert.Equal(preferred, OnlineDeviceRules.Resolve(2, preferred));
        Assert.Equal(OnlineLocalPlayers.Presets(2)[0], OnlineDeviceRules.Resolve(2, new[] { OnlineLocalDevice.Pad1, OnlineLocalDevice.Pad1 }));
        Assert.Equal(OnlineLocalPlayers.Presets(3)[0], OnlineDeviceRules.Resolve(3, null));
        Assert.Equal(OnlineLocalPlayers.Presets(1)[0], OnlineDeviceRules.Resolve(0, null));
    }

    [Fact]
    public void SetPlayers_CopiesChoicesAndResetsSlots()
    {
        var chosen = new[]
        {
            new OnlineLocalPlayer { Name = "A", ColorIndex = 3, SkinId = "S1", Device = OnlineLocalDevice.Keyboard, Slot = 2 },
            new OnlineLocalPlayer { Name = "B", ColorIndex = 5, SkinId = "S2", Device = OnlineLocalDevice.Pad1, JoystickKey = "I:pad-1" },
        };
        OnlineLocalPlayers.SetPlayers(chosen);
        Assert.Equal(2, OnlineLocalPlayers.Count);
        Assert.Equal("B", OnlineLocalPlayers.All[1].Name);
        Assert.Equal(5, OnlineLocalPlayers.All[1].ColorIndex);
        Assert.Equal(OnlineLocalDevice.Pad1, OnlineLocalPlayers.All[1].Device);
        Assert.Equal("I:pad-1", OnlineLocalPlayers.All[1].JoystickKey);
        Assert.Equal(-1, OnlineLocalPlayers.All[0].Slot);
        Assert.NotSame(chosen[0], OnlineLocalPlayers.All[0]);
        OnlineLocalPlayers.Clear();
    }

    [Fact]
    public void CycleKeyboard_SwapsDeviceAndJoystickKey()
    {
        OnlineLocalPlayers.SetPlayers(new[]
        {
            new OnlineLocalPlayer { Name = "A", Device = OnlineLocalDevice.Keyboard, JoystickKey = "" },
            new OnlineLocalPlayer { Name = "B", Device = OnlineLocalDevice.Pad1, JoystickKey = "I:pad-b" },
        });

        Assert.True(OnlineLocalPlayers.CycleKeyboard(out int holder));
        Assert.Equal(1, holder);
        Assert.Equal(OnlineLocalDevice.Pad1, OnlineLocalPlayers.All[0].Device);
        Assert.Equal("I:pad-b", OnlineLocalPlayers.All[0].JoystickKey);
        Assert.Equal(OnlineLocalDevice.Keyboard, OnlineLocalPlayers.All[1].Device);
        Assert.Equal("", OnlineLocalPlayers.All[1].JoystickKey);
        OnlineLocalPlayers.Clear();
    }

    [Fact]
    public void Cosmetics_CarryDevice()
    {
        var back = CoopCosmeticsCodec.Deserialize(CoopCosmeticsCodec.Serialize(new PlayerCosmeticsData { Slot = 1, Name = "x", Device = (byte)OnlineLocalDevice.Pad2 }));
        Assert.Equal((byte)OnlineLocalDevice.Pad2, back.Device);
    }

    [Fact]
    public void LocalSlotDevices_CycleSkipsDevicesOfOtherPlayers()
    {
        // P1 keyboard, P2 pad 1, P3 pad 2: P2 moving forward skips pad 2 -> pad 3
        var devices = new List<int> { 1, 2, 3 };
        Assert.Equal(4, LocalSlotDeviceRules.Cycle(devices, 1, 1));
        // backwards from pad 1 skips keyboard (P1) and wraps to pad 4
        Assert.Equal(5, LocalSlotDeviceRules.Cycle(devices, 1, -1));
        // every device taken: stays
        var full = new List<int> { 1, 2, 3, 4, 5 };
        Assert.Equal(3, LocalSlotDeviceRules.Cycle(full, 2, 1));
        // unassigned (0) / remote (6) entries never block a device
        Assert.Equal(1, LocalSlotDeviceRules.Cycle(new List<int> { 0, 6 }, 0, 1));
    }

    [Fact]
    public void LocalSlotDevices_ResolveFixesUnassignedAndShared()
    {
        Assert.Equal(2, LocalSlotDeviceRules.Resolve(new List<int> { 2, 1 }, 0));
        Assert.Equal(1, LocalSlotDeviceRules.Resolve(new List<int> { 0, 2 }, 0));
        Assert.Equal(3, LocalSlotDeviceRules.Resolve(new List<int> { 1, 2, 2 }, 2));
        Assert.Equal(1, LocalSlotDeviceRules.Resolve(new List<int> { 6, 2 }, 0));
    }
}
