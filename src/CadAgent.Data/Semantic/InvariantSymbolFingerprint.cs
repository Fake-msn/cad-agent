using System.Security.Cryptography;
using System.Text;
using ACadSharp.Entities;

namespace CadAgent.Data.Semantic;

/// <summary>不变指纹的图元种类（决定关键点数与特征元组形状）。</summary>
public enum InvariantPrimitiveKind
{
    /// <summary>线段：关键点＝两端点。</summary>
    Line = 0,
    /// <summary>整圆：关键点＝圆心。</summary>
    Circle = 1,
    /// <summary>圆弧：关键点＝圆心 + 起止点。</summary>
    Arc = 2,
}

/// <summary>
/// 单个图元的不变特征元组（全部无量纲、旋转/镜像/平移/均匀缩放不变）。
/// 端点/起止点到形心的距离一律**升序**排列——镜像会把弧的起止点互换，升序后元组与朝向无关。
/// </summary>
public sealed record InvariantFeature(InvariantPrimitiveKind Kind, IReadOnlyList<double> Values);

/// <summary>
/// 旋转/镜像/均匀缩放不变的符号指纹（G6-3 子集）。
/// <para>Features＝按图元逐个的不变特征元组（规范排序）；PairDistances＝全部关键点两两距离的
/// 升序多重集（排布签名）；Hash＝二者量化 1e-3 后的 SHA256（与 <see cref="BlockFingerprint"/>
/// 同一量化口径，便于对照）。</para>
/// <para>**Hash 不保证跨旋转变换相等**（旋转移位后量化边界可能翻转）；匹配一律走
/// <see cref="Distance"/>，Hash 只作规范化摘要与对照。</para>
/// </summary>
public sealed record InvariantFingerprint(
    string Hash,
    IReadOnlyList<InvariantFeature> Features,
    IReadOnlyList<double> PairDistances,
    int LineCount,
    int CircleCount,
    int ArcCount);

/// <summary>
/// 旋转/镜像/均匀缩放不变的符号指纹（G6-3 子集，自研；**不改** <see cref="BlockFingerprint"/> 的
/// 既有哈希与归一化）。
/// <para>不变性来源：只用「图元内蕴量 + 关键点到形心的距离 + 关键点两两距离」——这三类量在
/// 平移/旋转/镜像/均匀缩放下逐个不变；尺度用「最大图元尺寸」归一（不是 bbox，故与朝向无关）。</para>
/// <para>**已知边界**（如实披露，不静默）：① 只对相似变换不变，非均匀缩放不区分；
/// ② 图元种类计数不同的两个形状判为不相容（距离 1.0）——成因是
/// <see cref="BlockFingerprint"/> 在**非相似嵌套变换**（镜像 / 非均匀缩放 Insert）下把圆/弧
/// 采样成线段（圆 <see cref="BlockFingerprint.CircleSegments"/> 段 / 弧
/// <see cref="BlockFingerprint.ArcSegments"/> 段），另一侧仍保留圆/弧；顶层实体（恒等变换）
/// 与镜像弧实体本身不受影响，仍走本类型的 Arc 分支；
/// ③ 关键点数超 <see cref="MaxKeyPoints"/> 时 fail-closed 返回 null（不得静默截断）。</para>
/// <para>**不变性的声明范围**：本类型对**输入几何**（模板侧）声明旋转/镜像/平移/均匀缩放不变；
/// 产品路径 <c>BlockSymbolMatcher.CollectSymbolInstances</c> 的实例指纹取**块定义几何**（恒等变换），
/// **插入变换被刻意忽略**——故非均匀缩放插入同样算作该模板。</para>
/// </summary>
public static class InvariantSymbolFingerprint
{
    /// <summary>关键点数上限（两两距离 O(n²)）；超限 fail-closed 返回 null。</summary>
    public const int MaxKeyPoints = 512;

    private const double TwoPi = 2 * Math.PI;

    /// <summary>实体集合 → 不变指纹（复用 <see cref="BlockFingerprint.CollectGeometry"/> 换算口径）。</summary>
    public static InvariantFingerprint? FromEntities(IEnumerable<Entity> entities)
        => FromRaw(BlockFingerprint.CollectGeometry(entities, out _));

