using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;
using CSMath;

namespace CadAgent.PerfBaseline;

/// <summary>
/// 项3 T7 大图性能基线工具（net8 控制台，非测试套件；手工运行）。
/// 模式：<c>--synth 20k|80k|200k</c>（合成线 + 20% 文字，物化临时 DXF 后经 DrawingSession.Load）、
/// <c>--drawing &lt;path&gt;</c>（真实图，源首次载入走 %TEMP% 副本，标本目录零写入）与
/// <c>--corpus &lt;dir&gt;</c>（语料目录逐图基准 + manifest/summary JSON，项3 泛化 M1；与 --drawing/--synth 互斥）、
/// <c>--reserialize &lt;in.json&gt; &lt;out.json&gt;</c>（纯 JSON 契约迁移，先校验后写出）与
/// <c>--baseline &lt;json&gt; --compare / --compare-current &lt;json&gt; [--tolerance &lt;percent&gt;]</c>
/// （项3 Task2 非门禁回归对比：纯 JSON 对比不跑基准；运行模式 + --compare 在基准后对 stdout 打对比表；
/// 判定不影响退出码，仅参数/IO 错误非 0）与 <c>--write-baseline &lt;json&gt;</c>
/// （把本次运行 summary 写出为基线 JSON；与对比模式互斥）。
/// 未给模式时依次跑 20k/80k/200k。指标：load（源首载/working 二载）、build、hash 冷/重复、
/// snapshot PNG、交互帧（同一 DrawingCanvas 首帧建缓存 → PanBy(32,0) 再渲染=blit 路径，3 次取中位）、
/// 交互档失效重建（暖缓存后强制 Interactive + 缩放失效 → 一次全量重绘，3 次取中位，spec §8 <50ms）、
/// Refined 冷首帧、hit×2000（3 次取中位）、托管内存。阈值只标注 PASS/TARGET，不 hard fail。
/// 控制台输出强制 ASCII（Windows GBK 终端安全）；markdown 以 UTF-8 写出（表格行连续，明细在表后）。
/// </summary>
internal static class Program
{
    private const double InteractiveTargetMs = 50;
    private const double HitTargetMs = 2;
    private const double RefinedTargetMs = 150;
    private const double SnapshotTargetMs = 150;
    private const int FrameWidth = 1600;
    private const int FrameHeight = 1000;
    private const int FrameSamples = 3;
    private const int HitIterations = 2000;

    private const string Usage =
        "usage: CadAgent.PerfBaseline [--out <file.md>] [--synth 20k|80k|200k] [--drawing <path>]... " +
        "[--corpus <dir> [--no-recursive] [--manifest-out <manifest.json>] [--summary <summary.json>]] " +
        "[--render-config <json>] " +
        "[--reserialize <in.json> <out.json>] " +
        "[--baseline <json> (--compare [--compare-current <json>] | --compare-current <json>) " +
        "[--tolerance <percent>] [--out <compare.md>]] [--write-baseline <json>] " +
        "(no mode = synth 20k/80k/200k)";

    private static readonly List<string> Preamble = new();
    private static readonly List<string> Rows = new();
    private static readonly List<string> Details = new();

    private static int Main(string[] args) => Run(args);

    /// <summary>CLI 主体（internal 供单测直接驱动参数面/对比路径，不经 Main）。</summary>
    internal static int Run(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;

            if (!TryParseArgs(args, out string? outPath, out IReadOnlyList<string> drawings,
                    out string? synth, out string? corpusDir, out bool recursive,
                    out string? manifestOut, out string? summaryOut,
                    out string? reserializeIn, out string? reserializeOut,
                    out string? baselinePath, out bool compare, out string? compareCurrent,
                    out double tolerance, out string? writeBaseline, out string? renderConfig, out string? argError))
            {
                Console.Error.WriteLine("error: " + argError);
                Console.Error.WriteLine(Usage);
                return 2;
            }

            if (reserializeIn is not null)
            {
                // 纯 JSON 契约迁移（camelCase + 正斜杠键）：读旧 summary/manifest → 校验 → 按 BaselineJson.Options 重写。
                // 不初始化 Avalonia、不跑任何基准；两文件同路径亦安全（先整体读入内存再写）。
                Reserialize(reserializeIn, reserializeOut!);
                return 0;
            }

            // --out 目标在校验阶段即确定（目录/非法路径提前失败，不白跑长时间基准）。
            string? outFull = null;
            if (outPath is not null)
            {
                outFull = Path.GetFullPath(outPath);
                if (Directory.Exists(outFull))
                    throw new IOException("--out points to a directory: " + outFull);
            }

            if (compareCurrent is not null)
            {
                // 纯对比模式（不跑基准、不初始化 Avalonia，Task 7 用它 diff 入库基线 vs 新 run 产物）：
                // --baseline <json> 与 --compare-current <json> 两份 summary 逐图逐指标对比。
                EmitCompare(ReadBaselineArg(baselinePath!), ReadBaselineArg(compareCurrent), tolerance, outFull);
                return 0;
            }

            EnsureAvalonia();

            // Task 3 --render-config：fail-open 载入（缺文件/非法/越界 → 默认+警告，不中断基准）；
            // 警告走 stderr（spec §3.2「不静默」），并写入 markdown 前言（ASCII 安全）。
            RenderOptionsLoadResult render = RenderOptions.Load(renderConfig);
            foreach (string warning in render.Warnings)
                Console.Error.WriteLine("render-config warning: " + Ascii(warning));
            WritePreamble(renderConfig, render);

            BaselineFile runSummary;
            if (corpusDir is not null)
            {
                // 语料模式：逐图独立基准（与 --drawing 多张同语义），产出 manifest + summary JSON。
                // --write-baseline 在语料模式下等价 --summary（同一路径时只写一次）。
                runSummary = RunCorpus(corpusDir, recursive, manifestOut, summaryOut ?? writeBaseline, render.Options);
            }
            else
            {
                runSummary = RunAdhoc(drawings, synth, render.Options);
                if (writeBaseline is not null) WriteBaselineJson(runSummary, writeBaseline);
            }

            if (compare)
            {
                // 运行后对比（非门禁）：表打到 stdout，运行报告本身仍可 --out。
                EmitCompare(ReadBaselineArg(baselinePath!), runSummary, tolerance, null);
            }

            string markdown = Compose();
            if (outFull is not null)
            {
                string? dir = Path.GetDirectoryName(outFull);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outFull, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                Console.WriteLine("markdown: " + Ascii(outFull));
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAILED: " + Ascii(ex.GetType().Name + ": " + ex.Message));
            return 1;
        }
    }

