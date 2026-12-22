using System.Text;
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// ③CHM HTML 切分（spec §0.2 三族 → A/B 两族文本切分；C 族纯图 Skip）。
/// A 族：独立成行条款号 `3.6.1` 后接正文；B 族：全角点同行 `9．2．1  概述`（Title）后接正文，
/// 章标题（单级数字行）为边界。逐字保真：仅剥标签/解实体/结构空白归一。TablePresent 为文件级
/// （html 含 &lt;table 或 &lt;img → 该文件全部条款打旗，粗粒度但诚实）。
/// </summary>
public static class ChmHtmlSegmenter
{
    public const int MinCharsForText = 50;

    static ChmHtmlSegmenter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static readonly Regex AAnchorRx = new(@"^\d+(?:\.\d+){1,3}$", RegexOptions.Compiled);
    // 修复②：数字段内允许空格（「7. 3. 1」→ 归一 7.3.1）；具名组 no/rest 供锚点拆分（首个空白切分会切错）。
    private static readonly Regex BAnchorRx = new(
        @"^(?<no>\d+(?:[ 　]*[．.][ 　]*\d+){1,3})[ \t\u3000]+(?<rest>\S.*)$", RegexOptions.Compiled);
    private static readonly Regex BChapterRx = new(@"^\d+[ \t\u3000]+\S", RegexOptions.Compiled);
    private static readonly char[] SentenceEndChars =
        { '。', '；', '：', '，', '、', '？', '！', '…', '）', ')', '』', '」', '》', '〉' };

    /// <summary>标题/章标题形态：短（≤20 字）且不以句末标点结尾。
    /// 修复①：列举项（「1 进出建筑物外墙处的金属管线；」）几乎都带句末标点或超长，不再被当章边界截断；
    /// 残余风险（披露）：≤20 字且无句末标点的短列举项仍会被当章标题收口。</summary>
    internal static bool LooksLikeHeading(string s) =>
        s.Length is > 0 and <= 20 && Array.IndexOf(SentenceEndChars, s[^1]) < 0;

