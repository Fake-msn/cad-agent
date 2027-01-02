using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

/// <summary>
/// ②离线段统一上下文（spec §3）：一次块遍历 + 幅面 + 规则 + census 残留 + Coverage 三态。
/// R2：残留/原图 &gt; 10% 记 Partial；original == null（未炸开）记 Degraded。
/// R3：未路由图层 Top10 进 Warnings，不静默丢弃（不变量 3）。
/// </summary>
public sealed record ArchInfoContext(
    DrawingSession Session,
    IReadOnlyList<WalkedEntity> Walked,
    IReadOnlyList<SheetRecord> Sheets,
    ArchRuleSet Rules,
    ArchResiduals Residuals,
    ArchCoverage Coverage,
    IReadOnlyList<string> Warnings)
{
    public const double PartialResidualRatio = 0.10;
    private const int MaxWarningLayers = 10;

    /// <summary>
    /// 天正解码记录（T8/T9 边界 R1：本任务仅透传，提取器消费在 Task 9）。缺省空。
    /// </summary>
    public IReadOnlyList<TarchDecodedRecord> TarchDecoded { get; init; } = Array.Empty<TarchDecodedRecord>();

    /// <summary>
    /// 天正 TCH overlay 文本记录（G6-2 图签提取器消费）。<see cref="ArchText"/> 只认 MText/Attribute/Text，
    /// ArchInfo 侧看不到 TCH 文本，故在此透传（照 <see cref="TarchDecoded"/> 先例）。
    /// 缺省取 <c>exploded.TchOverlay.Texts</c>（DXF/无 TCH 源恒空 → 既有调用点行为不变）。
    /// </summary>
    public IReadOnlyList<TchTextRecord> TchOverlayTexts { get; init; } = Array.Empty<TchTextRecord>();

    /// <summary>
    /// censusOverride 仅供测试注入计数（生产从两个 session 的 Unparsed 读）。
    /// tarchDecoded（R1）：可选天正解码记录，仅透传进 <see cref="TarchDecoded"/>；
    /// 省略/ null → 行为与既有调用点完全一致（空）。
    /// tchOverlayTexts（G6-2）：可选 TCH overlay 文本；省略/ null → 取 <c>exploded.TchOverlay.Texts</c>
    /// （DXF/无 TCH 源恒空），显式传 <see cref="Array.Empty{T}"/> 可强制置空。
    /// </summary>
    public static ArchInfoContext Build(DrawingSession exploded, DrawingSession? original, ArchRuleSet rules,
        ArchResiduals? censusOverride = null, IReadOnlyList<TarchDecodedRecord>? tarchDecoded = null,
        IReadOnlyList<TchTextRecord>? tchOverlayTexts = null)
    {
        var walked = BlockWalker.Walk(exploded.Doc, exploded.Sheets).ToList();
        var residuals = censusOverride ?? ReadResiduals(exploded, original);
        var coverage = original is null
            ? ArchCoverage.Degraded
            : residuals.OriginalTchCount > 0 && (double)residuals.ResidualTchCount / residuals.OriginalTchCount > PartialResidualRatio
                ? ArchCoverage.Partial
                : ArchCoverage.Exploded;

        var warnings = new List<string>();
        var unroutedGroups = walked
            .Where(w => ArchRuleMatcher.Match(rules, w.CanonicalLayer) is null)
            .GroupBy(w => w.CanonicalLayer, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ToList();
        warnings.AddRange(unroutedGroups
            .Take(MaxWarningLayers)
            .Select(g => $"未路由图层 '{g.Key}'（{g.Count()} 实体）"));
        // I-5：Top10 截断时补尾账（不变量 3）——被截断的层/实体数如实披露，不静默丢弃。
        if (unroutedGroups.Count > MaxWarningLayers)
        {
            var rest = unroutedGroups.Skip(MaxWarningLayers).ToList();
            warnings.Add($"另有 {rest.Count} 层（{rest.Sum(g => g.Count())} 实体）未列出");
        }

        return new ArchInfoContext(exploded, walked, exploded.Sheets, rules, residuals, coverage, warnings)
        {
            TarchDecoded = tarchDecoded ?? Array.Empty<TarchDecodedRecord>(),
            TchOverlayTexts = tchOverlayTexts ?? exploded.TchOverlay.Texts,
        };
    }

    private static ArchResiduals ReadResiduals(DrawingSession exploded, DrawingSession? original)
    {
        var residual = exploded.Unparsed;
        var classes = residual.Classes
            .Select(c => new ArchResidualClass(c.CppClassName, c.Count))
            .OrderByDescending(c => c.Count)
            .ToList();
        var originalCount = original?.Unparsed.TotalCount ?? 0;
        return new ArchResiduals(originalCount, residual.TotalCount, classes);
    }
}
