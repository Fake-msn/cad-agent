using System.Security.Cryptography;
using CadAgent.Adapters.Acad;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>
    /// archinfo extract <图纸> [--project <目录>] [--rules <yaml>] [--no-explode]
    /// 原件只读：SHA 记账 → 副本入 <project>/.cadagent/archinfo/ → 炸开（可 --no-explode 跳过）→
    /// 离线抽取 → JSON stdout + arch-info-report.md。炸开失败只降级（Coverage=Degraded）。
    /// </summary>
    private static int ArchInfo(string[] args, string[] positional, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3 || positional[1] != "extract")
        {
            stderr.WriteLine("用法: archinfo extract <图纸路径> [--project <目录>] [--rules <yaml>] [--no-explode]");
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
        if (!noExplode)
        {
            var explodedPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(source) + ".exploded.dwg");
            var result = TryExplode(workCopy, explodedPath, warnings);   // Task 10 接入点；失败仅记 warning
            if (result && File.Exists(explodedPath))
            {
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

        var facts = ArchInfoService.Run(exploded, original, rules);
        facts = facts with { Warnings = facts.Warnings.Concat(warnings).ToList() };
        var name = Path.GetFileName(source);
        // I-4（R-P）：产物名对齐 spec §3（arch-info.json / arch-info-report.md）
        File.WriteAllText(Path.Combine(outDir, "arch-info.json"), ArchInfoJson.Serialize(facts));
        File.WriteAllText(Path.Combine(outDir, "arch-info-report.md"), ArchInfoReport.Render(facts, name));

        if (Sha256(source) != shaBefore) { stderr.WriteLine("原件 SHA 变化——中止（违反不变量 1）"); return 1; }

        stdout.WriteLine(ArchInfoJson.Serialize(facts));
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