    /// <summary>未归一化原始几何 → 不变指纹；无几何/退化/关键点超限 → null。</summary>
    public static InvariantFingerprint? FromRaw(BlockFingerprint.RawGeometry? raw)
    {
        if (raw is null) return null;
        int total = raw.Lines.Count + raw.Circles.Count + raw.Arcs.Count;
        if (total == 0) return null;

        // 尺度：最大图元尺寸（线长 / 圆直径 / 弧直径）——与朝向、镜像无关，线性于均匀缩放。
        double scale = 0;
        foreach (var l in raw.Lines) scale = Math.Max(scale, Len(l.X1, l.Y1, l.X2, l.Y2));
        foreach (var c in raw.Circles) scale = Math.Max(scale, 2 * c.R);
        foreach (var a in raw.Arcs) scale = Math.Max(scale, 2 * a.R);
        if (!double.IsFinite(scale) || scale <= 0) return null;

        // 关键点
        var pts = new List<(double X, double Y)>(2 * raw.Lines.Count + raw.Circles.Count + 3 * raw.Arcs.Count);
        foreach (var l in raw.Lines) { pts.Add((l.X1, l.Y1)); pts.Add((l.X2, l.Y2)); }
        foreach (var c in raw.Circles) pts.Add((c.CX, c.CY));
        foreach (var a in raw.Arcs)
        {
            pts.Add((a.CX, a.CY));
            pts.Add((a.CX + a.R * Math.Cos(a.A0), a.CY + a.R * Math.Sin(a.A0)));
            pts.Add((a.CX + a.R * Math.Cos(a.A1), a.CY + a.R * Math.Sin(a.A1)));
        }
        if (pts.Count > MaxKeyPoints) return null; // fail-closed：不截断、不静默

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        double sumX = 0, sumY = 0;
        foreach (var p in pts)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null; // 非有限 → fail-closed
            if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y;
            sumX += p.X; sumY += p.Y;
        }
        // 退化判定沿用 BlockFingerprint 口径：max(1e-6 地板, 坐标量级×1e-12)。
        double degenerateEps = Math.Max(BlockFingerprint.DegenerateFloor,
            CadAgent.Core.Cad.ScaleContext.SegmentZeroEps((minX, minY), (maxX, maxY)));
        if (scale < degenerateEps) return null;

        double cx = sumX / pts.Count, cy = sumY / pts.Count;
        double Dist(double x, double y) => Len(x, y, cx, cy) / scale;

        var features = new List<InvariantFeature>(total);
        foreach (var l in raw.Lines)
        {
            double d1 = Dist(l.X1, l.Y1), d2 = Dist(l.X2, l.Y2);
            features.Add(new InvariantFeature(InvariantPrimitiveKind.Line,
                new[] { Len(l.X1, l.Y1, l.X2, l.Y2) / scale, Math.Min(d1, d2), Math.Max(d1, d2) }));
        }
        foreach (var c in raw.Circles)
        {
            features.Add(new InvariantFeature(InvariantPrimitiveKind.Circle,
                new[] { 2 * c.R / scale, Dist(c.CX, c.CY) }));
        }
        foreach (var a in raw.Arcs)
        {
            // 扫掠角取 CCW 正值（旋转不变）；起止点到形心距离升序（镜像互换起止点后元组不变）。
            // **镜像弧实体本身走本分支**：BlockFingerprint.CollectGeometry 对顶层实体用 Affine.Identity，
            // 而恒等变换是相似变换 → 弧保留为弧（AddArc），不采样成线段（见
            // MirroredArcEntity_TopLevel_KeptAsArc_NotSampledToLines）。
            // 只有弧位于**非相似嵌套变换**（镜像 / 非均匀缩放 Insert，det≤0 或两列不正交）之下时，
            // CollectGeometry 才走 SampleLocalArc 采样成 BlockFingerprint.ArcSegments 段线段，
            // 届时与保留弧的一侧图元种类计数不同 → 判不相容（见 ArcUnderMirroredInsert_*）。
            double sweep = (a.A1 - a.A0) % TwoPi;
            if (sweep <= 0) sweep += TwoPi;
            double ds = Dist(a.CX + a.R * Math.Cos(a.A0), a.CY + a.R * Math.Sin(a.A0));
            double de = Dist(a.CX + a.R * Math.Cos(a.A1), a.CY + a.R * Math.Sin(a.A1));
            features.Add(new InvariantFeature(InvariantPrimitiveKind.Arc,
                new[] { 2 * a.R / scale, Dist(a.CX, a.CY), sweep / TwoPi, Math.Min(ds, de), Math.Max(ds, de) }));
        }

