using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;
using CadAgent.Data.Rules;

namespace CadAgent.Cli;

/// <summary>
/// 切片#7：条款知识面 CLI（index/search/show/verify/chm-ingest/embed）。纯本地、零模型、零出境；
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
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause", "usage", "missing-subcommand", "clause 需要子命令");
            stderr.WriteLine("clause 需要子命令: index|search|show|verify|chm-ingest|embed|logs|ask|ingest");
            return 1;
        }
        return positional[1] switch
        {
            "index" => ClauseIndexCmd(args, agentDir, session, stdout, stderr),
            "search" => ClauseSearchCmd(args, positional, agentDir, stdout, stderr),
            "show" => ClauseShow(args, positional, agentDir, stdout, stderr),
            "verify" => ClauseVerify(args, positional, agentDir, session, stdout, stderr),
            "chm-ingest" => ClauseChmIngest(args, positional, agentDir, session, stdout, stderr),
            "embed" => ClauseEmbed(args, agentDir, session, stdout, stderr),
            "logs" => ClauseLogsCmd(args, agentDir, stdout, stderr),
            "ask" => ClauseAsk(args, positional, agentDir, session, stdout, stderr),
            "ingest" => ClauseIngest(args, positional, agentDir, session, stdout, stderr),
            _ => UnknownClauseSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownClauseSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 clause 子命令: {sub}（可用: index|search|show|verify|chm-ingest|embed|logs|ask|ingest）");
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
        // 修复波 Finding1：本重建为 2 参 Build（不含 CHM 条款）——chm-source.json 残留会让
        // Current 因 chm 哈希不匹配永久报「已过期」且「请重新 clause index」无法自愈。
        // 重建落盘成功后清除之并披露（无该文件时零变化）。
        if (File.Exists(ChmSourceStore.PathFor(agentDir)))
        {
            File.Delete(ChmSourceStore.PathFor(agentDir));
            ClauseLog.Write(agentDir, ClauseLogLevel.Warn, "clause index", "segment", "chm-source-cleared", "重建不含 CHM 源，已清除 chm-source");
            stdout.WriteLine("chm-source 已清除：本次重建不含 CHM 条款，如需请重新 clause chm-ingest");
        }
        return 0;
    }

    private static ClauseIndexLoad LoadClauseIndex(string[] args, string agentDir, TextWriter stderr)
    {
        string? std = ResolveStandardsDir(args);
        if (std is null)
            return new ClauseIndexLoad(null, "未找到 standards-src（可用 --standards <dir> 指定）");   // 只返回不写 stderr：调用方统一输出一次
        return ClauseIndexStore.Current(agentDir, std, ProjectClausesDir(agentDir));
    }

    private static int ClauseSearchCmd(string[] args, string[] positional, string agentDir,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: clause search <query> [--standard <key>] [--layer verified|raw|all] [--limit N] [--mode bm25|semantic|hybrid] [--json]"); return 1; }
        // 用法参数校验先于索引加载（R6：负 limit 是用法错误，不与"索引未建"混淆）
        string layerOpt = GetOption(args, "--layer") ?? "all";
        if (layerOpt is not ("verified" or "raw" or "all"))
        { stderr.WriteLine($"--layer 取值非法: {layerOpt}（verified|raw|all）"); return 1; }
        ClauseLayer? layer = layerOpt switch
        {
            "verified" => ClauseLayer.Verified,
            "raw" => ClauseLayer.Raw,
            _ => null,
        };
        string modeOpt = GetOption(args, "--mode") ?? "bm25";
        if (modeOpt is not ("bm25" or "semantic" or "hybrid"))
        { stderr.WriteLine($"--mode 取值非法: {modeOpt}（bm25|semantic|hybrid）"); return 1; }
        ClauseSearchMode mode = modeOpt switch
        {
            "semantic" => ClauseSearchMode.Semantic,
            "hybrid" => ClauseSearchMode.Hybrid,
            _ => ClauseSearchMode.Bm25,
        };
        int limit = 20;
        if (GetOption(args, "--limit") is { Length: > 0 } lim && !int.TryParse(lim, out limit))
        { stderr.WriteLine($"--limit 不是整数: {lim}"); return 1; }
        if (limit < 0) { stderr.WriteLine($"--limit 不允许负值: {limit}（0=不限）"); return 1; }

        var load = LoadClauseIndex(args, agentDir, stderr);
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }

        IReadOnlyList<ClauseHit> hits;
        if (mode == ClauseSearchMode.Bm25)
            hits = ClauseSearch.Search(load.Index, positional[2], GetOption(args, "--standard"), layer, limit);
        else
        {
            var sem = ClauseSearchWithVectors(args, positional[2], load.Index, agentDir, mode, layer, limit);
            if (sem.Error is not null) { stderr.WriteLine(sem.Error); return 1; }
            hits = sem.Hits!;
        }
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
        // 用法检查（--rule 形态无位置 clauseId，一并放行；分支在其后、standards/索引解析之前）。
        if (positional.Length < 3 && !args.Contains("--rule"))
        {
            stderr.WriteLine("用法: clause verify <clauseId> | clause verify --rule <ruleId> [--skill <dir>] [--allow-unverified]");
            return 1;
        }
        if (args.Contains("--rule"))
        {
            string? ruleId = GetOption(args, "--rule");
            if (ruleId is null) { stderr.WriteLine("用法: clause verify --rule <ruleId> [--skill <dir>]"); return 1; }
            var allowances = new List<ClauseAllowance>();
            // 规则形态只核目标规则（「legacy 规则不得因索引未建而失败」）：先以未绑定集查目标——
            // 无 ClauseRef 的 legacy 规则零成本（不触索引/绑定，即使包内其他规则含 clauseRef 或
            // 索引未建也不失败）；有 ClauseRef 才经 LoadRuleSet 全量绑定（Error→含规则 Id →
            // stderr + exit 1）。legacy/绑定后 Source 报告与审计块沿用 brief 形态。
            var lookup = SkillSet.Compose(BuiltinRules.Load(),
                GetOptionValues(args, "--skill", stderr).Select(SkillLoader.LoadDirectory).ToList());
            Rule? rule = lookup.AllRules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.Ordinal));
            if (rule is null) { stderr.WriteLine($"规则不存在: {ruleId}"); return 1; }
            if (rule.ClauseRef is not null)
            {
                SkillSet set;
                try { set = LoadRuleSet(args, stderr, agentDir, allowances); }
                catch (InvalidOperationException ex) { stderr.WriteLine(ex.Message); return 1; }
                rule = set.AllRules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.Ordinal))
                       ?? throw new InvalidOperationException($"规则不存在: {ruleId}");
            }

            var ruleFailures = new List<string>();
            if (rule.ClauseRef is null)
            {
                stdout.WriteLine($"legacy 规则（无 clauseRef，手写摘录路径）: {rule.Id}");
                // legacy 零成本：索引未建/不可用时只披露，不失败（不要求为 legacy 规则先建索引）
                string? stdForLegacy = ResolveStandardsDir(args);
                var idxLoad = stdForLegacy is null
                    ? new ClauseIndexLoad(null, "未找到 standards-src")
                    : ClauseIndexStore.Current(agentDir, stdForLegacy, Path.Combine(agentDir, "clauses-src"));
                if (idxLoad.Index is null)
                    stdout.WriteLine($"（无索引可用，跳过逐字回指：{idxLoad.Error}）");
                else if (rule.Source.Excerpt.Length > 0 &&
                    !idxLoad.Index.Entries.Any(e => e.Layer == ClauseLayer.Verified &&
                        NormalizeNewlines(e.Text).Contains(
                            NormalizeNewlines(rule.Source.Excerpt), StringComparison.Ordinal)))
                    ruleFailures.Add($"{rule.Id}: 手写摘录未在任何已核验条款 Text 中逐字出现");
            }
            else
            {
                stdout.WriteLine($"clauseRef: {rule.ClauseRef}");
                stdout.WriteLine($"Standard: {rule.Source.Standard}\tClause: {rule.Source.Clause}");
                // T6 审查披露：绑定后 Standard 来自 YAML 而索引 Standard 未载 → 如实说明（不冒充索引核验）。
                var boundEntry = LoadClauseIndex(args, agentDir, stderr).Index?.Entries
                    .FirstOrDefault(e => string.Equals(e.Id, rule.ClauseRef, StringComparison.Ordinal));
                if (boundEntry is not null && string.IsNullOrEmpty(boundEntry.Standard) && rule.Source.Standard.Length > 0)
                    stdout.WriteLine("标准号取自 YAML（索引未载）");
                stdout.WriteLine($"Verification: {rule.Source.Verification}");
                stdout.WriteLine($"Excerpt: {rule.Source.Excerpt}");
                if (rule.Source.Excerpt.Length == 0) ruleFailures.Add($"{rule.Id}: 绑定后 Excerpt 为空");
            }
            using var ruleAudit = OpenAudit(agentDir);
            var ruleOp = Identity(agentDir).Current;
            AppendAllowanceAudits(ruleAudit, ruleOp, session, allowances);
            ruleAudit.Append(new AuditEntry(DateTimeOffset.UtcNow, ruleOp.Account, ruleOp.Role.ToString(), session,
                "clause", "clause-verified", ruleId,
                JsonSerializer.Serialize(new { pass = ruleFailures.Count == 0, failures = ruleFailures, clauseRef = rule.ClauseRef }),
                "", "", "", ""));
            if (ruleFailures.Count == 0) { stdout.WriteLine($"核验通过: {ruleId}"); return 0; }
            foreach (var f in ruleFailures) stderr.WriteLine(f);
            return 1;
        }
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
                else if (!NormalizeNewlines(File.ReadAllText(file))
                             .Contains(NormalizeNewlines(e.Text), StringComparison.Ordinal))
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

    /// <summary>
    /// 终审修复波 R5：回指比对前双侧换行归一（CRLF/旧 Mac CR → LF）。切分器 Text 以 \n 连接，
    /// CRLF 源多行正文不得因行尾差异恒误报「Text 未在源文件逐字出现」。
    /// </summary>
    private static string NormalizeNewlines(string s) =>
        s.Replace("\r\n", "\n").Replace("\r", "\n");

    /// <summary>
    /// 切片#7 T8：未核验放行记账（D7-5）——逐条 ClauseAllowance 写 clause-unverified-allowed
    /// 审计（source "clause"、target=RuleId、payload {clauseId, sourceFile}）。由规则消费入口
    /// （check/run/report）与 clause verify --rule 在 OpenAudit 后调用；无放行时零写入。
    /// </summary>
    internal static void AppendAllowanceAudits(SqliteAuditStore audit, OperatorIdentity op,
        string session, IEnumerable<ClauseAllowance> allowances)
    {
        foreach (var a in allowances)
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "clause", "clause-unverified-allowed", a.RuleId,
                JsonSerializer.Serialize(new { clauseId = a.ClauseId, sourceFile = a.SourceFile }),
                "", "", "", ""));
    }
}
