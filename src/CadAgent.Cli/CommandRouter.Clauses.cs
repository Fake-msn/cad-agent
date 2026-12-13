using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli;

/// <summary>
/// 切片#7：条款知识面 CLI（index/search/show/verify）。纯本地、零模型、零出境；
/// 索引落 agentDir/clause-index.json，先落盘后审计；源目录 --standards 或向上查找 standards-src。
/// </summary>
public static partial class CommandRouter
{
    internal static string? ResolveStandardsDir(string[] args)
    {
        if (GetOption(args, "--standards") is { Length: > 0 } explicitDir) return explicitDir;
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "standards-src");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string ProjectClausesDir(string agentDir) => Path.Combine(agentDir, "clauses-src");

    private static int Clause(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2)
        {
            stderr.WriteLine("clause 需要子命令: index|search|show|verify");
            return 1;
        }
        return positional[1] switch
        {
            "index" => ClauseIndexCmd(args, agentDir, session, stdout, stderr),
            "search" => ClauseSearchCmd(args, positional, agentDir, stdout, stderr),
            "show" => ClauseShow(args, positional, agentDir, stdout, stderr),
            "verify" => ClauseVerify(args, positional, agentDir, session, stdout, stderr),
            _ => UnknownClauseSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownClauseSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 clause 子命令: {sub}（可用: index|search|show|verify）");
        return 1;
    }

