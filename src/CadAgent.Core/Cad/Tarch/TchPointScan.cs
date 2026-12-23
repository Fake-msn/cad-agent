// 天正坐标扫描（TchPointScan）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：天正对象的位置场以压缩 BitDouble 三元组 / 相邻原始 double 对写入，无法按
// 字节对齐扫出。本文件在每个位起点做形状判别扫描（scan_point_triples* / scan_raw_xy_positions_before
// / scan_contiguous_xy_run_before / scan_pipe_vertex_triples_before），提供布局解释
// （points_from_triples）、内联管线串提取（extract_inline_pipe_run）与 ReadPoly2D 轮廓
// 多边形扫描/细分（scan_outline_polygon / tessellate_outline，弧细分助手移植自
// rust/crates/cad-kernel/src/curves/{bulge,policy,shallow}.rs 同基线）。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>扫描出的压缩 BitDouble 三元组（对应 Rust TchPointTriple）。</summary>
/// <param name="StartBit">三元组起始位。</param>
/// <param name="EndBit">三元组字段终点（尾随高度探测不得移动它）。</param>
/// <param name="Values">三个槽位的值 [a, b, c]。</param>
/// <param name="HeightAfter">三元组后紧跟的压缩 BitDouble，落进注释高度带时取值。</param>
public sealed record TchPointTriple(long StartBit, long EndBit, double[] Values, double? HeightAfter);

/// <summary>三元组经布局解释后的位置点（对应 Rust TchPoint）。</summary>
public sealed record TchPoint(double X, double Y, double Z, long StartBit, long EndBit, string Order);

/// <summary>
/// 相邻原始 X/Y double 对（对应 Rust TchRawPoint + 移植补全 EndBit）：Rust 结构体无
/// end_bit，本记录按 brief 契约补 x,y 位窗终点 start+128（与 TchPointTriple 的
/// 「字段终点不含高度探测」语义一致）。
/// </summary>
public sealed record TchRawPoint(long StartBit, long EndBit, double X, double Y, double? HeightAfter);

/// <summary>轮廓多边形一个顶点：位置 + 自其起边的 bulge（对应 Rust TchOutlineVertex）。</summary>
public sealed record TchOutlineVertex(double X, double Y, double Bulge);

/// <summary>
/// 从类负载恢复的多边形轮廓（对应 Rust TchOutline）：TchExport2::ReadPoly2D 布局——
/// flags 字节、顶点数字节、每顶点 raw X + raw Y + 压缩 BitDouble bulge。
/// </summary>
public sealed class TchOutline
{
    public byte Flags;
    public long BitOffset;
    public List<TchOutlineVertex> Vertices = new();
}

/// <summary>天正位置/轮廓扫描（对应 Rust scan_point_triples* 等一族）。</summary>
public static class TchPointScan
{
    /// <summary>三元组后注释高度带下界（含；对应 Rust MIN_ANNOTATION_HEIGHT）。</summary>
    public const double MinAnnotationHeight = 0.5;

    /// <summary>三元组后注释高度带上界（含；对应 Rust MAX_ANNOTATION_HEIGHT）。</summary>
    public const double MaxAnnotationHeight = 50.0;

    /// <summary>管线族 B 提取的跨距上限（对应 Rust MAX_ELEVATION_PAIR_SPAN）。</summary>
    private const double MaxElevationPairSpan = 100_000.0;

    /// <summary>直段顶点位宽（对应 Rust STRAIGHT_VERTEX_BITS = 130）。</summary>
    private const long StraightVertexBits = 130;

    /// <summary>水平坐标合理带（对应 Rust plausible_horizontal）：有限且 1 < |v| < 1e8。</summary>
    private static bool PlausibleHorizontal(double v)
    {
        return double.IsFinite(v) && Math.Abs(v) > 1.0 && Math.Abs(v) < 1.0e8;
    }

    /// <summary>轮廓坐标合理带（对应 Rust outline_plausible）：有限且 1 < |v| < 1e7。</summary>
    private static bool OutlinePlausible(double v)
    {
        return double.IsFinite(v) && Math.Abs(v) > 1.0 && Math.Abs(v) < 1.0e7;
    }

