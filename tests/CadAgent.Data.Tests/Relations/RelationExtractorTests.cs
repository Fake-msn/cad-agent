using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using CadAgent.Data.Relations;
using CSMath;

namespace CadAgent.Data.Tests;

public class RelationExtractorTests
{
    private static WalkedEntity W(ACadSharp.Entities.Entity e, string handle, double x, double y, string? sheet = "S0") =>
        new(e, handle, "0", x, y, sheet, Array.Empty<(double X, double Y)>());

    private static WalkedEntity WI(string handle, double x, double y, string blockName, string sheet = "S0")
    {
        var blk = new BlockRecord(blockName);
        return new WalkedEntity(new Insert(blk) { InsertPoint = (XYZ)new XY(x, y) }, handle, "0", x, y, sheet,
            Array.Empty<(double X, double Y)>());
    }

    private static SemanticOverlay Overlay(params SemanticAnnotation[] ann) => new() { Annotations = ann.ToList() };

    private static RoomCandidate Room(string id, string? name, string sheet, double area = 1.0, bool confirmed = true, bool rejected = false) =>
        new(id, name, sheet, new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 }, null, area, 0.9,
            Provenance.GeometryInference, Array.Empty<string>(), RoomCandidateFlags.None, "ph", confirmed, null, null, rejected);

    private static StoreyRecord Storey(string sheet, params int[] floors) =>
        new(sheet, "1F", floors.ToList(), FloorKind.Upper, "图名", 0.95, Provenance.LayerInference, false, false, null, null);

    private static RelationInput Input(SemanticOverlay overlay, List<WalkedEntity> walked,
        IEnumerable<RoomCandidate>? rooms = null, IEnumerable<StoreyRecord>? storeys = null,
        ArchFacts? arch = null, IReadOnlyList<RelationLabelHint>? hints = null,
        IReadOnlyList<SemanticAnnotation>? extra = null)
    {
        overlay.RoomCandidates = (rooms ?? Array.Empty<RoomCandidate>()).ToList();
        overlay.Storeys = (storeys ?? Array.Empty<StoreyRecord>()).ToList();
        return new RelationInput(overlay, walked, arch, RelationRuleLoader.LoadDefault(), "a.dwg",
            new Dictionary<string, string> { ["semantic"] = "h" }, ExtraAnnotations: extra, LabelHints: hints);
    }

    [Fact]
    public void Extract_Seed_SystemByCodePrefix_RoomInside_FloorSingle()
    {
        var walked = new List<WalkedEntity>
        {
            W(new Line(), "H1", 100, 100),
            W(new TextEntity { Value = "AL1" }, "T1", 100, 100),
            W(new TextEntity { Value = "照明配电箱" }, "T2", 150, 100),
        };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "变配电室", "S0") }, new[] { Storey("S0", 1) }));
        var c = Assert.Single(facts.Components);
        Assert.Equal("comp:S0:H1", c.FactId);
        Assert.Equal("AL1", c.Code);
        Assert.Equal("照明配电箱", c.Name);
        var sy = Assert.Single(facts.SystemEdges);
        Assert.Equal("lighting", sy.System);
        Assert.Equal("lighting/codePrefix/AL", sy.RuleId);
        Assert.Equal(0.95, sy.Confidence, 3);
        Assert.Equal(Provenance.RuleInference, sy.Provenance);
        var re = Assert.Single(facts.RoomEdges);
        Assert.Equal("R1", re.RoomId);
        Assert.True(re.RoomConfirmed);
        var fe = Assert.Single(facts.FloorEdges);
        Assert.Equal(1, fe.FloorNumber);
        Assert.Equal("floor:1", fe.FloorFactId);
        Assert.Equal(FloorKind.Upper, fe.Kind);
        Assert.Empty(facts.Residuals.NoSystem);
        Assert.Empty(facts.Residuals.NoRoom);
        Assert.Empty(facts.Residuals.NoFloor);
    }

    [Fact]
    public void Extract_MissingAnchor_NoRoom_WithWarning()
    {
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("HX", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            new List<WalkedEntity>(), new[] { Room("R1", "变配电室", "S0") }));
        var c = Assert.Single(facts.Components);
        Assert.Contains(facts.Warnings, w => w.Contains("缺坐标"));
        Assert.Contains("comp:S0:HX", facts.Residuals.NoRoom);
        Assert.Empty(facts.RoomEdges);
    }

    [Fact]
    public void Extract_NoMatch_ResidualsAllThree()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H2", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H2", SemanticClass.Equipment, Provenance.LayerInference, 0.8, "设备", "S0")), walked));
        Assert.Contains("comp:S0:H2", facts.Residuals.NoSystem);
        Assert.Contains("comp:S0:H2", facts.Residuals.NoRoom);
        Assert.Contains("comp:S0:H2", facts.Residuals.NoFloor);
    }

    [Fact]
    public void Extract_AmbiguousSystem_NotGuessed()
    {
        var walked = new List<WalkedEntity>
        {
            W(new Line(), "H1", 100, 100),
            W(new TextEntity { Value = "消防风机" }, "T1", 100, 100),
        };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Equipment, Provenance.LayerInference, 0.8, "设备", "S0")), walked));
        Assert.Empty(facts.SystemEdges);
        Assert.Contains(facts.Ambiguities, a => a.Kind == "system-ambiguous" && a.Reason.Contains("fire") && a.Reason.Contains("power"));
        Assert.Contains("comp:S0:H1", facts.Residuals.NoSystem);
    }

    [Fact]
    public void Extract_RoomOverlap_Ambiguity_AndNoRoom()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "房1", "S0"), Room("R2", "房2", "S0") }));
        Assert.Empty(facts.RoomEdges);
        Assert.Contains(facts.Ambiguities, a => a.Kind == "room-overlap");
        Assert.Contains("comp:S0:H1", facts.Residuals.NoRoom);
    }

    [Fact]
    public void Extract_SharedStorey_MultipleFloorEdges_DistinctFactIds()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, null, new[] { Storey("S0", 1, 2) }));
        Assert.Equal(new[] { "rel-floor:S0:H1:1", "rel-floor:S0:H1:2" }, facts.FloorEdges.Select(e => e.FactId));
        Assert.Equal(new[] { 1, 2 }, facts.FloorEdges.Select(e => e.FloorNumber!.Value));
    }

    [Fact]
    public void Extract_LabelHints_ApplyNameCode_Override()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Equipment, Provenance.LlmInference, 0.9, "视觉补盲", "S0")),
            walked, hints: new[] { new RelationLabelHint("BLK-X", "PF-1") }));
        // 无块名(Line 非 Insert) → hint 不作用：不猜
        Assert.Null(Assert.Single(facts.Components).Code);
    }

    [Fact]
    public void Extract_ArchInfoReconcile_MissingRoom_Warns()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var arch = new ArchFacts(Array.Empty<StoreyRecord>(), Array.Empty<FloorEvidence>(), Array.Empty<ElevationFact>(),
            Array.Empty<StoreyHeightFact>(),
            new[] { new RoomDetailFact("room:1", "别的房", 9.0, RoomFunction.Office, false, "S0", "h", null, null, "e", 0.9, Provenance.GeometryInference) },
            Array.Empty<AxisFact>(), Array.Empty<EnvelopeFact>(), Array.Empty<LegendDefFact>(), Array.Empty<LegendInstanceFact>(),
            Array.Empty<string>(), Array.Empty<string>(),
            new ArchResiduals(0, 0, Array.Empty<ArchResidualClass>()), ArchCoverage.Exploded, Array.Empty<string>());
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "变配电室", "S0") }, new[] { Storey("S0", 1) }, arch));
        Assert.Contains(facts.Warnings, w => w.Contains("变配电室") && w.Contains("对账"));
    }

    [Fact]
    public void PointInPolygon_BoundaryInclusive_AndOutside()
    {
        var sq = new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 };
        Assert.True(RelationExtractor.PointInPolygon(sq, 500, 500));
        Assert.True(RelationExtractor.PointInPolygon(sq, 0, 500));      // 边界
        Assert.True(RelationExtractor.PointInPolygon(sq, 1000, 1000));  // 顶点
        Assert.False(RelationExtractor.PointInPolygon(sq, 1001, 500));
    }

    [Fact]
    public void Extract_DuplicateAnnotations_SameTarget_TakesHighestConfidence()
    {
        // 集成缝：Overlay.Annotations ∪ ExtraAnnotations 同 (SheetId,TargetHandle) 双 annotation → 去重取最高置信。
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked,
            extra: new[] { new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LlmInference, 0.9, "视觉补盲", "S0") }));
        var c = Assert.Single(facts.Components);
        Assert.Equal("comp:S0:H1", c.FactId);
        Assert.Equal(0.9, c.Confidence, 3);
    }

    [Fact]
    public void Extract_LabelHints_OnInsert_OverrideCodeAndName()
    {
        // 集成缝：Insert 块名挂 hint 覆盖/补充文字标注推导（R-8）。
        var walked = new List<WalkedEntity> { WI("H1", 100, 100, "BLK-X") };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Equipment, Provenance.LlmInference, 0.9, "视觉补盲", "S0")),
            walked, hints: new[] { new RelationLabelHint("BLK-X", "PF-1"), new RelationLabelHint("BLK-X", "照明箱") }));
        var c = Assert.Single(facts.Components);
        Assert.Equal("PF-1", c.Code);
        Assert.Equal("照明箱", c.Name);
    }

    [Fact]
    public void Extract_ExtraAnnotationsOnly_ProducesComponentFact()
    {
        // 集成缝：Overlay.Annotations 为空、种子仅来自 ExtraAnnotations。
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(), walked,
            extra: new[] { new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LlmInference, 0.9, "视觉补盲", "S0") }));
        var c = Assert.Single(facts.Components);
        Assert.Equal("comp:S0:H1", c.FactId);
        Assert.Equal(Provenance.LlmInference, c.Provenance);
    }

    [Fact]
    public void Extract_RejectedRoomCandidate_Excluded_NoEdgeNoOverlap()
    {
        // Rejected=true 是人工裁定「非房间」：不得硬塞为 RoomEdge。
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "房1", "S0", rejected: true) }));
        Assert.Empty(facts.RoomEdges);
        Assert.DoesNotContain(facts.Ambiguities, a => a.Kind == "room-overlap");
        Assert.Contains("comp:S0:H1", facts.Residuals.NoRoom);
    }

    [Fact]
    public void Extract_RejectedPlusValidRoomCandidate_HitsValidOnly()
    {
        // Rejected 与有效候选并存：只命中有效候选，不算 room-overlap。
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "房1", "S0", rejected: true), Room("R2", "房2", "S0") }));
        var re = Assert.Single(facts.RoomEdges);
        Assert.Equal("R2", re.RoomId);
        Assert.DoesNotContain(facts.Ambiguities, a => a.Kind == "room-overlap");
        Assert.Empty(facts.Residuals.NoRoom);
    }

    [Fact]
    public void Extract_ArchInfoReconcile_SameNameDifferentSheet_NoFalseAreaMismatch()
    {
        // 对账按 Name + SheetId（SheetId 取 RoomEdge 对应 RoomCandidate）首配：跨层同名不得误报面积不一致。
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100, "S1"), W(new Line(), "H2", 100, 100, "S2") };
        var arch = new ArchFacts(Array.Empty<StoreyRecord>(), Array.Empty<FloorEvidence>(), Array.Empty<ElevationFact>(),
            Array.Empty<StoreyHeightFact>(),
            new[]
            {
                new RoomDetailFact("room:1", "配电室", 20.0, RoomFunction.ElectricalRoom, true, "S1", "h1", null, null, "e", 0.9, Provenance.GeometryInference),
                new RoomDetailFact("room:2", "配电室", 9.0, RoomFunction.ElectricalRoom, true, "S2", "h2", null, null, "e", 0.9, Provenance.GeometryInference),
            },
            Array.Empty<AxisFact>(), Array.Empty<EnvelopeFact>(), Array.Empty<LegendDefFact>(), Array.Empty<LegendInstanceFact>(),
            Array.Empty<string>(), Array.Empty<string>(),
            new ArchResiduals(0, 0, Array.Empty<ArchResidualClass>()), ArchCoverage.Exploded, Array.Empty<string>());
        var facts = RelationExtractor.Extract(Input(
            Overlay(
                new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S1"),
                new SemanticAnnotation("H2", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S2")),
            walked,
            new[] { Room("R1", "配电室", "S1", 20.0), Room("R2", "配电室", "S2", 9.0) },
            new[] { Storey("S1", 1), Storey("S2", 2) }, arch));
        Assert.DoesNotContain(facts.Warnings, w => w.Contains("面积不一致"));
        Assert.Empty(facts.Warnings);
    }

    [Fact]
    public void Extract_NoFloor_AggregatedPerSheetWarning()
    {
        // spec §5.4 披露：NoFloor 按幅面聚合一条 warning；StoreyRecord 在但 Floors 空=楼层未解析。
        var walked = new List<WalkedEntity>
        {
            W(new Line(), "H1", 100, 100, "SA"),
            W(new Line(), "H2", 200, 100, "SA"),
            W(new Line(), "H3", 100, 100, "SB"),
        };
        var facts = RelationExtractor.Extract(Input(
            Overlay(
                new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "SA"),
                new SemanticAnnotation("H2", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "SA"),
                new SemanticAnnotation("H3", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "SB")),
            walked, null, new[] { Storey("SB") }));
        Assert.Equal(2, facts.Warnings.Count);
        Assert.Contains(facts.Warnings, w => w.Contains("幅面 SA") && w.Contains("无楼层归属") && w.Contains("NoFloor 2 个构件") && w.Contains("semantic storeys"));
        Assert.Contains(facts.Warnings, w => w.Contains("幅面 SB") && w.Contains("楼层未解析") && w.Contains("NoFloor 1 个构件") && w.Contains("semantic storeys"));
        Assert.Equal(new[] { "comp:SA:H1", "comp:SA:H2", "comp:SB:H3" }, facts.Residuals.NoFloor);
    }
}
