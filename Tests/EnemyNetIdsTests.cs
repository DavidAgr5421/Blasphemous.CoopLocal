using System.Collections.Generic;
using Blasphemous.CoopLocal.MultiPlayer;
using Xunit;

namespace Blasphemous.CoopLocal.Tests;

public class EnemyNetIdsTests
{
    private static EnemySpawnKey Key(string name, int x, int y, string sib = "0")
        => new EnemySpawnKey { Scene = "D01Z02S01", XCenti = x, YCenti = y, NamePath = name, SiblingPath = sib };

    [Fact]
    public void UniquePosition_KeepsLegacyOrdinalZeroId()
    {
        uint legacy = EnemyNetIds.Fnv1aInt(EnemyNetIds.PositionHash("D01Z02S01", 1250, -300), 0);
        uint[] ids = EnemyNetIds.AssignSpawnNetIds(new List<EnemySpawnKey> { Key("Root/Spawn", 1250, -300) });
        Assert.Equal(legacy, ids[0]);
    }

    [Fact]
    public void SharedPosition_IdsDoNotDependOnInputOrder()
    {
        var a = Key("Root/SpawnA", 100, 200, "0/1");
        var b = Key("Root/SpawnB", 100, 200, "0/2");
        var c = Key("Root/Other", 500, 200, "0/3");
        uint[] forward = EnemyNetIds.AssignSpawnNetIds(new List<EnemySpawnKey> { a, b, c });
        uint[] reversed = EnemyNetIds.AssignSpawnNetIds(new List<EnemySpawnKey> { c, b, a });
        Assert.Equal(forward[0], reversed[2]);
        Assert.Equal(forward[1], reversed[1]);
        Assert.Equal(forward[2], reversed[0]);
        Assert.NotEqual(forward[0], forward[1]);
    }

    [Fact]
    public void SharedPosition_IdenticalNames_FallBackToSiblingPath()
    {
        var a = Key("Root/Spawn", 0, 0, "0/5");
        var b = Key("Root/Spawn", 0, 0, "0/4");
        uint[] ab = EnemyNetIds.AssignSpawnNetIds(new List<EnemySpawnKey> { a, b });
        uint[] ba = EnemyNetIds.AssignSpawnNetIds(new List<EnemySpawnKey> { b, a });
        Assert.Equal(ab[0], ba[1]);
        Assert.Equal(ab[1], ba[0]);
    }

    [Fact]
    public void CloneIds_AreDeterministicDistinctAndNonZero()
    {
        uint orig = 123456789u;
        Assert.Equal(EnemyNetIds.CloneNetId(orig, 1), EnemyNetIds.CloneNetId(orig, 1));
        Assert.NotEqual(EnemyNetIds.CloneNetId(orig, 1), EnemyNetIds.CloneNetId(orig, 2));
        Assert.NotEqual(EnemyNetIds.CloneNetId(orig, 1), EnemyNetIds.CloneNetId(orig + 1, 1));
        Assert.NotEqual(0u, EnemyNetIds.CloneNetId(orig, 1));
    }

    [Fact]
    public void SpawnClone_RoundTrip()
    {
        var d = new EnemySpawnCloneData
        {
            SceneHash = 0xBEEF,
            Clones = new[]
            {
                new EnemySpawnCloneEntry { OrigNetId = 1u, CloneIndex = 1, CloneNetId = EnemyNetIds.CloneNetId(1u, 1), X = 1.5f, Y = -2.25f },
                new EnemySpawnCloneEntry { OrigNetId = 0xFFFFFFFFu, CloneIndex = 2, CloneNetId = 42u, X = -100f, Y = 3f }
            }
        };
        byte[] bytes = EnemyCloneCodec.Serialize(d);
        Assert.Equal(EnemyCloneCodec.PacketSpawnClone, bytes[0]);

        EnemySpawnCloneData back = EnemyCloneCodec.Deserialize(bytes);
        Assert.Equal((ushort)0xBEEF, back.SceneHash);
        Assert.Equal(2, back.Clones.Length);
        Assert.Equal(d.Clones[0].CloneNetId, back.Clones[0].CloneNetId);
        Assert.Equal(-2.25f, back.Clones[0].Y);
        Assert.Equal(0xFFFFFFFFu, back.Clones[1].OrigNetId);
        Assert.Equal((byte)2, back.Clones[1].CloneIndex);
        Assert.Equal(42u, back.Clones[1].CloneNetId);
    }

