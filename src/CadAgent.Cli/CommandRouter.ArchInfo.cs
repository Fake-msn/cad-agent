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
    /// 离线抽取 → JSON stdout + report.md。炸开失败只降级（Coverage=Degraded）。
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
                exploded = DrawingSession.Load(explodedPath);
                original = DrawingSession.Load(source);
            }
        }
        exploded ??= DrawingSession.Load(workCopy);

        var facts = ArchInfoService.Run(exploded, original, rules);
        facts = facts with { Warnings = facts.Warnings.Concat(warnings).ToList() };
        var name = Path.GetFileName(source);
        File.WriteAllText(Path.Combine(outDir, "archinfo.json"), ArchInfoJson.Serialize(facts));
        File.WriteAllText(Path.Combine(outDir, "report.md"), ArchInfoReport.Render(facts, name));

        if (Sha256(source) != shaBefore) { stderr.WriteLine("原件 SHA 变化——中止（违反不变量 1）"); return 1; }

        stdout.WriteLine(ArchInfoJson.Serialize(facts));
        return 0;
    }

    private static bool TryExplode(string workCopy, string explodedPath, List<string> warnings)
    {
        try
        {
            // Task 10 提供 AcadRuntime.ExplodeAll；此处仅编排，异常一律降级
            using var runtime = new CadAgent.Adapters.Acad.AcadRuntime();
            runtime.Open(workCopy);
            var result = runtime.ExplodeAll(new ExplodeOptions(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(30)));
            if (result.UnknownDialogs.Count > 0 || !result.Completed)
            {
                warnings.Add($"炸开未完成（{result.FailureReason ?? "未知弹框"}），降级为普通实体流");
                runtime.Close(false);
                return false;
            }
            runtime.SaveAs(explodedPath);
            runtime.Close(false);
            return true;
        }
        catch (Exception ex) { warnings.Add($"炸开不可用: {ex.GetType().Name}"); return false; }
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