    private static BaselineFile ReadBaselineArg(string path)
    {
        string full = Path.GetFullPath(path);
        return BaselineJson.ReadSummary(File.ReadAllText(full), full);
    }

    /// <summary>
    /// 输出对比报告：markdown 写 --out（缺省打 stdout）+ 控制台 ASCII 汇总行。
    /// 判定结果不影响退出码（非门禁，spec §7.1）——调用方恒按成功继续。
    /// </summary>
    private static void EmitCompare(BaselineFile baseline, BaselineFile current, double tolerance, string? outPath)
    {
        CompareReport report = Compare.BuildReport(baseline, current, tolerance);
        if (outPath is not null)
        {
            string full = outPath;
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(full, report.Markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Console.WriteLine("compare: " + Ascii(full));
        }
        else
        {
            Console.WriteLine(report.Markdown);
        }
        Console.WriteLine(Ascii($"compare: drawings baseline={baseline.Drawings.Count} current={current.Drawings.Count} " +
                                $"tolerance={tolerance:0.###}% {report.SummaryLine}"));
    }

    private static void WriteBaselineJson(BaselineFile summary, string path)
    {
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, JsonSerializer.Serialize(summary, BaselineJson.Options));
        Console.WriteLine("baseline: " + Ascii(full));
    }

    // ---- 模式 ----

    /// <summary>
    /// 语料模式（spec §2/§7）：BuildManifest → 逐图 RunDrawing（返回值，无全局态）→
    /// 相对路径（正斜杠归一）为键、按 manifest 回填 SHA-256 → summary JSON（BaselineFile schema 1）。
    /// 单图失败不中断整体：控制台记 corpus-failed、markdown 表格记 FAILED 行、summary 缺该键。
    /// 返回 run summary（供 --compare/--write-baseline 复用；summaryOut 非空时同时落盘）。
    /// </summary>
    private static BaselineFile RunCorpus(string corpusDir, bool recursive, string? manifestOut, string? summaryOut,
        RenderOptions renderOptions)
    {
        string root = Path.GetFullPath(corpusDir);
        var manifest = Corpus.BuildManifest(root, recursive);
        Console.WriteLine(Ascii($"corpus: root={root} files={manifest.Files.Count} recursive={recursive}"));
        if (manifestOut is not null)
        {
            Corpus.WriteManifest(manifest, manifestOut);
            Console.WriteLine("manifest: " + Ascii(Path.GetFullPath(manifestOut)));
        }
        var summary = new BaselineFile(1, MachineTag(), DateTime.UtcNow,
            RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription, FrameSamples, new());
        foreach (string d in Corpus.Discover(root, recursive))
        {
            string key = Corpus.NormalizeRelativePath(Path.GetRelativePath(root, Path.GetFullPath(d)));
            try
            {
                Metrics m = RunDrawing(d, renderOptions); // RunDrawing 返回 Metrics（无全局 LastMetrics）
                m.Key = key;
                m.Sha256 = manifest.Files.First(e => e.RelativePath == key).Sha256;
                summary.Drawings[key] = m.ToEntry();
            }
            catch (Exception ex)
            {
                // 非门禁：失败逐图记录（run.md + 控制台），不影响其余图与退出码。
                Console.WriteLine(Ascii($"corpus-failed: {key}: {ex.GetType().Name}: {ex.Message}"));
                Rows.Add($"| {Ascii(key)} | FAILED {Ascii(ex.GetType().Name)}: {Ascii(ex.Message)}" +
                         string.Concat(Enumerable.Repeat(" |", 14)));
            }
        }
        Console.WriteLine(Ascii($"corpus: done ok={summary.Drawings.Count} failed={manifest.Files.Count - summary.Drawings.Count}"));
        if (summaryOut is not null) WriteBaselineJson(summary, summaryOut);
        return summary;
    }

    /// <summary>
    /// 非语料运行模式（--drawing/--synth）的逐运行汇总：键取 Metrics.Key（corpus 回填）否则 Name。
    /// 仅 --write-baseline/--compare 需要，语义与 RunCorpus 的 summary 一致。
    /// </summary>
    private static BaselineFile RunAdhoc(IReadOnlyList<string> drawings, string? synth, RenderOptions renderOptions)
    {
        var run = new BaselineFile(1, MachineTag(), DateTime.UtcNow,
            RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription, FrameSamples, new());
        void Add(Metrics m) => run.Drawings[string.IsNullOrEmpty(m.Key) ? m.Name : m.Key] = m.ToEntry();
        if (drawings.Count > 0)
        {
            // 多张真实图逐张独立基准（各自 %TEMP% 副本/侧车，互不影响）。
            foreach (string d in drawings) Add(RunDrawing(Path.GetFullPath(d), renderOptions));
        }
        else if (synth is not null)
        {
            Add(RunSynth(ParseSynth(synth), renderOptions));
        }
        else
        {
            Add(RunSynth(20000, renderOptions));
            Add(RunSynth(80000, renderOptions));
            Add(RunSynth(200000, renderOptions));
        }
        return run;
    }

    private static string MachineTag() =>
        $"{RuntimeInformation.OSDescription}|{Environment.ProcessorCount}cpu|headless-skia-{FrameWidth}x{FrameHeight}";

