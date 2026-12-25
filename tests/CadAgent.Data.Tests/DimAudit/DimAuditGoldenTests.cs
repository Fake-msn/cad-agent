// T8：端到端 golden（5 真实标本）+ golden 自检。
//
// 对账口径（golden 一次性生成后入库，数字由实测落值、不手改）：
// - 生成链与生产 CLI 同链：标本复制到临时目录 → DrawingSession.Load(copy)（identity-override 炸开等价）
//   + TarchDecodeService.DecodeFile(copy) → DimAuditService.Run(exploded, tarch, ArchRuleSet.Empty, null,
//   "ok", false, [])；样本取排序后前 3 条。
// - 守恒：dimensionCount == ordinary + tarchDimension2 − deduped（5 标本全成立）。
// - TCH_DIMENSION2 量测串：结构化解码器已覆盖两代格式——
//   AC1027 加密路（TchEncDim2Decoder）：arch-s1（V8 ver18=0x11）668 条全解 → 剔除块内后 1746 段；
//   AC1018 旧格式（TchDim2V5Decoder）：arch-s3 136 条 → 剔除块内后 903 段、elec-tdbe-01 6 条 → 25 段；
//   arch-s2/elec-tdbe-02 无 TCH_DIMENSION2 → 0。golden 已按新实测重生成
//   （块内/非模型空间记录由 DimGeomAdapter.AdaptTarch 排除并 warning 披露）；
//   （Golden_Fixtures_SelfCheck 以 ExpectedTarchDimension2 实测钉，不手改数字）。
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

    /// <summary>
    /// 实测钉：各标本 tarchDimension2 期望值（golden 同值）。
    /// arch-s1（AC1027）668 条经加密路解码逐段展开、剔除块内后 1746 段；arch-s3（136 条）/elec-tdbe-01（6 条）
    /// 经 V5 旧格式解码展开、剔除块内后 903 / 25 段；arch-s2/elec-tdbe-02 无 TCH_DIMENSION2。
    /// 块内/非模型空间记录排除见 DimGeomAdapter.AdaptTarch（T2c，warning 披露）。
    /// 重生成 golden 时同步更新本表（不手改数字）。
    /// </summary>
    private static readonly Dictionary<string, int> ExpectedTarchDimension2 = new()
    {
        ["arch-s1"] = 1746,
        ["arch-s2"] = 0,
        ["arch-s3"] = 903,
        ["elec-tdbe-01"] = 25,
        ["elec-tdbe-02"] = 0,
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
            // 实测钉：tarchDimension2 与 golden/期望表一致（见 ExpectedTarchDimension2 注释）。
            Assert.Equal(ExpectedTarchDimension2[name], g.DimensionSources.TarchDimension2);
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
        var tchGeom = TchGeomService.DecodeFile(copy);
        var view = DimAuditService.Run(exploded, tarch, ArchRuleSet.Empty, null, "ok", false, Array.Empty<string>(),
            tchGeom);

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
