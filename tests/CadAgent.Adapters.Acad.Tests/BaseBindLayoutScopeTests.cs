using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadAgent.Core;
using CSMath;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 删除面扩展（Task 8）计数**范围**的覆盖：非活动布局的 INSERT 不进引用计数。
/// 夹具绕开"哪个布局是活动的"这个不确定性——**每个纸面布局各放 1 个 BLK-X 的 INSERT**：
/// 正确实现只计活动布局那 1 个 → 计数==1 → 块定义内目标层实体被删、层可删；
/// 若实现把非活动布局也计入 → 计数≥2 → 共享块保留 → 层删不动降级 hide → live 用例必红。
/// 另含一条离线用例锁夹具形状（写 DWG 再读回，不启 AutoCAD）。
/// </summary>
[Trait("Category", "RequiresAutoCAD")]
[Collection("AcadLive")]
public class BaseBindLayoutScopeTests : IDisposable
{
    public BaseBindLayoutScopeTests()
    {
        // T9 复审第二轮结构性守卫：真机类**显式**声明需要真实 COM 激活（Dispose 还原 fail-loud）。
        AcadRuntime.CreateComInstance = TestComActivationGuard.AllowRealComActivation();
        // T9 复审第三轮 Important-2：真机类同时显式声明「真实进程启动」与「真实探针求值」。
        AcadRuntime.ProcessLauncher = TestComActivationGuard.AllowRealProcessLaunch();
        TestComActivationGuard.AllowRealProbeActivation();
    }

    public void Dispose()
    {
        // T9 复审第二轮结构性守卫：还原 fail-loud 默认（不得把真实激活泄漏给后续单测）。
        TestComActivationGuard.RestoreFailLoudDefault();
        TestComActivationGuard.RestoreProcessLaunchFailLoudDefault();
        TestComActivationGuard.RestoreProbeFailLoudDefault();
    }

    private const string DropLayer = "A-DETAIL";
    private const string KeepLayer = "A-WALL";
    private const string BlockName = "BLK-X";

    private static IReadOnlyList<Layout> PaperLayouts(CadDocument doc) =>
        doc.Layouts.Where(l => l.IsPaperSpace && l.AssociatedBlock is not null).ToList();

