using System.Globalization;
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

public sealed record StoreyParseResult(string? FloorLabel, IReadOnlyList<int> Floors, FloorKind Kind,
    string Evidence, double Confidence, bool RequiresConfirmation);

/// <summary>
/// 楼层解析（切片#6 spec §7）。确定性规则，零 IO、零 COM：
/// 来源优先序 标题栏属性（图名/图号键）→ sheet.Name → sheet.Number，属性缺失/乱码降级并注明来源。
/// 口径：单一层号 0.95 自动；区间/列表 0.5 且 RequiresConfirmation（永不自动归属）；
/// 无层号但类型可判定（屋面/屋顶/机房层/设备层/夹层/避难层）→ Floors 空 + Kind + 0.95；
/// 无层号且类型不可判定 / 不同层号冲突 → Floors 空 + RequiresConfirmation，绝不猜。
/// </summary>
public static class StoreyParser
{
    public const double ConfSingle = 0.95;
    public const double ConfRange = 0.5;

    private static readonly (string Key, FloorKind Kind)[] KindBuckets =
    {
        ("屋面", FloorKind.Roof), ("屋顶", FloorKind.Roof),
        ("机房层", FloorKind.Equipment), ("设备层", FloorKind.Equipment),
        ("夹层", FloorKind.Mezzanine), ("避难层", FloorKind.Refuge),
    };

    private static readonly Regex BasementRx =
        new(@"(?:地下|负)\s*(?<n>\d+|[一二三四五六七八九十]+)\s*层|(?:^|[^A-Za-z])B\s*(?<n2>\d+)(?![0-9]|[~～\-—,，、])",
            RegexOptions.Compiled);
    // A：数字位收阿拉伯与中文（复用 ParseChineseNumeral）；后缀兼容「层」与「F」（"1~3F"）。
    // 非捕获组必须包裹整个选择——裸 `a|b` 插值会让 `|` 吞掉后续拼接。
    private const string NumPattern = @"(?:\d+|[一二三四五六七八九十]+)";
    private static readonly Regex ListRx =
        new($@"(?<list>{NumPattern}\s*[~～\-—,，、]\s*{NumPattern}(?:\s*[~～\-—,，、]\s*{NumPattern})*)\s*(?:层|F(?![A-Za-z0-9]))",
            RegexOptions.Compiled);
    private static readonly Regex SingleRx =
        new(@"(?:第)?\s*(?<n>\d+|[一二三四五六七八九十]+)\s*层|(?<f>\d+)\s*F(?![A-Za-z0-9])",
            RegexOptions.Compiled);

    /// <summary>区间/列表分隔符全集（A 兜底判别与 ParseFloorList 共用语义）。</summary>
    private const string ListSeparators = "~～—-，,、";
    private const string ChineseDigits = "零一二三四五六七八九十";