    /// <summary>
    /// 逐位起点扫描三个连续 BitDouble（对应 Rust scan_point_triples_before）。
    /// </summary>
    public static List<TchPointTriple> ScanPointTriplesBefore(byte[] data, long limitBits)
    {
        return ScanPointTriplesImpl(data, limitBits, false);
    }

    /// <summary>
    /// 内联代（AC1018）严格变体（对应 Rust scan_point_triples_strict_before）：
    /// 两个平面坐标均水平合理且 Z 精确为零；宽松形状任一槽零即收，会放进模板工件
    /// （X=模板常量、Y=0、Z=注释比例）。
    /// </summary>
    public static List<TchPointTriple> ScanPointTriplesStrictBefore(byte[] data, long limitBits)
    {
        return ScanPointTriplesImpl(data, limitBits, true);
    }

    private static List<TchPointTriple> ScanPointTriplesImpl(byte[] data, long limitBits, bool strictInline)
    {
        var outList = new List<TchPointTriple>();
        long bits = Math.Min(limitBits, (long)data.Length * 8L);
        for (long start = 0; start < Math.Max(bits - 8, 0); start++)
        {
            var reader = new TchBitReader(data, start);
            double? aOpt = reader.ReadBitDouble();
            if (aOpt is not double a || !PlausibleHorizontal(a))
            {
                continue;
            }
            double? bOpt = reader.ReadBitDouble();
            if (bOpt is not double b)
            {
                continue;
            }
            double? cOpt = reader.ReadBitDouble();
            if (cOpt is not double c)
            {
                continue;
            }
            bool plausible = double.IsFinite(a) && Math.Abs(a) < 1.0e8
                && double.IsFinite(b) && Math.Abs(b) < 1.0e8
                && double.IsFinite(c) && Math.Abs(c) < 1.0e8;
            bool accept;
            if (strictInline)
            {
                int horizontalCount = (PlausibleHorizontal(a) ? 1 : 0) + (PlausibleHorizontal(b) ? 1 : 0);
                accept = plausible && horizontalCount == 2 && c == 0.0;
            }
            else
            {
                // 2007+ 共享形状：三槽至少两槽水平合理且至少一槽精确为零（存储的平面位
                // 把 Z 写成两位压缩 BitDouble 精确零）。
                int horizontalCount = (PlausibleHorizontal(a) ? 1 : 0)
                    + (PlausibleHorizontal(b) ? 1 : 0)
                    + (PlausibleHorizontal(c) ? 1 : 0);
                int exactZeroCount = (a == 0.0 ? 1 : 0) + (b == 0.0 ? 1 : 0) + (c == 0.0 ? 1 : 0);
                accept = plausible && horizontalCount >= 2 && exactZeroCount > 0;
            }
            if (!accept)
            {
                continue;
            }
            // 三元组终点须在高度探测前捕获：消费者拿 end_bit 与流边界比较，探测不得移动它。
            long tripleEnd = reader.Position;
            double? probed = reader.ReadBitDouble();
            double? heightAfter = probed is double h
                && double.IsFinite(h)
                && h >= MinAnnotationHeight
                && h <= MaxAnnotationHeight
                    ? h
                    : null;
            outList.Add(new TchPointTriple(start, tripleEnd, new[] { a, b, c }, heightAfter));
        }
        return outList;
    }

