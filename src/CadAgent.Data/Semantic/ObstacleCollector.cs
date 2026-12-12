using CadAgent.Core;
using CadAgent.Core.Cad;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 障碍集采集（切片#2 spec §7）。只做“有哪些东西不能压”，不做净距判定（那是 #1 的 ClearanceChecker）。
/// 来源优先级 Native &gt; Explode &gt; BlockFingerprint &gt; LayerConvention；同句柄去重后按 Handle 序输出（确定性）。
/// GeometryAvailable=false ＝“存在但不可测”：bbox 缺失/非有限/双向退化且无 outline。
/// 消费方**必须**按障碍处理，不得当作无障碍（反假绿，spec §11）。
/// <para>
/// R2：真实图层的层名在 <see cref="ConventionLibrary"/> 里多为 Unknown（如 <c>A建筑-C门窗</c>），
/// 因此本采集器**独有**一层中文关键词兜底（门/窗/柱/墙/WALL/设备/箱/柜）；不改动
/// ConventionLibrary 与扫描器——它们决定“标注什么”，本兜底只决定“哪些算障碍”。
/// </para>
/// <para>
/// R10：句柄去重键大小写不敏感（COM 原生句柄大写、遍历句柄可能小写，大小写不同即同一实体）；
/// 输出排序仍用 Ordinal 保证确定性。
/// </para>
/// <para>
/// R15：<see cref="ObstacleItem.Bbox"/> 固定 4 分量 <c>[minX,minY,maxX,maxY]</c>；生产者
/// （<see cref="NativeEntityParam.Bbox"/>、<see cref="ExplodeEvidence.Bbox"/>）给的是 6 分量
/// <c>[minX,minY,minZ,maxX,maxY,maxZ]</c>，此处兼容 4/6 两种入参并统一转 4 分量。
/// outline（遍历世界坐标点）保持原样，不做分量裁剪。
/// </para>
/// </summary>
public static class ObstacleCollector
{
    /// <summary>障碍类别白名单（**不含** Annotation/Auxiliary/Lighting/Axis/Room/Unknown）。</summary>
    public static readonly IReadOnlyCollection<SemanticClass> ObstacleClasses = new[]
    {
        SemanticClass.Wall, SemanticClass.Column, SemanticClass.Door,
        SemanticClass.Window, SemanticClass.Equipment, SemanticClass.Device,
    };

    /// <summary>退化容差（mm）：长短边均小于该值即视为点状/不可测。</summary>
    private const double Degenerate = 1e-6;

    /// <summary>
    /// R2 层名关键词兜底（仅本采集器，按顺序首个命中即用）。
    /// 顺序有意：<c>门</c> 先于 <c>窗</c>——<c>A建筑-C门窗</c> 归 Door（门优先）；
    /// 层名是面分类，不因同时含“窗”而歧义。
    /// </summary>
    private static readonly (string Keyword, SemanticClass Class)[] LayerKeywords =
    {
        ("门", SemanticClass.Door),
        ("窗", SemanticClass.Window),
        ("柱", SemanticClass.Column),
        ("墙", SemanticClass.Wall),
        ("WALL", SemanticClass.Wall),
        ("设备", SemanticClass.Equipment),
        ("箱", SemanticClass.Equipment),
        ("柜", SemanticClass.Equipment),
    };

    public static IReadOnlyList<ObstacleItem> Collect(
        IReadOnlyList<WalkedEntity> walked,
        SemanticOverlay overlay,
        IReadOnlyList<NativeEntityParam> native,
        IReadOnlyList<ExplodeEvidence> explode,
        IReadOnlyList<WallSegment> walls)
    {
        // R10：去重键 OrdinalIgnoreCase（输出排序仍 Ordinal，见方法末尾）。
        var map = new Dictionary<string, ObstacleItem>(StringComparer.OrdinalIgnoreCase);

        // 句柄索引：outline 与幅面归属的唯一几何来源（遍历口径）。
        var walkedByHandle = new Dictionary<string, WalkedEntity>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in walked) walkedByHandle.TryAdd(w.HandlePath, w);

        // 1) 墙：来自已收敛的 WallSegment（三源优先级已在 WallGeometryBuilder 决定，此处只搬运）。
        foreach (var w in walls)
        {
            var outline = new[] { w.X1, w.Y1, w.X2, w.Y2 };
            Put(map, Make(w.Handle, SemanticClass.Wall, "Wall",
                BboxOf(w.X1, w.Y1, w.X2, w.Y2), outline, ToSource(w.Source), w.SheetId));
        }

