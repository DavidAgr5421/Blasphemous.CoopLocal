using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class HitEventCodecTests
{
    [Fact]
    public void HitEvent_RoundTrips_EnemyAndPlayer()
    {
        var enemy = new HitEventData { Kind = HitEventKind.Enemy, Id = 0xCAFEBABEu, DirX = -1, Hp = 1234 };
        byte[] bytes = HitEventCodec.Serialize(enemy);
        Assert.Equal(HitEventCodec.PacketHitEvent, bytes[0]);
        Assert.Equal(HitEventCodec.PayloadSize, bytes.Length);
        Assert.True(HitEventCodec.TryDeserialize(bytes, out HitEventData back));
        Assert.Equal(enemy.Kind, back.Kind);
        Assert.Equal(enemy.Id, back.Id);
        Assert.Equal(enemy.DirX, back.DirX);
        Assert.Equal(enemy.Hp, back.Hp);

        var player = new HitEventData { Kind = HitEventKind.Player, Id = 3, DirX = 1, Hp = 0 };
        Assert.True(HitEventCodec.TryDeserialize(HitEventCodec.Serialize(player), out HitEventData p));
        Assert.Equal(HitEventKind.Player, p.Kind);
        Assert.Equal(3u, p.Id);
        Assert.Equal((sbyte)1, p.DirX);
        Assert.Equal((short)0, p.Hp);
    }

    [Fact]
    public void HitEvent_RejectsMalformedPackets()
    {
        Assert.False(HitEventCodec.TryDeserialize(null, out _));
        Assert.False(HitEventCodec.TryDeserialize(new byte[] { HitEventCodec.PacketHitEvent, 0, 1, 2 }, out _));

        byte[] badKind = HitEventCodec.Serialize(new HitEventData { Kind = HitEventKind.Enemy, Id = 1 });
        badKind[1] = 7;
        Assert.False(HitEventCodec.TryDeserialize(badKind, out _));

        byte[] wrongType = HitEventCodec.Serialize(new HitEventData { Kind = HitEventKind.Player, Id = 1 });
        wrongType[0] = AttackSoundCodec.PacketSound;
        Assert.False(HitEventCodec.TryDeserialize(wrongType, out _));
    }

    [Fact]
    public void HitEvent_DirXIsClampedOnDecode()
    {
        byte[] bytes = HitEventCodec.Serialize(new HitEventData { Kind = HitEventKind.Enemy, Id = 5, DirX = 1 });
        bytes[6] = 100; // DirX byte (after type, kind, 4-byte id)
        Assert.True(HitEventCodec.TryDeserialize(bytes, out HitEventData back));
        Assert.Equal((sbyte)1, back.DirX);
    }

    [Fact]
    public void HitEvent_PacketTypeAppendedAfterSessionRoster()
    {
        Assert.Equal(CoopSessionPackets.PacketRoster + 1, HitEventCodec.PacketHitEvent);
    }
}
