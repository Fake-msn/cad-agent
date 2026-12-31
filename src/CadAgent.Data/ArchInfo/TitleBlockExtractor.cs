using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

/// <summary>图签字段取值来源（属性 / TCH overlay 文本 / 标签-值邻接 / 无）。</summary>
public enum TitleBlockSource
{
    /// <summary>未产出（空串 + 进 <see cref="TitleBlockFields.Missing"/>）。</summary>
    None,
    /// <summary>图框块属性（Tag 前缀归一后精确匹配标签）。</summary>
    FrameAttribute,
    /// <summary>天正 TCH overlay 文本（按 X/Y 落入图签区域）。</summary>
    OverlayText,
    /// <summary>图签区域内「标签 → 同行右侧最近值」邻接。</summary>
    LabelAdjacency,
}

/// <summary>
/// 单幅面图签结构化字段。**缺字段＝空串 + 进 <see cref="Missing"/>，不猜、不用相邻字段顶替。**
/// <see cref="Notes"/> 承载歧义/无区域证据等可观察输出（不静默）。
/// </summary>
public sealed record TitleBlockFields(
    string SheetId,
    string DrawingName,
    string DrawingNumber,
    string Scale,
    string Date,
    string Responsible,
    IReadOnlyList<string> Missing,
    IReadOnlyDictionary<string, TitleBlockSource> Sources,
    IReadOnlyList<string> Notes);

/// <summary>整图图签提取结果（每模型幅面一条）+ 全局披露（<see cref="Warnings"/>）。</summary>
public sealed record TitleBlockResult(
    IReadOnlyList<TitleBlockFields> Sheets,
    IReadOnlyList<string> Warnings);

/// <summary>
/// G6-2 图签结构化字段提取器（自研；复用 <c>SheetRegistryBuilder</c> 产出的 <see cref="SheetRecord"/> +
/// <see cref="ArchRouteTarget.TitleBlock"/> 路由层实体 + 天正 TCH overlay 文本）。
///
/// **字段来源优先级（写死，勿改序）**：图框属性（Tag 前缀归一）→ TCH overlay 文本（按 X/Y 落入图签区域）
/// → 标签-值邻接。任一来源无值/歧义即落到下一来源；属性侧**歧义则整字段 fail-closed**（不落下一来源）。
///
/// **图签区域启发式（自建，须与母表 §1.6 G6-2 行的边界说明一起读）**：
/// 区域 R = 图框右下角窗口 W ∩ titleBlock 路由层实体簇 C 的 bbox，其中
/// W = <c>x ∈ [MaxX − <see cref="WindowWidthRatio"/>·框宽, MaxX]</c>、<c>y ∈ [MinY, MinY + <see cref="WindowHeightRatio"/>·框高]</c>，
/// C = 归属本幅面、路由到 <see cref="ArchRouteTarget.TitleBlock"/>、且**至少一个世界点落在 W 内**的实体。
/// 已知边界（不猜、fail-closed）：
/// ① 图框带旋转/镜像时图签不在世界坐标右下角（标本 arch-s1 幅面 P04 实测图签在左下）→ R 落空或错位，
///    此时 overlay/邻接两路不产出，只剩属性路；
/// ② titleBlock 层同时承载整框边线时 C 的 bbox 会被撑到 W 边界 → R 退化为 W（窗口比例成为唯一约束）；
/// ③ W 只覆盖框高下 <see cref="WindowHeightRatio"/> 比例，更高的图签表（字段标签在窗口之上）取不到；
/// ④ 簇为空（无 titleBlock 层实体落窗）→ 无区域证据 → overlay/邻接两路整体不产出。
/// </summary>
public static class TitleBlockExtractor
{
    public const string FieldDrawingName = "图名";
    public const string FieldDrawingNumber = "图号";
    public const string FieldScale = "比例";
    public const string FieldDate = "日期";
    public const string FieldResponsible = "责任者";

    /// <summary>
    /// 窗口宽度占图框宽的比例（取右半）。实测依据：arch-s1 未旋转幅面（E03）的图签簇为
    /// fx∈[0.893,1.000]；窗口取 0.5 以容纳簇起点，簇 bbox 负责把区域收紧回实测范围。
    /// </summary>
    public const double WindowWidthRatio = 0.5;

    /// <summary>
    /// 窗口高度占图框高的比例（取下 35%）。实测依据：arch-s1 E03 的字段标签带在 fy∈[0.022,0.312]
    /// （版本号…部门负责人），0.35 覆盖之；更高的图签表超出窗口（见类注释边界 ③）。
    /// </summary>
    public const double WindowHeightRatio = 0.35;