        // 2) 标注（人工确认/图层推断）：最低优先级——先入表，后续被高优先级覆盖。
        foreach (var g in overlay.Annotations
                     .Where(a => ObstacleClasses.Contains(a.Class))
                     .GroupBy(a => a.TargetHandle, StringComparer.OrdinalIgnoreCase))
        {
            var best = g.OrderByDescending(a => a.Confidence).First();
            walkedByHandle.TryGetValue(g.Key, out var w);
            var outline = OutlineOf(w);
            Put(map, Make(g.Key, best.Class, best.Class.ToString(),
                BboxOfOutline(outline), outline, ObstacleSource.LayerConvention,
                best.SheetId ?? w?.SheetId));
        }

        // 2b) 无标注但图层约定/关键词命中（R2：真实层名多不在约定表内，靠关键词兜底）。
        foreach (var w in walked)
        {
            var cls = ClassForLayerName(w.CanonicalLayer);
            if (!ObstacleClasses.Contains(cls)) continue;
            var outline = OutlineOf(w);
            Put(map, Make(w.HandlePath, cls, cls.ToString(),
                BboxOfOutline(outline), outline, ObstacleSource.LayerConvention, w.SheetId));
        }

        // 3) 炸开证据（Kind 沿用 RxClass；无 bbox 时退回遍历 outline 判可测性）。
        foreach (var e in explode)
        {
            var cls = ClassOfExplode(e, overlay);
            if (!ObstacleClasses.Contains(cls)) continue;
            walkedByHandle.TryGetValue(e.Handle, out var w);
            Put(map, Make(e.Handle, cls, e.RxClass, ToXYBbox(e.Bbox), OutlineOf(w),
                ObstacleSource.Explode, w?.SheetId));
        }

        // 4) COM 原生读参（最高优先级；ReadOk=false 一律忽略——空读≠不存在，不变量 9）。
        foreach (var n in native)
        {
            if (!n.ReadOk) continue;
            var cls = n.Class != SemanticClass.Unknown ? n.Class : ClassForLayerName(n.Layer);
            if (!ObstacleClasses.Contains(cls)) continue;
            walkedByHandle.TryGetValue(n.Handle, out var w);
            string kind = string.IsNullOrWhiteSpace(n.ObjectName) ? cls.ToString() : n.ObjectName;
            Put(map, Make(n.Handle, cls, kind, ToXYBbox(n.Bbox), OutlineOf(w),
                ObstacleSource.Native, w?.SheetId));
        }

