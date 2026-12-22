using System.Security.Cryptography;
using System.Text;
using ACadSharp.Entities;
using ACadSharp.Tables;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 指纹提取失败原因（复审轮 4 Minor）：把"无几何"与"深度/预算 fail-closed"区分开，
/// 供 BlockSymbolMatcher/CLI 披露准确 reason（旧实现只能看到 null，深链块被误归"无指纹几何"）。
/// None=提取成功。
/// </summary>
public enum BlockFingerprintFailure
{
    /// <summary>无失败（提取成功）。</summary>
    None = 0,
    /// <summary>无白名单几何，或几何退化（bbox 最长边 &lt; max(1e-6, 量级×1e-12)）。</summary>
    NoGeometry = 1,
    /// <summary>候选实体全部被剔除（非有限坐标或零长度线；DroppedNonFinite&gt;0 且无剩余几何）。
    /// 名称沿用历史，实际含义为“剔除后无剩余几何”。</summary>
    NonFiniteOnly = 2,
    /// <summary>Insert 嵌套深度超 <see cref="BlockFingerprint.MaxInsertDepth"/> → fail-closed。</summary>
    DepthExceeded = 3,
    /// <summary>节点/段数预算超限 → fail-closed。</summary>
    BudgetExceeded = 4,
    /// <summary>仿射变换输出非有限（坐标溢出）→ fail-closed（与预算同属安全停止，但如实区分）。</summary>
    TransformOverflow = 5,
}

/// <summary>
/// 块几何指纹（spec §13.2）：块定义可读几何 → bbox 平移归零+最长边归一
/// → 量化 1e-3 → 规范排序 SHA256。TEXT 不入哈希（注记随实例变化）。
/// 插入 Scale/Rotation 作用于实例不进块定义——指纹天然插入变换不变。
/// R1 API 定型：Line/Arc 点属性为 CSMath.XYZ；Arc.StartAngle/EndAngle 为弧度
/// （DoorArcExtractor 已对 ACadSharp 3.8.35 核实）；Arc : Circle 继承，
/// switch 用 <c>when e is not Arc</c> 守卫防止圆分支吞掉弧。
/// FP-EXT（加性）：多段线（LwPolyline/Polyline2D/Polyline3D，含 bulge 采样与闭合补段）/Hatch 边界/
/// Spline/Ellipse/Solid 换算为 Lines 段列表；Insert 递归展开（仿射复合，深度/环守卫）。
/// 旧 L/C/A 口径逐位不变（无这些类型的块哈希不受影响）。
/// </summary>
public static class BlockFingerprint
{
    /// <summary>近似匹配阈值：几何距离 ≤ 0.15 视为近配（三级匹配第二档）。</summary>
    public const double NearThreshold = 0.15;

    /// <summary>退化/零长段判定的噪声地板（DXF 写回量化噪声下限，2026-12-04 实测 1e-9 不够）。
    /// 实际阈值 = max(地板, ScaleContext.SegmentZeroEps(端点))——毫米域恒 1e-6 零迁移，
    /// GIS/微米极端量级随坐标圆整噪声放大。</summary>
    public const double DegenerateFloor = 1e-6;

    /// <summary>总几何图元（线/圆/弧）段数上限；超限 fail-closed（CollectGeometry/Extract 返回 null）。</summary>
    public const int MaxSegments = 200_000;

    /// <summary>
    /// 单次提取访问节点（实体/Insert 阵列副本）总预算；超限 fail-closed 返回 null。
    /// 段数上限只约束 L/C/A 输出，纯 Insert 链/零几何阵列可指数展开而不产段，
    /// 故以节点预算兜住（审查③，spec §13.4 fail-closed 语义不变）。
    /// </summary>
    public const int MaxNodes = 1_000_000;

    /// <summary>Insert 递归展开深度上限（含顶层 Insert 的第 1 层起算）。</summary>
    public const int MaxInsertDepth = 8;

    /// <summary>bulge 圆弧每段采样数。</summary>
    public const int BulgeSegments = 8;

    /// <summary>Hatch 弧/椭圆边界采样数。</summary>
    public const int HatchArcSegments = 16;

    /// <summary>Ellipse 实体采样数（整椭圆 0..2π）。</summary>
    public const int EllipseSegments = 32;

    /// <summary>嵌套非相似变换下的圆采样段数（圆整周）。</summary>
    public const int CircleSegments = 32;

    /// <summary>嵌套非相似变换下的弧采样段数。</summary>
    public const int ArcSegments = 16;

    /// <summary>置信公式：d=0 → 0.9；d=NearThreshold → 0.6（d≥0.05 时 conf≤0.8——R7 同框限定；
    /// 结构性保证是近似永不自动落种子，非全值域公式闸下，d&lt;0.05 时 conf&gt;0.8）。</summary>
    public static double Confidence(double d) => 0.9 - 2 * d;

    /// <summary>归一化几何：坐标已平移归零+最长边归一+量化；Aspect 为归一化前原始 bbox 的 min(w,h)/max(w,h)∈[0,1]。</summary>
    public sealed record NormGeom(
        IReadOnlyList<(double X1, double Y1, double X2, double Y2)> Lines,
        IReadOnlyList<(double CX, double CY, double R)> Circles,
        IReadOnlyList<(double CX, double CY, double R, double A0, double A1)> Arcs,
        double Aspect);

    /// <summary>指纹 = 规范串 SHA256 大写 hex + 归一化几何（供结构签名与距离计算消费）
    /// + DroppedNonFinite（R9③，spec §13.4：Extract 剔除的非有限坐标实体计数，加性末位字段）。</summary>
    public sealed record Fingerprint(string Hash, NormGeom Geom, int DroppedNonFinite);

    /// <summary>未归一化原始几何（原块坐标；供符号导出/结构分析消费，与 Extract 同一换算口径）。
    /// Dropped 为收集时整条剔除的非有限坐标实体数（记忆化重放须并入调用方计数，审查①）。</summary>
    public sealed record RawGeometry(
        IReadOnlyList<(double X1, double Y1, double X2, double Y2)> Lines,
        IReadOnlyList<(double CX, double CY, double R)> Circles,
        IReadOnlyList<(double CX, double CY, double R, double A0, double A1)> Arcs,
        int Dropped);

    /// <summary>
    /// 提取块几何指纹。LINE/CIRCLE/ARC 原样入哈希；多段线（LwPolyline/Polyline2D/Polyline3D）/
    /// Hatch/Spline/Ellipse/Solid/Insert 按 FP-EXT 口径换算；NaN/∞ 坐标实体整条剔除；
    /// 无几何或最长边 &lt; max(1e-6, 量级×1e-12)（退化）→ null。旧签名逐字保持（委托失败原因重载）。
    /// </summary>
    public static Fingerprint? Extract(IEnumerable<Entity> entities) => Extract(entities, out _);

