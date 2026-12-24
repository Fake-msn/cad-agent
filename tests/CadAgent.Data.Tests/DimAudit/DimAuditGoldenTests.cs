// T8：端到端 golden（5 真实标本）+ golden 自检。
//
// 对账口径（golden 一次性生成后入库，数字由实测落值、不手改）：
// - 生成链与生产 CLI 同链：标本复制到临时目录 → DrawingSession.Load(copy)（identity-override 炸开等价）
//   + TarchDecodeService.DecodeFile(copy) → DimAuditService.Run(exploded, tarch, ArchRuleSet.Empty, null,
//   "ok", false, [])；样本取排序后前 3 条。
// - 守恒：dimensionCount == ordinary + tarchDimension2 − deduped（5 标本全成立）。
// - TCH_DIMENSION2 量测串：T8 实测 5 标本的 TCH_DIMENSION2 量测串均未解出（上游启发式提取器能力边界，
//   见 spec §3.3/§7 与 plan R-13 T8 修订）→ tarchDimension2 实测 0（5/5 golden 一致，并非手工填写）。
//   Golden_Fixtures_SelfCheck 以实测钉断言 == 0；若上游提取器日后修复，重生成 golden 时此断言应随 golden
//   一并更新。
using CadAgent.Core;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Data;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.DimAudit;

public class DimAuditGoldenTests
{
    /// <summary>golden 标本表（顺序即 golden 文件清单）：定位器缺失返回 null，由 SkippableFact Skip。</summary>
    private static readonly (string Name, Func<string?> Locate)[] Specimens =
    {
        ("arch-s1", CadAgent.Data.Tests.Tarch.TarchSpecimens.ArchS1),
        ("arch-s2", CadAgent.Data.Tests.Tarch.TarchSpecimens.ArchS2),
        ("arch-s3", CadAgent.Data.Tests.Tarch.TarchSpecimens.ArchS3),
        ("elec-tdbe-01", CadAgent.Data.Tests.Tarch.TarchSpecimens.ElecTdbe01),
        ("elec-tdbe-02", CadAgent.Data.Tests.Tarch.TarchSpecimens.ElecTdbe02),
    };

    [Fact]
    public void Golden_Fixtures_SelfCheck()
    {
        foreach (var (name, _) in Specimens)
        {
            var g = DimAuditGolden.Load(name);
            Assert.Equal(name, g.Name);
            Assert.Equal(DimAuditGolden.IdentityOverrideExplode, g.Explode);
            Assert.NotNull(g.DimensionSources);
            Assert.NotNull(g.AnchorSamples);
            Assert.NotNull(g.ChainSamples);
            Assert.InRange(g.AnchorSamples.Count, 0, 3);
            Assert.InRange(g.ChainSamples.Count, 0, 3);
            // 样本数不变式：golden 样本是排序后前 min(总数, 3) 条（ISTQB 加固 I-minor1）。
            Assert.Equal(Math.Min(g.AnchorTotal, 3), g.AnchorSamples.Count);
            Assert.Equal(Math.Min(g.ChainTotal, 3), g.ChainSamples.Count);
            // 守恒：两源去重后计数 == ordinary + tarchDimension2 − deduped
            Assert.Equal(
                g.DimensionCount,
                g.DimensionSources.Ordinary + g.DimensionSources.TarchDimension2 - g.DimensionSources.Deduped);
            // 实测钉（全 5 个 golden）：T8 实测 5 标本 TCH_DIMENSION2 量测串均未解出（上游启发式提取器能力边界，
            // 见 spec §3.3/§7 与 plan R-13 T8 修订）→ tarchDimension2 实测 0。
            // 若上游提取器日后修复，重生成 golden 时此断言应随 golden 一并更新（不手改数字）。
            Assert.Equal(0, g.DimensionSources.TarchDimension2);
        }
    }

    [SkippableFact]
    public void ArchS1_E2E_Vs_Golden() => RunSpecimenAgainstGolden("arch-s1", Specimens[0].Locate());

    [SkippableFact]
    public void ArchS2_E2E_Vs_Golden() => RunSpecimenAgainstGolden("arch-s2", Specimens[1].Locate());

