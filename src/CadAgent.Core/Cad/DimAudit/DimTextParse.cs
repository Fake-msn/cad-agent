// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/cad_protocol.rs @ e0c34b0
//   （parse_dim_physical_value 840-881 / parse_pitch_product 883-895 / parse_first_pos_number_simple 897-924 /
//    parse_imperial_feet_inches_to_inches 459-486 / parse_fraction_or_decimal 416-444 / parse_simple_fraction 446-455）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/topology.rs @ e0c34b0
//   （parse_first_number 311-317 / is_descriptive_or_range_dim 323-367 / is_standard_dim_annotation 369-391）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/dimensions_scale.rs @ e0c34b0
//   （format_dimension_number 154-171 / resolve_dimension_override_text 177-200，DIMPOST 传空串口径）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/crates/cad-kernel/src/format_units.rs @ e0c34b0
//   （is_standard_dim_annotation_token 374-404）
namespace CadAgent.Core.Cad.DimAudit;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CadAgent.Core.Cad.Scene;

/// <summary>尺寸显示文本解析/格式化助手（逐函数移植上游，零 I/O）。</summary>
public static class DimTextParse
{
    private static readonly Regex FirstNumberRe = new(@"[-+]?\d+(?:\.\d+)?", RegexOptions.CultureInvariant);
    private static readonly Regex RangeRe = new(@"\d+(?:\.\d+)?\s*[~～]\s*\d+(?:\.\d+)?", RegexOptions.CultureInvariant);

    // ---------------------------------------------------------------------
    // dimensions_scale.rs:154-171 — format_dimension_number
    // ---------------------------------------------------------------------

    /// <summary>规范化尺寸数值文本：4 位小数 half-away 舍入、近整数吸附、去尾零、-0→0、非有限→""。</summary>
    public static string FormatDimensionNumber(double value)
    {
        if (!double.IsFinite(value)) return string.Empty;
        double r = GeometryCore.RoundHalfAway(value * 10_000.0) / 10_000.0;
        r = Math.Abs(r) < 1e-12 ? 0.0 : r;
        if (Math.Abs(r - GeometryCore.RoundHalfAway(r)) < 1e-9 && Math.Abs(r) < 1e15)
            return ((long)GeometryCore.RoundHalfAway(r)).ToString(CultureInfo.InvariantCulture);
        string s = r.ToString("F4", CultureInfo.InvariantCulture);
        string trimmed = s.TrimEnd('0').TrimEnd('.');
        return trimmed == "-0" || trimmed.Length == 0 ? "0" : trimmed;
    }

    // ---------------------------------------------------------------------
    // dimensions_scale.rs:177-200 — resolve_dimension_override_text（DIMPOST 恒空）
    // ---------------------------------------------------------------------

    /// <summary>
    /// 规范化 <c>&lt;&gt;</c> 占位符替换（上游 <c>dimpost_eff</c> 传空串：<c>post_clean</c> 恒空 →
    /// <c>with_post == base_num</c>）。
    /// </summary>
    public static string ResolveOverrideText(string overrideClean, double shownNumeric)
    {
        string baseNum = FormatDimensionNumber(shownNumeric);
        // dimpost_eff = "" → post_clean = "" → with_post = base_num（dimensions_scale.rs:183-192）
        string withPost = baseNum;
        if (overrideClean.Length == 0) return withPost;
        if (overrideClean.Contains("<>", StringComparison.Ordinal))
            return overrideClean.Replace("<>", withPost, StringComparison.Ordinal);
        return overrideClean;
    }

    // ---------------------------------------------------------------------
    // topology.rs:311-317 — parse_first_number
    // ---------------------------------------------------------------------

    /// <summary>首个 <c>[-+]?\d+(?:\.\d+)?</c> 匹配并按不变文化解析。</summary>
    public static double? ParseFirstNumber(string s)
    {
        Match m = FirstNumberRe.Match(s);
        if (!m.Success) return null;
        return double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
    }

    // ---------------------------------------------------------------------
    // topology.rs:369-391 — is_standard_dim_annotation
    // ---------------------------------------------------------------------

    /// <summary>标准非数值尺寸标注 token（EQ/TYP/REF/均分…）全集命中判定；空串为 true。</summary>
    public static bool IsStandardDimAnnotation(string s)
    {
        string trimmed = s.Trim();
        if (trimmed.Length == 0) return true;
        // 上游 .to_ascii_uppercase()：仅 ASCII a-z 转大写
        string norm = ToAsciiUpper(trimmed)
            .Replace('(', ' ')
            .Replace(')', ' ')
            .Replace('/', ' ')
            .Replace(',', ' ');
        var tokens = new List<string>();
        foreach (string raw in norm.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string tok = raw.Trim('.');
            if (tok.Length != 0) tokens.Add(tok);
        }
        if (tokens.Count == 0) return true;
        foreach (string tok in tokens)
            if (!IsStandardDimAnnotationToken(tok)) return false;
        return true;
    }

