using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.ArchInfo;

public static class ArchInfoJson
{
    // camelCase 是 stdout 契约（ArchInfoCliTests 以 coverage/rooms 键取值）；
    // 其余与 brief 逐字一致（WhenWritingNull 省 null、枚举字符串）。
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(ArchFacts facts) => JsonSerializer.Serialize(facts, Opts);

    /// <summary>
    /// T6：可选追加顶层 "tarch" 段（{ "count": N, "records": [...] }）。
    /// <paramref name="tarchDecoded"/> 为 null → 输出与单参重载逐字节一致（既有调用方零变化）；
    /// 非 null → 仅在末尾追加 "tarch" 一键，既有键/键序/值字节不变（ArchInfoTarchCliTests 钉）。
    /// </summary>
    public static string Serialize(ArchFacts facts,
        IReadOnlyList<TarchDecodedRecord>? tarchDecoded)
    {
        if (tarchDecoded is null) return Serialize(facts);
        var node = JsonSerializer.SerializeToNode(facts, Opts)!.AsObject();
        node["tarch"] = JsonSerializer.SerializeToNode(TarchJson.Section(tarchDecoded), Opts);
        return node.ToJsonString(Opts);
    }

    /// <summary>
    /// T7：可选追加顶层 "dimAudit" 段（在 "tarch" 之后）。两个可选项皆 null → 等同单参重载；
    /// 非 null 段仅在末尾按键追加，既有键/键序/值字节不变。
    /// </summary>
    public static string Serialize(ArchFacts facts,
        IReadOnlyList<TarchDecodedRecord>? tarchDecoded,
        DimAuditView? dimAudit)
    {
        if (tarchDecoded is null && dimAudit is null) return Serialize(facts);
        var node = JsonSerializer.SerializeToNode(facts, Opts)!.AsObject();
        if (tarchDecoded is not null)
            node["tarch"] = JsonSerializer.SerializeToNode(TarchJson.Section(tarchDecoded), Opts);
        if (dimAudit is not null)
            node["dimAudit"] = JsonSerializer.SerializeToNode(dimAudit, DimAuditJson.Opts);
        return node.ToJsonString(Opts);
    }
}

/// <summary>人类可读报告（spec §3）：按楼层分账表。脱敏：只写图名，不写路径（不变量 7）。</summary>
public static class ArchInfoReport
{
    public static string Render(ArchFacts facts, string drawingName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {drawingName} 建筑信息");
        sb.AppendLine();
        sb.AppendLine($"> 覆盖率: {facts.Coverage}；残留 TCH {facts.Residuals.ResidualTchCount}/{facts.Residuals.OriginalTchCount}");
        sb.AppendLine();

        sb.AppendLine("## 楼层分账");
        foreach (var floor in facts.Storeys.GroupBy(s => s.FloorLabel ?? "未归属"))
        {
            var sheetIds = floor.Select(s => s.SheetId).ToHashSet(StringComparer.Ordinal);
            sb.AppendLine($"### {floor.Key}");
            sb.AppendLine($"- 房间 {facts.Rooms.Count(r => r.SheetId is not null && sheetIds.Contains(r.SheetId))}");
            sb.AppendLine($"- 轴线 {facts.Axes.Count(a => a.SheetId is not null && sheetIds.Contains(a.SheetId))}");
            sb.AppendLine($"- 围护/交通 {facts.Envelope.Count(e => e.SheetId is not null && sheetIds.Contains(e.SheetId))}");
            foreach (var inst in facts.LegendInstances.Where(i => i.SheetId is not null && sheetIds.Contains(i.SheetId)))
                sb.AppendLine($"- 图例 {inst.Code}: 实数 {inst.Count}"
                    + (inst.DeclaredCount is null ? "" : $" / 表声明 {inst.DeclaredCount} / 差异 {inst.Delta}"));
            sb.AppendLine();
        }

        sb.AppendLine("## 层数核对");
        foreach (var e in facts.DesignNoteEvidence)
            sb.AppendLine($"- 设计说明证据: 地上 {e.Above?.ToString() ?? "未提供"} / 地下 {e.Below?.ToString() ?? "未提供"}（{e.Text}）");
        sb.AppendLine();
        sb.AppendLine("## 待人工清单");
        foreach (var t in facts.UnassignedRoomTexts) sb.AppendLine($"- 未归属房名: {t}");
        foreach (var t in facts.AmbiguousAxisLabels) sb.AppendLine($"- 轴号歧义: {t}");
        foreach (var w in facts.Warnings) sb.AppendLine($"- {w}");
        return sb.ToString();
    }
}
