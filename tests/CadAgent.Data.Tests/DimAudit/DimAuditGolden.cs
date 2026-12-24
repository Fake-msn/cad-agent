// T8：dim-audit 端到端 golden 契约（tests/fixtures/dim-audit-golden/<name>.json）。
// 模式照 TarchGolden（PropertyNameCaseInsensitive + 仓根定位）；golden 数字全部由一次性实测生成，
// 不手改。生成口径与生产同链：DrawingSession.Load(copy)（identity-override 炸开）+
// TarchDecodeService.DecodeFile(copy) → DimAuditService.Run(..., ArchRuleSet.Empty, null, "ok", false, [])。
using System.Text.Json;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tests.Tarch;

namespace CadAgent.Data.Tests.DimAudit;

/// <summary>golden 的 dimensionSources 段（与 <see cref="DimSourceCounters"/> 同 5 字段）。</summary>
public sealed record DimAuditGoldenSources(
    int Ordinary, int TarchDimension2, int Deduped, int SkippedNonLinear, int SkippedAnnotationText);

/// <summary>golden 的 anchor 样本（排序后前 3 条）：契约字段 + 枚举字符串。</summary>
public sealed record DimAuditGoldenAnchorSample(
    string Handle, string AnchorWhich, string Kind, string Severity, string Shown,
    double MeasuredCad, double? AxisDriftCad);

/// <summary>golden 的 chain 样本（排序后前 3 条）：契约字段 + 枚举字符串。</summary>
public sealed record DimAuditGoldenChainSample(
    string TotalHandle, string Kind, string Severity, string TotalShown,
    double GeometricDiffCad, IReadOnlyList<string> SubHandles);

public sealed record DimAuditGolden(
    string Name,
    string Explode,
    int DimensionCount,
    DimAuditGoldenSources DimensionSources,
    int AnchorTotal,
    bool AnchorTruncated,
    int ChainTotal,
    bool ChainTruncated,
    IReadOnlyList<DimAuditGoldenAnchorSample> AnchorSamples,
    IReadOnlyList<DimAuditGoldenChainSample> ChainSamples)
{
    /// <summary>炸开方式标记：恒等覆盖（副本即爆炸图；与 CLI 测试 override 同口径）。</summary>
    public const string IdentityOverrideExplode = "identity-override";

    private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true };

    public static DimAuditGolden Load(string name)
    {
        var path = Path.Combine(RepoRoot(), "tests", "fixtures", "dim-audit-golden", name + ".json");
        return JsonSerializer.Deserialize<DimAuditGolden>(File.ReadAllText(path), Opts)
            ?? throw new InvalidDataException("dim-audit golden fixture empty: " + name);
    }

    public static string RepoRoot() => TarchGolden.RepoRoot();

    public static DimAuditGoldenSources Project(DimSourceCounters c) =>
        new(c.Ordinary, c.TarchDimension2, c.Deduped, c.SkippedNonLinear, c.SkippedAnnotationText);

    /// <summary>共享投影：生成器与测试同一口径（只取契约字段 + 枚举 ToString），防漂移。</summary>
    public static DimAuditGoldenAnchorSample Project(DimAnchorAnomaly a) =>
        new(a.Handle, a.AnchorWhich, a.Kind.ToString(), a.Severity.ToString(), a.Shown, a.MeasuredCad, a.AxisDriftCad);

    /// <summary>共享投影：生成器与测试同一口径（只取契约字段 + 枚举 ToString），防漂移。</summary>
    public static DimAuditGoldenChainSample Project(DimChainAnomaly c) =>
        new(c.TotalHandle, c.Kind.ToString(), c.Severity.ToString(), c.TotalShown, c.GeometricDiffCad,
            c.SubHandles.ToArray());

    public static IReadOnlyList<DimAuditGoldenAnchorSample> ProjectAnchors(
        IEnumerable<DimAnchorAnomaly> anomalies, int take) =>
        anomalies.Take(take).Select(Project).ToList();

    public static IReadOnlyList<DimAuditGoldenChainSample> ProjectChains(
        IEnumerable<DimChainAnomaly> anomalies, int take) =>
        anomalies.Take(take).Select(Project).ToList();
}