    // ---------------------------------------------------------------------
    // format_units.rs:374-404 — is_standard_dim_annotation_token
    // ---------------------------------------------------------------------

    private static bool IsStandardDimAnnotationToken(string tok) => tok switch
    {
        "EQ" or "EQUAL" or "TYP" or "TYPICAL" or "REF" or "MIN" or "MAX" or "NTS" or "N.T.S"
            or "VARIES" or "VAR" or "SIM" or "MATCH" or "VIF" or "VERIFY" or "HOLD" or "TBD"
            or "UNO" or "CLR" or "CL" or "均分" or "等分" or "对称" or "参考" or "见详图" or "待定" => true,
        _ => false,
    };

    // ---------------------------------------------------------------------
    // topology.rs:323-367 — is_descriptive_or_range_dim
    // ---------------------------------------------------------------------

    /// <summary>区间表达式（如 10～15 / 100~200）或 prose 字符计数 ≥4 的描述性尺寸文本。</summary>
    public static bool IsDescriptiveOrRangeDim(string s)
    {
        string trimmed = s.Trim();
        if (trimmed.Length == 0) return false;
        if (RangeRe.IsMatch(trimmed)) return true;
        // 结构化 prose 检测：去除数字、常见工程单位/符号 token 与标点，保留 ≥4 个 prose 字符
        string cleaned = trimmed
            .Replace("mm", " ", StringComparison.Ordinal)
            .Replace("cm", " ", StringComparison.Ordinal)
            .Replace("dm", " ", StringComparison.Ordinal)
            .Replace("km", " ", StringComparison.Ordinal)
            .Replace("MM", " ", StringComparison.Ordinal)
            .Replace("CM", " ", StringComparison.Ordinal)
            .Replace("Mpa", " ", StringComparison.Ordinal)
            .Replace("MPa", " ", StringComparison.Ordinal);
        foreach (string sym in new[]
                 {
                     "Φ", "φ", "Ø", "∅", "±", "×", "°", "㎡", "m2", "m3", "m²", "m³",
                     "DIA", "REF", "TYP", "MAX", "MIN",
                 })
        {
            cleaned = cleaned.Replace(sym, " ", StringComparison.Ordinal);
        }
        int proseChars = 0;
        foreach (char c in cleaned)
        {
            if (IsAsciiDigit(c) || char.IsWhiteSpace(c) || IsProseExcluded(c)) continue;
            proseChars++;
        }
        return proseChars >= 4;
    }

    private static bool IsProseExcluded(char c) => c is
        '+' or '-' or '*' or '/' or '=' or '.' or ',' or ':' or ';' or '(' or ')' or '[' or ']'
        or '{' or '}' or '<' or '>' or '%' or '~' or '～' or '—' or '－' or '"' or '\''
        or 'R' or 'r' or 'D' or 'd' or 'L' or 'l' or 'H' or 'h' or 'B' or 'b' or 'M' or 'm'
        or 'C' or 'c';

    // ---------------------------------------------------------------------
    // cad_protocol.rs:840-881 — parse_dim_physical_value
    // ---------------------------------------------------------------------

