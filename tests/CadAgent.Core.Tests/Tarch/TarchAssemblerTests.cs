// TarchAssembler 组装层移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：钉死组装层语义——类判别（含 R-4 SPACE/ROOM→Space 扩展）、上标记法归一、
// 前字边界防误报、label 拼装（图名胜过比例）、代际路由（内联代首字符串不作几何边界）、
// TCH_MULTILEADER 多行 join "\n"、TCH_DIMENSION2 纸面 3.0mm×对象自身比例、
// decode_text_height 稀疏默认（350.0 vs 3.5）、管线折线组装（顶点序验证）与
// experimental_heuristic→上游告警字面量映射。

using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TarchAssemblerTests
{
    // ---------- 测试负载助手（镜像 Rust tests 的 TestBitWriter 扩充块） ----------

    private static void AppendTarchStringStream(TchTestBitWriter w, params string[] strings)
    {
        var stream = new TchTestBitWriter();
        foreach (string s in strings)
        {
            stream.Utf16Str(s);
        }
        long sizeBits = stream.BitPosition;
        byte[] streamBytes = stream.ToArray();
        for (int bit = 0; bit < sizeBits; bit++)
        {
            w.Bit((streamBytes[bit / 8] & (0x80 >> (bit % 8))) != 0);
        }
        w.U16Le((ushort)sizeBits);
        w.Bit(true); // 哨兵
    }

    private static void RawDouble(TchTestBitWriter w, double v) => w.RawDouble(v);

    /// <summary>2007+ raw-family multileader 负载（镜像 Rust multileader_payload）。</summary>
    private static byte[] MultileaderPayload(double[][] run, double[] anchor, double paperHeight, params string[] stream)
    {
        var w = new TchTestBitWriter();
        w.Bits(0, 32);
        foreach (double[] p in run)
        {
            RawDouble(w, p[1]); // y 在前
            RawDouble(w, p[0]);
        }
        w.Bits(0, 40);
        RawDouble(w, anchor[0]);
        RawDouble(w, anchor[1]);
        w.BitDouble(paperHeight);
        w.Bits(0, 40);
        AppendTarchStringStream(w, stream.Length == 0 ? new[] { "LEADER NOTE" } : stream);
        return w.ToArray();
    }

    /// <summary>2007+ 尾部流 TCH_DIMENSION2 负载（镜像 Rust dimension2_stream_payload）。</summary>
    private static byte[] Dimension2StreamPayload(
        double? scale, double[] anchor, double direction, double f5, double[] segments, params string[] stream)
    {
        var w = new TchTestBitWriter();
        for (int i = 0; i < 255; i++)
        {
            w.Bit(true); // 全 1 前缀：窗口内严格读全落选择子 11
        }
        if (scale is double s)
        {
            w.BitDouble(s);
            w.Bits(0x8024_1501, 32);
        }
        w.BitDouble(anchor[0]);
        w.BitDouble(anchor[1]);
        w.BitDouble(0.0);
        w.BitDouble(direction);
        w.BitDouble(f5);
        w.BitLong8((byte)segments.Length);
        foreach (double seg in segments)
        {
            w.BitDouble(seg);
        }
        w.Bits(0, 12);
        AppendTarchStringStream(w, stream.Length == 0 ? Dim2Markers() : stream);
        return w.ToArray();
    }

    private static string[] Dim2Markers() => new[] { "TDBXDATAMAP_BLOCK_BEGIN_", "TDBXDATAMAP_BLOCK_END_" };

    private static string[] Dim2Stream(params string[] tail) => Dim2Markers().Concat(tail).ToArray();

    /// <summary>前 2007 固定位 TCH_DIMENSION2 负载（镜像 Rust dimension2_inline_payload）。</summary>
    private static void Dimension2InlinePayload(TchTestBitWriter w)
    {
        w.PadTo(153);
        w.BitDouble(-2081.5);
        w.PadTo(300);
        w.BitDouble(3429112.10);
        w.PadTo(366);
        w.BitDouble(175455.24);
        w.PadTo(434);
        w.BitDouble(Math.PI / 2);
        w.PadTo(576);
        foreach (double seg in new[] { 1350.0, 2900.0, 1189.74 })
        {
            w.BitDouble(seg);
        }
        w.Bits(0b10, 2);
        w.Bits(0b10, 2);
    }

    // ---------- brief 测试钉 ----------

    [Fact]
    public void Label_Normalization()
    {
        // Rust test_tarch_superscript_label_normalization：上标记法 m^U2^U→m²。
        Assert.Equal("413.07m²", TarchAssembler.NormalizeTarchLabelText("413.07m^U2^U"));
    }

    [Theory]
    [InlineData("TCH_WALL", TarchEntityKind.Wall)]
    [InlineData("TCH_OPENING", TarchEntityKind.Opening)]
    [InlineData("TCH_DOOR", TarchEntityKind.Opening)]
    [InlineData("TCH_WINDOW", TarchEntityKind.Opening)]
    [InlineData("TCH_COLUMN", TarchEntityKind.Column)]
    [InlineData("TCH_AXIS", TarchEntityKind.Axis)]
    [InlineData("TCH_ELEVATION", TarchEntityKind.Elevation)]
    [InlineData("TCH_DIMENSION2", TarchEntityKind.Dimension)]
    [InlineData("TCH_TEXT", TarchEntityKind.Text)]
    [InlineData("TCH_MTEXT", TarchEntityKind.Text)]
    [InlineData("TCH_MULTILEADER", TarchEntityKind.Text)]
    [InlineData("TCH_DRAWINGNAME", TarchEntityKind.Text)]
    [InlineData("TCH_SPACE", TarchEntityKind.Space)]
    [InlineData("TCH_ROOM", TarchEntityKind.Space)]
    [InlineData("TCH_EQUIPMENT", TarchEntityKind.Equipment)]
    [InlineData("TCH_PIPE", TarchEntityKind.Pipe)]
    [InlineData("TCH_PIPEFITTING", TarchEntityKind.PipeFitting)]
    [InlineData("TCH_PIPEVALVE", TarchEntityKind.PipeFitting)]
    [InlineData("TCH_COORDINATE", TarchEntityKind.Dimension)]
    [InlineData("TCH_GRID", TarchEntityKind.Axis)]
    [InlineData("TCH_LEVELMARK", TarchEntityKind.Elevation)]
    [InlineData("TCH_NORTHTHUMB", TarchEntityKind.Symbol)]
    [InlineData("TCH_DRAWINGINDEX", TarchEntityKind.Symbol)]
    [InlineData("TCH_INDEXPOINTER", TarchEntityKind.Symbol)]
    [InlineData("TCH_ARROW", TarchEntityKind.Symbol)]
    [InlineData("TCH_SOMETHING", TarchEntityKind.Other)]
    [InlineData("TDbWall", TarchEntityKind.Wall)]
    public void Classify_Maps(string name, TarchEntityKind expected)
    {
        Assert.Equal(expected, TarchAssembler.ClassifyTarchClass(name));
    }

    [Theory]
    [InlineData("LINE")]
    [InlineData("AcDbText")]
    [InlineData("PITCH_CIRCLE")]
    [InlineData("INSERT")]
    public void Classify_NonTarch_ReturnsNull(string name)
    {
        Assert.Null(TarchAssembler.ClassifyTarchClass(name));
    }

    [Fact]
    public void HeaderMarker_Boundary()
    {
        // Rust scan_tarch_header_markers + has_bounded_ascii_marker：前字边界，
        // PITCH_CIRCLE 的内嵌 TCH_ 不误判。
        Assert.Equal(new[] { "TCH_" }, TarchAssembler.ScanTarchHeaderMarkers(Encoding.ASCII.GetBytes("TCH_WALL")));
        Assert.Empty(TarchAssembler.ScanTarchHeaderMarkers(Encoding.ASCII.GetBytes("PITCH_CIRCLE")));
    }

    [Fact]
    public void HeaderMarker_AllNeedles_And_MidBufferBoundary()
    {
        byte[] buf = Encoding.ASCII.GetBytes("xTCH_ TArch TDbSym TIANZHENG");
        // xTCH_：前字 x 为字母数字 → TCH_ 不命中；其余三个带空格边界命中。
        Assert.Equal(new[] { "TArch", "TDbSym", "TIANZHENG" }, TarchAssembler.ScanTarchHeaderMarkers(buf));
    }

    [Fact]
    public void ChooseLabel_TitleOverScale()
    {
        // Rust test_binary_label_prefers_title_over_scale：图名胜过比例。
        Assert.Equal("总平面图", TarchAssembler.ChooseBinaryLabel(
            TarchEntityKind.Text, new[] { "总平面图", "1:250" }));
    }

    [Fact]
    public void ChooseLabel_Elevation_PrefersDigitText()
    {
        Assert.Equal("±0.000", TarchAssembler.ChooseBinaryLabel(
            TarchEntityKind.Elevation, new[] { "标高", "±0.000" }));
        Assert.Equal("first", TarchAssembler.ChooseBinaryLabel(
            TarchEntityKind.Elevation, new[] { "first", "second" }));
        Assert.Null(TarchAssembler.ChooseBinaryLabel(TarchEntityKind.Wall, new[] { "x" }));
    }

    [Fact]
    public void IsTarchClassName_MatchesPrefixesAndSubstrings()
    {
        Assert.True(TarchAssembler.IsTarchClassName("TCH_WALL"));
        Assert.True(TarchAssembler.IsTarchClassName("TDbWall"));
        Assert.True(TarchAssembler.IsTarchClassName("TARCH_ANY"));
        Assert.True(TarchAssembler.IsTarchClassName("XTIANZHENG_MARK"));
        Assert.False(TarchAssembler.IsTarchClassName("LINE"));
        Assert.False(TarchAssembler.IsTarchClassName("AcDbText"));
        Assert.False(TarchAssembler.IsTarchClassName("PITCH_CIRCLE"));
    }

    // ---------- 移植区域测试（镜像 Rust tests::tests） ----------

    [Fact]
    public void SparseTextHeight_UsesEntityModeAnnotationDefault()
    {
        // Rust test_sparse_text_height_uses_entity_mode_annotation_default：
        // 无标注比例可解时，纸面代（mode 1）按 1.0、模型/块代（0/2）按 1:100 稀疏默认。
        var w = new TchTestBitWriter();
        w.Bits(0, 32);
        long pointStart = w.BitPosition;
        w.BitDouble(12345.25);
        w.BitDouble(6789.5);
        w.BitDouble(0.0);
        long pointEnd = w.BitPosition;
        w.BitDouble(3.5);
        var point = new TchPoint(12345.25, 6789.5, 0.0, pointStart, pointEnd, "xyz");

        foreach ((byte? mode, double expected) in new (byte?, double)[]
        {
            (0, 350.0), (2, 350.0), (1, 3.5),
        })
        {
            Assert.Equal(expected, TarchAssembler.DecodeTextHeight(w.ToArray(), "TCH_TEXT", mode, point, null));
        }
    }

    [Fact]
    public void MultileaderAnchorCheck_IsScaleInvariant()
    {
        // Rust test_multileader_anchor_check_is_scale_invariant：落点/可达双条款随字高缩放。
        double[] anchor = { 520.0, 310.0 };
        double[][] landed = { new[] { 505.0, 298.0 }, new[] { 514.0, 307.0 }, new[] { 521.0, 310.0 } };
        double[][] detached = { new[] { 505.0, 298.0 }, new[] { 514.0, 307.0 }, new[] { 516.0, 309.0 } };
        double[][] overreach = { new[] { 505.0, 298.0 }, new[] { 920.0, 310.0 }, new[] { 521.0, 310.0 } };
        foreach (double k in new[] { 1e-3, 1.0, 1e3 })
        {
            List<(double X, double Y)> Scale(double[][] pts)
                => pts.Select(p => (p[0] * k, p[1] * k)).ToList();
            var a = ((double X, double Y)?)((anchor[0] * k, anchor[1] * k));
            double? h = 3.0 * k;
            Assert.True(TarchAssembler.MultileaderLeaderIsAnchored(Scale(landed), a, h), $"k={k}");
            Assert.False(TarchAssembler.MultileaderLeaderIsAnchored(Scale(detached), a, h), $"k={k}");
            Assert.False(TarchAssembler.MultileaderLeaderIsAnchored(Scale(overreach), a, h), $"k={k}");
            Assert.False(TarchAssembler.MultileaderLeaderIsAnchored(Scale(landed), a, null), $"k={k}");
            Assert.False(TarchAssembler.MultileaderLeaderIsAnchored(Scale(landed), null, h), $"k={k}");
        }
    }

    private static readonly double[] MlAnchor = { 52000.0, 31000.0 };

    private static TarchDecodedFields DecodeMultileader(byte[] raw)
        => TarchAssembler.DecodeBinaryTarchFields("TCH_MULTILEADER", raw, 2, 100.0)!;

    [Fact]
    public void Multileader_AnchoredLeaderSurvives()
    {
        // Rust test_multileader_anchored_leader_survives：3.0 纸面 × DIMSCALE 100 = 300。
        double[][] run = { new[] { 50500.0, 29800.0 }, new[] { 51400.0, 30700.0 }, new[] { 52100.0, 31000.0 } };
        var dec = DecodeMultileader(MultileaderPayload(run, MlAnchor, 3.0));
        Assert.Equal((MlAnchor[0], MlAnchor[1]), dec.Center);
        Assert.Equal(300.0, dec.Height);
        Assert.Equal(run.Select(p => (p[0], p[1])), dec.Points);
        Assert.Equal((run[0][0], run[0][1]), dec.Start);
        Assert.Equal((run[2][0], run[2][1]), dec.End);
    }

    [Fact]
    public void Multileader_RejectsTransposedOutlierRun()
    {
        // Rust test_multileader_rejects_transposed_outlier_run：转置读出的串不作引线。
        double[] anchor = { 610000.0, 2450000.0 };
        double[][] run = { new[] { 2450001.3, 609999.2 }, new[] { 2450000.6, 610000.4 } };
        var dec = DecodeMultileader(MultileaderPayload(run, anchor, 3.0));
        Assert.Equal((anchor[0], anchor[1]), dec.Center);
        Assert.Empty(dec.Points);
        Assert.Null(dec.Start);
        Assert.Null(dec.End);
    }

    [Fact]
    public void Multileader_RejectsEquidistantRunAwayFromAnchor()
    {
        // Rust test_multileader_rejects_equidistant_run_away_from_anchor：等距格式串无落点。
        var run = Enumerable.Range(0, 8)
            .Select(i => new[] { 30000.0 + 7.5 * i, 51000.0 + 11.25 * i })
            .ToArray();
        var dec = DecodeMultileader(MultileaderPayload(run, MlAnchor, 3.0));
        Assert.Equal((MlAnchor[0], MlAnchor[1]), dec.Center);
        Assert.Empty(dec.Points);
        Assert.Null(dec.Start);
    }

    [Fact]
    public void Multileader_RejectsAnchoredRunWithOutlierVertex()
    {
        // Rust test_multileader_rejects_anchored_run_with_outlier_vertex：尾落点不背书离群顶点。
        double[][] run = { new[] { 5_200_000.0, 31000.0 }, new[] { 51400.0, 30700.0 }, new[] { 52050.0, 31000.0 } };
        var dec = DecodeMultileader(MultileaderPayload(run, MlAnchor, 3.0));
        Assert.Equal((MlAnchor[0], MlAnchor[1]), dec.Center);
        Assert.Equal(300.0, dec.Height);
        Assert.Empty(dec.Points);
        Assert.Null(dec.Start);
    }

    [Fact]
    public void Multileader_WithoutTextHeightEmitsNoLeader()
    {
        // Rust test_multileader_without_text_height_emits_no_leader：无字高即无判据，宁缺毋滥。
        double[][] run = { new[] { 51400.0, 30700.0 }, new[] { 52000.0, 31000.0 } };
        var dec = DecodeMultileader(MultileaderPayload(run, MlAnchor, 0.0));
        Assert.Null(dec.Height);
        Assert.Empty(dec.Points);
        Assert.Null(dec.Start);
    }

    [Fact]
    public void Multileader_MultiLineLabel_JoinsWithNewline()
    {
        // decode_binary_tarch_fields：TCH_MULTILEADER 多行引注全保留 join "\n"。
        double[][] run = { new[] { 51400.0, 30700.0 }, new[] { 52000.0, 31000.0 } };
        var dec = DecodeMultileader(MultileaderPayload(run, MlAnchor, 3.0, "测试AB", "测试CD"));
        Assert.Equal("测试AB\n测试CD", dec.Label);
    }

    [Fact]
    public void BinaryTextEntity_DecodesFields()
    {
        // Rust test_binary_bitpacked_text_entity_decode：位置/字高/属性全链。
        var w = new TchTestBitWriter();
        w.Bits(0, 32);
        w.BitDouble(100.0);
        w.Bits(0, 20);
        w.BitDouble(12345.25);
        w.BitDouble(6789.5);
        w.BitDouble(0.0);
        w.BitDouble(3.5);
        AppendTarchStringStream(w, "TDBXDATAMAP_BLOCK_BEGIN_", "PIPE_SYSTEM_NAME", "消防", "TDBXDATAMAP_BLOCK_END_", "测试AB");
        var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_TEXT", w.ToArray(), null, 1.0)!;
        Assert.Equal(TarchEntityKind.Text, dec.Kind);
        Assert.Equal("测试AB", dec.Label);
        Assert.Equal((12345.25, 6789.5), dec.Center);
        Assert.Equal(350.0, dec.Height);
        Assert.Equal("消防", dec.Properties["PIPE_SYSTEM_NAME"]);
    }

    [Fact]
    public void Decode_ProjectsRecord_WithHeuristicWarning()
    {
        // 组装层记录投影 + experimental_heuristic → 上游告警字面量。
        var w = new TchTestBitWriter();
        w.Bits(0, 32);
        w.BitDouble(100.0);
        w.Bits(0, 20);
        w.BitDouble(12345.25);
        w.BitDouble(6789.5);
        w.BitDouble(0.0);
        w.BitDouble(3.5);
        AppendTarchStringStream(w, "TDBXDATAMAP_BLOCK_BEGIN_", "PIPE_SYSTEM_NAME", "消防", "TDBXDATAMAP_BLOCK_END_", "测试AB");
        byte[] raw = w.ToArray();

        TarchDecodedRecord rec = TarchAssembler.Decode("1F", "TCH_TEXT", "TEXT", raw)!;
        Assert.Equal("1F", rec.Handle);
        Assert.Equal("TCH_TEXT", rec.DxfClass);
        Assert.Equal(TarchEntityKind.Text, rec.Kind);
        Assert.Equal("TEXT", rec.Layer);
        Assert.Equal("测试AB", rec.Label);
        Assert.Equal(new[] { "测试AB" }, rec.TextItems);
        Assert.Equal("消防", rec.Properties["PIPE_SYSTEM_NAME"]);
        Assert.Equal("stream", rec.Generation);
        Assert.Equal(raw.Length, rec.RawBytesLen);
        Assert.Equal(new[] { "position recovery uses reverse-engineered scan heuristics" }, rec.Warnings);
        Assert.Contains(rec.PointTriples,
            t => Math.Abs(t.Values[0] - 12345.25) < 1e-6 && Math.Abs(t.Values[1] - 6789.5) < 1e-6);
    }

    [Theory]
    [InlineData("LINE")]
    [InlineData("AcDbText")]
    public void Decode_NonTarchClass_ReturnsNull(string dxfClass)
    {
        Assert.Null(TarchAssembler.Decode("1", dxfClass, null, new byte[] { 1, 2, 3, 4 }));
    }

    [Fact]
    public void Decode_SpaceAndRoom_KindSpace()
    {
        // R-4 扩展：TCH_SPACE/TCH_ROOM→Space（上游 classify 会落 Other）。
        byte[] raw = MultileaderPayload(
            new[] { new[] { 51400.0, 30700.0 }, new[] { 52000.0, 31000.0 } }, MlAnchor, 3.0, "测试AB");
        Assert.Equal(TarchEntityKind.Space, TarchAssembler.Decode("2", "TCH_SPACE", null, raw)!.Kind);
        Assert.Equal(TarchEntityKind.Space, TarchAssembler.Decode("3", "TCH_ROOM", null, raw)!.Kind);
    }

    [Fact]
    public void Pipe_VertexAssembly_RejectsArtifacts()
    {
        // Rust test_binary_pipe_vertex_extraction_rejects_artifacts：折线顶点序验证——
        // 保留位序、拒重叠工件与孤立标签锚点。
        var w = new TchTestBitWriter();
        w.Bits(0, 32);
        w.BitDouble(1000.0); w.BitDouble(2000.0); w.BitDouble(0.0); w.Bits(0, 40);
        w.BitDouble(1000.0); w.BitDouble(5000.0); w.BitDouble(0.0); w.Bits(0, 40);
        // 重叠工件：候选 X = 顶点 A 的 Y（换序签名）
        w.BitDouble(2000.0); w.BitDouble(999.0); w.BitDouble(0.0); w.Bits(0, 40);
        w.BitDouble(3000.0); w.BitDouble(5000.0); w.BitDouble(0.0); w.Bits(0, 40);
        // 尾随孤立标签锚点，非网络顶点
        w.BitDouble(1500.0); w.BitDouble(4500.0); w.BitDouble(0.0);
        AppendTarchStringStream(w, "TDBXDATAMAP_BLOCK_BEGIN_", "PIPE_SYSTEM_NAME", "喷淋", "TDBXDATAMAP_BLOCK_END_");

        var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_PIPE", w.ToArray(), null, 1.0)!;
        Assert.Equal(TarchEntityKind.Pipe, dec.Kind);
        Assert.Equal(new[] { (1000.0, 2000.0), (1000.0, 5000.0), (3000.0, 5000.0) }, dec.Points);
        Assert.Equal((1000.0, 2000.0), dec.Start);
        Assert.Equal((3000.0, 5000.0), dec.End);
    }

    [Fact]
    public void Pipe_OuterDiameterScan_FindsStandardSeries()
    {
        // decode_binary_tarch_fields 管线属性段：raw 外径/壁厚字段对（间隔 86 bit、
        // 流前 850..=1150 bit 窗），标准系列命中。
        var w = new TchTestBitWriter();
        w.PadTo(179);
        w.RawDouble(48.3);
        w.PadTo(265);
        w.RawDouble(3.5);
        w.PadTo(1100);
        AppendTarchStringStream(w, "TDBXDATAMAP_BLOCK_BEGIN_", "PIPE_SYSTEM_NAME", "喷淋", "TDBXDATAMAP_BLOCK_END_");

        var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_PIPE", w.ToArray(), null, 1.0)!;
        Assert.Equal("48.3", dec.Properties["PIPE_OUTER_DN"]);
        Assert.Equal("3.5", dec.Properties["PIPE_THICK"]);
    }

    [Fact]
    public void Dimension2_Stream_ScaleResolved_UsesObjectOwnScale()
    {
        // Rust test_dimension2_stream_entity_scale_resolved：标注字高=纸面 3.0mm×对象
        // 自身比例（50→150），偏移=纸面×比例（6.0×50→300），非宿主 DIMSCALE。
        byte[] raw = Dimension2StreamPayload(
            50.0, new[] { 41250.5, 18730.25 }, Math.PI / 6, 6.0, new[] { 1200.0, 2400.0 });
        var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_DIMENSION2", raw, null, 100.0)!;
        Assert.Equal("tch_binary_stream_dimension2", dec.DecodedFrom);
        Assert.Equal((41250.5, 18730.25), dec.Start);
        Assert.Equal((41250.5, 18730.25), dec.Center);
        Assert.Equal(Math.PI / 6, dec.DirectionRad!.Value, 9);
        Assert.Equal(300.0, dec.DimlineOffset);
        Assert.Equal(150.0, dec.Height);
        Assert.Equal(new[] { 1200.0, 2400.0 }, dec.Measurements);
        Assert.Equal(50.0, dec.ObjectScale);
        Assert.Equal(Dimension2ScaleSource.Raw, dec.ObjectScaleSource);
        Assert.Null(dec.DimlineOffsetUnavailableReason);
        Assert.Null(dec.DimensionRunUnavailableReason);
    }

    [Fact]
    public void Dimension2_Stream_ScaleUnresolved_Degrades()
    {
        // Rust test_dimension2_stream_entity_scale_unresolved_degrades：无对象比例→
        // 偏移/字高同无，失败原因进 typed 字段（记录层逐字进 Warnings）。
        byte[] raw = Dimension2StreamPayload(
            null, new[] { 41250.5, 18730.25 }, Math.PI / 6, 6.0, new[] { 1200.0, 2400.0 });
        var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_DIMENSION2", raw, null, 100.0)!;
        Assert.Equal("tch_binary_stream_dimension2", dec.DecodedFrom);
        Assert.Null(dec.DimlineOffset);
        Assert.Null(dec.Height);
        Assert.Null(dec.ObjectScale);
        Assert.Equal("object_scale_unresolved", dec.DimlineOffsetUnavailableReason);
        Assert.Null(dec.DimensionRunUnavailableReason);
    }

    [Fact]
    public void Dimension2_Stream_Failure_NoFallbackGeometry_WarnsVerbatim()
    {
        // Rust test_dimension2_stream_failure_has_no_fallback_geometry：量测串解不出
        // 即无回退几何；上游失败字面量逐字进 Warnings。
        var w = new TchTestBitWriter();
        for (int i = 0; i < 255; i++)
        {
            w.Bit(true);
        }
        w.BitDouble(12345.25);
        w.BitDouble(6789.5);
        w.BitDouble(0.0);
        w.BitDouble(3.5);
        w.Bits(0, 12);
        AppendTarchStringStream(w, Dim2Stream());
        byte[] raw = w.ToArray();

        var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_DIMENSION2", raw, null, 100.0)!;
        Assert.Equal("tch_binary_stream_dimension2", dec.DecodedFrom);
        Assert.Null(dec.Start);
        Assert.Null(dec.Center);
        Assert.Empty(dec.Measurements);
        Assert.Equal("not_found", dec.DimensionRunUnavailableReason);

        TarchDecodedRecord rec = TarchAssembler.Decode("4", "TCH_DIMENSION2", null, raw)!;
        Assert.Equal(new[] { "not_found" }, rec.Warnings);
    }

    [Fact]
    public void Dimension2_Pre2007Inline_Unchanged()
    {
        // Rust test_dimension2_pre2007_inline_unchanged：固定位内联布局，纯数文本
        // 不翻路由（空串伪流同样走内联提取器）。
        foreach (bool pseudoStream in new[] { false, true })
        {
            var w = new TchTestBitWriter();
            Dimension2InlinePayload(w);
            if (!pseudoStream)
            {
                var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_DIMENSION2", w.ToArray(), null, 1.0)!;
                AssertInlineDimension2(dec);
                continue;
            }
            // 对齐后补全空伪流（Rust append_tarch_string_stream(["","",""])，位对位续写）
            AppendTarchStringStream(w, "", "", "");
            var dec2 = TarchAssembler.DecodeBinaryTarchFields("TCH_DIMENSION2", w.ToArray(), null, 1.0)!;
            AssertInlineDimension2(dec2);
        }

        static void AssertInlineDimension2(TarchDecodedFields dec)
        {
            Assert.Equal("tch_binary_inline_dimension2", dec.DecodedFrom);
            Assert.False(dec.ExperimentalHeuristic);
            Assert.Equal((3429112.10, 175455.24), dec.Start);
            Assert.Null(dec.End);
            Assert.Equal((3429112.10, 175455.24), dec.Center);
            Assert.Equal(Math.PI / 2, dec.DirectionRad!.Value, 9);
            Assert.Equal(-2081.5, dec.DimlineOffset);
            Assert.Equal(new[] { 1350.0, 2900.0, 1189.74 }, dec.Measurements);
        }
    }

    [Fact]
    public void Decode_Dimension2Inline_GenerationNone()
    {
        // 无流前 2007 负载：Generation="none"（两代判别皆假）。
        var w = new TchTestBitWriter();
        Dimension2InlinePayload(w);
        TarchDecodedRecord rec = TarchAssembler.Decode("5", "TCH_DIMENSION2", null, w.ToArray())!;
        Assert.Equal("none", rec.Generation);
        Assert.Equal(TarchEntityKind.Dimension, rec.Kind);
        Assert.Null(rec.Label);
        Assert.Empty(rec.Warnings);
    }

    [Fact]
    public void Dimension2_Stream_PlaintextNumber_RoutesStructurally()
    {
        // Rust test_dimension2_stream_plaintext_number_routes_structurally：明文数字是
        // 显示文本而非布局判别——代际仍按流结构走流提取器。
        byte[] raw = Dimension2StreamPayload(
            100.0, new[] { 41250.5, 18730.25 }, Math.PI / 2, 7.5, new[] { 600.0 }, Dim2Stream("600"));
        var dec = TarchAssembler.DecodeBinaryTarchFields("TCH_DIMENSION2", raw, null, 100.0)!;
        Assert.Equal("tch_binary_stream_dimension2", dec.DecodedFrom);
        Assert.Equal(new[] { 600.0 }, dec.Measurements);
        Assert.Equal(new[] { "600" }, dec.MeasurementLabels);
    }
}
