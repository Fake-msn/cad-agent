using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T5：障碍集采集——类别白名单、来源优先级、bbox 退化 → GeometryAvailable=false
/// （反假绿关键口径：不可测 ≠ 无障碍）、按句柄去重且顺序确定。</summary>
public class ObstacleCollectorTests
{
    private static NativeEntityParam Native(string h, SemanticClass c, string obj, double[]? bbox,
        bool readOk = true, string? layer = null)
        => new(h, obj, c, new Dictionary<string, string>(), bbox, DateTimeOffset.UnixEpoch, readOk, layer);

    private static ExplodeEvidence Explode(string h, double[]? bbox) => new(
        h, "TDbEquipment", "ImpEntity", "EQUIP-箱柜", bbox, true, 1, 0,
        Array.Empty<ExplodePrimitive>(), new Dictionary<string, string>(), null, DateTimeOffset.UnixEpoch);

    private static WalkedEntity Walked(string handle, string layer,
        params (double X, double Y)[] pts)
        => new(new Line { StartPoint = (XYZ)new XY(pts[0].X, pts[0].Y), EndPoint = (XYZ)new XY(pts[^1].X, pts[^1].Y),
                Layer = new Layer(layer) },
            handle, layer, pts[0].X, pts[0].Y, "S0", pts);

    /// <summary>任意实体 + 遍历点列（WorldPoints 口径由调用方按 BlockWalker convention 给定）。</summary>
    private static WalkedEntity WalkedOf(Entity entity, string handle, string layer,
        params (double X, double Y)[] pts)
        => new(entity, handle, layer, pts.Length > 0 ? pts[0].X : 0, pts.Length > 0 ? pts[0].Y : 0,
            "S0", pts);

    private static SemanticOverlay OverlayWith(string handle, SemanticClass cls)
    {
        var o = new SemanticOverlay();
        o.UpsertAnnotation(new SemanticAnnotation(handle, cls, Provenance.HumanConfirmed, 1.0, "人工确认", "S0"));
        return o;
    }

