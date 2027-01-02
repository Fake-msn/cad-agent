using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Semantic;
using CadAgent.Data.Sheets;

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
/// C = 归属本幅面、路由到 <see cref="ArchRouteTarget.TitleBlock"/>、**非整框尺度**、且至少一个世界点落在 W 内的实体。
/// 已知边界（不猜、fail-closed）：
/// ① 图框带旋转/镜像时图签不在世界坐标右下角（标本 arch-s1 幅面 P04 实测图签在左下）→ R 落空或错位，
///    此时 overlay/邻接两路不产出，只剩属性路；
/// ② titleBlock 层同时承载**整框边线**时：整框尺度实体（世界 bbox 覆盖整框宽或整框高）被排除出 C
///    （见 <see cref="IsFullFrameExtent"/>），故 R **不会**退化为 W；若排除后 C 为空 → 无区域证据 → fail-closed；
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

    /// <summary>
    /// 裸数字序号后缀（<c>项目负责人2</c> / <c>专业负责人3</c>）：基名必须以**非数字**结尾。
    /// 标本 arch-s1 实测此类键是**不同的人**（<c>项目负责人</c>=柴铁峰 / <c>项目负责人2</c>=程亚磊 /
    /// <c>项目负责人3</c>=""），**不是续行**——故与 <c>_数字</c> 分隔槽位严格区分，绝不合并。
    /// </summary>
    private static readonly Regex BareIndexRx = new(@"^(?<base>.*\D)(?<slot>\d+)$", RegexOptions.Compiled);

    /// <summary>属性键后缀形态。</summary>
    private enum SlotKind
    {
        /// <summary>无后缀（如 <c>图号</c>）。</summary>
        None,
        /// <summary><c>_数字</c> 分隔槽位（如 <c>图名_001</c>）——模板换行续行约定。</summary>
        Separated,
        /// <summary>裸数字序号（如 <c>项目负责人2</c>）——同基名的**不同实例**，不得拼接。</summary>
        Bare,
    }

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
        foreach (var (field, value, ambiguous) in ReadAttributes(ctx, sheet, notes))
        {
            if (ambiguous) { blocked.Add(field); continue; }
            if (value.Length == 0) continue;
            values[field] = value;
            sources[field] = TitleBlockSource.FrameAttribute;
        }

        // —— 图签区域（overlay / 邻接两路共用）——
        bool hasRegion = TryRegion(ctx, sheet, out var region);
        if (!hasRegion)
            notes.Add("无图签区域证据（右下角窗口内无 titleBlock 路由层实体；整框尺度实体已排除）→ overlay/邻接两路不产出");

        // —— 来源 2：TCH overlay 文本 ——
        if (hasRegion)
        {
            foreach (var (field, value, ambiguous) in ReadOverlay(ctx, sheet, region, notes))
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
            foreach (var (field, value, ambiguous) in ReadAdjacency(ctx, sheet, region, notes))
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
    /// 属性读取：Tag 去掉尾部 <c>_数字</c> **分隔槽位**后缀得基名（<c>图名_001..004</c> → <c>图名</c>），
    /// 基名压缩后与标签词典**精确**匹配。
    ///
    /// **属性源**：优先直读图框 <see cref="Insert.Attributes"/>（能看见**重复 Tag**），
    /// 仅在找不到对应 Insert 时回退 <see cref="SheetRecord.TitleAttributes"/>。
    /// 必要性：<c>SheetRegistryBuilder</c> 的 <c>TitleAttributes</c> 是同 Tag **后值覆盖**的字典
    /// （真实图纸同 Tag 多属性并不罕见），只看它会**静默丢掉一个值**且「槽位号重复」守卫永不可达。
    ///
    /// **拼接口径（全部进 Notes，不静默）**：
    /// - 同基名多键**只有在全部是 <c>_数字</c> 分隔槽位且槽位号互异**时才按槽位号升序拼接
    ///   （标本 arch-s1 实测为同一图名的换行续行）；拼接事实**必写 Notes**（写明由 N 个槽位拼成）。
    ///   **诚实边界**：本拼接是**模板约定**、**无内容佐证**（<c>TitleAttributes</c> 无几何，
    ///   无法核验「词中断开」）；若模板把两个 genuinely different 字符串放进 <c>_001</c>/<c>_002</c>，
    ///   仍会被拼接——该事实由 Notes 披露，下游可据此判读。
    /// - 无后缀键 / 裸数字序号键（<c>设计人2</c>，标本实测是**不同的人**）/ 分隔槽位**混存**，
    ///   或分隔槽位号重复 → **歧义 fail-closed**（写 Notes，不落下一来源）。
    /// </summary>
    private static IEnumerable<(string Field, string Value, bool Ambiguous)> ReadAttributes(
        ArchInfoContext ctx, SheetRecord sheet, List<string> notes)
    {
        var byBase = new Dictionary<string, List<(SlotKind Kind, long? Slot, string Value)>>(StringComparer.Ordinal);
        foreach (var (tag, rawValue) in EnumerateAttributes(ctx, sheet))
        {
            string t = tag?.Trim() ?? string.Empty;
            if (t.Length == 0) continue;
            string rawBase = t;
            SlotKind kind = SlotKind.None;
            long? slot = null;
            Match m = SlotSuffixRx.Match(t);
            if (m.Success && m.Groups["base"].Value.Trim().Length > 0)
            {
                rawBase = m.Groups["base"].Value;
                kind = SlotKind.Separated;
                slot = long.Parse(m.Groups["slot"].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                Match b = BareIndexRx.Match(t);
                if (b.Success && b.Groups["base"].Value.Trim().Length > 0)
                {
                    rawBase = b.Groups["base"].Value;
                    kind = SlotKind.Bare;
                    slot = long.Parse(b.Groups["slot"].Value, System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            string baseKey = Compact(rawBase);
            if (baseKey.Length == 0) continue;
            if (!byBase.TryGetValue(baseKey, out var list))
                byBase[baseKey] = list = new List<(SlotKind, long?, string)>();
            list.Add((kind, slot, rawValue ?? string.Empty));
        }

        var results = new List<(string, string, bool)>();
        foreach (string field in AllFields)
        {
            foreach (string label in FieldLabels[field])
            {
                if (!byBase.TryGetValue(Compact(label), out var list)) continue;

                bool ambiguous = false;
                string joined;
                int slotCount = 0;
                if (list.Count == 1)
                {
                    joined = list[0].Value.Trim();
                }
                else
                {
                    // ≥2 个同基名键：只有「全为 _数字 分隔槽位且槽位号互异」才允许拼接。
                    // 裸数字序号（不同实例）/ 无后缀键 / 重复槽位号 → 一律歧义，不拼不猜。
                    bool allSeparated = list.All(p => p.Kind == SlotKind.Separated && p.Slot is not null);
                    var seenSlots = new HashSet<long>();
                    if (allSeparated)
                    {
                        foreach (var (_, slot, _) in list)
                            if (!seenSlots.Add(slot!.Value)) { ambiguous = true; break; }
                    }
                    else
                    {
                        ambiguous = true;
                    }

                    if (ambiguous)
                    {
                        joined = string.Empty;
                    }
                    else
                    {
                        slotCount = list.Count;
                        joined = string.Concat(list.OrderBy(p => p.Slot!.Value).Select(p => p.Value.Trim()));
                    }
                }

                if (ambiguous)
                {
                    notes.Add($"字段 '{field}' 属性歧义：基名 '{label}' 有 {list.Count} 个键"
                        + "（无后缀键 / 裸数字序号键 / 分隔槽位混存，或分隔槽位号重复），不拼不猜 → 空串");
                    results.Add((field, string.Empty, true));
                    break;
                }

                if (slotCount > 1)
                {
                    notes.Add($"字段 '{field}' 属性值由 {slotCount} 个槽位拼成"
                        + $"（基名 '{label}' 的 '_数字' 分隔槽位按槽位号升序无分隔符拼接；"
                        + "依据为标本实测的模板换行续行约定，**无内容佐证**——若模板把不同字符串放进两个槽位，此处会误拼）");
                }

                results.Add((field, Sanitize(joined), false));
                break;
            }
        }
        return results;
    }

    /// <summary>
    /// 属性源枚举：优先图框 <see cref="Insert.Attributes"/>（保留重复 Tag），找不到 Insert 时回退
    /// <see cref="SheetRecord.TitleAttributes"/>（无图框 S0 幅面 / 手工构造的 SheetRecord）。
    /// </summary>
    private static IEnumerable<(string Tag, string? Value)> EnumerateAttributes(ArchInfoContext ctx, SheetRecord sheet)
    {
        Insert? frame = ctx.Session.Doc.Entities.OfType<Insert>()
            .FirstOrDefault(i => string.Equals(i.Handle.ToString(), sheet.SheetId, StringComparison.Ordinal));
        if (frame is not null)
        {
            foreach (var a in frame.Attributes) yield return (a.Tag, a.Value);
            yield break;
        }
        foreach (var kv in sheet.TitleAttributes) yield return (kv.Key, kv.Value);
    }

    // ===== 来源 2：TCH overlay 文本 =====

    /// <summary>
    /// overlay 路**只消费 <c>TCH_DRAWINGNAME</c>**（类名即字段标签）。
    /// 刻意不消费 <c>TCH_DRAWINGINDEX</c>：标本实测其为「索引符号」（<c>IndexLabel</c> + 被索引图号 + 被索引比例），
    /// 位置在图幅体内/图框外，<c>DrawingLabel</c> 是**被索引图号**而非本图图号——当本图图号会造数。
    /// **按图幅归属**：落点必须经 <see cref="SheetRegistryBuilder.SheetIdForPoint"/> 归属到本幅面
    /// （与 <see cref="TryRegion"/>/邻接同一谓词口径）；归属别幅或归属不明（点在所有图框外 → null）
    /// → **fail-closed，不得归属到本幅**（写 Notes 披露，不静默）。
    /// 区域内多个不同文本 → 歧义（fail-closed，写 Notes）。
    /// </summary>
    private static IEnumerable<(string Field, string Value, bool Ambiguous)> ReadOverlay(
        ArchInfoContext ctx, SheetRecord sheet,
        (double MinX, double MinY, double MaxX, double MaxY) region, List<string> notes)
    {
        var results = new List<(string, string, bool)>();
        var hits = new List<string>();
        int foreign = 0;
        foreach (var t in ctx.TchOverlayTexts)
        {
            if (!string.Equals(t.DxfClass, "TCH_DRAWINGNAME", StringComparison.OrdinalIgnoreCase)) continue;
            if (t.X < region.MinX || t.X > region.MaxX || t.Y < region.MinY || t.Y > region.MaxY) continue;
            string? owner = SheetRegistryBuilder.SheetIdForPoint(ctx.Sheets, t.X, t.Y);
            if (!string.Equals(owner, sheet.SheetId, StringComparison.Ordinal)) { foreign++; continue; }
            string v = Sanitize(t.Text);
            if (v.Length > 0) hits.Add(v);
        }
        hits = hits.Distinct(StringComparer.Ordinal).ToList();

        if (foreign > 0)
            notes.Add($"字段 '{FieldDrawingName}' overlay：图签区域内有 {foreign} 个 TCH_DRAWINGNAME 落点"
                + "归属别幅或归属不明（SheetIdForPoint）→ fail-closed，未归属到本幅");

        if (hits.Count == 1) results.Add((FieldDrawingName, hits[0], false));
        else if (hits.Count > 1)
        {
            notes.Add($"字段 '{FieldDrawingName}' overlay 歧义：图签区域内有 {hits.Count} 个不同 TCH_DRAWINGNAME 文本，不猜 → 空串");
            results.Add((FieldDrawingName, string.Empty, true));
        }
        return results;
    }

    // ===== 来源 3：标签-值邻接 =====

    /// <summary>
    /// 邻接路：候选文本**必须归属本幅面**（<c>WalkedEntity.SheetId</c> 与 <see cref="TryRegion"/> 同一谓词），
    /// 否则邻近/重叠图框的标签或值会被本幅吞掉。
    /// </summary>
    private static IEnumerable<(string Field, string Value, bool Ambiguous)> ReadAdjacency(
        ArchInfoContext ctx, SheetRecord sheet,
        (double MinX, double MinY, double MaxX, double MaxY) region, List<string> notes)
    {
        var texts = new List<(double X, double Y, double Height, string Token, string Raw)>();
        foreach (var w in ctx.Walked)
        {
            if (!string.Equals(w.SheetId, sheet.SheetId, StringComparison.Ordinal)) continue;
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
            if (IsFullFrameExtent(e, b)) continue; // 边界②：整框边线不得撑爆簇 C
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

    /// <summary>
    /// 整框尺度判定：实体的世界 bbox **覆盖整框宽**（minX ≤ 框 MinX 且 maxX ≥ 框 MaxX）
    /// **或整框高**（minY ≤ 框 MinY 且 maxY ≥ 框 MaxY）。用**闭区间覆盖**而非阈值比较，
    /// 故不需要任何魔法容差。titleBlock 层同时承载整框边线（默认规则把 <c>图框</c>/<c>0-0-BORD</c>
    /// 路由到 titleBlock）时，这类实体必须排除出簇 C，否则 R 会被撑到窗口 W 边界而 fail-open。
    /// </summary>
    internal static bool IsFullFrameExtent(WalkedEntity e,
        (double MinX, double MinY, double MaxX, double MaxY) frame)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (x, y) in e.WorldPoints)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        if (minX > maxX) return false;
        bool fullWidth = minX <= frame.MinX && maxX >= frame.MaxX;
        bool fullHeight = minY <= frame.MinY && maxY >= frame.MaxY;
        return fullWidth || fullHeight;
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
