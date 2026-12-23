// TchPointScan 移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：钉死坐标三元组/原始 XY 位/管线顶点链/轮廓多边形扫描的具体数字向量
// （test_raw_xy_position_shape、test_extract_pipe_run_vertex_chain_family、
// test_scan_outline_polygon_*、test_tessellate_outline_*），以及宽松/严格三元组判别。

using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchPointScanTests
{
    private static void WritePipeTriple(TchTestBitWriter w, double x, double y, double z)
    {
        w.BitDoubleRaw(x);
        w.BitDoubleRaw(y);
        if (z == 0.0)
        {
            w.BitDoubleZero();
        }
        else
        {
            w.BitDoubleRaw(z);
        }
    }

    [Fact]
    public void RawXyPositionShape_Finds_Pair_And_Height()
    {
        // Rust test_raw_xy_position_shape：5 个前置 0 bit + 相邻原始 X/Y + 高度探测 3.0。
        var w = new TchTestBitWriter();
        for (int i = 0; i < 5; i++)
        {
            w.Bit(false);
        }
        w.RawDouble(460820.8650184506);
        w.RawDouble(3329033.0599951497);
        w.Bit(false);
        w.Bit(false);
        w.RawDouble(3.0);
        byte[] payload = w.ToArray();

        List<TchRawPoint> found = TchPointScan.ScanRawXyPositionsBefore(payload, w.BitPosition);
        TchRawPoint point = Assert.Single(found);
        Assert.Equal(5, point.StartBit);
        Assert.Equal(5 + 128, point.EndBit); // x,y 对位窗终点（高度探测不得移动）
        Assert.Equal(3.0, point.HeightAfter);
    }

    [Fact]
    public void ScanPointTriples_Strict_Discriminates_Template_Artifact()
    {
        // 真实平面位：X/Y 水平合理 + 压缩零 Z，尾随 BitDouble 3.0 落入注释高度带 [0.5, 50]。
        // 宽松扫描还会顺带收到移位重叠窗（[y 移位窗, 0, 3]——严格变体存在的原因），
        // 故钉在 StartBit==0 的窗上。
        var genuine = new TchTestBitWriter();
        genuine.BitDoubleRaw(460820.8650184506);
        genuine.BitDoubleRaw(3329033.0599951497);
        genuine.BitDoubleZero();
        genuine.BitDoubleRaw(3.0);
        byte[] g = genuine.ToArray();
        List<TchPointTriple> loose = TchPointScan.ScanPointTriplesBefore(g, (long)g.Length * 8);
        List<TchPointTriple> strict = TchPointScan.ScanPointTriplesStrictBefore(g, (long)g.Length * 8);
        TchPointTriple triple = Assert.Single(loose.Where(t => t.StartBit == 0));
        Assert.Equal(0, triple.StartBit);
        Assert.Equal(66 + 66 + 2, triple.EndBit); // 两个 raw + 压缩零；高度探测不得移动终点
        Assert.Equal(new[] { 460820.8650184506, 3329033.0599951497, 0.0 }, triple.Values);
        Assert.Equal(3.0, triple.HeightAfter);
        Assert.Single(strict.Where(t => t.StartBit == 0));

        // AC1018 模板工件形状：X=模板常量、Y=0、Z=注释比例——宽松接受、严格拒绝。
        var artifact = new TchTestBitWriter();
        artifact.BitDoubleRaw(460820.8650184506);
        artifact.BitDoubleZero();
        artifact.BitDoubleRaw(3.0);
        byte[] a = artifact.ToArray();
        TchPointTriple artifactTriple = Assert.Single(TchPointScan.ScanPointTriplesBefore(a, (long)a.Length * 8)
            .Where(t => t.StartBit == 0));
        Assert.Equal(0, artifactTriple.StartBit);
        Assert.Equal(new[] { 460820.8650184506, 0.0, 3.0 }, artifactTriple.Values);
        Assert.Empty(TchPointScan.ScanPointTriplesStrictBefore(a, (long)a.Length * 8));
    }

    [Fact]
    public void PipeRunVertexChainFamily_Decodes_Orthogonal_Chain()
    {
        // Rust test_extract_pipe_run_vertex_chain_family：三顶点正交链，Z 全压缩零。
        var w = new TchTestBitWriter();
        WritePipeTriple(w, 1000.0, 2000.0, 0.0);
        WritePipeTriple(w, 5000.0, 2000.0, 0.0);
        WritePipeTriple(w, 5000.0, 7000.0, 0.0);
        byte[] payload = w.ToArray();

        List<TchPointTriple> triples = TchPointScan.ScanPipeVertexTriplesBefore(payload, (long)payload.Length * 8);
        List<(double X, double Y)>? run = TchPointScan.ExtractInlinePipeRun(triples);
        Assert.NotNull(run);
        Assert.Equal(new[] { (1000.0, 2000.0), (5000.0, 2000.0), (5000.0, 7000.0) }, run);
    }

    [Fact]
    public void PipeRunNanElevation_DoesNotPanic_QuietlyRejected()
    {
        // Rust test_extract_pipe_run_nan_elevation_does_not_panic：扫描噪声可携带非有限
        // bit-double；提取必须安静拒绝（不得在标高比较里崩），不得把 NaN 标高链解成管线。
        static TchPointTriple Triple(long startBit, long endBit, double x, double y, double z) =>
            new(startBit, endBit, new[] { x, y, z }, null);
        var triples = new List<TchPointTriple>
        {
            Triple(0, 100, 30000.0, 40000.0, double.NaN),
            Triple(100, 200, 30100.0, 40000.0, double.NaN),
        };
        Assert.Null(TchPointScan.ExtractInlinePipeRun(triples));
    }

    [Fact]
    public void ScanOutlinePolygon_Recovers_Rectangle()
    {
        // Rust test_scan_outline_polygon_recovers_rectangle：flags/count 字节 + 4 顶点
        // （raw X、raw Y、压缩零 bulge）构成矩形截面。
        var w = new TchTestBitWriter();
        w.Bits(0, 8); // flags
        w.Bits(4, 8); // count
        foreach ((double x, double y) in new[] { (1000.0, 2000.0), (3000.0, 2000.0), (3000.0, 5000.0), (1000.0, 5000.0) })
        {
            w.RawDouble(x);
            w.RawDouble(y);
            w.BitDoubleZero();
        }
        byte[] payload = w.ToArray();

        TchOutline? outline = TchPointScan.ScanOutlinePolygon(payload);
        Assert.NotNull(outline);
        Assert.Equal(4, outline!.Vertices.Count);
        Assert.Equal(1000.0, outline.Vertices[0].X, 9);
        Assert.Equal(5000.0, outline.Vertices[2].Y, 9);
    }

    [Fact]
    public void ScanOutlinePolygon_Rejects_Random_Bytes()
    {
        // Rust test_scan_outline_polygon_rejects_random_bytes：伪随机流不得捏造轮廓。
        var payload = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            payload[i] = (byte)(((i * 37 + 11) & 0xff) ^ (i >> 1));
        }
        Assert.Null(TchPointScan.ScanOutlinePolygon(payload));
    }

    [Fact]
    public void TessellateOutline_Expands_Round_Section_Arcs()
    {
        // Rust test_tessellate_outline_expands_round_section_arcs：两顶点反向半圆 bulge
        // 闭合成圆心 (100,0)、半径 100 的圆截面。
        var outline = new TchOutline
        {
            Flags = 0,
            BitOffset = 0,
            Vertices = new List<TchOutlineVertex>
            {
                new(0.0, 0.0, 1.0),
                new(200.0, 0.0, 1.0),
            },
        };
        var pts = TchPointScan.TessellateOutline(outline, 32);
        Assert.True(pts.Count > 8, $"arcs must subdivide: {pts.Count}");
        foreach ((double x, double y) in pts)
        {
            double r = Math.Sqrt(((x - 100.0) * (x - 100.0)) + (y * y));
            Assert.True(Math.Abs(r - 100.0) < 1.0, $"point ({x},{y}) must lie on the circle radius 100 (r={r})");
        }
    }

    [Fact]
    public void TessellateOutline_Straight_Rectangle_Passthrough()
    {
        // Rust test_tessellate_outline_straight_rectangle_passthrough：直边不插点。
        var outline = new TchOutline
        {
            Flags = 0,
            BitOffset = 0,
            Vertices = new List<TchOutlineVertex>
            {
                new(0.0, 0.0, 0.0),
                new(100.0, 0.0, 0.0),
                new(100.0, 100.0, 0.0),
                new(0.0, 100.0, 0.0),
            },
        };
        var pts = TchPointScan.TessellateOutline(outline, 16);
        Assert.Equal(4, pts.Count);
    }

    [Fact]
    public void TessellateOutline_UltraShallow_Bulge_Precision()
    {
        // Rust test_tessellate_outline_ultra_shallow_bulge_1e_8_precision：bulge=±1e-8、
        // 大世界偏移下弦帧稳定采样保住亚纳米 sagitta（min=2 分割 → 起点/中点/终点 3 点）。
        const double ox = 1_000_000.0;
        const double oy = 2_000_000.0;
        const double chord = 200.0;
        foreach (double bulge in new[] { 1e-8, -1e-8 })
        {
            var outline = new TchOutline
            {
                Flags = 0,
                BitOffset = 0,
                Vertices = new List<TchOutlineVertex>
                {
                    new(ox, oy, bulge),
                    new(ox + chord, oy, 0.0),
                },
            };
            var pts = TchPointScan.TessellateOutline(outline, 64);
            Assert.Equal(3, pts.Count); // min=2 分割发出起点、中点、终点
            (double midX, double midY) = pts[1];
            double expectedDy = -bulge * chord * 0.5;
            Assert.True(Math.Abs(midX - (ox + (chord * 0.5))) < 1e-9,
                $"midpoint x drift for bulge={bulge}: got {midX}");
            Assert.True(Math.Abs((midY - oy) - expectedDy) < 1e-10,
                $"midpoint sagitta cancellation for bulge={bulge}: got {midY - oy}, want {expectedDy}");
        }
    }

    [Theory]
    [InlineData(1.0, false)]     // |v| 恰 1.0：不满足 |v| > 1.0 → 拒
    [InlineData(1.0001, true)]   // 刚进界：收
    [InlineData(1e8, false)]     // |v| 恰 1e8：不满足 |v| < 1e8 → 拒
    public void PlausibleHorizontal_Boundary_1_And_1e8(double x, bool expectTriple)
    {
        // plausible_horizontal（有限且 1 < |v| < 1e8，两端开）边界分区：经宽松三元组扫描的
        // 首槽门钉住——恰界 1.0/1e8 拒、刚进界 1.0001 收（形状其余部分全同）。
        var w = new TchTestBitWriter();
        w.BitDoubleRaw(x);
        w.BitDoubleRaw(30000.0);
        w.BitDoubleZero();
        byte[] payload = w.ToArray();

        bool found = TchPointScan.ScanPointTriplesBefore(payload, (long)payload.Length * 8)
            .Any(t => t.StartBit == 0);
        Assert.Equal(expectTriple, found);
    }

    [Theory]
    [InlineData(0.5, true)]     // 下界含端点
    [InlineData(50.0, true)]    // 上界含端点
    [InlineData(0.49, false)]   // 刚出下界
    [InlineData(50.01, false)]  // 刚出上界
    public void HeightProbe_Band_Closed(double h, bool expectCaptured)
    {
        // 注释高度带 [MinAnnotationHeight, MaxAnnotationHeight] 闭（对应 Rust
        // MIN..=MAX）：三元组尾随 BitDouble 探针落带内取值、带外丢弃；字高只探针不否决
        // 位置——四例三元组均在场，只 HeightAfter 有别。
        var w = new TchTestBitWriter();
        w.BitDoubleRaw(30000.0);
        w.BitDoubleRaw(40000.0);
        w.BitDoubleZero();
        w.BitDoubleRaw(h);
        byte[] payload = w.ToArray();

        TchPointTriple triple = Assert.Single(
            TchPointScan.ScanPointTriplesBefore(payload, (long)payload.Length * 8)
                .Where(t => t.StartBit == 0));
        if (expectCaptured)
        {
            Assert.Equal(h, triple.HeightAfter);
        }
        else
        {
            Assert.Null(triple.HeightAfter);
        }
    }
}