    /// <summary>out 重载（R9③ 披露通道）：droppedNonFinite = 非有限坐标整条剔除的实体数。</summary>
    public static Fingerprint? Extract(IEnumerable<Entity> entities, out int droppedNonFinite)
        => TryExtract(entities, out droppedNonFinite, out _);

    /// <summary>
    /// 失败原因重载（复审轮 4 Minor）：fp=null 时 <paramref name="failure"/> 区分
    /// NoGeometry/NonFiniteOnly/DepthExceeded/BudgetExceeded/TransformOverflow——
    /// matcher 据此避免把深度/预算 fail-closed 误披露为"无指纹几何"。
    /// </summary>
    public static Fingerprint? TryExtract(IEnumerable<Entity> entities, out int droppedNonFinite,
        out BlockFingerprintFailure failure)
        => TryExtract(entities, out droppedNonFinite, out failure, MaxSegments, MaxNodes, memo: null);

    /// <summary>段数上限注入重载（测试/诊断用；生产走 MaxSegments）。</summary>
    internal static Fingerprint? Extract(IEnumerable<Entity> entities, out int droppedNonFinite, int maxSegments)
        => TryExtract(entities, out droppedNonFinite, out _, maxSegments, MaxNodes, memo: null);

    /// <summary>扫描级记忆化重载（BlockSymbolMatcher 复用；公共签名不变）。</summary>
    internal static Fingerprint? Extract(IEnumerable<Entity> entities, out int droppedNonFinite,
        IDictionary<BlockRecord, RawGeometry?>? memo)
        => TryExtract(entities, out droppedNonFinite, out _, MaxSegments, MaxNodes, memo);

    /// <summary>扫描级记忆化 + 失败原因重载（BlockSymbolMatcher 披露通道）。</summary>
    internal static Fingerprint? TryExtract(IEnumerable<Entity> entities, out int droppedNonFinite,
        out BlockFingerprintFailure failure, IDictionary<BlockRecord, RawGeometry?>? memo)
        => TryExtract(entities, out droppedNonFinite, out failure, MaxSegments, MaxNodes, memo);

    /// <summary>段数+节点预算+记忆化注入重载（测试/诊断用；审查③）。</summary>
    internal static Fingerprint? Extract(IEnumerable<Entity> entities, out int droppedNonFinite,
        int maxSegments, int maxNodes, IDictionary<BlockRecord, RawGeometry?>? memo = null)
        => TryExtract(entities, out droppedNonFinite, out _, maxSegments, maxNodes, memo);

    /// <summary>段数+节点预算+记忆化+失败原因注入重载（测试/诊断用）。</summary>
    internal static Fingerprint? TryExtract(IEnumerable<Entity> entities, out int droppedNonFinite,
        out BlockFingerprintFailure failure, int maxSegments, int maxNodes,
        IDictionary<BlockRecord, RawGeometry?>? memo = null)
    {
        var raw = CollectGeometry(entities, out droppedNonFinite, out failure, maxSegments, maxNodes, memo);
        if (raw is null) return null; // failure 已由 Collector 判定
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Pt(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            if (x < minX) minX = x; if (y < minY) minY = y;
            if (x > maxX) maxX = x; if (y > maxY) maxY = y;
        }
        foreach (var l in raw.Lines) { Pt(l.X1, l.Y1); Pt(l.X2, l.Y2); }
        foreach (var c in raw.Circles) { Pt(c.CX - c.R, c.CY - c.R); Pt(c.CX + c.R, c.CY + c.R); }
        foreach (var a in raw.Arcs) { Pt(a.CX - a.R, a.CY - a.R); Pt(a.CX + a.R, a.CY + a.R); }
        if (raw.Lines.Count + raw.Circles.Count + raw.Arcs.Count == 0)
        {
            failure = droppedNonFinite > 0
                ? BlockFingerprintFailure.NonFiniteOnly
                : BlockFingerprintFailure.NoGeometry;
            return null;
        }
        double w = maxX - minX, h = maxY - minY, scale = Math.Max(w, h);
        // 退化判定阈值 ScaleContext 派生：max(1e-6 写回噪声地板, 坐标量级×1e-12)。
        // 毫米域（量级 ≤1e6）恒 1e-6 不变；GIS/微米极端量级下随坐标圆整噪声放大。
        double degenerateEps = Math.Max(DegenerateFloor,
            CadAgent.Core.Cad.ScaleContext.SegmentZeroEps((minX, minY), (maxX, maxY)));
        if (scale < degenerateEps)
        {
            failure = BlockFingerprintFailure.NoGeometry; // 退化 bbox（点状几何）
            return null;
        }
        double aspect = Math.Min(w, h) / scale;
        double Q(double v) => Math.Round(v, 3);
        var nl = raw.Lines.Select(t => (Q((t.X1 - minX) / scale), Q((t.Y1 - minY) / scale), Q((t.X2 - minX) / scale), Q((t.Y2 - minY) / scale)))
            .OrderBy(t => t.Item1).ThenBy(t => t.Item2).ThenBy(t => t.Item3).ThenBy(t => t.Item4).ToList();
        var nc = raw.Circles.Select(t => (Q((t.CX - minX) / scale), Q((t.CY - minY) / scale), Q(t.R / scale)))
            .OrderBy(t => t.Item1).ThenBy(t => t.Item2).ThenBy(t => t.Item3).ToList();
        var na = raw.Arcs.Select(t => (Q((t.CX - minX) / scale), Q((t.CY - minY) / scale), Q(t.R / scale), Q(t.A0), Q(t.A1)))
            .OrderBy(t => t.Item1).ThenBy(t => t.Item2).ThenBy(t => t.Item3).ThenBy(t => t.Item4).ThenBy(t => t.Item5).ToList();
        var sb = new StringBuilder();
        foreach (var t in nl) sb.Append(FormattableString.Invariant($"L{t.Item1},{t.Item2},{t.Item3},{t.Item4};"));
        foreach (var t in nc) sb.Append(FormattableString.Invariant($"C{t.Item1},{t.Item2},{t.Item3};"));
        foreach (var t in na) sb.Append(FormattableString.Invariant($"A{t.Item1},{t.Item2},{t.Item3},{t.Item4},{t.Item5};"));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        failure = BlockFingerprintFailure.None;
        return new Fingerprint(hash, new NormGeom(nl, nc, na, aspect), droppedNonFinite);
    }

    /// <summary>
    /// 收集未归一化几何（Extract 与符号导出共用同一换算口径）。段数/节点预算超限或变换溢出 → null。
    /// droppedNonFinite 逐实体计数（多段线任一顶点/bulge 非有限即整条剔除计 1；
    /// Hatch 任一 boundary path 非有限 → 整条 Hatch 剔除计 1，不保留已收集路径）。
    /// </summary>
    public static RawGeometry? CollectGeometry(IEnumerable<Entity> entities, out int droppedNonFinite)
        => CollectGeometry(entities, out droppedNonFinite, MaxSegments);

