using System.Globalization;
using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 墙几何三源收敛（切片#2 spec §7）。优先级 ExplodeCenterline &gt; NativeParams &gt; LayerConvention：
/// · Explode：CenterlineJson(kind=line) 直接给中心线与 width；
/// · Native：TDbWall 的 bbox + LeftWidth/RightWidth/Height/IsArc 推导轴对齐中心线
///   （bbox 长边为走向、短边为厚度；厚度取 Left+Right，只有单边时按对称墙取 2×该值——
///   这是<b>显式口径</b>而非猜测，写在常量名与注释里，审计可追）；
/// · LayerConvention：图层约定/人工确认的墙线，几何用遍历世界坐标点，厚度未知即 0、Height=null。
/// 多源同时命中且厚度不一致 → 取高优先级值并置 SourceConflict=true（不静默择一）。
/// ReadOk=false 的 native 行一律忽略（空读/失败读不得当事实，不变量 9）。
/// 句柄去重口径：OrdinalIgnoreCase（M6/R10——COM 原生句柄大写、遍历句柄可能小写，
/// 大小写不同即同一实体）；输出排序仍用 Ordinal 保证确定性。
/// </summary>
public static class WallGeometryBuilder
{
    private const double WidthTolerance = 1e-6;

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
            if (string.IsNullOrWhiteSpace(e.CenterlineJson)) continue;
            if (!TryParseCenterline(e.CenterlineJson!, out double x1, out double y1,
                    out double x2, out double y2, out double width)) continue;
            var seg = new Entry(e.Handle, null, x1, y1, x2, y2, width, null, false,
                WallSource.ExplodeCenterline);
            Merge(byHandle, seg, preferNativeOverConvention: false);
        }

        // native 的 Height/IsArc 补到更高优先级来源上（参数与几何分源时不丢参数）
        foreach (var n in native)
        {
            if (!n.ReadOk || !IsWallClass(n)) continue;
            if (!byHandle.TryGetValue(n.Handle, out var cur)) continue;
            if (cur.Height is null && TryDouble(n.Params, "Height", out double h))
                byHandle[n.Handle] = cur with { Height = h };
            if (!cur.IsArc && TryBool(n.Params, "IsArc", out bool arc))
                byHandle[n.Handle] = cur with { IsArc = arc };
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

    /// <summary>bbox 长边为走向、短边为厚度；厚度优先 Left+Right，只有单边按对称墙 2×。</summary>
    private static bool TryFromNative(NativeEntityParam n, out Entry seg)
    {
        seg = null!;
        var b = n.Bbox;
        if (b is null || b.Length < 4) return false;
        if (!b.All(double.IsFinite)) return false;
        double dx = b[2] - b[0], dy = b[3] - b[1];
        if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6) return false;   // 退化

        bool horizontal = Math.Abs(dx) >= Math.Abs(dy);
        double x1 = horizontal ? b[0] : (b[0] + b[2]) / 2;
        double x2 = horizontal ? b[2] : (b[0] + b[2]) / 2;
        double y1 = horizontal ? (b[1] + b[3]) / 2 : b[1];
        double y2 = horizontal ? (b[1] + b[3]) / 2 : b[3];

        double width = 0;
        bool hasLeft = TryDouble(n.Params, "LeftWidth", out double left);
        bool hasRight = TryDouble(n.Params, "RightWidth", out double right);
        if (hasLeft && hasRight) width = left + right;
        else if (hasLeft) width = left * 2;        // SymmetricWallAssumption（显式口径）
        else if (hasRight) width = right * 2;

        double? height = TryDouble(n.Params, "Height", out double h) ? h : null;
        bool isArc = TryBool(n.Params, "IsArc", out bool a) && a;

        seg = new Entry(n.Handle, null, x1, y1, x2, y2, width, height, isArc, WallSource.NativeParams);
        return true;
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
            && Math.Abs(chosen.TotalWidth - other.TotalWidth) > WidthTolerance;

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
