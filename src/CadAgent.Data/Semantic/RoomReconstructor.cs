using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 房间几何内核（切片#2 Task 4a）：点/多边形内含判定与最大内接轴对齐矩形。
/// 本类型只含几何算子，不含环提取与记录装配（后者在 Task 4b 扩展本文件）。
/// <para>
/// 内含口径：<b>边界算内含</b>（顶点、边上、边上任一点都算）——矩形房间的内接矩形才能等于自身，
/// 否则 6m×4m 房间会因四角恰在边界上而收缩一格网格。
/// </para>
/// <para>
/// 最大内接矩形算法：以 <see cref="GridStep"/> 把多边形 bbox 切成 nx×ny 单元矩阵，
/// 单元「可用」判据 = 四角 + 四边中点 + 中心<b>全部</b>内含（凹形房间只查四角会把跨凹口的长条误判为可用）；
/// 随后逐行维护直方图高度并用单调栈求「二进制矩阵最大全 1 矩形」。
/// 复杂度：建矩阵 O(nx·ny·n)（n=顶点数，每单元 9 次射线判定），求最大矩形 O(nx·ny)；
/// 40m 房间 n≈400 → 约 16 万单元 × 9 次判定，可接受。
/// 面积并列时按 X 最小、再 Y 最小取唯一解（确定性，反向顶点序结果不变）。
/// </para>
/// </summary>
public static class RoomReconstructor
{
    /// <summary>内接矩形离散化网格步长（mm）。</summary>
    public const double GridStep = 100;

    /// <summary>节点焊接容差（mm）：端点欧氏距离 ≤ 该值即归为同一节点（接缝 ≤50mm 视为闭合）。</summary>
    public const double NodeTolerance = 50;

    /// <summary>轴对齐角度容差（°）：与 X 或 Y 夹角不超过该值即视为轴对齐。</summary>
    public const double AxisAlignToleranceDeg = 1.0;

    /// <summary>置信度上限：恒 &lt; 闸口 0.8，房间候选因此永远需要人工确认。</summary>
    public const double MaxConfidence = 0.75;

    /// <summary>面积偏差阈值：图面标注面积与几何面积相对偏差超过该比例即披露 AreaMismatch。</summary>
    public const double AreaMismatchRatio = 0.20;

    /// <summary>无墙厚参数（仅图层约定/无 TotalWidth）时的置信度。</summary>
    private const double ConfNoWallParams = 0.6;

    /// <summary>无环可依（Assumed / Unassigned）时的置信度——只列证据、不自动布灯。</summary>
    private const double ConfAssumed = 0.4;

    private const double DegToRad = Math.PI / 180.0;

    /// <summary>闭合环：归一后的世界坐标多边形 + 哈希 + 面积 + 证据句柄 + 轴对齐/墙参数/冲突标志。</summary>
    internal sealed record RingPolygon(
        IReadOnlyList<double> Polygon, string PolygonHash, double AreaM2,
        IReadOnlyList<string> Evidence, bool AxisAligned, bool HasWidth, bool SourceConflict);

    /// <summary>边界判定容差（mm）：落在该距离内的点视为在边上/顶点上（内含）。</summary>
    private const double BoundaryTolerance = 1e-9;

    /// <summary>退化判据：|有向面积| 小于该值（mm²）即视为零面积环。</summary>
    private const double DegenerateArea = 1e-6;

    /// <summary>面积并列判据（mm²）：差值在此内视为同一面积，按坐标 tie-break。</summary>
    private const double AreaTieTolerance = 1e-6;