    [Fact]
    public void SequenceFilter_DropsOldAndDuplicates_HandlesWrapAndRestart()
    {
        var f = new SequenceFilter();
        Assert.True(f.Accept(10));
        Assert.False(f.Accept(10));
        Assert.False(f.Accept(9));
        Assert.True(f.Accept(12));
        Assert.False(f.Accept(11));

        f.Reset();
        Assert.True(f.Accept(65534));
        Assert.True(f.Accept(1)); // wrap-around
        Assert.False(f.Accept(65535));

        Assert.True(f.Accept(30000)); // far jump forward
        Assert.True(f.Accept(5));     // large backward jump = host restart, resync
    }
    [Fact]
    public void ScenePlacedIds_DoNotDependOnInputOrder_AndIgnoreSmallMoves()
    {
        var boss = Key("Arena/Boss", 1000, 200, "3/0");
        var minionA = Key("Arena/Minion", 0, 0, "3/1");
        var minionB = Key("Arena/Minion", 500, 0, "3/2");
        uint[] forward = EnemyNetIds.AssignScenePlacedNetIds(new List<EnemySpawnKey> { boss, minionA, minionB });
        uint[] reversed = EnemyNetIds.AssignScenePlacedNetIds(new List<EnemySpawnKey> { minionB, minionA, boss });
        Assert.Equal(forward[0], reversed[2]);
        Assert.Equal(forward[1], reversed[1]);
        Assert.Equal(forward[2], reversed[0]);
        Assert.NotEqual(forward[1], forward[2]);

        // The boss moved a little on one side before registration: same id.
        uint[] moved = EnemyNetIds.AssignScenePlacedNetIds(new List<EnemySpawnKey> { Key("Arena/Boss", 1003, 187, "3/0") });
        Assert.Equal(forward[0], moved[0]);
    }

    [Fact]
    public void ScenePlacedIds_IdenticalNameAndSibling_FallBackToPosition()
    {
        var a = Key("Root/Enemy", 100, 0, "0");
        var b = Key("Root/Enemy", -100, 0, "0");
        uint[] ab = EnemyNetIds.AssignScenePlacedNetIds(new List<EnemySpawnKey> { a, b });
        uint[] ba = EnemyNetIds.AssignScenePlacedNetIds(new List<EnemySpawnKey> { b, a });
        Assert.Equal(ab[0], ba[1]);
        Assert.Equal(ab[1], ba[0]);
        Assert.NotEqual(ab[0], ab[1]);
    }

    [Fact]
    public void ScenePlacedIds_NeverZeroNorDynamic_AndDifferFromSpawnIds()
    {
        var keys = new List<EnemySpawnKey>();
        for (int i = 0; i < 2000; i++) keys.Add(Key("Root/E" + i, i, -i, "0/" + i));
        uint[] ids = EnemyNetIds.AssignScenePlacedNetIds(keys);
        foreach (uint id in ids)
        {
            Assert.NotEqual(0u, id);
            Assert.False(EnemyNetIds.IsDynamicId(id));
        }
        Assert.False(EnemyNetIds.IsDynamicId(EnemyNetIds.ClampHashedId(EnemyNetIds.DynamicIdPrefix | 5u)));
        uint spawn = EnemyNetIds.AssignSpawnNetIds(new List<EnemySpawnKey> { keys[0] })[0];
        Assert.NotEqual(spawn, ids[0]);
    }

    [Fact]
    public void DynamicIds_AreInRangeAndNonZero()
    {
        Assert.True(EnemyNetIds.IsDynamicId(EnemyNetIds.DynamicNetId(1)));
        Assert.True(EnemyNetIds.IsDynamicId(EnemyNetIds.DynamicNetId(0)));
        Assert.NotEqual(EnemyNetIds.DynamicIdPrefix, EnemyNetIds.DynamicNetId(0x01000000u)); // wraps but never 0 counter
        Assert.NotEqual(EnemyNetIds.DynamicNetId(1), EnemyNetIds.DynamicNetId(2));
    }

    [Fact]
    public void PrefabKey_StripsCloneSuffixes()
    {
        Assert.Equal("BellCarrier", EnemyNetIds.PrefabKey("BellCarrier(Clone)"));
        Assert.Equal("Minion", EnemyNetIds.PrefabKey("Minion(Clone)(Clone)"));
        Assert.Equal("Plain", EnemyNetIds.PrefabKey("Plain"));
        Assert.Equal(EnemyDynamicCodec.MaxKeyLength, EnemyNetIds.PrefabKey(new string('x', 200)).Length);
    }

