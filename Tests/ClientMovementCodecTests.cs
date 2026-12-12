using System.Collections.Generic;
using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

// Touches OnlineLocalPlayers through the handshake codec file: keep it out of parallel runs with the other classes of the collection.
[Collection("OnlineLocalPlayers")]
public class ClientMovementCodecTests
{
    [Fact]
    public void OwnState_RoundTrips_EveryField()
    {
        var d = new ClientOwnStateData
        {
            Slot = 2,
            Sequence = 65530,
            PosX = 1234.5f,
            PosY = -87.25f,
            VelX = -6.5f,
            VelY = 12.34f,
            FacingRight = true,
            AnimFullHash = -123456789,
            AnimNormTime = 200,
            Flags = ClientOwnFlags.Grounded | ClientOwnFlags.Dash | ClientOwnFlags.Dead,
            AnimBools = 0x8000000000000005UL
        };
        byte[] bytes = ClientMovementCodec.Serialize(d);
        Assert.Equal(ClientMovementCodec.PacketClientOwnState, bytes[0]);
        Assert.Equal(ClientMovementCodec.OwnStatePayloadSize, bytes.Length);
        Assert.True(ClientMovementCodec.TryDeserialize(bytes, out ClientOwnStateData back));
        Assert.Equal(d.Slot, back.Slot);
        Assert.Equal(d.Sequence, back.Sequence);
        Assert.Equal(d.PosX, back.PosX);
        Assert.Equal(d.PosY, back.PosY);
        Assert.Equal(-6.5f, back.VelX, 2);
        Assert.Equal(12.34f, back.VelY, 2);
        Assert.True(back.FacingRight);
        Assert.Equal(d.AnimFullHash, back.AnimFullHash);
        Assert.Equal(d.AnimBools, back.AnimBools);
        Assert.Equal(d.AnimNormTime, back.AnimNormTime);
        Assert.Equal(d.Flags, back.Flags);
    }

    [Fact]
    public void OwnState_VelocityIsClampedToTheWireRange()
    {
        var d = new ClientOwnStateData { Slot = 1, VelX = 9999f, VelY = -9999f };
        Assert.True(ClientMovementCodec.TryDeserialize(ClientMovementCodec.Serialize(d), out ClientOwnStateData back));
        Assert.Equal(short.MaxValue / 100f, back.VelX, 2);
        Assert.Equal(short.MinValue / 100f, back.VelY, 2);
    }

    [Fact]
    public void OwnState_RejectsMalformedAndNonFinite()
    {
        byte[] ok = ClientMovementCodec.Serialize(new ClientOwnStateData { Slot = 1 });
        Assert.False(ClientMovementCodec.TryDeserialize(null, out ClientOwnStateData _));
        Assert.False(ClientMovementCodec.TryDeserialize(new byte[] { ClientMovementCodec.PacketClientOwnState, 1 }, out ClientOwnStateData _));

        byte[] wrongType = (byte[])ok.Clone();
        wrongType[0] = HitEventCodec.PacketHitEvent;
        Assert.False(ClientMovementCodec.TryDeserialize(wrongType, out ClientOwnStateData _));

        Assert.False(ClientMovementCodec.TryDeserialize(
            ClientMovementCodec.Serialize(new ClientOwnStateData { Slot = 1, PosX = float.NaN }), out ClientOwnStateData _));
        Assert.False(ClientMovementCodec.TryDeserialize(
            ClientMovementCodec.Serialize(new ClientOwnStateData { Slot = 1, PosY = float.PositiveInfinity }), out ClientOwnStateData _));
    }

    [Fact]
    public void Correction_RoundTrips_AndRejectsMalformed()
    {
        var d = new ClientCorrectionData { Slot = 3, X = -45.5f, Y = 210.125f, Reason = ClientCorrectionReason.Hurt };
        byte[] bytes = ClientMovementCodec.Serialize(d);
        Assert.Equal(ClientMovementCodec.PacketClientCorrection, bytes[0]);
        Assert.Equal(ClientMovementCodec.CorrectionPayloadSize, bytes.Length);
        Assert.True(ClientMovementCodec.TryDeserialize(bytes, out ClientCorrectionData back));
        Assert.Equal(d.Slot, back.Slot);
        Assert.Equal(d.X, back.X);
        Assert.Equal(d.Y, back.Y);
        Assert.Equal(ClientCorrectionReason.Hurt, back.Reason);
        Assert.Equal("Hurt", ClientCorrectionReason.Name(back.Reason));

        Assert.False(ClientMovementCodec.TryDeserialize(new byte[] { ClientMovementCodec.PacketClientCorrection, 1, 2 }, out ClientCorrectionData _));
        Assert.False(ClientMovementCodec.TryDeserialize(
            ClientMovementCodec.Serialize(new ClientCorrectionData { Slot = 1, X = float.NaN }), out ClientCorrectionData _));
    }

    [Fact]
    public void Packets_AreAppendedAfterHitEvent()
    {
        Assert.Equal(HitEventCodec.PacketHitEvent + 1, ClientMovementCodec.PacketClientOwnState);
        Assert.Equal(ClientMovementCodec.PacketClientOwnState + 1, ClientMovementCodec.PacketClientCorrection);
    }

    [Fact]
    public void Handshake_CarriesTheClientSideMovementFlag_BothWays()
    {
        var req = new HandshakeRequestData { ClientSideMovement = true };
        req.Players.Add(new HandshakePlayer { Name = "Ana" });
        Assert.True(CoopHandshakeCodec.DeserializeRequest(CoopHandshakeCodec.SerializeRequest(req)).ClientSideMovement);
        req.ClientSideMovement = false;
        Assert.False(CoopHandshakeCodec.DeserializeRequest(CoopHandshakeCodec.SerializeRequest(req)).ClientSideMovement);

        var acc = new HandshakeAcceptData { AssignedSlots = new byte[] { 1 }, ClientSideMovement = true };
        Assert.True(CoopHandshakeCodec.DeserializeAccept(CoopHandshakeCodec.SerializeAccept(acc)).ClientSideMovement);
        acc.ClientSideMovement = false;
        Assert.False(CoopHandshakeCodec.DeserializeAccept(CoopHandshakeCodec.SerializeAccept(acc)).ClientSideMovement);
    }

    [Fact]
    public void CorrectionPriority_PreservesCriticalOverridesOverLowerReasons()
    {
        Assert.True(ClientCorrectionReason.ShouldReplace(false, 0, ClientCorrectionReason.Hurt));
        Assert.False(ClientCorrectionReason.ShouldReplace(true, ClientCorrectionReason.Teleport, ClientCorrectionReason.Hurt));
        Assert.False(ClientCorrectionReason.ShouldReplace(true, ClientCorrectionReason.Dead, ClientCorrectionReason.Blocked));
        Assert.False(ClientCorrectionReason.ShouldReplace(true, ClientCorrectionReason.LevelChange, ClientCorrectionReason.Teleport));

        Assert.True(ClientCorrectionReason.ShouldReplace(true, ClientCorrectionReason.Hurt, ClientCorrectionReason.Teleport));
        Assert.True(ClientCorrectionReason.ShouldReplace(true, ClientCorrectionReason.Hurt, ClientCorrectionReason.Resume));
        Assert.True(ClientCorrectionReason.ShouldReplace(true, ClientCorrectionReason.Blocked, ClientCorrectionReason.Dead));
    }
}