    public static StoreyParseResult Parse(SheetRecord sheet)
    {
        // 1) 标题栏属性（图名/图号键）
        if (sheet.TitleAttributes is { Count: > 0 })
        {
            foreach (var kv in sheet.TitleAttributes.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!kv.Key.Contains("图名") && !kv.Key.Contains("图号")) continue;
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                var (r, parsed) = ParseCore(kv.Value, $"TitleAttributes[{kv.Key}]");
                if (parsed) return r;
            }
        }
        // 2) Name
        // 降级仅当来源**缺失/乱码/无任何层号与类型桶**（spec §7/§10：属性缺失/乱码→降级并注明来源）。
        // 多匹配冲突也是命中：必须带着原文证据返回（spec §7「冲突→空集合+两处证据」），不得落到下一来源去猜。
        var (byName, nameParsed) = ParseCore(sheet.Name, "Name");
        if (nameParsed) return byName;
        // 3) Number
        return ParseText(sheet.Number, "Number");
    }

    internal static StoreyParseResult ParseText(string? text, string source) =>
        ParseCore(text, source).Result;

    /// <summary>Parse 的判定内核；bool = 本来源是否命中（含冲突），false 仅当完全无命中（供来源链降级）。</summary>
    private static (StoreyParseResult Result, bool Parsed) ParseCore(string? text, string source)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (Empty(source, "(空)", FloorKind.Unknown, requires: true), false);

        // 跨规则不短路：收集所有命中规则的楼层集，任意两处不同→冲突（spec §7「多匹配冲突→空集合+两处证据」，不猜）。
        // 每条规则用 Matches 全量收集命中并掩去**全部**命中片段（“地下2层”的“2层”属地下室规则，不被单层规则重复计数；
        // “地下二层平面图（B2F）”两处同义命中也须一并掩去，残留“2F”不得被单层规则误读为正层伪造冲突）。
        // 同一规则内多次命中：楼层集一致→视为一个证据来源；不一致→冲突（空集合+双证据，不猜）。
        var hits = new List<(IReadOnlyList<int> Floors, StoreyParseResult Result)>();
        string rest = text;

        // 地下室优先（“地下2层”含数字，避免被单层正则吞掉）
        var bmSpans = new List<(int Index, int Length)>();
        var bmValues = new List<int>();
        foreach (Match bm in BasementRx.Matches(rest))
        {
            string raw = bm.Groups["n"].Success ? bm.Groups["n"].Value : bm.Groups["n2"].Value;
            int? n = ParseNum(raw);
            if (n is null) continue;
            bmValues.Add(-n.Value);
            bmSpans.Add((bm.Index, bm.Length));
        }
        if (bmValues.Count > 0)
        {
            var distinct = bmValues.Distinct().ToList();
            if (distinct.Count > 1)
                return (Conflict(source, text, distinct), true);
            hits.Add((new[] { distinct[0] }, Single(distinct[0], FloorKind.Basement, source, text)));
            rest = MaskAll(rest, bmSpans);
        }

        // 区间/列表（必须先于单层正则）
        var lmSpans = new List<(int Index, int Length)>();
        var lmSets = new List<IReadOnlyList<int>>();
        foreach (Match lm in ListRx.Matches(rest))
        {
            var floors = ParseFloorList(lm.Groups["list"].Value);
            if (floors.Count <= 1) continue;
            // C：紧邻前缀 地下|负|B → 整体取负（"地下1~2层"→[-1,-2]，区间列表永不自动归属）。
            string prefix = rest[..lm.Index].TrimEnd();
            if (prefix.EndsWith("地下室", StringComparison.Ordinal) ||
                prefix.EndsWith("地下", StringComparison.Ordinal) ||
                prefix.EndsWith("负", StringComparison.Ordinal) ||
                prefix.EndsWith("B", StringComparison.OrdinalIgnoreCase))
                floors = floors.Select(f => -f).ToList();
            lmSets.Add(floors);
            lmSpans.Add((lm.Index, lm.Length));
        }
        if (lmSets.Count > 0)
        {
            if (lmSets.Any(s => !s.SequenceEqual(lmSets[0])))
                return (Conflict(source, text, lmSets.SelectMany(s => s).Distinct().ToList()), true);
            hits.Add((lmSets[0], new StoreyParseResult(null, lmSets[0], KindOf(lmSets[0][0]), $"[{source}] {text}",
                ConfRange, true)));
            rest = MaskAll(rest, lmSpans);
        }
        else if (text.IndexOfAny(ListSeparators.ToCharArray()) >= 0)
        {
            // A 兜底：文本含区间/列表分隔符（~～—-，,、 任一）而 ListRx 未命中 → 一律空集合+待确认
            //（宁可待确认不猜）——覆盖单层/地下室部分命中，防"一~三层"残片被单层规则误自动归属。
            return (Empty(source, text, FloorKind.Unknown, requires: true), true);
        }

        // 单层（可能有多个匹配 → 同规则内冲突）
        var singles = SingleRx.Matches(rest)
            .Select(m => m.Groups["n"].Success ? m.Groups["n"].Value : m.Groups["f"].Value)
            .Select(ParseNum).Where(v => v is not null).Select(v => v!.Value).Distinct().ToList();
        if (singles.Count > 1)
            return (Conflict(source, text, singles), true);
        if (singles.Count == 1)
            hits.Add((new[] { singles[0] }, Single(singles[0], KindOf(singles[0]), source, text)));

        // 跨规则冲突：任意两处命中给出的楼层集不同 → 空集合 + 双证据（复用既有冲突路径）
        if (hits.Count > 1 && hits.Any(h => !h.Floors.SequenceEqual(hits[0].Floors)))
        {
            var all = hits.SelectMany(h => h.Floors).Distinct().ToList();
            return (new StoreyParseResult(null, Array.Empty<int>(), FloorKind.Unknown,
                $"[{source}] {text}（冲突层号: {string.Join("/", all)}）", 0, true), true);
        }
        if (hits.Count > 0) return (hits[0].Result, true);

        // 类型桶（无层号但类型可判定）
        foreach (var (key, kind) in KindBuckets)
            if (text.Contains(key, StringComparison.Ordinal))
                return (new StoreyParseResult(null, Array.Empty<int>(), kind, $"[{source}] {text}",
                    ConfSingle, false), true);

        return (Empty(source, text, FloorKind.Unknown, requires: true), false);
    }

    /// <summary>
    /// 楼层列表/区间解析（`1~3`/`1-3`/`2,4,6`/`一~三`/`-3~-1`）。
    /// 分隔符只切 [~～—,，、] 与**区间中缀** `-`；数内/开头负号保留（B：按 `-` 盲切会把
    /// "-3~-1" 切成 [1,3]、"-1"→[1]，用户照文档 `confirm-storey --floors -3~-1` 会把地下
    /// 共享图静默确认成地上层）。两端阿拉伯/中文数字等价（A），列表保序不去重排序语义混淆。
    /// </summary>
    internal static IReadOnlyList<int> ParseFloorList(string token)
    {
        var values = new List<int>();
        var seps = new List<char>();   // seps[i] = values[i] 与其后值之间的分隔符
        int i = 0;
        while (i < token.Length)
        {
            while (i < token.Length && char.IsWhiteSpace(token[i])) i++;
            if (i >= token.Length) break;

            bool neg = token[i] == '-';                    // 开头/数内负号保留
            if (neg) i++;
            int start = i;
            while (i < token.Length && char.IsDigit(token[i])) i++;
            int? parsed = null;
            if (i > start)
            {
                if (int.TryParse(token.AsSpan(start, i - start), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int a))
                    parsed = neg ? -a : a;                  // R11：InvariantCulture——数量解析不随区域漂移
            }
            else
            {
                int cs = i;
                while (i < token.Length && ChineseDigits.IndexOf(token[i]) >= 0) i++;
                if (i > cs)
                {
                    var cn = ParseChineseNumeral(token.Substring(cs, i - cs));
                    if (cn is not null) parsed = neg ? -cn : cn;
                }
            }
            if (parsed is null) return Array.Empty<int>();
            values.Add(parsed.Value);

            while (i < token.Length && char.IsWhiteSpace(token[i])) i++;
            if (i >= token.Length) break;
            char c = token[i];
            if (c is '~' or '～' or '—' or ',' or '，' or '、')
            {
                seps.Add(c); i++;
            }
            else if (c == '-')
            {
                // 区间中缀 `-`：其后须为另一数（`1-3`）；`1--3` 负号重叠有歧义不支持（返回空）。
                int j = i + 1;
                while (j < token.Length && char.IsWhiteSpace(token[j])) j++;
                if (j < token.Length && (char.IsDigit(token[j]) || ChineseDigits.IndexOf(token[j]) >= 0))
                { seps.Add('-'); i = j; }
                else return Array.Empty<int>();
            }
            else return Array.Empty<int>();               // 夹杂不可解析字符 → 不猜
        }

        if (values.Count == 0) return Array.Empty<int>();
        if (values.Count == 2 && seps.Count >= 1 && seps[0] is '~' or '～' or '—' or '-'
            && values[0] <= values[1])
            return Enumerable.Range(values[0], values[1] - values[0] + 1).ToList();
        return values.Distinct().ToList();                // 列表保序（"-1,-2"→[-1,-2]）
    }

    internal static int? ParseChineseNumeral(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int direct)) return direct;
        const string digits = "零一二三四五六七八九";
        int total = 0, current = 0; bool sawDigit = false;
        foreach (char c in s)
        {
            int idx = digits.IndexOf(c);
            if (idx >= 0) { current = idx == 0 ? current : idx; sawDigit = true; }
            else if (c == '十') { total += (current == 0 ? 1 : current) * 10; current = 0; sawDigit = true; }
            else return null;
        }
        return sawDigit ? total + current : null;
    }

    private static int? ParseNum(string raw) => ParseChineseNumeral(raw.Trim());

    private static FloorKind KindOf(int floor) =>
        floor < 0 ? FloorKind.Basement : floor == 1 ? FloorKind.Ground : FloorKind.Upper;

    private static StoreyParseResult Single(int floor, FloorKind kind, string source, string text) =>
        new(floor.ToString(), new[] { floor }, kind, $"[{source}] {text}", ConfSingle, false);

    /// <summary>冲突结果：空集合 + 原文证据（含冲突层号），绝不猜。</summary>
    private static StoreyParseResult Conflict(string source, string text, IReadOnlyList<int> values) =>
        new(null, Array.Empty<int>(), FloorKind.Unknown,
            $"[{source}] {text}（冲突层号: {string.Join("/", values)}）", 0, true);

    /// <summary>掩去全部命中片段（倒序 Remove，避免索引偏移）。</summary>
    private static string MaskAll(string text, IReadOnlyList<(int Index, int Length)> spans)
    {
        foreach (var (index, length) in spans.OrderByDescending(s => s.Index))
            text = text.Remove(index, length);
        return text;
    }

    private static StoreyParseResult Empty(string source, string text, FloorKind kind, bool requires) =>
        new(null, Array.Empty<int>(), kind, $"[{source}] {text}", 0, requires);
}
