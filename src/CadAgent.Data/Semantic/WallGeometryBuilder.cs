using System.Globalization;
using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 墙几何三源收敛（切片#2 spec §7）。优先级 ExplodeCenterline &gt; NativeParams &gt; LayerConvention：
/// · Explode：CenterlineJson(kind=line) 直接给中心线与 width；
/// · Native：TDbWall 的 bbox + TotalWidth/LeftWidth/RightWidth/Height/IsArc 推导轴对齐中心线
///   （bbox 生产者口径固定 <b>6 分量</b> <c>[minX,minY,minZ,maxX,maxY,maxZ]</c>，见 AcadRuntime.ReadBbox；
///   长边为走向、短边为厚度；厚度取 TotalWidth 优先，其次 Left+Right，只有单边时按对称墙取 2×该值——
///   这是<b>显式口径</b>而非猜测，写在常量名与注释里，审计可追）；
/// · LayerConvention：图层约定/人工确认的墙线，几何用遍历世界坐标点，厚度未知即 0、Height=null。
/// 多源同时命中且厚度不一致 → 取高优先级值并置 SourceConflict=true（不静默择一）。
/// ReadOk=false 的 native 行一律忽略（空读/失败读不得当事实，不变量 9）。
/// 句柄去重口径：OrdinalIgnoreCase（M6/R10——COM 原生句柄大写、遍历句柄可能小写，
/// 大小写不同即同一实体）；输出排序仍用 Ordinal 保证确定性。
/// </summary>
public static class WallGeometryBuilder
{
    /// <summary>
    /// 厚度不一致判据（mm）：与上游 <see cref="TarchDerive"/> 的 <c>WidthTol = 0.5</c>
    /// （推导间距 vs TotalWidth 闸口）同口径。1e-6 的量级对工程数据是浮点噪声判据，
    /// 会把 0.2mm 的读取/舍入差异误报成源冲突，故取 0.5mm——比它更大的偏差才披露。
    /// </summary>
    private const double WidthConflictTolerance = 0.5;

    /// <summary>bbox 退化容差（mm）：长宽均小于该值即视为点状/不可推导。</summary>
    private const double DegenerateTolerance = 1e-6;

    public static IReadOnlyList<WallSegment> Build(
        IReadOnlyList<WalkedEntity> walked,
        IReadOnlyList<NativeEntityParam> native,
        IReadOnlyList<ExplodeEvidence> explode,
        SemanticOverlay overlay)
    {
        var wallHandles = overlay.Annotations
            .Where(a => a.Class == SemanticClass.Wall)
            .Select(a => a.TargetHandle)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 句柄 → 各源事实
        var byHandle = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in walked)
        {
            if (w.Entity is not Line) continue;
            bool isWall = wallHandles.Contains(w.HandlePath)
                || IsWallLayer(w.CanonicalLayer);
            if (!isWall) continue;
            if (w.WorldPoints.Count < 2) continue;
            var p0 = w.WorldPoints[0]; var p1 = w.WorldPoints[1];
            if (Math.Abs(p1.X - p0.X) < 1e-6 && Math.Abs(p1.Y - p0.Y) < 1e-6) continue;  // 零长段
            byHandle[w.HandlePath] = new Entry(w.HandlePath, w.SheetId,
                p0.X, p0.Y, p1.X, p1.Y, 0, null, false, WallSource.LayerConvention);
        }

        foreach (var n in native)
        {
            if (!n.ReadOk) continue;
            if (!IsWallClass(n)) continue;
            if (!TryFromNative(n, out var seg)) continue;
            Merge(byHandle, seg, preferNativeOverConvention: true);
        }

        foreach (var e in explode)
        {
            // I2：中心线 JSON 是**通用轴**（推导对任意 ≥2 平行线成立：风管/梁/填充/尺寸也能推出来），
            // 必须按墙类过滤——否则平行线的风管、梁、尺寸线会以最高优先级冒充墙。
            if (!IsWallExplode(e)) continue;
            if (string.IsNullOrWhiteSpace(e.CenterlineJson)) continue;
            if (!TryParseCenterline(e.CenterlineJson!, out double x1, out double y1,
                    out double x2, out double y2, out double width)) continue;
            var seg = new Entry(e.Handle, null, x1, y1, x2, y2, width, null, false,
                WallSource.ExplodeCenterline);
            Merge(byHandle, seg, preferNativeOverConvention: false);
        }

