using CadAgent.PerfBaseline;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>
/// Task 2 非门禁基线对比（spec §7.2）：Judge 容差判定（双侧边界含等号 → Pass，
/// 「恶化/改善 &gt; tolerance」严格比较，与 spec §7.2 表一致）、
/// CompareEntries New/Missing/TargetMiss/Info 分支、BuildReport markdown 汇总行、
/// 反斜杠键基线归一后仍可匹配、CLI --compare/--compare-current/--tolerance/--write-baseline 参数面。
/// 每条断言均钉住一个具体分支：删除对应分支（改判断符/去掉一个 return/漏一段循环）即失败。
/// </summary>
public class CompareTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "compare-tests-" + Guid.NewGuid().ToString("N"));

    public CompareTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static BaselineEntry Entry(double frame = 10, double hit = 1, double refined = 100, double snap = 100) =>
        new("d", "drawing", 1, 1, frame, hit, refined, snap, 50, 1, 1, 1, 1, 1, null);

    private static BaselineFile Bf(params (string Key, BaselineEntry Entry)[] entries) =>
        new(1, "m", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "net8", "win", 3,
            entries.ToDictionary(e => e.Key, e => e.Entry, StringComparer.Ordinal));

    // ---- Judge：容差带（tolerance=20），双侧 +20%/-20% 精确等号边界 → Pass ----

    [Theory]
    [InlineData(100, 120, "Pass")]      // +20% 边界（非 >，不标 Regress）
    [InlineData(100, 120.01, "Regress")] // 严格恶化 > tolerance
    [InlineData(100, 80, "Pass")]       // -20% 边界（非 <，不标 Improve）
    [InlineData(100, 79.99, "Improve")] // 严格改善 > tolerance
    [InlineData(100, 80.01, "Pass")]    // 带内
    [InlineData(0, 0, "Pass")]          // before<=0 分支：非正基线只看不退化
    [InlineData(0, 1, "Regress")]
    [InlineData(0, -1, "Pass")]
    [InlineData(-100, -99, "Regress")]  // 负基线分支
    [InlineData(-100, -140, "Pass")]
    public void Judge_BoundaryZeroAndNegative(double before, double after, string expected) =>
        Assert.Equal(expected, Compare.Judge(before, after, 20).ToString());

    [Theory]
    [InlineData(100, 100, 0, "Pass")]     // tolerance=0：等值 → Pass
    [InlineData(100, 100.5, 0, "Regress")]
    [InlineData(100, 99.5, 0, "Improve")]
    [InlineData(100, 130, 30, "Pass")]    // tolerance=30：+30% 恰在带边 → Pass
    [InlineData(100, 130.01, 30, "Regress")]
    public void Judge_ToleranceVariants(double before, double after, double tol, string expected) =>
        Assert.Equal(expected, Compare.Judge(before, after, tol).ToString());

    [Fact]
    public void Judge_NonFiniteBefore_GoesToDegradeOnlyBranch() =>
        Assert.Equal(Verdict.Regress, Compare.Judge(double.NaN, 1, 20)); // NaN before：1<=NaN 为假 → Regress

    // ---- CompareEntries：分支覆盖 ----

    [Fact]
    public void CompareEntries_NewAndMissing()
    {
        var current = Entry();
        Assert.All(Compare.CompareEntries(null, current, 20), c => Assert.Equal(Verdict.New, c.Verdict)); // 全指标 New（before=null）
        Assert.All(Compare.CompareEntries(current, null!, 20),
            c => Assert.Equal(Verdict.Missing, c.Verdict));
        Assert.Equal(10, Compare.CompareEntries(null, current, 20).Count); // 10 个指标全列出
        Assert.All(Compare.CompareEntries(current, null!, 20), c => Assert.Null(c.After));
        Assert.All(Compare.CompareEntries(current, null!, 20), c => Assert.NotNull(c.Before));
    }

    [Fact]
    public void CompareEntries_TargetMissIsFlaggedOnJudgedMetrics()
    {
        var current = Entry(frame: 60, hit: 3, refined: 200, snap: 200); // 四个判定指标全部超绝对目标
        var result = Compare.CompareEntries(Entry(), current, 20);
        Assert.Contains(result, c => c.Metric == "frameMs" && c.Verdict == Verdict.TargetMiss);
        Assert.Contains(result, c => c.Metric == "hitPerItemMs" && c.Verdict == Verdict.TargetMiss);
        Assert.Contains(result, c => c.Metric == "refinedMs" && c.Verdict == Verdict.TargetMiss);
        Assert.Contains(result, c => c.Metric == "snapshotMs" && c.Verdict == Verdict.TargetMiss);
    }

    [Fact]
    public void CompareEntries_TargetBoundaryEqualIsNotTargetMiss()
    {
        // after == target（50/2/150/150）不算未达（brief 参考实现 after > target 口径）。
        var result = Compare.CompareEntries(Entry(), Entry(), 20);
        Assert.DoesNotContain(result, c => c.Verdict == Verdict.TargetMiss);
        Assert.Equal(Verdict.Pass, result.First(c => c.Metric == "frameMs").Verdict);
    }

    [Fact]
    public void CompareEntries_RebuildIsInfoOnly()
    {
        var result = Compare.CompareEntries(Entry(), Entry() with { RebuildMs = 500 }, 20);
        Assert.All(result.Where(c => c.Metric == "rebuildMs"), c => Assert.Equal(Verdict.Info, c.Verdict));
        foreach (string m in new[] { "loadMs", "buildMs", "indexMs", "hashMs", "memoryMb" })
            Assert.Equal(Verdict.Info, result.First(c => c.Metric == m).Verdict);
    }

    [Fact]
    public void CompareEntries_RegressAndImproveOnJudgedMetrics()
    {
        var result = Compare.CompareEntries(Entry(frame: 10, hit: 1), Entry(frame: 20, hit: 0.5), 20);
        Assert.Equal(Verdict.Regress, result.First(c => c.Metric == "frameMs").Verdict);
        Assert.Equal(Verdict.Improve, result.First(c => c.Metric == "hitPerItemMs").Verdict);
    }

    // ---- BuildReport：markdown 表 + 汇总行 ----

    [Fact]
    public void BuildReport_SelfCompare_AllPass()
    {
        var f = Bf(("design/a.dwg", Entry()));
        var r = Compare.BuildReport(f, f, 20);
        Assert.Equal("REGRESS=0 IMPROVE=0 TARGET_MISS=0", r.SummaryLine);
        Assert.Equal(0, r.Regress);
        Assert.Equal(0, r.Improve);
        Assert.Equal(0, r.TargetMiss);
        Assert.Equal(0, r.Missing);
        Assert.Contains("| drawing | metric | before | after | verdict |", r.Markdown);
        Assert.Contains("| design/a.dwg | frameMs | 10 | 10 | Pass |", r.Markdown);
    }

    [Fact]
    public void BuildReport_CountsRegressImproveTargetMissAndMissingRows()
    {
        var baseline = Bf(("design/a.dwg", Entry(frame: 10, hit: 1)), ("gone.dwg", Entry()));
        var current = Bf(("design/a.dwg", Entry(frame: 20, hit: 0.5, snap: 200)), ("new.dwg", Entry()));
        var r = Compare.BuildReport(baseline, current, 20);
        Assert.Contains("| design/a.dwg | frameMs | 10 | 20 | Regress |", r.Markdown);
        Assert.Contains("| design/a.dwg | hitPerItemMs | 1 | 0.5 | Improve |", r.Markdown);
        Assert.Contains("| design/a.dwg | snapshotMs | 100 | 200 | TargetMiss |", r.Markdown);
        Assert.Contains("| gone.dwg | frameMs | 10 | - | Missing |", r.Markdown);
        Assert.Contains("| new.dwg | frameMs | - | 10 | New |", r.Markdown);
        Assert.Equal("REGRESS=1 IMPROVE=1 TARGET_MISS=1", r.SummaryLine);
        Assert.Equal(10, r.Missing); // 计数口径=行（每图 10 指标），非图数
    }

    [Fact]
    public void BuildReport_TargetMissBeatsRegress()
    {
        // 同一指标既超容差又超绝对目标 → TargetMiss（spec §7.2：TARGET_MISS 单列，不并入 REGRESS）。
        var r = Compare.BuildReport(Bf(("a", Entry(frame: 10))), Bf(("a", Entry(frame: 400))), 20);
        Assert.Contains("| a | frameMs | 10 | 400 | TargetMiss |", r.Markdown);
        Assert.Equal("REGRESS=0 IMPROVE=0 TARGET_MISS=1", r.SummaryLine);
    }

    // ---- 反斜杠键基线：归一后仍可匹配（钉住「归一后匹配」行为，而非拒绝） ----

    [Fact]
    public void Compare_BackslashKeyBaseline_StillMatchesAfterNormalization()
    {
        string legacyJson =
            """
            {"schemaVersion":1,"machineTag":"m","capturedAtUtc":"2026-11-27T00:00:00Z",
             "framework":"net8","os":"win","samples":3,
             "drawings":{"design\\sub\\a.dwg":{"name":"a.dwg","kind":"drawing","sourceBytes":1,"itemCount":1,
               "frameMs":10,"hitPerItemMs":1,"refinedMs":100,"snapshotMs":100,"rebuildMs":50,
               "loadMs":1,"buildMs":1,"indexMs":1,"hashMs":1,"memoryMb":1,"sha256":null}}}
            """;
        var baseline = BaselineJson.ReadSummary(legacyJson, "test");

        // 读入即归一：键变为正斜杠
        Assert.Equal("design/sub/a.dwg", Assert.Single(baseline.Drawings).Key);

        // 归一后与正斜杠 current 完全匹配（不出现 Missing/New）
        var r = Compare.BuildReport(baseline, Bf(("design/sub/a.dwg", Entry())), 20);
        Assert.Equal("REGRESS=0 IMPROVE=0 TARGET_MISS=0", r.SummaryLine);
        Assert.Equal(0, r.Missing);
        Assert.Contains("| design/sub/a.dwg | frameMs | 10 | 10 | Pass |", r.Markdown);
    }

    // ---- CLI：--baseline/--compare/--compare-current/--tolerance/--write-baseline ----

    [Fact]
    public void Cli_CompareCurrent_TwoJsonFiles_Exit0_AndWritesMarkdown()
    {
        string b = Path.Combine(_root, "b.json"), c = Path.Combine(_root, "c.json"), o = Path.Combine(_root, "cmp.md");
        System.IO.File.WriteAllText(b, System.Text.Json.JsonSerializer.Serialize(
            Bf(("design/a.dwg", Entry())), BaselineJson.Options));
        System.IO.File.WriteAllText(c, System.Text.Json.JsonSerializer.Serialize(
            Bf(("design/a.dwg", Entry(frame: 11))), BaselineJson.Options));

        int rc = Program.Run(new[] { "--baseline", b, "--compare-current", c, "--tolerance", "5", "--out", o });

        Assert.Equal(0, rc); // 非门禁：有 REGRESS 也 0
        string md = System.IO.File.ReadAllText(o);
        Assert.Contains("| design/a.dwg | frameMs | 10 | 11 | Regress |", md); // +10% > 5%
        Assert.Contains("REGRESS=1 IMPROVE=0 TARGET_MISS=0", md);
    }

    [Fact]
    public void Cli_CompareArgErrors_Exit2()
    {
        string[][] cases =
        {
            new[] { "--compare" }, // 缺 --baseline
            new[] { "--baseline", "b.json", "--compare" }, // 无 current 来源（非运行模式）
            new[] { "--baseline", "b.json", "--compare", "--compare-current", "c.json", "--write-baseline", "w.json" }, // 互斥
            new[] { "--baseline", "b.json", "--compare-current", "c.json", "--tolerance", "1001" }, // 越界
            new[] { "--baseline", "b.json", "--compare-current", "c.json", "--tolerance", "-1" }, // 越界
            new[] { "--baseline", "b.json" }, // --baseline 无 --compare/--compare-current
            new[] { "--baseline", "b.json", "--compare-current", "c.json", "--synth", "20k" }, // 纯对比不跑基准
            new[] { "--compare-current", "c.json" }, // 缺 --baseline
            new[] { "--tolerance", "30" }, // tolerance 需对比模式
            new[] { "--reserialize", "a.json", "b.json", "--baseline", "x.json", "--compare" }, // reserialize 互斥
        };
        foreach (string[] args in cases)
            Assert.Equal(2, Program.Run(args));
    }

    [Fact]
    public void Cli_MissingBaselineFile_ExitNonZero()
    {
        int rc = Program.Run(new[]
        {
            "--baseline", Path.Combine(_root, "nope.json"),
            "--compare-current", Path.Combine(_root, "also-nope.json"),
        });
        Assert.NotEqual(0, rc); // IO 错误非 0（判定结果才恒 0）
    }
}