    private static int ClauseIndexCmd(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? std = ResolveStandardsDir(args);
        if (std is null)
        {
            stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）");
            return 1;
        }
        ClauseIndex index;
        try { index = ClauseIndexBuilder.Build(std, ProjectClausesDir(agentDir)); }
        catch (Exception ex) { stderr.WriteLine($"索引构建失败: {ex.Message}"); return 1; }

        string path = ClauseIndexStore.PathFor(agentDir);
        try { ClauseIndexStore.Save(path, index); }                     // 先落盘后审计
        catch (Exception ex) { stderr.WriteLine($"索引落盘失败: {ex.Message}"); return 1; }

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "clause", "clause-index-built", path,
            JsonSerializer.Serialize(new { entries = index.Entries.Count, skipped = index.Skipped.Count, sources = index.SourceHashes.Count }),
            "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            entries = index.Entries.Count,
            verified = index.Entries.Count(e => e.Layer == ClauseLayer.Verified),
            raw = index.Entries.Count(e => e.Layer == ClauseLayer.Raw),
            skipped = index.Skipped.Count,
            sources = index.SourceHashes.Count,
        }, SemanticJsonOpts));
        foreach (var s in index.Skipped) stdout.WriteLine($"skip\t{s}");
        return 0;
    }

    private static ClauseIndexLoad LoadClauseIndex(string[] args, string agentDir, TextWriter stderr)
    {
        string? std = ResolveStandardsDir(args);
        if (std is null)
        {
            stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）");
            return new ClauseIndexLoad(null, "未找到 standards-src");
        }
        return ClauseIndexStore.Current(agentDir, std, ProjectClausesDir(agentDir));
    }

    private static int ClauseSearchCmd(string[] args, string[] positional, string agentDir,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: clause search <query> [--standard <key>] [--layer verified|raw|all] [--limit N] [--json]"); return 1; }
        var load = LoadClauseIndex(args, agentDir, stderr);
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }

        string layerOpt = GetOption(args, "--layer") ?? "all";
        ClauseLayer? layer = layerOpt switch
        {
            "verified" => ClauseLayer.Verified,
            "raw" => ClauseLayer.Raw,
            "all" => null,
            _ => null,
        };
        if (layerOpt is not ("verified" or "raw" or "all"))
        { stderr.WriteLine($"--layer 取值非法: {layerOpt}（verified|raw|all）"); return 1; }
        int limit = 20;
        if (GetOption(args, "--limit") is { Length: > 0 } lim && !int.TryParse(lim, out limit))
        { stderr.WriteLine($"--limit 不是整数: {lim}"); return 1; }

        var hits = ClauseSearch.Search(load.Index, positional[2], GetOption(args, "--standard"), layer, limit);
        if (hits.Count == 0) { stdout.WriteLine("无命中"); return 2; }

        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                hits = hits.Select(h => new
                {
                    id = h.Clause.Id, standardKey = h.Clause.StandardKey, standard = h.Clause.Standard,
                    standardVerification = h.Clause.StandardVerification, clause = h.Clause.Clause,
                    title = h.Clause.Title, text = h.Clause.Text, interpretation = h.Clause.Interpretation,
                    modal = h.Clause.Modal, layer = h.Clause.Layer.ToString(),
                    verification = h.Clause.Verification, pageJson = h.Clause.PageJson, pageText = h.Clause.PageText,
                    sourceFile = h.Clause.SourceFile, flags = h.Clause.Flags.ToString(), score = h.Score,
                }),
            }, SemanticJsonOpts));
            return 0;
        }
        foreach (var h in hits)
        {
            string text = h.Clause.Text.Replace("\n", " ");
            if (text.Length > 120) text = text[..120] + "…(截断显示，用 --json 取全文)";
            stdout.WriteLine($"{h.Clause.Id}\t{h.Clause.Layer}\t{h.Clause.Verification}\t{text}");
        }
        return 0;
    }

    private static int ClauseShow(string[] args, string[] positional, string agentDir,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: clause show <clauseId>"); return 1; }
        var load = LoadClauseIndex(args, agentDir, stderr);
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }
        var matches = load.Index.Entries
            .Where(e => string.Equals(e.Id, positional[2], StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) { stderr.WriteLine($"条款不存在: {positional[2]}"); return 1; }
        if (matches.Count > 1 || matches.Any(e => e.Flags.HasFlag(ClauseFlags.Duplicate)))
            stdout.WriteLine($"⚠ 该 Id 存在多条（歧义），引用将被拒载：{positional[2]}");
        foreach (var e in matches)
        {
            stdout.WriteLine($"Id: {e.Id}");
            stdout.WriteLine($"Standard: {e.Standard ?? "(源内无标准号)"} [{e.StandardVerification}]");
            stdout.WriteLine($"Clause: {e.Clause}\tTitle: {e.Title ?? ""}");
            stdout.WriteLine($"Layer: {e.Layer}\tVerification: {e.Verification}\tFlags: {e.Flags}");
            stdout.WriteLine($"Page(JSON/正文): {e.PageJson?.ToString() ?? "-"} / {e.PageText?.ToString() ?? "-"}");
            stdout.WriteLine($"SourceFile: {e.SourceFile}");
            stdout.WriteLine($"Text: {e.Text}");
            stdout.WriteLine($"Interpretation(解读，非引用): {e.Interpretation ?? ""}");
        }
        return 0;
    }

    private static int ClauseVerify(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: clause verify <clauseId>"); return 1; }
        string? std = ResolveStandardsDir(args);
        if (std is null) { stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）"); return 1; }
        var load = ClauseIndexStore.Current(agentDir, std, ProjectClausesDir(agentDir));
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }
        var matches = load.Index.Entries
            .Where(e => string.Equals(e.Id, positional[2], StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) { stderr.WriteLine($"条款不存在: {positional[2]}"); return 1; }

        var failures = new List<string>();
        foreach (var e in matches)
        {
            if (!string.Equals(e.Id, $"{e.StandardKey}#{e.Clause}", StringComparison.Ordinal))
                failures.Add($"{e.Id}: Id 与 StandardKey#Clause 不自洽");
            if (e.Text.Length == 0) failures.Add($"{e.Id}: Text 为空");
            if (e.Layer == ClauseLayer.Verified)
            {
                string file = e.SourceFile.StartsWith("clauses-src/", StringComparison.Ordinal)
                    ? Path.Combine(ProjectClausesDir(agentDir), Path.GetFileName(e.SourceFile))
                    : Path.Combine(std, Path.GetFileName(e.SourceFile));
                if (!File.Exists(file)) failures.Add($"{e.Id}: 源文件缺失 {e.SourceFile}");
                else if (!File.ReadAllText(file).Contains(e.Text, StringComparison.Ordinal))
                    failures.Add($"{e.Id}: Text 未在源文件逐字出现");
            }
            else stdout.WriteLine($"原始层不做逐字回指（块拼接）：{e.Id}");
        }

        bool pass = failures.Count == 0;
        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "clause", "clause-verified", positional[2],
            JsonSerializer.Serialize(new { pass, failures }), "", "", "", ""));
        if (pass) { stdout.WriteLine($"核验通过: {positional[2]}"); return 0; }
        foreach (var f in failures) stderr.WriteLine(f);
        return 1;
    }
}
