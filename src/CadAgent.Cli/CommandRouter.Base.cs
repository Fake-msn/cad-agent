using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Base;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    private static int Base(string[] args, string[] positional, string agentDir, string session, TextWriter stdout, TextWriter stderr)
    {
        string? sub = positional.Length > 1 ? positional[1] : null;
        switch (sub)
        {
            case "derive-rules": return BaseDeriveRules(args, positional, stdout, stderr);
            default:
                stderr.WriteLine("用法: base <derive-rules|prepare|verify> ...");
                return 1;
        }
    }

    private static int BaseDeriveRules(string[] args, string[] positional, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 4)
        {
            stderr.WriteLine("用法: base derive-rules <建筑图.dwg> <电气图.dwg> --out <yaml> [--report <json>]");
            return 1;
        }
        string arch = positional[2];
        string elec = positional[3];
        string outYaml = RequireOption(args, "--out");
        string? reportPath = GetOption(args, "--report");
        try
        {
            var (rules, report) = BaseRulesDeriver.Derive(arch, elec);
            string yaml = BaseRuleYamlWriter.Write(rules, "切片：底图化内置默认规则（由 base derive-rules 从样本反推生成）");
            string? dir = Path.GetDirectoryName(Path.GetFullPath(outYaml));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outYaml, yaml);
            if (reportPath is not null) File.WriteAllText(reportPath, JsonSerializer.Serialize(report, SemanticJsonOpts));
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                outYaml, archLayers = report.ArchLayers, report.Matched, report.Dropped, report.Hidden, report.Gray, warnings = report.Warnings,
            }, SemanticJsonOpts));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ACadSharp.Exceptions.DwgException or InvalidRuleException or InvalidOperationException)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }
}