    /// <summary>
    /// 管线感知变体（对应 Rust scan_pipe_vertex_triples_before）：T20 v9 管线首顶点 Z
    /// 精确零、后顶点带真实标高（如 1500/3000mm），精确零硬性要求会丢直段末端。此变体
    /// 接受 Z 落在合理建筑标高带的三元组；顶点彼此相接，故不探测尾随高度。
    /// </summary>
    public static List<TchPointTriple> ScanPipeVertexTriplesBefore(byte[] data, long limitBits)
    {
        var outList = new List<TchPointTriple>();
        long bits = Math.Min(limitBits, (long)data.Length * 8L);
        for (long start = 0; start < Math.Max(bits - 8, 0); start++)
        {
            var reader = new TchBitReader(data, start);
            double? aOpt = reader.ReadBitDouble();
            if (aOpt is not double a || !PlausibleHorizontal(a))
            {
                continue;
            }
            double? bOpt = reader.ReadBitDouble();
            if (bOpt is not double b)
            {
                continue;
            }
            double? cOpt = reader.ReadBitDouble();
            if (cOpt is not double c)
            {
                continue;
            }
            if (!PlausibleHorizontal(b))
            {
                continue;
            }
            // Z 是压缩精确零平面坐标或建筑标高。紧界重要：重叠工件会把 X 坐标解进 Z 槽，
            // 图面尺度的 X 值（百万级）不得当标高放行。
            bool zOk = c == 0.0 || (Math.Abs(c) >= 1.0 && Math.Abs(c) < 1.0e5);
            if (zOk)
            {
                outList.Add(new TchPointTriple(start, reader.Position, new[] { a, b, c }, null));
            }
        }
        return outList;
    }

    /// <summary>
    /// 扫描相邻原始 X/Y double 对（对应 Rust scan_raw_xy_positions_before）：部分天正类
    /// （T20/T8 标高标注）用两个全宽 double 而非压缩三元组写平面位。两者均须水平合理。
    /// </summary>
    public static List<TchRawPoint> ScanRawXyPositionsBefore(byte[] data, long limitBits)
    {
        var outList = new List<TchRawPoint>();
        long bits = Math.Min(limitBits, (long)data.Length * 8L);
        for (long start = 0; start < Math.Max(bits - 128, 0); start++)
        {
            double? xOpt = new TchBitReader(data, start).ReadRawDouble();
            if (xOpt is not double x || !PlausibleHorizontal(x))
            {
                continue;
            }
            double? yOpt = new TchBitReader(data, start + 64).ReadRawDouble();
            if (yOpt is not double y || !PlausibleHorizontal(y))
            {
                continue;
            }
            if (outList.Any(p => Math.Abs(p.X - x) <= 1e-7 && Math.Abs(p.Y - y) <= 1e-7))
            {
                continue;
            }
            double? probed = new TchBitReader(data, start + 128).ReadBitDouble();
            double? heightAfter = probed is double v && double.IsFinite(v) && v > 0.0 && v < 10000.0 ? v : null;
            outList.Add(new TchRawPoint(start, start + 128, x, y, heightAfter));
        }
        return outList;
    }

    /// <summary>
    /// 扫描恰好隔 128 bit 的连续 raw y,x 对串（对应 Rust scan_contiguous_xy_run_before），
    /// 即天正点表的存储形状；返回最长（≥2 点）的串。
    /// </summary>
    public static List<(double X, double Y)> ScanContiguousXyRunBefore(byte[] data, long limitBits)
    {
        long bits = Math.Min(limitBits, (long)data.Length * 8L);
        var best = new List<(double X, double Y)>();
        long start = 0;
        while (start + 128 <= bits)
        {
            (double X, double Y)? first = ReadXyPair(data, start);
            if (first is not (double x0, double y0))
            {
                start += 1;
                continue;
            }
            var run = new List<(double X, double Y)> { (x0, y0) };
            long bit = start + 128;
            while (bit + 128 <= bits)
            {
                (double X, double Y)? pair = ReadXyPair(data, bit);
                if (pair is not (double x, double y))
                {
                    break;
                }
                run.Add((x, y));
                bit += 128;
            }
            if (run.Count >= 2 && run.Count > best.Count)
            {
                best = run;
            }
            // 跳过本串：内部嵌套窗只能产出更短的串，逐位重扫长串是平方级噪声。
            start = Math.Max(bit, start + 1);
        }
        return best;
    }

    /// <summary>读 raw y,x 对（y 在 bit、x 在 bit+64；两序均水平合理才算命中）。</summary>
    private static (double X, double Y)? ReadXyPair(byte[] data, long bit)
    {
        double? yOpt = new TchBitReader(data, bit).ReadRawDouble();
        double? xOpt = new TchBitReader(data, bit + 64).ReadRawDouble();
        if (yOpt is not double y || xOpt is not double x)
        {
            return null;
        }
        return PlausibleHorizontal(x) && PlausibleHorizontal(y) ? (x, y) : null;
    }