    [SkippableFact]
    public void ArchS3_E2E_Vs_Golden() => RunSpecimenAgainstGolden("arch-s3", Specimens[2].Locate());

    [SkippableFact]
    public void ElecTdbe01_E2E_Vs_Golden() => RunSpecimenAgainstGolden("elec-tdbe-01", Specimens[3].Locate());

    [SkippableFact]
    public void ElecTdbe02_E2E_Vs_Golden() => RunSpecimenAgainstGolden("elec-tdbe-02", Specimens[4].Locate());

    /// <summary>
    /// 单标本 e2e：复制标本到新鲜临时目录（避免在标本目录落 working sidecar）→ 同 golden 生成链跑
    /// DimAuditService.Run → 计数/源计数/截断旗/前 N 条样本逐字段精确对拍（double 同确定性计算，无容差）。
    /// </summary>
    private static void RunSpecimenAgainstGolden(string name, string? specimen)
    {
        Skip.If(specimen is null, $"{name} 标本不在场");
        var golden = DimAuditGolden.Load(name);

        string tmp = Directory.CreateTempSubdirectory("dimaudit-e2e").FullName;
        string copy = Path.Combine(tmp, name + ".dwg");
        File.Copy(specimen!, copy);
        var exploded = DrawingSession.Load(copy);
        var tarch = TarchDecodeService.DecodeFile(copy);
        var view = DimAuditService.Run(exploded, tarch, ArchRuleSet.Empty, null, "ok", false, Array.Empty<string>());

        Assert.Equal("ok", view.Status);
        Assert.Null(view.TarchDecode);
        Assert.Equal(golden.DimensionCount, view.DimensionCount);
        Assert.Equal(golden.DimensionSources, DimAuditGolden.Project(view.DimensionSources));
        Assert.Equal(golden.AnchorTotal, view.AnchorTotal);
        Assert.Equal(golden.AnchorTruncated, view.AnchorTruncated);
        Assert.Equal(golden.ChainTotal, view.ChainTotal);
        Assert.Equal(golden.ChainTruncated, view.ChainTruncated);
        // 异常列表长度 == min(总数, 上限)（AnchorTotal/ChainTotal 为截断前总数）
        Assert.Equal(Math.Min(golden.AnchorTotal, DimAuditLimits.MaxDimAnchorAnomalies), view.AnchorAnomalies.Count);
        Assert.Equal(Math.Min(golden.ChainTotal, DimAuditLimits.MaxDimChainAnomalies), view.ChainAnomalies.Count);

        // anchor 前 N 条：逐字段精确比较（golden 样本是排序后前 3）
        var anchors = DimAuditGolden.ProjectAnchors(view.AnchorAnomalies, golden.AnchorSamples.Count);
        Assert.Equal(golden.AnchorSamples.Count, anchors.Count);
        for (int i = 0; i < golden.AnchorSamples.Count; i++)
        {
            var want = golden.AnchorSamples[i];
            var got = anchors[i];
            Assert.Equal(want.Handle, got.Handle);
            Assert.Equal(want.AnchorWhich, got.AnchorWhich);
            Assert.Equal(want.Kind, got.Kind);
            Assert.Equal(want.Severity, got.Severity);
            Assert.Equal(want.Shown, got.Shown);
            Assert.Equal(want.MeasuredCad, got.MeasuredCad);
            Assert.Equal(want.AxisDriftCad, got.AxisDriftCad);
        }

        // chain 前 N 条：逐字段精确比较 + subHandles 序列相等
        var chains = DimAuditGolden.ProjectChains(view.ChainAnomalies, golden.ChainSamples.Count);
        Assert.Equal(golden.ChainSamples.Count, chains.Count);
        for (int i = 0; i < golden.ChainSamples.Count; i++)
        {
            var want = golden.ChainSamples[i];
            var got = chains[i];
            Assert.Equal(want.TotalHandle, got.TotalHandle);
            Assert.Equal(want.Kind, got.Kind);
            Assert.Equal(want.Severity, got.Severity);
            Assert.Equal(want.TotalShown, got.TotalShown);
            Assert.Equal(want.GeometricDiffCad, got.GeometricDiffCad);
            Assert.Equal(want.SubHandles, got.SubHandles);
        }
    }
}
