using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Adapters.Acad;
using CadAgent.Core;
using CSMath;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>--bind 真机：合成建筑图 → TryBind → 原图不变、产物自包含且图层按动作改。
/// 守卫照同目录 live 测试惯例（AcadProbe 四态；AcadLive Collection 串行；不伪造绿）。</summary>
[Trait("Category", "RequiresAutoCAD")]
[Collection("AcadLive")]
public class BaseBindLiveTests : IDisposable
{
    public BaseBindLiveTests()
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

    [LiveLaneSkippableFact]
    public void Bind_RealAutoCad_EditsLayers_SavesCopy_LeavesArchUntouched()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"base-bind-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        doc.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
        doc.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
        doc.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        using (var fs = File.Create(arch)) new DwgWriter(fs, doc).Write();
        string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
        var rules = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
        try
        {
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);
            Assert.True(r.Bound, r.DegradedReason);
            string shaAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            Assert.Equal(shaBefore, shaAfter);                              // 原图未变
            // API 实测（同 BaseDrawingBuilder 惯例）：DwgReader 不 dispose 会持文件句柄（finally 删目录失败）；using 收口。
            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            var wall = back.Layers.Single(l => l.Name == "A-WALL");
            Assert.Equal(8, wall.Color.Index);                              // 灰=color 8
            var anno = back.Layers.Single(l => l.Name == "A-ANNO-TEXT");
            Assert.False(anno.IsOn); Assert.False(anno.PlotFlag); Assert.True((anno.Flags & LayerFlags.Frozen) != 0);
            Assert.DoesNotContain(back.Layers, l => l.Name == "A-DETAIL");  // 真删
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // R8：drop=删对象+删层——drop 层上的 1 个 Line 被真删（对象不存在）且该层不存在；
    // 另一 hide 层照常隐藏；原图 SHA 不变。四道守卫照既有（Trait+AcadLive Collection+SkippableFact+AcadProbe）。
    [LiveLaneSkippableFact]
    public void Bind_DropLayerWithLine_DeletesObjectsAndLayer_LeavesArchUntouched()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"base-bind-drop-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var wallLayer = new Layer("A-WALL") { Color = new Color(2) };
        var annoLayer = new Layer("A-ANNO-TEXT") { Color = new Color(3) };
        var detailLayer = new Layer("A-DETAIL") { Color = new Color(5) };
        doc.Layers.Add(wallLayer);
        doc.Layers.Add(annoLayer);
        doc.Layers.Add(detailLayer);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0), Layer = detailLayer });   // drop 层上的 1 个 Line
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 50, 0), Layer = wallLayer });      // 非 drop 层对象（证真删只动目标层）
        using (var fs = File.Create(arch)) new DwgWriter(fs, doc).Write();
        string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
        var rules = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
        try
        {
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);
            Assert.True(r.Bound, r.DegradedReason);
            Assert.Empty(r.Warnings);                                        // 真删成功→无降级告警
            string shaAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            Assert.Equal(shaBefore, shaAfter);                               // 原图未变
            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            Assert.DoesNotContain(back.Layers, l => l.Name == "A-DETAIL");   // 层被真删
            // 对象被真删：drop 层上 (0,0)-(100,0) 的 Line 不存在，仅剩 A-WALL 的 Line
            var remaining = back.Entities.ToList();
            Assert.Single(remaining);
            var wallLine = Assert.IsType<Line>(remaining[0]);
            Assert.Equal("A-WALL", wallLine.Layer.Name);
            Assert.Equal(50.0, wallLine.EndPoint.Y, 6);
            var anno = back.Layers.Single(l => l.Name == "A-ANNO-TEXT");     // hide 层照常隐藏
            Assert.False(anno.IsOn); Assert.False(anno.PlotFlag); Assert.True((anno.Flags & LayerFlags.Frozen) != 0);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // Task 8 删除面扩展①：块定义内对象删除——块被引用恰 1 次（单 INSERT）时块内 drop 层对象随层真删。
    // 合成图：匿名块 "$A$TEST"（1 个 INSERT 引用）内 1 条 Line 在 A-DETAIL（块内），另 1 条 Line 在
    // A-DETAIL2（块外对照），A-WALL 1 条 Line（非 drop 对照）→ bind 后：块内 Line 消失（块定义清空）、
    // 块外 drop Line 消失、两 drop 层均不存在（真删成功）、Warnings 空、INSERT 与非 drop 层对象保留、
    // 原图 SHA 不变。四道守卫照既有（Trait+AcadLive Collection+SkippableFact+AcadProbe）。
    [LiveLaneSkippableFact]
    public void Bind_SingleRefBlockDef_DeletesInBlockObjectsAndLayers_LeavesArchUntouched()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"base-bind-blk-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var detailLayer = new Layer("A-DETAIL") { Color = new Color(5) };
        var detail2Layer = new Layer("A-DETAIL2") { Color = new Color(6) };
        var wallLayer = new Layer("A-WALL") { Color = new Color(2) };
        doc.Layers.Add(detailLayer);
        doc.Layers.Add(detail2Layer);
        doc.Layers.Add(wallLayer);
        var anon = new BlockRecord("$A$TEST");
        anon.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = detailLayer });   // 块内 drop 层对象
        doc.BlockRecords.Add(anon);
        doc.Entities.Add(new Insert(anon) { InsertPoint = new XYZ(50, 50, 0) });                                          // 恰 1 次引用
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 50, 0), Layer = detail2Layer }); // 块外 drop 层对象
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 25, 0), Layer = wallLayer });    // 非 drop 层对照
        using (var fs = File.Create(arch)) new DwgWriter(fs, doc).Write();
        string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
        var rules = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-DETAIL\"\n    action: drop\n  - pattern: \"A-DETAIL2\"\n    action: drop\n");
        try
        {
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);
            Assert.True(r.Bound, r.DegradedReason);
            Assert.Empty(r.Warnings);                                        // 两层真删成功→无降级告警
            string shaAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            Assert.Equal(shaBefore, shaAfter);                               // 原图未变
            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            Assert.DoesNotContain(back.Layers, l => l.Name == "A-DETAIL");   // 两 drop 层均被真删
            Assert.DoesNotContain(back.Layers, l => l.Name == "A-DETAIL2");
            var anonBack = back.BlockRecords.Single(b => b.Name == "$A$TEST");
            Assert.Empty(anonBack.Entities);                                 // 块定义内容清空（块内 Line 真删）
            var remaining = back.Entities.ToList();
            Assert.Equal(2, remaining.Count);                                // 块外 drop Line 真删；INSERT 与 A-WALL Line 保留
            Assert.Single(remaining.OfType<Insert>());
            var wallLine = Assert.Single(remaining.OfType<Line>());
            Assert.Equal("A-WALL", wallLine.Layer.Name);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // Task 8 删除面扩展②③：共享块（引用计数>1）不动其内容——块内 drop 层对象保留，该层降级 hide。
    // 合成图：命名块 "SHDBLK" 被 2 个 INSERT 引用，块内 1 条 Line 在 A-DETAIL；A-WALL 1 条 Line（其余
    // 层照常对照）→ bind 后：块内容保留、A-DETAIL 降级 hide（层在：8+关+冻结+不打印）、Warnings 含
    // `drop degraded to hide: A-DETAIL` 与 `shared blocks kept: SHDBLK×2`、A-WALL 照常灰、原图 SHA 不变。
    [LiveLaneSkippableFact]
    public void Bind_SharedBlockDef_KeepsContent_DegradesLayerToHide_LeavesArchUntouched()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"base-bind-shared-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var detailLayer = new Layer("A-DETAIL") { Color = new Color(5) };
        var wallLayer = new Layer("A-WALL") { Color = new Color(2) };
        doc.Layers.Add(detailLayer);
        doc.Layers.Add(wallLayer);
        var shared = new BlockRecord("SHDBLK");
        shared.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = detailLayer });  // 块内 drop 层对象
        doc.BlockRecords.Add(shared);
        doc.Entities.Add(new Insert(shared) { InsertPoint = new XYZ(0, 0, 0) });
        doc.Entities.Add(new Insert(shared) { InsertPoint = new XYZ(100, 0, 0) });   // 2 处引用=共享块
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(0, 25, 0), Layer = wallLayer });    // 其余层照常对照
        using (var fs = File.Create(arch)) new DwgWriter(fs, doc).Write();
        string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
        var rules = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
        try
        {
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);
            Assert.True(r.Bound, r.DegradedReason);
            var warn = Assert.Single(r.Warnings);                                   // 恰 1 条降级告警
            Assert.Contains("drop degraded to hide: A-DETAIL", warn);
            Assert.Contains("shared blocks kept: SHDBLK×2", warn);                  // 降级原因=共享块保留（块名×引用数）
            string shaAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            Assert.Equal(shaBefore, shaAfter);                                      // 原图未变
            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            var det = back.Layers.Single(l => l.Name == "A-DETAIL");                // 降级 hide：层仍在
            Assert.Equal(8, det.Color.Index);
            Assert.False(det.IsOn); Assert.False(det.PlotFlag); Assert.True((det.Flags & LayerFlags.Frozen) != 0);
            var blkBack = back.BlockRecords.Single(b => b.Name == "SHDBLK");
            var blkLine = Assert.Single(blkBack.Entities.OfType<Line>());           // 共享块内容保留
            Assert.Equal("A-DETAIL", blkLine.Layer.Name);
            Assert.Equal(2, back.Entities.OfType<Insert>().Count());                // 2 个 INSERT 均保留
            var wall = back.Layers.Single(l => l.Name == "A-WALL");                 // 其余层照常（gray=color 8）
            Assert.Equal(8, wall.Color.Index);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