    /// <summary>
    /// 按观测到的两种布局解释三元组并只保留图框内的位置（对应 Rust points_from_triples）：
    /// <c>xyz</c> = (x,y,z)；<c>yzx</c> = (y,z,x)（ObjectARX filer 点写序之一）。
    /// </summary>
    public static List<TchPoint> PointsFromTriples(IReadOnlyList<TchPointTriple> triples,
        (double MinX, double MinY, double MaxX, double MaxY)? bounds, double padRatio)
    {
        var outList = new List<TchPoint>();
        foreach (TchPointTriple triple in triples)
        {
            double a = triple.Values[0], b = triple.Values[1], c = triple.Values[2];
            foreach ((double x, double y, double z, string order) in new[]
            {
                (a, b, c, "xyz"), (c, a, b, "yzx"),
            })
            {
                if (!PlausibleHorizontal(x) || !PlausibleHorizontal(y) || !double.IsFinite(z) || Math.Abs(z) > 1.0e5)
                {
                    continue;
                }
                if (bounds is (double xmin, double ymin, double xmax, double ymax))
                {
                    double pad = Math.Max(Math.Max(xmax - xmin, ymax - ymin), 1.0) * padRatio;
                    if (x < xmin - pad || x > xmax + pad || y < ymin - pad || y > ymax + pad)
                    {
                        continue;
                    }
                }
                bool duplicate = outList.Any(p =>
                    Math.Abs(p.X - x) <= 1e-7 && Math.Abs(p.Y - y) <= 1e-7 && Math.Abs(p.Z - z) <= 1e-7);
                if (!duplicate)
                {
                    outList.Add(new TchPoint(x, y, z, triple.StartBit, triple.EndBit, order));
                }
            }
        }
        return outList;
    }

