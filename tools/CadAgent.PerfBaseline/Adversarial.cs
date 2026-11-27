using System.Diagnostics;
using System.Globalization;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CadAgent.Data;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;
using CSMath;

namespace CadAgent.PerfBaseline;

/// <summary>对抗合成场景：名称 + 已物化的渲染图元列表（DXF 路径在 BuildDxfBacked 内完成 Load+Build）。</summary>
internal sealed record AdversarialCase(string Name, IReadOnlyList<RenderItem> Items);

/// <summary>
/// 单场景判定（spec §5 / Task5 决策1-2）：in-memory 口径 = CanvasViewModel + DrawingCanvas
/// （headless 窗口，与 BenchFrames 同法），不经快照/hash/载入指标。
/// 帧/命中各取 <b>1 个样本</b>（百万级渲染 3 中位会爆运行时长）；≥10s 的样本以 &gt;10s 记并继续。
/// IndexMatchesLinear：16×16 探针网格 × 3 容差（0/2/5 px）全等（正确性，非性能）；
/// NoException：任一步异常捕获后记录，不外抛。
/// </summary>
internal sealed record AdversarialVerdict(
    string Name, int Items, bool IndexMatchesLinear, bool NoException, string? Error,
    double IndexBuildMs, double RefinedFrameMs, double PanFrameMs,
    double HitTotalMs, double HitPerCallMs, int HitCount,
    string Lods, string Notes, double MemoryPeakMB = double.NaN)
{
    public bool Pass => IndexMatchesLinear && NoException;
}

/// <summary>
/// 项3泛化 Task 5 对抗合成（spec §5）：构造 10 个最坏形状场景（8 个 in-memory + 2 个 DXF 支撑），
/// 逐场景验证「索引↔线性一致 / 无异常逃逸」并记录 index build / refined 冷帧 / pan 帧 / 2000 次命中。
/// 断言失败只标注 FAIL，不中断其余场景；本类不抛（Verify 内部逐步捕获）。
/// </summary>
internal static class Adversarial
{
    public const int FrameWidth = 1600;
    public const int FrameHeight = 1000;
    public const int HitIterations = 2000;
    public const int ProbePerAxis = 16;
    private static readonly double[] ProbeTolsPx = { 0, 2, 5 };
    private const double SlowMs = 10_000; // 单样本 ≥10s → 记 ">10s"（决策2：记录并继续，不挂起）

    /// <summary>全部场景名（--only 校验用；8 in-memory + 2 DXF 支撑）。</summary>
    public static readonly string[] AllCaseNames =
    {
        "million-lines", "text-storm", "giant-hatch", "many-layers",
        "dense-cluster", "outliers", "non-finite", "zero-length",
        "deep-blocks", "dxf-only",
    };

    // ---- 场景构造（in-memory，spec §5 表） ----

    /// <summary>
    /// 8 个纯内存场景的<b>惰性工厂</b>（Task6 移交④）：仅构造被选中的场景——
    /// <c>--only outliers</c> 不再物化 million-lines 的 1,000,000 图元。
    /// 每个工厂外层套 <see cref="ConstructionCounts"/> 计数：惰性由测试直接断言
    /// （选择=0 次构造；物化选中项=仅该项 +1），不再只靠运行日志证据。
    /// </summary>
    public static readonly (string Name, Func<IReadOnlyList<RenderItem>> Build)[] InMemoryFactories =
    {
        ("million-lines", Counted("million-lines", MillionLines)),
        ("text-storm", Counted("text-storm", TextStorm)),
        ("giant-hatch", Counted("giant-hatch", GiantHatch)),
        ("many-layers", Counted("many-layers", ManyLayers)),
        ("dense-cluster", Counted("dense-cluster", DenseCluster)),
        ("outliers", Counted("outliers", Outliers)),
        ("non-finite", Counted("non-finite", NonFinite)),
        ("zero-length", Counted("zero-length", ZeroLength)),
    };

    /// <summary>场景名 → 工厂被调用（物化）次数。测试/诊断 seam。</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> ConstructionCounts = new();

    /// <summary>某场景工厂的累计物化次数（未构造过 = 0）。</summary>
    public static int ConstructionCalls(string name) => ConstructionCounts.GetValueOrDefault(name, 0);

