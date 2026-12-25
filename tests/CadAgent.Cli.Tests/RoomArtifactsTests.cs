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

    // spec §6 重扫继承（人工候选保活）：既有人工候选（Provenance=HumanConfirmed）的
    // PolygonHash 不在本轮扫描清单里 → 原行不抹除。
    [Fact]
    public void ApplyRoomArtifacts_KeepsManualCandidate_WhenNotInScan()
    {
        var o = new SemanticOverlay();
        var manual = new RoomCandidate(
            Id: "room-manual-a1b2c3d4",
            Name: "人工房",
            SheetId: null,
            Polygon: new[] { 0d, 0, 1000, 0, 1000, 1000, 0, 1000 },
            InscribeRect: null,
            AreaM2: 1.0,
            Confidence: 1.0,
            Provenance: Provenance.HumanConfirmed,
            EvidenceHandles: new[] { "H1" },
            Flags: RoomCandidateFlags.Rotated,
            PolygonHash: new string('a', 64),
            Confirmed: true,
            ConfirmedBy: "Fake-msn",
            ConfirmedTs: DateTimeOffset.UnixEpoch,
            Rejected: false);
        o.UpsertRoomCandidate(manual);

        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");

        var after = Assert.Single(o.RoomCandidates, c => c.Id == "room-manual-a1b2c3d4");
        Assert.Equal(manual, after);   // 原行全字段存活（Id/Name/确认态/人工来源）
        Assert.True(after.Confirmed);
        Assert.Equal("Fake-msn", after.ConfirmedBy);
        Assert.Equal(Provenance.HumanConfirmed, after.Provenance);
        Assert.Equal("h1", o.RoomSourceHash);
    }

    // spec §4/§6：新扫描候选与既有**人工**候选同 PolygonHash → 收敛为一条，保留人工原行
    // （人工资格/Id/Name/确认态不动，不得被扫描行覆盖 Provenance 回 NativeParameter）。
    [Fact]
    public void ApplyRoomArtifacts_SameGeometryManualScan_KeepsManualAuthoritative()
    {
        var o = new SemanticOverlay();
        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");
        var scanned = Assert.Single(o.RoomCandidates);
        var manual = scanned with
        {
            Id = "room-manual-" + scanned.PolygonHash[..8],
            Name = "人工房",
            Provenance = Provenance.HumanConfirmed,
            Confirmed = true,
            ConfirmedBy = "Fake-msn",
            ConfirmedTs = DateTimeOffset.UnixEpoch,
        };
        o.RoomCandidates.Clear();
        o.UpsertRoomCandidate(manual);

        CommandRouter.ApplyRoomArtifacts(o, Rect(), new[] { Shop() }, new[] { ShopPkg() }, "h1");

        var after = Assert.Single(o.RoomCandidates);   // 同几何只一条
        Assert.Equal(manual.Id, after.Id);
        Assert.StartsWith("room-manual-", after.Id);
        Assert.Equal(Provenance.HumanConfirmed, after.Provenance);
        Assert.Equal("人工房", after.Name);
        Assert.True(after.Confirmed);
    }

    // R27（PR#44 合并前修复波）：孤儿 MarkStaleRooms 及其两测试已删除——图纸哈希失效的
    // 唯一机制是 RoomConfirmationService.IsStale（确认闸①/列表徽标），重扫保留在
    // ApplyRoomArtifacts（Id+PolygonHash）；删除前两条用例（MarkStale_HashChange/SameHash）
    // 的行为已由 RoomConfirmCliTests.ConfirmRoom_StaleDrawing_RefusesAndMarksStale 与
    // RoomConfirmationServiceTests 覆盖。
}