    /// <summary>
    /// 从扫描出的压缩三元组提取 AC1018 内联代管线串（对应 Rust extract_inline_pipe_run）。
    /// A 族：不间断压缩链顶点（相邻三元组 end==start、Z 全压缩零、相邻顶点共享一坐标）；
    /// B 族：起点双写（z=0 与 z=标高）+ 后续孤立终点。重叠工件复用链值于移位窗，进不了
    /// 精确 end==start 邻接——链连续性是两族共同的噪声门。
    /// </summary>
    public static List<(double X, double Y)>? ExtractInlinePipeRun(IReadOnlyList<TchPointTriple> triples)
    {
        var seq = triples
            .Select(t => (StartBit: t.StartBit, EndBit: t.EndBit,
                Xy: (X: t.Values[0], Y: t.Values[1]), Z: t.Values[2]))
            .OrderBy(t => t.StartBit)
            .ToList();
        bool SameXy((double X, double Y) p, (double X, double Y) q)
            => Math.Abs(p.X - q.X) < 1e-6 && Math.Abs(p.Y - q.Y) < 1e-6;

        // 碰撞证据只用出现≥2 次的 z 值：真实标高在双写副本或一致链中重复，重叠噪声
        // 只落一次。零排除在外（多数管线的压缩零标高，且贴 x=0/y=0 轴的管线不得与之碰撞）。
        var zs = seq
            .Where(t => double.IsFinite(t.Z) && Math.Abs(t.Z) > 1e-9)
            .Select(t => t.Z)
            .OrderBy(z => z)
            .ToList();
        var repeatedZ = new List<double>();
        int zi = 0;
        while (zi < zs.Count)
        {
            int zj = zi + 1;
            while (zj < zs.Count && Math.Abs(zs[zj] - zs[zi]) < 1e-9)
            {
                zj++;
            }
            if (zj - zi >= 2 && !repeatedZ.Any(v => Math.Abs(v - zs[zi]) < 1e-9))
            {
                repeatedZ.Add(zs[zi]);
            }
            zi = zj;
        }

        // 邻接索引：按 start bit 键控，串链 O(N) 查找而非两两扫描。
        var byStartBit = new Dictionary<long, List<int>>();
        for (int idx = 0; idx < seq.Count; idx++)
        {
            if (!byStartBit.TryGetValue(seq[idx].StartBit, out List<int>? list))
            {
                list = new List<int>();
                byStartBit[seq[idx].StartBit] = list;
            }
            list.Add(idx);
        }

        var chains = new List<List<(long StartBit, (double X, double Y) Xy, double Z)>>();
        bool[] used = new bool[seq.Count];
        for (int start = 0; start < seq.Count; start++)
        {
            if (used[start])
            {
                continue;
            }
            var chain = new List<(long StartBit, (double X, double Y) Xy, double Z)>();
            int cur = start;
            while (true)
            {
                if (used[cur])
                {
                    break;
                }
                used[cur] = true;
                chain.Add((seq[cur].StartBit, seq[cur].Xy, seq[cur].Z));
                int? next = null;
                if (byStartBit.TryGetValue(seq[cur].EndBit, out List<int>? cands))
                {
                    foreach (int cand in cands)
                    {
                        if (cand == cur || used[cand])
                        {
                            continue;
                        }
                        // 同起点多窗（嵌套重叠窗）时最长前向链接胜；同长保留先见者。
                        if (next is not int prev)
                        {
                            next = cand;
                        }
                        else if (seq[prev].EndBit - seq[prev].StartBit < seq[cand].EndBit - seq[cand].StartBit)
                        {
                            next = cand;
                        }
                    }
                }
                if (next is not int nxt)
                {
                    break;
                }
                cur = nxt;
            }
            chains.Add(chain);
        }

        // A 族：最长的坐标各异轴对齐顶点链，且携带一个一致标高。工件链把真实坐标
        // 重开窗进 Z 槽，其 Z 永不一致。
        var best = new List<(double X, double Y)>();
        foreach (var chain in chains)
        {
            var verts = new List<(double X, double Y)>();
            var chainZs = new List<double>();
            foreach (var c in chain)
            {
                if (verts.Count == 0 || !SameXy(verts[^1], c.Xy))
                {
                    verts.Add(c.Xy);
                    chainZs.Add(c.Z);
                }
            }
            if (verts.Count < 2)
            {
                continue;
            }
            bool zConsistent = true;
            for (int k = 0; k + 1 < chainZs.Count; k++)
            {
                // 上游 keep 谓词 |Δz| < 1e-9 的正向形（tarch_binary.rs:1306 `zs.windows(2)
                // .all(|w| (w[0]-w[1]).abs() < 1e-9)`，R14 裁定）：NaN 差值比较恒假 → 视为
                // 不一致弃链，NaN/∞ 扫描噪声安静拒绝；否定形 >= 1e-9 会把 NaN 链误判一致。
                if (!(Math.Abs(chainZs[k] - chainZs[k + 1]) < 1e-9))
                {
                    zConsistent = false;
                    break;
                }
            }
            // 碰撞门只对含对角段的链生效：全正交链靠轴共享 + 标高一致解码（如从前），
            // 不能在栅格线坐标恰等于管线标高处回归；对角链才是重开窗工件的居所。
            bool rectilinear = true;
            for (int k = 0; k + 1 < verts.Count; k++)
            {
                if (Math.Abs(verts[k].X - verts[k + 1].X) >= 1e-6 && Math.Abs(verts[k].Y - verts[k + 1].Y) >= 1e-6)
                {
                    rectilinear = false;
                    break;
                }
            }
            bool rotated = !rectilinear && verts.Any(v =>
                repeatedZ.Any(z => Math.Abs(v.X - z) < 1e-6 || Math.Abs(v.Y - z) < 1e-6));
            if (zConsistent && !rotated && verts.Count > best.Count)
            {
                best = verts;
            }
        }
        if (best.Count >= 2)
        {
            return best;
        }

        // B 族回退：连续对里的重复起点（不同 Z），然后取对后的【第一个】轴对齐相异三元组
        // 为终点（类布局先写起点副本再写终点；取最后候选会让迟来的重读窗抢占真终点）。
        (double X, double Y)? startXy = null;
        long startEndBit = 0;
        for (int i = 0; i < seq.Count && startXy is null; i++)
        {
            if (!byStartBit.TryGetValue(seq[i].EndBit, out List<int>? cands))
            {
                continue;
            }
            foreach (int j in cands)
            {
                if (j != i && SameXy(seq[i].Xy, seq[j].Xy) && Math.Abs(seq[i].Z - seq[j].Z) > 1e-9)
                {
                    startXy = seq[i].Xy;
                    startEndBit = seq[j].EndBit;
                    break;
                }
            }
        }
        (double X, double Y)? endXy = null;
        if (startXy is (double sx, double sy))
        {
            // 按位序的轴对齐候选：优先不碰撞者；全碰撞时仍取第一个（该段按构造是轴对齐的，
            // 端点落在恰等于管线标高的栅格线上是合法的）。
            var candidates = new List<int>();
            for (int i = 0; i < seq.Count; i++)
            {
                var t = seq[i];
                if (t.StartBit > startEndBit
                    && !SameXy(t.Xy, (sx, sy))
                    && (Math.Abs(t.Xy.X - sx) < 1e-6 || Math.Abs(t.Xy.Y - sy) < 1e-6))
                {
                    candidates.Add(i);
                }
            }
            bool Collides((double X, double Y) xy)
                => repeatedZ.Any(z => Math.Abs(xy.X - z) < 1e-6 || Math.Abs(xy.Y - z) < 1e-6);
            int chosen = -1;
            foreach (int i in candidates)
            {
                if (!Collides(seq[i].Xy))
                {
                    chosen = i;
                    break;
                }
            }
            if (chosen < 0 && candidates.Count > 0)
            {
                chosen = candidates[0];
            }
            if (chosen >= 0)
            {
                endXy = seq[chosen].Xy;
            }
        }
        if (startXy is (double sX, double sY) && endXy is (double eX, double eY))
        {
            double len = Math.Sqrt(((eX - sX) * (eX - sX)) + ((eY - sY) * (eY - sY)));
            // 退化守卫与单位无关：端点已超出重合容差，任何正有限长度即真段（短公制串须存活）。
            // 上限是经验性承重：去掉后立刻放进图框外几十万单位的扫描工件端点。
            if (len > 0.0 && double.IsFinite(len) && len < MaxElevationPairSpan)
            {
                return new List<(double X, double Y)> { (sX, sY), (eX, eY) };
            }
            return null;
        }
        return null;
    }