    private static Func<IReadOnlyList<RenderItem>> Counted(string name, Func<IReadOnlyList<RenderItem>> build) =>
        () =>
        {
            ConstructionCounts.AddOrUpdate(name, 1, (_, c) => c + 1);
            return build();
        };

    /// <summary>
    /// 惰性选择（--only 路径）：<b>只过滤、不物化</b>——本调用对任何场景的
    /// ConstructionCounts 增量为 0；调用方对返回项逐一 Build 时才计数。
    /// </summary>
    public static IReadOnlyList<(string Name, Func<IReadOnlyList<RenderItem>> Build)> SelectInMemory(string? only) =>
        only is null
            ? InMemoryFactories
            : InMemoryFactories.Where(f => string.Equals(f.Name, only, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>8 个纯内存场景（全量物化；--only 场景选择请走 InMemoryFactories 惰性路径）。</summary>
    public static IReadOnlyList<AdversarialCase> BuildInMemory() =>
        InMemoryFactories.Select(f => new AdversarialCase(f.Name, f.Build())).ToList();

    private static RenderItem Item(RenderKind kind, (double, double)[] pts, string layer, string handle,
        string? text = null, double textHeight = 0, bool fill = false) =>
        new(kind, pts, layer, 0xFFFFFF, text, textHeight, 0, handle, Fill: fill);

    /// <summary>1,000,000 条 2 点 Line，1000×1000 网格分布，段长亚像素口径（0.37×0.29）。</summary>
    private static IReadOnlyList<RenderItem> MillionLines()
    {
        var items = new RenderItem[1_000_000];
        int i = 0;
        for (int gx = 0; gx < 1000; gx++)
            for (int gy = 0; gy < 1000; gy++, i++)
                items[i] = Item(RenderKind.Line,
                    new (double, double)[] { (gx, gy), (gx + 0.37, gy + 0.29) },
                    "GRID", ((ulong)i + 1).ToString());
        return items;
    }

    /// <summary>50,000 个 Text：长度 1–200 交替（步长 7 打乱），字高 1.5/2.5 交替（跨 skip/simplify 两档）。</summary>
    private static IReadOnlyList<RenderItem> TextStorm()
    {
        var items = new RenderItem[50_000];
        for (int i = 0; i < items.Length; i++)
        {
            int len = 1 + (i * 7) % 200;
            items[i] = Item(RenderKind.Text, new (double, double)[] { (i % 400 * 4.0, i / 400 * 4.0) },
                "TXT", ((ulong)i + 1).ToString(), new string('M', len), i % 2 == 0 ? 2.5 : 1.5);
        }
        return items;
    }

    /// <summary>1 个 Hatch，100,000 点（蛇形来回路径覆盖 200×100 区域），实心。</summary>
    private static IReadOnlyList<RenderItem> GiantHatch()
    {
        var pts = new (double, double)[100_000];
        for (int i = 0; i < pts.Length; i++)
        {
            int row = i / 500;
            int col = row % 2 == 0 ? i % 500 : 499 - i % 500;
            pts[i] = (col * 0.4, row * 0.5);
        }
        return new[] { Item(RenderKind.Hatch, pts, "HTCH", "1", fill: true) };
    }

    /// <summary>200,000 条 Line，轮转 1,000 个层名（L000…L999）。</summary>
    private static IReadOnlyList<RenderItem> ManyLayers()
    {
        var items = new RenderItem[200_000];
        for (int i = 0; i < items.Length; i++)
        {
            double x = i % 500, y = i / 500;
            items[i] = Item(RenderKind.Line, new (double, double)[] { (x, y), (x + 0.6, y + 0.6) },
                "L" + (i % 1000).ToString("D3", CultureInfo.InvariantCulture), ((ulong)i + 1).ToString());
        }
        return items;
    }

    /// <summary>10,000 条 Line 全部同一 bbox（(0,0)-(10,10)），极端重叠。</summary>
    private static IReadOnlyList<RenderItem> DenseCluster()
    {
        var items = new RenderItem[10_000];
        for (int i = 0; i < items.Length; i++)
            items[i] = Item(RenderKind.Line, new (double, double)[] { (0, 0), (10, 10) },
                "0", ((ulong)i + 1).ToString());
        return items;
    }

    /// <summary>100,000 条网格线 + 1 个图元远在 (1e9, 1e9)：索引格尺寸被离群点支配后仍须命中有界。</summary>
    private static IReadOnlyList<RenderItem> Outliers()
    {
        var items = new List<RenderItem>(100_001);
        for (int i = 0; i < 100_000; i++)
        {
            double x = i % 1000, y = i / 1000;
            items.Add(Item(RenderKind.Line, new (double, double)[] { (x, y), (x + 0.5, y + 0.5) },
                "0", ((ulong)i + 1).ToString()));
        }
        items.Add(Item(RenderKind.Line, new (double, double)[] { (1e9, 1e9), (1e9 + 1, 1e9 + 1) },
            "0", "OUTLIER"));
        return items;
    }

    /// <summary>NaN/±Inf 混入 Polyline/Hatch（含路径分隔符语义）+ 少量干净图元作对照。</summary>
    private static IReadOnlyList<RenderItem> NonFinite()
    {
        var items = new List<RenderItem>(2_500);
        for (int i = 0; i < 1_000; i++)
        {
            double x = i % 50, y = i / 50;
            items.Add(Item(RenderKind.Polyline, new (double, double)[]
            {
                (double.NaN, y), (x, i % 3 == 0 ? double.PositiveInfinity : y + 2.0),
                (x + 1.5, y + 1.5), (x + 3.0, y),
            }, "NF", ((ulong)(i + 1) * 2).ToString()));
            items.Add(Item(RenderKind.Polyline, new (double, double)[]
            {
                (x, y), (x + 1, y + 1), (double.NegativeInfinity, 0), (x + 2, y - 1),
            }, "NF", ((ulong)(i + 1) * 2 + 1).ToString()));
            if (i % 20 == 0)
                items.Add(Item(RenderKind.Hatch, new (double, double)[]
                {
                    (x, y), (x + 4, y), (double.NaN, double.NaN), (x + 4, y + 4), (x, y + 4),
                    (double.PositiveInfinity, double.NaN),
                }, "NF", ((ulong)i + 50_000).ToString(), fill: true));
        }
        // 干净对照：同一坐标系里的正常折线（非有限邻居不得吞掉它的命中）。
        items.Add(Item(RenderKind.Polyline, new (double, double)[] { (25, 10), (26, 11), (27, 10) },
            "0", "CLEAN"));
        return items;
    }

    /// <summary>10,000 条零长线 + 100 个零半径弧（退化几何不得假报命中，也不得让索引退化）。</summary>
    private static IReadOnlyList<RenderItem> ZeroLength()
    {
        var items = new List<RenderItem>(10_100);
        for (int i = 0; i < 10_000; i++)
        {
            double x = i % 100, y = i / 100;
            items.Add(Item(RenderKind.Line, new (double, double)[] { (x, y), (x, y) },
                "0", ((ulong)i + 1).ToString()));
        }
        for (int i = 0; i < 100; i++)
            items.Add(Item(RenderKind.Arc, new (double, double)[] { (i % 10, i / 10), (0, 0), (90, 0) },
                "0", "A" + i));
        return items;
    }

    // ---- 场景构造（DXF 支撑，spec §5 deep-blocks / dxf-only） ----

    /// <summary>
    /// DXF 支撑场景：%TEMP% 目录内写 DXF → DrawingSession.Load → RenderModelBuilder.Build，
    /// 之后与 in-memory 场景同一 Verify 口径（决策3）。originNote 回带 load/build/skipped 计数。
    /// 单场景载入失败不抛：返回空场景 + errorNote（Verify 会标 FAIL）。
    /// </summary>
    public static (AdversarialCase Case, string OriginNote) BuildDxfCase(string name, string tempDir)
    {
        string path = name == "deep-blocks" ? WriteDeepBlocksDxf(tempDir) : WriteFlatDxf(tempDir, name);
        var sw = Stopwatch.StartNew();
        DrawingSession session = DrawingSession.Load(path);
        double loadMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        IReadOnlyList<RenderItem> items = RenderModelBuilder.Build(session, out int skipped);
        double buildMs = sw.Elapsed.TotalMilliseconds;
        string note = string.Create(CultureInfo.InvariantCulture,
            $"dxf origin: load={loadMs:0.#}ms build={buildMs:0.#}ms " +
            $"topEntities={session.Doc.Entities.Count} expandedItems={items.Count} skipped={skipped}");
        return (new AdversarialCase(name, items), note);
    }

    /// <summary>5 层嵌套块（LEAF→LEVEL1..4）× 10,000 顶层 Insert（brief 给定形状）。</summary>
    public static string WriteDeepBlocksDxf(string dir)
    {
        string path = Path.Combine(dir, "deep-blocks.dxf");
        var doc = new CadDocument();
        var leaf = new BlockRecord("LEAF");
        leaf.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 1, 0)));
        doc.BlockRecords.Add(leaf);
        BlockRecord current = leaf;
        for (int i = 1; i < 5; i++)
        {
            var parent = new BlockRecord("LEVEL" + i.ToString(CultureInfo.InvariantCulture));
            parent.Entities.Add(new Insert(current) { InsertPoint = XYZ.Zero });
            doc.BlockRecords.Add(parent);
            current = parent;
        }
        for (int i = 0; i < 10_000; i++)
            doc.Entities.Add(new Insert(current) { InsertPoint = new XYZ(i % 100, i / 100, 0) });
        using (var fs = File.Create(path)) DxfWriter.Write(fs, doc);
        return path;
    }

    /// <summary>纯 DXF 平铺文档（50,000 实体，20% Text），与 DWG 路径同指标口径（spec §5 dxf-only）。</summary>
    public static string WriteFlatDxf(string dir, string name)
    {
        string path = Path.Combine(dir, name + ".dxf");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var rnd = new Random(20261128);
        for (int i = 0; i < 50_000; i++)
        {
            double x = rnd.NextDouble() * 2000, y = rnd.NextDouble() * 1500;
            if (i % 5 == 0)
                doc.Entities.Add(new TextEntity
                {
                    InsertPoint = (XYZ)new XY(x, y),
                    Height = 2.5,
                    Value = "D" + (i % 997),
                });
            else
                doc.Entities.Add(new Line
                {
                    StartPoint = new CSMath.XYZ(x, y, 0),
                    EndPoint = new CSMath.XYZ(x + rnd.NextDouble() * 40, y + rnd.NextDouble() * 40, 0),
                });
        }
        using (var fs = File.Create(path)) DxfWriter.Write(fs, doc);
        return path;
    }

    // ---- 验证（决策1/2/4/5） ----

    public static AdversarialVerdict Verify(AdversarialCase c) => Verify(c, null);

    /// <summary>
    /// 单场景验证：逐步 try/catch（决策5，异常记入 verdict 不外抛）；
    /// 每步失败仍继续其余步（诊断信息最大化）。originNote 拼进 Notes（DXF 来源计数）。
    /// </summary>
    public static AdversarialVerdict Verify(AdversarialCase c, string? originNote)
    {
        double indexBuildMs = double.NaN, refinedMs = double.NaN, panMs = double.NaN,
               hitTotalMs = double.NaN, hitPerCallMs = double.NaN;
        int hitCount = 0;
        bool indexMatchesLinear = true, noException = true;
        var errors = new List<string>();
        var lod = new StringBuilder();
        var notes = new StringBuilder();
        if (!string.IsNullOrEmpty(originNote)) notes.Append(originNote).Append("; ");

        void Fail(string step, Exception ex)
        {
            noException = false;
            errors.Add(step + ": " + ex.GetType().Name + ": " + ex.Message);
        }

        try
        {
            // 1) 索引构建计时（RenderOptions 全阈值注入构造，Task 3 接口）。
            RenderItemIndex index = null!;
            indexBuildMs = Time(() => index = new RenderItemIndex(c.Items, RenderOptions.Default));

            // 2) 内容包围盒（退化/空 → 探针/帧/命中全跳过，索引一致按空真处理）。
            // Task6 移交①已修：RenderModelBuilder.Bounds 现忽略 ±Infinity（与 NaN 同口径），
            // 非有限场景直接得到有限幅面——旧「独立有限凸包」回退 workaround 已删除（harness 无它通过）。
            var bounds = RenderModelBuilder.Bounds(c.Items);
            bool hasContent = c.Items.Count > 0 && IsFiniteRect(bounds);

            if (!hasContent)
            {
                notes.Append(c.Items.Count == 0
                    ? "empty item set (expansion guard?) - probes/frames vacuous"
                    : "no finite-area content (bounds non-finite or flat) - probes/frames vacuous");
            }
            else
            {
                CanvasViewModel vm = null!;
                try { vm = new CanvasViewModel(c.Items, RenderOptions.Default); }
                catch (Exception ex) { Fail("canvas-vm", ex); }

                if (vm is not null)
                {
                    vm.Fit(bounds, FrameWidth, FrameHeight);

                    // 3) 索引↔线性一致（16×16 探针 × 容差 0/2/5px，世界 = px/vm.Scale，决策4）。
                    try { CheckConsistency(index, vm, bounds, notes); }
                    catch (Exception ex) { indexMatchesLinear = false; Fail("consistency", ex); }

                    // 3b) outliers 场景定向探针（Task6 移交③）：1e9 离群图元本身必须可命中
                    //     ——格尺寸被离群点支配时溢出表仍要把它取回（16×16 网格探针覆盖不到）。
                    if (c.Name == "outliers")
                    {
                        try { CheckOutlierProbe(index, vm, notes); }
                        catch (Exception ex) { indexMatchesLinear = false; Fail("outlier-probe", ex); }
                    }

                    // 4) 帧指标（headless 窗口内同一 DrawingCanvas，BenchFrames 同法，1 样本）。
                    try { BenchAdversarialFrames(vm, lod, ref refinedMs, ref panMs, notes); }
                    catch (Exception ex) { Fail("frames", ex); }

                    // 5) 命中 2,000 次（1 样本）。
                    try { (hitTotalMs, hitCount) = TimedHits(vm, bounds); hitPerCallMs = hitTotalMs / HitIterations; }
                    catch (Exception ex) { Fail("hits", ex); }

                    // 6) 选中预算降级标志（首图元 + 最大点数图元，Refined 投影）。
                    try { AppendBudgetProbe(c, vm, lod); }
                    catch (Exception ex) { Fail("budget", ex); }

                    // 7) 隐藏层切换正确性（spec §5 many-layers 断言的通用化，1 次全量对照）。
                    try { CheckHideLayer(index, vm, bounds, notes); }
                    catch (Exception ex) { Fail("hide-layer", ex); }
                }
            }
        }
        catch (Exception ex)
        {
            Fail("setup", ex);
        }

        return new AdversarialVerdict(
            c.Name, c.Items.Count, indexMatchesLinear, noException,
            errors.Count == 0 ? null : string.Join(" | ", errors),
            indexBuildMs, refinedMs, panMs, hitTotalMs, hitPerCallMs, hitCount,
            lod.ToString(), notes.ToString());
    }

    private static void CheckConsistency(RenderItemIndex index, CanvasViewModel vm,
        (double MinX, double MinY, double MaxX, double MaxY) b, StringBuilder notes)
    {
        int n = ProbePerAxis;
        int total = n * n * ProbeTolsPx.Length;
        var px = new double[total];
        var py = new double[total];
        var tol = new double[total];
        int k = 0;
        double spanX = Math.Max(b.MaxX - b.MinX, 1e-9), spanY = Math.Max(b.MaxY - b.MinY, 1e-9);
        foreach (double tolPx in ProbeTolsPx)
            for (int ix = 0; ix < n; ix++)
                for (int iy = 0; iy < n; iy++)
                {
                    px[k] = b.MinX + (ix + 0.5) / n * spanX;
                    py[k] = b.MinY + (iy + 0.5) / n * spanY;
                    tol[k] = tolPx / vm.Scale;
                    k++;
                }

        // 索引路径顺序执行（FirstHit 复用内部 scratch，非线程安全）；Hits 纯函数并行线性参考。
        var indexed = new int?[total];
        for (int i = 0; i < total; i++)
            indexed[i] = vm.HitTest(px[i], py[i], tol[i]);

        var linear = new int?[total];
        System.Threading.Tasks.Parallel.For(0, total, i =>
        {
            IReadOnlyList<RenderItem> items = vm.Items;
            int? first = null;
            for (int j = 0; j < items.Count; j++)
                if (index.Hits(items[j], px[i], py[i], tol[i])) { first = j; break; }
            linear[i] = first;
        });

        int mismatches = 0;
        string? firstDesc = null;
        for (int i = 0; i < total; i++)
            if (indexed[i] != linear[i] && mismatches++ == 0)
                firstDesc = string.Create(CultureInfo.InvariantCulture,
                    $"probe=({px[i]:0.###},{py[i]:0.###}) tol={tol[i]:0.####} index={indexed[i]?.ToString() ?? "null"} linear={linear[i]?.ToString() ?? "null"}");
        if (mismatches > 0)
        {
            notes.Append($"INDEX MISMATCH x{mismatches}/{total}: {firstDesc}; ");
            throw new InvalidOperationException("index != linear reference"); // 由调用方标 FAIL（正确性缺陷）
        }
        notes.Append($"consistency ok ({total} probes × 3 tol); ");
    }

    /// <summary>
    /// outliers 定向探针（Task6 移交③）：网格 16×16 探针全落在 0..1000 密集区，1e9 离群图元
    /// 只被格/溢出表收纳、从未被直接验证可命中。此处以小世界容差直接探针离群段本体
    /// （端点/中点/近旁），断言索引路径（FirstHit 与 vm.HitTest 同路）返回该图元且与线性参考一致
    /// ——证明大坐标经格索引/溢出表往返后仍命中有界、不退化为空。
    /// </summary>
    private static void CheckOutlierProbe(RenderItemIndex index, CanvasViewModel vm, StringBuilder notes)
    {
        int outlierIdx = -1;
        for (int i = vm.Items.Count - 1; i >= 0; i--)
            if (vm.Items[i].Handle == "OUTLIER") { outlierIdx = i; break; }
        if (outlierIdx < 0) throw new InvalidOperationException("OUTLIER item missing");

        // 小世界容差（相对 1e9 跨度是尾数级，相对 1 单位线段足够覆盖端点舍入）。
        const double tol = 0.25;
        (double X, double Y)[] probes =
        {
            (1e9, 1e9), (1e9 + 0.5, 1e9 + 0.5), (1e9 + 1, 1e9 + 1), (1e9 + 0.25, 1e9 + 0.25),
        };
        foreach ((double px, double py) in probes)
        {
            int? linear = null;
            for (int j = 0; j < vm.Items.Count; j++)
                if (index.Hits(vm.Items[j], px, py, tol)) { linear = j; break; }
            int? viaIndex = index.FirstHit(px, py, tol, null);
            int? viaVm = vm.HitTest(px, py, tol);
            if (linear != outlierIdx || viaIndex != outlierIdx || viaVm != outlierIdx)
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                    $"outlier probe @({px:0.###},{py:0.###}) tol={tol}: linear={linear} index={viaIndex} vm={viaVm}, expected #{outlierIdx}"));
        }
        notes.Append($"outlier probe: 4/4 hits #{outlierIdx} (tol {tol} world, overflow table ok); ");
    }

    private static void BenchAdversarialFrames(CanvasViewModel vm,
        StringBuilder lod, ref double refinedMs, ref double panMs, StringBuilder notes)
    {
        var canvas = new DrawingCanvas(vm, RenderOptions.Default);
        var host = new Window
        {
            Width = FrameWidth,
            Height = FrameHeight,
            SystemDecorations = SystemDecorations.None,
            Content = new Panel(),
        };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        host.Content = canvas; // 挂树（TopLevel 非空 → 缓存路径）；不泵消息，首帧留给计时
        canvas.Measure(new Size(FrameWidth, FrameHeight));
        canvas.Arrange(new Rect(0, 0, FrameWidth, FrameHeight));
        try
        {
            using var rtb = new RenderTargetBitmap(new PixelSize(FrameWidth, FrameHeight));
            refinedMs = Time(() => rtb.Render(canvas)); // Refined 冷全帧（1 样本）
            lod.Append($"refined: textSkipped={canvas.LastBaseTextSkipped} hatchDowngraded={canvas.LastBaseHatchDowngraded}");

            int baseBefore = canvas.BaseRenderCount;
            vm.PanBy(32, 0);
            Dispatcher.UIThread.RunJobs();
            panMs = Time(() => rtb.Render(canvas)); // 平移 blit（1 样本）
            lod.Append($" pan: blitOnly={canvas.BaseRenderCount == baseBefore} note='{Ascii(canvas.LastRenderNote ?? "")}'");
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static (double TotalMs, int Hits) TimedHits(CanvasViewModel vm,
        (double MinX, double MinY, double MaxX, double MaxY) b)
    {
        var rnd = new Random(7);
        int hits = 0;
        double ms = Time(() =>
        {
            for (int i = 0; i < HitIterations; i++)
            {
                double x = b.MinX + rnd.NextDouble() * (b.MaxX - b.MinX);
                double y = b.MinY + rnd.NextDouble() * (b.MaxY - b.MinY);
                if (vm.HitTest(x, y, 5 / vm.Scale) is not null) hits++;
            }
        });
        return (ms, hits);
    }

    private static void AppendBudgetProbe(AdversarialCase c, CanvasViewModel vm, StringBuilder lod)
    {
        var projection = CanvasProjection.From(vm);
        int maxIdx = 0;
        for (int i = 1; i < c.Items.Count; i++)
            if (c.Items[i].Points.Count > c.Items[maxIdx].Points.Count) maxIdx = i;
        bool firstOver = RenderItemDrawer.IsOverBudget(projection, c.Items[0], vm.Options.Selection, vm.Options.Text.WidthPerHeight);
        bool maxOver = RenderItemDrawer.IsOverBudget(projection, c.Items[maxIdx], vm.Options.Selection, vm.Options.Text.WidthPerHeight);
        lod.Append(maxIdx == 0
            ? $" budget(item0 over)={firstOver}"
            : $" budget(item0)={firstOver} budget(maxPts#{maxIdx})={maxOver}");
    }

    private static void CheckHideLayer(RenderItemIndex index, CanvasViewModel vm,
        (double MinX, double MinY, double MaxX, double MaxY) all, StringBuilder notes)
    {
        string layer = vm.Items[0].Layer;
        if (!IsFiniteRect(all)) return;
        // 线性口径：有有效包围盒（BoundsOf 非 NaN 角）的图元总数 / 其中不属于被隐层的数量。
        int validTotal = 0, validVisible = 0;
        for (int i = 0; i < vm.Items.Count; i++)
        {
            var box = index.BoundsOf(i);
            if (!IsFiniteRect(box)) continue;
            validTotal++;
            if (!string.Equals(vm.Items[i].Layer, layer, StringComparison.OrdinalIgnoreCase)) validVisible++;
        }
        int before = index.Query(all, null).Count;
        vm.HiddenLayers.Add(layer);
        int after = index.Query(all, vm.HiddenLayers).Count;
        vm.HiddenLayers.Clear();
        if (validTotal == 0) return; // 无任何可索引图元：隐藏无从对照（vacuous）
        if (before != validTotal || after != validVisible || after >= before)
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"hidden-layer candidates wrong for '{layer}': query {before}->{after}, linear valid={validTotal}/{validVisible}"));
        notes.Append($"hideLayer '{layer}': cand {before}->{after} (linear valid/visible {validTotal}/{validVisible}); ");
    }

    // ---- 输出 ----

    /// <summary>单行 ASCII 表行（控制台 & markdown 共用，决策6）。内存=本场景窗口内进程峰值工作集增量（MB）。</summary>
    public static string Row(AdversarialVerdict v) =>
        $"| {v.Name} | {v.Items} | {T(v.IndexBuildMs)} | {T(v.RefinedFrameMs)} | {T(v.PanFrameMs)} | " +
        $"{H(v.HitPerCallMs)} ({v.HitCount}) | {M(v.MemoryPeakMB)} | {(v.IndexMatchesLinear ? "PASS" : "FAIL")} | " +
        $"{(v.NoException ? "PASS" : "FAIL")} | {(v.Pass ? "PASS" : "FAIL")} |";

    /// <summary>
    /// 场景语义标签（Task6 移交②）：deep-blocks 因 MaxInsertDepth=2 对帧/命中口径为
    /// 设计内 vacuous——真实展开语义不变量在 tests/CadAgent.View.Tests/RenderModelTests.cs
    /// （Build_TwoLevelNestingWithLeafGeometry / Build_FiveLevelChain 钉计数与 skipped 口径）。
    /// </summary>
    public static readonly (string Name, string Label)[] CaseLabels =
    {
        ("million-lines", "1M 亚像素微线段"),
        ("text-storm", "50k 混合长文本"),
        ("giant-hatch", "单 Hatch 100k 点"),
        ("many-layers", "1k 图层 × 200 图元"),
        ("dense-cluster", "10k 重叠图元"),
        ("outliers", "1e9 离群 + 定向溢出表探针"),
        ("non-finite", "NaN/±Inf 混入（Bounds 忽略非有限）"),
        ("zero-length", "零长线/零半径弧"),
        ("deep-blocks", "depth-guard (vacuous by design)：5 层链 MaxInsertDepth=2 截断 → items=0/skipped=10000；深展语义由 View 不变量钉全"),
        ("dxf-only", "纯 DXF 输入路径"),
    };

    /// <summary>Markdown 报告：前言（口径声明）+ 表 + 逐场景注记/错误明细（决策2/6）。</summary>
    public static string ComposeMd(IReadOnlyList<AdversarialVerdict> verdicts, IReadOnlyList<string> skippedNames)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 项3 泛化 Task 5/6：对抗合成场景报告（--adversarial）");
        sb.AppendLine();
        sb.AppendLine($"> 生成：{DateTime.Now:yyyy-MM-dd HH:mm:ss} · .NET {Environment.Version} · headless Skia（软件渲染）· 视口 {FrameWidth}×{FrameHeight}");
        sb.AppendLine("> 口径：**adversarial: 1 sample** —— refined/pan 帧与 2,000 次命中各取 1 个样本");
        sb.AppendLine("> （百万级图元全帧渲染 3 中位会把运行时长推到分钟级以上，对抗场景以覆盖面换样本数）；");
        sb.AppendLine("> 单帧 ≥10s 记 `>10s` 并继续（不挂起）。断言为 **正确性**（索引↔线性 16×16×3 容差全等、");
        sb.AppendLine("> 无异常逃逸）与 **记录**（帧/命中耗时对照 §8 目标 交互帧<50ms、命中<2ms/次、Refined<150ms），");
        sb.AppendLine("> 耗时超目标只标注，不判 FAIL（决策2/6：非门禁）。");
        sb.AppendLine("> 内存列（spec §5 输出行，Task6 补）：场景构造+验证窗口内进程 PeakWorkingSet64 增量（MB，");
        sb.AppendLine("> 单调峰值差，归因近似；共享进程下前场景未归还的堆不会为负）。");
        sb.AppendLine();
        sb.AppendLine($"| case | items | index build | refined frame | pan frame | hit/次(2000) | memory | indexMatchesLinear | noException | status |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (AdversarialVerdict v in verdicts) sb.AppendLine(Row(v));
        sb.AppendLine();
        sb.AppendLine("## 场景语义");
        foreach ((string name, string label) in CaseLabels)
            sb.AppendLine($"- **{name}**：{label}");
        if (skippedNames.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("构造失败（未产出场景，计 FAIL）：" + string.Join(", ", skippedNames));
        }
        sb.AppendLine();
        sb.AppendLine("## 逐场景注记");
        foreach (AdversarialVerdict v in verdicts)
        {
            sb.AppendLine();
            string label = CaseLabels.FirstOrDefault(x => x.Name == v.Name).Label ?? "";
            sb.AppendLine($"- **{v.Name}** items={v.Items} status={(v.Pass ? "PASS" : "FAIL")}" +
                          (label.Length > 0 ? $"（{label}）" : ""));
            if (v.Lods.Length > 0) sb.AppendLine($"  - LOD/预算：{v.Lods}");
            if (v.Notes.Length > 0) sb.AppendLine($"  - 注记：{v.Notes}");
            if (v.Error is not null) sb.AppendLine($"  - 错误：{v.Error}");
        }
        return sb.ToString();
    }

    /// <summary>帧/构建耗时显示（≥10s → ">10s"；NaN → "-"）。</summary>
    private static string T(double ms) =>
        double.IsNaN(ms) ? "-" : ms >= SlowMs ? ">10s" : ms.ToString("0.#", CultureInfo.InvariantCulture) + "ms";

    private static string H(double ms) =>
        double.IsNaN(ms) ? "-" : ms >= SlowMs ? ">10s/2000" : ms.ToString("0.000", CultureInfo.InvariantCulture) + "ms";

    /// <summary>内存峰值增量显示（MB，NaN → "-"）。</summary>
    private static string M(double mb) =>
        double.IsNaN(mb) ? "-" : mb.ToString("0.#", CultureInfo.InvariantCulture) + "MB";

    // ---- 基础设施 ----

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static bool IsFiniteRect((double MinX, double MinY, double MaxX, double MaxY) r) =>
        double.IsFinite(r.MinX) && double.IsFinite(r.MinY) && double.IsFinite(r.MaxX) && double.IsFinite(r.MaxY);

    /// <summary>控制台 ASCII 安全（与 Program.Ascii 同法；markdown 侧不用）。</summary>
    internal static string Ascii(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text) sb.Append(ch <= 0x7E ? ch : '?');
        return sb.ToString();
    }
}