        // native 的 Height/IsArc 补到更高优先级来源上（参数与几何分源时不丢参数）。
        // I1：用同一个 upd 变量串起两次补齐后**一次性**回写——分两次读 cur 会拿陈旧快照覆盖前一次补齐。
        foreach (var n in native)
        {
            if (!n.ReadOk || !IsWallClass(n)) continue;
            if (!byHandle.TryGetValue(n.Handle, out var cur)) continue;
            var upd = cur;
            if (upd.Height is null && TryDouble(n.Params, "Height", out double h))
                upd = upd with { Height = h };
            // 只有解析为 true 才置位（"0"/缺失/不可解析都不覆盖既有 IsArc）
            if (!upd.IsArc && TryBool(n.Params, "IsArc", out bool arc) && arc)
                upd = upd with { IsArc = true };
            byHandle[n.Handle] = upd;
        }

        return byHandle.Values
            .OrderBy(v => v.Handle, StringComparer.Ordinal)
            .Select(v => new WallSegment(v.Handle, v.X1, v.Y1, v.X2, v.Y2,
                v.TotalWidth, v.Height, v.IsArc, v.Source, v.SheetId, v.SourceConflict))
            .ToList();
    }

    /// <summary>中心线 JSON（kind=line, p1/p2=[x,y,(z)], width）；结构不合法/非 line/非有限 → false（畸形行跳过计数，不抛）。</summary>
    internal static bool TryParseCenterline(string json,
        out double X1, out double Y1, out double X2, out double Y2, out double Width)
    {
        X1 = Y1 = X2 = Y2 = Width = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("kind", out var kind)
                || kind.ValueKind != JsonValueKind.String
                || !string.Equals(kind.GetString(), "line", StringComparison.Ordinal)) return false;
            if (!root.TryGetProperty("p1", out var p1) || !root.TryGetProperty("p2", out var p2)) return false;
            if (!TryXY(p1, out double x1, out double y1)) return false;
            if (!TryXY(p2, out double x2, out double y2)) return false;
            double width = root.TryGetProperty("width", out var w)
                && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 0;
            if (!double.IsFinite(width)) return false;
            X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; Width = width;
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool TryXY(JsonElement e, out double x, out double y)
    {
        x = y = 0;
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 2) return false;
        if (e[0].ValueKind != JsonValueKind.Number || e[1].ValueKind != JsonValueKind.Number) return false;
        x = e[0].GetDouble(); y = e[1].GetDouble();
        return double.IsFinite(x) && double.IsFinite(y);
    }

    /// <summary>
    /// 墙层判定：约定库命中优先；未命中时按层名关键字兜底（"墙" / "WALL"，忽略大小写）——
    /// 真实工程层名（如 "A建筑-W墙体"、"x$0$A-WALL" 归一后 "A-WALL"）在约定库里是 Unknown，
    /// 只靠 <see cref="ConventionLibrary.ClassForLayer"/> 会把真墙整层漏掉。口径与切片#2 R2
    /// （ObstacleCollector 的关键词兜底）一致：兜底只落在消费侧，不改约定库、不改扫描器语义。
    /// </summary>
    internal static bool IsWallLayer(string? layerName)
    {
        if (string.IsNullOrEmpty(layerName)) return false;
        if (ConventionLibrary.ClassForLayer(layerName) == SemanticClass.Wall) return true;
        return layerName.Contains("墙", StringComparison.Ordinal)
            || layerName.Contains("WALL", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWallClass(NativeEntityParam n) =>
        n.Class == SemanticClass.Wall
        || n.ObjectName.StartsWith("TDbWall", StringComparison.Ordinal)
        || IsWallLayer(n.Layer);

    /// <summary>
    /// 墙类炸开证据判定：RxClass 以 <c>TDbWall</c> 开头（忽略大小写）或图层按
    /// <see cref="IsWallLayer"/> 判为墙层。中心线 JSON 对任意平行线对都成立（风管/梁/填充/尺寸也能推），
    /// 不过滤就会让非墙平行线以最高优先级冒充墙段。
    /// </summary>
    private static bool IsWallExplode(ExplodeEvidence e) =>
        (e.RxClass?.StartsWith("TDbWall", StringComparison.OrdinalIgnoreCase) ?? false)
        || IsWallLayer(e.Layer);

    /// <summary>
    /// bbox 长边为走向、短边为厚度。
    /// bbox 生产者口径固定 6 分量 <c>[minX,minY,minZ,maxX,maxY,maxZ]</c>（AcadRuntime.ReadBbox →
    /// ToVec3(min) ++ ToVec3(max)，切片A §3；TarchDerive.BboxClose 同口径），
    /// 故 min=(b0,b1,b2)、max=(b3,b4,b5)——4 分量数组不是合法生产者输出，一律视为不可推导（不猜）。
    /// 厚度见 <see cref="ReadTotalWidth"/>。
    /// </summary>
    private static bool TryFromNative(NativeEntityParam n, out Entry seg)
    {
        seg = null!;
        var b = n.Bbox;
        if (b is null || b.Length < 6) return false;
        if (!b.All(double.IsFinite)) return false;
        double dx = b[3] - b[0], dy = b[4] - b[1];
        if (Math.Abs(dx) < DegenerateTolerance && Math.Abs(dy) < DegenerateTolerance) return false;   // 退化

        bool horizontal = Math.Abs(dx) >= Math.Abs(dy);
        double x1 = horizontal ? b[0] : (b[0] + b[3]) / 2;
        double x2 = horizontal ? b[3] : (b[0] + b[3]) / 2;
        double y1 = horizontal ? (b[1] + b[4]) / 2 : b[1];
        double y2 = horizontal ? (b[1] + b[4]) / 2 : b[4];

        double width = ReadTotalWidth(n.Params);
        double? height = TryDouble(n.Params, "Height", out double h) ? h : null;
        bool isArc = TryBool(n.Params, "IsArc", out bool a) && a;

        seg = new Entry(n.Handle, null, x1, y1, x2, y2, width, height, isArc, WallSource.NativeParams);
        return true;
    }

    /// <summary>
    /// 厚度口径（按可信度降序，第一条命中即用）：
    /// 1. <c>TotalWidth</c> 参数——有限且 &gt; 0（天正墙体的权威总厚，与 TarchDerive 的中心线闸口同源）；
    /// 2. <c>LeftWidth + RightWidth</c>（两侧都可读时的精确和）；
    /// 3. 只有单边可读 → <c>2 ×</c> 该值——<b>SymmetricWallAssumption</b>：天正墙体单侧宽度即半厚，
    ///    只有一边可读时按对称墙假设补齐（显式口径而非猜测，审计可追）。
    /// 负数/非有限一律视为缺失（不参与计算，也不把毒值传给下一条兜底）；全缺 → 0（未知即 0，不用默认厚度冒充）。
    /// </summary>
    private static double ReadTotalWidth(IReadOnlyDictionary<string, string> p)
    {
        if (TryDouble(p, "TotalWidth", out double total) && total > 0) return total;

        bool hasLeft = TryDouble(p, "LeftWidth", out double left) && left >= 0;
        bool hasRight = TryDouble(p, "RightWidth", out double right) && right >= 0;
        if (hasLeft && hasRight) return left + right;
        if (hasLeft) return left * 2;      // SymmetricWallAssumption（显式口径）
        if (hasRight) return right * 2;    // SymmetricWallAssumption（显式口径）
        return 0;
    }

    private static void Merge(Dictionary<string, Entry> map, Entry incoming, bool preferNativeOverConvention)
    {
        if (!map.TryGetValue(incoming.Handle, out var cur)) { map[incoming.Handle] = incoming; return; }

        // 优先级：Explode > Native > LayerConvention
        bool replace = incoming.Source == WallSource.ExplodeCenterline
            || (preferNativeOverConvention && cur.Source == WallSource.LayerConvention);
        var chosen = replace ? incoming : cur;
        var other = replace ? cur : incoming;

        bool conflict = chosen.TotalWidth > 0 && other.TotalWidth > 0
            && Math.Abs(chosen.TotalWidth - other.TotalWidth) > WidthConflictTolerance;

        map[incoming.Handle] = chosen with
        {
            SheetId = chosen.SheetId ?? other.SheetId,
            Height = chosen.Height ?? other.Height,
            IsArc = chosen.IsArc || other.IsArc,
            TotalWidth = chosen.TotalWidth > 0 ? chosen.TotalWidth : other.TotalWidth,
            SourceConflict = cur.SourceConflict || conflict,
        };
    }

    private static bool TryDouble(IReadOnlyDictionary<string, string> p, string key, out double v)
    {
        v = 0;
        return p.TryGetValue(key, out var raw)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
            && double.IsFinite(v);
    }

    private static bool TryBool(IReadOnlyDictionary<string, string> p, string key, out bool v)
    {
        v = false;
        if (!p.TryGetValue(key, out var raw)) return false;
        string s = raw.Trim();
        if (s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) { v = true; return true; }
        if (s == "0" || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) { v = false; return true; }
        return false;
    }

    private sealed record Entry(string Handle, string? SheetId,
        double X1, double Y1, double X2, double Y2,
        double TotalWidth, double? Height, bool IsArc, WallSource Source)
    {
        public bool SourceConflict { get; init; }
    }
}
