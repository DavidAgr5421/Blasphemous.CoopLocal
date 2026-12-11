using System.Collections.Generic;
using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class AttackMirrorCodecTests
{
    [Fact]
    public void Spawn_RoundTrip()
    {
        var d = new AttackSpawnData
        {
            SceneHash = 0xBEEF,
            Spawns = new[]
            {
                new AttackSpawnEntry { Id = 7, PrefabKey = "LightningStrike", X = 12.5f, Y = -3.25f, RotCenti = -9000, Flags = AttackMirrorFlags.ScaleXNegative, StateHash = -123456, NormTime = 200, OwnerNetId = 0xDEADBEEF },
                new AttackSpawnEntry { Id = 65535, PrefabKey = "", X = 0f, Y = 1f, RotCenti = 18000, Flags = AttackMirrorFlags.FlipX, StateHash = 0, NormTime = 0, OwnerNetId = 0 }
            }
        };
        byte[] bytes = AttackMirrorCodec.SerializeSpawn(d);
        Assert.Equal(AttackMirrorCodec.PacketAttackSpawn, bytes[0]);
        AttackSpawnData back = AttackMirrorCodec.DeserializeSpawn(bytes);
        Assert.Equal(d.SceneHash, back.SceneHash);
        Assert.Equal(2, back.Spawns.Length);
        for (int i = 0; i < 2; i++)
        {
            AttackSpawnEntry a = d.Spawns[i], b = back.Spawns[i];
            Assert.Equal(a.Id, b.Id);
            Assert.Equal(a.PrefabKey, b.PrefabKey);
            Assert.Equal(a.X, b.X);
            Assert.Equal(a.Y, b.Y);
            Assert.Equal(a.RotCenti, b.RotCenti);
            Assert.Equal(a.Flags, b.Flags);
            Assert.Equal(a.StateHash, b.StateHash);
            Assert.Equal(a.NormTime, b.NormTime);
            Assert.Equal(a.OwnerNetId, b.OwnerNetId);
        }
    }

    [Fact]
    public void Spawn_BoundsCountAndKeyLength()
    {
        var spawns = new AttackSpawnEntry[AttackMirrorCodec.MaxSpawnsPerPacket + 5];
        for (int i = 0; i < spawns.Length; i++) spawns[i] = new AttackSpawnEntry { Id = (ushort)(i + 1), PrefabKey = new string('k', 200) };
        byte[] bytes = AttackMirrorCodec.SerializeSpawn(new AttackSpawnData { SceneHash = 1, Spawns = spawns });
        AttackSpawnData back = AttackMirrorCodec.DeserializeSpawn(bytes);
        Assert.Equal(AttackMirrorCodec.MaxSpawnsPerPacket, back.Spawns.Length);
        Assert.Equal(AttackMirrorCodec.MaxKeyLength, back.Spawns[0].PrefabKey.Length);
        Assert.True(bytes.Length < 1200);
    }

    [Fact]
    public void Update_RoundTrip_AndFullPacketFitsMtu()
    {
        var updates = new AttackUpdateEntry[AttackMirrorCodec.MaxUpdatesPerPacket + 3];
        for (int i = 0; i < updates.Length; i++)
            updates[i] = new AttackUpdateEntry { Id = (ushort)(i + 1), X = i * 1.5f, Y = -i, RotCenti = (short)(i * 100), Flags = (byte)(i % 4), StateHash = i * 31, NormTime = (byte)i };
        var d = new AttackUpdateData { SceneHash = 0x1234, Sequence = 65535, Updates = updates };
        byte[] bytes = AttackMirrorCodec.SerializeUpdate(d);
        Assert.Equal(AttackMirrorCodec.PacketAttackUpdate, bytes[0]);
        Assert.Equal(1 + 2 + 2 + 1 + AttackMirrorCodec.MaxUpdatesPerPacket * AttackMirrorCodec.UpdateEntryBytes, bytes.Length);
        Assert.True(bytes.Length < 1200);
        AttackUpdateData back = AttackMirrorCodec.DeserializeUpdate(bytes);
        Assert.Equal(d.SceneHash, back.SceneHash);
        Assert.Equal(d.Sequence, back.Sequence);
        Assert.Equal(AttackMirrorCodec.MaxUpdatesPerPacket, back.Updates.Length);
        for (int i = 0; i < back.Updates.Length; i++)
        {
            Assert.Equal(updates[i].Id, back.Updates[i].Id);
            Assert.Equal(updates[i].X, back.Updates[i].X);
            Assert.Equal(updates[i].Y, back.Updates[i].Y);
            Assert.Equal(updates[i].RotCenti, back.Updates[i].RotCenti);
            Assert.Equal(updates[i].Flags, back.Updates[i].Flags);
            Assert.Equal(updates[i].StateHash, back.Updates[i].StateHash);
            Assert.Equal(updates[i].NormTime, back.Updates[i].NormTime);
        }
    }

    [Fact]
    public void Despawn_RoundTrip_Bounded()
    {
        var ids = new ushort[AttackMirrorCodec.MaxDespawnsPerPacket + 10];
        for (int i = 0; i < ids.Length; i++) ids[i] = (ushort)(1000 + i);
        byte[] bytes = AttackMirrorCodec.SerializeDespawn(new AttackDespawnData { SceneHash = 9, Ids = ids });
        Assert.Equal(AttackMirrorCodec.PacketAttackDespawn, bytes[0]);
        AttackDespawnData back = AttackMirrorCodec.DeserializeDespawn(bytes);
        Assert.Equal((ushort)9, back.SceneHash);
        Assert.Equal(AttackMirrorCodec.MaxDespawnsPerPacket, back.Ids.Length);
        for (int i = 0; i < back.Ids.Length; i++) Assert.Equal(ids[i], back.Ids[i]);
    }

    [Fact]
    public void PacketTypes_AreAppendedAfterExisting()
    {
        Assert.True(AttackMirrorCodec.PacketAttackSpawn > BossPartsCodec.PacketBossParts);
        Assert.Equal(AttackMirrorCodec.PacketAttackSpawn + 1, AttackMirrorCodec.PacketAttackUpdate);
        Assert.Equal(AttackMirrorCodec.PacketAttackUpdate + 1, AttackMirrorCodec.PacketAttackDespawn);
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(90f, 9000)]
    [InlineData(270f, -9000)]
    [InlineData(-450f, -9000)]
    [InlineData(720f, 0)]
    [InlineData(float.NaN, 0)]
    public void RotToCenti_Normalizes(float degrees, short expected)
    {
        Assert.Equal(expected, AttackMirrorCodec.RotToCenti(degrees));
    }

    [Fact]
    public void NextId_SkipsZero()
    {
        Assert.Equal((ushort)1, AttackMirrorCodec.NextId(0));
        Assert.Equal((ushort)1, AttackMirrorCodec.NextId(65535));
        Assert.Equal((ushort)43, AttackMirrorCodec.NextId(42));
    }

    [Fact]
    public void Origin_EnemyOnly_IsEnemy()
    {
        var frames = new List<string>
        {
            "Blasphemous.CoopLocal.MultiPlayer.EnemySyncAttacks::OnPoolReuse",
            "Blasphemous.CoopLocal.MultiPlayer.PoolManager_ReuseObject_AttackMirror_Patch::Postfix",
            "::DMD<Framework.Managers.PoolManager::ReuseObject>",
            "Gameplay.GameControllers.Bosses.Quirce.Attack.BossAreaSummonAttack+<SummonAreasCoroutine>c__Iterator0::MoveNext"
        };
        Assert.Equal(AttackSpawnOrigin.Enemy, AttackSpawnOrigin.Classify(frames));
    }

    [Fact]
    public void Origin_PlayerInvolved_IsPlayer()
    {
        var frames = new List<string>
        {
            "Gameplay.GameControllers.Enemies.Framework.Damage.EnemyDamageArea::TakeDamage",
            "Gameplay.GameControllers.Penitent.Attack.PenitentSword::Attack"
        };
        Assert.Equal(AttackSpawnOrigin.Player, AttackSpawnOrigin.Classify(frames));
    }

    [Fact]
    public void Origin_ModDriven_IsMod_AndUnrelated_IsNone()
    {
        Assert.Equal(AttackSpawnOrigin.Mod, AttackSpawnOrigin.Classify(new List<string>
        {
            "Gameplay.GameControllers.Enemies.Flagellant.Flagellant::Kill",
            "Blasphemous.CoopLocal.MultiPlayer.EnemySyncClient::ApplyDeath"
        }));
        Assert.Equal(AttackSpawnOrigin.None, AttackSpawnOrigin.Classify(new List<string>
        {
            "Gameplay.GameControllers.Environment.Traps.FireTrap::Fire"
        }));
        Assert.Equal(AttackSpawnOrigin.None, AttackSpawnOrigin.Classify(null));
    }
}