    private static readonly Regex CommentaryNameRx = new(@"^t\d+\.", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>条文说明源（t073.htm / T31.htm / 条文说明7.htm）：Id 加 -说明 后缀与原文消歧（内容保留不失）。</summary>
    internal static bool IsCommentarySource(string sourceFile)
    {
        string name = Path.GetFileName(sourceFile);
        return name.Contains("条文说明") || CommentaryNameRx.IsMatch(name);
    }

    /// <summary>文件是否位于名为「条文说明」的子目录内（目录级排除口径，兜底递归时用）。
    /// 根边界先行：标准目录自身名恰为「条文说明」时不得整树误排除。</summary>
    internal static bool InNamedTiaowenDir(string file, string standardDir)
    {
        string root = Path.GetFullPath(standardDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (string? d = Path.GetDirectoryName(Path.GetFullPath(file)); d is not null; d = Path.GetDirectoryName(d))
        {
            if (string.Equals(d.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    root, StringComparison.Ordinal))
                return false;
            if (Path.GetFileName(d) == "条文说明") return true;
        }
        return false;
    }

    internal static bool IsChapterHeading(string line) =>
        LooksLikeHeading(line) && BChapterRx.IsMatch(line);
    private static readonly Regex StandardNoRx = new(
        @"(?<no>(?:GB\s*/?\s*T?|DL\s*/?\s*T?|JGJ|CJJ|GBZ)\s*[0-9０-９]+(?:[.．][0-9０-９]+)*\s*[-－—–]\s*[0-9０-９]{4})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CnRx = new(@"[\u4e00-\u9fff]", RegexOptions.Compiled);

    public static ExtractionSegmentResult SegmentStandard(string standardDir, string standardKey, string unpackRoot)
    {
        var entries = new List<ClauseRecord>();
        var skipped = new List<string>();
        if (!Directory.Exists(standardDir))
        { skipped.Add($"{standardKey}: 目录不存在"); return new ExtractionSegmentResult(entries, skipped); }

        string tiaowen = Path.Combine(standardDir, "条文说明");
        if (Directory.Exists(tiaowen))
            skipped.Add($"{standardKey}: 条文说明目录不入条文索引（{Directory.EnumerateFiles(tiaowen, "*", SearchOption.AllDirectories).Count()} 文件）");

        var files = Directory.EnumerateFiles(standardDir, "*", SearchOption.TopDirectoryOnly)
            .Where(f => f.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0)
        {
            // 零条文兜底（2026-12-23 未入库面拾遗）：顶层无 htm 时扫子目录（如 GB50098-2009 的
            // htm401/ 原文 + htm401tw/ 条文说明，条文说明件仍按文件名规则加 -说明 后缀）。
            // 外科口径：顶层已有 htm 的标准不递归——tw/TW 说明子目录拾遗属后续口径决策，
            // 不得静默改变已收口账面；「条文说明」目录整体排除口径不变（任意深度，进 skipped 账面）。
            var all = Directory.EnumerateFiles(standardDir, "*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.Ordinal).ToList();
            int excluded = all.Count(f => InNamedTiaowenDir(f, standardDir));
            if (excluded > 0)
                skipped.Add($"{standardKey}: 条文说明目录不入条文索引（递归排除 {excluded} 文件）");
            files = all.Where(f => !InNamedTiaowenDir(f, standardDir)).ToList();
        }
        if (files.Count == 0) { skipped.Add($"{standardKey}: 无 HTML 文件"); return new ExtractionSegmentResult(entries, skipped); }

        var texts = new List<(string File, string Html, string Text)>();
        foreach (var f in files)
        {
            try
            {
                string html = DecodeGb(File.ReadAllBytes(f));
                texts.Add((f, html, HtmlToText(html)));
            }
            catch { skipped.Add($"{standardKey}/{Path.GetFileName(f)}: 读取失败"); }
        }
        int totalCn = texts.Sum(t => CnRx.Matches(t.Text).Count);
        if (totalCn < MinCharsForText)
        {
            skipped.Add($"{standardKey}: 纯图/文字极少（{totalCn} 字 < {MinCharsForText}），未入条文（需 OCR 另案）");
            return new ExtractionSegmentResult(entries, skipped);
        }

        string? standard = ExtractStandardNo(string.Join("\n", texts.Take(3).Select(t => t.Text)));
        foreach (var (file, html, text) in texts)
        {
            string rel = Path.GetRelativePath(unpackRoot, file).Replace('\\', '/');
            var part = DetectFamily(text) == 'B'
                ? SegmentText(text, standardKey, standard, rel, 'B', html)
                : SegmentText(text, standardKey, standard, rel, 'A', html);
            entries.AddRange(part.Entries);
            skipped.AddRange(part.Skipped);
        }
        if (entries.Count == 0) skipped.Add($"{standardKey}: 无条款锚点（{texts.Count} 文件未切出条文）");
        return new ExtractionSegmentResult(entries, skipped);
    }

    public static ExtractionSegmentResult SegmentHtml(string html, string standardKey, string? standard, string sourceFile)
    {
        string text = HtmlToText(html);
        return SegmentText(text, standardKey, standard, sourceFile, DetectFamily(text), html);
    }

    internal static char DetectFamily(string text)
    {
        int b = 0, a = 0;
        foreach (var raw in text.Split('\n'))
        {
            string l = raw.Trim();
            if (BAnchorRx.IsMatch(l)) b++;
            if (AAnchorRx.IsMatch(l)) a++;
        }
        return b > 0 && b >= a ? 'B' : 'A';
    }

    private static ExtractionSegmentResult SegmentText(string text, string standardKey, string? standard,
        string sourceFile, char family, string html)
    {
        var entries = new List<ClauseRecord>();
        var skipped = new List<string>();
        bool hasTable = html.Contains("<table", StringComparison.OrdinalIgnoreCase)
                        || html.Contains("<img", StringComparison.OrdinalIgnoreCase);
        var flags = hasTable ? ClauseFlags.TablePresent : ClauseFlags.None;
        bool commentary = IsCommentarySource(sourceFile);

        var lines = text.Split('\n');
        string? clause = null, title = null;
        var buffer = new List<string>();

        void Flush()
        {
            if (clause is null) return;
            string body = string.Join("\n", buffer).Trim();
            if (body.Length == 0) skipped.Add($"{sourceFile}: 条款 {clause} 无正文");
            else entries.Add(new ClauseRecord(
                $"{standardKey}#{clause}" + (commentary ? "-说明" : ""), standardKey, standard, "pending-original",
                clause, title, body, null, null,
                ClauseLayer.Verified, "source-text", null, null, sourceFile, flags));
            clause = null; title = null; buffer.Clear();
        }

        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (family == 'A')
            {
                if (AAnchorRx.IsMatch(line)) { Flush(); clause = line; continue; }
                if (clause is not null && line.Length > 0) buffer.Add(line);
            }
            else
            {
                var m = BAnchorRx.Match(line);
                if (m.Success)
                {
                    Flush();
                    clause = NormalizeClauseNo(m.Groups["no"].Value)
                        .Replace(" ", "").Replace("\t", "").Replace("\u3000", "");
                    // 修复②：余项按形态分流——短标题（≤20 字无句末标点）留 Title，整句条文落正文（绝不丢）。
                    string rest = m.Groups["rest"].Value.Trim();
                    if (rest.Length > 0 && LooksLikeHeading(rest)) title = rest;
                    else if (rest.Length > 0) buffer.Add(rest);
                    continue;
                }
                if (clause is not null && IsChapterHeading(line)) { Flush(); continue; }
                if (clause is not null && line.Length > 0) buffer.Add(line);
            }
        }
        Flush();
        return new ExtractionSegmentResult(entries, skipped);
    }

    internal static string DecodeGb(byte[] bytes) => Encoding.GetEncoding("gb18030").GetString(bytes);

    internal static string HtmlToText(string html)
    {
        var s = Regex.Replace(html, @"(?is)<(script|style)[^>]*>.*?</\1\s*>", "\n");
        s = Regex.Replace(s, @"(?i)<br\s*/?>", "\n");
        s = Regex.Replace(s, @"(?i)</(p|div|tr|li|h[1-6]|table|td|th)\s*>", "\n");
        s = Regex.Replace(s, "<[^>]+>", "");
        s = s.Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">")
             .Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&amp;", "&");
        s = Regex.Replace(s, @"&#x(?<h>[0-9a-fA-F]+);", m => ((char)Convert.ToInt32(m.Groups["h"].Value, 16)).ToString());
        s = Regex.Replace(s, @"&#(?<d>\d+);", m => ((char)int.Parse(m.Groups["d"].Value)).ToString());
        s = s.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u00A0', ' ');
        var outLines = s.Split('\n')
            .Select(l => Regex.Replace(l, @"[ \t\u3000]+", " ").Trim())
            .Where(l => l.Length > 0);
        return string.Join("\n", outLines);
    }

    internal static string NormalizeClauseNo(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            if (c == '．') sb.Append('.');
            else if (c >= '０' && c <= '９') sb.Append((char)('0' + (c - '０')));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    internal static string? ExtractStandardNo(string text)
    {
        var m = StandardNoRx.Match(text);
        if (!m.Success) return null;
        string s = NormalizeClauseNo(m.Groups["no"].Value)
            .Replace('－', '-').Replace('—', '-').Replace('–', '-');
        s = Regex.Replace(s, @"\s*/\s*", "/");
        s = Regex.Replace(s, @"\s*-\s*", "-");
        s = Regex.Replace(s, @"\s+", " ");
        return s.Trim();
    }
}