    /// <summary>
    /// 逐位偏移扫描轮廓多边形并保留全顶点合理的最长候选
    /// （对应 Rust scan_outline_polygon）。
    /// </summary>
    public static TchOutline? ScanOutlinePolygon(byte[] data)
    {
        long limit = (long)data.Length * 8L;
        if (limit < 256)
        {
            return null;
        }
        TchOutline? best = null;
        for (long offset = 0; offset < limit - StraightVertexBits; offset++)
        {
            TchOutline? candidate = TryReadOutlineAt(data, offset, limit);
            if (candidate is null)
            {
                continue;
            }
            if (best is null || candidate.Vertices.Count > best.Vertices.Count)
            {
                best = candidate;
            }
        }
        return best;
    }

    private static TchOutline? TryReadOutlineAt(byte[] data, long offset, long limit)
    {
        var reader = new TchBitReader(data, offset);
        if (reader.Position + 16 > limit)
        {
            return null;
        }
        ulong? flagsOpt = reader.ReadBits(8);
        ulong? countOpt = reader.ReadBits(8);
        if (flagsOpt is not ulong flags || countOpt is not ulong count)
        {
            return null;
        }
        // 多边形段至少三顶点——一个例外：两顶点都带弧 bulge 时闭合成圆段（圆柱）。
        // 直线两顶点「轮廓」只是线段，收下会把半扫矩形画成假线。
        if (count < 2 || count > 64)
        {
            return null;
        }
        var vertices = new List<TchOutlineVertex>();
        for (ulong i = 0; i < count; i++)
        {
            if (reader.Position + StraightVertexBits > limit)
            {
                return null;
            }
            double? xOpt = reader.ReadRawDouble();
            double? yOpt = reader.ReadRawDouble();
            double? bulgeOpt = reader.ReadBitDouble();
            if (xOpt is not double x || yOpt is not double y || bulgeOpt is not double bulge)
            {
                return null;
            }
            if (!OutlinePlausible(x) || !OutlinePlausible(y))
            {
                return null;
            }
            vertices.Add(new TchOutlineVertex(x, y, bulge));
        }
        if (vertices.Count == 2 && vertices.Any(v => v.Bulge == 0.0))
        {
            return null;
        }
        return new TchOutline { Flags = (byte)flags, BitOffset = offset, Vertices = vertices };
    }

