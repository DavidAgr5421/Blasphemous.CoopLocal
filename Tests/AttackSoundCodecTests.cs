using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class AttackSoundCodecTests
{
    [Fact]
    public void Sound_RoundTrips_AllKinds()
    {
        var d = new AttackSoundData
        {
            SceneHash = 0xBEEF,
            Entries = new[]
            {
                new AttackSoundEntry { Kind = AttackSoundKind.OneShot, Flags = AttackSoundFlags.HasPosition, Event = "event:/SFX/ENEMIES/Lightning", X = 12.5f, Y = -3.25f },
                new AttackSoundEntry { Kind = AttackSoundKind.OneShot, Event = "{0b1c2d3e-0000-1111-2222-333344445555}" },
                new AttackSoundEntry { Kind = AttackSoundKind.Sfx, Event = "event:/SFX/Boss/Cast", DelayMs = 350 },
                new AttackSoundEntry { Kind = AttackSoundKind.CatalogSfx, Event = "BossScream", DelayMs = 0 },
                new AttackSoundEntry { Kind = AttackSoundKind.LoopStart, Flags = AttackSoundFlags.HasPosition, LoopId = 65535, Event = "event:/SFX/Projectile/Loop", X = 1f, Y = 2f },
                new AttackSoundEntry { Kind = AttackSoundKind.LoopMove, Flags = AttackSoundFlags.HasPosition, LoopId = 7, X = -4f, Y = 8.5f },
                new AttackSoundEntry { Kind = AttackSoundKind.LoopMove, LoopId = 8 },
                new AttackSoundEntry { Kind = AttackSoundKind.LoopStop, LoopId = 7 }
            }
        };
        byte[] bytes = AttackSoundCodec.Serialize(d);
        Assert.Equal(AttackSoundCodec.PacketSound, bytes[0]);
        AttackSoundData back = AttackSoundCodec.Deserialize(bytes);
        Assert.Equal(d.SceneHash, back.SceneHash);
        Assert.Equal(d.Entries.Length, back.Entries.Length);
        for (int i = 0; i < d.Entries.Length; i++)
        {
            AttackSoundEntry a = d.Entries[i], b = back.Entries[i];
            Assert.Equal(a.Kind, b.Kind);
            Assert.Equal(a.Flags, b.Flags);
            Assert.Equal(AttackSoundKind.HasLoopId(a.Kind) ? a.LoopId : (ushort)0, b.LoopId);
            Assert.Equal(AttackSoundKind.HasEvent(a.Kind) ? a.Event : "", b.Event);
            bool pos = (a.Flags & AttackSoundFlags.HasPosition) != 0;
            Assert.Equal(pos ? a.X : 0f, b.X);
            Assert.Equal(pos ? a.Y : 0f, b.Y);
            Assert.Equal(AttackSoundKind.HasDelay(a.Kind) ? a.DelayMs : (ushort)0, b.DelayMs);
        }
    }

    [Fact]
    public void Sound_ClampsCountAndEventLength_AndStaysUnderMtu()
    {
        var entries = new AttackSoundEntry[AttackSoundCodec.MaxEntriesPerPacket + 4];
        for (int i = 0; i < entries.Length; i++)
            entries[i] = new AttackSoundEntry { Kind = AttackSoundKind.LoopStart, Flags = AttackSoundFlags.HasPosition, LoopId = (ushort)i, Event = new string('e', 300), X = i, Y = -i };
        byte[] bytes = AttackSoundCodec.Serialize(new AttackSoundData { SceneHash = 1, Entries = entries });
        Assert.True(bytes.Length < 1200, "packet must fit one unreliable Steam datagram");
        AttackSoundData back = AttackSoundCodec.Deserialize(bytes);
        Assert.Equal(AttackSoundCodec.MaxEntriesPerPacket, back.Entries.Length);
        Assert.All(back.Entries, e => Assert.Equal(AttackSoundCodec.MaxEventLength, e.Event.Length));
    }

    [Fact]
    public void Sound_EmptyAndNullEntries()
    {
        AttackSoundData back = AttackSoundCodec.Deserialize(AttackSoundCodec.Serialize(new AttackSoundData { SceneHash = 3, Entries = null }));
        Assert.Equal((ushort)3, back.SceneHash);
        Assert.Empty(back.Entries);
    }

    [Fact]
    public void Sound_PacketTypeAppendedAfterAttackMirrors()
    {
        Assert.Equal(AttackMirrorCodec.PacketAttackDespawn + 1, AttackSoundCodec.PacketSound);
        Assert.True(CoopHandshakeCodec.ProtocolVersion >= 10); // v10 introduced AttackSound
    }

    [Fact]
    public void Sound_OnlyLoopStartStopAreReliable()
    {
        Assert.True(AttackSoundKind.IsReliable(AttackSoundKind.LoopStart));
        Assert.True(AttackSoundKind.IsReliable(AttackSoundKind.LoopStop));
        Assert.False(AttackSoundKind.IsReliable(AttackSoundKind.LoopMove));
        Assert.False(AttackSoundKind.IsReliable(AttackSoundKind.OneShot));
        Assert.False(AttackSoundKind.IsReliable(AttackSoundKind.Sfx));
    }

    [Fact]
    public void Dedupe_DropsSameEventAndPlaceWithinWindow()
    {
        var dd = new AttackSoundDedupe(0.03f);
        Assert.True(dd.Accept("e", true, 1f, 1f, 10f));
        Assert.False(dd.Accept("e", true, 1.05f, 1.05f, 10.02f)); // same cell, inside window
        Assert.True(dd.Accept("e", true, 5f, 1f, 10.02f));        // other place
        Assert.True(dd.Accept("f", true, 1f, 1f, 10.02f));        // other event
        Assert.True(dd.Accept("e", true, 1f, 1f, 10.04f));        // window elapsed
        Assert.True(dd.Accept("g", false, 0f, 0f, 20f));
        Assert.False(dd.Accept("g", false, 9f, 9f, 20.01f));      // no position: event only
    }
}