    /// <summary>射线法；边界（含顶点、边）算内含——矩形房间的内接矩形才能等于自身。</summary>
    internal static bool PointInPolygon(double x, double y, IReadOnlyList<double> poly)
    {
        if (poly is null || poly.Count < 6 || poly.Count % 2 != 0) return false;

        int n = poly.Count / 2;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = poly[i * 2], yi = poly[i * 2 + 1];
            double xj = poly[j * 2], yj = poly[j * 2 + 1];

            if (OnSegment(x, y, xi, yi, xj, yj)) return true;   // 边界优先：顶点/边一律内含

            // 半开区间 (yj, yi] 口径，避免水平边与顶点重复计数
            if ((yi > y) != (yj > y))
            {
                double xCross = xi + (y - yi) * (xj - xi) / (yj - yi);
                if (x < xCross) inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>
    /// 最大内接轴对齐矩形：GridStep 网格离散；四角/四边采样/内部采样全部内含；
    /// 面积并列取 X 最小再 Y 最小；面积 0 / 退化 / 空 → null。必须是唯一入口（后续 Reconstruct 只调它）。
    /// </summary>
    internal static InscribeRect? LargestInscribedRect(IReadOnlyList<double> poly)
    {
        if (poly is null || poly.Count < 6 || poly.Count % 2 != 0) return null;
        if (Math.Abs(SignedArea(poly)) < DegenerateArea) return null;   // 零面积环（共线三点等）

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < poly.Count; i += 2)
        {
            minX = Math.Min(minX, poly[i]); maxX = Math.Max(maxX, poly[i]);
            minY = Math.Min(minY, poly[i + 1]); maxY = Math.Max(maxY, poly[i + 1]);
        }

        int nx = (int)Math.Floor((maxX - minX) / GridStep);
        int ny = (int)Math.Floor((maxY - minY) / GridStep);
        if (nx <= 0 || ny <= 0) return null;
        // 网格单元数上限：超大环（如 R≈145m 的整层轮廓）→ 诚实返回 null 由调用方披露，而非 OOM/int 溢出
        if ((long)nx * ny > 4_000_000L) return null;

        // 单元可用矩阵：行优先 [j*nx + i]，j 沿 Y 递增
        var usable = new bool[nx * ny];
        for (int j = 0; j < ny; j++)
        {
            double y0 = minY + j * GridStep, y1 = y0 + GridStep;
            double ym = y0 + GridStep / 2;
            for (int i = 0; i < nx; i++)
            {
                double x0 = minX + i * GridStep, x1 = x0 + GridStep;
                double xm = x0 + GridStep / 2;
                usable[j * nx + i] =
                    PointInPolygon(x0, y0, poly) && PointInPolygon(x1, y0, poly) &&
                    PointInPolygon(x0, y1, poly) && PointInPolygon(x1, y1, poly) &&   // 四角
                    PointInPolygon(xm, y0, poly) && PointInPolygon(xm, y1, poly) &&
                    PointInPolygon(x0, ym, poly) && PointInPolygon(x1, ym, poly) &&   // 四边中点
                    PointInPolygon(xm, ym, poly);                                    // 中心
            }
        }

        double bestArea = 0;
        double bestX = 0, bestY = 0;
        int bestW = 0, bestH = 0;

        // 逐行直方图 + 单调栈：最大全 1 矩形 O(nx*ny)
        var heights = new int[nx];
        var stack = new int[nx + 1];
        for (int j = 0; j < ny; j++)
        {
            for (int i = 0; i < nx; i++)
                heights[i] = usable[j * nx + i] ? heights[i] + 1 : 0;

            int top = 0;
            for (int i = 0; i <= nx; i++)
            {
                int cur = i < nx ? heights[i] : 0;
                while (top > 0 && heights[stack[top - 1]] > cur)
                {
                    int h = heights[stack[--top]];
                    int left = top > 0 ? stack[top - 1] + 1 : 0;
                    int w = i - left;
                    double area = (double)w * GridStep * h * GridStep;
                    double rx = minX + left * GridStep;
                    double ry = minY + (j - h + 1) * GridStep;

                    bool better = area > bestArea + AreaTieTolerance
                        || (Math.Abs(area - bestArea) <= AreaTieTolerance
                            && area > 0
                            && (rx < bestX - BoundaryTolerance
                                || (Math.Abs(rx - bestX) <= BoundaryTolerance && ry < bestY - BoundaryTolerance)));
                    if (better)
                    {
                        bestArea = area; bestX = rx; bestY = ry; bestW = w; bestH = h;
                    }
                }
                if (i < nx) stack[top++] = i;
            }
        }

        if (bestArea <= 0) return null;
        return new InscribeRect(bestX, bestY, bestW * GridStep, bestH * GridStep);
    }

    /// <summary>
    /// 墙段 → noding（50mm 焊接，非网格取整）→ 平面图半边面遍历 → 有界闭合环（顺时针）。顺序确定。
    /// <para>
    /// 焊接：端点按 (X,Y) 字典序处理，逐个并入「代表点距其 ≤ <see cref="NodeTolerance"/> 的第一个已建簇」，
    /// 否则新建簇（代表点 = 簇内字典序最前点，量化 1e-6）。聚合判定按 3×3 邻域桶索引，与朴素全表扫描等价，
    /// 结果只依赖点集而非输入顺序；>50mm 的缺口不会跨簇合并。
    /// </para>
    /// <para>
    /// 面遍历：无向边先去重（双面墙），每条有向半边最多用一次；到达节点后按「焊接节点坐标」算出的出边角度
    /// 排序（逆时针环），取 twin 的<b>后继</b>——等价于「自入射线顺时针方向最近的那条出边」（标准 next-clockwise 面游走）。
    /// 该规则下每个有界面按顺时针收敛（有向面积为负，与 spec 的「墙面内侧」口径一致），外轮廓为逆时针；
    /// 只保留有界面，零面积/退化环丢弃。
    /// </para>
    /// <para>
    /// <b>弧墙剔除</b>：<see cref="WallSegment.IsArc"/> 为 true 的墙在 noding/建边<b>之前</b>剔除，永不成环边。
    /// 弧墙端点来自 bbox 导出的弦，弦是一条「假直线边界」：在密集节点处会与邻近直墙焊接，
    /// 悄悄闭出一个 AxisAligned/HasWidth 仍为 true 的<b>假房间</b>——spec §7/§11 明令禁止假房间，
    /// 故宁可少闭一个环也不凭空造墙。<c>arcWallsExcluded</c> 回报剔除条数，
    /// <b>调用方必须把该降级（环缺失/未闭合可能由弧墙引起）向上披露</b>，不得静默吞掉；
    /// 真实弧几何（圆心/半径/张角）是后续切片，本算子不支持。
    /// </para>
    /// </summary>
    internal static IReadOnlyList<RingPolygon> ExtractRings(IReadOnlyList<WallSegment> walls)
        => ExtractRings(walls, out _);

    /// <summary>
    /// 同 <see cref="ExtractRings(IReadOnlyList{WallSegment})"/>，并回报被剔除的弧墙条数。
    /// 弧墙一律剔除（弦会伪造直线边界、闭出假房间），<b>调用方必须披露该降级</b>；真实弧支持为后续切片。
    /// </summary>
    /// <param name="walls">墙段集合。</param>
    /// <param name="arcWallsExcluded">被剔除的 <see cref="WallSegment.IsArc"/> 墙条数（每条只计一次）。</param>
    internal static IReadOnlyList<RingPolygon> ExtractRings(
        IReadOnlyList<WallSegment> walls, out int arcWallsExcluded)
    {
        arcWallsExcluded = 0;
        if (walls is null || walls.Count == 0) return Array.Empty<RingPolygon>();

        // 弧墙（IsArc）先剔除：弦端点会在密集节点处焊接、静默闭出假房间（见 summary「弧墙剔除」）。
        int arcCount = 0;
        for (int i = 0; i < walls.Count; i++) if (walls[i].IsArc) arcCount++;
        IReadOnlyList<WallSegment> straightWalls = walls;
        if (arcCount > 0)
        {
            arcWallsExcluded = arcCount;
            var filtered = new List<WallSegment>(walls.Count - arcCount);
            for (int i = 0; i < walls.Count; i++) if (!walls[i].IsArc) filtered.Add(walls[i]);
            if (filtered.Count == 0) return Array.Empty<RingPolygon>();   // 全是弧墙 → 无环可提
            straightWalls = filtered;
        }

        var (nodes, clusterOf) = WeldNodes(straightWalls);

        // 无向边去重：同一对节点只保留一条边，但合并全部来源墙（证据/标志按并集口径）。
        var edgeWalls = new Dictionary<(int A, int B), List<WallSegment>>();
        for (int i = 0; i < straightWalls.Count; i++)
        {
            int a = clusterOf[2 * i], b = clusterOf[2 * i + 1];
            if (a < 0 || b < 0 || a == b) continue;   // 非有限端点或两端同簇（已被焊接吸收）
            var key = a < b ? (a, b) : (b, a);
            if (!edgeWalls.TryGetValue(key, out var list)) edgeWalls[key] = list = new List<WallSegment>();
            list.Add(straightWalls[i]);
        }
        if (edgeWalls.Count == 0) return Array.Empty<RingPolygon>();

        var keys = edgeWalls.Keys.ToList();
        keys.Sort((p, q) => p.A != q.A ? p.A.CompareTo(q.A) : p.B.CompareTo(q.B));   // 边序确定

        int edgeCount = keys.Count;
        var eA = new int[edgeCount];
        var eB = new int[edgeCount];
        for (int e = 0; e < edgeCount; e++) { eA[e] = keys[e].A; eB[e] = keys[e].B; }

        // 出边角度表：半边 2e = a→b，2e+1 = b→a；角度用焊接节点坐标（R5）。
        var outs = new List<(double Angle, int Half)>[nodes.Count];
        for (int n = 0; n < nodes.Count; n++) outs[n] = new List<(double Angle, int Half)>();
        var posOf = new int[edgeCount * 2];
        for (int e = 0; e < edgeCount; e++)
        {
            AddOutgoing(outs[eA[e]], nodes, eA[e], eB[e], 2 * e);
            AddOutgoing(outs[eB[e]], nodes, eB[e], eA[e], 2 * e + 1);
        }
        for (int n = 0; n < nodes.Count; n++)
        {
            outs[n].Sort((p, q) => p.Angle != q.Angle ? p.Angle.CompareTo(q.Angle) : p.Half.CompareTo(q.Half));
            for (int k = 0; k < outs[n].Count; k++) posOf[outs[n][k].Half] = k;
        }

        int FromOf(int h) => (h & 1) == 0 ? eA[h >> 1] : eB[h >> 1];
        int ToOf(int h) => (h & 1) == 0 ? eB[h >> 1] : eA[h >> 1];
        int NextHalf(int h)
        {
            var list = outs[ToOf(h)];
            int idx = posOf[h ^ 1];                        // twin 在到点出边环中的位置
            return list[(idx + 1) % list.Count].Half;      // twin 角度环后继 = 顺时针最近出边
        }

        var used = new bool[edgeCount * 2];
        var byHash = new Dictionary<string, RingPolygon>(StringComparer.Ordinal);
        var loopHalfs = new List<int>();

        for (int h0 = 0; h0 < used.Length; h0++)
        {
            if (used[h0]) continue;

            loopHalfs.Clear();
            int h = h0;
            while (!used[h])
            {
                used[h] = true;
                loopHalfs.Add(h);
                h = NextHalf(h);
                if (h == h0) break;
            }
            if (h != h0 || loopHalfs.Count < 3) continue;   // 未闭合或退化（悬边往返）

            var poly = new List<double>(loopHalfs.Count * 2);
            foreach (int hh in loopHalfs)
            {
                int n = FromOf(hh);
                poly.Add(nodes[n].X); poly.Add(nodes[n].Y);
            }

            double signed = SignedArea(poly);
            if (signed >= -DegenerateArea) continue;   // 只保留顺时针（有界面）

            IReadOnlyList<double> normalized;
            try { normalized = PolygonNormalizer.Normalize(poly); }
            catch (ArgumentException) { continue; }    // 量化后退化

            string hash = PolygonNormalizer.Hash(normalized);
            if (byHash.ContainsKey(hash)) continue;    // 同环去重

            var loopWalls = new List<WallSegment>();
            foreach (int hh in loopHalfs)
                foreach (var w in edgeWalls[keys[hh >> 1]])
                    if (!loopWalls.Contains(w)) loopWalls.Add(w);

            byHash[hash] = BuildRing(normalized, hash, Math.Abs(signed) / 1e6, loopWalls);
        }

        var result = byHash.Values.ToList();
        result.Sort((x, y) => string.CompareOrdinal(x.PolygonHash, y.PolygonHash));
        return result;
    }

    // ───────────────────────── Task 4b2：房间候选装配（锚点归属 / 置信度 / 标志） ─────────────────────────

    /// <summary>
    /// 房名文字（WalkedEntity）→ <see cref="RoomAnchor"/>：句柄取 <see cref="WalkedEntity.HandlePath"/>，
    /// 落点取世界坐标 <see cref="WalkedEntity.WorldX"/>/<see cref="WalkedEntity.WorldY"/>（检测器统一口径）。
    /// </summary>
    /// <param name="w">已遍历实体（房名文字/块内文字）。</param>
    /// <param name="name">房名（调用方归一后传入，本算子不做词表归一）。</param>
    public static RoomAnchor AnchorFromWalked(WalkedEntity w, string name)
    {
        ArgumentNullException.ThrowIfNull(w);
        return new RoomAnchor(w.HandlePath, name, w.WorldX, w.WorldY, w.SheetId);
    }

    /// <summary>
    /// 房间候选装配：墙段 → 闭合环（<see cref="ExtractRings(IReadOnlyList{WallSegment})"/>）→
    /// 逐个锚点归属「内含该落点的<b>最小</b>环」（面积并列按 <see cref="RingPolygon.PolygonHash"/> Ordinal tie-break）。
    /// <para>
    /// 置信度恒 &lt; <see cref="MaxConfidence"/>(0.75) &lt; 闸口 0.8：候选只做 overlay，必须人工确认才可被写入型 handler 消费。
    /// 有墙厚参数 0.75 / 仅图层约定 0.6 / 无环可依 0.4。
    /// </para>
    /// <para>
    /// <b>无命中不造假环</b>：环存在但落点不在任何环内 → <see cref="RoomCandidateFlags.Unassigned"/>（只列证据不归属）；
    /// 一条环都没有 → <see cref="RoomCandidateFlags.Assumed"/>。两者 Polygon 空、PolygonHash 空串、
    /// InscribeRect null（禁止自动布灯），置信度 0.4。
    /// </para>
    /// <para>
    /// <b>不臆造几何</b>：非轴对齐环 → <see cref="RoomCandidateFlags.Rotated"/> 且 InscribeRect 必为 null；
    /// 轴对齐但内接矩形内核返回 null（退化/网格上限）→ 追加 <see cref="RoomCandidateFlags.Assumed"/> 披露「不可自动放置」。
    /// 墙多源冲突与标注面积偏差（&gt; <see cref="AreaMismatchRatio"/>）只披露标志，<b>不改几何、不改面积</b>。
    /// </para>
    /// <para>
    /// 确定性：锚点按 <see cref="RoomAnchor.Handle"/> Ordinal 排序后逐个产出，环提取本身与墙输入顺序无关，
    /// 故同一锚点集在墙序重排下得到相同的 Id/Polygon/PolygonHash/Flags 序列。
    /// </para>
    /// </summary>
    /// <param name="walls">墙段集合（弧墙已在 <see cref="ExtractRings(IReadOnlyList{WallSegment})"/> 内部剔除）。</param>
    /// <param name="anchors">房名落点锚点。</param>
    /// <param name="labelAreas">图面标注面积（可空；仅用于 AreaMismatch 披露，同名取首个 label&gt;0 的项）。</param>
    public static IReadOnlyList<RoomCandidate> Reconstruct(
        IReadOnlyList<WallSegment> walls,
        IReadOnlyList<RoomAnchor> anchors,
        IReadOnlyList<RoomLabelArea>? labelAreas = null)
    {
        var rings = ExtractRings(walls ?? Array.Empty<WallSegment>());
        if (anchors is null || anchors.Count == 0) return Array.Empty<RoomCandidate>();

        // 锚点序确定：Handle Ordinal（与输入顺序无关）
        var ordered = anchors.ToArray();
        Array.Sort(ordered, (p, q) => string.CompareOrdinal(p.Handle, q.Handle));

        var result = new List<RoomCandidate>(ordered.Length);
        foreach (var anchor in ordered)
        {
            var ring = SmallestContainingRing(rings, anchor.X, anchor.Y);

            if (ring is null)
            {
                // 环存在却无命中 = Unassigned；一条环都没有 = Assumed。两者都不产出几何。
                var miss = rings.Count > 0 ? RoomCandidateFlags.Unassigned : RoomCandidateFlags.Assumed;
                result.Add(new RoomCandidate(
                    "room-" + anchor.Handle, anchor.Name, anchor.SheetId,
                    Array.Empty<double>(), null, 0, ConfAssumed, Provenance.GeometryInference,
                    Array.Empty<string>(), miss, string.Empty, false, null, null));
                continue;
            }

            var flags = RoomCandidateFlags.None;
            if (!ring.AxisAligned) flags |= RoomCandidateFlags.Rotated;
            if (ring.SourceConflict) flags |= RoomCandidateFlags.SourceConflict;
            if (IsAreaMismatch(ring.AreaM2, anchor.Name, labelAreas)) flags |= RoomCandidateFlags.AreaMismatch;

            InscribeRect? rect = null;
            if (ring.AxisAligned)
            {
                rect = LargestInscribedRect(ring.Polygon);
                if (rect is null) flags |= RoomCandidateFlags.Assumed;   // 轴对齐但不可放置：披露，不猜
            }

            double confidence = Math.Min(ring.HasWidth ? MaxConfidence : ConfNoWallParams, MaxConfidence);

            result.Add(new RoomCandidate(
                "room-" + anchor.Handle, anchor.Name, anchor.SheetId,
                ring.Polygon, rect, ring.AreaM2, confidence,
                ring.HasWidth ? Provenance.NativeParameter : Provenance.GeometryInference,
                ring.Evidence, flags, ring.PolygonHash, false, null, null));
        }
        return result;
    }

    /// <summary>内含落点的最小环；面积并列按 PolygonHash Ordinal 取最小（确定性）。无命中 → null。</summary>
    private static RingPolygon? SmallestContainingRing(IReadOnlyList<RingPolygon> rings, double x, double y)
    {
        RingPolygon? best = null;
        for (int i = 0; i < rings.Count; i++)
        {
            var r = rings[i];
            if (!PointInPolygon(x, y, r.Polygon)) continue;
            if (best is null) { best = r; continue; }

            int byArea = r.AreaM2.CompareTo(best.AreaM2);
            if (byArea < 0 || (byArea == 0 && string.CompareOrdinal(r.PolygonHash, best.PolygonHash) < 0))
                best = r;
        }
        return best;
    }

    /// <summary>
    /// 同名标注面积与几何面积的相对偏差是否 &gt; <see cref="AreaMismatchRatio"/>。
    /// 只披露不修正：同名取首个 label&gt;0 的项（零/负标注面积无意义，跳过避免除零）。
    /// </summary>
    private static bool IsAreaMismatch(double areaM2, string? name, IReadOnlyList<RoomLabelArea>? labelAreas)
    {
        if (labelAreas is null || name is null) return false;
        for (int i = 0; i < labelAreas.Count; i++)
        {
            var label = labelAreas[i];
            if (label is null || !(label.AreaM2 > 0)) continue;
            if (!string.Equals(label.Name, name, StringComparison.Ordinal)) continue;
            return Math.Abs(areaM2 - label.AreaM2) / label.AreaM2 > AreaMismatchRatio;
        }
        return false;
    }

    /// <summary>环记录装配：轴对齐/墙参数/冲突标志与去重排序后的证据句柄。</summary>
    private static RingPolygon BuildRing(
        IReadOnlyList<double> polygon, string hash, double areaM2, List<WallSegment> walls)
    {
        bool axisAligned = true, hasWidth = true, conflict = false;
        var handles = new List<string>();
        foreach (var w in walls)
        {
            axisAligned &= IsAxisAligned(w);
            hasWidth &= w.TotalWidth > 0 && w.Source != WallSource.LayerConvention;
            conflict |= w.SourceConflict;
            if (w.Handle is not null && !handles.Contains(w.Handle)) handles.Add(w.Handle);
        }
        handles.Sort(StringComparer.Ordinal);
        return new RingPolygon(polygon, hash, areaM2, handles, axisAligned, hasWidth, conflict);
    }

    /// <summary>墙方向与 X/Y 夹角是否都在 <see cref="AxisAlignToleranceDeg"/> 内（零长墙视为对齐）。</summary>
    private static bool IsAxisAligned(WallSegment w)
    {
        double dx = Math.Abs(w.X2 - w.X1), dy = Math.Abs(w.Y2 - w.Y1);
        if (dx <= BoundaryTolerance && dy <= BoundaryTolerance) return true;
        double fromX = Math.Atan2(dy, dx) / DegToRad;          // [0,90]
        return fromX <= AxisAlignToleranceDeg || 90.0 - fromX <= AxisAlignToleranceDeg;
    }

    /// <summary>把一条有向半边按角度（焊接节点坐标，[0,2π)）登记到起点的出边环。</summary>
    private static void AddOutgoing(
        List<(double Angle, int Half)> bucket, List<(double X, double Y)> nodes, int from, int to, int half)
    {
        double dx = nodes[to].X - nodes[from].X, dy = nodes[to].Y - nodes[from].Y;
        double angle = Math.Atan2(dy, dx);
        if (angle < 0) angle += 2 * Math.PI;
        bucket.Add((angle, half));
    }

    /// <summary>
    /// 端点焊接：按 (X,Y) 字典序逐个并入代表点距离 ≤ <see cref="NodeTolerance"/> 的最早簇，否则新建。
    /// 返回节点坐标（代表点，量化 1e-6）与每个端点所属簇（-1 = 非有限坐标，后续丢弃）。
    /// </summary>
    private static (List<(double X, double Y)> Nodes, int[] ClusterOf) WeldNodes(IReadOnlyList<WallSegment> walls)
    {
        int count = walls.Count * 2;
        var raw = new (double X, double Y)[count];
        for (int i = 0; i < walls.Count; i++)
        {
            raw[2 * i] = (walls[i].X1, walls[i].Y1);
            raw[2 * i + 1] = (walls[i].X2, walls[i].Y2);
        }

        var order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        Array.Sort(order, (p, q) =>
        {
            int c = raw[p].X.CompareTo(raw[q].X);
            if (c != 0) return c;
            c = raw[p].Y.CompareTo(raw[q].Y);
            return c != 0 ? c : p.CompareTo(q);
        });

        var nodes = new List<(double X, double Y)>();
        var clusterOf = new int[count];
        var buckets = new Dictionary<(long Cx, long Cy), List<int>>();
        double tol2 = NodeTolerance * NodeTolerance;

        foreach (int p in order)
        {
            var (x, y) = raw[p];
            if (!double.IsFinite(x) || !double.IsFinite(y)) { clusterOf[p] = -1; continue; }

            long cx = (long)Math.Floor(x / NodeTolerance), cy = (long)Math.Floor(y / NodeTolerance);
            int best = -1;
            for (long dx = -1; dx <= 1; dx++)
            {
                for (long dy = -1; dy <= 1; dy++)
                {
                    if (!buckets.TryGetValue((cx + dx, cy + dy), out var ids)) continue;
                    foreach (int id in ids)
                    {
                        if (best >= 0 && id >= best) continue;          // 只认创建更早的簇
                        double ddx = nodes[id].X - x, ddy = nodes[id].Y - y;
                        if (ddx * ddx + ddy * ddy <= tol2) best = id;
                    }
                }
            }

            if (best < 0)
            {
                best = nodes.Count;
                nodes.Add((Math.Round(x, 6), Math.Round(y, 6)));       // 代表点量化 1e-6
                if (!buckets.TryGetValue((cx, cy), out var list)) buckets[(cx, cy)] = list = new List<int>();
                list.Add(best);
            }
            clusterOf[p] = best;
        }

        return (nodes, clusterOf);
    }

    /// <summary>点是否落在闭合线段上（含端点），容差 <see cref="BoundaryTolerance"/>。</summary>
    private static bool OnSegment(double x, double y, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double len2 = dx * dx + dy * dy;
        if (len2 <= BoundaryTolerance) // 退化为点
            return Math.Abs(x - x1) <= BoundaryTolerance && Math.Abs(y - y1) <= BoundaryTolerance;

        double cross = (x - x1) * dy - (y - y1) * dx;
        // 点到直线距离 = |cross| / len；与容差同量纲比较前两边乘 len
        if (Math.Abs(cross) > BoundaryTolerance * Math.Sqrt(len2)) return false;

        double t = ((x - x1) * dx + (y - y1) * dy) / len2;
        return t >= -1e-9 && t <= 1 + 1e-9;
    }

    /// <summary>有向面积（shoelace，逆时针为正；首尾不重复）。</summary>
    private static double SignedArea(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        double sum = 0;
        for (int i = 0, j = n - 1; i < n; j = i++)
            sum += poly[j * 2] * poly[i * 2 + 1] - poly[i * 2] * poly[j * 2 + 1];
        return sum / 2;
    }
}

/// <summary>
/// 房名落点锚点：句柄（块内为 <c>"{parent}:{i}"</c> 路径）+ 房名 + 世界坐标落点 + 幅面。
/// 由 <see cref="RoomReconstructor.AnchorFromWalked"/> 从房名文字产出。
/// </summary>
public sealed record RoomAnchor(string Handle, string Name, double X, double Y, string? SheetId);

/// <summary>图面标注面积（房名旁标注的 m²）：只用于 AreaMismatch 披露，永不回写几何。</summary>
public sealed record RoomLabelArea(string Name, double AreaM2);