    [Fact]
    public void Collect_NativeColumn_BboxAndKindFromObjectName()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            new[] { Native("C1", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 600, 600 }) },
            Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(SemanticClass.Column, i.Class);
        Assert.Equal("TDbColumn", i.Kind);
        Assert.Equal(ObstacleSource.Native, i.Source);
        Assert.True(i.GeometryAvailable);
        Assert.Equal(new[] { 0d, 0, 600, 600 }, i.Bbox);
    }

    [Fact]
    public void Collect_DegenerateBbox_IsObstacleWithGeometryUnavailable()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            new[] { Native("C2", SemanticClass.Column, "TDbColumn", new[] { 100d, 100, 100, 100 }) },
            Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.False(i.GeometryAvailable);      // 不可测
        Assert.Null(i.Bbox);
    }

    [Fact]
    public void Collect_ReadNotOk_DoesNotProduceNativeItem()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), OverlayWith("C3", SemanticClass.Column),
            new[] { Native("C3", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 600, 600 }, readOk: false) },
            Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(ObstacleSource.LayerConvention, i.Source);   // 退回标注来源，不冒充 native
        Assert.False(i.GeometryAvailable);
    }

    [Fact]
    public void Collect_SameHandleInNativeAndExplode_DedupesToHigherPriority()
    {
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            new[] { Native("E1", SemanticClass.Equipment, "TDbEquipment", new[] { 0d, 0, 500, 300 }) },
            new[] { Explode("E1", new[] { 10d, 10, 520, 320 }) },
            Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(ObstacleSource.Native, i.Source);
        Assert.Equal(new[] { 0d, 0, 500, 300 }, i.Bbox);
    }

    [Fact]
    public void Collect_NonObstacleClasses_Excluded()
    {
        var overlay = new SemanticOverlay();
        foreach (var (h, c) in new[]
        {
            ("A1", SemanticClass.Annotation), ("A2", SemanticClass.Auxiliary),
            ("A3", SemanticClass.Lighting), ("A4", SemanticClass.Axis),
            ("A5", SemanticClass.Room), ("A6", SemanticClass.Unknown),
        })
            overlay.UpsertAnnotation(new SemanticAnnotation(h, c, Provenance.LayerInference, 0.8, "", "S0"));

        var walked = new[]
        {
            Walked("A1", "TEL_TEXT", (0, 0), (100, 0)),
            Walked("A3", "DIM-照明", (0, 0), (100, 0)),
        };
        Assert.Empty(ObstacleCollector.Collect(walked, overlay,
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>()));
    }

    /// <summary>
    /// R16：墙的障碍几何是**墙身**——中心线 ± TotalWidth/2 的 4 角矩形，
    /// 不是零厚中心线（简报原断言 <c>Outline == [0,0,6000,0]</c> 已被裁定取代）。
    /// </summary>
    [Fact]
    public void Collect_WallsComeFromWallSegmentsWithBodyGeometry()
    {
        var walls = new[]
        {
            new WallSegment("W1", 0, 0, 6000, 0, 240, 3000, false, WallSource.ExplodeCenterline, "S0", false),
        };
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), walls);

        var i = Assert.Single(items);
        Assert.Equal(SemanticClass.Wall, i.Class);
        Assert.Equal(ObstacleSource.Explode, i.Source);
        Assert.True(i.GeometryAvailable);
        // 墙身：y=0 中心线 ± 120 → [0,-120,6000,120]
        Assert.Equal(new[] { 0d, -120, 6000, 120 }, i.Bbox);
        // 4 角轮廓（矩形，非中心线两点）
        Assert.Equal(new[] { 0d, 120, 6000, 120, 6000, -120, 0, -120 }, i.Outline);
        Assert.Equal(8, i.Outline!.Count);
    }

    /// <summary>R16 反例：厚度未知（TotalWidth&lt;=0）不得把中心线当 0 厚障碍 → 不可测但仍存在。</summary>
    [Fact]
    public void Collect_WallWithoutThickness_BboxNullAndGeometryUnavailable()
    {
        var walls = new[]
        {
            new WallSegment("W2", 0, 0, 6000, 0, 0, null, false, WallSource.LayerConvention, "S0", false),
        };
        var items = ObstacleCollector.Collect(
            Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), walls);

        var i = Assert.Single(items);
        Assert.False(i.GeometryAvailable);
        Assert.Null(i.Bbox);
        Assert.Equal(new[] { 0d, 0, 6000, 0 }, i.Outline);   // 中心线只作证据
    }

    [Fact]
    public void Collect_ConventionLayerDoor_IncludedWithWalkedOutline()
    {
        var walked = new[] { Walked("D1", "A建筑-C门窗", (0, 0), (900, 0)) };
        var items = ObstacleCollector.Collect(walked, new SemanticOverlay(),
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(SemanticClass.Door, i.Class);
        Assert.Equal(ObstacleSource.LayerConvention, i.Source);
        Assert.Equal(new[] { 0d, 0, 900, 0 }, i.Outline);
        Assert.Equal("S0", i.SheetId);
    }

    [Fact]
    public void Collect_OutputIsOrderedByHandleOrdinal()
    {
        var native = new[]
        {
            Native("Z9", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 10, 10 }),
            Native("A1", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 10, 10 }),
        };
        var items = ObstacleCollector.Collect(Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            native, Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());
        Assert.Equal(new[] { "A1", "Z9" }, items.Select(i => i.Handle));
    }

    // —— 以下两条钉住控制器裁定（简报测试未覆盖）——

    /// <summary>R15：生产者 bbox 是 6 分量 [minX,minY,minZ,maxX,maxY,maxZ]，产物必须是 4 分量。</summary>
    [Fact]
    public void Collect_ProducerSixComponentBbox_ConvertedToFourComponent()
    {
        var native = new[]
        {
            Native("C6", SemanticClass.Column, "TDbColumn", new[] { 0d, 10, 0, 600, 610, 3000 }),
        };
        var explode = new[] { Explode("E6", new[] { 0d, 10, 0, 600, 610, 3000 }) };
        var items = ObstacleCollector.Collect(Array.Empty<WalkedEntity>(), new SemanticOverlay(),
            native, explode, Array.Empty<WallSegment>());

        Assert.Equal(new[] { "C6", "E6" }, items.Select(i => i.Handle));
        Assert.Equal(new[] { 0d, 10, 600, 610 }, items[0].Bbox);   // z 分量被丢弃
        Assert.Equal(new[] { 0d, 10, 600, 610 }, items[1].Bbox);
        Assert.All(items, i => Assert.True(i.GeometryAvailable));
    }

    /// <summary>R10：句柄去重键大小写不敏感（COM 大写 / 遍历小写即同一实体），输出序仍 Ordinal。</summary>
    [Fact]
    public void Collect_HandleCaseDiffers_DedupesCaseInsensitive()
    {
        var items = ObstacleCollector.Collect(
            new[] { Walked("21e00", "A建筑-C门窗", (0, 0), (900, 0)) },
            new SemanticOverlay(),
            new[] { Native("21E00", SemanticClass.Column, "TDbColumn", new[] { 0d, 0, 600, 600 }) },
            Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(ObstacleSource.Native, i.Source);
        Assert.Equal("21E00", i.Handle);          // 胜者（native）句柄原样保留
        Assert.Equal(new[] { 0d, 0, 900, 0 }, i.Outline);   // 低优先级 outline 仍补齐
    }

    // —— 以下两条钉住 C1 / I3 裁定 ——

    /// <summary>
    /// C1：BlockWalker 对 Circle 给的 WorldPoints 是 <c>[圆心, (半径*scale, 0)]</c>，
    /// 不是轮廓点列——必须换算成整圆 bbox，而不是拍平成 [cx,cy,r,0] 的垃圾 bbox。
    /// </summary>
    [Fact]
    public void Collect_WalkedCircle_BboxFromCenterAndRadius_OutlineNull()
    {
        var circle = new Circle { Center = (XYZ)new XY(5000, 4000), Radius = 300, Layer = new Layer("A建筑-柱") };
        // WorldPoints 按 BlockWalker convention：圆心 + (世界半径, 0)
        var walked = new[] { WalkedOf(circle, "C9", "A建筑-柱", (5000, 4000), (300, 0)) };

        var items = ObstacleCollector.Collect(walked, new SemanticOverlay(),
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);
        Assert.Equal(SemanticClass.Column, i.Class);        // A建筑-柱 → 关键词 柱
        Assert.Equal(new[] { 4700d, 3700, 5300, 4300 }, i.Bbox);
        Assert.Null(i.Outline);                             // 圆心/半径不是轮廓，不得冒充 outline
        Assert.True(i.GeometryAvailable);
    }

    /// <summary>
    /// I3：文字/标注/点类实体永远不是“体”——<c>A-WALL-DIM</c> 上的文字不得靠
    /// <c>WALL</c> 关键词灌进障碍集；门窗块参照仍保留（几何缺失 → 保守不可测）。
    /// </summary>
    [Fact]
    public void Collect_LayerKeywordPath_SkipsText_KeepsInsertUnmeasurable()
    {
        var text = new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Layer = new Layer("A-WALL-DIM") };
        var insert = new Insert(new BlockRecord("DOOR")) { InsertPoint = (XYZ)new XY(0, 0), Layer = new Layer("A建筑-C门窗") };
        var walked = new[]
        {
            WalkedOf(text, "T1", "A-WALL-DIM", (0, 0)),          // 未过滤会命中 WALL → Wall
            WalkedOf(insert, "I1", "A建筑-C门窗", (0, 0)),        // 门/窗符号：保留
        };

        var items = ObstacleCollector.Collect(walked, new SemanticOverlay(),
            Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), Array.Empty<WallSegment>());

        var i = Assert.Single(items);                           // 文字被剔除，只剩 Insert
        Assert.Equal("I1", i.Handle);
        Assert.Equal(SemanticClass.Door, i.Class);
        Assert.Equal(ObstacleSource.LayerConvention, i.Source);
        Assert.False(i.GeometryAvailable);                      // 无几何证据 → 保守不可测
        Assert.Null(i.Bbox);
    }
}