    /// <summary>
    /// 邻接「同行」判据：|Δy| ≤ <see cref="RowToleranceFactor"/> × max(标签字高, 值字高)。
    /// 启发式阈值（无标本实测标定）；任一字高 ≤ 0 时不判邻接（fail-closed）。
    /// </summary>
    public const double RowToleranceFactor = 1.0;

    private static readonly string[] AllFields =
        { FieldDrawingName, FieldDrawingNumber, FieldScale, FieldDate, FieldResponsible };

    /// <summary>
    /// 字段 → 标签词典（**精确整格匹配，顺序即优先级**）。词典取自 maiyulao-cad v11.7.0（MIT）
    /// <c>rust/cadpeek_rs/src/domains/titleblock.rs</c> 的 <c>lookup_canonical_tb_field</c>（L916-947）
    /// 与 <c>extract_frame_tb_csv_roles</c>（L1020-1080）；中文别名补 <c>图纸名称/图纸编号/出图日期/制图日期</c>
    /// （同文件 L1038/L1027/L1075 的 get_field_exact 列表）。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> FieldLabels = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [FieldDrawingName] = new[] { "图名", "图纸名称", "DRAWING TITLE", "TITLE" },
        [FieldDrawingNumber] = new[] { "图号", "图纸编号", "DRAWING NO", "DWG NO", "DOC NO", "DOCUMENT NO", "SHEET NO" },
        [FieldScale] = new[] { "比例", "SCALE" },
        [FieldDate] = new[] { "日期", "出图日期", "制图日期", "DATE", "DRAWING DATE" },
        // 责任者顺序照 titleblock.rs L937-949 的 Author 键序（设计 → 设计人 → 制图 → 绘图 → 绘图人 → 英文）
        [FieldResponsible] = new[]
        {
            "设计", "设计人", "制图", "绘图", "绘图人",
            "DRAWN BY", "DRAWN", "DESIGNED BY", "DESIGNED", "DESIGNER", "AUTHOR",
        },
    };

    /// <summary>
    /// 「看起来是标签」的排除集（值不得取自这些文本）。取自 titleblock.rs <c>LABEL_ZH</c>（L8-14）
    /// 与 <c>LABEL_EN</c>（L16-24），并并入全部字段标签。
    /// </summary>
    private static readonly HashSet<string> LabelTokens = BuildLabelTokens();

    /// <summary>
    /// 未填模板占位符（**整格精确**，不做子串匹配）。取自 titleblock.rs <c>PLACEHOLDER_EXACT_EN</c>（L41-68）。
    /// 源无中文占位符表；中文侧靠「值等于某个标签」排除（<see cref="LabelTokens"/>）。
    /// </summary>
    private static readonly HashSet<string> PlaceholderTokens = BuildPlaceholderTokens();

    private static readonly Regex SlotSuffixRx = new(@"^(?<base>.*)_(?<slot>\d+)$", RegexOptions.Compiled);

    public static TitleBlockResult Extract(ArchInfoContext ctx)
    {
        var warnings = new List<string>();
        var modelSheets = ctx.Sheets.Where(s => s.LayoutName is null).ToList();
        int layoutSkipped = ctx.Sheets.Count - modelSheets.Count;
        if (layoutSkipped > 0)
            warnings.Add($"已跳过 {layoutSkipped} 个布局视口幅面（图签字段仅对模型幅面提取；布局纸面坐标与模型坐标不同域）");

        var fields = modelSheets.Select(s => ExtractSheet(ctx, s)).ToList();
        return new TitleBlockResult(fields, warnings);
    }

    private static TitleBlockFields ExtractSheet(ArchInfoContext ctx, SheetRecord sheet)
    {
        var notes = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var sources = new Dictionary<string, TitleBlockSource>(StringComparer.Ordinal);
        var blocked = new HashSet<string>(StringComparer.Ordinal);

        // —— 来源 1：图框属性（Tag 前缀归一）——
        foreach (var (field, value, ambiguous) in ReadAttributes(sheet, notes))
        {
            if (ambiguous) { blocked.Add(field); continue; }
            if (value.Length == 0) continue;
            values[field] = value;
            sources[field] = TitleBlockSource.FrameAttribute;
        }

        // —— 图签区域（overlay / 邻接两路共用）——
        bool hasRegion = TryRegion(ctx, sheet, out var region);
        if (!hasRegion)
            notes.Add("无图签区域证据（右下角窗口内无 titleBlock 路由层实体）→ overlay/邻接两路不产出");

        // —— 来源 2：TCH overlay 文本 ——
        if (hasRegion)
        {
            foreach (var (field, value, ambiguous) in ReadOverlay(ctx, region, notes))
            {
                if (blocked.Contains(field) || values.ContainsKey(field)) continue;
                if (ambiguous) { blocked.Add(field); continue; }
                if (value.Length == 0) continue;
                values[field] = value;
                sources[field] = TitleBlockSource.OverlayText;
            }
        }

        // —— 来源 3：标签-值邻接 ——
        if (hasRegion)
        {
            foreach (var (field, value, ambiguous) in ReadAdjacency(ctx, region, notes))
            {
                if (blocked.Contains(field) || values.ContainsKey(field)) continue;
                if (ambiguous) { blocked.Add(field); continue; }
                if (value.Length == 0) continue;
                values[field] = value;
                sources[field] = TitleBlockSource.LabelAdjacency;
            }
        }

        var missing = new List<string>();
        foreach (string field in AllFields)
        {
            if (!sources.ContainsKey(field)) { sources[field] = TitleBlockSource.None; missing.Add(field); }
        }

        return new TitleBlockFields(
            sheet.SheetId,
            values.GetValueOrDefault(FieldDrawingName, string.Empty),
            values.GetValueOrDefault(FieldDrawingNumber, string.Empty),
            values.GetValueOrDefault(FieldScale, string.Empty),
            values.GetValueOrDefault(FieldDate, string.Empty),
            values.GetValueOrDefault(FieldResponsible, string.Empty),
            missing, sources, notes);
    }

    // ===== 来源 1：属性 =====

    /// <summary>
    /// 属性读取：Tag 去掉尾部 <c>_数字</c> 槽位后缀得基名（<c>图名_001..004</c> → <c>图名</c>），
    /// 基名压缩后与标签词典**精确**匹配。
    /// 同基名多槽位（标本 arch-s1 实测为同一图名的换行续行，Y 逐行递减）→ 按槽位号升序拼接；
    /// 无后缀键与带后缀键并存、或槽位号重复 → 歧义（fail-closed，写 Notes）。
    /// </summary>
    private static IEnumerable<(string Field, string Value, bool Ambiguous)> ReadAttributes(
        SheetRecord sheet, List<string> notes)
    {
        var byBase = new Dictionary<string, List<(long? Slot, string Value)>>(StringComparer.Ordinal);
        foreach (var kv in sheet.TitleAttributes)
        {
            string tag = kv.Key?.Trim() ?? string.Empty;
            if (tag.Length == 0) continue;
            string rawBase = tag;
            long? slot = null;
            Match m = SlotSuffixRx.Match(tag);
            if (m.Success && m.Groups["base"].Value.Trim().Length > 0)
            {
                rawBase = m.Groups["base"].Value;
                slot = long.Parse(m.Groups["slot"].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            string baseKey = Compact(rawBase);
            if (baseKey.Length == 0) continue;
            if (!byBase.TryGetValue(baseKey, out var list))
                byBase[baseKey] = list = new List<(long?, string)>();
            list.Add((slot, kv.Value ?? string.Empty));
        }

        var results = new List<(string, string, bool)>();
        foreach (string field in AllFields)
        {
            foreach (string label in FieldLabels[field])
            {
                if (!byBase.TryGetValue(Compact(label), out var list)) continue;

                // 键唯一 ⇒ 无后缀键至多一个；「无后缀 + 带后缀并存」与「槽位号重复」都是歧义（不拼不猜）
                bool ambiguous = false;
                string joined;
                if (list.Count == 1)
                {
                    joined = list[0].Value.Trim();
                }
                else
                {
                    var seenSlots = new HashSet<long>();
                    foreach (var (slot, _) in list)
                    {
                        if (slot is null) { ambiguous = true; break; }
                        if (!seenSlots.Add(slot.Value)) { ambiguous = true; break; }
                    }
                    joined = ambiguous
                        ? string.Empty
                        : string.Concat(list.OrderBy(p => p.Slot!.Value).Select(p => p.Value.Trim()));
                }

                if (ambiguous)
                {
                    notes.Add($"字段 '{field}' 属性歧义：基名 '{label}' 同时存在无后缀键与带槽位后缀键（或槽位号重复），不拼不猜 → 空串");
                    results.Add((field, string.Empty, true));
                    break;
                }

                results.Add((field, Sanitize(joined), false));
                break;
            }
        }
        return results;
    }

    // ===== 来源 2：TCH overlay 文本 =====

    /// <summary>
    /// overlay 路**只消费 <c>TCH_DRAWINGNAME</c>**（类名即字段标签）。
    /// 刻意不消费 <c>TCH_DRAWINGINDEX</c>：标本实测其为「索引符号」（<c>IndexLabel</c> + 被索引图号 + 被索引比例），
    /// 位置在图幅体内/图框外，<c>DrawingLabel</c> 是**被索引图号**而非本图图号——当本图图号会造数。
    /// 区域内多个不同文本 → 歧义（fail-closed，写 Notes）。
    /// </summary>
    private static IEnumerable<(string Field, string Value, bool Ambiguous)> ReadOverlay(
        ArchInfoContext ctx, (double MinX, double MinY, double MaxX, double MaxY) region, List<string> notes)
    {
        var results = new List<(string, string, bool)>();
        var hits = ctx.TchOverlayTexts
            .Where(t => string.Equals(t.DxfClass, "TCH_DRAWINGNAME", StringComparison.OrdinalIgnoreCase))
            .Where(t => t.X >= region.MinX && t.X <= region.MaxX && t.Y >= region.MinY && t.Y <= region.MaxY)
            .Select(t => Sanitize(t.Text))
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (hits.Count == 1) results.Add((FieldDrawingName, hits[0], false));
        else if (hits.Count > 1)
        {
            notes.Add($"字段 '{FieldDrawingName}' overlay 歧义：图签区域内有 {hits.Count} 个不同 TCH_DRAWINGNAME 文本，不猜 → 空串");
            results.Add((FieldDrawingName, string.Empty, true));
        }
        return results;
    }

    // ===== 来源 3：标签-值邻接 =====

    private static IEnumerable<(string Field, string Value, bool Ambiguous)> ReadAdjacency(
        ArchInfoContext ctx, (double MinX, double MinY, double MaxX, double MaxY) region, List<string> notes)
    {
        var texts = new List<(double X, double Y, double Height, string Token, string Raw)>();
        foreach (var w in ctx.Walked)
        {
            if (w.WorldX < region.MinX || w.WorldX > region.MaxX || w.WorldY < region.MinY || w.WorldY > region.MaxY)
                continue;
            string? raw = ArchText.TryGet(w.Entity);
            if (string.IsNullOrWhiteSpace(raw)) continue;
            double height = HeightOf(w.Entity);
            if (height <= 0) continue;
            texts.Add((w.WorldX, w.WorldY, height, Compact(raw!), raw!));
        }

        var results = new List<(string, string, bool)>();
        foreach (string field in AllFields)
        {
            var labelTokens = FieldLabels[field].Select(Compact).ToHashSet(StringComparer.Ordinal);
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var label in texts.Where(t => labelTokens.Contains(t.Token)))
            {
                var value = texts
                    .Where(t => t.X > label.X)
                    .Where(t => Math.Abs(t.Y - label.Y) <= Math.Max(label.Height, t.Height) * RowToleranceFactor)
                    .Where(t => !LabelTokens.Contains(t.Token))
                    .Where(t => !PlaceholderTokens.Contains(t.Token))
                    .OrderBy(t => t.X)
                    .FirstOrDefault();
                if (value.Raw is null) continue;
                string sanitized = Sanitize(value.Raw);
                if (sanitized.Length > 0) found.Add(sanitized);
            }

            if (found.Count == 1) results.Add((field, found.First(), false));
            else if (found.Count > 1)
            {
                notes.Add($"字段 '{field}' 邻接歧义：图签区域内 {found.Count} 个不同候选值，不猜 → 空串");
                results.Add((field, string.Empty, true));
            }
        }
        return results;
    }

    // ===== 图签区域 =====

    private static bool TryRegion(ArchInfoContext ctx, SheetRecord sheet,
        out (double MinX, double MinY, double MaxX, double MaxY) region)
    {
        region = default;
        var b = sheet.FrameBounds;
        double w = b.MaxX - b.MinX, h = b.MaxY - b.MinY;
        if (!(w > 0) || !(h > 0)) return false;
        double winMinX = b.MaxX - WindowWidthRatio * w;
        double winMaxY = b.MinY + WindowHeightRatio * h;

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;
        foreach (var e in ctx.Walked)
        {
            if (!string.Equals(e.SheetId, sheet.SheetId, StringComparison.Ordinal)) continue;
            if (ArchRuleMatcher.Match(ctx.Rules, e.CanonicalLayer)?.Target != ArchRouteTarget.TitleBlock) continue;
            if (e.WorldPoints.Count == 0) continue;
            foreach (var (x, y) in e.WorldPoints)
            {
                if (x < winMinX || x > b.MaxX || y < b.MinY || y > winMaxY) continue;
                any = true;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (!any) return false;
        region = (minX, minY, maxX, maxY); // 簇点全部取自窗口内 ⇒ region ⊆ 窗口（∩ 恒等）
        return true;
    }

    // ===== 工具 =====

    /// <summary>
    /// 标签压缩：去空白与分隔符（<c>:：;；.·-_</c>）后大写。口径照 titleblock.rs <c>compact_zh</c>（L104-109）
    /// 扩到中英混排（英文标签同样整格精确匹配，不做子串匹配）。
    /// </summary>
    internal static string Compact(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (c is ':' or '：' or ';' or '；' or '.' or '·' or '-' or '_') continue;
            sb.Append(char.ToUpperInvariant(c));
        }
        return sb.ToString();
    }

    private static string Sanitize(string raw)
    {
        string v = raw.Trim();
        if (v.Length == 0) return string.Empty;
        if (PlaceholderTokens.Contains(Compact(v))) return string.Empty;
        if (LabelTokens.Contains(Compact(v))) return string.Empty;
        return v;
    }

    private static double HeightOf(Entity e) => e switch
    {
        MText m => m.Height,
        TextEntity t => t.Height,
        _ => 0.0,
    };

    private static HashSet<string> BuildLabelTokens()
    {
        // titleblock.rs LABEL_ZH（L8-14）
        string[] zh =
        {
            "核定", "审定", "审查", "校核", "校对", "设计", "制图", "绘图", "描图", "批准", "复核",
            "专业负责", "项目负责", "设总", "工代", "图号", "图名", "比例", "日期", "阶段", "设计阶段",
            "专业", "工程名称", "项目名称", "设计单位", "建设单位", "施工单位", "业主单位", "监理单位",
            "合同编号", "招标编号", "工程编号", "项目编号", "图幅", "版本", "版次", "页次", "张数",
            "图别", "状态", "编号", "签字", "签名", "姓名", "单位",
        };
        // titleblock.rs LABEL_EN（L16-24）
        string[] en =
        {
            "DRAWN", "DRAWN BY", "DESIGNED", "DESIGNED BY", "CHECKED", "CHECKED BY", "APPROVED",
            "APPROVED BY", "REVIEWED", "REVIEWED BY", "VERIFIED", "SCALE", "DATE", "DWG NO",
            "DRAWING NO", "DOC NO", "DOCUMENT NO", "TITLE", "DRAWING TITLE", "PROJECT", "PROJECT NAME",
            "PROJECT NO", "SHEET", "SHEET NO", "SIZE", "DWG SIZE", "REV", "REVISION", "CLIENT", "OWNER",
            "CONTRACT", "CONTRACT NO", "FIRM", "COMPANY", "STATUS", "DISCIPLINE", "UNIT", "UNITS",
            "FILENAME", "FILE NAME", "CAD FILE", "PLOT DATE", "ISSUE", "ISSUED", "SIGN", "SIGNATURE",
            "FSCM NO", "CAGE CODE", "CAGE",
        };
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string s in zh) set.Add(Compact(s));
        foreach (string s in en) set.Add(Compact(s));
        foreach (var labels in FieldLabels.Values)
            foreach (string s in labels) set.Add(Compact(s));
        return set;
    }

    private static HashSet<string> BuildPlaceholderTokens()
    {
        // titleblock.rs PLACEHOLDER_EXACT_EN（L41-68）
        string[] en =
        {
            "FIRM NAME", "FIRM NAME AND ADDRESS", "COMPANY NAME", "COMPANY NAME AND ADDRESS",
            "PROJECT NAME", "PROJECT NAME AND ADDRESS", "CLIENT NAME", "CLIENT NAME AND ADDRESS",
            "ADDRESS", "INSERT TITLE", "INSERT TITLE HERE", "DRAWING TITLE", "DRAWING TITLE HERE",
            "ENTER TITLE", "ENTER TITLE HERE", "ENTER DRAWING TITLE", "TITLE HERE", "TBD", "TBA",
            "N/A", "NA", "NONE", "NULL", "XXX", "XXXX", "XXXXX",
        };
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string s in en) set.Add(Compact(s));
        return set;
    }
}
