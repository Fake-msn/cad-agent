using CadAgent.Core;

namespace CadAgent.Data.ArchInfo;

/// <summary>离线段编排（spec §3）：上下文 → 五个提取器 → 组装。</summary>
public static class ArchInfoService
{
    public static ArchFacts Run(DrawingSession exploded, DrawingSession? original, ArchRuleSet rules)
    {
        var ctx = ArchInfoContext.Build(exploded, original, rules);
        return ArchFactsAssembler.Assemble(ctx,
            ElevationExtractor.Extract(ctx),
            RoomDetailExtractor.Extract(ctx),
            AxisGridExtractor.Extract(ctx),
            EnvelopeExtractor.Extract(ctx),
            LegendAccountingExtractor.Extract(ctx));
    }
}
