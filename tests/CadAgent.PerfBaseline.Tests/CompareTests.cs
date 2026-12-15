using CadAgent.PerfBaseline;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>
/// Task 2 非门禁基线对比（spec §7.2）：Judge 容差判定（双侧边界含等号 → Pass，
/// 「恶化/改善 &gt; tolerance」严格比较，与 spec §7.2 表一致）、
/// CompareEntries New/Missing/Info 分支 + TargetMiss 并行标志（spec §2.2 严格 &lt; 目标、
/// §7.2 不覆盖判定）、BuildReport markdown 表与汇总行、快照暖口径（ToEntry）、
/// 反斜杠键基线归一后仍可匹配、CLI --compare/--compare-current/--tolerance/--write-baseline 参数面。
/// 每条断言均钉住一个具体分支：删除对应分支（改判断符/去掉一个 return/漏一段循环）即失败。
/// </summary>
public class CompareTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "compare-tests-" + Guid.NewGuid().ToString("N"));

    public CompareTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // ---- 快照口径（spec §2.2：判定用暖值）----

    [Fact]
    public void ToEntry_SnapshotColumnsUseWarmCaliberForJudging()
    {
        var m = new Metrics { SnapshotMs = 603, SnapshotWarmMs = 192, Sha256 = Sha256 };
        var e = m.ToEntry();
        Assert.Equal(192, e.SnapshotMs);      // 判定列 = 暖 min-of-2
        Assert.Equal(603, e.SnapshotColdMs);  // 冷首渲 = 仅记录
        Assert.Equal(Sha256, e.Sha256);       // 内容指纹必须进入对比契约
    }

    private const string Sha256 = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    private static BaselineEntry Entry(double frame = 10, double hit = 1, double refined = 100, double snap = 100, double snapCold = 200,
        string? sha256 = Sha256) =>
        new("d", "drawing", 1, 1, frame, hit, refined, snap, snapCold, 50, 1, 1, 1, 1, 1, sha256);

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
        // 4 个新增可空诊断字段取已测值：Missing 行 Before 均非空（断言口径）；未测→null 由 SnapshotSegmentTests 钉。
        var current = Entry() with { SnapshotCropMs = 1, SnapshotDrawMs = 1, SnapshotEncodeMs = 1, MaxInsertDepth = 1 };
        // before=null 判定写死（L4，按 Compare.cs 实际语义）：4 判定指标=New、7 传统 Info 指标
        //（before 缺失升级 New）、4 可空诊断恒 Info → 11 New / 4 Info；封死 New→Info 变异。
        var created = Compare.CompareEntries(null, current, 20);
        Assert.Equal(15, created.Count);
        Assert.Equal(11, created.Count(c => c.Verdict == Verdict.New));
        Assert.Equal(4, created.Count(c => c.Verdict == Verdict.Info));
        Assert.All(created.Where(c => c.Metric is "snapshotCropMs" or "snapshotDrawMs" or "snapshotEncodeMs" or "maxInsertDepth"),
            c => Assert.Equal(Verdict.Info, c.Verdict)); // 可空诊断字段（分段/深度）恒 Info
        Assert.All(created.Where(c => c.Metric is not ("snapshotCropMs" or "snapshotDrawMs" or "snapshotEncodeMs" or "maxInsertDepth")),
            c => Assert.Equal(Verdict.New, c.Verdict)); // 判定 + 传统 Info 指标全为 New
        Assert.All(Compare.CompareEntries(current, null!, 20),
            c => Assert.Equal(Verdict.Missing, c.Verdict));
        Assert.Equal(15, Compare.CompareEntries(null, current, 20).Count); // 15 个指标全列出
        Assert.All(Compare.CompareEntries(current, null!, 20), c => Assert.Null(c.After));
        Assert.All(Compare.CompareEntries(current, null!, 20), c => Assert.NotNull(c.Before));
    }

    [Fact]
    public void CompareEntries_TargetMissIsFlaggedOnJudgedMetrics()
    {
        var current = Entry(frame: 60, hit: 3, refined: 200, snap: 200); // 四个判定指标全部超绝对目标
        var result = Compare.CompareEntries(Entry(), current, 20);
        // spec §7.2：TARGET_MISS 不覆盖判定 —— 标志置位且容差 Verdict（此处全为 Regress）保留。
        foreach (string m in new[] { "frameMs", "hitPerItemMs", "refinedMs", "snapshotMs" })
        {
            MetricComparison c = result.First(x => x.Metric == m);
            Assert.True(c.TargetMiss, m);
            Assert.Equal(Verdict.Regress, c.Verdict); // 10→60、1→3、100→200、100→200 均 >+20%
        }
        Assert.All(result.Where(c => c.Metric is not ("frameMs" or "hitPerItemMs" or "refinedMs" or "snapshotMs")),
            c => Assert.False(c.TargetMiss)); // 非判定指标（含 snapshotColdMs=200）不标目标
    }

    [Fact]
    public void CompareEntries_TargetBoundaryEqualIsTargetMiss()
    {
        // spec §2.2 硬目标为严格「< target」：after == target（50/2/150/150）即未达 → TargetMiss。
        var result = Compare.CompareEntries(Entry(), Entry(frame: 50, hit: 2, refined: 150, snap: 150), 20);
        foreach (string m in new[] { "frameMs", "hitPerItemMs", "refinedMs", "snapshotMs" })
            Assert.True(result.First(c => c.Metric == m).TargetMiss, m);
    }

    [Fact]
    public void CompareEntries_JustBelowTargetIsNotMiss()
    {
        // 紧贴目标下方（epsilon 外）→ 达标；与相等分支共同钉死比较符方向。
        var result = Compare.CompareEntries(Entry(), Entry(frame: 49.999, hit: 1.999, refined: 149.999, snap: 149.999), 20);
        Assert.All(result, c => Assert.False(c.TargetMiss));
    }

    [Fact]
    public void CompareEntries_TargetMissDoesNotMaskPass()
    {
        // 未超容差但超绝对目标 → Verdict=Pass 与 TargetMiss=true 并存（旧实现会被覆盖成 TargetMiss 判定值）。
        var result = Compare.CompareEntries(Entry(refined: 200), Entry(refined: 200), 20);
        MetricComparison c = result.First(x => x.Metric == "refinedMs");
        Assert.Equal(Verdict.Pass, c.Verdict);
        Assert.True(c.TargetMiss);
    }

    [Theory]
    [InlineData(149.9999999995, true)]  // target-0.5e-9：比较器 epsilon 余量内，仍算未达
    [InlineData(149.999999998, false)]  // target-2e-9：epsilon 外，不算未达
    public void CompareEntries_TargetEpsilonBoundary_IsPinned(double snapshotWarm, bool miss)
    {
        var result = Compare.CompareEntries(Entry(), Entry(snap: snapshotWarm), 20);
        Assert.Equal(miss, result.Single(c => c.Metric == "snapshotMs").TargetMiss);
    }

    [Fact]
    public void Status_WarmSnapshotUnderTarget_ColdOverTargetStillPasses_AndRecordMetricsStayInfo()
    {
        var m = new Metrics
        {
            Name = "status", Kind = "drawing", Targets = true,
            InteractiveFrameMs = 10, HitMedianPerCallMs = 0.1, RefinedFrameMs = 20,
            SnapshotColdMs = 600, SnapshotMs = 100, SnapshotWarmMs = 100,
            InteractiveRebuildMedianMs = 900, InteractiveRebuildRebuilt = true,
            HashRepeatMs = 800, SourceUntouched = true, NoSourceReread = true,
        };
        string status = Program.Status(m);
        Assert.Contains("snapshot PASS", status);
        Assert.DoesNotContain("snapshot TARGET", status);
        Assert.Contains("rebuild INFO", status);
        Assert.Contains("hashRepeat INFO", status);
        Assert.DoesNotContain("rebuild TARGET", status);
        Assert.DoesNotContain("hashRepeat TARGET", status);
    }

    [Fact]
    public void CompareEntries_RebuildIsInfoOnly()
    {
        var result = Compare.CompareEntries(Entry(), Entry() with { RebuildMs = 500 }, 20);
        Assert.All(result.Where(c => c.Metric == "rebuildMs"), c => Assert.Equal(Verdict.Info, c.Verdict));
        foreach (string m in new[] { "snapshotColdMs", "loadMs", "buildMs", "indexMs", "hashMs", "memoryMb" })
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
        Assert.Contains("| design/a.dwg | snapshotMs | 100 | 200 | Regress+TARGET_MISS |", r.Markdown);
        Assert.Contains("| gone.dwg | frameMs | 10 | - | Missing |", r.Markdown);
        Assert.Contains("| new.dwg | frameMs | - | 10 | New |", r.Markdown);
        Assert.Equal("REGRESS=2 IMPROVE=1 TARGET_MISS=1", r.SummaryLine); // snapshotMs 100→200 既 Regress 又 TargetMiss
        Assert.Equal(15, r.Missing); // 计数口径=行（每图 15 指标），非图数
    }

    [Fact]
    public void BuildReport_TargetMissCoexistsWithRegress()
    {
        // spec §7.2：TARGET_MISS 不覆盖判定 —— 同一指标既超容差又超绝对目标时两者同时入账
        // （refined 100→200：>+20% 为 Regress，且 200 ≥ 目标 150 为 TARGET_MISS）。
        var r = Compare.BuildReport(Bf(("a", Entry(refined: 100))), Bf(("a", Entry(refined: 400))), 20);
        Assert.Contains("| a | refinedMs | 100 | 400 | Regress+TARGET_MISS |", r.Markdown);
        Assert.Equal("REGRESS=1 IMPROVE=0 TARGET_MISS=1", r.SummaryLine);
        Assert.Equal(1, r.Regress);
        Assert.Equal(1, r.TargetMiss);
    }

    [Fact]
    public void BuildReport_ChangedSha_EmitsContentMismatchAndSuppressesTimingVerdicts()
    {
        var baseline = Bf(("design/a.dwg", Entry(frame: 10, sha256: Sha256)));
        var current = Bf(("design/a.dwg", Entry(frame: 20, hit: 0.5, sha256: new string('F', 64))));
        var r = Compare.BuildReport(baseline, current, 20);

        Assert.Equal(0, r.Regress);
        Assert.Equal(0, r.Improve);
        Assert.Equal(0, r.TargetMiss);
        Assert.Contains("CONTENT_MISMATCH=1", r.SummaryLine);
        Assert.Contains("| design/a.dwg | sha256 |", r.Markdown);
        Assert.Contains("CONTENT_MISMATCH", r.Markdown);
        Assert.DoesNotContain("frameMs", r.Markdown);
        Assert.DoesNotContain("hitPerItemMs", r.Markdown);
    }

    [Fact]
    public void BuildReport_MissingSha_FailsClosedWithoutTimingVerdicts()
    {
        var r = Compare.BuildReport(Bf(("a", Entry(sha256: null))), Bf(("a", Entry(sha256: null))), 20);
        Assert.Equal(0, r.Regress);
        Assert.Equal(0, r.Improve);
        Assert.Contains("CONTENT_MISMATCH=1", r.SummaryLine);
        Assert.DoesNotContain("frameMs", r.Markdown);
    }

    [Theory]
    [InlineData("machineTag")]
    [InlineData("framework")]
    [InlineData("samples")]
    public void BuildReport_EnvironmentMismatch_IsObservationOnlyAndKeepsTimingVerdicts(string field)
    {
        var baseline = Bf(("a", Entry(frame: 10)));
        BaselineFile current = field switch
        {
            "machineTag" => baseline with { MachineTag = "other-machine" },
            "framework" => baseline with { Framework = "net9" },
            _ => baseline with { Samples = 5 },
        };
        current = current with { Drawings = new Dictionary<string, BaselineEntry>(current.Drawings, StringComparer.Ordinal) };
        current.Drawings["a"] = Entry(frame: 20);
        var r = Compare.BuildReport(baseline, current, 20);

        Assert.Equal(1, r.Regress); // 环境差异不阻断计时判定
        Assert.Contains($"ENV_MISMATCH={field}", r.SummaryLine);
        Assert.Contains($"| * | {field} |", r.Markdown);
        Assert.Contains("| a | frameMs | 10 | 20 | Regress |", r.Markdown);
        Assert.DoesNotContain("CONTENT_MISMATCH", r.SummaryLine);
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
               "loadMs":1,"buildMs":1,"indexMs":1,"hashMs":1,"memoryMb":1,"sha256":"0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF"}}}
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
    public void Cli_CompareCurrent_ContentAndEnvironmentMismatch_Exit0_AndWritesObservations()
    {
        string b = Path.Combine(_root, "b.json"), c = Path.Combine(_root, "c.json"), o = Path.Combine(_root, "cmp.md");
        var baseline = Bf(("design/a.dwg", Entry(frame: 10)));
        var current = baseline with { MachineTag = "other-machine", Framework = "net9", Samples = 5 };
        current = current with { Drawings = new Dictionary<string, BaselineEntry>(current.Drawings, StringComparer.Ordinal) };
        current.Drawings["design/a.dwg"] = Entry(frame: 20, sha256: new string('F', 64));
        System.IO.File.WriteAllText(b, System.Text.Json.JsonSerializer.Serialize(baseline, BaselineJson.Options));
        System.IO.File.WriteAllText(c, System.Text.Json.JsonSerializer.Serialize(current, BaselineJson.Options));

        int rc = Program.Run(new[] { "--baseline", b, "--compare-current", c, "--out", o });

        Assert.Equal(0, rc); // 内容/环境观察与计时判定均不设退出门禁
        string md = System.IO.File.ReadAllText(o);
        Assert.Contains("CONTENT_MISMATCH=1", md);
        Assert.Contains("ENV_MISMATCH=machineTag+framework+samples", md);
        Assert.DoesNotContain("frameMs", md); // SHA 不同时不产生计时行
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
