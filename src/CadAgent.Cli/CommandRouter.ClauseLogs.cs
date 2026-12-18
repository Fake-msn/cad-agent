using CadAgent.Data.Clauses;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>clause logs [--tail N] [--level info|warn|error|all]：查看诊断日志（JSONL 原行，默认最近 50 行）。</summary>
    private static int ClauseLogsCmd(string[] args, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        int tail = 50;
        if (GetOption(args, "--tail") is { Length: > 0 } t && (!int.TryParse(t, out tail) || tail <= 0))
        {
            stderr.WriteLine($"--tail 须为正整数: {t}");
            return 1;
        }
        string levelOpt = (GetOption(args, "--level") ?? "all").ToLowerInvariant();
        if (levelOpt is not ("all" or "info" or "warn" or "error"))
        {
            stderr.WriteLine($"--level 取值非法: {levelOpt}（info|warn|error|all）");
            return 1;
        }
        string path = ClauseLog.PathFor(agentDir);
        if (!File.Exists(path)) { stdout.WriteLine("无日志"); return 0; }
        string needle = levelOpt == "all" ? ""
            : $"\"level\":\"{char.ToUpperInvariant(levelOpt[0])}{levelOpt[1..]}\"";
        var lines = File.ReadAllLines(path)
            .Where(l => l.Length > 0 && (needle.Length == 0 || l.Contains(needle, StringComparison.Ordinal)))
            .ToList();
        foreach (var l in lines.Skip(Math.Max(0, lines.Count - tail))) stdout.WriteLine(l);
        return 0;
    }
}
