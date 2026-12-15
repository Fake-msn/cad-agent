using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
/// （把本次运行 summary 写出为基线 JSON；与对比模式互斥）与
/// <c>--calibrate --corpus &lt;dir&gt; [--out &lt;dir&gt;]</c>（项3泛化 Task4 分布校准，只建议不自动应用：
/// 逐图投影统计（图元级 + 视口级实测分位）+ 缓存级平移复用探测 → suggested-render-options.json +
/// calibration-report.md，两段产物先全量写暂存、备份既有文件后成对移入（中途失败回滚，绝不混搭）；
/// 语料缺失/为空/任一图载入失败 → 非零退出不产出半成品；与 --synth/--drawing/对比/summary 等互斥，
/// 不产生基线指标行）与 <c>--adversarial [--only &lt;name&gt;] [--out &lt;file.md&gt;]</c>（项3泛化 Task5 对抗合成：
/// 10 个最坏形状场景（8 in-memory + deep-blocks/dxf-only 经 %TEMP% DXF→Load→Build 同口径），
/// 逐场景 1 样本记录 index build / refined 冷帧 / pan 帧 / hit×2000 + 正确性断言
/// （索引↔线性 16×16×3 容差全等、无异常逃逸）；断言 FAIL 只标注不中断、不影响退出码，
/// 非零仅限参数/IO 错误；与其它运行模式互斥，不产基线 JSON）。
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
        "[--calibrate [--out <dir>]] " +
        "[--adversarial [--only <name>] [--out <file.md>]] " +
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
                    out double tolerance, out string? writeBaseline, out string? renderConfig,
                    out bool calibrate, out string? argError,
                    out bool adversarial, out string? adversarialOnly))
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

            if (calibrate)
            {
                // Task 4 分布校准（只建议）：独立于基准指标管线（不写 Preamble/Rows、不产 summary），
                // --out 在校准模式下是输出目录而非报告文件；全部校验/跑图成功后才落盘。
                return RunCalibration(corpusDir!, recursive, outPath);
            }

            // --out 目标在校验阶段即确定（目录/非法路径提前失败，不白跑长时间基准）。
            string? outFull = null;
            if (outPath is not null)
            {
                outFull = Path.GetFullPath(outPath);
                if (Directory.Exists(outFull))
                    throw new IOException("--out points to a directory: " + outFull);
            }

            if (adversarial)
            {
                // Task 5 对抗合成：独立模式（不产基线行/summary；断言 FAIL 非门禁，恒 0 退出，
                // 非零仅限参数/IO 错误——参数面已在 TryParseArgs 把关）。
                return RunAdversarial(adversarialOnly, outFull);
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

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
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

    // ---- Task 5：对抗合成（--adversarial，非门禁） ----

    /// <summary>
    /// 对抗合成主体：逐场景 构造→Verify→一行 ASCII（决策6）；断言 FAIL/异常均记录后继续，
    /// 恒 0 退出（非零仅限 --only 未知场景名的参数错误与 --out IO 错误——IO 由外层 catch 给 1）。
    /// DXF 支撑场景（deep-blocks/dxf-only）经 %TEMP% 一次性目录，finally 清理。
    /// </summary>
    private static int RunAdversarial(string? only, string? outFull)
    {
        if (only is not null && !Adversarial.AllCaseNames.Contains(only, StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("error: unknown --only case '" + Ascii(only) +
                                    "' (known: " + string.Join(", ", Adversarial.AllCaseNames) + ")");
            return 2;
        }
        EnsureAvalonia();
        string tempRoot = Path.Combine(Path.GetTempPath(), "cadagent-adversarial", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var verdicts = new List<AdversarialVerdict>();
        try
        {
            Console.WriteLine(Ascii($"adversarial: scope={(only ?? "all")} viewport={Adversarial.FrameWidth}x{Adversarial.FrameHeight} " +
                                    $"samples=1 (slow frames recorded as >10s) hits={Adversarial.HitIterations} probeGrid=16x16 tolPx=[0,2,5]"));
            Console.WriteLine(Ascii("| case | items | index build | refined frame | pan frame | hit/call(2000) | memory | indexMatchesLinear | noException | status |"));
            // Task6 移交④：--only 惰性构造——SelectInMemory 只过滤不物化，
            // 单场景运行不再白建 million-lines 等其余内存场景（惰性由 AdversarialArgsTests 钉断言）。
            var named = new List<(string Name, Func<(AdversarialCase, string?)> Build)>();
            foreach ((string name, Func<IReadOnlyList<RenderItem>> build) in Adversarial.SelectInMemory(only))
                named.Add((name, () => (new AdversarialCase(name, build()), null)));
            named.Add(("deep-blocks", () => Adversarial.BuildDxfCase("deep-blocks", tempRoot)));
            named.Add(("dxf-only", () => Adversarial.BuildDxfCase("dxf-only", tempRoot)));
            foreach ((string name, Func<(AdversarialCase, string?)> build) in named)
            {
                if (only is not null && !string.Equals(name, only, StringComparison.OrdinalIgnoreCase)) continue;
                var sw = Stopwatch.StartNew();
                long peakBefore = Process.GetCurrentProcess().PeakWorkingSet64;
                AdversarialVerdict v;
                try
                {
                    (AdversarialCase c, string? origin) = build();
                    v = Adversarial.Verify(c, origin);
                }
                catch (Exception ex)
                {
                    // 构造/载入失败（OOM、DXF writer 异常…）：标 FAIL 行，继续其余场景，不改退出码。
                    v = new AdversarialVerdict(name, 0, false, false,
                        "build: " + ex.GetType().Name + ": " + ex.Message,
                        double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, 0, "", "case build/load failed");
                }
                sw.Stop();
                // spec §5 输出行「内存」列：本场景窗口内进程峰值工作集增量（MB）。
                double memMB = Math.Max(0, Process.GetCurrentProcess().PeakWorkingSet64 - peakBefore) / 1048576.0;
                v = v with { MemoryPeakMB = memMB };
                verdicts.Add(v);
                Console.WriteLine(Ascii(Adversarial.Row(v) + " elapsed=" + sw.Elapsed.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + "s"));
            }
            int pass = verdicts.Count(x => x.Pass);
            Console.WriteLine(Ascii($"adversarial: cases={verdicts.Count} pass={pass} fail={verdicts.Count - pass} (non-gating)"));
            if (outFull is not null)
            {
                string? dir = Path.GetDirectoryName(outFull);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outFull, Adversarial.ComposeMd(verdicts, Array.Empty<string>()),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                Console.WriteLine("markdown: " + Ascii(outFull));
            }
            return 0;
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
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

    // ---- Task 4：分布校准（--calibrate，只建议不自动应用）----

    /// <summary>校准默认输出目录（spec §4，相对当前工作目录）。</summary>
    internal const string DefaultCalibrationOutDir = "outputs/perf-baseline/generalization";

    /// <summary>
    /// 校准主体：语料发现 → 逐图 <see cref="Calibration.Run"/>（图元级+视口级统计）与
    /// <see cref="ProbePanReuse"/>（缓存级平移复用，spec §4）→ 合并各图建议（四项建议字段取中位数，
    /// 其余保持默认）→ 两段产物经 <see cref="PublishArtifacts"/> 原子落盘（先全量写暂存，
    /// 再备份既有产物→成对移入，任一步失败回滚，--out 永不出现新旧混搭的半成品）。
    /// 任一图失败 → 抛错非零退出，且尚未产生任何输出。硬规则：只建议，applied=false，不改默认值。
    /// </summary>
    private static int RunCalibration(string corpusDir, bool recursive, string? outDirArg)
    {
        string root = Path.GetFullPath(corpusDir);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("corpus directory not found: " + root);
        var files = Corpus.Discover(root, recursive);
        if (files.Count == 0)
            throw new InvalidOperationException("corpus contains no .dwg/.dxf: " + root);
        // 缓存级探测需要画布宿主（DrawingCanvas/RenderTargetBitmap）——headless 平台在校验通过后初始化。
        EnsureAvalonia();
        Console.WriteLine(Ascii($"calibrate: root={root} files={files.Count} recursive={recursive} " +
                                $"viewport={Calibration.ViewportWidth}x{Calibration.ViewportHeight} zooms=fit/2x/8x " +
                                $"probes={Calibration.ProbesPerAxis}x{Calibration.ProbesPerAxis} panSteps=[{string.Join(",", Calibration.PanSteps)}] panFrames={Calibration.PanFrames}"));

        var reports = new List<CalibrationReport>(files.Count);
        var panReports = new List<PanReuseReport>(files.Count);
        foreach (string f in files)
        {
            string key = Corpus.NormalizeRelativePath(Path.GetRelativePath(root, Path.GetFullPath(f)));
            var sw = Stopwatch.StartNew();
            // Drawing 键统一为相对语料根正斜杠路径（与基线 summary 同键口径）。
            CalibrationReport report = Calibration.Run(f, Calibration.DisciplineFromPath(key), RenderOptions.Default)
                with { Drawing = key };
            PanReuseReport pan = ProbePanReuse(f, RenderOptions.Default) with { Drawing = key };
            sw.Stop();
            reports.Add(report);
            panReports.Add(pan);
            Console.WriteLine(Ascii($"calibrate: {key} discipline={report.Discipline} " +
                                    $"hatch@fit p50={Calibration.Num(P50Of(report.AtFit, Calibration.KindHatchArea))} " +
                                    $"panHit=[{string.Join(",", pan.Stats.Select(s => $"{s.StepPx}px:{s.HitRate:P0}"))}] " +
                                    $"elapsed={sw.Elapsed.TotalSeconds:0.#}s"));
        }

        // 合并建议：各图建议的四字段取中位数（逐图已夹取，中位仍落在界内）；其余字段保持内置默认。
        QualityThresholds d = RenderOptions.Default.Quality.Refined;
        int maxPoints = (int)Math.Round(MedianOf(reports.Select(r => (double)r.Suggested.Quality.Refined.HatchMaxPoints)),
            MidpointRounding.AwayFromZero);
        double minArea = MedianOf(reports.Select(r => r.Suggested.Quality.Refined.HatchMinAreaPx2));
        double tiny = MedianOf(reports.Select(r => r.Suggested.Quality.Refined.TinyExtentPx));
        double step = MedianOf(reports.Select(r => r.Suggested.Quality.Refined.SimplifyStepPx));
        RenderOptions suggested = RenderOptions.Default with
        {
            Quality = RenderOptions.Default.Quality with
            {
                Refined = d with
                {
                    HatchMaxPoints = maxPoints,
                    HatchMinAreaPx2 = minArea,
                    TinyExtentPx = tiny,
                    SimplifyStepPx = step,
                },
            },
        };
        var mergedRationale = new List<string>
        {
            $"quality.refined.hatchMaxPoints: median of {reports.Count} per-drawing measured p95({Calibration.KindHatchPoints}) clamp-suggestions -> {maxPoints}, default {d.HatchMaxPoints}",
            $"quality.refined.hatchMinAreaPx2: median of {reports.Count} per-drawing measured p10({Calibration.KindHatchArea}) clamp-suggestions -> {Calibration.Num(minArea)}, default {Calibration.Num(d.HatchMinAreaPx2)}",
            $"quality.refined.tinyExtentPx: median of {reports.Count} per-drawing measured p10({Calibration.KindExtent}) clamp-suggestions -> {Calibration.Num(tiny)}, default {Calibration.Num(d.TinyExtentPx)}",
            $"quality.refined.simplifyStepPx: median of {reports.Count} per-drawing measured p10({Calibration.KindSegmentPx}) clamp-suggestions -> {Calibration.Num(step)}, default {Calibration.Num(d.SimplifyStepPx)}",
            $"pan reuse (cache.marginPx={RenderOptions.Default.Cache.MarginPx:0} default): median hit-rate per step [{string.Join(", ", Calibration.PanSteps.Select((sPx, si) => $"{sPx}px:{MedianOf(panReports.Select(p => p.Stats[si].HitRate)):P0}"))}]",
            "all other fields (index/selection/cache/interaction/text + quality.interactive + text thresholds): keep defaults; SUGGESTION ONLY — not applied (spec §4 hard rule)",
        };

        string markdown = ComposeCalibrationReport(root, reports, panReports, suggested, mergedRationale);
        // NaN 分位（无样本统计）不可入 JSON（BaselineJson.Options 未开命名浮点字面量）→ 置 null。
        static double? Nz(double v) => double.IsFinite(v) ? v : null;
        static object StatRow(CalibrationStat st) => new
        {
            kind = st.Kind, count = st.Count,
            p10 = Nz(st.P10), p50 = Nz(st.P50), p90 = Nz(st.P90), p95 = Nz(st.P95), p99 = Nz(st.P99),
        };
        var payload = new
        {
            SchemaVersion = 1,
            Kind = "calibration-suggestion",
            GeneratedAtUtc = DateTime.UtcNow,
            DrawingCount = reports.Count,
            Applied = false, // 只建议不自动应用（spec §4 硬规则）
            Note = "suggested values only; production/benchmark defaults are unchanged until a human review adopts them via --render-config",
            Viewport = new { Width = Calibration.ViewportWidth, Height = Calibration.ViewportHeight, Zooms = new double[] { 1, 2, 8 }, ProbesPerAxis = Calibration.ProbesPerAxis },
            CacheProbe = new { StepsPx = Calibration.PanSteps, Frames = Calibration.PanFrames, MarginPx = RenderOptions.Default.Cache.MarginPx },
            Suggested = suggested,
            Defaults = RenderOptions.Default,
            Rationale = mergedRationale,
            PerDrawing = reports.Select((r, i) => new
            {
                Drawing = r.Drawing,
                Discipline = r.Discipline,
                Suggested = new
                {
                    r.Suggested.Quality.Refined.HatchMaxPoints,
                    r.Suggested.Quality.Refined.HatchMinAreaPx2,
                    r.Suggested.Quality.Refined.TinyExtentPx,
                    r.Suggested.Quality.Refined.SimplifyStepPx,
                },
                AtFit = r.AtFit.Select(StatRow).ToList(),   // 含实测 p10/p95 与视口级统计行
                PanReuse = panReports[i].Stats, // 缓存级（平移复用/越界重建频率模拟估计）
                Rationale = Calibration.Rationale(r.AtFit, RenderOptions.Default),
            }).ToList(),
        };
        string json = JsonSerializer.Serialize(payload, BaselineJson.Options);

        // 原子落盘（两文件成对移入 + 失败回滚，见 PublishArtifacts）。
        PublishArtifacts(Path.GetFullPath(outDirArg ?? DefaultCalibrationOutDir), new (string, string)[]
        {
            ("suggested-render-options.json", json),
            ("calibration-report.md", markdown),
        });
        Console.WriteLine(Ascii($"calibrate: suggested hatchMaxPoints={maxPoints} hatchMinAreaPx2={Calibration.Num(minArea)} " +
                                $"tinyExtentPx={Calibration.Num(tiny)} simplifyStepPx={Calibration.Num(step)} " +
                                $"(defaults {d.HatchMaxPoints}/{Calibration.Num(d.HatchMinAreaPx2)}/{Calibration.Num(d.TinyExtentPx)}/{Calibration.Num(d.SimplifyStepPx)}; NOT applied)"));
        Console.WriteLine("calibrate: wrote " + Ascii(Path.Combine(Path.GetFullPath(outDirArg ?? DefaultCalibrationOutDir), "suggested-render-options.json")));
        Console.WriteLine("calibrate: wrote " + Ascii(Path.Combine(Path.GetFullPath(outDirArg ?? DefaultCalibrationOutDir), "calibration-report.md")));
        return 0;
    }

    /// <summary>
    /// 校准产物原子落盘（评审点3）：两段内容先全部写入 outDir 内暂存目录 → 既有产物整体移入暂存
    /// 作备份 → 新文件成对移入。任一步失败：把备份移回/删除已移入的新文件（旧产物逐字节还原）后原样抛出。
    /// <paramref name="faultHook"/> 为测试注入点（每阶段回调，可抛异常模拟中途失败）：
    /// "staged:&lt;name&gt;"（暂存写完后）与 "moved:&lt;name&gt;"（单个最终移入后）。
    /// </summary>
    internal static void PublishArtifacts(string outFull, IReadOnlyList<(string Name, string Content)> artifacts,
        Action<string>? faultHook = null)
    {
        Directory.CreateDirectory(outFull);
        string staging = Path.Combine(outFull, ".staging-calib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        // 回滚依据：记录每个既有产物是否被移作备份。
        var originals = new List<(string Name, bool HadOld)>();
        try
        {
            // 阶段1：全部内容写暂存——失败时 outDir 从未被触碰。
            foreach ((string name, string content) in artifacts)
            {
                File.WriteAllText(Path.Combine(staging, name), content, encoding);
                faultHook?.Invoke("staged:" + name);
            }
            // 阶段2/3：既有产物移入暂存备份（同目录 rename）→ 新文件成对移入。
            // 任一失败 → rollback 把备份放回/删除新移入，两产物要么全旧、要么全新。
            foreach ((string name, _) in artifacts)
            {
                string target = Path.Combine(outFull, name);
                bool hadOld = File.Exists(target);
                if (hadOld) File.Move(target, Path.Combine(staging, name + ".bak"));
                originals.Add((name, hadOld));
                File.Move(Path.Combine(staging, name), target);
                faultHook?.Invoke("moved:" + name);
            }
        }
        catch
        {
            RollbackArtifacts(outFull, staging, originals);
            throw;
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    /// <summary>回滚（尽力而为，逐项吞掉 IO 噪声）：有备份的放回，无备份的删除已移入新文件。</summary>
    private static void RollbackArtifacts(string outFull, string staging, List<(string Name, bool HadOld)> originals)
    {
        foreach ((string name, bool hadOld) in originals)
        {
            try
            {
                string target = Path.Combine(outFull, name);
                if (hadOld)
                    File.Move(Path.Combine(staging, name + ".bak"), target, overwrite: true);
                else if (File.Exists(target))
                    File.Delete(target);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// 缓存级探测（spec §4）：同一 DrawingCanvas 宿主内暖缓存后对步长 32/64/128px 各平移
    /// <see cref="Calibration.PanFrames"/> 帧，以 <c>BaseRenderCount</c> 增量判定「基元重建」vs
    /// 「缓存 blit 复用」：增量=0 → 该帧纯复用；每步长命中率 = 1 − 重建数/帧数。
    /// 源同样走 %TEMP% 副本（语料零写入），finally 清理。
    /// </summary>
    private static PanReuseReport ProbePanReuse(string drawingPath, RenderOptions options)
    {
        string source = Path.GetFullPath(drawingPath);
        string tempRoot = Path.Combine(Path.GetTempPath(), "cadagent-calib-cache", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string copy = Path.Combine(tempRoot, Path.GetFileName(source));
        try
        {
            File.Copy(source, copy, overwrite: true);
            DrawingSession session = DrawingSession.Load(copy);
            IReadOnlyList<RenderItem> items = RenderModelBuilder.Build(session);
            var vm = new CanvasViewModel(items, options);
            var canvas = new DrawingCanvas(vm, options);
            var host = new Window
            {
                Width = FrameWidth,
                Height = FrameHeight,
                SystemDecorations = SystemDecorations.None,
                Content = new Panel(),
            };
            host.Show();
            Dispatcher.UIThread.RunJobs();
            host.Content = canvas; // 挂树（TopLevel 非空 → 缓存路径），与 BenchFrames 同法
            canvas.Measure(new Size(FrameWidth, FrameHeight));
            canvas.Arrange(new Rect(0, 0, FrameWidth, FrameHeight));
            vm.Fit(RenderModelBuilder.Bounds(items), FrameWidth, FrameHeight);
            var stats = new List<PanReuseStat>();
            try
            {
                using var rtb = new RenderTargetBitmap(new PixelSize(FrameWidth, FrameHeight));
                rtb.Render(canvas); // 冷帧烘焙缓存（不计样本）
                foreach (int stepPx in Calibration.PanSteps)
                {
                    int before = canvas.BaseRenderCount;
                    for (int i = 0; i < Calibration.PanFrames; i++)
                    {
                        vm.PanBy(stepPx, 0);
                        Dispatcher.UIThread.RunJobs();
                        rtb.Render(canvas);
                    }
                    int rebuilds = canvas.BaseRenderCount - before;
                    int blits = Calibration.PanFrames - rebuilds;
                    stats.Add(new PanReuseStat(stepPx, Calibration.PanFrames, Math.Max(0, blits), rebuilds,
                        Math.Clamp(blits / (double)Calibration.PanFrames, 0, 1)));
                }
            }
            finally
            {
                host.Close();
                Dispatcher.UIThread.RunJobs();
            }
            return new PanReuseReport(Path.GetFileName(source), options.Cache.MarginPx, stats);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    private static string ComposeCalibrationReport(
        string corpusRoot, IReadOnlyList<CalibrationReport> reports, IReadOnlyList<PanReuseReport> pans,
        RenderOptions suggested, IReadOnlyList<string> mergedRationale)
    {
        QualityThresholds d = RenderOptions.Default.Quality.Refined;
        QualityThresholds s = suggested.Quality.Refined;
        var sb = new StringBuilder();
        sb.AppendLine("# 项3 泛化 Task 4：阈值分布校准报告（只建议，不自动应用）");
        sb.AppendLine("");
        sb.AppendLine($"> 生成：{DateTime.Now:yyyy-MM-dd HH:mm:ss} · 语料根 {corpusRoot} · 图数 {reports.Count} · " +
                      $"视口 {Calibration.ViewportWidth}×{Calibration.ViewportHeight}（fit/2×/8×，仅分布口径）");
        sb.AppendLine("> 硬规则（spec §4）：本报告与 suggested-render-options.json 仅为建议；" +
                      "默认值不受本工具影响，采纳需人工评审并经 --render-config 注入。");
        sb.AppendLine("> 分位口径：p10/p50/p90/p95/p99 全部为<b>原始样本数组实测</b>（排序后线性插值）；" +
                      $"rationale 标注 interpolated 者才是锚点回退（正常语料运行不会出现）。" +
                      $"选中候选为 {Calibration.ProbesPerAxis}×{Calibration.ProbesPerAxis} 网格探针按画布命中同口径" +
                      "（bbox 扩 pickTolerancePx 的索引候选集，未跑精确 Hits 过滤）的近似分布。");
        sb.AppendLine("");
        sb.AppendLine("## 建议 vs 默认（合并 = 各图建议中位数）");
        sb.AppendLine("");
        sb.AppendLine("| 字段 | 默认 | 建议 | 变化 |");
        sb.AppendLine("|---|---|---|---|");
        DiffRow(sb, "quality.refined.hatchMaxPoints", Calibration.Num(d.HatchMaxPoints), Calibration.Num(s.HatchMaxPoints));
        DiffRow(sb, "quality.refined.hatchMinAreaPx2", Calibration.Num(d.HatchMinAreaPx2), Calibration.Num(s.HatchMinAreaPx2));
        DiffRow(sb, "quality.refined.tinyExtentPx", Calibration.Num(d.TinyExtentPx), Calibration.Num(s.TinyExtentPx));
        DiffRow(sb, "quality.refined.simplifyStepPx", Calibration.Num(d.SimplifyStepPx), Calibration.Num(s.SimplifyStepPx));
        sb.AppendLine("");
        sb.AppendLine("其余字段（index / selection / cache / interaction / text / quality.interactive 全部、" +
                      "refined 的 textSkipBelowPx 与 textSimplifyBelowPx）：保持默认。");
        sb.AppendLine("");
        sb.AppendLine("理由：");
        foreach (string line in mergedRationale) sb.AppendLine($"- {line}");
        sb.AppendLine("");
        sb.AppendLine("## 视口级统计（spec §4；单值行=该档视口实测，Sel 三行=每探针样本分布）");
        sb.AppendLine("");
        sb.AppendLine("| drawing | zoom | visibleItems | hatchPts(视口内) | textItems | sel候选 p50/p90/p99 | sel点数 p50/p90/p99 | sel面积px² p50/p90/p99 |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (CalibrationReport r in reports)
            foreach ((string zoom, IReadOnlyList<CalibrationStat> stats) in new (string, IReadOnlyList<CalibrationStat>)[]
                     { ("fit", r.AtFit), ("2x", r.AtZoom2), ("8x", r.AtZoom8) })
                sb.AppendLine($"| {r.Drawing} | {zoom} | {ScalarOf(stats, Calibration.KindVisibleItems)} | " +
                              $"{ScalarOf(stats, Calibration.KindVpHatchPoints)} | {ScalarOf(stats, Calibration.KindVpTextItems)} | " +
                              $"{SelTriple(stats, Calibration.KindSelCandidates)} | {SelTriple(stats, Calibration.KindSelPoints)} | " +
                              $"{SelTriple(stats, Calibration.KindSelAreaPx2)} |");
        sb.AppendLine("");
        sb.AppendLine("## 缓存级：平移复用率（spec §4；BaseRenderCount seam，命中率=1−重建/帧；重建计数即越界重建频率模拟估计）");
        sb.AppendLine("");
        sb.AppendLine("| drawing | marginPx | " + string.Join(" | ", Calibration.PanSteps.Select(x => $"{x}px blits/frames")) + " | " +
                      string.Join(" | ", Calibration.PanSteps.Select(x => $"{x}px 命中率")) + " |");
        sb.AppendLine("|---|---|" + string.Concat(Enumerable.Repeat("---|", 2 * Calibration.PanSteps.Length)));
        foreach (PanReuseReport p in pans)
            sb.AppendLine($"| {p.Drawing} | {Calibration.Num(p.MarginPx)} | " +
                          string.Join(" | ", p.Stats.Select(x => $"{x.Blits}/{x.Frames}")) + " | " +
                          string.Join(" | ", p.Stats.Select(x => x.HitRate.ToString("P0", CultureInfo.InvariantCulture))) + " |");
        sb.AppendLine("");
        sb.AppendLine("## 每图分布（实测 p10 / p50 / p90 / p95 / p99；zoom=fit/2x/8x）");
        foreach (CalibrationReport r in reports)
        {
            sb.AppendLine("");
            sb.AppendLine($"### {r.Drawing}（discipline={r.Discipline}）");
            sb.AppendLine("");
            sb.AppendLine("| stat | zoom | count | p10 | p50 | p90 | p95 | p99 |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            AppendStatRows(sb, "fit", r.AtFit);
            AppendStatRows(sb, "2x", r.AtZoom2);
            AppendStatRows(sb, "8x", r.AtZoom8);
            sb.AppendLine("");
            sb.AppendLine($"本图建议：hatchMaxPoints={r.Suggested.Quality.Refined.HatchMaxPoints} " +
                          $"hatchMinAreaPx2={Calibration.Num(r.Suggested.Quality.Refined.HatchMinAreaPx2)} " +
                          $"tinyExtentPx={Calibration.Num(r.Suggested.Quality.Refined.TinyExtentPx)} " +
                          $"simplifyStepPx={Calibration.Num(r.Suggested.Quality.Refined.SimplifyStepPx)}（默认 " +
                          $"{d.HatchMaxPoints}/{Calibration.Num(d.HatchMinAreaPx2)}/{Calibration.Num(d.TinyExtentPx)}/{Calibration.Num(d.SimplifyStepPx)}）");
            foreach (string line in Calibration.Rationale(r.AtFit, RenderOptions.Default))
                sb.AppendLine($"- {line}");
        }
        return sb.ToString();
    }

    private static void DiffRow(StringBuilder sb, string field, string def, string sugg) =>
        sb.AppendLine($"| {field} | {def} | {sugg} | {(def == sugg ? "维持默认" : "建议调整（需评审）")} |");

    private static void AppendStatRows(StringBuilder sb, string zoom, IReadOnlyList<CalibrationStat> stats)
    {
        foreach (CalibrationStat st in stats)
            sb.AppendLine($"| {st.Kind} | {zoom} | {st.Count} | {Calibration.Num(st.P10)} | {Calibration.Num(st.P50)} | " +
                          $"{Calibration.Num(st.P90)} | {Calibration.Num(st.P95)} | {Calibration.Num(st.P99)} |");
    }

    /// <summary>视口级单值统计行的取值（缺行/无样本 → "-"）。</summary>
    private static string ScalarOf(IReadOnlyList<CalibrationStat> stats, string kind)
    {
        CalibrationStat? st = stats.FirstOrDefault(s => s.Kind == kind);
        return st is null || st.Count == 0 || double.IsNaN(st.P50) ? "-" : Calibration.Num(st.P50);
    }

    /// <summary>视口级探针分布行的 p50/p90/p99 三连（无样本 → "-"）。</summary>
    private static string SelTriple(IReadOnlyList<CalibrationStat> stats, string kind)
    {
        CalibrationStat? st = stats.FirstOrDefault(s => s.Kind == kind);
        return st is null || st.Count == 0 || double.IsNaN(st.P50)
            ? "-"
            : $"{Calibration.Num(st.P50)}/{Calibration.Num(st.P90)}/{Calibration.Num(st.P99)}";
    }

    /// <summary>概要控制台打印：指定 kind 的实测 P50（缺统计 → NaN）。</summary>
    private static double P50Of(IReadOnlyList<CalibrationStat> stats, string kind)
    {
        CalibrationStat? st = stats.FirstOrDefault(s => s.Kind == kind);
        return st is null || st.Count == 0 ? double.NaN : st.P50;
    }

    private static double MedianOf(IEnumerable<double> values)
    {
        var list = values.ToList();
        list.Sort();
        return list.Count == 0 ? double.NaN : list[list.Count / 2];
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
            string sha256 = Sha256Of(copy); // 绑定实际载入的字节副本，而非基准结束后可能变化的源文件
            Metrics metrics = BenchDrawing(source, copy, tempRoot, renderOptions);
            metrics.Sha256 = sha256;
            return metrics;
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
            metrics.Sha256 = Sha256Of(dxf);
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
        m.SnapshotMs = Ms(() => png = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight, out _));
        m.SnapshotColdMs = m.SnapshotMs;
        m.SnapshotKb = png.Length / 1024;
        // 信息项：重复快照（字体/几何一次性初始化后）；快照耗时方差较大，取 2 次最小值。
        RenderSnapshotProvider.SnapshotTimings? t1 = null, t2 = null;
        double warm1 = Ms(() => _ = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight, out t1));
        double warm2 = Ms(() => _ = provider.RenderPng(sheetId, bounds, FrameWidth, FrameHeight, out t2));
        m.SnapshotWarmMs = Math.Min(warm1, warm2);
        RenderSnapshotProvider.SnapshotTimings warm = warm1 <= warm2 ? t1! : t2!; // 分段取自总时最小的那次暖调用（与 SnapshotWarmMs 同源）
        m.SnapshotCropMs = warm.CropMs;
        m.SnapshotDrawMs = warm.DrawMs;
        m.SnapshotEncodeMs = warm.EncodeMs;
        // 展开图元数＝ItemCount（FlatItem 已展开 Insert/Dimension）；块展开最大深度取 Insert 链长
        //（聚合提取为 RenderItemMetrics.ComputeMaxInsertDepth，合成已知图直钉见 SnapshotSegmentTests）。
        m.MaxInsertDepth = RenderItemMetrics.ComputeMaxInsertDepth(items);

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

    internal static string Status(Metrics m)
    {
        var parts = new List<string>();
        bool frameOk = m.InteractiveFrameMs < InteractiveTargetMs;
        double rebuildMs = m.InteractiveRebuildMedianMs;
        bool hitOk = m.HitMedianPerCallMs < HitTargetMs;
        bool refinedOk = m.RefinedFrameMs < RefinedTargetMs;
        bool snapOk = m.SnapshotWarmMs < SnapshotTargetMs;
        string info = $"INFO (frame {(frameOk ? "PASS" : "TARGET")}, rebuild {rebuildMs:0.#}ms(record-only), " +
                      $"hit {(hitOk ? "PASS" : "TARGET")}, refined {(refinedOk ? "PASS" : "TARGET")}, " +
                      $"snapshot {(snapOk ? "PASS" : "TARGET")})";
        if (!m.Targets)
        {
            parts.Add(info);
            return string.Join("; ", parts);
        }
        // 真实图：帧/命中/refined/暖快照判目标；模拟重建与哈希重复仅记录（spec §2.2/§7）。
        parts.Add(frameOk ? "frame PASS" : "frame TARGET");
        parts.Add(hitOk ? "hit PASS" : "hit TARGET");
        if (m.Kind == "drawing")
        {
            parts.Add($"rebuild INFO {rebuildMs:0.#}ms");
            parts.Add(refinedOk ? "refined PASS" : "refined TARGET");
            parts.Add(snapOk ? "snapshot PASS" : "snapshot TARGET");
            parts.Add($"hashRepeat INFO {m.HashRepeatMs:0.###}ms");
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
    /// --calibrate（Task4 分布校准）要求 --corpus，且与 --drawing/--synth/--baseline/--compare/
    /// --compare-current/--write-baseline/--summary/--manifest-out/--tolerance/--render-config 互斥
    /// （校准不跑基准指标、不产基线行，--out 语义改为输出目录）；
    /// 对比模式 = --compare（须配 --baseline，current 来自运行结果或 --compare-current）
    /// 或 --compare-current &lt;json&gt;（纯 JSON 对比，须配 --baseline，不跑任何基准）；
    /// --tolerance 仅对比模式有效（默认 20，范围 0–1000）；
    /// --write-baseline 与对比模式互斥（写出本次运行 summary 后正常收尾）；
    /// --render-config 仅基准运行模式有效（Task 3 阈值注入；纯 JSON 对比不跑基准 → 拒绝）；
    /// --adversarial（Task 5 对抗合成）仅可配 --out/--only，与其余全部模式/输出互斥；
    /// --only 仅 --adversarial 有效（未知场景名在运行前按参数错误 rc=2 拒绝）。
    /// </summary>
    private static bool TryParseArgs(string[] args, out string? outPath, out IReadOnlyList<string> drawings,
        out string? synth, out string? corpusDir, out bool recursive, out string? manifestOut,
        out string? summaryOut, out string? reserializeIn, out string? reserializeOut,
        out string? baselinePath, out bool compare, out string? compareCurrent,
        out double tolerance, out string? writeBaseline, out string? renderConfig,
        out bool calibrate, out string? error,
        out bool adversarial, out string? adversarialOnly)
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
        calibrate = false;
        adversarial = false;
        adversarialOnly = null;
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
            if (arg == "--calibrate")
            {
                if (calibrate) { error = "duplicate --calibrate"; return false; }
                calibrate = true;
                continue;
            }
            if (arg == "--adversarial")
            {
                if (adversarial) { error = "duplicate --adversarial"; return false; }
                adversarial = true;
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
                    or "--baseline" or "--compare-current" or "--tolerance" or "--write-baseline" or "--render-config"
                    or "--only"))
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
                case "--only":
                    if (adversarialOnly is not null) { error = "duplicate --only"; return false; }
                    adversarialOnly = value;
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
                || toleranceSet || renderConfig is not null || calibrate || adversarial || adversarialOnly is not null)
            {
                error = "--reserialize is mutually exclusive with all other modes/outputs";
                return false;
            }
            return true;
        }
        if (adversarial)
        {
            // Task 5：对抗合成是独立模式（不产基线行/summary，不参与对比/注入；仅 --out/--only 可配）。
            if (anyRunMode || corpusDir is not null || calibrate || compareMode || baselinePath is not null
                || writeBaseline is not null || summaryOut is not null || manifestOut is not null
                || toleranceSet || renderConfig is not null || noRecursive)
            {
                error = "--adversarial is mutually exclusive with --corpus/--drawing/--synth/--calibrate/--compare/" +
                        "--baseline/--write-baseline/--summary/--manifest-out/--tolerance/--render-config/--no-recursive";
                return false;
            }
            return true;
        }
        if (adversarialOnly is not null)
        {
            error = "--only requires --adversarial";
            return false;
        }
        if (calibrate)
        {
            // Task 4：校准是独立只读分析模式（不出基线指标行、不注入配置、不参与对比）。
            if (corpusDir is null)
            {
                error = "--calibrate requires --corpus <dir>";
                return false;
            }
            if (list.Count > 0 || synth is not null || adversarial)
            {
                error = "--calibrate is mutually exclusive with --drawing/--synth/--adversarial (it emits no baseline metrics rows)";
                return false;
            }
            if (compareMode || baselinePath is not null || writeBaseline is not null || summaryOut is not null
                || manifestOut is not null || toleranceSet || renderConfig is not null || adversarialOnly is not null)
            {
                error = "--calibrate is mutually exclusive with --baseline/--compare/--write-baseline/--summary/--manifest-out/--tolerance/--render-config/--only";
                return false;
            }
            recursive = !noRecursive;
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