        return map.Values.OrderBy(i => i.Handle, StringComparer.Ordinal).ToList();
    }

    private static ObstacleSource ToSource(WallSource s) => s switch
    {
        WallSource.ExplodeCenterline => ObstacleSource.Explode,
        WallSource.NativeParams => ObstacleSource.Native,
        _ => ObstacleSource.LayerConvention,
    };

    /// <summary>
    /// 组装一项：可测性在此统一判定——不可测时 Bbox 一律置 null（不保留半截数值），
    /// 但仍产出 ObstacleItem（“存在但不可测”不得消失）。
    /// </summary>
    private static ObstacleItem Make(string handle, SemanticClass cls, string kind,
        double[]? bbox, IReadOnlyList<double>? outline, ObstacleSource source, string? sheetId)
    {
        bool available = IsAvailable(bbox, outline);
        return new ObstacleItem(handle, cls, kind,
            available ? bbox ?? BboxOfOutline(outline) : null,
            outline, source, sheetId, available);
    }

    /// <summary>
    /// 高优先级覆盖低优先级；同级保留先入者（墙 → 标注 → 图层 → 炸开 → native 的入表序里后者更高）。
    /// 覆盖时补齐胜者缺失的 SheetId/Outline/Bbox，可测性取并集——不让同句柄的多源事实互相抹掉。
    /// </summary>
    private static void Put(Dictionary<string, ObstacleItem> map, ObstacleItem item)
    {
        if (!map.TryGetValue(item.Handle, out var cur)) { map[item.Handle] = item; return; }

        bool incomingWins = Rank(item.Source) > Rank(cur.Source);
        var winner = incomingWins ? item : cur;
        var loser = incomingWins ? cur : item;
        map[item.Handle] = winner with
        {
            SheetId = winner.SheetId ?? loser.SheetId,
            Outline = winner.Outline ?? loser.Outline,
            Bbox = winner.Bbox ?? loser.Bbox,
            GeometryAvailable = winner.GeometryAvailable || loser.GeometryAvailable,
        };
    }

    private static int Rank(ObstacleSource s) => s switch
    {
        ObstacleSource.Native => 3,
        ObstacleSource.Explode => 2,
        ObstacleSource.BlockFingerprint => 1,
        _ => 0,
    };

    /// <summary>炸开证据归类：障碍类标注 &gt; RxClass 前缀 &gt; 层名关键词兜底。</summary>
    private static SemanticClass ClassOfExplode(ExplodeEvidence e, SemanticOverlay overlay)
    {
        var ann = overlay.Annotations
            .Where(a => ObstacleClasses.Contains(a.Class)
                && string.Equals(a.TargetHandle, e.Handle, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.Confidence)
            .FirstOrDefault();
        if (ann is not null) return ann.Class;

        if (e.RxClass.StartsWith("TDbWall", StringComparison.OrdinalIgnoreCase)) return SemanticClass.Wall;
        if (e.RxClass.StartsWith("TDbColumn", StringComparison.OrdinalIgnoreCase)) return SemanticClass.Column;
        if (e.RxClass.StartsWith("TDbDoor", StringComparison.OrdinalIgnoreCase)) return SemanticClass.Door;
        if (e.RxClass.StartsWith("TDbWindow", StringComparison.OrdinalIgnoreCase)) return SemanticClass.Window;
        if (e.RxClass.StartsWith("TDbEquipment", StringComparison.OrdinalIgnoreCase)) return SemanticClass.Equipment;
        return ClassForLayerName(e.Layer);
    }

    /// <summary>约定表优先，未命中再走本采集器的关键词兜底（R2）；两者皆空＝Unknown。</summary>
    private static SemanticClass ClassForLayerName(string? layer)
    {
        var cls = ConventionLibrary.ClassForLayer(layer ?? "");
        if (cls != SemanticClass.Unknown) return cls;
        if (string.IsNullOrEmpty(layer)) return SemanticClass.Unknown;
        foreach (var (keyword, kwClass) in LayerKeywords)
            if (layer.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                return kwClass;
        return SemanticClass.Unknown;
    }

    private static IReadOnlyList<double>? OutlineOf(WalkedEntity? w)
    {
        if (w is null || w.WorldPoints.Count < 2) return null;
        var list = new List<double>(w.WorldPoints.Count * 2);
        foreach (var p in w.WorldPoints) { list.Add(p.X); list.Add(p.Y); }
        return list;
    }

    /// <summary>outline 点列 → 4 分量 bbox（点不足或分量非有限 → null）。</summary>
    private static double[]? BboxOfOutline(IReadOnlyList<double>? outline)
    {
        if (outline is null || outline.Count < 4) return null;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i + 1 < outline.Count; i += 2)
        {
            minX = Math.Min(minX, outline[i]); maxX = Math.Max(maxX, outline[i]);
            minY = Math.Min(minY, outline[i + 1]); maxY = Math.Max(maxY, outline[i + 1]);
        }
        return new[] { minX, minY, maxX, maxY };
    }

    private static double[] BboxOf(double x1, double y1, double x2, double y2) =>
        new[] { Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2) };

    /// <summary>
    /// R15：生产者 bbox → 4 分量 <c>[minX,minY,maxX,maxY]</c>。
    /// 4 分量＝已是 XY 口径；6 分量＝<c>[minX,minY,minZ,maxX,maxY,maxZ]</c> 取 0/1/3/4；
    /// 其他长度（含 null）→ null（口径不明不猜，按不可测处理）。
    /// </summary>
    private static double[]? ToXYBbox(double[]? bbox) => bbox?.Length switch
    {
        4 => BboxOf(bbox![0], bbox[1], bbox[2], bbox[3]),
        6 => BboxOf(bbox![0], bbox[1], bbox[3], bbox[4]),
        _ => null,
    };

    /// <summary>bbox 或 outline 任一给出非退化有限跨距即可测（“不可测”只留给两者皆无的情况）。</summary>
    private static bool IsAvailable(double[]? bbox, IReadOnlyList<double>? outline) =>
        HasSpan(bbox) || HasSpan(BboxOfOutline(outline));

    private static bool HasSpan(double[]? b) =>
        b is { Length: 4 } && b.All(double.IsFinite)
        && (b[2] - b[0] >= Degenerate || b[3] - b[1] >= Degenerate);
}
