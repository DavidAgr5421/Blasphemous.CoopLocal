using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class PlayerVfxCodecTests
{
    [Fact]
    public void PlayerVfx_RoundTrips_AllKinds()
    {
        var cases = new[]
        {
            new PlayerVfxEventData { Slot = 0, Kind = PlayerVfxKind.SwordSlash, Param = 0x010203, Flags = 1 },
            new PlayerVfxEventData { Slot = 1, Kind = PlayerVfxKind.ParryClash, Param = 0, Flags = 0 },
            new PlayerVfxEventData { Slot = 2, Kind = PlayerVfxKind.HealStart, Param = 0, Flags = 1 },
            new PlayerVfxEventData { Slot = 2, Kind = PlayerVfxKind.HealStop, Param = 0, Flags = 0 },
            new PlayerVfxEventData { Slot = 3, Kind = PlayerVfxKind.PrayerCast, Param = 0, Flags = 1 }
        };

        foreach (PlayerVfxEventData expected in cases)
        {
            byte[] bytes = PlayerVfxCodec.Serialize(expected);
            Assert.Equal(PlayerVfxCodec.PacketPlayerVfx, bytes[0]);
            Assert.Equal(PlayerVfxCodec.PayloadSize, bytes.Length);
            Assert.True(PlayerVfxCodec.TryDeserialize(bytes, out PlayerVfxEventData actual));
            Assert.Equal(expected.Slot, actual.Slot);
            Assert.Equal(expected.Kind, actual.Kind);
            Assert.Equal(expected.Param, actual.Param);
            Assert.Equal(expected.Flags, actual.Flags);
        }
    }

    [Fact]
    public void PlayerVfx_RejectsMalformedAndUnknownKind()
    {
        Assert.False(PlayerVfxCodec.TryDeserialize(null, out _));
        Assert.False(PlayerVfxCodec.TryDeserialize(new byte[] { PlayerVfxCodec.PacketPlayerVfx, 0, 1 }, out _));

        byte[] badKind = PlayerVfxCodec.Serialize(new PlayerVfxEventData { Slot = 1, Kind = PlayerVfxKind.SwordSlash });
        badKind[2] = 99;
        Assert.False(PlayerVfxCodec.TryDeserialize(badKind, out _));

        byte[] wrongType = PlayerVfxCodec.Serialize(new PlayerVfxEventData { Slot = 1, Kind = PlayerVfxKind.ParryClash });
        wrongType[0] = ProgressionSyncCodec.PacketProgressionSync;
        Assert.False(PlayerVfxCodec.TryDeserialize(wrongType, out _));
    }

    [Fact]
    public void PlayerVfx_PacketTypeAppendedAfterProgressionSync()
    {
        Assert.Equal(ProgressionSyncCodec.PacketProgressionSync + 1, PlayerVfxCodec.PacketPlayerVfx);
    }
}
