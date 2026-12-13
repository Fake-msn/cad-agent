using System.Text.Json;
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// 切片#7：原始层切分（MinerU JSON）。按带条款号的 title 块切条款，其后 text 块逐字追加；
/// 非条款号 title 结束当前条款；table 块打 TablePresent。全部 Raw+pending-original（不可进引用链）。
/// </summary>
public static class MinerUJsonSegmenter
{
    private static readonly Regex ClauseRx = new(@"^(?<clause>\d+(?:\.\d+)+)(?:\s*款\s*(?<kuan>\d+))?", RegexOptions.Compiled);
    private static readonly Regex StampRx = new(@"__\d+$", RegexOptions.Compiled);

    public static ExtractionSegmentResult Segment(string json, string sourceFile)
    {
        string standardKey = StampRx.Replace(Path.GetFileNameWithoutExtension(sourceFile), "");
        var skipped = new List<string>();
        var entries = new List<ClauseRecord>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("pdf_info", out var pages))
            return new ExtractionSegmentResult(entries, new[] { $"{sourceFile}: 无 pdf_info" });

        string? clause = null, title = null;
        var buffer = new List<string>();
        int pageJson = 0;
        ClauseFlags flags = ClauseFlags.None;

        void Flush()
        {
            if (clause is null) return;
            if (buffer.Count == 0) { skipped.Add($"{sourceFile}: 条款 {clause} 无正文"); }
            else
            {
                entries.Add(new ClauseRecord(
                    $"{standardKey}#{clause}", standardKey, null, "pending-original",
                    clause, title, string.Join("\n", buffer), null, null,
                    ClauseLayer.Raw, "pending-original", pageJson, null, sourceFile,
                    flags | ClauseFlags.IdentityPending));
            }
            clause = null; title = null; buffer.Clear(); flags = ClauseFlags.None;
        }

        foreach (var page in pages.EnumerateArray())
        {
            pageJson = page.TryGetProperty("page_idx", out var pi) && pi.TryGetInt32(out int idx) ? idx + 1 : pageJson;
            if (!page.TryGetProperty("para_blocks", out var blocks)) continue;
            foreach (var block in blocks.EnumerateArray())
            {
                string type = block.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
                    ? t.GetString() ?? "" : "";
                string text = BlockText(block);
                if (type == "title")
                {
                    Flush();
                    var m = ClauseRx.Match(text);
                    if (!m.Success) continue;                 // 非条款 title：结束当前条款
                    clause = m.Groups["clause"].Value +
                             (m.Groups["kuan"].Success ? "-" + m.Groups["kuan"].Value : "");
                    title = text[m.Length..].Trim();
                }
                else if (type == "text")
                {
                    if (clause is not null && text.Length > 0) buffer.Add(text);
                }
                else if (type == "table")
                {
                    if (clause is not null) flags |= ClauseFlags.TablePresent;
                }
            }
        }
        Flush();
        return new ExtractionSegmentResult(ClauseDuplicateMarker.Mark(entries), skipped);
    }

    private static string BlockText(JsonElement block)
    {
        if (!block.TryGetProperty("lines", out var lines)) return "";
        var parts = new List<string>();
        foreach (var line in lines.EnumerateArray())
        {
            if (!line.TryGetProperty("spans", out var spans)) continue;
            foreach (var span in spans.EnumerateArray())
                if (span.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                    && c.GetString() is { Length: > 0 } s)
                    parts.Add(s);
        }
        return string.Concat(parts);       // 块内逐字拼接（不插分隔符）
    }
}
