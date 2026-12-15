using CadAgent.PerfBaseline;
using CadAgent.View.Rendering;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>切片 #4 Task 5：分段指标 ToEntry 映射 / 旧基线缺字段=N/A / Compare 15 指标与可空语义 /
/// ComputeMaxInsertDepth 合成已知图计数（spec §5.4）。</summary>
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
        // 具名参数（L9）：BaselineEntry 16 必选参 + 4 可空诊断参，逐名落位去魔法序。
        var current = new BaselineEntry(
            Name: "d", Kind: "drawing", SourceBytes: 1, ItemCount: 1,
            FrameMs: 10, HitPerItemMs: 1, RefinedMs: 100, SnapshotMs: 100, SnapshotColdMs: 200,
            RebuildMs: 50, LoadMs: 1, BuildMs: 1, IndexMs: 1, HashMs: 1, MemoryMb: 1, Sha256: Sha256,
            SnapshotCropMs: 12, SnapshotDrawMs: 900, SnapshotEncodeMs: 80, MaxInsertDepth: 2);
        var legacy = current with { SnapshotCropMs = null, SnapshotDrawMs = null, SnapshotEncodeMs = null, MaxInsertDepth = null };

        var rows = Compare.CompareEntries(legacy, current, 20);
        Assert.Equal(15, rows.Count);
        var segment = rows.Where(r => r.Metric is "snapshotCropMs" or "snapshotDrawMs" or "snapshotEncodeMs" or "maxInsertDepth").ToList();
        Assert.Equal(4, segment.Count);
        Assert.All(segment, r => Assert.Equal(Verdict.Info, r.Verdict)); // 旧基线缺字段：只记录，不判 Regress/Improve
        Assert.DoesNotContain(rows, r => r.Verdict is Verdict.Regress or Verdict.Improve);
    }

    // ---- spec §5.4：expandedItems/maxInsertDepth 对合成已知图计数正确（ComputeMaxInsertDepth 直钉）----

    private static RenderItem Item(string handle, IReadOnlyList<string>? chain) => new(
        RenderKind.Line, new[] { (0.0, 0.0), (1.0, 1.0) }, "0", 0xFFFFFF, null, 0, 0, handle,
        ParentInsertChain: chain);

    [Fact]
    public void ComputeMaxInsertDepth_EmptyList_IsZero()
    {
        Assert.Equal(0, RenderItemMetrics.ComputeMaxInsertDepth(Array.Empty<RenderItem>()));
    }

    [Fact]
    public void ComputeMaxInsertDepth_NoChain_IsZero()
    {
        var items = new[] { Item("a", null), Item("b", Array.Empty<string>()) };
        Assert.Equal(0, RenderItemMetrics.ComputeMaxInsertDepth(items));
    }

    [Fact]
    public void ComputeMaxInsertDepth_MixedChainLengths_TakesMax()
    {
        var items = new[]
        {
            Item("a", new[] { "1" }),          // 链长 1
            Item("b", new[] { "1", "2" }),      // 链长 2
            Item("c", null),                    // 无链 0
        };
        Assert.Equal(2, RenderItemMetrics.ComputeMaxInsertDepth(items));
    }

    [Fact]
    public void ComputeMaxInsertDepth_AllDepthTwo_IsTwo()
    {
        var items = new[]
        {
            Item("a", new[] { "1", "2" }),
            Item("b", new[] { "3", "4" }),
        };
        Assert.Equal(2, RenderItemMetrics.ComputeMaxInsertDepth(items));
    }
}
