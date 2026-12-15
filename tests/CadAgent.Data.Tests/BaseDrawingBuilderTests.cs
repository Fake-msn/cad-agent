using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Base;
using CSMath;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>引用式底图化引擎：宿主结构、覆盖层属性、drop 降级、中文路径、禁止写回原图、回读校验判别力。</summary>
public class BaseDrawingBuilderTests
{
    // 夹具实测（ACadSharp 3.8.35，探针实证）：DwgReader 不 dispose 会持文件句柄到 GC 终结；
    // 断言逐字不动，Build_UnicodeArchPath 的断言内联 new DwgReader(host).Read() 的句柄在 Debug 下
    // 被局部根到方法末（强制 GC 也收不掉）——该用例清理用尽力删除（其余用例保持严格 File.Delete 兼作泄漏哨兵）。
    private static void DeleteTemp(string path)
    {
        try { File.Delete(path); return; }
        catch (IOException) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        try { File.Delete(path); } catch (IOException) { /* 断言内联 reader 句柄占用：%TEMP% GUID 文件留系统清理 */ }
    }

    private static string WriteArchDwg(string? customPath = null)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        doc.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
        doc.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
        doc.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        string path = customPath ?? Path.Combine(Path.GetTempPath(), $"base-arch-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(path)) new DwgWriter(fs, doc).Write();
        return path;
    }

    private static BaseRuleSet Rules() => BaseRuleLoader.LoadYaml(
        "version: 1\ndefaultAction: gray\nrules:\n" +
        "  - pattern: \"A-ANNO-*\"\n    action: hide\n" +
        "  - pattern: \"A-DETAIL\"\n    action: drop\n");

    [Fact]
    public void Build_CreatesHost_WithXrefAndOverrideLayers_DropDegradesToHide()
    {
        string arch = WriteArchDwg();
        string host = Path.Combine(Path.GetTempPath(), $"base-host-{Guid.NewGuid():N}.dwg");
        try
        {
            var result = BaseDrawingBuilder.Build(arch, host, Rules());
            var back = DwgReader.Read(host);   // 夹具形状实测：静态 Read 内部 using（不泄漏句柄）
            Assert.Equal(ACadVersion.AC1027, back.Header.Version);
            var xr = back.BlockRecords.Single(b => b.Name == "BASEARCH");
            Assert.True((xr.Flags & BlockTypeFlags.XRef) != 0);
            Assert.Empty(xr.Entities);                                        // 未解析引用
            Assert.Equal(Path.GetFullPath(arch), xr.BlockEntity?.XRefPath); // 逐字相等
            Assert.Single(back.Entities.OfType<Insert>(), i => i.Block?.Name == "BASEARCH");

            var wall = back.Layers.Single(l => l.Name == "BASEARCH|A-WALL");
            Assert.Equal(8, wall.Color.Index); Assert.True(wall.IsOn); Assert.True(wall.PlotFlag);
            Assert.Equal(0, (int)(wall.Flags & LayerFlags.Frozen));
            var anno = back.Layers.Single(l => l.Name == "BASEARCH|A-ANNO-TEXT");
            Assert.Equal(8, anno.Color.Index); Assert.False(anno.IsOn); Assert.False(anno.PlotFlag);
            Assert.True((anno.Flags & LayerFlags.Frozen) != 0);
            var dropped = back.Layers.Single(l => l.Name == "BASEARCH|A-DETAIL");
            Assert.False(dropped.IsOn);                                        // 引用式降级为 hide
            Assert.True((dropped.Flags & LayerFlags.Frozen) != 0);
            var item = result.Plan.Single(p => p.ArchLayer == "A-DETAIL");
            Assert.Equal(BaseAction.Drop, item.RequestedAction);
            Assert.Equal(BaseAction.Hide, item.Action);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Build_UnicodeArchPath_SurvivesReadbackValidation()
    {
        string arch = WriteArchDwg(Path.Combine(Path.GetTempPath(), $"建筑底图测试-{Guid.NewGuid():N}.dwg"));
        string host = Path.Combine(Path.GetTempPath(), $"底图宿主-{Guid.NewGuid():N}.dwg");
        try
        {
            var result = BaseDrawingBuilder.Build(arch, host, Rules());   // 内部含回读校验，失败即抛
            Assert.True(File.Exists(host));
            Assert.Equal(Path.GetFullPath(arch), new DwgReader(host).Read().BlockRecords.Single(b => b.Name == "BASEARCH").BlockEntity?.XRefPath);
        }
        finally { File.Delete(arch); DeleteTemp(host); }   // host 被断言内联 reader 占用（见 DeleteTemp）
    }

    [Fact]
    public void Build_OutPathEqualsArch_Throws_NoWriteBack()
    {
        string arch = WriteArchDwg();
        try { Assert.Throws<InvalidOperationException>(() => BaseDrawingBuilder.Build(arch, arch, Rules())); }
        finally { File.Delete(arch); }
    }

    [Fact]
    public void Validator_Ac1018HostWithUnicodePath_ReportsPathMismatch()
    {
        string arch = WriteArchDwg(Path.Combine(Path.GetTempPath(), $"建筑测试-{Guid.NewGuid():N}.dwg"));
        string bad = Path.Combine(Path.GetTempPath(), $"base-bad-{Guid.NewGuid():N}.dwg");
        try
        {
            var doc = new CadDocument();
            doc.Header.Version = ACadVersion.AC1018;                    // 故意 R2004：中文路径会变 ?
            var xref = new BlockRecord("BASEARCH", Path.GetFullPath(arch), isOverlay: false);
            doc.BlockRecords.Add(xref);
            doc.Entities.Add(new Insert(xref) { InsertPoint = new XYZ(0, 0, 0) });
            var l = new Layer("BASEARCH|A-WALL") { Color = new Color(8) };
            doc.Layers.Add(l);
            using (var fs = File.Create(bad)) new DwgWriter(fs, doc).Write();
            var plan = new[] { new BasePlanItem("A-WALL", BaseAction.Gray, BaseAction.Gray, null, false) };
            var errors = BaseDrawingValidator.Validate(bad, Path.GetFullPath(arch), "BASEARCH", plan);
            Assert.Contains(errors, e => e.Contains("version", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(errors, e => e.Contains("path mismatch", StringComparison.OrdinalIgnoreCase));
        }
        finally { File.Delete(arch); File.Delete(bad); }
    }

    [Fact]
    public void Validator_OnDxfFile_FailsReadback()
    {
        string arch = WriteArchDwg();
        string dxf = Path.Combine(Path.GetTempPath(), $"base-dxf-{Guid.NewGuid():N}.dxf");
        try
        {
            var doc = new CadDocument();
            doc.Header.Version = ACadVersion.AC1027;
            using (var fs = File.Create(dxf)) new DxfWriter(fs, doc, false).Write();
            var errors = BaseDrawingValidator.Validate(dxf, Path.GetFullPath(arch), "BASEARCH", Array.Empty<BasePlanItem>());
            Assert.NotEmpty(errors);
        }
        finally { File.Delete(arch); File.Delete(dxf); }
    }
}
