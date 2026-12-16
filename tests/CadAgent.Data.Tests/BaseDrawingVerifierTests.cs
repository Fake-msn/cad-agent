using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Base;
using CSMath;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>对拍验收：5 判据通过/失败判别力（含 C3 对样本差异）。</summary>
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
    public void Verify_WithDifferentRules_DetectsMissingOverride_And_NonGray()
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
}
