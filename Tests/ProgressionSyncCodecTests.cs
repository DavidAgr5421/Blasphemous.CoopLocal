using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class ProgressionSyncCodecTests
{
    [Fact]
    public void ProgressionSync_RoundTrips_FullLoadout()
    {
        var input = new ProgressionSyncData
        {
            Slot = 2,
            UnlockedSkills = new[] { "CHARGED_1", "COMBO_1", "COMBO_2", "RANGED_1", "ELECTRICO_1" },
            OwnedPrayers = new[] { "PR01", "PR14", "PR203" },
            EquippedPrayer = "PR14",
            OwnedBeads = new[] { "RB01", "RB07", "RB22" },
            EquippedBeads = new[] { "RB01", "RB22", "RB07", "", "", "", "", "" },
            OwnedRelics = new[] { "RE01", "RE04", "RE07" },
            EquippedRelics = new[] { "RE01", "RE07", "RE04" },
            OwnedSwords = new[] { "HE02", "HE06" },
            EquippedSword = "HE02",
            BeadSlots = 4,
            MaxFlasks = 5,
            FlaskHealthBonus = 30f
        };

        byte[] bytes = ProgressionSyncCodec.Serialize(input);
        Assert.Equal(ProgressionSyncCodec.PacketProgressionSync, bytes[0]);
        Assert.True(ProgressionSyncCodec.TryDeserialize(bytes, out ProgressionSyncData back));

        Assert.Equal(input.Slot, back.Slot);
        Assert.Equal(input.BeadSlots, back.BeadSlots);
        Assert.Equal(input.MaxFlasks, back.MaxFlasks);
        Assert.Equal(input.FlaskHealthBonus, back.FlaskHealthBonus);
        Assert.Equal(input.UnlockedSkills, back.UnlockedSkills);
        Assert.Equal(input.OwnedPrayers, back.OwnedPrayers);
        Assert.Equal(input.EquippedPrayer, back.EquippedPrayer);
        Assert.Equal(input.OwnedBeads, back.OwnedBeads);
        Assert.Equal(input.EquippedBeads, back.EquippedBeads);
        Assert.Equal(input.OwnedRelics, back.OwnedRelics);
        Assert.Equal(input.EquippedRelics, back.EquippedRelics);
        Assert.Equal(input.OwnedSwords, back.OwnedSwords);
        Assert.Equal(input.EquippedSword, back.EquippedSword);
    }

    [Fact]
    public void ProgressionSync_RoundTrips_EmptyAndNullFields()
    {
        var input = new ProgressionSyncData
        {
            Slot = 1,
            UnlockedSkills = null,
            OwnedPrayers = new string[0],
            EquippedPrayer = null,
            OwnedBeads = null,
            EquippedBeads = new string[] { null, "RB01" },
            OwnedRelics = null,
            EquippedRelics = null,
            OwnedSwords = null,
            EquippedSword = "",
            BeadSlots = 2,
            MaxFlasks = 2,
            FlaskHealthBonus = 0f
        };

        byte[] bytes = ProgressionSyncCodec.Serialize(input);
        Assert.True(ProgressionSyncCodec.TryDeserialize(bytes, out ProgressionSyncData back));

        Assert.Equal((byte)1, back.Slot);
        Assert.Empty(back.UnlockedSkills);
        Assert.Empty(back.OwnedPrayers);
        Assert.Equal("", back.EquippedPrayer);
        Assert.Empty(back.OwnedBeads);
        Assert.Equal(new[] { "", "RB01" }, back.EquippedBeads);
        Assert.Empty(back.OwnedRelics);
        Assert.Empty(back.EquippedRelics);
        Assert.Empty(back.OwnedSwords);
        Assert.Equal("", back.EquippedSword);
        Assert.Equal((byte)2, back.BeadSlots);
        Assert.Equal((byte)2, back.MaxFlasks);
        Assert.Equal(0f, back.FlaskHealthBonus);
    }

    [Fact]
    public void ProgressionSync_RejectsMalformedPackets()
    {
        Assert.False(ProgressionSyncCodec.TryDeserialize(null, out _));
        Assert.False(ProgressionSyncCodec.TryDeserialize(new byte[] { ProgressionSyncCodec.PacketProgressionSync, 1, 2 }, out _));

        byte[] valid = ProgressionSyncCodec.Serialize(new ProgressionSyncData
        {
            Slot = 1,
            UnlockedSkills = new[] { "COMBO_1" },
            BeadSlots = 2,
            MaxFlasks = 2
        });

        byte[] wrongType = (byte[])valid.Clone();
        wrongType[0] = ClientMovementCodec.PacketClientCorrection;
        Assert.False(ProgressionSyncCodec.TryDeserialize(wrongType, out _));

        byte[] truncated = new byte[valid.Length - 2];
        System.Array.Copy(valid, truncated, truncated.Length);
        Assert.False(ProgressionSyncCodec.TryDeserialize(truncated, out _));

        // Corrupt UnlockedSkills count (> MaxListItems)
        byte[] badCount = (byte[])valid.Clone();
        badCount[8] = ProgressionSyncCodec.MaxListItems + 1;
        Assert.False(ProgressionSyncCodec.TryDeserialize(badCount, out _));

        // NaN FlaskHealthBonus (bytes 4..7)
        byte[] nanBytes = System.BitConverter.GetBytes(float.NaN);
        byte[] nanPacket = (byte[])valid.Clone();
        System.Array.Copy(nanBytes, 0, nanPacket, 4, 4);
        Assert.False(ProgressionSyncCodec.TryDeserialize(nanPacket, out _));
    }

    [Fact]
    public void ProgressionSync_PacketTypeAppendedAfterClientCorrection()
    {
        Assert.Equal(ClientMovementCodec.PacketClientCorrection + 1, ProgressionSyncCodec.PacketProgressionSync);
    }
}
