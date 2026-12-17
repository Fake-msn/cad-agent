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
public class BaseBindLayoutScopeTests
{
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

    [SkippableFact]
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
}