        // 规范排序（种类 → 特征值逐位），使指纹与实体顺序无关。
        features.Sort(CompareFeatures);

        // 排布签名：关键点两两距离升序多重集。
        var pairs = new List<double>(pts.Count * (pts.Count - 1) / 2);
        for (int i = 0; i < pts.Count; i++)
            for (int j = i + 1; j < pts.Count; j++)
                pairs.Add(Len(pts[i].X, pts[i].Y, pts[j].X, pts[j].Y) / scale);
        pairs.Sort();

        var sb = new StringBuilder();
        foreach (var f in features)
        {
            sb.Append('F').Append((int)f.Kind).Append(':');
            foreach (var v in f.Values) sb.Append(FormattableString.Invariant($"{Q(v)},"));
            sb.Append(';');
        }
        foreach (var d in pairs) sb.Append(FormattableString.Invariant($"P{Q(d)};"));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));

        return new InvariantFingerprint(hash, features, pairs,
            raw.Lines.Count, raw.Circles.Count, raw.Arcs.Count);
    }

    /// <summary>结构相容：三类图元计数逐等（关键点数因而相等 → 两两距离个数相等）。</summary>
    public static bool Compatible(InvariantFingerprint a, InvariantFingerprint b)
        => a.LineCount == b.LineCount && a.CircleCount == b.CircleCount && a.ArcCount == b.ArcCount;

    /// <summary>
    /// 不变距离 ∈[0,1]：**切比雪夫距离**——全部被比较的不变量（图元特征分量、关键点两两距离）
    /// 中「最大分量差」；不相容 → 1.0。
    /// <para>特征项＝逐图元贪心最近邻（同类占用防重复），取该匹配对的最大分量差；
    /// 排布项＝升序两两距离多重集逐位差的最大值。取最大而非均值——均值会被大量两两距离项稀释，
    /// 使排布完全不同的两个符号仍落在近配阈值内（实测均值口径下 0.121 &lt; 0.15，判别力不足）；
    /// 最大值口径同时不引入任何权重魔法数。相同形状恒为 0。</para>
    /// <para>阈值含义（配合 <see cref="BlockFingerprint.NearThreshold"/>=0.15）：
    /// 「任一不变量分量偏离不超过最大图元尺寸的 15%」。</para>
    /// </summary>
    public static double Distance(InvariantFingerprint a, InvariantFingerprint b)
    {
        if (!Compatible(a, b)) return 1.0;
        double worst = FeatureTerm(a.Features, b.Features);
        for (int i = 0; i < a.PairDistances.Count; i++)
            worst = Math.Max(worst, Math.Abs(a.PairDistances[i] - b.PairDistances[i]));
        return Math.Clamp(worst, 0, 1);
    }

    private static double FeatureTerm(IReadOnlyList<InvariantFeature> a, IReadOnlyList<InvariantFeature> b)
    {
        var used = new bool[b.Count];
        double worst = 0;
        foreach (var x in a)
        {
            double best = double.MaxValue;
            int bi = -1;
            for (int j = 0; j < b.Count; j++)
            {
                if (used[j] || b[j].Kind != x.Kind) continue;
                double d = FeatureDiff(x, b[j]);
                if (d < best) { best = d; bi = j; }
            }
            if (bi >= 0) { used[bi] = true; worst = Math.Max(worst, best); }
        }
        return worst;
    }

    /// <summary>单个图元特征元组的最大分量差（切比雪夫）。</summary>
    private static double FeatureDiff(InvariantFeature x, InvariantFeature y)
    {
        int n = Math.Min(x.Values.Count, y.Values.Count);
        double worst = 0;
        for (int i = 0; i < n; i++) worst = Math.Max(worst, Math.Abs(x.Values[i] - y.Values[i]));
        return worst;
    }

    private static int CompareFeatures(InvariantFeature? x, InvariantFeature? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        int c = ((int)x.Kind).CompareTo((int)y.Kind);
        if (c != 0) return c;
        int n = Math.Min(x.Values.Count, y.Values.Count);
        for (int i = 0; i < n; i++)
        {
            c = x.Values[i].CompareTo(y.Values[i]);
            if (c != 0) return c;
        }
        return x.Values.Count.CompareTo(y.Values.Count);
    }

    private static double Len(double x1, double y1, double x2, double y2)
        => Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));

    // 量化口径与 BlockFingerprint 一致（1e-3），便于对照。
    private static double Q(double v) => Math.Round(v, 3);
}