    /// <summary>
    /// 将既有 summary/manifest JSON 按 camelCase 契约（BaselineJson.Options）+ 正斜杠相对键原地重写，
    /// 用于零基准重跑的 schema 迁移（数值逐字节保留）。顺序固定：读 → 形状探测 → 校验
    /// （BaselineJson.ReadSummary/ReadManifest）→ 才写出；输入非法时抛异常且输出文件保持原样。
    /// </summary>
    internal static void Reserialize(string input, string output)
    {
        string fullIn = Path.GetFullPath(input);
        string fullOut = Path.GetFullPath(output);
        string text = File.ReadAllText(fullIn);

        // 形状探测：含 files/files 数组 → 语料清单；否则按基线 summary 处理（内部自校验）。
        using JsonDocument probe = JsonDocument.Parse(text);
        bool isManifest = probe.RootElement.ValueKind == JsonValueKind.Object
            && (probe.RootElement.TryGetProperty("files", out _)
                || probe.RootElement.TryGetProperty("Files", out _));

        string json = isManifest
            ? JsonSerializer.Serialize(BaselineJson.ReadManifest(text, fullIn), BaselineJson.Options)
            : JsonSerializer.Serialize(BaselineJson.ReadSummary(text, fullIn), BaselineJson.Options);

        // 全部校验通过后才落盘（非法输入 → 上面已抛，输出文件不被触碰）。
        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(fullOut, json);
        Console.WriteLine(Ascii(isManifest
            ? $"reserialize: {fullIn} manifest-files -> {fullOut}"
            : $"reserialize: {fullIn} summary -> {fullOut}"));
    }

