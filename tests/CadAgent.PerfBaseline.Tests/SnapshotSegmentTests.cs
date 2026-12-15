using CadAgent.PerfBaseline;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>切片 #4 Task 5：分段指标 ToEntry 映射 / 旧基线缺字段=N/A / Compare 15 指标与可空语义。</summary>
public class SnapshotSegmentTests
{
    private const string Sha256 = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    [Fact]
    public void ToEntry_SegmentFields_MapWhenMeasured_AndStayNullWhenUnmeasured()
    {
        var measured = new Metrics { SnapshotCropMs = 12, SnapshotDrawMs = 900, SnapshotEncodeMs = 80, MaxInsertDepth = 2, Sha256 = Sha256 };
        var e = measured.ToEntry();
        Assert.Equal(12, e.SnapshotCropMs);
        Assert.Equal(900, e.SnapshotDrawMs);
        Assert.Equal(80, e.SnapshotEncodeMs);
        Assert.Equal(2, e.MaxInsertDepth);

        var unmeasured = new Metrics { Sha256 = Sha256 }.ToEntry(); // 默认 -1 哨兵
        Assert.Null(unmeasured.SnapshotCropMs);
        Assert.Null(unmeasured.SnapshotDrawMs);
        Assert.Null(unmeasured.SnapshotEncodeMs);
        Assert.Null(unmeasured.MaxInsertDepth);
    }

    [Fact]
    public void ReadSummary_LegacyEntryWithoutSegmentFields_LeavesThemNull()
    {
        const string legacy =
            """
            {"schemaVersion":1,"machineTag":"m","capturedAtUtc":"2026-12-15T00:00:00Z","framework":"net8","os":"win","samples":3,
                "drawings":{"a.dwg":{"name":"a","kind":"drawing","sourceBytes":1,"itemCount":1,"frameMs":1,"hitPerItemMs":1,
                "refinedMs":1,"snapshotMs":1,"snapshotColdMs":1,"rebuildMs":1,"loadMs":1,"buildMs":1,"indexMs":1,"hashMs":1,
                "memoryMb":1,"sha256":null}}}
            """;
        var file = BaselineJson.ReadSummary(legacy, "test");
        var entry = file.Drawings["a.dwg"];
        Assert.Null(entry.SnapshotCropMs);
        Assert.Null(entry.SnapshotDrawMs);
        Assert.Null(entry.SnapshotEncodeMs);
        Assert.Null(entry.MaxInsertDepth);
    }

    [Fact]
    public void CompareEntries_IncludesFifteenMetrics_AndNullSegmentsNeverJudge()
    {
        var current = new BaselineEntry("d", "drawing", 1, 1, 10, 1, 100, 100, 200, 50, 1, 1, 1, 1, 1, Sha256,
            SnapshotCropMs: 12, SnapshotDrawMs: 900, SnapshotEncodeMs: 80, MaxInsertDepth: 2);
        var legacy = current with { SnapshotCropMs = null, SnapshotDrawMs = null, SnapshotEncodeMs = null, MaxInsertDepth = null };

        var rows = Compare.CompareEntries(legacy, current, 20);
        Assert.Equal(15, rows.Count);
        var segment = rows.Where(r => r.Metric is "snapshotCropMs" or "snapshotDrawMs" or "snapshotEncodeMs" or "maxInsertDepth").ToList();
        Assert.Equal(4, segment.Count);
        Assert.All(segment, r => Assert.Equal(Verdict.Info, r.Verdict)); // 旧基线缺字段：只记录，不判 Regress/Improve
        Assert.DoesNotContain(rows, r => r.Verdict is Verdict.Regress or Verdict.Improve);
    }
}
