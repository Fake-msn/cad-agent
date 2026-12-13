using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// 切片#7：说明书层切分（agentDir/clauses-src/*.md，人工锚点）。`## <章节号> <标题>` 开启条款，
/// **正文开始前**的 `<!-- page: N -->` 取页码（正文已出现后不再解析，避免注释混进 Text），
/// 正文逐字（去首尾空行）。无章节号标题→Skipped（无锚点不猜）。
/// </summary>
public static class ManualDocSegmenter
{
    private static readonly Regex HeadingRx = new(@"^##\s+(?<no>\d+(?:\.\d+)*)\s*(?<title>.*)$", RegexOptions.Compiled);
    private static readonly Regex PageRx = new(@"^<!--\s*page:\s*(?<n>\d+)\s*-->$", RegexOptions.Compiled);

    public static ExtractionSegmentResult Segment(string markdown, string sourceFile)
    {
        string standardKey = Path.GetFileNameWithoutExtension(sourceFile);
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var skipped = new List<string>();
        var entries = new List<ClauseRecord>();

        string? clause = null, title = null;
        int? page = null;
        var buffer = new List<string>();

        void Flush()
        {
            if (clause is null) return;
            while (buffer.Count > 0 && buffer[0].Trim().Length == 0) buffer.RemoveAt(0);
            while (buffer.Count > 0 && buffer[^1].Trim().Length == 0) buffer.RemoveAt(buffer.Count - 1);
            string text = string.Join("\n", buffer);
            if (text.Length == 0) skipped.Add($"{sourceFile}: 章节 {clause} 无正文");
            else
                entries.Add(new ClauseRecord(
                    $"{standardKey}#{clause}", standardKey, null, "source-text",
                    clause, title, text, null, null,
                    ClauseLayer.Verified, "source-text", null, page, sourceFile, ClauseFlags.None));
            clause = null; title = null; page = null; buffer.Clear();
        }

        foreach (var raw in lines)
        {
            if (raw.StartsWith("## ", StringComparison.Ordinal))
            {
                Flush();
                var m = HeadingRx.Match(raw);
                if (!m.Success) { skipped.Add($"{sourceFile}: 标题无章节号: {raw.Trim()}"); continue; }
                clause = m.Groups["no"].Value;
                title = m.Groups["title"].Value.Trim();
                if (title.Length == 0) title = null;
                continue;
            }
            if (clause is null) continue;
            // 页码指令只在正文开始前生效（正文已出现后不再解析，避免注释混进 Text）
            if (buffer.All(l => l.Trim().Length == 0))
            {
                var pm = PageRx.Match(raw.Trim());
                if (pm.Success && int.TryParse(pm.Groups["n"].Value, out int pn)) { page = pn; continue; }
            }
            buffer.Add(raw);
        }
        Flush();
        return new ExtractionSegmentResult(ClauseDuplicateMarker.Mark(entries), skipped);
    }
}
