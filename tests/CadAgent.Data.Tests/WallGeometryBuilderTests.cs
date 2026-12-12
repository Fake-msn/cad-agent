using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T3：墙几何三源收敛——优先级 ExplodeCenterline &gt; NativeParams &gt; LayerConvention；
/// 多源不一致置 SourceConflict；参数缺失如实置 null/0，不猜。
/// bbox 口径固定 6 分量 [minX,minY,minZ,maxX,maxY,maxZ]（AcadRuntime.ReadBbox / 切片A spec）。</summary>
public class WallGeometryBuilderTests
{
    private const string CenterlineJson =
        "{\"kind\":\"line\",\"p1\":[0,0,0],\"p2\":[6000,0,0],\"width\":240}";

    /// <summary>默认 bbox：x∈[0,6000]、y∈[0,240] → 水平墙，中心线 y=120，厚度 240。</summary>
    private static readonly double[] DefaultBbox = { 0d, 0, 0, 6000, 240, 0 };

    private static NativeEntityParam Native(string handle, double left, double right, double height,
        bool isArc = false, double[]? bbox = null)
        => new(handle, "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string>
            {
                ["LeftWidth"] = left.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RightWidth"] = right.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Height"] = height.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["IsArc"] = isArc ? "1" : "0",
            },
            bbox ?? DefaultBbox, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体");

    private static ExplodeEvidence Explode(string handle, string? json, string rxClass = "TDbWall",
        string? layer = "A建筑-W墙体") => new(
        handle, rxClass, "ImpEntity", layer, DefaultBbox,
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
        Assert.False(s.SourceConflict);        // 两侧都是 240：不是冲突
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
            new[] { 0d, 0, 0, 6000, 200, 0 }, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体");

        var s = Assert.Single(WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(), new[] { p }, Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
        Assert.Equal(200, s.TotalWidth, 6);    // 对称墙假设：2×LeftWidth，口径写在实现注释里
        Assert.False(s.SourceConflict);
    }

    [Fact]
    public void Build_NativeTotalWidthParam_TakesPrecedenceOverSides()
    {
        // TotalWidth=250 与 Left+Right=200 不一致 → 取权威总厚 250（不与单边相加）
        var p = new NativeEntityParam("21E0A", "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string>
            {
                ["LeftWidth"] = "100", ["RightWidth"] = "100", ["TotalWidth"] = "250",
            },
            DefaultBbox, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体");

        var s = Assert.Single(WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(), new[] { p }, Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
        Assert.Equal(250, s.TotalWidth, 6);
    }

    [Fact]
    public void Build_ReadNotOk_NativeIgnored_FallsBackToLayerConvention()
    {
        var bad = new NativeEntityParam("21E03", "TDbWall", SemanticClass.Wall,
            new Dictionary<string, string>(), DefaultBbox, DateTimeOffset.UnixEpoch,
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

    // ---- I2：中心线是通用轴，非墙平行线（风管/梁/尺寸）不得冒充墙 ----

    [Fact]
    public void Build_NonWallExplodeEvidence_IsIgnored()
    {
        var duct = Explode("21E08", CenterlineJson, rxClass: "TDbDuct", layer: "A-风管");

        Assert.Empty(WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(), Array.Empty<NativeEntityParam>(),
            new[] { duct }, new SemanticOverlay()));
    }

    // ---- I5-1：同一句柄上 native 覆盖 convention ----

    [Fact]
    public void Build_NativeAndWalkedSameHandle_NativeOverridesConvention()
    {
        var walked = new[] { Walked(LineOnWallLayer(), "21E10", "A建筑-W墙体") };

        var s = Assert.Single(WallGeometryBuilder.Build(
            walked, new[] { Native("21E10", 120, 120, 3200) },
            Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));

        Assert.Equal(WallSource.NativeParams, s.Source);
        Assert.Equal(240, s.TotalWidth, 6);
        Assert.Equal(3200, s.Height);
        Assert.Equal(120, s.Y1, 6);            // 几何也来自 native bbox，而非遍历点 y=0
        Assert.Equal(120, s.Y2, 6);
    }

    // ---- I5-2：句柄去重忽略大小写 ----

    [Fact]
    public void Build_HandlesDifferingOnlyInCase_DedupeToSingleSegment()
    {
        var walked = new[]
        {
            Walked(LineOnWallLayer(), "21e00", "A建筑-W墙体"),
            Walked(LineOnWallLayer(), "21E00", "A建筑-W墙体"),
        };

        var s = Assert.Single(WallGeometryBuilder.Build(
            walked, Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), new SemanticOverlay()));
        Assert.Equal(WallSource.LayerConvention, s.Source);
    }

    // ---- I5-3：输出顺序确定（Ordinal） ----

    [Fact]
    public void Build_MultipleHandles_OrderedByOrdinal()
    {
        var walked = new[]
        {
            Walked(LineOnWallLayer(), "Z9", "A建筑-W墙体"),
            Walked(LineOnWallLayer(), "A1", "A建筑-W墙体"),
        };

        var segs = WallGeometryBuilder.Build(
            walked, Array.Empty<NativeEntityParam>(), Array.Empty<ExplodeEvidence>(), new SemanticOverlay());
        Assert.Equal(new[] { "A1", "Z9" }, segs.Select(s => s.Handle).ToArray());
    }

    // ---- I5-4 / C1：bbox 不可读、退化、非有限、4 分量一律跳过且不抛 ----

    [Fact]
    public void Build_NativeBboxNullDegenerateNonFiniteOrFourComponent_IsSkipped()
    {
        var natives = new[]
        {
            // bbox 不可读（null）
            new NativeEntityParam("21E11", "TDbWall", SemanticClass.Wall,
                new Dictionary<string, string> { ["LeftWidth"] = "120", ["RightWidth"] = "120" },
                null, DateTimeOffset.UnixEpoch, true, "A建筑-W墙体"),
            Native("21E12", 120, 120, 3000, bbox: new[] { 0d, 0, 0, 0, 0, 0 }),           // 退化（点状）
            Native("21E13", 120, 120, 3000, bbox: new[] { 0d, 0, 0, double.NaN, 240, 0 }),// 非有限
            Native("21E14", 120, 120, 3000, bbox: new[] { 0d, 0, 6000, 240 }),            // 4 分量（非生产者口径）
            Native("21E15", 120, 120, 3000, bbox: new[] { 0d, 0, 0, 6000, 240 }),         // 5 分量
        };

        var segs = WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(), natives, Array.Empty<ExplodeEvidence>(), new SemanticOverlay());
        Assert.Empty(segs);
    }

    // ---- I5-5：只有炸开证据（无 native 行）→ 来源 Explode、Height 如实 null ----

    [Fact]
    public void Build_ExplodeOnly_NoNativeRow_KeepsHeightNullAndJsonWidth()
    {
        var s = Assert.Single(WallGeometryBuilder.Build(
            Array.Empty<WalkedEntity>(), Array.Empty<NativeEntityParam>(),
            new[] { Explode("21E16", CenterlineJson) }, new SemanticOverlay()));

        Assert.Equal(WallSource.ExplodeCenterline, s.Source);
        Assert.Null(s.Height);                 // 无 native 参数行：高度不猜
        Assert.Equal(240, s.TotalWidth, 6);    // 厚度来自中心线 JSON
        Assert.Equal(6000, s.X2, 6);
        Assert.False(s.SourceConflict);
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
