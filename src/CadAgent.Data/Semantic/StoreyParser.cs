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
        new(@"(?:地下|负)\s*(?<n>\d+|[一二三四五六七八九十]+)\s*层|(?:^|[^A-Za-z])B\s*(?<n2>\d+)(?![0-9])",
            RegexOptions.Compiled);
    private static readonly Regex ListRx =
        new(@"(?<list>\d+\s*[~～\-—,，、]\s*\d+(?:\s*[~～\-—,，、]\s*\d+)*)\s*层", RegexOptions.Compiled);
    private static readonly Regex SingleRx =
        new(@"(?:第)?\s*(?<n>\d+|[一二三四五六七八九十]+)\s*层|(?<f>\d+)\s*F(?![A-Za-z0-9])",
            RegexOptions.Compiled);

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
        // 命中片段从后续规则匹配中掩去（“地下2层”的“2层”属地下室规则，不被单层规则重复计数）。
        var hits = new List<(IReadOnlyList<int> Floors, StoreyParseResult Result)>();
        string rest = text;

        // 地下室优先（“地下2层”含数字，避免被单层正则吞掉）
        var bm = BasementRx.Match(rest);
        if (bm.Success)
        {
            string raw = bm.Groups["n"].Success ? bm.Groups["n"].Value : bm.Groups["n2"].Value;
            int? n = ParseNum(raw);
            if (n is not null)
            {
                hits.Add((new[] { -n.Value }, Single(-n.Value, FloorKind.Basement, source, text)));
                rest = rest.Remove(bm.Index, bm.Length);
            }
        }

        // 区间/列表（必须先于单层正则）
        var lm = ListRx.Match(rest);
        if (lm.Success)
        {
            var floors = ParseFloorList(lm.Groups["list"].Value);
            if (floors.Count > 1)
            {
                hits.Add((floors, new StoreyParseResult(null, floors, KindOf(floors[0]), $"[{source}] {text}",
                    ConfRange, true)));
                rest = rest.Remove(lm.Index, lm.Length);
            }
        }

        // 单层（可能有多个匹配 → 冲突）
        var singles = SingleRx.Matches(rest)
            .Select(m => m.Groups["n"].Success ? m.Groups["n"].Value : m.Groups["f"].Value)
            .Select(ParseNum).Where(v => v is not null).Select(v => v!.Value).Distinct().ToList();
        if (singles.Count > 1)
            return (new StoreyParseResult(null, Array.Empty<int>(), FloorKind.Unknown,
                $"[{source}] {text}（冲突层号: {string.Join("/", singles)}）", 0, true), true);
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

    internal static IReadOnlyList<int> ParseFloorList(string token)
    {
        var parts = token.Split(new[] { '~', '～', '-', '—', ',', '，', '、' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var nums = parts.Select(p => int.TryParse(p, out int v) ? (int?)v : null).ToList();
        if (nums.Any(n => n is null) || nums.Count == 0) return Array.Empty<int>();
        if (nums.Count == 2 && token.IndexOfAny(new[] { '~', '～', '-', '—' }) >= 0
            && nums[0]!.Value <= nums[1]!.Value)
            return Enumerable.Range(nums[0]!.Value, nums[1]!.Value - nums[0]!.Value + 1).ToList();
        return nums.Select(n => n!.Value).Distinct().OrderBy(v => v).ToList();
    }

    internal static int? ParseChineseNumeral(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (int.TryParse(s, out int direct)) return direct;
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

    private static StoreyParseResult Empty(string source, string text, FloorKind kind, bool requires) =>
        new(null, Array.Empty<int>(), kind, $"[{source}] {text}", 0, requires);
}
