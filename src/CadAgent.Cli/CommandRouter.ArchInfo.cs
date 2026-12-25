using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CadAgent.Adapters.Acad;
using CadAgent.Core;
using CadAgent.Core.Cad.Scene;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tarch;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>
    /// archinfo extract <图纸> [--project <目录>] [--rules <yaml>] [--no-explode]
    /// 原件只读：SHA 记账 → 副本入 <project>/.cadagent/archinfo/ → 炸开（可 --no-explode 跳过）→
    /// 离线抽取 → JSON stdout + arch-info-report.md。炸开失败只降级（Coverage=Degraded）。
    /// archinfo tarch <图纸>：天正位流解码只读查看口（T6）——不落任何 sidecar，JSON 出记录。
    /// archinfo dimaudit <图纸> [--project <目录>] [--rules <yaml>] [--bbox x1,y1,x2,y2]：假尺寸审计（T7）。
    /// </summary>
    private static int ArchInfo(string[] args, string[] positional, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length >= 3 && positional[1] == "tarch")
            return ArchInfoTarch(positional[2], stdout, stderr);
        if (positional.Length >= 3 && positional[1] == "dimaudit")
            return ArchInfoDimAudit(args, positional[2], agentDir, stdout, stderr);
        if (positional.Length < 3 || positional[1] != "extract")
        {
            stderr.WriteLine("用法: archinfo extract <图纸路径> [--project <目录>] [--rules <yaml>] [--no-explode]"
                + " | archinfo tarch <图纸路径>"
                + " | archinfo dimaudit <图纸路径> [--project <目录>] [--rules <yaml>] [--bbox x1,y1,x2,y2]");
            return 1;
        }

        var source = positional[2];
        if (!File.Exists(source)) { stderr.WriteLine($"图纸不存在: {Path.GetFileName(source)}"); return 1; }

        var rulesPath = GetOption(args, "--rules");
        var noExplode = args.Contains("--no-explode");
        // agentDir 已是 <project>/.cadagent（CommandRouter.Run 拼接）
        var outDir = Path.Combine(agentDir, "archinfo");
        Directory.CreateDirectory(outDir);

        var shaBefore = Sha256(source);
        // 保留原扩展名（DXF 输入不能被改名成 .dwg——ACadSharp 按扩展名选 reader）
        var workCopy = Path.Combine(outDir,
            Path.GetFileNameWithoutExtension(source) + ".work" + Path.GetExtension(source));
        File.Copy(source, workCopy, overwrite: true);

        var warnings = new List<string>();
        var rules = ArchRuleSources.Load(agentDir, rulesPath, warnings);

        DrawingSession? exploded = null;
        DrawingSession? original = null;
        bool explodedOk = false;
        if (!noExplode)
        {
            var explodedPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(source) + ".exploded.dwg");
            var result = TryExplode(workCopy, explodedPath, warnings);   // Task 10 接入点；失败仅记 warning
            if (result && File.Exists(explodedPath))
            {
                explodedOk = true;
                DeleteStaleWorkingSidecar(explodedPath);
                exploded = DrawingSession.Load(explodedPath);
                // C-1（不变量 1）：原件只读——census 与源字节等价的 workCopy 代替源图，
                // 绝不 Load(source)（.dwg 首载会在源图旁落 <源>.working.dxf sidecar）。
                DeleteStaleWorkingSidecar(workCopy);
                original = DrawingSession.Load(workCopy);
            }
        }
        if (exploded is null)
        {
            DeleteStaleWorkingSidecar(workCopy);
            exploded = DrawingSession.Load(workCopy);
        }

        // T6：tarch 解码接线——先侧车（SourcePath+SourceHash 校验，镜像 UnparsedCensusStore
        // fail-closed），空则从 workCopy 解码回写；projectDir 约定镜像 LoadWithCensus。
        string projectDir = Path.GetDirectoryName(Path.GetFullPath(agentDir))!;
        IReadOnlyList<TarchDecodedRecord> tarchRecords = TarchDecodeStore.Load(projectDir, workCopy);
        bool tarchDecodeFailed = false;
        if (tarchRecords.Count == 0)
        {
            try
            {
                tarchRecords = TarchDecodeService.DecodeFile(workCopy);
                _ = TarchDecodeStore.Save(projectDir, workCopy, tarchRecords);
            }
            catch (Exception ex)
            {
                // 解码层失败只降级（记录空 + 证据上浮 warnings），不杀抽取主流程。
                tarchRecords = Array.Empty<TarchDecodedRecord>();
                warnings.Add($"天正解码不可用: {ex.GetType().Name}");
                tarchDecodeFailed = true;
            }
        }

        var facts = ArchInfoService.Run(exploded, original, rules, tarchRecords);
        facts = facts with { Warnings = facts.Warnings.Concat(warnings).ToList() };
        var name = Path.GetFileName(source);
        // TCH 原生几何入场景（与 ArchInfoDimAudit 同接线；非 dwg / 无载荷 → 空列表）
        IReadOnlyList<TchGeomRecord> tchGeometry;
        int wallSkipped = 0;
        try
        {
            tchGeometry = TchGeomService.DecodeFile(workCopy, out wallSkipped);
            if (wallSkipped > 0) warnings.Add($"TCH_WALL 解码跳过: {wallSkipped} 条");
        }
        catch (Exception ex) { tchGeometry = Array.Empty<TchGeomRecord>(); warnings.Add($"TCH 几何解码不可用: {ex.GetType().Name}"); }
        // T7：顶层 "dimAudit" 段（炸开且非 --no-explode → ok；否则 degraded 仅链式闭合）。
        bool isDwg = string.Equals(Path.GetExtension(source), ".dwg", StringComparison.OrdinalIgnoreCase);
        var dimView = DimAuditService.Run(exploded, tarchRecords, rules, null,
            (explodedOk && !noExplode) ? "ok" : "degraded", !isDwg || tarchDecodeFailed, warnings, tchGeometry);
        // I-4（R-P）：产物名对齐 spec §3（arch-info.json / arch-info-report.md）
        // stdout 与报告文件同带顶层 "tarch" + "dimAudit" 段（既有键/键序/值字节不变）。
        File.WriteAllText(Path.Combine(outDir, "arch-info.json"), ArchInfoJson.Serialize(facts, tarchRecords, dimView));
        File.WriteAllText(Path.Combine(outDir, "arch-info-report.md"), ArchInfoReport.Render(facts, name));

        if (Sha256(source) != shaBefore) { stderr.WriteLine("原件 SHA 变化——中止（违反不变量 1）"); return 1; }

        stdout.WriteLine(ArchInfoJson.Serialize(facts, tarchRecords, dimView));
        return 0;
    }

    /// <summary>
    /// archinfo dimaudit <图纸> [--project <目录>] [--rules <yaml>] [--bbox x1,y1,x2,y2]（T7）：
    /// 原件只读（SHA 记账 → 副本炸开/降级 → 尺寸审计 → SHA 复核）→ stdout 出 dimAudit JSON。
    /// --bbox 解析失败 → stderr + exit 1；炸开不可用只降级（status=degraded，锚点审计跳过）。
    /// </summary>
    private static int ArchInfoDimAudit(string[] args, string source, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (!File.Exists(source)) { stderr.WriteLine($"图纸不存在: {Path.GetFileName(source)}"); return 1; }

        Aabb? bbox = null;
        var bboxRaw = GetOption(args, "--bbox");
        if (!string.IsNullOrEmpty(bboxRaw))
        {
            var parts = bboxRaw.Split(',');
            if (parts.Length != 4
                || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x1)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y1)
                || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double x2)
                || !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double y2)
                || !double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
            {
                stderr.WriteLine("--bbox 格式应为 x1,y1,x2,y2");
                return 1;
            }
            // 照上游 norm_bbox：逐轴归一 min/max
            bbox = new Aabb(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
        }

        var rulesPath = GetOption(args, "--rules");
        var outDir = Path.Combine(agentDir, "archinfo");
        Directory.CreateDirectory(outDir);

        var shaBefore = Sha256(source);
        var workCopy = Path.Combine(outDir,
            Path.GetFileNameWithoutExtension(source) + ".work" + Path.GetExtension(source));
        File.Copy(source, workCopy, overwrite: true);

        var warnings = new List<string>();
        var rules = ArchRuleSources.Load(agentDir, rulesPath, warnings);

        var explodedPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(source) + ".exploded.dwg");
        bool explodedOk = TryExplode(workCopy, explodedPath, warnings) && File.Exists(explodedPath);
        DrawingSession exploded;
        if (explodedOk)
        {
            DeleteStaleWorkingSidecar(explodedPath);
            exploded = DrawingSession.Load(explodedPath);
            DeleteStaleWorkingSidecar(workCopy);
        }
        else
        {
            DeleteStaleWorkingSidecar(workCopy);
            exploded = DrawingSession.Load(workCopy);
        }

        bool tarchDecodeUnavailable = false;
        string projectDir = Path.GetDirectoryName(Path.GetFullPath(agentDir))!;
        IReadOnlyList<TarchDecodedRecord> tarchRecords = TarchDecodeStore.Load(projectDir, workCopy);
        if (tarchRecords.Count == 0)
        {
            try
            {
                tarchRecords = TarchDecodeService.DecodeFile(workCopy);
                _ = TarchDecodeStore.Save(projectDir, workCopy, tarchRecords);
            }
            catch (Exception ex)
            {
                tarchRecords = Array.Empty<TarchDecodedRecord>();
                warnings.Add($"天正解码不可用: {ex.GetType().Name}");
                tarchDecodeUnavailable = true;
            }
        }
        bool isDwg = string.Equals(Path.GetExtension(source), ".dwg", StringComparison.OrdinalIgnoreCase);
        tarchDecodeUnavailable |= !isDwg;

        // TCH 原生几何入场景（T4：TCH_WALL 等；非 dwg / 无载荷 → 空列表）
        IReadOnlyList<TchGeomRecord> tchGeometry;
        int wallSkipped = 0;
        try
        {
            tchGeometry = TchGeomService.DecodeFile(workCopy, out wallSkipped);
            if (wallSkipped > 0) warnings.Add($"TCH_WALL 解码跳过: {wallSkipped} 条");
        }
        catch (Exception ex) { tchGeometry = Array.Empty<TchGeomRecord>(); warnings.Add($"TCH 几何解码不可用: {ex.GetType().Name}"); }

        var view = DimAuditService.Run(exploded, tarchRecords, rules, bbox,
            explodedOk ? "ok" : "degraded", tarchDecodeUnavailable, warnings, tchGeometry);

        if (Sha256(source) != shaBefore) { stderr.WriteLine("原件 SHA 变化——中止（违反不变量 1）"); return 1; }

        stdout.WriteLine(DimAuditJson.Serialize(view));
        return 0;
    }

    /// <summary>
    /// archinfo tarch <图纸>（T6 查看口）：只读解码——直接 <see cref="TarchDecodeService.DecodeFile"/>
    /// 读源，不走 DrawingSession、不落 working sidecar、不写解码侧车（源旁/项目侧皆无副作用）。
    /// 输出 JSON { "count": N, "records": [...] }（camelCase 10 键投影；脱敏无路径）。
    /// 非 DWG 源（DXF 等）→ 空记录 + "tarchDecode": "unavailable"（本切片不解码 DXF，不造假记录）；
    /// 缺文件 → stderr + exit 1；损坏 DWG 读失败 → stderr + exit 1。
    /// </summary>
    private static int ArchInfoTarch(string source, TextWriter stdout, TextWriter stderr)
    {
        if (!File.Exists(source)) { stderr.WriteLine($"图纸不存在: {Path.GetFileName(source)}"); return 1; }

        bool isDwg = string.Equals(Path.GetExtension(source), ".dwg", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<TarchDecodedRecord> records;
        if (isDwg)
        {
            try { records = TarchDecodeService.DecodeFile(source); }
            catch (Exception ex) { stderr.WriteLine($"天正解码失败: {ex.GetType().Name}"); return 1; }
        }
        else
        {
            records = Array.Empty<TarchDecodedRecord>();
        }

        var view = new
        {
            count = records.Count,
            records = records.Select(TarchJson.Project).ToList(),
            tarchDecode = isDwg ? null : "unavailable",
        };
        stdout.WriteLine(JsonSerializer.Serialize(view, TarchJson.Opts));
        return 0;
    }

    /// <summary>I-1 测试缝：炸开结果可注入（生产恒 null 走真机路径）。CLI.Tests 经 InternalsVisibleTo 使用。</summary>
    internal static Func<string, string, ExplodeResult>? TryExplodeOverrideForTests;

    /// <summary>I-7：炸开看门狗 deadline（分钟），对齐 spec §3「看门狗 ≥3600s」。</summary>
    internal const int ExplodeDeadlineMinutes = 60;

    private static bool TryExplode(string workCopy, string explodedPath, List<string> warnings)
    {
        try
        {
            // Task 10 提供 AcadRuntime.ExplodeAll；此处仅编排，异常一律降级
            ExplodeResult result;
            if (TryExplodeOverrideForTests is { } overrideForResult)
            {
                result = overrideForResult(workCopy, explodedPath);
            }
            else
            {
                using var runtime = new CadAgent.Adapters.Acad.AcadRuntime();
                runtime.Open(workCopy);
                result = runtime.ExplodeAll(new ExplodeOptions(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(ExplodeDeadlineMinutes)));
                if (result.UnknownDialogs.Count == 0 && result.Completed)
                    runtime.SaveAs(explodedPath);
                runtime.Close(false);
            }
            // I-1（不变量 6）：弹框窗口文本留证上浮进 warnings（经 R-O 通道直通 facts），
            // 不得只留 FailureReason token 蒸发证据。
            warnings.AddRange(result.UnknownDialogs);
            if (result.UnknownDialogs.Count > 0 || !result.Completed)
            {
                warnings.Add($"炸开未完成（{result.FailureReason ?? "未知弹框"}），降级为普通实体流");
                return false;
            }
            return true;
        }
        catch (Exception ex) { warnings.Add($"炸开不可用: {ex.GetType().Name}"); return false; }
    }

    /// <summary>
    /// C-2：每次 Load 前清掉该路径可能存在的陈旧 working sidecar（R-Q 裁定）——archinfo 抽取
    /// 无持久编辑态语义，sidecar 会被 <see cref="DrawingSession.Load"/> 当持久态优先载入 → 二跑出旧数。
    /// 文件不存在忽略；非 .dwg 路径 WorkingPathFor==自身，必须跳过（不得删工作副本本体）。
    /// </summary>
    private static void DeleteStaleWorkingSidecar(string path)
    {
        var working = DrawingSession.WorkingPathFor(path);
        if (!string.Equals(working, path, StringComparison.OrdinalIgnoreCase))
            File.Delete(working);   // 不存在不抛（File.Delete 语义）
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
