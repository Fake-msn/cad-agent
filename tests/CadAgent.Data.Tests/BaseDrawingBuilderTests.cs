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
            Assert.Equal(8, dropped.Color.Index); Assert.False(dropped.PlotFlag); // 修复轮 1 Minor-3：降级层与 A-ANNO 共用 hide 路径（灰显+不打印）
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

    // ---- 修复轮 1：回读校验判别力补强 ----

    [Fact]
    public void Build_ReadbackValidationFailure_DeletesArtifact_Throws()
    {
        string arch = WriteArchDwg();
        string host = Path.Combine(Path.GetTempPath(), $"base-host-{Guid.NewGuid():N}.dwg");
        BaseDrawingValidator.ValidateOverrideForTests = (_, _, _, _) => new[] { "injected readback failure" };
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() => BaseDrawingBuilder.Build(arch, host, Rules()));
            Assert.Contains("回读校验失败", ex.Message);                        // 失败消息钉口径
            Assert.False(File.Exists(host));                                   // 校验失败即删产物
        }
        finally
        {
            BaseDrawingValidator.ValidateOverrideForTests = null;              // 静态缝复位
            File.Delete(arch); File.Delete(host);
        }
    }

    /// <summary>validator 逐项负例共用计划：单层 A-WALL 灰保留。</summary>
    private static readonly BasePlanItem[] WallGrayPlan =
        { new BasePlanItem("A-WALL", BaseAction.Gray, BaseAction.Gray, null, false) };

    /// <summary>建筑图期望绝对路径（Validator 不触碰建筑图文件，仅比对字符串）。</summary>
    private static string ArchAbsPath() =>
        Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"base-arch-{Guid.NewGuid():N}.dwg"));

    /// <summary>合格宿主骨架（AC1027 + 未解析 XREF + 1 INSERT）；覆盖层由各用例自行添加。</summary>
    private static CadDocument NewHostDoc(string archAbs, out BlockRecord xref)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        xref = new BlockRecord("BASEARCH", archAbs, isOverlay: false);
        doc.BlockRecords.Add(xref);
        doc.Entities.Add(new Insert(xref) { InsertPoint = new XYZ(0, 0, 0) });
        return doc;
    }

    private static Layer WallOverride(Color color) => new("BASEARCH|A-WALL") { Color = color };

    private static string SaveTempDwg(CadDocument doc)
    {
        string path = Path.Combine(Path.GetTempPath(), $"base-neg-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(path)) new DwgWriter(fs, doc).Write();
        return path;
    }

    [Fact]
    public void Validator_MissingXrefBlock_ReportsMissing()
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        doc.Layers.Add(WallOverride(new Color(8)));
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, ArchAbsPath(), "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("xref block 'BASEARCH' missing"));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_XrefFlagsLackXRef_ReportsFlagsError()
    {
        string archAbs = ArchAbsPath();
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var plain = new BlockRecord("BASEARCH");                       // 普通块：无 XRef 标志
        doc.BlockRecords.Add(plain);
        doc.Entities.Add(new Insert(plain) { InsertPoint = new XYZ(0, 0, 0) });
        doc.Layers.Add(WallOverride(new Color(8)));
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("flags lack XRef"));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_ResolvedXrefWithEntities_ReportsUnresolved()
    {
        string archAbs = ArchAbsPath();
        // 夹具实测（ACadSharp 3.8.35）：XREF 标志块内实体写盘/回读不落（探针实证 errors 为空）；
        // 已解析形态「块内实体>0」用普通块承载（回读 Entities.Count=1），钉死 validator 的 unresolved 分支。
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var resolved = new BlockRecord("BASEARCH");
        resolved.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        doc.BlockRecords.Add(resolved);
        doc.Entities.Add(new Insert(resolved) { InsertPoint = new XYZ(0, 0, 0) });
        doc.Layers.Add(WallOverride(new Color(8)));
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("unresolved"));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_TwoModelInserts_ReportsInsertCount()
    {
        string archAbs = ArchAbsPath();
        var doc = NewHostDoc(archAbs, out var xref);
        doc.Entities.Add(new Insert(xref) { InsertPoint = new XYZ(10, 0, 0) });                     // 模型空间第 2 个 INSERT
        doc.Layers.Add(WallOverride(new Color(8)));
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("inserts of BASEARCH=2"));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_OverrideColorNotGray_ReportsColorMismatch()
    {
        string archAbs = ArchAbsPath();
        var doc = NewHostDoc(archAbs, out _);
        doc.Layers.Add(WallOverride(new Color(2)));                    // 错色：≠8
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("color=2 (expected 8)"));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_OverrideFrozenAgainstAction_ReportsFrozenMismatch()
    {
        string archAbs = ArchAbsPath();
        var doc = NewHostDoc(archAbs, out _);
        var l = WallOverride(new Color(8));
        l.Flags = LayerFlags.Frozen;                                   // 冻结与 Gray 动作不符
        doc.Layers.Add(l);
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("frozen mismatch"));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_OverrideOnOffAgainstAction_ReportsIsOnMismatch()
    {
        string archAbs = ArchAbsPath();
        var doc = NewHostDoc(archAbs, out _);
        var l = WallOverride(new Color(8));
        l.IsOn = false;                                                // 开关与 Gray 动作不符
        doc.Layers.Add(l);
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("IsOn="));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_OverridePlotAgainstAction_ReportsPlotFlagMismatch()
    {
        string archAbs = ArchAbsPath();
        var doc = NewHostDoc(archAbs, out _);
        var l = WallOverride(new Color(8));
        l.PlotFlag = false;                                            // 不打印与 Gray 动作不符
        doc.Layers.Add(l);
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("PlotFlag="));
        }
        finally { File.Delete(host); }
    }

    [Fact]
    public void Validator_MissingOverrideLayer_ReportsMissing()
    {
        string archAbs = ArchAbsPath();
        var doc = NewHostDoc(archAbs, out _);                          // 缺 BASEARCH|A-WALL 覆盖层
        string host = SaveTempDwg(doc);
        try
        {
            var errors = BaseDrawingValidator.Validate(host, archAbs, "BASEARCH", WallGrayPlan);
            Assert.Contains(errors, e => e.Contains("override layer missing: BASEARCH|A-WALL"));
        }
        finally { File.Delete(host); }
    }

    // ---- 合并前补测（ISTQB I2）：PlanLayers 冲突告警（conflict:）零断言补强 ----

    [Fact]
    public void PlanLayers_ExactAndGlobBothHit_WarnsConflictAndTakesExact()
    {
        // 同一层被精确 + glob 两条规则命中：warnings 含 conflict:（列全命中并注明取首条），plan 取精确
        var rules = BaseRuleLoader.LoadYaml(
            "version: 1\ndefaultAction: gray\nrules:\n" +
            "  - pattern: \"A-WALL\"\n    action: hide\n" +
            "  - pattern: \"A-*\"\n    action: drop\n");
        var warnings = new List<string>();
        var plan = BaseDrawingBuilder.PlanLayers(new[] { "A-WALL", "A-OTHER" }, rules, warnings);
        var conflict = Assert.Single(warnings);
        Assert.StartsWith("conflict: layer 'A-WALL'", conflict);
        Assert.Contains("matched [A-WALL->Hide, A-*->Drop]", conflict);   // 命中全列（精确在前）
        Assert.EndsWith("-> took 'A-WALL'", conflict);                    // 注明取首条（精确）
        var wall = plan.Single(p => p.ArchLayer == "A-WALL");
        Assert.Equal(BaseAction.Hide, wall.Action);      // 取精确规则，非 glob 的 drop
        Assert.Equal("A-WALL", wall.RulePattern);
        Assert.True(wall.Exact);
        var other = plan.Single(p => p.ArchLayer == "A-OTHER");
        Assert.Equal(BaseAction.Drop, other.RequestedAction);   // 无冲突层照走 glob（requested=drop）
        Assert.Equal(BaseAction.Hide, other.Action);            // drop 降级 hide（引用式口径）
    }
}