    /// <summary>
    /// 维度文本 → 物理数值：
    /// 1. 等式形式（等距乘积 <c>N x P = L</c> 校验 ≤2%；参数约束 <c>varName = expr</c>）；
    /// 2. 英制英尺-英寸表达式；
    /// 3. 回退：首个正十进制数。
    /// </summary>
    public static double? ParseDimPhysicalValue(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0) return null;
        // 1. Equation form `LHS = RHS`
        if (SplitOnce(trimmed, '=') is { } eq)
        {
            string lhsT = eq.Before.Trim();
            string rhsT = eq.After.Trim();
            // 1a. Equal-pitch product: `4x500=2000` / `4*500=2000` / `4×500=2000` / `4@500=2000`
            if (ParsePitchProduct(lhsT) is { } product)
            {
                double? totalOrNull = ParseImperialFeetInchesToInches(rhsT) ?? ParseFirstPosNumberSimple(rhsT);
                if (totalOrNull is { } total)
                {
                    double expected = product.N * product.P;
                    // 等距乘积校验：2% 相对容差（上游 doc 口径 |N*P − L|/L ≤ 0.02）+ 1e-6 绝对地板（CAD 长度单位，防 total 极小时零容差）；来源：移植自上游 cad_protocol.rs:591/611（同字面值）。
                    if (total > 0.0 && Math.Abs(expected - total) <= total * 0.02 + 1e-6)
                        return total;
                }
            }
            // 1b. Parametric constraint label: `bldDEPTH=50'-0"`, `Room1=12'-0"`, `bldWALL=6"`
            if (lhsT.Length > 0 && lhsT.All(c => IsAsciiAlnum(c) || c is '_' or '-' or ' '))
            {
                double? v = ParseImperialFeetInchesToInches(rhsT) ?? ParseFirstPosNumberSimple(rhsT);
                if (v is { } val) return val;
            }
        }
        // 2. Imperial feet-inches expression directly (e.g. `12'-6"`, `50'-0"`, `6"`)
        if (ParseImperialFeetInchesToInches(trimmed) is { } imp)
        {
            if (imp > 0.0) return imp;
        }
        // 3. Fallback: first positive decimal number
        return ParseFirstPosNumberSimple(trimmed);
    }

    // cad_protocol.rs:883-895 — parse_pitch_product
    private static (double N, double P)? ParsePitchProduct(string lhs)
    {
        // 上游 lhs.replace(['×', '✕', '✖', '*', '@', 'X'], "x")
        var norm = new StringBuilder(lhs.Length);
        foreach (char c in lhs)
            norm.Append(c is '×' or '✕' or '✖' or '*' or '@' or 'X' ? 'x' : c);
        if (SplitOnce(norm.ToString(), 'x') is not { } pair) return null;
        string aS = pair.Before.Trim();
        string bS = pair.After.Trim();
        if (ParseFirstPosNumberSimple(aS) is not { } a) return null;
        if ((ParseImperialFeetInchesToInches(bS) ?? ParseFirstPosNumberSimple(bS)) is not { } b) return null;
        if (a > 0.0 && b > 0.0) return (a, b);
        return null;
    }

    // cad_protocol.rs:897-924 — parse_first_pos_number_simple
    private static double? ParseFirstPosNumberSimple(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            if (IsAsciiDigit(s[i]))
            {
                int start = i;
                bool seenDot = false;
                while (i < s.Length)
                {
                    if (IsAsciiDigit(s[i]))
                    {
                        i++;
                    }
                    else if (s[i] == '.' && !seenDot)
                    {
                        seenDot = true;
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }
                if (double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double v))
                {
                    if (double.IsFinite(v) && v > 0.0) return v;
                }
            }
            else
            {
                i++;
            }
        }
        return null;
    }

    // cad_protocol.rs:459-486 — parse_imperial_feet_inches_to_inches
    private static double? ParseImperialFeetInchesToInches(string raw)
    {
        string s = raw
            .Trim()
            .Replace('′', '\'')
            .Replace('″', '"')
            .Replace("''", "\"", StringComparison.Ordinal);
        if (!s.Contains('\'') && !s.Contains('"')) return null;
        if (SplitOnce(s, '\'') is { } ft)
        {
            if (ParseFractionOrDecimal(ft.Before.Trim()) is not { } feet) return null;
            string restClean = ft.After.Trim().TrimStart('-').Trim();
            if (restClean.Length == 0) return feet * 12.0;
            string inPart = (restClean.EndsWith('"') ? restClean.Substring(0, restClean.Length - 1) : restClean).Trim();
            double inches;
            if (inPart.Length == 0)
            {
                inches = 0.0;
            }
            else
            {
                if (ParseFractionOrDecimal(inPart) is not { } parsed) return null;
                inches = parsed;
            }
            return feet * 12.0 + inches;
        }
        if (s.EndsWith('"'))
        {
            if (ParseFractionOrDecimal(s.Substring(0, s.Length - 1).Trim()) is not { } inches) return null;
            return inches;
        }
        return null;
    }

    // cad_protocol.rs:416-444 — parse_fraction_or_decimal
    private static double? ParseFractionOrDecimal(string s)
    {
        string t = s.Trim();
        if (t.Length == 0) return null;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double direct))
            return double.IsFinite(direct) && direct >= 0.0 ? direct : null;
        // Mixed fraction: "1 1/2" or "1-1/2"
        string[] parts = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2)
        {
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double whole)) return null;
            if (ParseSimpleFraction(parts[1]) is not { } frac) return null;
            double val = whole + frac;
            return whole >= 0.0 && double.IsFinite(val) ? val : null;
        }
        if (parts.Length == 1)
        {
            if (SplitOnce(t, '-') is { } dash && dash.After.Contains('/'))
            {
                if (!double.TryParse(dash.Before.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double whole)) return null;
                if (ParseSimpleFraction(dash.After.Trim()) is not { } frac) return null;
                double val = whole + frac;
                return whole >= 0.0 && double.IsFinite(val) ? val : null;
            }
            return ParseSimpleFraction(t);
        }
        return null;
    }

    // cad_protocol.rs:446-455 — parse_simple_fraction
    private static double? ParseSimpleFraction(string s)
    {
        if (SplitOnce(s, '/') is not { } pair) return null;
        if (!double.TryParse(pair.Before.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double num)) return null;
        if (!double.TryParse(pair.After.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double den)) return null;
        if (double.IsFinite(num) && double.IsFinite(den) && num >= 0.0 && den > 1e-12)
            return num / den;
        return null;
    }

    private static (string Before, string After)? SplitOnce(string s, char sep)
    {
        int idx = s.IndexOf(sep);
        return idx < 0 ? null : (s.Substring(0, idx), s.Substring(idx + 1));
    }

    private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';

    private static bool IsAsciiAlnum(char c)
        => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static string ToAsciiUpper(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c >= 'a' && c <= 'z') chars[i] = (char)(c - 32);
        }
        return new string(chars);
    }
}
