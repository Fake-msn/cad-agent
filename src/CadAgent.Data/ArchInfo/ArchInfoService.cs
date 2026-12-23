using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.ArchInfo;

/// <summary>离线段编排（spec §3）：上下文 → 五个提取器 → 组装。</summary>
public static class ArchInfoService
{
    /// <summary>
    /// tarchDecoded（R1 透传）：可选天正解码记录进 <see cref="ArchInfoContext.TarchDecoded"/>；
    /// 省略 → 既有行为不变（Task 9 提取器消费）。
    /// </summary>
    public static ArchFacts Run(DrawingSession exploded, DrawingSession? original, ArchRuleSet rules,
        IReadOnlyList<TarchDecodedRecord>? tarchDecoded = null)
    {
        var ctx = ArchInfoContext.Build(exploded, original, rules, tarchDecoded: tarchDecoded);
        return ArchFactsAssembler.Assemble(ctx,
            ElevationExtractor.Extract(ctx),
            RoomDetailExtractor.Extract(ctx),
            AxisGridExtractor.Extract(ctx),
            EnvelopeExtractor.Extract(ctx),
            LegendAccountingExtractor.Extract(ctx));
    }
}