    [Fact]
    public void SpawnDynamic_RoundTrip()
    {
        var d = new EnemySpawnDynamicData
        {
            SceneHash = 0x1234,
            Spawns = new[]
            {
                new EnemySpawnDynamicEntry { NetId = EnemyNetIds.DynamicNetId(7), PrefabKey = "Summon", X = 3.5f, Y = -1f, FacingLeft = true, IsBoss = false, OwnerNetId = 99u },
                new EnemySpawnDynamicEntry { NetId = EnemyNetIds.DynamicNetId(8), PrefabKey = "", X = 0f, Y = 0f, FacingLeft = false, IsBoss = true, OwnerNetId = 0u }
            }
        };
        byte[] bytes = EnemyDynamicCodec.Serialize(d);
        Assert.Equal(EnemyDynamicCodec.PacketSpawnDynamic, bytes[0]);
        EnemySpawnDynamicData back = EnemyDynamicCodec.Deserialize(bytes);
        Assert.Equal((ushort)0x1234, back.SceneHash);
        Assert.Equal(2, back.Spawns.Length);
        Assert.Equal(d.Spawns[0].NetId, back.Spawns[0].NetId);
        Assert.Equal("Summon", back.Spawns[0].PrefabKey);
        Assert.Equal(3.5f, back.Spawns[0].X);
        Assert.True(back.Spawns[0].FacingLeft);
        Assert.False(back.Spawns[0].IsBoss);
        Assert.Equal(99u, back.Spawns[0].OwnerNetId);
        Assert.Equal("", back.Spawns[1].PrefabKey);
        Assert.True(back.Spawns[1].IsBoss);
        Assert.False(back.Spawns[1].FacingLeft);
    }

    [Fact]
    public void BossParts_RoundTrip_AndChangeDetection()
    {
        var d = new BossPartsData
        {
            SceneHash = 0xABCD,
            Sequence = 65535,
            NetId = 0xDEADBEEFu,
            LifeMax = 2400,
            Animators = new[]
            {
                new BossAnimatorPart { NameHash = EnemyNetIds.NameHash16("Head"), StateHash = -123456, NormTime = 200, Enabled = true },
                new BossAnimatorPart { NameHash = 7, StateHash = 0, NormTime = 0, Enabled = false }
            },
            Children = new[] { new BossChildPart { NameHash = 1, Active = true }, new BossChildPart { NameHash = 2, Active = false } },
            Renderers = new[] { new BossRendererPart { NameHash = 3, Enabled = true, FlipX = true }, new BossRendererPart { NameHash = 4, Enabled = false, FlipX = false } }
        };
        byte[] bytes = BossPartsCodec.Serialize(d);
        Assert.Equal(BossPartsCodec.PacketBossParts, bytes[0]);
        BossPartsData back = BossPartsCodec.Deserialize(bytes);
        Assert.Equal((ushort)0xABCD, back.SceneHash);
        Assert.Equal((ushort)65535, back.Sequence);
        Assert.Equal(0xDEADBEEFu, back.NetId);
        Assert.Equal((ushort)2400, back.LifeMax);
        Assert.Equal(-123456, back.Animators[0].StateHash);
        Assert.Equal((byte)200, back.Animators[0].NormTime);
        Assert.True(back.Animators[0].Enabled);
        Assert.False(back.Animators[1].Enabled);
        Assert.True(back.Children[0].Active);
        Assert.False(back.Children[1].Active);
        Assert.True(back.Renderers[0].FlipX);
        Assert.False(back.Renderers[1].Enabled);
        Assert.True(BossPartsCodec.ContentEquals(d, back));

        back.Animators[0].NormTime = 10; // time alone is not a change
        Assert.True(BossPartsCodec.ContentEquals(d, back));
        back.Children[1].Active = true;
        Assert.False(BossPartsCodec.ContentEquals(d, back));
    }

    [Fact]
    public void BossParts_IsBoundedBelowSteamUnreliableLimit()
    {
        var d = new BossPartsData
        {
            Animators = new BossAnimatorPart[100],
            Children = new BossChildPart[100],
            Renderers = new BossRendererPart[100]
        };
        byte[] bytes = BossPartsCodec.Serialize(d);
        Assert.Equal(BossPartsCodec.MaxPacketBytes, bytes.Length);
        Assert.True(bytes.Length < 1200);
        BossPartsData back = BossPartsCodec.Deserialize(bytes);
        Assert.Equal(BossPartsCodec.MaxAnimators, back.Animators.Length);
        Assert.Equal(BossPartsCodec.MaxChildren, back.Children.Length);
        Assert.Equal(BossPartsCodec.MaxRenderers, back.Renderers.Length);
    }
}