    /// <summary>
    /// 把 ReadPoly2D 轮廓细分（对应 Rust tessellate_outline）：bulge = tan(圆心角/4)，
    /// 零 bulge 直边直通。<paramref name="arcSegments"/> 是每整圆的最大分割数（半圆用一半）。
    /// 弧细分助手同源于 cad-kernel curves/{bulge,policy,shallow}.rs 同基线（见文件头）。
    /// </summary>
    public static List<(double X, double Y)> TessellateOutline(TchOutline outline, int arcSegments)
    {
        var outList = new List<(double X, double Y)>();
        int n = outline.Vertices.Count;
        if (n < 2)
        {
            return outList;
        }
        for (int i = 0; i < n; i++)
        {
            TchOutlineVertex v = outline.Vertices[i];
            var p0 = (X: v.X, Y: v.Y);
            outList.Add(p0);
            if (Math.Abs(v.Bulge) < 1e-12)
            {
                continue;
            }
            TchOutlineVertex w = outline.Vertices[(i + 1) % n];
            var p1 = (X: w.X, Y: w.Y);
            if (Math.Sqrt(((p1.X - p0.X) * (p1.X - p0.X)) + ((p1.Y - p0.Y) * (p1.Y - p0.Y))) < 1e-12)
            {
                continue;
            }
            if (TryBulgeArc(p0, p1, v.Bulge, out BulgeArc arc))
            {
                EmitBulgeArcInterior(p0, p1, arc, arcSegments, true, outList);
            }
        }
        return outList;
    }

    /// <summary>圆 bulge 弧：圆心/半径/起角/扫角（对应 kurbo::Arc 在本路径的用法）。</summary>
    private readonly record struct BulgeArc(double CenterX, double CenterY, double Radius, double StartAngle, double Sweep);