    private static Metrics RunDrawing(string source, RenderOptions renderOptions)
    {
        // 源首载在 %TEMP% 同一字节副本上测（标本目录只读：不新增/不删除任何文件）；
        // 二开（working 载 + 侧车信任）也在副本上做，指纹绑定副本路径。
        string tempRoot = Path.Combine(Path.GetTempPath(), "cadagent-perf", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string copy = Path.Combine(tempRoot, Path.GetFileName(source));
        try
        {
            File.Copy(source, copy, overwrite: true);
            return BenchDrawing(source, copy, tempRoot, renderOptions);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    private static Metrics RunSynth(int entityCount, RenderOptions renderOptions)
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-perf", "synth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string dxf = Path.Combine(dir, $"synth-{entityCount}.dxf");
        try
        {
            double writeMs = 0;
            var metrics = new Metrics
            {
                Name = $"synth {entityCount / 1000}k",
                Kind = "synth",
            };
            WriteSynthDxf(dxf, entityCount, ms => writeMs = ms);
            metrics.WriteMs = writeMs;
            metrics.SourceBytes = new FileInfo(dxf).Length;

            DrawingSession session = null!;
            metrics.LoadWorkingMs = Ms(() => session = DrawingSession.Load(dxf));
            metrics.CensusState = "n/a (plain dxf)";
            BenchSession(metrics, session, requireTargets: entityCount >= 200000, renderOptions);
            return metrics;
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>合成 DXF：count 图元，每 5 个 1 个 TextEntity（20%），其余 Line；种子固定。</summary>
    private static void WriteSynthDxf(string path, int count, Action<double> reportWriteMs)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        var rnd = new Random(42);
        for (int i = 0; i < count; i++)
        {
            double x = rnd.NextDouble() * 2000;
            double y = rnd.NextDouble() * 1500;
            if (i % 5 == 0)
            {
                doc.Entities.Add(new TextEntity
                {
                    InsertPoint = (XYZ)new XY(x, y),
                    Height = 2.5,
                    Value = "T" + (i % 1000),
                });
            }
            else
            {
                doc.Entities.Add(new Line
                {
                    StartPoint = (XYZ)new XY(x, y),
                    EndPoint = (XYZ)(new XY(x + rnd.NextDouble() * 40, y + rnd.NextDouble() * 40)),
                });
            }
        }
        var sw = Stopwatch.StartNew();
        using (var fs = File.Create(path)) DxfWriter.Write(fs, doc);
        sw.Stop();
        reportWriteMs(sw.Elapsed.TotalMilliseconds);
    }

    // ---- 真实图：载入/二开语义 ----

    private static Metrics BenchDrawing(string specimenPath, string copy, string projectDir, RenderOptions renderOptions)
    {
        var metrics = new Metrics
        {
            Name = Path.GetFileName(specimenPath),
            Kind = "drawing",
            SourceBytes = new FileInfo(copy).Length,
        };

        long lenBefore = new FileInfo(copy).Length;
        DateTime mtimeBefore = File.GetLastWriteTimeUtc(copy);

        // 首载：无 working、无侧车 → DWG 解析 + census + working 物化（真实冷载）。
        UnparsedCensus persisted = UnparsedCensusStore.LoadTrusted(projectDir, copy, out bool verifiedEmpty);
        DrawingSession? first = null;
        UnparsedCensus firstCensus = UnparsedCensus.Empty;
        metrics.LoadSourceMs = Ms(() =>
        {
            first = DrawingSession.Load(copy, persisted, verifiedEmpty);
            firstCensus = first.Unparsed;
        });
        metrics.UnparsedCount = firstCensus.TotalCount;

        // 侧车回写（CLI/View 同口径）后二开：working 载 + 侧车 census（Empty 且已验证 → 不重读源）。
        UnparsedCensusStore.Save(projectDir, copy, firstCensus);
        first = null; // 释放首载文档（内存口径=应用单文档，非两倍）
        UnparsedCensus persisted2 = UnparsedCensusStore.LoadTrusted(projectDir, copy, out bool verifiedEmpty2);
        DrawingSession second = null!;
        metrics.LoadWorkingMs = Ms(() => second = DrawingSession.Load(copy, persisted2, verifiedEmpty2));
        metrics.CensusState = verifiedEmpty2
            ? "verified-empty (trusted, no source reread)"
            : persisted2.TotalCount > 0
                ? $"persisted non-empty ({persisted2.TotalCount})"
                : "none (R9 fallback)";

        metrics.SourceUntouched = new FileInfo(copy).Length == lenBefore
            && File.GetLastWriteTimeUtc(copy) == mtimeBefore;

        // 结构性证明「二开不重读源」：源移走后再载应成功（working + 侧车自足）。
        string held = copy + ".held";
        File.Move(copy, held);
        try
        {
            DrawingSession third = null!;
            metrics.LoadNoSourceMs = Ms(() => third = DrawingSession.Load(copy, persisted2, verifiedEmpty2));
            metrics.NoSourceReread = true;
        }
        catch (Exception ex)
        {
            metrics.NoSourceReread = false;
            Console.WriteLine("no-source reload failed: " + Ascii(ex.Message));
        }
        finally
        {
            File.Move(held, copy);
        }

        BenchSession(metrics, second, requireTargets: true, renderOptions);
        return metrics;
    }

    // ---- 共用指标 ----

    private static void BenchSession(Metrics m, DrawingSession session, bool requireTargets, RenderOptions renderOptions)
    {
        m.TopEntities = session.Doc.Entities.Count;

        IReadOnlyList<RenderItem> items = null!;
        m.BuildMs = Ms(() => items = RenderModelBuilder.Build(session));
        // 索引构建（CanvasViewModel ctor → RenderItemIndex）单列：与 RenderModelBuilder.Build
        // 分开计量（加载后首帧前的一次性成本；MainWindow 构造期在 UI 线程发生，列为信息项）。
        m.IndexBuildMs = Ms(() => _ = new CanvasViewModel(items, renderOptions));
        m.ItemCount = items.Count;
        m.HatchPoints = items.Where(i => i.Kind == RenderKind.Hatch).Sum(i => i.Points.Count);
        m.TextItems = items.Count(i => i.Kind == RenderKind.Text);
        var bounds = RenderModelBuilder.Bounds(items);

        // hash：冷 → 重复（同修订应命中缓存，≈0）→ InvalidateHash 后再算（契约证据）。
        string hashCold = "";
        m.HashColdMs = Ms(() => hashCold = session.ComputeHash());
        string hashRepeat = "";
        m.HashRepeatMs = Ms(() => hashRepeat = session.ComputeHash());
        m.HashEqual = hashCold == hashRepeat;
        if (session is IHashRevision rev)
        {
            m.HashRevision = rev.Revision;
            rev.InvalidateHash();
            m.HashInvalidateMs = Ms(() => _ = session.ComputeHash());
        }

        var provider = new RenderSnapshotProvider(session, renderOptions);
        string sheetId = session.Sheets[0].SheetId; // 幅面注册（懒构建）不计入快照耗时
        byte[] png = null!;
        m.SnapshotMs = Ms(() => png = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight));
        m.SnapshotKb = png.Length / 1024;
        // 信息项：重复快照（字体/几何一次性初始化后）；快照耗时方差较大，取 2 次最小值。
        double warm1 = Ms(() => _ = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight));
        double warm2 = Ms(() => _ = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight));
        m.SnapshotWarmMs = Math.Min(warm1, warm2);

        BenchFrames(m, items, bounds, renderOptions);

        var vm = new CanvasViewModel(items, renderOptions);
        vm.Fit(bounds, FrameWidth, FrameHeight);
        var rnd = new Random(1);
        var hitTotals = new List<double>(FrameSamples);
        int hits = 0;
        for (int iter = 0; iter < FrameSamples; iter++)
        {
            int iterHits = 0;
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < HitIterations; i++)
            {
                double px = bounds.MinX + rnd.NextDouble() * (bounds.MaxX - bounds.MinX);
                double py = bounds.MinY + rnd.NextDouble() * (bounds.MaxY - bounds.MinY);
                if (vm.HitTest(px, py, 5 / vm.Scale) is not null) iterHits++;
            }
            sw.Stop();
            hitTotals.Add(sw.Elapsed.TotalMilliseconds);
            hits = iterHits; // 同一 rnd 流跨轮继续，命中数为参考（非断言）
        }
        m.HitSamples = hitTotals;
        m.HitMedianTotalMs = Median(hitTotals);
        m.HitMedianPerCallMs = m.HitMedianTotalMs / HitIterations;
        m.HitMinTotalMs = hitTotals.Min();
        m.HitMaxTotalMs = hitTotals.Max();
        m.HitCount = hits;

        m.ManagedMb = GC.GetTotalMemory(forceFullCollection: true) / (1024 * 1024);

