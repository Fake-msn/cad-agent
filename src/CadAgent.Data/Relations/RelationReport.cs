using System.Text;
using CadAgent.Core;

namespace CadAgent.Data.Relations;

/// <summary>人类可读清册报告（spec §4）：按系统/房间/楼层汇总 + 歧义/残差；脱敏只写图名不写路径。</summary>
public static class RelationReport
{
    public static string Render(RelationFacts f, string drawingName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {drawingName} 构件关系面");
        sb.AppendLine();
        sb.AppendLine($"> 构件 {f.Components.Count}；系统边 {f.SystemEdges.Count}；房间边 {f.RoomEdges.Count}；楼层边 {f.FloorEdges.Count}；歧义 {f.Ambiguities.Count}；残差 NoSystem {f.Residuals.NoSystem.Count} / NoRoom {f.Residuals.NoRoom.Count} / NoFloor {f.Residuals.NoFloor.Count}");
        sb.AppendLine();
        sb.AppendLine("## 按系统");
        sb.AppendLine();
        sb.AppendLine("| 系统 | 构件数 |");
        sb.AppendLine("|---|---|");
        foreach (var g in f.SystemEdges.GroupBy(e => e.System).OrderBy(g => g.Key, StringComparer.Ordinal))
            sb.AppendLine($"| {Md(g.Key)} | {g.Count()} |");
        sb.AppendLine();
        sb.AppendLine("## 按房间");
        sb.AppendLine();
        sb.AppendLine("| 房间 | 构件数 | 已确认 |");
        sb.AppendLine("|---|---|---|");
        foreach (var g in f.RoomEdges.GroupBy(e => (e.RoomId, e.RoomName)).OrderBy(g => g.Key.RoomId, StringComparer.Ordinal))
            sb.AppendLine($"| {Md(g.Key.RoomName ?? g.Key.RoomId)} ({Md(g.Key.RoomId)}) | {g.Count()} | {g.All(x => x.RoomConfirmed)} |");
        sb.AppendLine();
        sb.AppendLine("## 按楼层");
        sb.AppendLine();
        sb.AppendLine("| 楼层 | 构件数 |");
        sb.AppendLine("|---|---|");
        // 楼层按 FloorNumber 数值排序，null（未知楼层）归末；不按字符串 Ordinal。
        foreach (var g in f.FloorEdges.GroupBy(e => e.FloorNumber).OrderBy(g => !g.Key.HasValue).ThenBy(g => g.Key))
            sb.AppendLine($"| {Md(g.Key?.ToString() ?? "-")} | {g.Count()} |");
        sb.AppendLine();
        sb.AppendLine("## 歧义");
        sb.AppendLine();
        foreach (var a in f.Ambiguities) sb.AppendLine($"- [{a.Kind}] {a.Handle}: {a.Reason}");
        if (f.Ambiguities.Count == 0) sb.AppendLine("（无）");
        sb.AppendLine();
        sb.AppendLine("## 残差");
        sb.AppendLine();
        foreach (var id in f.Residuals.NoSystem) sb.AppendLine($"- NoSystem: {id}");
        foreach (var id in f.Residuals.NoRoom) sb.AppendLine($"- NoRoom: {id}");
        foreach (var id in f.Residuals.NoFloor) sb.AppendLine($"- NoFloor: {id}");
        sb.AppendLine();
        sb.AppendLine("## Warnings");
        sb.AppendLine();
        foreach (var w in f.Warnings) sb.AppendLine($"- {w}");
        if (f.Warnings.Count == 0) sb.AppendLine("（无）");
        sb.AppendLine();
        sb.AppendLine("## 源哈希");
        sb.AppendLine();
        // 三键口径与 RelationStore.ComputeSourceHashes 一致（semantic/archinfo/rules）：
        // sha256 非敏感可入报告；缺失键显示 <absent>（不猜不隐）。
        foreach (var key in new[] { "semantic", "archinfo", "rules" })
            sb.AppendLine($"- {key}: {(f.SourceHashes.TryGetValue(key, out var h) ? h : "<absent>")}");
        return sb.ToString();
    }

    /// <summary>Markdown 表格单元脱义：null→""；|→\|；\r/\n→空格。</summary>
    private static string Md(string? s) =>
        (s ?? string.Empty).Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