    /// <summary>合成建筑图：模型空间一条 KeepLayer 线；块定义 BLK-X 内一条 DropLayer 线；每个纸面布局各 1 个 BLK-X 的 INSERT（至少 2 个布局）。</summary>
    private static CadDocument BuildFixture()
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var keep = new Layer(KeepLayer) { Color = new Color(2) };
        var drop = new Layer(DropLayer) { Color = new Color(5) };
        doc.Layers.Add(keep);
        doc.Layers.Add(drop);

        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0), Layer = keep });

        var block = new BlockRecord(BlockName);
        doc.BlockRecords.Add(block);
        block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = drop });

        for (int i = 0; PaperLayouts(doc).Count < 2; i++)
            doc.Layouts.Add(new Layout($"LS-SCOPE-{i}"));

        foreach (var layout in PaperLayouts(doc))
            layout.AssociatedBlock!.Entities.Add(new Insert(block) { InsertPoint = new XYZ(0, 0, 0) });
        return doc;
    }

    [Fact]
    public void Fixture_EveryPaperLayoutHasOneInsert_RoundTripsThroughDwg()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"layout-scope-fixture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "fixture.dwg");
        try
        {
            var doc = BuildFixture();
            using (var fs = File.Create(path)) new DwgWriter(fs, doc).Write();

            using var reader = new DwgReader(path);
            var back = reader.Read();
            var papers = PaperLayouts(back);
            Assert.True(papers.Count >= 2, $"纸面布局数 {papers.Count} < 2，夹具无法判别");
            foreach (var layout in papers)
            {
                var inserts = layout.AssociatedBlock!.Entities.OfType<Insert>()
                    .Where(i => string.Equals(i.Block?.Name, BlockName, StringComparison.Ordinal)).ToList();
                Assert.Single(inserts);                                  // 每个纸面布局恰好 1 个 BLK-X
            }
            var blockBack = back.BlockRecords.Single(b => string.Equals(b.Name, BlockName, StringComparison.Ordinal));
            Assert.Contains(blockBack.Entities, e => string.Equals(e.Layer?.Name, DropLayer, StringComparison.Ordinal));
            Assert.DoesNotContain(back.Entities.OfType<Insert>(), i =>
                string.Equals(i.Block?.Name, BlockName, StringComparison.Ordinal));   // 模型空间无 BLK-X
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [LiveLaneSkippableFact]
    public void Bind_BlockInsertedInEveryPaperLayout_CountsOnlyActiveOnce_DeletesBlockDefEntities()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"layout-scope-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        try
        {
            var doc = BuildFixture();
            using (var fs = File.Create(arch)) new DwgWriter(fs, doc).Write();
            string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));

            var rules = BaseRuleLoader.LoadYaml(
                "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);

            Assert.True(r.Bound, r.DegradedReason);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("degraded to hide", StringComparison.Ordinal));
            Assert.DoesNotContain(r.Warnings, w => w.Contains("shared blocks kept", StringComparison.Ordinal));
            string shaAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            Assert.Equal(shaBefore, shaAfter);                        // 原图未变

            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            Assert.DoesNotContain(back.Layers, l => string.Equals(l.Name, DropLayer, StringComparison.Ordinal));  // 真删
            var blockBack = back.BlockRecords.Single(b => string.Equals(b.Name, BlockName, StringComparison.Ordinal));
            Assert.DoesNotContain(blockBack.Entities, e =>
                string.Equals(e.Layer?.Name, DropLayer, StringComparison.Ordinal));   // 块定义内目标层实体已删
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ───────── B1：只在非活动布局被引用的块 → 计 0 → 保守跳过；活动布局那个 → 计 1 → 删 ─────────

    private const string BlockA = "BLK-A";
    private const string BlockB = "BLK-B";

    /// <summary>两个纸面布局各放**不同**块的 INSERT：BLK-A 只在第一个布局、BLK-B 只在第二个；两块定义内各有 1 条目标层线。</summary>
    private static CadDocument BuildSplitLayoutFixture()
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var keep = new Layer(KeepLayer) { Color = new Color(2) };
        var drop = new Layer(DropLayer) { Color = new Color(5) };
        doc.Layers.Add(keep);
        doc.Layers.Add(drop);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0), Layer = keep });

        var a = new BlockRecord(BlockA);
        var b = new BlockRecord(BlockB);
        doc.BlockRecords.Add(a);
        doc.BlockRecords.Add(b);
        a.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = drop });
        b.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), Layer = drop });

        for (int i = 0; PaperLayouts(doc).Count < 2; i++)
            doc.Layouts.Add(new Layout($"LS-SPLIT-{i}"));

        var papers = PaperLayouts(doc);
        papers[0].AssociatedBlock!.Entities.Add(new Insert(a) { InsertPoint = new XYZ(0, 0, 0) });
        papers[1].AssociatedBlock!.Entities.Add(new Insert(b) { InsertPoint = new XYZ(0, 0, 0) });
        return doc;
    }

    [Fact]
    public void SplitFixture_EachPaperLayoutHoldsDifferentBlock_RoundTripsThroughDwg()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"split-fixture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "fixture.dwg");
        try
        {
            using (var fs = File.Create(path)) new DwgWriter(fs, BuildSplitLayoutFixture()).Write();
            using var reader = new DwgReader(path);
            var back = reader.Read();
            var papers = PaperLayouts(back);
            Assert.True(papers.Count >= 2);
            Assert.Contains(papers, l => l.AssociatedBlock!.Entities.OfType<Insert>()
                .Any(i => string.Equals(i.Block?.Name, BlockA, StringComparison.Ordinal)));
            Assert.Contains(papers, l => l.AssociatedBlock!.Entities.OfType<Insert>()
                .Any(i => string.Equals(i.Block?.Name, BlockB, StringComparison.Ordinal)));
            foreach (string name in new[] { BlockA, BlockB })
                Assert.Contains(back.BlockRecords.Single(x => string.Equals(x.Name, name, StringComparison.Ordinal)).Entities,
                    e => string.Equals(e.Layer?.Name, DropLayer, StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [LiveLaneSkippableFact]
    public void Bind_BlockReferencedOnlyFromInactiveLayout_IsCountedZeroAndKept_WhileActiveOneIsDeleted()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"split-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        try
        {
            using (var fs = File.Create(arch)) new DwgWriter(fs, BuildSplitLayoutFixture()).Write();
            string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            var rules = BaseRuleLoader.LoadYaml(
                "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);

            Assert.True(r.Bound, r.DegradedReason);
            // 恰一条「0 引用保留」：活动布局那个计 1 被删，非活动布局那个计 0 被保守保留
            var unreferenced = r.Warnings.Where(w => w.Contains("unreferenced blocks kept", StringComparison.Ordinal)).ToList();
            Assert.Single(unreferenced);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("shared blocks kept", StringComparison.Ordinal));
            Assert.Contains(r.Warnings, w => w.Contains("degraded to hide", StringComparison.Ordinal));   // 层删不动→降级
            Assert.Equal(shaBefore, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch))));

            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            Assert.Contains(back.Layers, l => string.Equals(l.Name, DropLayer, StringComparison.Ordinal));   // 层未删
            bool HoldsDrop(string name) => back.BlockRecords.Single(x => string.Equals(x.Name, name, StringComparison.Ordinal))
                .Entities.Any(e => string.Equals(e.Layer?.Name, DropLayer, StringComparison.Ordinal));
            // 恰好一块被清空、另一块保留；且保留的那块就是警告里点名的那块
            Assert.True(HoldsDrop(BlockA) ^ HoldsDrop(BlockB), "应恰一块保留目标层实体");
            string kept = HoldsDrop(BlockA) ? BlockA : BlockB;
            Assert.Contains(kept, unreferenced[0], StringComparison.Ordinal);   // 警告点名的那块=保留的那块
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ───────── B2：嵌套 INSERT 按直接引用计 1（外层多实例不传递展开）─────────

    private const string BlockOuter = "BLK-OUT";
    private const string BlockInner = "BLK-IN";

    /// <summary>模型空间插 2 个 BLK-OUT；BLK-OUT 定义内含 1 条目标层线 + 1 个 BLK-IN 的 INSERT；BLK-IN 定义内 1 条目标层线。</summary>
    private static CadDocument BuildNestedFixture()
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var keep = new Layer(KeepLayer) { Color = new Color(2) };
        var drop = new Layer(DropLayer) { Color = new Color(5) };
        doc.Layers.Add(keep);
        doc.Layers.Add(drop);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0), Layer = keep });

        var inner = new BlockRecord(BlockInner);
        var outer = new BlockRecord(BlockOuter);
        doc.BlockRecords.Add(inner);
        doc.BlockRecords.Add(outer);
        inner.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(5, 0, 0), Layer = drop });
        outer.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(30, 0, 0), Layer = drop });
        outer.Entities.Add(new Insert(inner) { InsertPoint = new XYZ(0, 0, 0) });

        doc.Entities.Add(new Insert(outer) { InsertPoint = new XYZ(0, 0, 0) });
        doc.Entities.Add(new Insert(outer) { InsertPoint = new XYZ(200, 0, 0) });
        return doc;
    }

    [Fact]
    public void NestedFixture_OuterTwiceInModel_InnerOnceInsideOuter_RoundTripsThroughDwg()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"nested-fixture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "fixture.dwg");
        try
        {
            using (var fs = File.Create(path)) new DwgWriter(fs, BuildNestedFixture()).Write();
            using var reader = new DwgReader(path);
            var back = reader.Read();
            Assert.Equal(2, back.Entities.OfType<Insert>()
                .Count(i => string.Equals(i.Block?.Name, BlockOuter, StringComparison.Ordinal)));
            var outerBack = back.BlockRecords.Single(x => string.Equals(x.Name, BlockOuter, StringComparison.Ordinal));
            Assert.Single(outerBack.Entities.OfType<Insert>()
                .Where(i => string.Equals(i.Block?.Name, BlockInner, StringComparison.Ordinal)));
            Assert.Contains(back.BlockRecords.Single(x => string.Equals(x.Name, BlockInner, StringComparison.Ordinal)).Entities,
                e => string.Equals(e.Layer?.Name, DropLayer, StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [LiveLaneSkippableFact]
    public void Bind_NestedInsert_CountsDirectlyWithoutTransitiveExpansion()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"nested-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        try
        {
            using (var fs = File.Create(arch)) new DwgWriter(fs, BuildNestedFixture()).Write();
            string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            var rules = BaseRuleLoader.LoadYaml(
                "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);

            Assert.True(r.Bound, r.DegradedReason);
            // 外层 2 实例 → 共享保留；内层只被外层定义里的 1 个 INSERT 引用 → 直接计数 1 → 删
            Assert.Contains(r.Warnings, w => w.Contains("shared blocks kept: " + BlockOuter + "×2", StringComparison.Ordinal));
            Assert.DoesNotContain(r.Warnings, w => w.Contains("unreferenced blocks kept", StringComparison.Ordinal));
            Assert.Contains(r.Warnings, w => w.Contains("degraded to hide", StringComparison.Ordinal));
            Assert.Equal(shaBefore, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch))));

            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            bool HoldsDrop(string name) => back.BlockRecords.Single(x => string.Equals(x.Name, name, StringComparison.Ordinal))
                .Entities.Any(e => string.Equals(e.Layer?.Name, DropLayer, StringComparison.Ordinal));
            Assert.False(HoldsDrop(BlockInner));   // 内层目标层实体已删（未传递展开成 2）
            Assert.True(HoldsDrop(BlockOuter));    // 外层共享保留
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
