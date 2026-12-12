using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T3：墙几何三源收敛——优先级 ExplodeCenterline &gt; NativeParams &gt; LayerConvention；
/// 多源不一致置 SourceConflict；参数缺失如实置 null/0，不猜。</summary>
public class WallGeometryBuilderTests
{
    private const string CenterlineJson =
        "{\"kind\":\"line\",\"p1\":[0,0,0],\"p2\":[6000,0,0],\"width\":240}";

    private static NativeEntityParam Native(string handle, double left, double right, double height, bool isArc = false)
        => new(handle, "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string>
            {
                ["LeftWidth"] = left.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RightWidth"] = right.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Height"] = height.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["IsArc"] = isArc ? "1" : "0",
            },
            new[] { 0d, 0, 6000, 240 }, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体");

    private static ExplodeEvidence Explode(string handle, string? json) => new(
        handle, "TDbWall", "ImpEntity", "A建筑-W墙体", new[] { 0d, 0, 6000, 240 },
        true, 1, 0, Array.Empty<ExplodePrimitive>(), new Dictionary<string, string>(),
        json, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Build_ExplodeCenterline_WinsAndCarriesWidth()
    {
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E00", 120, 120, 3000) },
            new[] { Explode("21E00", CenterlineJson) },
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(WallSource.ExplodeCenterline, s.Source);
        Assert.Equal(240, s.TotalWidth, 6);
        Assert.Equal(3000, s.Height);
        Assert.False(s.IsArc);
        Assert.Equal(0, s.X1, 6); Assert.Equal(6000, s.X2, 6);
    }

    [Fact]
    public void Build_NativeOnly_DerivesAxisAlignedCenterlineFromBbox()
    {
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E01", 100, 140, 2800) },
            Array.Empty<ExplodeEvidence>(),
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(WallSource.NativeParams, s.Source);
        Assert.Equal(120, s.Y1, 6);            // bbox 高度 240 → 中心线 y=120
        Assert.Equal(120, s.Y2, 6);
        Assert.Equal(240, s.TotalWidth, 6);    // Left+Right
        Assert.Equal(2800, s.Height);
    }

    [Fact]
    public void Build_NativeMissingRightWidth_UsesSymmetricAssumptionAndNoConflict()
    {
        var p = new NativeEntityParam("21E02", "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string> { ["LeftWidth"] = "100", ["Height"] = "3000" },
            new[] { 0d, 0, 6000, 200 }, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体");

        var s = Assert.Single(WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(), new[] { p }, Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
        Assert.Equal(200, s.TotalWidth, 6);    // 对称墙假设：2×LeftWidth，口径写在实现注释里
        Assert.False(s.SourceConflict);
    }

    [Fact]
    public void Build_ReadNotOk_NativeIgnored_FallsBackToLayerConvention()
    {
        var bad = new NativeEntityParam("21E03", "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string>(), new[] { 0d, 0, 6000, 240 }, DateTimeOffset.UnixEpoch,
            ReadOk: false, "A建筑-W墙体");
        var walked = new[] { Walked(LineOnWallLayer(), "21E03", "A建筑-W墙体") };

        var s = Assert.Single(WallGeometryBuilder.Build(
            walked, new[] { bad }, Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
        Assert.Equal(WallSource.LayerConvention, s.Source);
        Assert.Equal(0, s.TotalWidth, 6);      // 未知厚度如实为 0，不用默认值冒充
        Assert.Null(s.Height);
    }

    [Fact]
    public void Build_ConflictingSources_TakesHigherPriorityAndFlagsConflict()
    {
        // 中心线宽度 240 与 native Left+Right=400 不一致 → 取 Explode 值 + SourceConflict
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E04", 200, 200, 3000) },
            new[] { Explode("21E04", CenterlineJson) },
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(240, s.TotalWidth, 6);
        Assert.True(s.SourceConflict);
    }

    [Fact]
    public void Build_MalformedCenterlineJson_FallsBackWithoutThrowing()
    {
        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(),
            new[] { Native("21E05", 120, 120, 3000) },
            new[] { Explode("21E05", "{\"kind\":\"arc\"}") },
            new SemanticOverlay());

        var s = Assert.Single(segs);
        Assert.Equal(WallSource.NativeParams, s.Source);
        Assert.False(s.SourceConflict);
    }

    [Fact]
    public void Build_OverlayWallAnnotationWithoutConventionLayer_IsIncluded()
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertAnnotation(new SemanticAnnotation("77:1", SemanticClass.Wall,
            Provenance.HumanConfirmed, 1.0, "人工确认", "S0"));
        var walked = new[] { Walked(LineOnLayer("MY-CUSTOM"), "77:1", "MY-CUSTOM") };

        var s = Assert.Single(WallGeometryBuilder.Build(
            walked, Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), overlay));
        Assert.Equal(WallSource.LayerConvention, s.Source);
        Assert.Equal("S0", s.SheetId);
    }

    [Fact]
    public void Build_NonWallAndDegenerate_AreSkipped()
    {
        var walked = new[]
        {
            Walked(LineOnWallLayer(zeroLength: true), "21E06", "A建筑-W墙体"),   // 零长段
            Walked(LineOnLayer("DIM-照明"), "21E07", "DIM-照明"),                 // 非墙类
        };
        Assert.Empty(WallGeometryBuilder.Build(
            walked, Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
    }

    // ---- helpers ----
    private static ACadSharp.Entities.Line LineOnWallLayer(bool zeroLength = false) => new()
    {
        StartPoint = new CSMath.XYZ(0, 0, 0),
        EndPoint = zeroLength ? new CSMath.XYZ(0, 0, 0) : new CSMath.XYZ(6000, 0, 0),
        Layer = new ACadSharp.Tables.Layer("A建筑-W墙体"),
    };

    private static ACadSharp.Entities.Line LineOnLayer(string name) => new()
    {
        StartPoint = new CSMath.XYZ(0, 0, 0),
        EndPoint = new CSMath.XYZ(6000, 0, 0),
        Layer = new ACadSharp.Tables.Layer(name),
    };

    private static WalkedEntity Walked(ACadSharp.Entities.Entity e, string handlePath, string canonicalLayer)
        => new(e, handlePath, canonicalLayer, 0, 0, "S0",
            new[] { (0d, 0d), (e is ACadSharp.Entities.Line l ? (l.EndPoint.X, l.EndPoint.Y) : (0d, 0d)) });
}