    /// <summary>有符号 DXF bulge → 圆弧（对应 cad-kernel bulge_arc）。</summary>
    private static bool TryBulgeArc((double X, double Y) p0, (double X, double Y) p1, double bulge, out BulgeArc arc)
    {
        arc = default;
        if (bulge == 0.0 || !double.IsFinite(bulge))
        {
            return false;
        }
        double dx = p1.X - p0.X;
        double dy = p1.Y - p0.Y;
        double offset = 0.25 * ((1.0 / bulge) - bulge);
        double cx = ((p0.X + p1.X) * 0.5) + (-dy * offset);
        double cy = ((p0.Y + p1.Y) * 0.5) + (dx * offset);
        double radius = Math.Sqrt((dx * dx) + (dy * dy)) * 0.25 * (Math.Abs(bulge) + (1.0 / Math.Abs(bulge)));
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || radius <= 0.0)
        {
            return false;
        }
        // (a - center) 直接由 delta 与 offset 求值，大坐标 + 极浅 bulge 下保持平移不变。
        double relAx = (-0.5 * dx) + (dy * offset);
        double relAy = (-0.5 * dy) - (dx * offset);
        arc = new BulgeArc(cx, cy, radius, Math.Atan2(relAy, relAx), 4.0 * Math.Atan(bulge));
        return true;
    }

    /// <summary>
    /// 发出圆 bulge 弧的内部采样点（不含 p0/p1；对应 cad-kernel emit_bulge_arc_interior，
    /// 策略 FullCircleDivisions{per_turn, min:2}、浅扫弦帧稳定化 on）。
    /// </summary>
    private static void EmitBulgeArcInterior((double X, double Y) p0, (double X, double Y) p1, BulgeArc arc,
        int perTurn, bool shallowStabilize, List<(double X, double Y)> emit)
    {
        double theta = arc.Sweep;
        int steps = Math.Max(FullCircleDivisionsSteps(Math.Abs(theta), perTurn, 2), 1);
        if (steps <= 1)
        {
            return;
        }
        if (shallowStabilize && UseChord(theta))
        {
            var chord = new ChordArc(arc, p0, p1);
            for (int i = 1; i < steps; i++)
            {
                emit.Add(chord.Sample(i / (double)steps));
            }
            return;
        }
        // 精确二维旋转递推 (rx,ry) -> (rx*cd - ry*sd, rx*sd + ry*cd)：步 sin_cos + 每点 4 乘。
        double step = theta / steps;
        double sd = Math.Sin(step);
        double cd = Math.Cos(step);
        double rx = p0.X - arc.CenterX;
        double ry = p0.Y - arc.CenterY;
        for (int i = 1; i < steps; i++)
        {
            double nx = (rx * cd) - (ry * sd);
            double ny = (rx * sd) + (ry * cd);
            rx = nx;
            ry = ny;
            emit.Add((arc.CenterX + rx, arc.CenterY + ry));
        }
    }

    /// <summary>整圆分割步数（对应 ArcStepPolicy::FullCircleDivisions）。</summary>
    private static int FullCircleDivisionsSteps(double sweepAbs, int perTurn, int min)
    {
        int lo = Math.Max(min, 1);
        if (!double.IsFinite(sweepAbs) || sweepAbs <= 0.0 || perTurn == 0)
        {
            return lo;
        }
        double raw = Math.Ceiling((sweepAbs / (2.0 * Math.PI)) * perTurn);
        if (!double.IsFinite(raw) || raw <= 0.0)
        {
            return lo;
        }
        long asInt = raw >= long.MaxValue ? long.MaxValue : (long)raw;
        return (int)Math.Max(asInt, lo);
    }

    /// <summary>浅扫阈值（对应 cad-kernel shallow::use_chord）：|sweep| < 1e-3。</summary>
    private static bool UseChord(double sweep)
    {
        return sweep != 0.0 && Math.Abs(sweep) < 1e-3;
    }

    /// <summary>
    /// 浅扫圆段的弦帧有理参数化（对应 cad-kernel shallow::ChordArc，本路径为圆弧
    /// u=(r,0)、v=(0,r)）：防止 radius 巨大时 center 基三角的灾难性相消。
    /// </summary>
    private readonly struct ChordArc
    {
        private readonly double _sweep;
        private readonly double _midX;
        private readonly double _midY;
        private readonly double _tanX;
        private readonly double _tanY;
        private readonly double _sagX;
        private readonly double _sagY;
        private readonly double _b;

        public ChordArc(BulgeArc arc, (double X, double Y) p, (double X, double Y) q)
        {
            _sweep = arc.Sweep;
            _b = Math.Tan(arc.Sweep / 4.0);
            double halfAngle = arc.StartAngle + (arc.Sweep / 2.0);
            double s = Math.Sin(halfAngle);
            double c = Math.Cos(halfAngle);
            double s4 = Math.Sin(arc.Sweep / 4.0);
            double k = 2.0 * (s4 * s4);
            _midX = (p.X + q.X) * 0.5;
            _midY = (p.Y + q.Y) * 0.5;
            double halfChord = 0.5 * (1.0 + (_b * _b));
            _tanX = (q.X - p.X) * halfChord;
            _tanY = (q.Y - p.Y) * halfChord;
            _sagX = k * (c * arc.Radius); // u=(r,0)、v=(0,r) → k*(c*u.0 + s*v.0)
            _sagY = k * (s * arc.Radius); // k*(c*u.1 + s*v.1)
        }

        private (double X, double Y) Point(double t)
        {
            double bt = _b * t;
            double denom = 1.0 + (bt * bt);
            return (
                _midX + (((t * _tanX) + ((1.0 - (t * t)) * _sagX)) / denom),
                _midY + (((t * _tanY) + ((1.0 - (t * t)) * _sagY)) / denom));
        }

        /// <summary>归一化参数 fraction ∈ [0,1] 处求弧上点。</summary>
        public (double X, double Y) Sample(double fraction)
        {
            double t = Math.Tan(((fraction - 0.5) * _sweep) / 2.0) / _b;
            return Point(t);
        }
    }
}
