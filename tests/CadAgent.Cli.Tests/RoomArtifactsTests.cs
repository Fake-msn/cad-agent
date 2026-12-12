using CadAgent.Core;
using CadAgent.Data.Semantic;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

public class RoomArtifactsTests
{
    private static WallSegment[] Rect() => new[]
    {
        new WallSegment("w1", 0, 0, 6000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        new WallSegment("w2", 6000, 0, 6000, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
        new WallSegment("w3", 6000, 4000, 0, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
        new WallSegment("w4", 0, 4000, 0, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
    };

    private static WalkedEntity Shop(double x = 3000, double y = 2000)
        => new(new ACadSharp.Entities.TextEntity
        {
            Value = "商铺", Height = 250, InsertPoint = new CSMath.XYZ(x, y, 0),
        }, "t1", "0dt", x, y, "S0", new[] { (x, y) });

    /// <summary>把“商铺”加进词表的 skill 包：房名只来自词表（spec §7/D2），内置 13 词不含商铺。</summary>
    private static SkillPackage ShopPkg() => new()
    {
        Manifest = new SkillManifest("t", "1.0.0", "", "", ""),
        SourceDir = ".",
        RoomNames = new[] { "商铺" },
    };

    [Fact]
    public void Apply_PreservesConfirmationWhenHashUnchanged()
    {
        var o = new SemanticOverlay();
        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");
        Assert.Single(o.RoomCandidates);
        Assert.Equal("h1", o.RoomSourceHash);
        var id = o.RoomCandidates[0].Id;
        o.UpsertRoomCandidate(o.RoomCandidates[0] with
        { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });

        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");

        var after = Assert.Single(o.RoomCandidates);
        Assert.Equal(id, after.Id);
        Assert.True(after.Confirmed);
        Assert.Equal("Fake-msn", after.ConfirmedBy);
    }

    [Fact]
    public void Apply_RejectedCandidate_SurvivesRescan()
    {
        var o = new SemanticOverlay();
        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");
        o.UpsertRoomCandidate(o.RoomCandidates[0] with { Rejected = true });

        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");

        var after = Assert.Single(o.RoomCandidates);   // T8：驳回跨重扫存活，不得复活
        Assert.True(after.Rejected);
        Assert.False(after.Confirmed);
    }

    [Fact]
    public void Apply_NewShape_ResetsConfirmation()
    {
        var o = new SemanticOverlay();
        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");
        o.UpsertRoomCandidate(o.RoomCandidates[0] with
        { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });

        var bigger = Rect();
        bigger[0] = bigger[0] with { X2 = 9000 };
        bigger[1] = bigger[1] with { X1 = 9000, X2 = 9000 };
        bigger[2] = bigger[2] with { X1 = 9000 };
        CommandRouter.ApplyRoomArtifacts(o, bigger, new[] { Shop() }, new[] { ShopPkg() }, "h1");

        Assert.False(Assert.Single(o.RoomCandidates).Confirmed);
    }

    [Fact]
    public void Apply_NoWalls_AssumedCandidateAndObstaclesReplaced()
    {
        var o = new SemanticOverlay();
        o.UpsertObstacle(new ObstacleItem("old", SemanticClass.Column, "x", new[] { 0d, 0, 1, 1 },
            null, ObstacleSource.Native, "S0", true));
        CommandRouter.ApplyRoomArtifacts(o, Array.Empty<WallSegment>(), new[] { Shop() }, new[] { ShopPkg() }, "h1");

        var c = Assert.Single(o.RoomCandidates);
        Assert.True(c.Flags.HasFlag(RoomCandidateFlags.Assumed));
        Assert.Empty(o.Obstacles);          // 本轮无墙→无墙障碍；旧行不得残留
    }

    [Fact]
    public void Apply_NameNotInLexicon_NoAnchor()
    {
        var o = new SemanticOverlay();
        // 无 skill 包 → 词表只有内置 13 词，“商铺”未命中 → 不作锚点（spec §7/D2 严格白名单）。
        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, null, "h1");
        Assert.Empty(o.RoomCandidates);
        Assert.Equal("h1", o.RoomSourceHash);
    }

    [Fact]
    public void Apply_SkillRoomNames_ExtendLexicon()
    {
        var o = new SemanticOverlay();
        var pkg = new SkillPackage
        {
            Manifest = new SkillManifest("t", "1.0.0", "", "", ""),
            SourceDir = ".",
            RoomNames = new[] { "变配电站" },
        };
        var walked = new[]
        {
            new WalkedEntity(new ACadSharp.Entities.TextEntity
            {
                Value = "变配电站", Height = 250, InsertPoint = new CSMath.XYZ(100, 100, 0),
            }, "t2", "0dt", 100, 100, "S0", new[] { (100d, 100d) }),
        };
        CommandRouter.ApplyRoomArtifacts(o, Array.Empty<WallSegment>(), walked, new[] { pkg }, "h1");
        Assert.Equal("变配电站", Assert.Single(o.RoomCandidates).Name);
    }

    [Fact]
    public void MarkStale_HashChange_ClearsConfirmationsAndReturnsTrue()
    {
        var o = new SemanticOverlay();
        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");
        o.UpsertRoomCandidate(o.RoomCandidates[0] with
        { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });

        bool stale = CommandRouter.MarkStaleRooms(o, "h2");

        Assert.True(stale);
        Assert.Equal("h2", o.RoomSourceHash);
        Assert.False(o.RoomCandidates[0].Confirmed);
        Assert.Null(o.RoomCandidates[0].ConfirmedBy);
        Assert.False(CommandRouter.MarkStaleRooms(o, "h2"));   // 幂等
    }

    [Fact]
    public void MarkStale_SameHash_NoChange()
    {
        var o = new SemanticOverlay();
        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");
        o.UpsertRoomCandidate(o.RoomCandidates[0] with
        { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });
        Assert.False(CommandRouter.MarkStaleRooms(o, "h1"));
        Assert.True(o.RoomCandidates[0].Confirmed);
    }
}