    internal static RawGeometry? CollectGeometry(IEnumerable<Entity> entities, out int droppedNonFinite, int maxSegments)
        => CollectGeometry(entities, out droppedNonFinite, maxSegments, MaxNodes, memo: null);

    internal static RawGeometry? CollectGeometry(IEnumerable<Entity> entities, out int droppedNonFinite,
        int maxSegments, int maxNodes, IDictionary<BlockRecord, RawGeometry?>? memo = null)
        => CollectGeometry(entities, out droppedNonFinite, out _, maxSegments, maxNodes, memo);

    /// <summary>带失败原因的收集重载（TryExtract 消费；failure=None 且 raw 非 null 才成功）。</summary>
    internal static RawGeometry? CollectGeometry(IEnumerable<Entity> entities, out int droppedNonFinite,
        out BlockFingerprintFailure failure, int maxSegments, int maxNodes,
        IDictionary<BlockRecord, RawGeometry?>? memo = null)
    {
        var c = new Collector(maxSegments, new Budget(maxNodes));
        foreach (var e in entities)
        {
            AddEntity(e, Affine.Identity, c, new HashSet<BlockRecord>(), 0, memo);
            if (c.Failed) break;
        }
        failure = c.Failure;
        if (c.Failed) { droppedNonFinite = c.Dropped; return null; }
        var kept = new List<(double, double, double, double)>(c.Lines.Count);
        foreach (var l in c.Lines)
        {
            double zeroEps = Math.Max(DegenerateFloor,
                CadAgent.Core.Cad.ScaleContext.SegmentZeroEps((l.Item1, l.Item2), (l.Item3, l.Item4)));
            if (Math.Abs(l.Item1 - l.Item3) < zeroEps && Math.Abs(l.Item2 - l.Item4) < zeroEps) { c.Dropped++; continue; }
            kept.Add(l);
        }
        droppedNonFinite = c.Dropped;
        return new RawGeometry(kept, c.Circles, c.Arcs, c.Dropped);
    }

    // ---------------------------------------------------------------------------------------------
    // 收集器与仿射
    // ---------------------------------------------------------------------------------------------

    /// <summary>二维仿射：x' = A*x + C*y + E；y' = B*x + D*y + F（与 CSMath.Transform 行向量矩阵同口径）。</summary>
    private readonly record struct Affine(double A, double B, double C, double D, double E, double F)
    {
        public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);

        public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

        /// <summary>父变换 ∘ 子变换（子先作用）。</summary>
        public Affine Compose(Affine child) => new(
            A * child.A + C * child.B,
            B * child.A + D * child.B,
            A * child.C + C * child.D,
            B * child.C + D * child.D,
            A * child.E + C * child.F + E,
            B * child.E + D * child.F + F);

        /// <summary>相似变换（无镜像、XY 等比例且两列正交）：圆/弧可保留为 C/A。</summary>
        public bool IsSimilarity
        {
            get
            {
                double sx = Math.Sqrt(A * A + B * B);
                double sy = Math.Sqrt(C * C + D * D);
                double det = A * D - B * C;
                // 正交性（审查① Critical）：仅比两列范数 + det>0 会把“非均匀缩放∘旋转45°”等
                // 两列等长但非正交的矩阵误判相似，导致圆/弧以错误半径/角度静默入哈希。
                // 相对容差 1e-6（尺度归一后比较点积），远小于任何真实不相似变换的 |cos|。
                double dot = A * C + B * D;
                double tol = 1e-6 * Math.Max(1e-12, sx * sy);
                double lenTol = 1e-12 * Math.Max(1, Math.Max(sx, sy));
                return det > 0 && Math.Abs(sx - sy) <= lenTol && Math.Abs(dot) <= tol;
            }
        }

        /// <summary>相似变换的均匀缩放因子（det=s²）。</summary>
        public double UniformScale => Math.Sqrt(Math.Abs(A * D - B * C));

