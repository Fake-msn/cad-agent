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

/// <summary>对拍验收：5 判据通过/失败判别力（含 C2/C4/C5 失败分支负例与 C3 对样本差异）。</summary>
public class BaseDrawingVerifierTests
{
    private static string WriteDwg(Action<CadDocument> populate)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        populate(doc);
        string p = Path.Combine(Path.GetTempPath(), $"base-verify-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(p)) new DwgWriter(fs, doc).Write();
        return p;
    }

    private static BaseRuleSet Rules() => BaseRuleLoader.LoadYaml(
        "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");

    [Fact]
    public void Verify_BuiltHost_AllCriteriaPass()
    {
        string arch = WriteDwg(d => { d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) }); d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) }); d.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) }); });
        string host = Path.Combine(Path.GetTempPath(), $"base-vhost-{Guid.NewGuid():N}.dwg");
        try
        {
            BaseDrawingBuilder.Build(arch, host, Rules());
            var report = BaseDrawingVerifier.Verify(host, arch, null, Rules());
            Assert.All(report.Criteria, c => Assert.True(c.Passed, c.Name + " " + c.Summary));
            Assert.Empty(report.Diffs);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Verify_WithDifferentRules_DetectsMissingOverride()
    {
        string arch = WriteDwg(d => { d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) }); d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) }); });
        string host = Path.Combine(Path.GetTempPath(), $"base-vhost2-{Guid.NewGuid():N}.dwg");
        try
        {
            BaseDrawingBuilder.Build(arch, host, Rules());
            // 校验时用更宽的规则（A-*→hide）：宿主缺这些覆盖层
            var wider = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-*\"\n    action: hide\n");
            var report = BaseDrawingVerifier.Verify(host, arch, null, wider);
            Assert.False(report.Criteria.Single(c => c.Name == "C1-overrides-complete").Passed);
            Assert.NotEmpty(report.Diffs);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Verify_C3_AgainstSample_ReportsHiddenSetDiff()
    {
        string arch = WriteDwg(d => { d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) }); d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) }); });
        string host = Path.Combine(Path.GetTempPath(), $"base-vhost3-{Guid.NewGuid():N}.dwg");
        string sample = WriteDwg(d =>
        {
            var w = new Layer("X$0$A-WALL") { Color = new Color(8) }; d.Layers.Add(w);
            var h = new Layer("X$0$A-ANNO-TEXT") { Color = new Color(8) }; h.IsOn = false; d.Layers.Add(h);
        });
        try
        {
            BaseDrawingBuilder.Build(arch, host, Rules());
            var report = BaseDrawingVerifier.Verify(host, arch, sample, Rules());
            // 规则与样本一致（A-WALL gray / A-ANNO-TEXT hide）→ C3 过
            Assert.True(report.Criteria.Single(c => c.Name == "C3-hidden-set-vs-sample").Passed);
            // 用不同规则（全灰）对拍 → C3 必红并列出差异层
            var allGray = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules: []\n");
            string host2 = Path.Combine(Path.GetTempPath(), $"base-vhost4-{Guid.NewGuid():N}.dwg");
            try
            {
                BaseDrawingBuilder.Build(arch, host2, allGray);
                var r2 = BaseDrawingVerifier.Verify(host2, arch, sample, allGray);
                Assert.False(r2.Criteria.Single(c => c.Name == "C3-hidden-set-vs-sample").Passed);
                Assert.Contains(r2.Diffs, d => d.Contains("A-ANNO-TEXT", StringComparison.Ordinal));
            }
            finally { File.Delete(host2); }
        }
        finally { File.Delete(arch); File.Delete(host); File.Delete(sample); }
    }

    // ---- 合并前补测（ISTQB I1）：C2/C4/C5 失败分支零测试补负例 ----
    // 每例单点故障（合格宿主骨架仅注入一处偏差），断言：目标判据红 + diffs 含该分支唯一产出子串
    // （对照 BaseDrawingVerifier.cs 各分支产出文本，删/改对应分支即红）+ 其余判据绿（判别力隔离）。

    /// <summary>合格宿主骨架（同 Build 构造口径）：AC1027 + 未解析 XREF + 1 INSERT + 全量覆盖层；
    /// 负例经 xrefPathOverride/version/plainBlock 注入 C5 单点故障。</summary>
    private static CadDocument ValidHostDoc(string archPath, BaseRuleSet rules,
        string? xrefPathOverride = null, ACadVersion version = ACadVersion.AC1027, bool plainBlock = false)
    {
        CadDocument arch;
        using (var r = new DwgReader(archPath)) arch = r.Read();
        var archLayers = arch.Layers.Select(l => l.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var plan = BaseDrawingBuilder.PlanLayers(archLayers, rules, new List<string>());
        string xrefPath = xrefPathOverride ?? Path.GetFullPath(archPath);
        var doc = new CadDocument();
        doc.Header.Version = version;
        BlockRecord xref;
        if (plainBlock)
        {
            xref = new BlockRecord(BaseDrawingBuilder.DefaultXrefName);
            xref.BlockEntity!.XRefPath = xrefPath;   // 探针实证：普通块手工挂 XRefPath 写读回保留、flags 无 XRef
        }
        else
        {
            xref = new BlockRecord(BaseDrawingBuilder.DefaultXrefName, xrefPath, isOverlay: false);
        }
        doc.BlockRecords.Add(xref);
        doc.Entities.Add(new Insert(xref) { InsertPoint = new XYZ(0, 0, 0) });
        foreach (var item in plan)
        {
            var l = new Layer($"{BaseDrawingBuilder.DefaultXrefName}|{item.ArchLayer}") { Color = new Color(BaseDrawingBuilder.GrayIndex) };
            if (item.Action == BaseAction.Hide) { l.IsOn = false; l.PlotFlag = false; l.Flags = LayerFlags.Frozen; }
            doc.Layers.Add(l);
        }
        return doc;
    }

    private static string SaveHost(string prefix, CadDocument doc)
    {
        string p = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(p)) new DwgWriter(fs, doc).Write();
        return p;
    }

    private static string TwoLayerArch() => WriteDwg(d =>
    {
        d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
        d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
    });

    [Fact]
    public void Verify_HostGrayOverrideWrongColor_FailsC2Only()
    {
        string arch = TwoLayerArch();
        var doc = ValidHostDoc(arch, Rules());
        doc.Layers.First(l => l.Name == "BASEARCH|A-WALL").Color = new Color(2);   // 灰层错色（≠8）
        string host = SaveHost("base-vneg-c2", doc);
        try
        {
            var report = BaseDrawingVerifier.Verify(host, arch, null, Rules());
            Assert.False(report.Criteria.Single(c => c.Name == "C2-kept-layers-gray").Passed);
            Assert.Contains(report.Diffs, d => d == "C2 not gray: BASEARCH|A-WALL");   // C2 分支唯一产出子串
            Assert.Single(report.Diffs);
            Assert.True(report.Criteria.Single(c => c.Name == "C1-overrides-complete").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C4-single-insert").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C5-xref-record-valid").Passed);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Verify_TwoModelInserts_FailsC4Only()
    {
        string arch = TwoLayerArch();
        var doc = ValidHostDoc(arch, Rules());
        doc.Entities.Add(new Insert(doc.BlockRecords.First(b => b.Name == "BASEARCH")) { InsertPoint = new XYZ(10, 0, 0) });   // 模型空间第 2 个 INSERT
        string host = SaveHost("base-vneg-c4", doc);
        try
        {
            var report = BaseDrawingVerifier.Verify(host, arch, null, Rules());
            Assert.False(report.Criteria.Single(c => c.Name == "C4-single-insert").Passed);
            Assert.Contains(report.Diffs, d => d == "C4 inserts of BASEARCH=2");   // C4 分支唯一产出子串
            Assert.Single(report.Diffs);
            Assert.True(report.Criteria.Single(c => c.Name == "C1-overrides-complete").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C2-kept-layers-gray").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C5-xref-record-valid").Passed);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Verify_XrefPathMismatch_FailsC5Only()
    {
        string arch = TwoLayerArch();
        string other = WriteDwg(_ => { });   // 另一存在文件：path 逐字不等（File.Exists 仍过）→ 仅等值子句红
        var doc = ValidHostDoc(arch, Rules(), xrefPathOverride: Path.GetFullPath(other));
        string host = SaveHost("base-vneg-c5path", doc);
        try
        {
            var report = BaseDrawingVerifier.Verify(host, arch, null, Rules());
            Assert.False(report.Criteria.Single(c => c.Name == "C5-xref-record-valid").Passed);
            Assert.Contains(report.Diffs, d => d == "C5 xref record invalid (flags/unresolved/path/version)");   // C5 分支唯一产出子串
            Assert.Single(report.Diffs);
            Assert.True(report.Criteria.Single(c => c.Name == "C1-overrides-complete").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C2-kept-layers-gray").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C4-single-insert").Passed);
        }
        finally { File.Delete(arch); File.Delete(other); File.Delete(host); }
    }

    [Fact]
    public void Verify_XrefFlagsLackXRef_FailsC5Only()
    {
        string arch = TwoLayerArch();
        var doc = ValidHostDoc(arch, Rules(), plainBlock: true);   // flags 缺 XRef（path/未解析/版本均合格）
        string host = SaveHost("base-vneg-c5flags", doc);
        try
        {
            var report = BaseDrawingVerifier.Verify(host, arch, null, Rules());
            Assert.False(report.Criteria.Single(c => c.Name == "C5-xref-record-valid").Passed);
            Assert.Contains(report.Diffs, d => d == "C5 xref record invalid (flags/unresolved/path/version)");
            Assert.Single(report.Diffs);
            Assert.True(report.Criteria.Single(c => c.Name == "C1-overrides-complete").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C2-kept-layers-gray").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C4-single-insert").Passed);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Verify_VersionNotAc1024OrAc1027_FailsC5Only()
    {
        string arch = TwoLayerArch();
        var doc = ValidHostDoc(arch, Rules(), version: ACadVersion.AC1018);   // R2004：版本不在 AC1024/AC1027
        string host = SaveHost("base-vneg-c5ver", doc);
        try
        {
            var report = BaseDrawingVerifier.Verify(host, arch, null, Rules());
            Assert.False(report.Criteria.Single(c => c.Name == "C5-xref-record-valid").Passed);
            Assert.Contains(report.Diffs, d => d == "C5 xref record invalid (flags/unresolved/path/version)");
            Assert.Single(report.Diffs);
            Assert.True(report.Criteria.Single(c => c.Name == "C1-overrides-complete").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C2-kept-layers-gray").Passed);
            Assert.True(report.Criteria.Single(c => c.Name == "C4-single-insert").Passed);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }
}
