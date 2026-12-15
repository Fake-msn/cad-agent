using System.Globalization;
using System.Text;
using CadAgent.PerfBaseline;
using CadAgent.View.Rendering;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>
/// Task 4 分布校准（只建议不自动应用）：percentile 线性插值（NaN/Inf 剔除）、
/// Suggest 消费<b>实测</b> p10/p95（夹取/带内直通/锚点回退披露）与非变异、rationale 措辞、
/// --calibrate 参数面互斥、失败非零退出不产出半成品、产物原子落盘（中途失败逐字节回滚），
/// 以及小合成 DXF 的端到端产出（含 spec §4 视口级/缓存级表；不读真实语料）。
/// </summary>
public class CalibrationTests
{
    private static CalibrationStat Stat(string kind, int count, double p10, double p50, double p90, double p95, double p99) =>
        new(kind, count, p10, p50, p90, p95, p99);

    // ---- Percentile（实测样本分位）----

    [Theory]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.1, 1.4)]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.5, 3)]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.9, 4.6)]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.95, 4.8)]
    [InlineData(new double[] { 1 }, 0.99, 1)]
    public void Percentile_LinearInterpolation(double[] values, double p, double expected) =>
        Assert.Equal(expected, Calibration.Percentile(values, p), 6);

    [Fact]
    public void Percentile_RightSkewedP10IsMeasuredNotExtrapolated()
    {
        // 强右偏样本：p50=1、p90=3 时旧锚点外推给 p10=max(0,2·p50−p90)=0；
        // 实测 p10 是 10 个样本上的插值 → 明显 >0。
        double[] samples = { 0.1, 0.2, 0.3, 0.4, 0.5, 1, 1.5, 2, 3, 9 };
        double p10 = Calibration.Percentile(samples, 0.1);
        Assert.Equal(0.19, p10, 6); // idx=0.9 → 0.1+0.1·0.9（真实样本插值；旧外推=max(0,2·0.5−…)≤0）
    }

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

    // ---- Suggest（消费实测 p10/p95）----

    [Fact]
    public void Suggest_ClampsMeasuredQuantilesOutsideBand()
    {
        // 实测 p10 < 区间下限 → 夹到下限（这才是夹取该发生的地方：真实测量值越界，而非外推伪值）。
        var stats = new[]
        {
            Stat("HatchPoints", 100, 500_000, 900_000, 1_500_000, 1_900_000, 2_000_000), // p95 ≫ 20000 → 20000
            Stat("Hatch", 100, 0.01, 1000, 5000, 8000, 9000),                            // p10 < 0.5 → 0.5
            Stat("MinExtentPx", 100, 50, 60, 80, 90, 99),                                // p10 ≫ 2 → 2
            Stat("SegmentPx", 100, 40, 50, 70, 90, 95),                                  // p10 ≫ 2 → 2
        };
        var s = Calibration.Suggest(stats, RenderOptions.Default).Quality.Refined;
        Assert.Equal(20000, s.HatchMaxPoints);
        Assert.Equal(0.5, s.HatchMinAreaPx2, 6);
        Assert.Equal(2, s.TinyExtentPx, 6);
        Assert.Equal(2, s.SimplifyStepPx, 6);
    }

    [Fact]
    public void Suggest_MeasuredP10InsideBand_PassesThroughUnchanged()
    {
        // 右偏样本的实测分位：p50=1.0、p90=3.0 → 旧锚点外推 p10=max(0,2·1.0−3.0)=0 → 夹 0.25。
        // 新实现直接消费实测 P10（带内值）→ 必须原样通过。此例对旧外推代码必然失败（判别用例）。
        var stats = new[]
        {
            Stat("Hatch", 60, 2.0, 8, 40, 120, 300),           // p10=2.0 ∈ [0.5,64] → 2.0（旧码给 0.5）
            Stat("MinExtentPx", 60, 0.8, 1.0, 3.0, 4.0, 9.0),  // p10=0.8 ∈ [0.25,2] → 0.8（旧码给 0.25）
            Stat("SegmentPx", 60, 0.6, 1.0, 1.2, 1.4, 1.5),    // p10=0.6 ∈ [0.25,2] → 0.6（旧码给 0.2）
            Stat("HatchPoints", 60, 300, 1000, 3000, 6500, 9000), // p95=6500 ∈ [100,20000] → 6500（旧码插值 6333）
        };
        var s = Calibration.Suggest(stats, RenderOptions.Default).Quality.Refined;
        Assert.Equal(2.0, s.HatchMinAreaPx2, 6);
        Assert.Equal(0.8, s.TinyExtentPx, 6);
        Assert.Equal(0.6, s.SimplifyStepPx, 6);
        Assert.Equal(6500, s.HatchMaxPoints);
    }

    [Fact]
    public void Suggest_MissingMeasuredQuantile_FallsBackToAnchorInterpolation()
    {
        // 外部构造的无样本统计（P10/P95=NaN，仅 p50/p90/p99 锚点）→ 允许锚点回退。
        var stats = new[]
        {
            Stat("MinExtentPx", 50, double.NaN, 1.0, 1.2, double.NaN, 1.5), // 回退 p10=2·1.0−1.2=0.8 ∈ 带
            Stat("HatchPoints", 50, double.NaN, 1000, 3000, double.NaN, 9000), // 回退 p95=3000+6000·(0.05/0.09)≈6333
        };
        var s = Calibration.Suggest(stats, RenderOptions.Default).Quality.Refined;
        Assert.Equal(0.8, s.TinyExtentPx, 6);
        Assert.Equal(6333, s.HatchMaxPoints);
        var lines = Calibration.Rationale(stats, RenderOptions.Default);
        Assert.Contains(lines, l => l.Contains("tinyExtentPx") && l.Contains("interpolated"));
        Assert.Contains(lines, l => l.Contains("hatchMaxPoints") && l.Contains("interpolated"));
        Assert.DoesNotContain(lines, l => l.Contains("measured p"));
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
    public void Suggest_PreservesTier()
    {
        // 切片 #4 Task 6：Suggest 只改 Refined 四项，Tier 节须随 with 表达式原样保留。
        var current = RenderOptions.Default with
        {
            Quality = RenderOptions.Default.Quality with { Tier = new QualityTier { LargeMinItems = 123 } },
        };
        var suggested = Calibration.Suggest(Array.Empty<CalibrationStat>(), current);
        Assert.Equal(123, suggested.Quality.Tier.LargeMinItems); // 无统计 → 原样返回
        Assert.Same(current, suggested);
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
        var suggested = Calibration.Suggest(new[] { Stat("Unrelated", 5, 1, 2, 3, 4, 5) }, current);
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
        // NaN 分位 + 锚点亦 NaN（Run 对空样本的产出形态）→ 该字段保持 current，不产生 NaN 阈值。
        var stats = new[]
        {
            Stat("HatchPoints", 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN),
            Stat("Hatch", 10, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN),
        };
        var s = Calibration.Suggest(stats, RenderOptions.Default).Quality.Refined;
        Assert.Equal(RenderOptions.Default.Quality.Refined.HatchMaxPoints, s.HatchMaxPoints);
        Assert.Equal(RenderOptions.Default.Quality.Refined.HatchMinAreaPx2, s.HatchMinAreaPx2, 6);
    }

    [Fact]
    public void Rationale_DescribesEachSuggestedField_AsMeasured()
    {
        var stats = new[]
        {
            Stat("HatchPoints", 50, 300, 1000, 3000, 6500, 9000),
            Stat("Hatch", 50, 2.0, 8, 40, 120, 300),
            Stat("MinExtentPx", 50, 0.8, 1.2, 1.6, 1.7, 1.8),
            Stat("SegmentPx", 50, 0.6, 1.0, 1.2, 1.4, 1.5),
        };
        var lines = Calibration.Rationale(stats, RenderOptions.Default);
        Assert.Equal(4, lines.Count);
        Assert.Contains(lines, l => l.Contains("hatchMaxPoints") &&
            l.Contains("measured p95(HatchPoints)=6500 from 50 samples") && l.Contains("[100,20000]"));
        Assert.Contains(lines, l => l.Contains("hatchMinAreaPx2") &&
            l.Contains("measured p10(Hatch)=2 from 50 samples") && l.Contains("[0.5,64]"));
        Assert.Contains(lines, l => l.Contains("tinyExtentPx") &&
            l.Contains("measured p10(MinExtentPx)=0.8 from 50 samples") && l.Contains("[0.25,2]"));
        Assert.Contains(lines, l => l.Contains("simplifyStepPx") &&
            l.Contains("measured p10(SegmentPx)=0.6 from 50 samples") && l.Contains("[0.25,2]"));
        // 不再出现旧的 extrapolation 口径措辞。
        Assert.DoesNotContain(lines, l => l.Contains("raw p10") || l.Contains("raw p95"));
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

    // ---- 产物原子落盘（评审点3）----

    private const string JsonName = "suggested-render-options.json";
    private const string MdName = "calibration-report.md";

    [Fact]
    public void PublishArtifacts_FaultAfterFirstMove_LeavesPreviousArtifactsByteIdentical()
    {
        // 判别用例：旧实现逐个 File.Move(overwrite) —— 第一个移完再失败会留下「新 json + 旧 md」混搭。
        // 新实现备份+回滚：两个既有产物必须逐字节还原。
        string dir = MakeDir();
        try
        {
            byte[] oldJson, oldMd;
            File.WriteAllText(Path.Combine(dir, JsonName), "OLD-JSON");
            File.WriteAllText(Path.Combine(dir, MdName), "OLD-MD");
            oldJson = File.ReadAllBytes(Path.Combine(dir, JsonName));
            oldMd = File.ReadAllBytes(Path.Combine(dir, MdName));

            var ex = Assert.Throws<IOException>(() => Program.PublishArtifacts(dir,
                new (string, string)[] { (JsonName, "NEW-JSON"), (MdName, "NEW-MD") },
                point => { if (point == "moved:" + JsonName) throw new IOException("injected mid-move"); }));
            Assert.Equal("injected mid-move", ex.Message);
            Assert.Equal(oldJson, File.ReadAllBytes(Path.Combine(dir, JsonName)));
            Assert.Equal(oldMd, File.ReadAllBytes(Path.Combine(dir, MdName)));
            Assert.Empty(Directory.GetDirectories(dir)); // 暂存目录（含 .bak）已清理
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PublishArtifacts_FaultDuringStagingWrite_LeavesPreviousArtifactsUntouched()
    {
        string dir = MakeDir();
        try
        {
            byte[] oldJson, oldMd;
            File.WriteAllText(Path.Combine(dir, JsonName), "OLD-JSON");
            File.WriteAllText(Path.Combine(dir, MdName), "OLD-MD");
            oldJson = File.ReadAllBytes(Path.Combine(dir, JsonName));
            oldMd = File.ReadAllBytes(Path.Combine(dir, MdName));

            Assert.Throws<IOException>(() => Program.PublishArtifacts(dir,
                new (string, string)[] { (JsonName, "NEW-JSON"), (MdName, "NEW-MD") },
                point => { if (point == "staged:" + MdName) throw new IOException("injected staging fault"); }));
            Assert.Equal(oldJson, File.ReadAllBytes(Path.Combine(dir, JsonName)));
            Assert.Equal(oldMd, File.ReadAllBytes(Path.Combine(dir, MdName)));
            Assert.Empty(Directory.GetDirectories(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PublishArtifacts_Success_WritesBothAndCreatesMissingDir()
    {
        string root = MakeDir();
        string dir = Path.Combine(root, "nested");
        try
        {
            Program.PublishArtifacts(dir, new (string, string)[] { (JsonName, "NEW-JSON"), (MdName, "NEW-MD") });
            Assert.Equal("NEW-JSON", File.ReadAllText(Path.Combine(dir, JsonName)));
            Assert.Equal("NEW-MD", File.ReadAllText(Path.Combine(dir, MdName)));
            Assert.Empty(Directory.GetDirectories(dir));
            // 二次发布：两文件同时换新。
            Program.PublishArtifacts(dir, new (string, string)[] { (JsonName, "NEWER"), (MdName, "MD2") });
            Assert.Equal("NEWER", File.ReadAllText(Path.Combine(dir, JsonName)));
            Assert.Equal("MD2", File.ReadAllText(Path.Combine(dir, MdName)));
        }
        finally { Directory.Delete(root, true); }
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
            var prevOut = Console.Out;
            var capture = new StringWriter();
            Console.SetOut(capture);
            int rc;
            try { rc = Program.Run(new[] { "--calibrate", "--corpus", Path.Combine(tmp, "corpus"), "--out", outDir }); }
            finally { Console.SetOut(prevOut); }
            Assert.True(rc == 0, "calibrate rc=" + rc + " output:" + Environment.NewLine + capture);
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
            // 视口级/缓存级（spec §4）：JSON 侧 perDrawing.atFit 含视口统计行、panReuse 含三档步长。
            var perDrawing = doc.RootElement.GetProperty("perDrawing")[0];
            static string? KindOf(System.Text.Json.JsonElement row) => row.GetProperty("kind").GetString();
            Assert.Contains("VisibleItems", perDrawing.GetProperty("atFit").EnumerateArray().Select(KindOf));
            Assert.Contains("SelCandidates", perDrawing.GetProperty("atFit").EnumerateArray().Select(KindOf));
            var panSteps = perDrawing.GetProperty("panReuse").EnumerateArray()
                .Select(s => s.GetProperty("stepPx").GetInt32()).ToList();
            Assert.Equal(new[] { 32, 64, 128 }, panSteps);
            foreach (var s in perDrawing.GetProperty("panReuse").EnumerateArray())
            {
                int frames = s.GetProperty("frames").GetInt32();
                Assert.Equal(10, frames);
                Assert.InRange(s.GetProperty("hitRate").GetDouble(), 0, 1);
            }
            // 32px 平移在 128px 边距内的复用率不得低于 128px 步长（缓存语义 sanity）。
            double Rate(int stepPx) => perDrawing.GetProperty("panReuse")
                .EnumerateArray().First(s => s.GetProperty("stepPx").GetInt32() == stepPx)
                .GetProperty("hitRate").GetDouble();
            Assert.True(Rate(32) >= Rate(128), $"hitRate32={Rate(32)} hitRate128={Rate(128)}");

            string report = File.ReadAllText(md);
            Assert.Contains("design/tiny.dxf", report);
            Assert.Contains("fit", report);
            Assert.Contains("8x", report);
            Assert.Contains("只建议", report);
            Assert.Contains("视口级统计", report);
            Assert.Contains("缓存级", report);
            Assert.Contains("measured p10", report); // rationale 措辞为实测口径（非 raw/外推）
            Assert.Contains("from", report);
            Assert.DoesNotContain("raw p10", report);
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

    private static string MakeDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-calib-publish-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }
}
