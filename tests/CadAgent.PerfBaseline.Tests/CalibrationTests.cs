using System.Globalization;
using CadAgent.PerfBaseline;
using CadAgent.View.Rendering;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>
/// Task 4 分布校准（只建议不自动应用）：percentile 线性插值（NaN/Inf 剔除）、
/// Suggest 夹取区间与非变异、rationale 附注、--calibrate 参数面互斥、
/// 失败非零退出不产出半成品，以及小合成 DXF 的端到端产出（不读真实语料）。
/// </summary>
public class CalibrationTests
{
    private static CalibrationStat Stat(string kind, int count, double p50, double p90, double p99) =>
        new(kind, count, p50, p90, p99);

    // ---- Percentile ----

    [Theory]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.5, 3)]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.9, 4.6)]
    [InlineData(new double[] { 1 }, 0.99, 1)]
    public void Percentile_LinearInterpolation(double[] values, double p, double expected) =>
        Assert.Equal(expected, Calibration.Percentile(values, p), 6);

    [Fact]
    public void Percentile_ExcludesNonFinite_AndSorts()
    {
        double[] messy = { 5, double.NaN, 1, double.PositiveInfinity, 3, double.NegativeInfinity };
        Assert.Equal(3, Calibration.Percentile(messy, 0.5), 6);
        Assert.Equal(4.96, Calibration.Percentile(messy, 0.99), 6); // idx=0.99*2=1.98 → 3+2·0.98
    }

    [Fact]
    public void Percentile_EmptyOrAllNonFinite_IsNaN()
    {
        Assert.True(double.IsNaN(Calibration.Percentile(Array.Empty<double>(), 0.5)));
        Assert.True(double.IsNaN(Calibration.Percentile(new[] { double.NaN, double.PositiveInfinity }, 0.9)));
    }

    // ---- Suggest ----

    [Fact]
    public void Suggest_StaysWithinBoundedRanges()
    {
        var stats = new[]
        {
            Stat("Hatch", 10, 1, 2, double.PositiveInfinity),
            Stat("HatchPoints", 10, 10, 20, double.PositiveInfinity),
            Stat("MinExtentPx", 10, 0.1, 0.2, 3),
        };
        var suggested = Calibration.Suggest(stats, RenderOptions.Default);
        Assert.InRange(suggested.Quality.Refined.HatchMaxPoints, 100, 20000);
        Assert.InRange(suggested.Quality.Refined.HatchMinAreaPx2, 0.5, 64);
        Assert.InRange(suggested.Quality.Refined.TinyExtentPx, 0.25, 2);
    }

    [Fact]
    public void Suggest_ClampsExtremeStats()
    {
        var stats = new[]
        {
            Stat("HatchPoints", 100, 500_000, 900_000, 1_000_000),   // p95 ≫ 20000 → 20000
            Stat("Hatch", 100, 1000, 5000, 9000),                    // p10 外推为负 → 下限 0 → 夹取下界 0.5
            Stat("MinExtentPx", 100, 50, 80, 99),                    // p10 ≫ 2 → 2
            Stat("SegmentPx", 100, 40, 70, 95),                      // p10 ≫ 2 → 2
        };
        var s = Calibration.Suggest(stats, RenderOptions.Default).Quality.Refined;
        Assert.Equal(20000, s.HatchMaxPoints);
        // p10 自 p50 沿 p50..p90 斜率外推并取非负 → 0 → 夹取下界 0.5。
        Assert.Equal(0.5, s.HatchMinAreaPx2, 6);
        Assert.Equal(2, s.TinyExtentPx, 6);
        Assert.Equal(2, s.SimplifyStepPx, 6);
    }

    [Fact]
    public void Suggest_MidRangeStatsProduceInterpolatedValues()
    {
        var stats = new[]
        {
            Stat("HatchPoints", 50, 1000, 3000, 9000),   // p95 = 3000 + (9000-3000)·(0.05/0.09) ≈ 6333.33
            Stat("Hatch", 50, 8, 40, 300),                // p10 = 8 - (40-8)·(0.4/0.4)·… = 8 - 32 = -24 → floor 0 → clamp 0.5
            Stat("MinExtentPx", 50, 0.6, 1.2, 1.8),       // p10 = 0.6 - 0.6 = 0 → clamp 0.25
            Stat("SegmentPx", 50, 1.0, 1.2, 1.5),         // p10 = 1.0 - 0.2 = 0.8 → 0.8 ∈ [0.25,2]
        };
        var s = Calibration.Suggest(stats, RenderOptions.Default).Quality.Refined;
        Assert.Equal(6333, s.HatchMaxPoints);
        Assert.Equal(0.5, s.HatchMinAreaPx2, 6);
        Assert.Equal(0.25, s.TinyExtentPx, 6);
        Assert.Equal(0.8, s.SimplifyStepPx, 6);
    }

    [Fact]
    public void Suggest_DoesNotMutateCurrent()
    {
        var current = RenderOptions.Default with { Selection = new SelectionOptions { MaxPoints = 777 } };
        var suggested = Calibration.Suggest(Array.Empty<CalibrationStat>(), current);
        Assert.Equal(777, current.Selection.MaxPoints);
        Assert.Equal(777, suggested.Selection.MaxPoints);
        // 空统计 → 建议即现状（不改任何阈值字段）。
        Assert.Equal(current, suggested);
    }

    [Fact]
    public void Suggest_MissingStatsKeepCurrentFields()
    {
        var current = RenderOptions.Default with
        {
            Quality = new QualityOptions
            {
                Refined = new QualityThresholds
                {
                    HatchMinAreaPx2 = 7, HatchMaxPoints = 1234, TinyExtentPx = 0.9,
                    SimplifyStepPx = 1.1, TextSkipBelowPx = 2, TextSimplifyBelowPx = 6,
                },
            },
        };
        var suggested = Calibration.Suggest(new[] { Stat("Unrelated", 5, 1, 2, 3) }, current);
        Assert.Equal(current.Quality.Refined, suggested.Quality.Refined);
        // interactive 档与文本阈值不在建议范围（只动 Refined 四项）。
        Assert.Equal(current.Quality.Interactive, suggested.Quality.Interactive);
        Assert.Equal(current.Index, suggested.Index);
        Assert.Equal(current.Cache, suggested.Cache);
        Assert.Equal(current.Interaction, suggested.Interaction);
        Assert.Equal(current.Text, suggested.Text);
    }

    [Fact]
    public void Suggest_NonFinitePercentile_FallsBackToCurrent()
    {
        // NaN 分位（Run 对空样本的产出形态）→ 该字段保持 current，不产生 NaN 阈值。
        var stats = new[]
        {
            Stat("HatchPoints", 0, double.NaN, double.NaN, double.NaN),
            Stat("Hatch", 10, double.NaN, double.NaN, double.NaN),
        };
        var s = Calibration.Suggest(stats, RenderOptions.Default).Quality.Refined;
        Assert.Equal(RenderOptions.Default.Quality.Refined.HatchMaxPoints, s.HatchMaxPoints);
        Assert.Equal(RenderOptions.Default.Quality.Refined.HatchMinAreaPx2, s.HatchMinAreaPx2, 6);
    }

    [Fact]
    public void Rationale_DescribesEachSuggestedField()
    {
        var stats = new[]
        {
            Stat("HatchPoints", 50, 1000, 3000, 9000),
            Stat("Hatch", 50, 8, 40, 300),
            Stat("MinExtentPx", 50, 0.6, 1.2, 1.8),
            Stat("SegmentPx", 50, 1.0, 1.2, 1.5),
        };
        var lines = Calibration.Rationale(stats, RenderOptions.Default);
        Assert.Equal(4, lines.Count);
        Assert.Contains(lines, l => l.Contains("hatchMaxPoints") && l.Contains("p95") && l.Contains("[100,20000]") && l.Contains("raw"));
        Assert.Contains(lines, l => l.Contains("hatchMinAreaPx2") && l.Contains("p10") && l.Contains("[0.5,64]") && l.Contains("raw"));
        Assert.Contains(lines, l => l.Contains("tinyExtentPx") && l.Contains("[0.25,2]"));
        Assert.Contains(lines, l => l.Contains("simplifyStepPx") && l.Contains("[0.25,2]"));
        // 空统计 → 无建议 → 无 rationale。
        Assert.Empty(Calibration.Rationale(Array.Empty<CalibrationStat>(), RenderOptions.Default));
    }

    [Fact]
    public void DisciplineFromPath_DerivesSubfolder()
    {
        Assert.Equal("design", Calibration.DisciplineFromPath("design/16#3.7.dwg"));
        Assert.Equal("structure", Calibration.DisciplineFromPath("structure\\15#_t3.dwg"));
        Assert.Equal("plumbing", Calibration.DisciplineFromPath("PLUMBING/x.dwg"));
        Assert.Equal("other", Calibration.DisciplineFromPath("misc/x.dxf"));
        Assert.Equal("other", Calibration.DisciplineFromPath("designnotes.dwg"));
    }

    // ---- CLI 参数面（全为错误路径 → 不跑校准、无副作用）----

    [Fact]
    public void Calibrate_ArgSurface_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--calibrate" })); // 缺 --corpus
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus", "c", "--synth", "20k" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus", "c", "--drawing", "d.dwg" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus", "c", "--baseline", "b.json", "--compare" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus", "c", "--write-baseline", "b.json" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus", "c", "--summary", "s.json" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus", "c", "--manifest-out", "m.json" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus", "c", "--render-config", "r.json" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--calibrate", "--corpus", "c" }));
        Assert.Equal(2, Program.Run(new[] { "--calibrate", "--corpus" })); // 缺值
    }

    [Fact]
    public void Calibrate_MissingOrEmptyCorpus_NonZeroNoOutputs()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "cadagent-calib-arg-" + Guid.NewGuid().ToString("N"));
        string corpus = Path.Combine(tmp, "corpus");
        string outDir = Path.Combine(tmp, "out");
        Directory.CreateDirectory(corpus); // 存在但无图
        try
        {
            Assert.NotEqual(0, Program.Run(new[] { "--calibrate", "--corpus", Path.Combine(tmp, "missing"), "--out", outDir }));
            Assert.NotEqual(0, Program.Run(new[] { "--calibrate", "--corpus", corpus, "--out", outDir }));
            Assert.False(Directory.Exists(outDir)); // 无半成品输出
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    // ---- 端到端（小合成 DXF，不读真实语料）----

    [Fact]
    public void Calibrate_SmallSynthCorpus_ProducesBothArtifacts()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "cadagent-calib-e2e-" + Guid.NewGuid().ToString("N"));
        string corpus = Path.Combine(tmp, "corpus", "design");
        string outDir = Path.Combine(tmp, "out");
        Directory.CreateDirectory(corpus);
        try
        {
            WriteTinyDxf(Path.Combine(corpus, "tiny.dxf"));
            Assert.Equal(0, Program.Run(new[] { "--calibrate", "--corpus", Path.Combine(tmp, "corpus"), "--out", outDir }));
            string json = Path.Combine(outDir, "suggested-render-options.json");
            string md = Path.Combine(outDir, "calibration-report.md");
            Assert.True(File.Exists(json));
            Assert.True(File.Exists(md));
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(json));
            Assert.False(doc.RootElement.GetProperty("applied").GetBoolean()); // 只建议不自动应用
            Assert.Equal(1, doc.RootElement.GetProperty("drawingCount").GetInt32());
            var refined = doc.RootElement.GetProperty("suggested").GetProperty("quality").GetProperty("refined");
            int maxPoints = refined.GetProperty("hatchMaxPoints").GetInt32();
            Assert.InRange(maxPoints, 100, 20000);
            double minArea = refined.GetProperty("hatchMinAreaPx2").GetDouble();
            Assert.InRange(minArea, 0.5, 64);
            Assert.True(refined.GetProperty("tinyExtentPx").GetDouble() is >= 0.25 and <= 2);
            Assert.True(refined.GetProperty("simplifyStepPx").GetDouble() is >= 0.25 and <= 2);
            string report = File.ReadAllText(md);
            Assert.Contains("design/tiny.dxf", report);
            Assert.Contains("fit", report);
            Assert.Contains("8x", report);
            Assert.Contains("只建议", report);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    /// <summary>微小 DXF：网格线 + 少量文字 + 闭合多段线（种子固定，几十图元）。</summary>
    private static void WriteTinyDxf(string path)
    {
        var doc = new ACadSharp.CadDocument();
        doc.Header.Version = ACadSharp.ACadVersion.AC1027;
        var rnd = new Random(7);
        for (int i = 0; i < 40; i++)
        {
            double x = rnd.NextDouble() * 900;
            double y = rnd.NextDouble() * 700;
            doc.Entities.Add(new ACadSharp.Entities.Line
            {
                StartPoint = (CSMath.XYZ)new CSMath.XY(x, y),
                EndPoint = (CSMath.XYZ)new CSMath.XY(x + rnd.NextDouble() * 60, y + rnd.NextDouble() * 60),
            });
        }
        for (int i = 0; i < 5; i++)
        {
            doc.Entities.Add(new ACadSharp.Entities.TextEntity
            {
                InsertPoint = (CSMath.XYZ)new CSMath.XY(50 + i * 150, 50),
                Height = 3.5,
                Value = "校准文本" + i.ToString(CultureInfo.InvariantCulture),
            });
        }
        var poly = new ACadSharp.Entities.LwPolyline { IsClosed = true };
        for (int i = 0; i < 6; i++)
            poly.Vertices.Add(new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(i % 3 * 100, i / 3 * 100)));
        doc.Entities.Add(poly);
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }
}
