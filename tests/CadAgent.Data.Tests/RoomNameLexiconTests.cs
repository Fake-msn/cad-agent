using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T2：词表并集（内置默认 + skill，Ordinal 去重）与 RoomDetector 词表参数化——
/// 内置默认逐字保留旧 13 个房名（兼容回归），skill 词表决定“商铺/电井”这类真实图名能否命中。</summary>
public class RoomNameLexiconTests : IDisposable
{
    private readonly string _path;
    public RoomNameLexiconTests() => _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("WALL"));
        var wall = doc.Layers.First(l => l.Name == "WALL");
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(6000, 0), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 4000), EndPoint = (XYZ)new XY(6000, 4000), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(0, 4000), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(6000, 0), EndPoint = (XYZ)new XY(6000, 4000), Layer = wall });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(3000, 2000), Value = "商铺", Height = 5 });
    });
    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Default_PreservesLegacyThirteenNames()
    {
        Assert.Contains("客厅", RoomNameLexicon.Default);
        Assert.Contains("卧室", RoomNameLexicon.Default);
        Assert.Contains("走廊", RoomNameLexicon.Default);
        Assert.Equal(13, RoomNameLexicon.Default.Count);
        Assert.DoesNotContain("商铺", RoomNameLexicon.Default);   // 内置默认不擅自扩，扩由院标 skill 决定
    }

    [Fact]
    public void Resolve_WithSkillNames_UnionsAndDeduplicatesOrdinal()
    {
        var pkg = new SkillPackage
        {
            Manifest = new SkillManifest("t", "1.0.0", "", "", ""),
            SourceDir = ".",
            RoomNames = new[] { "商铺", "客厅", "商铺 " },   // "商铺 " 带空格须 trim 后去重
        };
        var lex = RoomNameLexicon.Resolve(new[] { pkg });
        Assert.Contains("商铺", lex);
        Assert.Contains("客厅", lex);
        // 并集精确大小：内置 13 + trim 后的“商铺” = 14；“客厅”与“商铺 ”均不得新增条目
        Assert.Equal(14, lex.Count);
        Assert.DoesNotContain("商铺 ", lex);   // 未 trim 的原串不得残留在词表里
    }

    [Fact]
    public void Resolve_NullPackages_ReturnsDefaultOnly()
    {
        var lex = RoomNameLexicon.Resolve(null);
        Assert.Equal(RoomNameLexicon.Default.Count, lex.Count);
    }

    [Fact]
    public void Detect_WithoutSkillLexicon_DoesNotMatchShopName()
    {
        var rooms = RoomDetector.Detect(DrawingSession.Load(_path), new SemanticOverlay());
        Assert.Empty(rooms);                     // 旧行为：词表里没有“商铺”
    }

    [Fact]
    public void Detect_WithSkillLexicon_MatchesShopName()
    {
        var lex = RoomNameLexicon.Resolve(new[]
        {
            new SkillPackage
            {
                Manifest = new SkillManifest("t", "1.0.0", "", "", ""),
                SourceDir = ".",
                RoomNames = new[] { "商铺" },
            },
        });
        var rooms = RoomDetector.Detect(DrawingSession.Load(_path), new SemanticOverlay(), lex);
        var shop = Assert.Single(rooms);
        Assert.Equal("商铺", shop.Name);
        Assert.Equal(6000, shop.Width, 0);
        Assert.Equal(4000, shop.Depth, 0);
    }

    [Fact]
    public void AnnotateRooms_WithCustomLexicon_MarksShopTextAsRoom()
    {
        // 标注路径（SemanticScanner/T7 复用）同样受词表参数化支配：传 “商铺” 才标 Room
        var session = DrawingSession.Load(_path);
        var overlay = new SemanticOverlay();
        string handle = session.Doc.Entities.OfType<TextEntity>().Single(t => t.Value == "商铺").Handle.ToString();
        RoomDetector.AnnotateRooms(session, overlay, new[] { "商铺" });
        var room = overlay.Annotations.Single(a => a.TargetHandle == handle && a.Class == SemanticClass.Room);
        Assert.True(room.Confidence >= 0.6);
    }
}
