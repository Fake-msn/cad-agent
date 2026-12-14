using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ExtractionSegmentResult(IReadOnlyList<ClauseRecord> Entries, IReadOnlyList<string> Skipped);

/// <summary>
/// 切片#7：已核验层切分（extraction-*.md）。两遍扫描：先身份段（标准身份表），再规则段
/// （## 3. 规则条文清单 的 6 列表格）。Text 只取摘录列首个引号片段（逐字）；解释列进
/// Interpretation（不变量 3）；⚠/…/VISUAL/身份待确认 记 Flags；解析失败行入 Skipped 披露。
/// </summary>
public static class ExtractionMdSegmenter
{
    private static readonly Regex ClauseRx = new(@"^(?<clause>\d+(?:\.\d+)+)(?:\s*款\s*(?<kuan>\d+))?", RegexOptions.Compiled);
    private static readonly Regex JsonPageRx = new(@"JSON页\s*(?<n>\d+)", RegexOptions.Compiled);
    private static readonly Regex TextPageRx = new(@"正文p\s*(?<n>\d+)", RegexOptions.Compiled);
    private static readonly Regex QuotedRx = new("\"(?<t>[^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex SourceJsonRx = new(@"(?<name>MinerU_[^`\s\\/]+\.json)", RegexOptions.Compiled);
    private static readonly Regex StdNoRx = new(@"GB(?:/T)?\s*\d+[-—]\d{4}", RegexOptions.Compiled);
    private static readonly Regex StampRx = new(@"__\d+$", RegexOptions.Compiled);

    public static ExtractionSegmentResult Segment(string markdown, string sourceFile)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var skipped = new List<string>();

        // —— 第一遍：身份段 ——
        string standardKey = Path.GetFileNameWithoutExtension(sourceFile);
        string? standard = null;
        bool sourceHasStdNo = false, external = false, keyFromRow = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("## ", StringComparison.Ordinal)) continue;
            bool inIdentity = lines[i].Contains("标准身份", StringComparison.Ordinal);
            for (int j = i + 1; j < lines.Length && !lines[j].StartsWith("## ", StringComparison.Ordinal); j++)
            {
                if (!inIdentity || !lines[j].StartsWith("|", StringComparison.Ordinal)) continue;
                var cells = SplitRow(lines[j]);
                if (cells.Count < 2 || IsSeparator(cells)) continue;
                if (cells[0].Contains("源文件", StringComparison.Ordinal))
                {
                    var m = SourceJsonRx.Match(cells[1]);
                    if (m.Success)
                    {
                        standardKey = StampRx.Replace(Path.GetFileNameWithoutExtension(m.Groups["name"].Value), "");
                        keyFromRow = true;
                    }
                }
                else if (cells[0].Contains("标准号", StringComparison.Ordinal))
                {
                    if (!cells[1].Contains("⚠") && !cells[1].Contains("不存在"))
                    {
                        var m = StdNoRx.Match(cells[1]);
                        if (m.Success) { standard = m.Value; sourceHasStdNo = true; }
                    }
                }
                else if (cells[0].Contains("外部核对", StringComparison.Ordinal))
                {
                    var m = StdNoRx.Match(cells[1]);
                    if (m.Success) { standard ??= m.Value; external = true; }
                }
            }
        }
        // 真实语料的「源文件」多在前言 bullet 而非表格行：表格行优先，否则全文首个 MinerU_*.json 兜底
        // （文档序首个命中=本标准的源；补记段引用其他标准的 MinerU 文件在后）。
        if (!keyFromRow)
        {
            var fm = SourceJsonRx.Match(markdown);
            if (fm.Success)
                standardKey = StampRx.Replace(Path.GetFileNameWithoutExtension(fm.Groups["name"].Value), "");
        }
        string stdVerification = sourceHasStdNo ? "source-text" : external ? "external-corroborated" : "pending-original";
        var identityFlag = sourceHasStdNo ? ClauseFlags.None : ClauseFlags.IdentityPending;

        // —— 第二遍：规则段 ——
        var entries = new List<ClauseRecord>();
        bool inRules = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inRules = line.Contains("规则条文清单", StringComparison.Ordinal);
                continue;
            }
            if (!inRules || !line.StartsWith("|", StringComparison.Ordinal)) continue;
            var cells = SplitRow(line);
            if (cells.Count == 0 || IsSeparator(cells)) continue;
            if (cells[0] == "#" || cells[0].Contains("条文", StringComparison.Ordinal)) continue;   // 表头
            if (cells.Count != 6) { skipped.Add($"{sourceFile}:{i + 1}: 列数 {cells.Count}≠6"); continue; }
            var cm = ClauseRx.Match(cells[1]);
            if (!cm.Success) { skipped.Add($"{sourceFile}:{i + 1}: 条文列无条款号"); continue; }
            string clause = cm.Groups["clause"].Value +
                            (cm.Groups["kuan"].Success ? "-" + cm.Groups["kuan"].Value : "");
            var qm = QuotedRx.Match(cells[3]);
            if (!qm.Success || qm.Groups["t"].Value.Length == 0)
            { skipped.Add($"{sourceFile}:{i + 1}: 摘录列无引号片段"); continue; }
            string text = qm.Groups["t"].Value;

            var flags = identityFlag;
            if (cells[3].Contains("⚠")) flags |= ClauseFlags.OcrSuspect;
            if (text.Contains("…")) flags |= ClauseFlags.Truncated;
            if (cells[5].Contains("VISUAL")) flags |= ClauseFlags.TablePresent;

            entries.Add(new ClauseRecord(
                $"{standardKey}#{clause}", standardKey, standard, stdVerification,
                clause, null, text, cells[4], cells[2],
                ClauseLayer.Verified, "source-text",
                TryInt(JsonPageRx, cells[1]), TryInt(TextPageRx, cells[1]),
                sourceFile, flags));
        }
        return new ExtractionSegmentResult(ClauseDuplicateMarker.Mark(entries), skipped);
    }

    private static List<string> SplitRow(string line)
    {
        var parts = line.Trim().Trim('|').Split('|');
        return parts.Select(p => p.Trim()).ToList();
    }

    private static bool IsSeparator(List<string> cells) =>
        cells.Count > 0 && cells.All(c => c.Length > 0 && c.All(ch => ch == '-' || ch == ':'));

    private static int? TryInt(Regex rx, string cell)
    {
        var m = rx.Match(cell);
        return m.Success && int.TryParse(m.Groups["n"].Value, out int v) ? v : null;
    }
}