        /// <summary>相似变换的旋转角（弧度）。</summary>
        public double RotationAngle => Math.Atan2(B, A);
    }

    /// <summary>访问节点预算（同一提取内所有 Collector/缓冲共享）。</summary>
    private sealed class Budget
    {
        private readonly int _max;
        public int Visits;
        public Budget(int max) => _max = max;
        public bool Exceeded => Visits > _max;
    }

    private sealed class Collector
    {
        private readonly int _max;
        private readonly Budget _budget;
        public readonly List<(double X1, double Y1, double X2, double Y2)> Lines = new();
        public readonly List<(double CX, double CY, double R)> Circles = new();
        public readonly List<(double CX, double CY, double R, double A0, double A1)> Arcs = new();
        public int Dropped;
        /// <summary>首个失败原因（fail-closed）；None 表示未失败。失败原因只记首次，避免被后续检查覆盖。</summary>
        public BlockFingerprintFailure Failure;
        public bool Failed => Failure != BlockFingerprintFailure.None;

        public Collector(int max, Budget budget)
        {
            _max = max;
            _budget = budget;
        }

        public int Max => _max;

        /// <summary>共享预算的旁路缓冲（Hatch 原子收集）。</summary>
        public Collector CreateBuffer() => new(_max, _budget);

        /// <summary>标记失败（fail-closed），保留首个原因。</summary>
        public void Fail(BlockFingerprintFailure reason)
        {
            if (Failure == BlockFingerprintFailure.None) Failure = reason;
        }

        /// <summary>记录一次节点访问（实体/Insert 阵列副本）；超预算 → Failed。</summary>
        public bool Visit()
        {
            if (_budget.Exceeded) { Fail(BlockFingerprintFailure.BudgetExceeded); return false; }
            _budget.Visits++;
            return true;
        }

        public int Total => Lines.Count + Circles.Count + Arcs.Count;

        public bool CheckLimit()
        {
            if (Total > _max) Fail(BlockFingerprintFailure.BudgetExceeded);
            return !Failed;
        }

        /// <summary>把旁路缓冲合并进来（Hatch 全部 path 成功后调用）。</summary>
        public void MergeFrom(Collector buf)
        {
            Lines.AddRange(buf.Lines);
            Circles.AddRange(buf.Circles);
            Arcs.AddRange(buf.Arcs);
            Dropped += buf.Dropped;
            CheckLimit();
        }

        public bool AddLine(double x1, double y1, double x2, double y2)
        {
            if (!Finite(x1, y1, x2, y2)) { Fail(BlockFingerprintFailure.TransformOverflow); return false; }
            Lines.Add((x1, y1, x2, y2));
            return CheckLimit();
        }

        public bool AddCircle(double cx, double cy, double r)
        {
            if (!Finite(cx, cy, r)) { Fail(BlockFingerprintFailure.TransformOverflow); return false; }
            Circles.Add((cx, cy, r));
            return CheckLimit();
        }

        public bool AddArc(double cx, double cy, double r, double a0, double a1)
        {
            if (!Finite(cx, cy, r, a0, a1)) { Fail(BlockFingerprintFailure.TransformOverflow); return false; }
            Arcs.Add((cx, cy, r, a0, a1));
            return CheckLimit();
        }
    }

    // 全部分量有限（NaN/∞ 任一 → 整条实体剔除）
    private static bool Finite(params double[] vs) => vs.All(double.IsFinite);

    private static void AddEntity(Entity e, Affine m, Collector c, HashSet<BlockRecord> visiting, int depth,
        IDictionary<BlockRecord, RawGeometry?>? memo)
    {
        if (c.Failed) return;
        if (!c.Visit()) return; // 节点预算（审查③）：插入链/阵列展开的访问总量兜底
        switch (e)
        {
            case Insert ins:
                AddInsert(ins, m, c, visiting, depth, memo);
                break;
            case Line l:
                if (!Finite(l.StartPoint.X, l.StartPoint.Y, l.EndPoint.X, l.EndPoint.Y)) { c.Dropped++; return; }
                // 零长度线为退化图元：不计入指纹并归类为 Dropped（用户裁定 2026-12-04）。
                // 阈值 ScaleContext 派生（同集中过滤口径）。
                {
                    double zeroEps = Math.Max(DegenerateFloor,
                        CadAgent.Core.Cad.ScaleContext.SegmentZeroEps((l.StartPoint.X, l.StartPoint.Y), (l.EndPoint.X, l.EndPoint.Y)));
                    if (Math.Abs(l.StartPoint.X - l.EndPoint.X) < zeroEps && Math.Abs(l.StartPoint.Y - l.EndPoint.Y) < zeroEps) { c.Dropped++; return; }
                }
                {
                    var p1 = m.Apply(l.StartPoint.X, l.StartPoint.Y);
                    var p2 = m.Apply(l.EndPoint.X, l.EndPoint.Y);
                    c.AddLine(p1.X, p1.Y, p2.X, p2.Y);
                }
                break;
            case Circle cir when e is not Arc:
                if (!Finite(cir.Center.X, cir.Center.Y, cir.Radius)) { c.Dropped++; return; }
                if (m.IsSimilarity)
                {
                    var ctr = m.Apply(cir.Center.X, cir.Center.Y);
                    c.AddCircle(ctr.X, ctr.Y, cir.Radius * m.UniformScale);
                }
                else
                {
                    for (int i = 0; i < CircleSegments && !c.Failed; i++)
                    {
                        double t0 = 2 * Math.PI * i / CircleSegments, t1 = 2 * Math.PI * (i + 1) / CircleSegments;
                        AddTransformedSegment(
                            cir.Center.X + cir.Radius * Math.Cos(t0), cir.Center.Y + cir.Radius * Math.Sin(t0),
                            cir.Center.X + cir.Radius * Math.Cos(t1), cir.Center.Y + cir.Radius * Math.Sin(t1), m, c);
                    }
                }
                break;
            case Arc a:
                if (!Finite(a.Center.X, a.Center.Y, a.Radius, a.StartAngle, a.EndAngle)) { c.Dropped++; return; }
                if (m.IsSimilarity)
                {
                    var ctr = m.Apply(a.Center.X, a.Center.Y);
                    double rot = m.RotationAngle;
                    c.AddArc(ctr.X, ctr.Y, a.Radius * m.UniformScale, a.StartAngle + rot, a.EndAngle + rot);
                }
                else
                {
                    SampleLocalArc(a.Center.X, a.Center.Y, a.Radius, a.StartAngle, a.EndAngle,
                        ArcSegments, m, c);
                }
                break;
            case LwPolyline lw:
                AddLwPolyline(lw, m, c);
                break;
            case Polyline2D p2:
                AddPolyEntity(p2, m, c);
                break;
            case Polyline3D p3:
                AddPolyEntity(p3, m, c);
                break;
            case Hatch h:
                AddHatch(h, m, c, visiting, depth, memo);
                break;
            case Spline sp:
                AddSpline(sp, m, c);
                break;
            case Ellipse el:
                AddEllipse(el, m, c);
                break;
            case Solid so:
                AddSolid(so, m, c);
                break;
        }
    }

    private static void AddSolid(Solid so, Affine m, Collector c)
    {
        var corners = new[] { so.FirstCorner, so.SecondCorner, so.ThirdCorner, so.FourthCorner };
        if (corners.Any(p => !Finite(p.X, p.Y))) { c.Dropped++; return; }
        for (int i = 0; i < 4 && !c.Failed; i++)
        {
            var p1 = corners[i]; var p2 = corners[(i + 1) % 4];
            AddTransformedSegment(p1.X, p1.Y, p2.X, p2.Y, m, c);
        }
    }

    private static void AddSpline(Spline sp, Affine m, Collector c)
    {
        var pts = sp.ControlPoints;
        if (pts.Count == 0) return;
        if (pts.Any(p => !Finite(p.X, p.Y))) { c.Dropped++; return; }
        for (int i = 0; i + 1 < pts.Count && !c.Failed; i++)
            AddTransformedSegment(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, m, c);
        if (sp.IsClosed && pts.Count > 2 && !c.Failed)
            AddTransformedSegment(pts[^1].X, pts[^1].Y, pts[0].X, pts[0].Y, m, c);
    }

    private static void AddEllipse(Ellipse el, Affine m, Collector c)
    {
        if (!Finite(el.Center.X, el.Center.Y, el.MajorAxisEndPoint.X, el.MajorAxisEndPoint.Y,
                el.RadiusRatio, el.StartParameter, el.EndParameter)) { c.Dropped++; return; }
        double a0 = el.IsFullEllipse ? 0 : el.StartParameter;
        double a1 = el.IsFullEllipse ? 2 * Math.PI : el.EndParameter;
        if (!el.IsFullEllipse && a1 <= a0) a1 += 2 * Math.PI;
        SampleLocalEllipse(el.Center.X, el.Center.Y, el.MajorAxisEndPoint.X, el.MajorAxisEndPoint.Y,
            el.RadiusRatio, a0, a1, EllipseSegments, m, c);
    }

    private static void AddLwPolyline(LwPolyline lw, Affine m, Collector c)
    {
        var verts = lw.Vertices;
        if (verts.Count == 0) return;
        if (verts.Any(v => !Finite(v.Location.X, v.Location.Y, v.Bulge))) { c.Dropped++; return; }
        if (verts.Count < 2) return;
        int n = verts.Count;
        int segs = lw.IsClosed ? n : n - 1;
        for (int i = 0; i < segs && !c.Failed; i++)
        {
            int j = (i + 1) % n;
            var p1 = verts[i].Location;
            var p2 = verts[j].Location;
            // DXF LWPOLYLINE 语义（勿再改）：42 组码 bulge 属于“该顶点→下一顶点”这段弧的凸度；
            // 70 组码 bit0=1 表示闭合，闭合时末顶点的 bulge 管“末→首”段，必须按弧采样。
            double b = verts[i].Bulge;
            if (b == 0) AddTransformedSegment(p1.X, p1.Y, p2.X, p2.Y, m, c);
            else SampleLocalBulge(p1.X, p1.Y, p2.X, p2.Y, b, BulgeSegments, m, c);
        }
    }

    /// <summary>
    /// 块级 Polyline2D/Polyline3D（FP-EXT 加性，矩阵实测缺口）：与 Hatch 复合边界回退
    /// <see cref="AddHatchBoundaryEntity"/> 同一换算口径——Vertices 的 Location/Bulge、
    /// IsClosed 补“末→首”段、bulge 按 8 段采样；Z 分量不入 2D 投影口径。
    /// 顶点非有限 → 整条实体剔除计 1（与 LwPolyline 剔除口径一致）；顶点数 &lt; 2 不产段。
    /// 只新增实体类型分支，不改 L/C/A 及既有换算，旧块哈希逐位不变。
    /// </summary>
    private static void AddPolyEntity(Entity e, Affine m, Collector c)
    {
        var tmp = new List<(double X1, double Y1, double X2, double Y2)>();
        if (!AppendPolyEntityLocal(e, tmp)) { c.Dropped++; return; }
        foreach (var s in tmp)
        {
            if (!AddTransformedSegment(s.X1, s.Y1, s.X2, s.Y2, m, c)) break;
        }
    }

    private static void AddHatch(Hatch h, Affine m, Collector c, HashSet<BlockRecord> visiting, int depth,
        IDictionary<BlockRecord, RawGeometry?>? memo)
    {
        // 原子语义（审查② + 复审轮 4）：整条 Hatch 先按 path 收集到临时缓冲（共享预算），
        // 全部 path 成功后合并；任一 path 非有限（边界边坐标 / 复合边界实体自身坐标）→
        // 整条实体剔除且只计 1，此前合法 path 已收集的段不得进入哈希（防部分几何静默入哈希）。
        var acc = c.CreateBuffer();
        foreach (var path in h.Paths)
        {
            var pc = c.CreateBuffer(); // 每 path 独立缓冲：失败路径不向 acc 外泄任何段
            bool ok = true;
            if (path.Edges.Count > 0)
            {
                var tmp = new List<(double X1, double Y1, double X2, double Y2)>();
                foreach (var edge in path.Edges)
                {
                    if (!AppendEdgeLocal(edge, tmp)) { ok = false; break; }
                }
                if (ok)
                {
                    foreach (var s in tmp)
                    {
                        if (!AddTransformedSegment(s.X1, s.Y1, s.X2, s.Y2, m, pc)) break;
                    }
                }
            }
            else if (path.Entities.Count > 0)
            {
                // 复合边界（IsPolyline / 源边界实体）：DXF 读入通常填 Edges（Arc/Circle/Ellipse/
                // Line/Polyline2D/Polyline3D/Spline）；Entities 分支用于程序构造/其他来源，
                // 两者都要支持。注记类（Text/MText/AttDef/AttEntity）不入哈希直接忽略；
                // 其余无法按本口径换算的几何类（3DFace/Dimension/Insert 等）→ 整条 Hatch
                // 原子剔除计 1（复审轮 4：不得让部分几何静默入哈希）。
                foreach (var ent in path.Entities)
                {
                    if (IsHatchBoundaryIgnorable(ent)) continue;
                    if (!AddHatchBoundaryEntity(ent, m, pc, visiting, depth, memo)) { ok = false; break; }
                    if (pc.Failed) break;
                }
            }
            if (pc.Failed) { c.Fail(pc.Failure); return; } // 预算/深度/溢出：fail-closed
            if (!ok || pc.Dropped > 0) { c.Dropped++; return; } // 非有限/不可换算：整条 Hatch 剔除计 1
            acc.MergeFrom(pc);
            if (acc.Failed) { c.Fail(acc.Failure); return; }
        }
        c.MergeFrom(acc);
    }

    /// <summary>
    /// Hatch 复合边界单实体换算：白名单几何类走 <see cref="AddEntity"/>；
    /// Polyline2D/Polyline3D（DXF 源边界形态）按 Vertices 折线/弧段折算（复审轮 4，与块级
    /// <see cref="AddPolyEntity"/> 同口径）；
    /// 返回 false 表示该几何类无法按本口径换算（整条 Hatch 原子剔除）。
    /// </summary>
    private static bool AddHatchBoundaryEntity(Entity ent, Affine m, Collector c,
        HashSet<BlockRecord> visiting, int depth, IDictionary<BlockRecord, RawGeometry?>? memo)
    {
        if (ent is Polyline2D or Polyline3D)
        {
            var tmp = new List<(double X1, double Y1, double X2, double Y2)>();
            if (!AppendPolyEntityLocal(ent, tmp)) return false;
            foreach (var s in tmp)
            {
                if (!AddTransformedSegment(s.X1, s.Y1, s.X2, s.Y2, m, c)) break;
            }
            return true;
        }
        if (!IsHatchBoundaryConvertible(ent)) return false;
        AddEntity(ent, m, c, visiting, depth + 1, memo);
        return true;
    }

    /// <summary>Hatch 复合边界：注记类实体（不产几何）——忽略且不视为不可换算。</summary>
    private static bool IsHatchBoundaryIgnorable(Entity e)
        => e is TextEntity or MText or AttributeEntity or AttributeDefinition;

    /// <summary>Hatch 复合边界：可换算实体（与 AddEntity 的几何分支一一对应；
    /// LwPolyline 保留给程序构造/其他来源，Polyline2D/Polyline3D 由
    /// <see cref="AddHatchBoundaryEntity"/> 专支换算——块级亦已支持，见 <see cref="AddPolyEntity"/>）。</summary>
    private static bool IsHatchBoundaryConvertible(Entity e)
        => e is Line or Circle or Arc or LwPolyline or Spline or Ellipse or Solid;

    /// <summary>
    /// Polyline2D/Polyline3D → 本地折线/弧段。属性名经反射核对 ACadSharp 3.8.35：
    /// Polyline&lt;T&gt;.Vertices（Vertex.Location/Bulge）与 Polyline&lt;T&gt;.IsClosed（可写）。
    /// bulge 与 LWPOLYLINE 同 DXF 42 组码口径（该顶点→下一顶点），闭合补“末→首”段。
    /// </summary>
    private static bool AppendPolyEntityLocal(Entity e,
        List<(double X1, double Y1, double X2, double Y2)> tmp)
    {
        List<Vertex> verts = e switch
        {
            Polyline2D p2 => p2.Vertices.Cast<Vertex>().ToList(),
            Polyline3D p3 => p3.Vertices.Cast<Vertex>().ToList(),
            _ => new List<Vertex>(),
        };
        bool closed = e switch
        {
            Polyline2D p2 => p2.IsClosed,
            Polyline3D p3 => p3.IsClosed,
            _ => false,
        };
        if (verts.Count == 0) return true;
        if (verts.Any(v => !Finite(v.Location.X, v.Location.Y, v.Bulge))) return false;
        for (int i = 0; i + 1 < verts.Count; i++)
        {
            AppendOnePolylineSegment(tmp, verts[i].Location.X, verts[i].Location.Y,
                verts[i + 1].Location.X, verts[i + 1].Location.Y, verts[i].Bulge);
        }
        if (closed && verts.Count > 1)
        {
            AppendOnePolylineSegment(tmp, verts[^1].Location.X, verts[^1].Location.Y,
                verts[0].Location.X, verts[0].Location.Y, verts[^1].Bulge);
        }
        return true;
    }

    /// <summary>Hatch 单边界边 → 本地段；任一坐标非有限 → false（整 Hatch 剔除）。</summary>
    private static bool AppendEdgeLocal(Hatch.BoundaryPath.Edge edge,
        List<(double X1, double Y1, double X2, double Y2)> tmp)
    {
        switch (edge)
        {
            case Hatch.BoundaryPath.Line ln:
                if (!Finite(ln.Start.X, ln.Start.Y, ln.End.X, ln.End.Y)) return false;
                tmp.Add((ln.Start.X, ln.Start.Y, ln.End.X, ln.End.Y));
                return true;
            case Hatch.BoundaryPath.Arc ar:
                return AppendArcLocal(tmp, ar.Center.X, ar.Center.Y, ar.Radius,
                    ar.StartAngle, ar.EndAngle, ar.CounterClockWise, HatchArcSegments);
            case Hatch.BoundaryPath.Ellipse el:
                return AppendEllipseLocal(tmp, el.Center.X, el.Center.Y,
                    el.MajorAxisEndPoint.X, el.MajorAxisEndPoint.Y, el.RadiusRatio,
                    el.StartAngle, el.EndAngle, el.CounterClockWise, HatchArcSegments);
            case Hatch.BoundaryPath.Polyline pl:
                return AppendPolylineLocal(tmp, pl.Vertices, pl.Bulges, pl.IsClosed);
            case Hatch.BoundaryPath.Spline sp:
                return AppendSplineLocal(tmp, sp.ControlPoints, sp.IsPeriodic);
            default:
                return true; // 未知边界边类型：忽略（不因未知类型误判非有限）
        }
    }

    private static bool AppendPolylineLocal(List<(double X1, double Y1, double X2, double Y2)> tmp,
        IReadOnlyList<CSMath.XYZ> vertices, IEnumerable<double> bulges, bool isClosed)
    {
        if (vertices.Count == 0) return true;
        if (vertices.Any(p => !Finite(p.X, p.Y))) return false;
        var bs = bulges.ToList();
        if (bs.Any(b => !double.IsFinite(b))) return false;
        for (int i = 0; i + 1 < vertices.Count; i++)
        {
            double b = i < bs.Count ? bs[i] : 0;
            AppendOnePolylineSegment(tmp, vertices[i].X, vertices[i].Y, vertices[i + 1].X, vertices[i + 1].Y, b);
        }
        if (isClosed && vertices.Count > 1)
        {
            // HATCH 边界 Polyline 与 LWPOLYLINE 同口径（42 组码 bulge + 70 组码闭合位，
            // 勿再改）：末顶点 bulge 属于“末→首”闭合段，按弧采样，不能当直段。
            double bClose = bs.Count >= vertices.Count ? bs[vertices.Count - 1] : 0;
            AppendOnePolylineSegment(tmp, vertices[^1].X, vertices[^1].Y, vertices[0].X, vertices[0].Y, bClose);
        }
        return true;
    }

    private static void AppendOnePolylineSegment(List<(double X1, double Y1, double X2, double Y2)> tmp,
        double x1, double y1, double x2, double y2, double bulge)
    {
        if (bulge == 0) { tmp.Add((x1, y1, x2, y2)); return; }
        AppendBulgeLocal(tmp, x1, y1, x2, y2, bulge, BulgeSegments);
    }

    private static bool AppendSplineLocal(List<(double X1, double Y1, double X2, double Y2)> tmp,
        IReadOnlyList<CSMath.XYZ> pts, bool closed)
    {
        if (pts.Count == 0) return true;
        if (pts.Any(p => !Finite(p.X, p.Y))) return false;
        for (int i = 0; i + 1 < pts.Count; i++) tmp.Add((pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y));
        if (closed && pts.Count > 2) tmp.Add((pts[^1].X, pts[^1].Y, pts[0].X, pts[0].Y));
        return true;
    }

    /// <summary>bulge 圆弧 → 8 段本地折线（标准公式：θ=4·atan(b)，圆心在中垂线 R·cos(θ/2) 处）。</summary>
    private static void AppendBulgeLocal(List<(double X1, double Y1, double X2, double Y2)> tmp,
        double x1, double y1, double x2, double y2, double bulge, int segments)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double chord = Math.Sqrt(dx * dx + dy * dy);
        if (chord < 1e-12) return;
        double theta = 4 * Math.Atan(bulge);
        double half = theta / 2;
        double r = chord / (2 * Math.Sin(half));
        double h = r * Math.Cos(half);
        double nx = -dy / chord, ny = dx / chord;
        double mx = (x1 + x2) / 2, my = (y1 + y2) / 2;
        double cx = mx + nx * h, cy = my + ny * h;
        double a0 = Math.Atan2(y1 - cy, x1 - cx);
        for (int i = 0; i < segments; i++)
        {
            double t0 = a0 + theta * i / segments;
            double t1 = a0 + theta * (i + 1) / segments;
            tmp.Add((cx + Math.Abs(r) * Math.Cos(t0), cy + Math.Abs(r) * Math.Sin(t0),
                cx + Math.Abs(r) * Math.Cos(t1), cy + Math.Abs(r) * Math.Sin(t1)));
        }
    }

    /// <summary>本地点 @ 弧参数（CCW 起止角，跨 2π 按短向补齐整周）。</summary>
    private static double SweepCcw(double a0, double a1, bool ccw)
    {
        double s = a1 - a0;
        if (ccw)
        {
            while (s <= 1e-12) s += 2 * Math.PI;
        }
        else
        {
            while (s >= -1e-12) s -= 2 * Math.PI;
        }
        return s;
    }

    private static bool AppendArcLocal(List<(double X1, double Y1, double X2, double Y2)> tmp,
        double cx, double cy, double r, double a0, double a1, bool ccw, int segments)
    {
        if (!Finite(cx, cy, r, a0, a1) || r <= 0) return false;
        double sweep = SweepCcw(a0, a1, ccw);
        for (int i = 0; i < segments; i++)
        {
            double t0 = a0 + sweep * i / segments;
            double t1 = a0 + sweep * (i + 1) / segments;
            tmp.Add((cx + r * Math.Cos(t0), cy + r * Math.Sin(t0),
                cx + r * Math.Cos(t1), cy + r * Math.Sin(t1)));
        }
        return true;
    }

    private static bool AppendEllipseLocal(List<(double X1, double Y1, double X2, double Y2)> tmp,
        double cx, double cy, double mx, double my, double ratio, double a0, double a1,
        bool ccw, int segments)
    {
        if (!Finite(cx, cy, mx, my, ratio, a0, a1)) return false;
        double sweep = SweepCcw(a0, a1, ccw);
        for (int i = 0; i < segments; i++)
        {
            double t0 = a0 + sweep * i / segments;
            double t1 = a0 + sweep * (i + 1) / segments;
            tmp.Add((EllipseX(cx, mx, my, ratio, t0), EllipseY(cy, mx, my, ratio, t0),
                EllipseX(cx, mx, my, ratio, t1), EllipseY(cy, mx, my, ratio, t1)));
        }
        return true;
    }

    // 椭圆参数点：major=(mx,my)，minor=perp(major)*ratio
    private static double EllipseX(double cx, double mx, double my, double ratio, double t)
        => cx + mx * Math.Cos(t) - my * ratio * Math.Sin(t);

    private static double EllipseY(double cy, double mx, double my, double ratio, double t)
        => cy + my * Math.Cos(t) + mx * ratio * Math.Sin(t);

    private static bool SampleLocalBulge(double x1, double y1, double x2, double y2,
        double bulge, int segments, Affine m, Collector c)
    {
        var tmp = new List<(double X1, double Y1, double X2, double Y2)>();
        AppendBulgeLocal(tmp, x1, y1, x2, y2, bulge, segments);
        foreach (var s in tmp)
        {
            if (!AddTransformedSegment(s.X1, s.Y1, s.X2, s.Y2, m, c)) return false;
        }
        return true;
    }

    private static bool SampleLocalArc(double cx, double cy, double r, double a0, double a1,
        int segments, Affine m, Collector c)
    {
        var tmp = new List<(double X1, double Y1, double X2, double Y2)>();
        if (!AppendArcLocal(tmp, cx, cy, r, a0, a1, ccw: true, segments)) return false;
        foreach (var s in tmp)
        {
            if (!AddTransformedSegment(s.X1, s.Y1, s.X2, s.Y2, m, c)) return false;
        }
        return true;
    }

    /// <summary>圆本地 32 段采样后套仿射（与 Circle 非相似分支同口径，供叶块重放复用）。</summary>
    private static bool SampleLocalCircle(double cx, double cy, double r, Affine m, Collector c)
    {
        for (int i = 0; i < CircleSegments; i++)
        {
            double t0 = 2 * Math.PI * i / CircleSegments, t1 = 2 * Math.PI * (i + 1) / CircleSegments;
            if (!AddTransformedSegment(
                cx + r * Math.Cos(t0), cy + r * Math.Sin(t0),
                cx + r * Math.Cos(t1), cy + r * Math.Sin(t1), m, c)) return false;
        }
        return true;
    }

    private static bool SampleLocalEllipse(double cx, double cy, double mx, double my, double ratio,
        double a0, double a1, int segments, Affine m, Collector c)
    {
        var tmp = new List<(double X1, double Y1, double X2, double Y2)>();
        if (!AppendEllipseLocal(tmp, cx, cy, mx, my, ratio, a0, a1, ccw: true, segments)) return false;
        foreach (var s in tmp)
        {
            if (!AddTransformedSegment(s.X1, s.Y1, s.X2, s.Y2, m, c)) return false;
        }
        return true;
    }

    private static bool AddTransformedSegment(double x1, double y1, double x2, double y2,
        Affine m, Collector c)
    {
        var p1 = m.Apply(x1, y1);
        var p2 = m.Apply(x2, y2);
        return c.AddLine(p1.X, p1.Y, p2.X, p2.Y);
    }

    private static void AddInsert(Insert ins, Affine parent, Collector c,
        HashSet<BlockRecord> visiting, int depth, IDictionary<BlockRecord, RawGeometry?>? memo)
    {
        // 深度上限 fail-closed（审查③）：超深嵌套若只停止展开，会产出“部分几何指纹”而看似精确，
        // 与直接展开的块同哈希（假精确）。整个 Extract 返回 null，droppedNonFinite 披露口径不变。
        if (depth >= MaxInsertDepth) { c.Fail(BlockFingerprintFailure.DepthExceeded); return; }
        var br = ins.Block;
        if (br is null) return;
        // ZScale/基点（BlockRecord.BasePoint）不入 2D 投影口径：指纹按 bbox 平移归零，
        // 基点平移天然不变；ZScale 不影响 XY。Insert 的 OCS 拉伸方向（Normal）亦忽略。
        if (!Finite(ins.InsertPoint.X, ins.InsertPoint.Y, ins.Rotation, ins.XScale, ins.YScale,
                ins.ColumnSpacing, ins.RowSpacing))
        {
            c.Dropped++;
            return;
        }
        if (!visiting.Add(br)) return; // 环（含自引用）：终止
        try
        {
            double cos = Math.Cos(ins.Rotation), sin = Math.Sin(ins.Rotation);
            // 阵列（MINSERT，审查④）：行/列间距为插入自身旋转坐标系中的平移，不乘缩放；
            // 与 ACadSharp 的 ColumnCount/RowCount/ColumnSpacing/RowSpacing（反射核对 3.8.35）一致。
            int cols = Math.Max(1, (int)ins.ColumnCount);
            int rows = Math.Max(1, (int)ins.RowCount);
            for (int row = 0; row < rows; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    if (c.Failed) return;
                    if (!c.Visit()) return; // 每个阵列副本计一次节点（零几何块亦受预算约束）
                    double ox = col * ins.ColumnSpacing;
                    double oy = row * ins.RowSpacing;
                    double ax = ox * cos - oy * sin;
                    double ay = ox * sin + oy * cos;
                    var local = new Affine(
                        ins.XScale * cos, ins.XScale * sin,
                        -ins.YScale * sin, ins.YScale * cos,
                        ins.InsertPoint.X + ax, ins.InsertPoint.Y + ay);
                    var child = parent.Compose(local);
                    // 记忆化（审查③）：叶块（无嵌套 Insert）的恒等展开可安全复用——
                    // 恒等变换对原始坐标是精确 no-op，重放与直接展开逐位一致，不改哈希。
                    if (memo is not null && TryReplayLeaf(br, child, c, memo)) continue;
                    foreach (var e in br.Entities)
                    {
                        AddEntity(e, child, c, visiting, depth + 1, memo);
                        if (c.Failed) break;
                    }
                }
            }
        }
        finally
        {
            visiting.Remove(br);
        }
    }

    /// <summary>
    /// 叶块重放（审查③ 记忆化）：缓存该块在恒等变换下的原始几何，再按当前仿射重放。
    /// 仅对块内无 Insert 的“叶块”生效——恒等展开与直接展开逐位一致（圆/弧按同一口径：
    /// 相似保留 C/A，非相似按 32/16 段采样），故不改变任何既有哈希。
    /// 返回 true 表示已处理（含失败）；false 表示回退直接展开。
    /// </summary>
    private static bool TryReplayLeaf(BlockRecord br, Affine m, Collector c,
        IDictionary<BlockRecord, RawGeometry?> memo)
    {
        if (!memo.TryGetValue(br, out var raw))
        {
            if (br.Entities.Any(e => e is Insert)) return false; // 非叶块：不做重放
            var buf = c.CreateBuffer();
            foreach (var e in br.Entities)
            {
                AddEntity(e, Affine.Identity, buf, new HashSet<BlockRecord>(), 0, memo: null);
                if (buf.Failed) break;
            }
            if (buf.Failed) { c.Fail(buf.Failure); return true; }
            raw = new RawGeometry(buf.Lines, buf.Circles, buf.Arcs, buf.Dropped);
            memo[br] = raw;
        }
        if (raw is null) return false;
        // 记忆化披露（审查①）：叶块收集时整条剔除的非有限实体必须随重放并入调用方——
        // 直接展开每实例各计 1，重放同样逐实例累加（RawGeometry 此前不带该计数会少计）。
        c.Dropped += raw.Dropped;
        if (m.IsSimilarity)
        {
            double s = m.UniformScale, rot = m.RotationAngle;
            foreach (var l in raw.Lines)
            {
                var p1 = m.Apply(l.X1, l.Y1); var p2 = m.Apply(l.X2, l.Y2);
                if (!c.AddLine(p1.X, p1.Y, p2.X, p2.Y)) return true;
            }
            foreach (var ci in raw.Circles)
            {
                var ctr = m.Apply(ci.CX, ci.CY);
                if (!c.AddCircle(ctr.X, ctr.Y, ci.R * s)) return true;
            }
            foreach (var ar in raw.Arcs)
            {
                var ctr = m.Apply(ar.CX, ar.CY);
                if (!c.AddArc(ctr.X, ctr.Y, ar.R * s, ar.A0 + rot, ar.A1 + rot)) return true;
            }
        }
        else
        {
            // 非相似：与直接展开同口径——圆 32 段/弧 16 段在块本地采样后套当前仿射。
            foreach (var l in raw.Lines)
            {
                var p1 = m.Apply(l.X1, l.Y1); var p2 = m.Apply(l.X2, l.Y2);
                if (!c.AddLine(p1.X, p1.Y, p2.X, p2.Y)) return true;
            }
            foreach (var ci in raw.Circles)
                if (!SampleLocalCircle(ci.CX, ci.CY, ci.R, m, c)) return true;
            foreach (var ar in raw.Arcs)
                if (!SampleLocalArc(ar.CX, ar.CY, ar.R, ar.A0, ar.A1, ArcSegments, m, c)) return true;
        }
        return !c.Failed;
    }

    /// <summary>结构签名相容：三类计数逐等 && |Aspect 差| ≤ 0.2。</summary>
    public static bool Compatible(Fingerprint a, Fingerprint b) =>
        a.Geom.Lines.Count == b.Geom.Lines.Count
        && a.Geom.Circles.Count == b.Geom.Circles.Count
        && a.Geom.Arcs.Count == b.Geom.Arcs.Count
        && Math.Abs(a.Geom.Aspect - b.Geom.Aspect) <= 0.2;

    /// <summary>贪心逐类最近邻匹配平均距离（不 Compatible→1.0）。线允许方向反转；弧角差权重 0.5。</summary>
    public static double Distance(Fingerprint a, Fingerprint b)
    {
        if (!Compatible(a, b)) return 1.0;
        double sum = 0; int n = 0;
        sum += MatchLines(a.Geom.Lines, b.Geom.Lines); n += a.Geom.Lines.Count;
        sum += MatchCircles(a.Geom.Circles, b.Geom.Circles); n += a.Geom.Circles.Count;
        sum += MatchArcs(a.Geom.Arcs, b.Geom.Arcs); n += a.Geom.Arcs.Count;
        return n == 0 ? 1.0 : Math.Min(1.0, sum / n);
    }

    // 平面欧氏距离（归一化坐标空间）
    private static double PtDist(double x1, double y1, double x2, double y2)
        => Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));

    // 线匹配：端点对平均距离，取正向/反向较小者（方向反转不变）；贪心占用防重复匹配
    private static double MatchLines(IReadOnlyList<(double X1, double Y1, double X2, double Y2)> a, IReadOnlyList<(double X1, double Y1, double X2, double Y2)> b)
    {
        var used = new bool[b.Count]; double sum = 0;
        foreach (var x in a)
        {
            double best = double.MaxValue; int bi = -1;
            for (int j = 0; j < b.Count; j++)
            {
                if (used[j]) continue;
                var y = b[j];
                double d = Math.Min(
                    (PtDist(x.X1, x.Y1, y.X1, y.Y1) + PtDist(x.X2, x.Y2, y.X2, y.Y2)) / 2,
                    (PtDist(x.X1, x.Y1, y.X2, y.Y2) + PtDist(x.X2, x.Y2, y.X1, y.Y1)) / 2);
                if (d < best) { best = d; bi = j; }
            }
            if (bi >= 0) { used[bi] = true; sum += best; }
        }
        return sum;
    }

    // 圆匹配：圆心距 + 半径差
    private static double MatchCircles(IReadOnlyList<(double CX, double CY, double R)> a, IReadOnlyList<(double CX, double CY, double R)> b)
    {
        var used = new bool[b.Count]; double sum = 0;
        foreach (var x in a)
        {
            double best = double.MaxValue; int bi = -1;
            for (int j = 0; j < b.Count; j++)
            {
                if (used[j]) continue;
                var y = b[j];
                double d = PtDist(x.CX, x.CY, y.CX, y.CY) + Math.Abs(x.R - y.R);
                if (d < best) { best = d; bi = j; }
            }
            if (bi >= 0) { used[bi] = true; sum += best; }
        }
        return sum;
    }

    // 弧匹配：圆心距 + 半径差 + 0.5×起止角平均环形差（弧度制）
    private static double MatchArcs(IReadOnlyList<(double CX, double CY, double R, double A0, double A1)> a, IReadOnlyList<(double CX, double CY, double R, double A0, double A1)> b)
    {
        var used = new bool[b.Count]; double sum = 0;
        foreach (var x in a)
        {
            double best = double.MaxValue; int bi = -1;
            for (int j = 0; j < b.Count; j++)
            {
                if (used[j]) continue;
                var y = b[j];
                double d = PtDist(x.CX, x.CY, y.CX, y.CY) + Math.Abs(x.R - y.R)
                    + 0.5 * (AngDiff(x.A0, y.A0) + AngDiff(x.A1, y.A1)) / 2;
                if (d < best) { best = d; bi = j; }
            }
            if (bi >= 0) { used[bi] = true; sum += best; }
        }
        return sum;
    }

    // 环形角差（弧度）：模 2π 后取短弧，∈[0,π]
    private static double AngDiff(double a, double b)
    {
        double d = Math.Abs(a - b) % (2 * Math.PI);
        return Math.Min(d, 2 * Math.PI - d);
    }
}