        Emit(m, requireTargets);
    }

    /// <summary>
    /// 帧计时（同一 DrawingCanvas 置于 headless 窗口内，保证位图缓存路径生效）。
    /// headless 适配：Show/布局泵会先消耗一帧（缓存已烘焙），故画布在宿主窗口已显示后才挂入，
    /// 手动 Measure/Arrange 而不泵消息——计时首帧即「真冷 Refined 全量绘制 + 缓存位图重建」
    /// （冷文字缓存 + RTB 分配，与生产首帧同路径）；随后 PanBy(32,0) 三次再渲染 = 平移 blit
    /// （真实交互路径，配置外扩边距 cache.marginPx（默认 128px）内不重绘；3 次取中位，单次方差见明细）。
    /// 末段为「模拟重建」（spec §8 目标；同一 RebuildCache 例程的模拟触发）：暖缓存已存在时
    /// 强制 Interactive + 缩放令结构失效，下一次渲染走 RebuildCache（全量交互档栅格化 + blit）
    /// ——与上一行 Refined 暖重建同口径，仅质量档不同；生产触发点为交互期越界/编辑点击。
    /// BaseRenderCount 增量可证明确为重建而非 blit。
    /// 帧计时不含 PNG 编码；refined 另列编码耗时（旧基线 frame 含编码）。
    /// </summary>
    private static void BenchFrames(Metrics m, IReadOnlyList<RenderItem> items,
        (double MinX, double MinY, double MaxX, double MaxY) bounds, RenderOptions renderOptions)
    {
        var vm = new CanvasViewModel(items, renderOptions);
        var canvas = new DrawingCanvas(vm, renderOptions);
        var host = new Window
        {
            Width = FrameWidth,
            Height = FrameHeight,
            SystemDecorations = SystemDecorations.None,
            Content = new Panel(),
        };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        host.Content = canvas; // 挂树（TopLevel 非空 → 缓存路径）但不泵消息，首帧留给计时
        canvas.Measure(new Size(FrameWidth, FrameHeight));
        canvas.Arrange(new Rect(0, 0, FrameWidth, FrameHeight));
        vm.Fit(bounds, FrameWidth, FrameHeight);
        try
        {
            using var rtb = new RenderTargetBitmap(new PixelSize(FrameWidth, FrameHeight));
            m.RefinedFrameMs = Ms(() => rtb.Render(canvas));
            // Task 3 注入证据：冷帧基元层 LOD 降级实况（配置注入后应随之变化）。
            m.RefinedBaseTextSkipped = canvas.LastBaseTextSkipped;
            m.RefinedBaseHatchDowngraded = canvas.LastBaseHatchDowngraded;
            // 编码紧随其渲染的同一帧（与旧基线 frame 含编码同口径对比；不受后续平移影响）。
            m.RefinedEncodeMs = Ms(() =>
            {
                using var stream = new MemoryStream();
                rtb.Save(stream);
            });

            int baseBefore = canvas.BaseRenderCount;
            var panSamples = new List<double>(FrameSamples);
            for (int i = 0; i < FrameSamples; i++)
            {
                vm.PanBy(32, 0);
                Dispatcher.UIThread.RunJobs();
                panSamples.Add(Ms(() => rtb.Render(canvas)));
            }
            m.InteractiveFrameSamples = panSamples;
            m.InteractiveFrameMs = Median(panSamples);
            m.InteractiveFrameMinMs = panSamples.Min();
            m.InteractiveFrameMaxMs = panSamples.Max();
            m.PanRenderNote = canvas.LastRenderNote ?? "";
            // 平移未越出配置外扩边距 cache.marginPx（默认 128px）→ 不应触发基元重建（样本有效性证据）。
            m.InteractiveBlitNoRebuild = canvas.BaseRenderCount == baseBefore;

            // 信息项：稳态精绘重建（JIT/Skia 已暖）——对照冷首帧，判断冷帧成本是否含一次性预热。
            vm.ZoomAt(1.0001, FrameWidth / 2.0, FrameHeight / 2.0);
            Dispatcher.UIThread.RunJobs();
            m.RefinedWarmMs = Ms(() => rtb.Render(canvas));

            // 模拟重建（非生产交互触发）：暖缓存已存在；强制 Interactive 并以同幅缩放令缓存结构失效，
            // 每次样本 = 一次完整渲染（RebuildCache[Interactive] + blit）。
            canvas.SetQualityForTests(RenderQuality.Interactive);
            var rebuildSamples = new List<double>(FrameSamples);
            int rebuilds = 0;
            int baseCountBefore = canvas.BaseRenderCount;
            for (int i = 0; i < FrameSamples; i++)
            {
                vm.ZoomAt(1.0001, FrameWidth / 2.0, FrameHeight / 2.0);
                int before = canvas.BaseRenderCount;
                rebuildSamples.Add(Ms(() => rtb.Render(canvas)));
                if (canvas.BaseRenderCount > before) rebuilds++;
            }
            m.InteractiveRebuildSamples = rebuildSamples;
            m.InteractiveRebuildMs = rebuildSamples[0];
            m.InteractiveRebuildMedianMs = Median(rebuildSamples);
            m.InteractiveRebuildMinMs = rebuildSamples.Min();
            m.InteractiveRebuildRebuilt = rebuilds == FrameSamples
                && canvas.BaseRenderCount - baseCountBefore >= FrameSamples;
            m.InteractiveRebuildQuality = canvas.Quality;
            canvas.SetQualityForTests(RenderQuality.Refined); // 复原（不影响后续用例）
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // ---- 输出 ----

    private static void WritePreamble(string? renderConfigPath, RenderOptionsLoadResult render)
    {
        Preamble.Add("# CadAgent 大图性能基线（项3 T7 工具）");
        Preamble.Add("");
        Preamble.Add($"> 运行：{DateTime.Now:yyyy-MM-dd HH:mm:ss} · {RuntimeInformation.FrameworkDescription}" +
                     $" · {RuntimeInformation.OSDescription} · CPU={Environment.ProcessorCount} · headless Skia（软件渲染）");
        // Task 3：渲染配置注入披露（路径 + 告警逐条；无 --render-config 时为内置默认）。
        Preamble.Add($"> 渲染配置：{(renderConfigPath is null ? "内置默认（未指定 --render-config）"
            : $"--render-config {renderConfigPath} · 告警 {render.Warnings.Count} 项")}");
        foreach (string warning in render.Warnings)
            Preamble.Add("> 渲染配置告警: " + Ascii(warning));
        Preamble.Add($"> 阈值（不 hard fail）：交互帧与模拟重建 <{InteractiveTargetMs:0}ms、命中 <{HitTargetMs:0}ms/次、" +
                     $"Refined 帧/快照 <{RefinedTargetMs:0}ms；合成仅 200k 计入交互/命中目标（spec §7）。");
        Preamble.Add($"> 帧：{FrameWidth}×{FrameHeight} headless 窗口内同一 DrawingCanvas；Refined=真冷首帧（Refined 全量+缓存位图重建，不含 PNG 编码），" +
                     $"平移交互=PanBy(32,0) 后 blit 复用缓存（{FrameSamples} 次取中位）。");
        Preamble.Add("> 模拟重建=暖缓存后切质量档 Interactive + 缩放失效 → 一次全量重建+blit（与生产同一 RebuildCache 例程，" +
                     $"非生产交互期真实触发；生产触发点为交互期越界/编辑点击。spec §8 目标 <50ms），{FrameSamples} 次取中位；" +
                     $"命中同为 {FrameSamples} 次×{HitIterations} 取中位。");
        Preamble.Add("> 快照=RenderPng（渲染 + PNG 编码；编码量级见同行 refined 的 +enc 列）；snapshot warm 为重复 2 次取最小值。" +
                     "load src=源 DWG 首载（%TEMP% 同字节副本，OS 文件缓存已暖，非磁盘冷载）；load working=二开（working+侧车）。");
        Preamble.Add("");
        Preamble.Add("| case | load src | load working | build | index build | hash cold | hash repeat | snapshot | refined frame (+enc) " +
                     "| pan frame med (min-max, n=" + FrameSamples + ") | simulated rebuild med (first/min) " +
                     "| hit x" + HitIterations + " med (count) | per hit | managed | status |");
        Preamble.Add("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
    }

    private static string Compose()
    {
        var sb = new StringBuilder();
        foreach (string line in Preamble) sb.AppendLine(line);
        // 指标表：全部行连续（明细在其后，避免表格被明细打断）。
        foreach (string row in Rows) sb.AppendLine(row);
        sb.AppendLine();
        foreach (string line in Details) sb.AppendLine(line);
        return sb.ToString();
    }

    private static void Emit(Metrics m, bool requireTargets)
    {
        m.Targets = requireTargets;
        string status = Status(m);
        Rows.Add($"| {m.Name} | {Num(m.LoadSourceMs)} | {Num(m.LoadWorkingMs)} | " +
                 $"{m.BuildMs:0}ms -> {m.ItemCount} items | {m.IndexBuildMs:0}ms | " +
                 $"{m.HashColdMs:0.#}ms | {m.HashRepeatMs:0.###}ms | " +
                 $"{m.SnapshotMs:0}ms ({m.SnapshotKb}KB, warm min2 {m.SnapshotWarmMs:0}ms) | " +
                 $"{m.RefinedFrameMs:0.#}ms (+{m.RefinedEncodeMs:0.#}ms enc, warm {m.RefinedWarmMs:0.#}ms) | " +
                 $"{m.InteractiveFrameMs:0.##}ms ({m.InteractiveFrameMinMs:0.##}-{m.InteractiveFrameMaxMs:0.##}) | " +
                 $"{m.InteractiveRebuildMedianMs:0.#}ms ({m.InteractiveRebuildMs:0.#}/{m.InteractiveRebuildMinMs:0.#}) | " +
                 $"{m.HitMedianTotalMs:0}ms ({m.HitCount}) | " +
                 $"{m.HitMedianPerCallMs:0.###}ms | {m.ManagedMb}MB | {status} |");

        // 明细：表后输出（每案一段，前置空行，列表不与表格相邻）。
        Details.Add("");
        Details.Add($"- {m.Name}: build={m.BuildMs:0}ms indexBuild={m.IndexBuildMs:0}ms " +
                    $"entities={m.TopEntities} items={m.ItemCount} text={m.TextItems} " +
                    $"hatchPts={m.HatchPoints} census={m.CensusState} unparsed={m.UnparsedCount} " +
                    $"hashEqual={m.HashEqual}");
        if (m.Kind == "drawing")
        {
            Details.Add($"- {m.Name}: sourceUntouched={m.SourceUntouched} noSourceReread={m.NoSourceReread} " +
                        $"loadNoSource={Num(m.LoadNoSourceMs)} size={m.SourceBytes / (1024 * 1024)}MB");
        }
        else
        {
            Details.Add($"- {m.Name}: dxfWrite={m.WriteMs:0}ms size={m.SourceBytes / 1024}KB");
        }
        Details.Add($"- {m.Name}: hashRevision={m.HashRevision} hashInvalidate={Num(m.HashInvalidateMs)} " +
                    $"refinedWarm={m.RefinedWarmMs:0.#}ms snapshotWarm(min2)={m.SnapshotWarmMs:0}ms");
        Details.Add($"- {m.Name}: panSamples=[{string.Join(", ", m.InteractiveFrameSamples.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture)))}]ms " +
                    $"blitWithoutRebuild={m.InteractiveBlitNoRebuild}; " +
                    $"interactiveRebuildSamples=[{string.Join(", ", m.InteractiveRebuildSamples.Select(v => v.ToString("0.#", CultureInfo.InvariantCulture)))}]ms " +
                    $"rebuilt={m.InteractiveRebuildRebuilt} quality={m.InteractiveRebuildQuality}");
        Details.Add($"- {m.Name}: hitSamples=[{string.Join(", ", m.HitSamples.Select(v => v.ToString("0", CultureInfo.InvariantCulture)))}]ms " +
                    $"perHit median={m.HitMedianPerCallMs:0.###}ms");
        // Task 3：渲染配置注入的可见证据面（LOD 降级计数 + 状态注记；ASCII 安全）。
        Details.Add($"- {m.Name}: renderCounters refinedTextSkipped={m.RefinedBaseTextSkipped} " +
                    $"refinedHatchDowngraded={m.RefinedBaseHatchDowngraded} panNote={Ascii(m.PanRenderNote)}");

        Console.WriteLine(Ascii($"[{m.Name}] loadSrc={Num(m.LoadSourceMs)} loadWorking={Num(m.LoadWorkingMs)} " +
                                $"build={m.BuildMs:0}ms index={m.IndexBuildMs:0}ms items={m.ItemCount} hashCold={m.HashColdMs:0.#}ms " +
                                $"hashRepeat={m.HashRepeatMs:0.###}ms snapshot={m.SnapshotMs:0}ms(warm {m.SnapshotWarmMs:0}) " +
                                $"refined={m.RefinedFrameMs:0.#}ms(+{m.RefinedEncodeMs:0.#}) " +
                                $"panMed={m.InteractiveFrameMs:0.##}ms rebuildMed={m.InteractiveRebuildMedianMs:0.#}ms " +
                                $"hitMed={m.HitMedianTotalMs:0}ms per={m.HitMedianPerCallMs:0.###}ms mem={m.ManagedMb}MB " +
                                $"census={m.CensusState} untouched={m.SourceUntouched} noReread={m.NoSourceReread} " +
                                $"status={status}"));
    }

    private static string Status(Metrics m)
    {
        var parts = new List<string>();
        bool frameOk = m.InteractiveFrameMs < InteractiveTargetMs;
        bool rebuildOk = m.InteractiveRebuildMedianMs < InteractiveTargetMs;
        bool hitOk = m.HitMedianPerCallMs < HitTargetMs;
        bool refinedOk = m.RefinedFrameMs < RefinedTargetMs;
        bool snapOk = m.SnapshotMs < SnapshotTargetMs;
        string info = $"INFO (frame {(frameOk ? "PASS" : "TARGET")}, rebuild {(rebuildOk ? "PASS" : "TARGET")}, " +
                      $"hit {(hitOk ? "PASS" : "TARGET")}, refined {(refinedOk ? "PASS" : "TARGET")}, " +
                      $"snapshot {(snapOk ? "PASS" : "TARGET")})";
        if (!m.Targets)
        {
            parts.Add(info);
            return string.Join("; ", parts);
        }
        // 真实图：全部目标（含二开语义/哈希）。合成：spec §7 只要求交互帧 + 命中（重建为 §8 交互语义，并列 INFO）。
        parts.Add(frameOk ? "frame PASS" : "frame TARGET");
        parts.Add(hitOk ? "hit PASS" : "hit TARGET");
        if (m.Kind == "drawing")
        {
            parts.Add(rebuildOk ? "rebuild PASS" : "rebuild TARGET");
            parts.Add(refinedOk ? "refined PASS" : "refined TARGET");
            parts.Add(snapOk ? "snapshot PASS" : "snapshot TARGET");
            parts.Add(m.HashRepeatMs < 1 ? "hash PASS" : "hash TARGET");
            parts.Add(m.SourceUntouched == true ? "srcUntouched PASS" : "srcUntouched TARGET");
            parts.Add(m.NoSourceReread == true ? "noReread PASS" : "noReread TARGET");
            parts.Add(m.InteractiveRebuildRebuilt ? "rebuildVerified PASS" : "rebuildVerified TARGET");
        }
        else
        {
            parts.Add(info);
        }
        return string.Join("; ", parts);
    }

    // ---- 基础设施 ----

    private static string Num(double ms) => ms < 0 ? "n/a" : $"{ms:0}ms";

    private static double Ms(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double Median(IReadOnlyList<double> values)
    {
        double[] sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }

    /// <summary>
    /// 严格参数解析：未知参数、缺值（末位或后随另一 --flag）、重复模式参数均报错
    /// （ASCII 文案，调用方打印到 stderr 并以非 0 退出）。
    /// 互斥规则：--reserialize 与一切其它模式互斥；--corpus 与 --drawing/--synth 互斥；
    /// 对比模式 = --compare（须配 --baseline，current 来自运行结果或 --compare-current）
    /// 或 --compare-current &lt;json&gt;（纯 JSON 对比，须配 --baseline，不跑任何基准）；
    /// --tolerance 仅对比模式有效（默认 20，范围 0–1000）；
    /// --write-baseline 与对比模式互斥（写出本次运行 summary 后正常收尾）；
    /// --render-config 仅基准运行模式有效（Task 3 阈值注入；纯 JSON 对比不跑基准 → 拒绝）。
    /// </summary>
    private static bool TryParseArgs(string[] args, out string? outPath, out IReadOnlyList<string> drawings,
        out string? synth, out string? corpusDir, out bool recursive, out string? manifestOut,
        out string? summaryOut, out string? reserializeIn, out string? reserializeOut,
        out string? baselinePath, out bool compare, out string? compareCurrent,
        out double tolerance, out string? writeBaseline, out string? renderConfig, out string? error)
    {
        outPath = null;
        synth = null;
        corpusDir = null;
        manifestOut = null;
        summaryOut = null;
        reserializeIn = null;
        reserializeOut = null;
        baselinePath = null;
        compare = false;
        compareCurrent = null;
        tolerance = 20;
        bool toleranceSet = false;
        writeBaseline = null;
        renderConfig = null;
        recursive = true;
        error = null;
        bool noRecursive = false;
        var list = new List<string>();
        drawings = list;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--no-recursive")
            {
                noRecursive = true;
                continue;
            }
            if (arg == "--compare")
            {
                if (compare) { error = "duplicate --compare"; return false; }
                compare = true;
                continue;
            }
            if (arg == "--reserialize")
            {
                if (reserializeIn is not null) { error = "duplicate --reserialize"; return false; }
                if (i + 2 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                    || args[i + 2].StartsWith("--", StringComparison.Ordinal))
                {
                    error = "missing value for --reserialize (expects <in.json> <out.json>)";
                    return false;
                }
                reserializeIn = args[++i];
                reserializeOut = args[++i];
                continue;
            }
            if (arg is not ("--out" or "--synth" or "--drawing" or "--corpus" or "--manifest-out" or "--summary"
                    or "--baseline" or "--compare-current" or "--tolerance" or "--write-baseline" or "--render-config"))
            {
                error = Ascii($"unknown argument '{arg}'");
                return false;
            }
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"missing value for {arg}";
                return false;
            }
            string value = args[++i];
            switch (arg)
            {
                case "--out":
                    if (outPath is not null) { error = "duplicate --out"; return false; }
                    outPath = value;
                    break;
                case "--synth":
                    if (synth is not null) { error = "duplicate --synth"; return false; }
                    synth = value;
                    break;
                case "--corpus":
                    if (corpusDir is not null) { error = "duplicate --corpus"; return false; }
                    corpusDir = value;
                    break;
                case "--manifest-out":
                    if (manifestOut is not null) { error = "duplicate --manifest-out"; return false; }
                    manifestOut = value;
                    break;
                case "--summary":
                    if (summaryOut is not null) { error = "duplicate --summary"; return false; }
                    summaryOut = value;
                    break;
                case "--baseline":
                    if (baselinePath is not null) { error = "duplicate --baseline"; return false; }
                    baselinePath = value;
                    break;
                case "--compare-current":
                    if (compareCurrent is not null) { error = "duplicate --compare-current"; return false; }
                    compareCurrent = value;
                    break;
                case "--tolerance":
                    if (toleranceSet) { error = "duplicate --tolerance"; return false; }
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out tolerance)
                        || !double.IsFinite(tolerance) || tolerance < 0 || tolerance > 1000)
                    {
                        error = Ascii($"invalid --tolerance '{value}' (expect number within 0..1000)");
                        tolerance = 20;
                        return false;
                    }
                    toleranceSet = true;
                    break;
                case "--write-baseline":
                    if (writeBaseline is not null) { error = "duplicate --write-baseline"; return false; }
                    writeBaseline = value;
                    break;
                case "--render-config":
                    if (renderConfig is not null) { error = "duplicate --render-config"; return false; }
                    renderConfig = value;
                    break;
                default:
                    list.Add(value);
                    break;
            }
        }
        bool compareMode = compare || compareCurrent is not null;
        bool anyRunMode = corpusDir is not null || list.Count > 0 || synth is not null;
        if (reserializeIn is not null)
        {
            // 纯 schema 迁移模式：与一切基准/输出/对比模式互斥，避免半程副作用。
            if (anyRunMode || outPath is not null || manifestOut is not null || summaryOut is not null
                || noRecursive || compareMode || baselinePath is not null || writeBaseline is not null
                || toleranceSet || renderConfig is not null)
            {
                error = "--reserialize is mutually exclusive with all other modes/outputs";
                return false;
            }
            return true;
        }
        if (baselinePath is not null && !compareMode)
        {
            error = "--baseline requires --compare or --compare-current";
            return false;
        }
        if (compareMode)
        {
            if (baselinePath is null)
            {
                error = "--compare/--compare-current requires --baseline <json>";
                return false;
            }
            if (writeBaseline is not null)
            {
                error = "--write-baseline is mutually exclusive with --compare/--compare-current";
                return false;
            }
            if (compare && compareCurrent is null && !anyRunMode)
            {
                error = "--compare needs a current source: --compare-current <json> or a run mode (--corpus/--drawing/--synth)";
                return false;
            }
            if (compareCurrent is not null && anyRunMode)
            {
                error = "--compare-current performs no benchmark run and is mutually exclusive with --corpus/--drawing/--synth";
                return false;
            }
        }
        if (toleranceSet && !compareMode)
        {
            error = "--tolerance requires --compare or --compare-current";
            return false;
        }
        if (renderConfig is not null && compareCurrent is not null)
        {
            // 纯 JSON 对比路径不跑基准，注入无处生效 → 严格拒绝（与 --tolerance 纯模式外同理）。
            error = "--render-config requires a benchmark run and is not valid with --compare-current (no-run) mode";
            return false;
        }
        if (writeBaseline is not null && !anyRunMode)
        {
            error = "--write-baseline requires a run mode (--corpus/--drawing/--synth)";
            return false;
        }
        if (corpusDir is null)
        {
            if (noRecursive) { error = "--no-recursive requires --corpus"; return false; }
            if (manifestOut is not null) { error = "--manifest-out requires --corpus"; return false; }
            if (summaryOut is not null) { error = "--summary requires --corpus"; return false; }
        }
        else
        {
            recursive = !noRecursive;
            if (list.Count > 0 || synth is not null)
            {
                error = "--corpus is mutually exclusive with --drawing/--synth";
                return false;
            }
            if (writeBaseline is not null && summaryOut is not null
                && !string.Equals(Path.GetFullPath(writeBaseline), Path.GetFullPath(summaryOut), StringComparison.OrdinalIgnoreCase))
            {
                error = "--write-baseline duplicates --summary in --corpus mode (use one path)";
                return false;
            }
        }
        return true;
    }

    private static int ParseSynth(string raw)
    {
        string v = raw.Trim().ToLowerInvariant();
        int factor = v.EndsWith('k') ? 1000 : 1;
        if (v.EndsWith('k')) v = v[..^1];
        if (!int.TryParse(v, out int n) || n <= 0) throw new ArgumentException($"invalid --synth: {raw} (e.g. 20k/80k/200k)");
        return n * factor;
    }

    private static bool _platformReady;

    /// <summary>
    /// headless 平台一次初始化（UseHeadlessDrawing=false + Skia）：真实 Skia 帧，
    /// 与 View.Tests/HeadlessTestApp、RenderSnapshotProvider 生产 headless 入口同模式。
    /// </summary>
    private static void EnsureAvalonia()
    {
        if (_platformReady) return;
        AppBuilder.Configure<PerfApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia()
            .SetupWithoutStarting();
        _platformReady = true;
    }

    private sealed class PerfApp : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
    }

    /// <summary>控制台 ASCII 安全（Windows GBK 终端/重定向不因中文图名乱码/抛异常）。</summary>
    private static string Ascii(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text) sb.Append(c <= 0x7E ? c : '?');
        return sb.ToString();
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine("cleanup skipped: " + Ascii(ex.GetType().Name));
        }
    }

}
