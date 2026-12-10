using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Acceptance;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Acceptance.Tests;

/// <summary>
/// Task 5：验收专用自动裁定器（spec §8.3.4/§8.3.5）。
/// 三条硬不变量：非人工 provenance（LayerInference/GeometryInference，绝不 HumanConfirmed）、
/// `acceptance-*` 审计事件（overlay-only，before==after 哈希）、任何不唯一/缺失 fail-closed
/// 且不写 overlay。审计库用临时 SqliteAuditStore，Dispose 时 ClearAllPools 后删 db/-wal/-shm。
/// </summary>
public sealed class AcceptanceAdjudicatorTests
{
    [Fact]
    public void Apply_UniqueLayerRule_WritesNonHumanProvenanceAndAcceptanceAudit()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0,0,0), EndPoint = new XYZ(10,0,0), Layer = new Layer("DIM_SYMB") });
        var session = new DrawingSession("mem", doc);
        var overlay = new SemanticOverlay();
        var scan = new ScanResult(overlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[]{"1"}, "DIM_SYMB") });
        var scenario = new GreenScenario(1, new("x.dwg", new string('A',64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new("add-text", new Dictionary<string,string>()), new(1,0,true,true,true,true));
        using var tempDb = new TempDb();
        using var audit = new SqliteAuditStore(tempDb.DbPath);
        var result = AcceptanceAdjudicator.Apply(session, overlay, scan, scenario, "run1", audit, new FakeIdentity());

        Assert.Empty(result.Errors);
        Assert.Single(result.Decisions);
        Assert.Contains(overlay.Annotations, a => a.Provenance == Provenance.LayerInference && a.Class == SemanticClass.Annotation);
        Assert.Contains(audit.ReadAll(), r => r.Entry.Kind == "acceptance-map");
    }

    [Fact]
    public void Apply_MissingOrDuplicateLayerRule_FailsClosed()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0,0,0), EndPoint = new XYZ(10,0,0), Layer = new Layer("DIM_SYMB") });
        var session = new DrawingSession("mem", doc);
        var overlay = new SemanticOverlay();
        var scan = new ScanResult(overlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[]{"1"}, "DIM_SYMB") });
        var scenario = new GreenScenario(1, new("x.dwg", new string('A',64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), Array.Empty<GreenLayerRule>(),
            new("add-text", new Dictionary<string,string>()), new(1,0,true,true,true,true));
        using var tempDb = new TempDb();
        using var audit = new SqliteAuditStore(tempDb.DbPath);
        var result = AcceptanceAdjudicator.Apply(session, overlay, scan, scenario, "run1", audit, new FakeIdentity());
        Assert.NotEmpty(result.Errors);
        Assert.Empty(overlay.Mappings);
    }

    // ---------------------------------------------------------------------------------------------
    // 细化妆备：本类 foreach 用例共享的临时审计库（Dispose：ClearAllPools → 删 db/-wal/-shm）。
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Apply_LayerRule_AuditIsOverlayOnlyWithEqualHashesAndAcceptanceEvidence()
    {
        using var fixture = new Fixture();
        var result = fixture.Apply(new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });

        Assert.Empty(result.Errors);
        var mapping = Assert.Single(fixture.Overlay.Mappings);
        Assert.Equal("DIM_SYMB", mapping.LayerName);
        Assert.Equal(SemanticClass.Annotation, mapping.Class);
        Assert.Equal("acceptance-auto:run1", mapping.ConfirmedBy);

        var annotation = Assert.Single(fixture.Overlay.Annotations);
        Assert.Equal(Provenance.LayerInference, annotation.Provenance);
        Assert.NotEqual(Provenance.HumanConfirmed, annotation.Provenance);
        Assert.Equal(1.0, annotation.Confidence);
        Assert.Equal("acceptance-auto:run1:layer:DIM_SYMB", annotation.Evidence);

        var record = Assert.Single(fixture.Audit.ReadAll());
        Assert.Equal("acceptance", record.Entry.Source);
        Assert.Equal("acceptance-map", record.Entry.Kind);
        Assert.Equal("DIM_SYMB", record.Entry.Target);
        Assert.Equal("run1", record.Entry.Session);
        Assert.Equal("acceptance-test", record.Entry.Operator);
        Assert.Equal("Draw", record.Entry.Role);
        Assert.Equal(record.Entry.BeforeHash, record.Entry.AfterHash);
        Assert.Equal(fixture.SessionHashBefore, record.Entry.BeforeHash);
        Assert.Contains("unique-deterministic", record.Entry.ParamsJson, StringComparison.Ordinal);
        Assert.Contains("Annotation", record.Entry.ParamsJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_DuplicateLayerRule_FailsClosedWithoutOverlayWrites()
    {
        using var fixture = new Fixture();
        var result = fixture.Apply(
            new[]
            {
                new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation),
                new GreenLayerRule("dim_symb", SemanticClass.Annotation),
            },
            new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });

        Assert.Contains("layer:DIM_SYMB:duplicate", result.Errors);
        Assert.Empty(fixture.Overlay.Mappings);
        Assert.Empty(fixture.Overlay.Annotations);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_UnknownClassLayerRule_FailsClosed()
    {
        using var fixture = new Fixture();
        var result = fixture.Apply(new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Unknown) },
            new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });

        Assert.Contains("layer:DIM_SYMB:class-unknown", result.Errors);
        Assert.Empty(fixture.Overlay.Mappings);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("scope")]
    [InlineData("production-writes")]
    [InlineData("layer-policy")]
    [InlineData("block-policy")]
    public void Apply_PolicyViolation_FailsClosedWithoutOverlayWrites(string mutation)
    {
        using var fixture = new Fixture();
        var policy = mutation switch
        {
            "disabled" => new GreenAutoAdjudication(false, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            "scope" => new GreenAutoAdjudication(true, "production", "unique-deterministic", "unique-deterministic", false),
            "production-writes" => new GreenAutoAdjudication(true, "isolated-copy", "unique-deterministic", "unique-deterministic", true),
            "layer-policy" => new GreenAutoAdjudication(true, "isolated-copy", "name-hint", "unique-deterministic", false),
            _ => new GreenAutoAdjudication(true, "isolated-copy", "unique-deterministic", "name-hint", false),
        };
        var result = fixture.Apply(new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") }, policy);

        Assert.NotEmpty(result.Errors);
        Assert.Empty(fixture.Overlay.Mappings);
        Assert.Empty(fixture.Overlay.Annotations);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_AutoSeed_RecordsBlockDecisionAndAcceptanceBlockAudit()
    {
        using var fixture = new Fixture(withBlock: true);
        // AutoSeed 必须与扫描器落盘的 GeometryInference 种子并存（fix round 1：缺标注即 fail-closed）。
        fixture.Overlay.UpsertAnnotation(new SemanticAnnotation(fixture.InsertHandle, SemanticClass.Annotation,
            Provenance.GeometryInference, 0.9, "block-seed"));
        var blockMatch = new BlockMatchResult(
            new[] { new BlockAutoSeed("B1", "SYM", new[] { fixture.InsertHandle }) },
            Array.Empty<BlockSuggestion>(), Array.Empty<BlockAmbiguous>(), 1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Empty(result.Errors);
        var decision = Assert.Single(result.Decisions);
        Assert.Equal("B1", decision.Target);
        Assert.Equal("block", decision.Kind);
        Assert.Equal("SYM", decision.Value);
        Assert.Equal("exact-fingerprint", decision.Rule);
        var record = Assert.Single(fixture.Audit.ReadAll());
        Assert.Equal("acceptance-map-block", record.Entry.Kind);
        Assert.Equal("B1", record.Entry.Target);
        // AutoSeed 只补决定/审计，不重写扫描器种子。
        var seed = Assert.Single(fixture.Overlay.Annotations);
        Assert.Equal(Provenance.GeometryInference, seed.Provenance);
    }

    [Fact]
    public void Apply_AutoSeedWithoutGeometryInferenceSeed_FailsClosedWithoutAuditOrDecision()
    {
        using var fixture = new Fixture(withBlock: true);
        // overlay 中无该句柄的 GeometryInference 标注 → 种子来源不可信，整体失败且零写入。
        var blockMatch = new BlockMatchResult(
            new[] { new BlockAutoSeed("B1", "SYM", new[] { fixture.InsertHandle }) },
            Array.Empty<BlockSuggestion>(), Array.Empty<BlockAmbiguous>(), 1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:B1:annotation-missing", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Overlay.Annotations);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_AutoSeedPartiallySeededHandles_FailsClosed()
    {
        using var fixture = new Fixture(withBlock: true);
        fixture.Overlay.UpsertAnnotation(new SemanticAnnotation(fixture.LineHandle, SemanticClass.Annotation,
            Provenance.GeometryInference, 0.9, "block-seed"));
        var blockMatch = new BlockMatchResult(
            new[] { new BlockAutoSeed("B1", "SYM", new[] { fixture.LineHandle, "FFFF" }) },
            Array.Empty<BlockSuggestion>(), Array.Empty<BlockAmbiguous>(), 1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:B1:annotation-missing", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_SingleCandidateSuggestionWithinNearThreshold_WritesGeometryInference()
    {
        using var fixture = new Fixture(withBlock: true);
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(),
            new[] { new BlockSuggestion("B1", 1, new[] { new BlockCandidate("SYM", 0.10, 0.70) }) },
            Array.Empty<BlockAmbiguous>(), 1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Empty(result.Errors);
        var annotation = Assert.Single(fixture.Overlay.Annotations);
        Assert.Equal(Provenance.GeometryInference, annotation.Provenance);
        Assert.NotEqual(Provenance.HumanConfirmed, annotation.Provenance);
        Assert.Equal(SemanticClass.Annotation, annotation.Class);
        Assert.Equal(0.70, annotation.Confidence);
        Assert.Equal("acceptance-auto:run1:block:B1:SYM", annotation.Evidence);

        var decision = Assert.Single(result.Decisions);
        Assert.Equal(0.10, decision.Distance);
        Assert.Equal("unique-deterministic", decision.Rule);
        var record = Assert.Single(fixture.Audit.ReadAll());
        Assert.Equal("acceptance-map-block", record.Entry.Kind);
        Assert.Equal(record.Entry.BeforeHash, record.Entry.AfterHash);
    }

    [Fact]
    public void Apply_ZeroInstanceSuggestion_RecordsSkippedDecisionWithoutAnnotations()
    {
        // 零实例块对 overlay 没有任何影响：不阻断，但保留可追溯的 0 实例审计与决定。
        using var fixture = new Fixture(withBlock: false);
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(),
            new[] { new BlockSuggestion("B1", 0, new[] { new BlockCandidate("SYM", 0.10, 0.70) }) },
            Array.Empty<BlockAmbiguous>(), 1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Empty(result.Errors);
        Assert.Empty(fixture.Overlay.Annotations);
        AdjudicationDecision decision = Assert.Single(result.Decisions);
        Assert.Equal("B1", decision.Target);
        var record = Assert.Single(fixture.Audit.ReadAll());
        Assert.Equal("acceptance-map-block", record.Entry.Kind);
        Assert.Contains("\"instances\":0", record.Entry.ParamsJson);
    }

    [Fact]
    public void Apply_ZeroInstanceMultiCandidate_SkipsBeforeCandidateChecks()
    {
        using var fixture = new Fixture(withBlock: false);
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(),
            new[]
            {
                new BlockSuggestion("B1", 0, new[]
                {
                    new BlockCandidate("SYM", 0.05, 0.80),
                    new BlockCandidate("SYM2", 0.05, 0.80),
                }),
            },
            Array.Empty<BlockAmbiguous>(), 2, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        // 零实例块无 overlay 影响，多候选不应误报；保留可追溯的跳过决定与 0 实例审计。
        Assert.Empty(result.Errors);
        Assert.Empty(fixture.Overlay.Annotations);
        AdjudicationDecision decision = Assert.Single(result.Decisions);
        Assert.Equal("block-skip", decision.Kind);
        Assert.Equal("skip-no-instances", decision.Rule);
        var record = Assert.Single(fixture.Audit.ReadAll());
        Assert.Contains("\"instances\":0", record.Entry.ParamsJson);
    }

    [Fact]
    public void Apply_ZeroLengthOnlyBlock_IsSkippedWithAudit()
    {
        using var tempDb = new TempDb();
        var doc = new CadDocument();
        var record = new BlockRecord("ZERO_LINE");
        record.Entities.Add(new Line { StartPoint = new XYZ(1, 1, 0), EndPoint = new XYZ(1, 1, 0) });
        doc.BlockRecords.Add(record);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = new Layer("DIM_SYMB") });
        var session = new DrawingSession("mem", doc);
        var overlay = new SemanticOverlay();
        var scan = new ScanResult(overlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });
        var scenario = new GreenScenario(1, new("x.dwg", new string('A', 64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new("add-text", new Dictionary<string, string>()), new(1, 0, true, true, true, true));
        var blockMatch = new BlockMatchResult(Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[] { new BlockAmbiguous("ZERO_LINE", 3, "无指纹几何", new[] { "1" }, Array.Empty<BlockHistEntry>(), null) }, 1, 0, 1, 0, 0);
        scan = new ScanResult(overlay, scan.Ambiguous, null, blockMatch);
        using var audit = new SqliteAuditStore(tempDb.DbPath);

        var result = AcceptanceAdjudicator.Apply(session, overlay, scan, scenario, "run1", audit, new FakeIdentity());

        Assert.Empty(result.Errors);
        Assert.Contains(result.Decisions, d => d.Kind == "block-skip" && d.Value == "no-valid-geometry");
        var auditRecord = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "acceptance-map-block");
        Assert.Contains("\"textEntities\":0", auditRecord.Entry.ParamsJson);
        Assert.Contains("\"zeroLengthLines\":1", auditRecord.Entry.ParamsJson);
    }

    [Fact]
    public void Apply_DegenerateLwPolylineBlock_IsSkippedWithAudit()
    {
        using var tempDb = new TempDb();
        var doc = new CadDocument();
        var record = new BlockRecord("DEGEN_LW");
        var lw = new LwPolyline();
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(1, 1)));
        record.Entities.Add(lw);
        doc.BlockRecords.Add(record);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = new Layer("DIM_SYMB") });
        var session = new DrawingSession("mem", doc);
        var overlay = new SemanticOverlay();
        var blockMatch = new BlockMatchResult(Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[] { new BlockAmbiguous("DEGEN_LW", 3, "无指纹几何", new[] { "1" }, Array.Empty<BlockHistEntry>(), null) }, 1, 0, 1, 0, 0);
        var scan = new ScanResult(overlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") }, null, blockMatch);
        var scenario = new GreenScenario(1, new("x.dwg", new string('A', 64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new("add-text", new Dictionary<string, string>()), new(1, 0, true, true, true, true));
        using var audit = new SqliteAuditStore(tempDb.DbPath);

        var result = AcceptanceAdjudicator.Apply(session, overlay, scan, scenario, "run1", audit, new FakeIdentity());

        Assert.Empty(result.Errors);
        Assert.Contains(result.Decisions, d => d.Kind == "block-skip" && d.Value == "no-valid-geometry");
    }

    [Fact]
    public void Apply_DegeneratePolyline2DBlock_AfterDxfRoundTrip_IsSkipped()
    {
        var doc = RoundTripWithBlock("DEGEN_P2D",
            new Polyline2D(new[] { new Vertex2D(new XYZ(0, 0, 0)), new Vertex2D(new XYZ(0, 0, 0)) }, true));
        AssertSkip(doc, "DEGEN_P2D", typeof(Polyline2D), 2, 1);
    }

    [Fact]
    public void Apply_DegeneratePolyline3DBlock_AfterDxfRoundTrip_IsSkipped()
    {
        var doc = RoundTripWithBlock("DEGEN_P3D", new Polyline3D(new[] { new Vertex3D(new XYZ(0, 0, 0)) }));
        AssertSkip(doc, "DEGEN_P3D", typeof(Polyline3D), 1, 1);
    }

    private static CadDocument RoundTripWithBlock(string blockName, Entity blockEntity)
    {
        var doc = new CadDocument();
        var record = new BlockRecord(blockName);
        record.Entities.Add(blockEntity);
        doc.BlockRecords.Add(record);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = new Layer("DIM_SYMB") });
        string path = Path.Combine(Path.GetTempPath(), "adj-rt-" + Guid.NewGuid().ToString("N") + ".dxf");
        DxfWriter.Write(path, doc, false);
        try
        {
            using var fs = File.OpenRead(path);
            return new DxfReader(fs).Read();
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertSkip(CadDocument doc, string blockName, Type entityType, int vertexCount, int expectedZero)
    {
        using var tempDb = new TempDb();
        var session = new DrawingSession("mem", doc);
        var overlay = new SemanticOverlay();
        var blockMatch = new BlockMatchResult(Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[] { new BlockAmbiguous(blockName, 3, "无指纹几何", new[] { "1" }, Array.Empty<BlockHistEntry>(), null) }, 1, 0, 1, 0, 0);
        var scan = new ScanResult(overlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") }, null, blockMatch);
        var scenario = new GreenScenario(1, new("x.dwg", new string('A', 64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new("add-text", new Dictionary<string, string>()), new(1, 0, true, true, true, true));
        using var audit = new SqliteAuditStore(tempDb.DbPath);

        var result = AcceptanceAdjudicator.Apply(session, overlay, scan, scenario, "run1", audit, new FakeIdentity());

        Assert.Empty(result.Errors);
        Assert.Contains(result.Decisions, d => d.Kind == "block-skip" && d.Value == "no-valid-geometry");
    }

    [Fact]
    public void Apply_MultiCandidateSuggestion_FailsClosedWithNoGeometryInference()
    {
        using var fixture = new Fixture(withBlock: true);
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(),
            new[]
            {
                new BlockSuggestion("B1", 1, new[]
                {
                    new BlockCandidate("SYM", 0.05, 0.80),
                    new BlockCandidate("SYM2", 0.05, 0.80),
                }),
            },
            Array.Empty<BlockAmbiguous>(), 2, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:B1:multi-candidate", result.Errors);
        Assert.DoesNotContain(fixture.Overlay.Annotations, a => a.Provenance == Provenance.GeometryInference);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_SuggestionBeyondNearThresholdOrEmptyCandidates_FailsClosed()
    {
        using (var fixture = new Fixture(withBlock: true))
        {
            var far = new BlockMatchResult(
                Array.Empty<BlockAutoSeed>(),
                new[] { new BlockSuggestion("B1", 1, new[] { new BlockCandidate("SYM", BlockFingerprint.NearThreshold + 0.01, 0.5) }) },
                Array.Empty<BlockAmbiguous>(), 1, 0, 1, 0, 0);
            var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: far);
            Assert.Contains("block:B1:beyond-near-threshold", result.Errors);
            Assert.DoesNotContain(fixture.Overlay.Annotations, a => a.Provenance == Provenance.GeometryInference);
        }
        using (var fixture = new Fixture(withBlock: true))
        {
            var none = new BlockMatchResult(
                Array.Empty<BlockAutoSeed>(),
                new[] { new BlockSuggestion("B1", 1, Array.Empty<BlockCandidate>()) },
                Array.Empty<BlockAmbiguous>(), 1, 0, 1, 0, 0);
            var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: none);
            Assert.Contains("block:B1:no-candidate", result.Errors);
            Assert.DoesNotContain(fixture.Overlay.Annotations, a => a.Provenance == Provenance.GeometryInference);
        }
    }

    [Fact]
    public void Apply_AmbiguousBlockMatch_FailsClosed()
    {
        using var fixture = new Fixture(withBlock: true);
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[]
            {
                new BlockAmbiguous("B1", 3, "无匹配", new[] { "1" },
                    new[] { new BlockHistEntry("Line", 1) }, null),
            },
            1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:B1:ambiguous:无匹配", result.Errors);
        Assert.Empty(fixture.Overlay.Annotations);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    // ---------------------------------------------------------------------------------------------
    // 纯文字块口径（矩阵实测缺口）：总图 A$C087F5DE4 是“总平面功能分区文字标识”块
    // （TextEntity×62，无任何几何），块级指纹天然不可得。用户确认该块不承载符号语义，
    // 故 reason=“无指纹几何” 且块定义仅注记类实体时记录 block-skip/text-only + 0 几何审计并跳过；
    // 其余“无指纹几何/预算超限”仍 fail-closed。
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Apply_TextOnlyAmbiguousBlock_RecordsSkipWithZeroGeometryAudit()
    {
        using var fixture = new Fixture();
        BlockRecord block = fixture.AddBlock("A$C087F5DE4",
            new TextEntity { InsertPoint = new XYZ(0, 0, 0), Height = 2, Value = "总平面功能分区" },
            new MText { Value = "文字标识" },
            new AttributeDefinition { Tag = "A", Value = "x", InsertPoint = new XYZ(1, 1, 0), Height = 2 });
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[]
            {
                new BlockAmbiguous(block.Name, 62, "无指纹几何", new[] { "1" },
                    new[] { new BlockHistEntry("TextEntity", 62) }, null),
            },
            1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Empty(result.Errors);
        AdjudicationDecision decision = Assert.Single(result.Decisions);
        Assert.Equal("A$C087F5DE4", decision.Target);
        Assert.Equal("block-skip", decision.Kind);
        Assert.Equal("no-valid-geometry", decision.Value);
        Assert.Equal("skip-no-valid-geometry", decision.Rule);
        Assert.Null(decision.Confidence);
        // 纯文字块不承载符号语义：不写任何标注。
        Assert.Empty(fixture.Overlay.Annotations);

        AuditRecord record = Assert.Single(fixture.Audit.ReadAll());
        Assert.Equal("acceptance-map-block", record.Entry.Kind);
        Assert.Equal("A$C087F5DE4", record.Entry.Target);
        Assert.Contains("\"geometry\":0", record.Entry.ParamsJson);
        Assert.Contains("\"skip\":\"no-valid-geometry\"", record.Entry.ParamsJson);
        Assert.Equal(record.Entry.BeforeHash, record.Entry.AfterHash);
    }

    [Fact]
    public void Apply_NoFingerprintBlockWithNonTextEntity_StillFailsClosed()
    {
        using var fixture = new Fixture();
        // 未知几何类（Face3D 不入指纹）：即便 reason=“无指纹几何”也不得按纯文字块放过。
        fixture.AddBlock("$UNKNOWNGEO", new Face3D());
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[]
            {
                new BlockAmbiguous("$UNKNOWNGEO", 5, "无指纹几何", new[] { "1" },
                    new[] { new BlockHistEntry("Face3D", 1) }, null),
            },
            1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:$UNKNOWNGEO:ambiguous:无指纹几何", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_TextOnlyReasonButHiddenGeometry_StillFailsClosed()
    {
        using var fixture = new Fixture();
        // 注记 + 几何混合块：只有“全部实体皆注记类”才可跳过，混入几何仍 fail-closed。
        fixture.AddBlock("$TEXTPLUSLINE",
            new TextEntity { InsertPoint = new XYZ(0, 0, 0), Height = 2, Value = "标注" },
            new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[]
            {
                new BlockAmbiguous("$TEXTPLUSLINE", 4, "无指纹几何", new[] { "1" },
                    new[] { new BlockHistEntry("Line", 1), new BlockHistEntry("TextEntity", 1) }, null),
            },
            1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:$TEXTPLUSLINE:ambiguous:无指纹几何", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_TextOnlyBlockButBudgetReason_StillFailsClosed()
    {
        using var fixture = new Fixture();
        fixture.AddBlock("$TEXTBUDGET",
            new TextEntity { InsertPoint = new XYZ(0, 0, 0), Height = 2, Value = "标注" });
        // reason=指纹预算超限 属安全上限拒绝计算，不得借纯文字口径跳过（reason 闸精确匹配）。
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[]
            {
                new BlockAmbiguous("$TEXTBUDGET", 4, "指纹预算超限", new[] { "1" },
                    new[] { new BlockHistEntry("TextEntity", 1) }, null),
            },
            1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:$TEXTBUDGET:ambiguous:指纹预算超限", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_TextOnlyBlockMissingDefinition_StillFailsClosed()
    {
        using var fixture = new Fixture();
        // 查不到块定义 → 无法证明“仅注记类”，必须 fail-closed（不得凭 reason 猜）。
        var blockMatch = new BlockMatchResult(
            Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
            new[]
            {
                new BlockAmbiguous("$GHOSTTEXT", 3, "无指纹几何", new[] { "1" },
                    new[] { new BlockHistEntry("TextEntity", 1) }, null),
            },
            1, 0, 1, 0, 0);
        var result = fixture.Apply(Array.Empty<GreenLayerRule>(), Array.Empty<AmbiguousLayer>(), blockMatch: blockMatch);

        Assert.Contains("block:$GHOSTTEXT:ambiguous:无指纹几何", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_HumanConfirmedHandle_IsNotOverwrittenByAcceptanceAnnotation()
    {
        using var fixture = new Fixture();
        fixture.Overlay.UpsertAnnotation(new SemanticAnnotation(fixture.LineHandle, SemanticClass.Axis, Provenance.HumanConfirmed, 1.0, "人工确认"));
        var result = fixture.Apply(new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });

        Assert.Empty(result.Errors);
        var annotation = Assert.Single(fixture.Overlay.Annotations);
        Assert.Equal(Provenance.HumanConfirmed, annotation.Provenance);
        Assert.Equal(SemanticClass.Axis, annotation.Class);
    }

    [Fact]
    public void Apply_ScanOverlayMismatch_FailsClosed()
    {
        using var fixture = new Fixture();
        var foreignOverlay = new SemanticOverlay();
        var scenario = new GreenScenario(1, new("x.dwg", new string('A', 64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new("add-text", new Dictionary<string, string>()), new(1, 0, true, true, true, true));
        var scan = new ScanResult(foreignOverlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });

        var result = AcceptanceAdjudicator.Apply(fixture.Session, fixture.Overlay, scan, scenario, "run1",
            fixture.Audit, new FakeIdentity());

        Assert.Contains("scenario:overlay-mismatch", result.Errors);
        Assert.Empty(fixture.Overlay.Mappings);
        Assert.Empty(fixture.Overlay.Annotations);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_LayerRuleWithoutEntities_FailsClosed()
    {
        using var fixture = new Fixture();
        // 歧义清单声明了一层但文档里没有该层实体 → 不得静默当作已裁定。
        var result = fixture.Apply(new[] { new GreenLayerRule("GHOST", SemanticClass.Annotation) },
            new[] { new AmbiguousLayer("GHOST", 1, new[] { "9" }, "GHOST") });

        Assert.Contains("layer:GHOST:no-entities", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Overlay.Mappings);
        Assert.Empty(fixture.Overlay.Annotations);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    [Fact]
    public void Apply_ThenRescan_KeepsMappingEffectiveWithNonHumanProvenance()
    {
        using var fixture = new Fixture();
        var applied = fixture.Apply(new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });
        Assert.Empty(applied.Errors);

        // 生产扫描器重扫同一 overlay：验收映射不得被翻成 HumanConfirmed（spec §8.3 第 5 步）。
        var rescanned = SemanticScanner.Scan(fixture.Session, fixture.Overlay);

        Assert.Same(fixture.Overlay, rescanned.Overlay);
        var annotation = Assert.Single(fixture.Overlay.Annotations,
            a => a.TargetHandle == fixture.LineHandle && a.Provenance == Provenance.LayerInference);
        Assert.Equal(SemanticClass.Annotation, annotation.Class);
        Assert.Equal(1.0, annotation.Confidence);
        Assert.Contains("acceptance-auto:run1", annotation.Evidence, StringComparison.Ordinal);
        Assert.Contains("DIM_SYMB", annotation.Evidence, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Overlay.Annotations,
            a => a.TargetHandle == fixture.LineHandle && a.Provenance == Provenance.HumanConfirmed);
        // 映射仍然生效：重扫不再把它当歧义层披露。
        Assert.DoesNotContain(rescanned.Ambiguous, a => a.LayerName == "DIM_SYMB");
        Assert.Single(fixture.Overlay.Mappings);
    }

    [Fact]
    public void Apply_LayerRule_PreservesGeometryInferenceBlockSeed()
    {
        using var fixture = new Fixture();
        fixture.Overlay.UpsertAnnotation(new SemanticAnnotation(fixture.LineHandle, SemanticClass.Annotation,
            Provenance.GeometryInference, 0.9, "block-seed"));
        var result = fixture.Apply(new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new[] { new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB") });

        Assert.Empty(result.Errors);
        // 层裁定只清 LayerInference（陈旧层推断），块指纹种子必须保留。
        Assert.Contains(fixture.Overlay.Annotations,
            a => a.TargetHandle == fixture.LineHandle && a.Provenance == Provenance.GeometryInference);
        Assert.Contains(fixture.Overlay.Annotations,
            a => a.TargetHandle == fixture.LineHandle && a.Provenance == Provenance.LayerInference);
    }

    [Fact]
    public void Apply_SecondAmbiguousLayerMissingRule_FailsClosedWithoutAnyWrites()
    {
        using var fixture = new Fixture(extraLayer: "MISC_X");
        List<SemanticAnnotation> before = fixture.Overlay.Annotations.ToList();

        // 两个歧义层：第一个有规则、第二个缺规则 → 整体失败，先写的层也必须回滚（零写入）。
        var result = fixture.Apply(new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new[]
            {
                new AmbiguousLayer("DIM_SYMB", 1, new[] { "1" }, "DIM_SYMB"),
                new AmbiguousLayer("MISC_X", 1, new[] { "2" }, "MISC_X"),
            });

        Assert.Contains("layer:MISC_X:missing", result.Errors);
        Assert.Empty(result.Decisions);
        Assert.Empty(fixture.Overlay.Mappings);
        Assert.Equal(before, fixture.Overlay.Annotations);
        Assert.Empty(fixture.Audit.ReadAll());
    }

    private sealed class FakeIdentity : IIdentityProvider
    {
        public OperatorIdentity Current { get; } = new("acceptance-test", Role.Draw);
    }

    /// <summary>
    /// 临时审计库路径 + 终态清理（db/-wal/-shm 逐个删；IO/权限失败不得掩盖用例结论）。
    /// </summary>
    private sealed class TempDb : IDisposable
    {
        private readonly string _root;

        public TempDb()
        {
            _root = Path.Combine(Path.GetTempPath(), "acceptance-adj-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            DbPath = Path.Combine(_root, "audit.db");
        }

        public string DbPath { get; }

        public void Dispose() => TempArtifacts.Delete(DbPath, _root);
    }

    /// <summary>临时文件/目录静默清理（db、-wal、-shm、根目录；两族预期失败吞掉）。</summary>
    private static class TempArtifacts
    {
        public static void Delete(string dbPath, string root)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (string path in new[] { dbPath + "-wal", dbPath + "-shm", dbPath, root })
            {
                try
                {
                    if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                    else if (File.Exists(path)) File.Delete(path);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>
    /// 单层单实体会话 + 临时审计库夹具。可选附带一个 Insert("B1") 的块实例，
    /// 与 skill 包（symbols.yaml: SYM=Annotation）供块级裁定解析符号类别。
    /// </summary>
    private sealed class Fixture : IDisposable
    {
        private readonly string _dbPath;
        private readonly string _skillDir;

        public Fixture(bool withBlock = false, string? extraLayer = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "acceptance-adj-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            _skillDir = Path.Combine(root, "skills", "pkg");
            Directory.CreateDirectory(_skillDir);
            File.WriteAllText(Path.Combine(_skillDir, "skill.yaml"), "name: test-pkg\nversion: \"1.0.0\"\n");
            Directory.CreateDirectory(Path.Combine(_skillDir, "symbols"));
            File.WriteAllText(Path.Combine(_skillDir, "symbols", "symbols.yaml"),
                "symbols:\n  - { name: SYM, file: sym.dxf, class: Annotation, description: 夹具 }\n  - { name: SYM2, file: sym2.dxf, class: Annotation, description: 夹具 }\n");

            var doc = new CadDocument();
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = new Layer("DIM_SYMB") });
            if (extraLayer is not null)
                doc.Entities.Add(new Line { StartPoint = new XYZ(0, 5, 0), EndPoint = new XYZ(10, 5, 0), Layer = new Layer(extraLayer) });
            Insert? insert = null;
            if (withBlock)
            {
                var record = new BlockRecord("B1");
                record.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
                doc.BlockRecords.Add(record);
                insert = new Insert(record) { InsertPoint = new XYZ(50, 50, 0) };
                doc.Entities.Add(insert);
            }

            Session = new DrawingSession("mem", doc);
            LineHandle = doc.Entities[0].Handle.ToString();
            InsertHandle = insert?.Handle.ToString() ?? "";
            Overlay = new SemanticOverlay();
            SessionHashBefore = Session.ComputeHash();
            _dbPath = Path.Combine(root, "audit.db");
            Audit = new SqliteAuditStore(_dbPath);
            AuditRoot = root;
        }

        public DrawingSession Session { get; }
        public string LineHandle { get; }
        public string InsertHandle { get; }
        public SemanticOverlay Overlay { get; }
        public string SessionHashBefore { get; }
        public SqliteAuditStore Audit { get; }
        public string AuditRoot { get; }

        /// <summary>追加块定义（纯文字块判定按块名查 session.Doc.BlockRecords）。</summary>
        public BlockRecord AddBlock(string name, params Entity[] entities)
        {
            var record = new BlockRecord(name);
            foreach (Entity entity in entities) record.Entities.Add(entity);
            Session.Doc.BlockRecords.Add(record);
            return record;
        }

        public AdjudicationResult Apply(IReadOnlyList<GreenLayerRule> rules, IReadOnlyList<AmbiguousLayer> ambiguous,
            GreenAutoAdjudication? policy = null, BlockMatchResult? blockMatch = null)
        {
            var scenario = new GreenScenario(1, new("x.dwg", new string('A', 64), "Green", 0),
                policy ?? new GreenAutoAdjudication(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
                new[] { _skillDir }, rules, new("add-text", new Dictionary<string, string>()), new(1, 0, true, true, true, true));
            var scan = new ScanResult(Overlay, ambiguous, null, blockMatch);
            return AcceptanceAdjudicator.Apply(Session, Overlay, scan, scenario, "run1", Audit, new FakeIdentity());
        }

        public void Dispose()
        {
            Audit.Dispose();
            TempArtifacts.Delete(_dbPath, AuditRoot);
        }
    }
}
