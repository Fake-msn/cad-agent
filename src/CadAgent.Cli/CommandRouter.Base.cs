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
            case "prepare": return BasePrepare(args, positional, agentDir, session, stdout, stderr);
            case "verify": return BaseVerify(args, positional, agentDir, stdout, stderr);
            case "artifacts": return BaseArtifacts(args, positional, stdout, stderr);
            default:
                stderr.WriteLine("用法: base <derive-rules|prepare|verify|artifacts> ...");
                return 1;
        }
    }

    /// <summary>
    /// base artifacts [&lt;目录&gt;] [--json] [--strict]：真机复测工件齐性只读自检。
    /// 只对真机复测产物（prepare.json 的 mode=="bind"）检查：.dwg 存在、.orig-before.sha256 与
    /// .orig-after.sha256 存在且为单行 `&lt;64位hex&gt; *&lt;路径&gt;`、.stdout.log 若存在不得为空；
    /// .stdout.log 缺失只记提示（历史 v1 未落）。引用式产物（mode=ref）不做工件齐性检查（N/A）；
    /// prepare.json 无法解析、缺 mode 或 mode 未知一律记为问题（不按 N/A 放行）。
    /// 默认只报告（exit 0）；--strict 时任一 bind 产物不合规 exit 1；目录不存在 exit 1。缺省目录 outputs/base-acceptance。
    /// </summary>
    private static int BaseArtifacts(string[] args, string[] positional, TextWriter stdout, TextWriter stderr)
    {
        string dir = positional.Length > 2 ? positional[2] : Path.Combine("outputs", "base-acceptance");
        if (!Directory.Exists(dir))
        {
            stderr.WriteLine($"工件目录不存在: {dir}");
            return 1;
        }

        var prefixes = Directory.EnumerateFiles(dir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n) && n!.StartsWith("host-", StringComparison.Ordinal))
            .Select(n => n!.Split('.')[0])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        if (prefixes.Count == 0)
        {
            stdout.WriteLine("无 host-* 工件");
            return 0;
        }

        var rows = new List<(string Name, string Mode, bool Ok, List<string> Problems, List<string> Notes)>();
        foreach (string p in prefixes)
        {
            var problems = new List<string>();
            var notes = new List<string>();
            string preparePath = Path.Combine(dir, p + ".prepare.json");
            if (!File.Exists(preparePath))
            {
                problems.Add("缺 .prepare.json");
                rows.Add((p, "?", false, problems, notes));
                continue;
            }

            string? rawMode = ReadPrepareMode(preparePath);
            if (rawMode is null || string.IsNullOrWhiteSpace(rawMode))
            {
                problems.Add(".prepare.json 无法解析或缺 mode");
                rows.Add((p, "?", false, problems, notes));
                continue;
            }

            string mode = rawMode.Trim().ToLowerInvariant();
            if (mode == "ref")
            {
                rows.Add((p, mode, true, problems, notes));       // 引用式/非真机：不做工件齐性检查
                continue;
            }
            if (mode != "bind")
            {
                problems.Add($"未知 mode: {rawMode}");
                rows.Add((p, "?", false, problems, notes));
                continue;
            }

            if (!File.Exists(Path.Combine(dir, p + ".dwg"))) problems.Add("缺 .dwg");
            string logPath = Path.Combine(dir, p + ".stdout.log");
            if (!File.Exists(logPath)) notes.Add("缺 .stdout.log（过程留证未落）");
            else if (new FileInfo(logPath).Length == 0) problems.Add(".stdout.log 为空");
            foreach (string suffix in new[] { ".orig-before.sha256", ".orig-after.sha256" })
            {
                string path = Path.Combine(dir, p + suffix);
                if (!File.Exists(path)) { problems.Add($"缺 {suffix}"); continue; }
                if (!IsShaArtifact(path)) problems.Add($"{suffix} 格式异常（须单行 `<64位hex> *<路径>`）");
            }
            rows.Add((p, mode, problems.Count == 0, problems, notes));
        }

        int bad = rows.Count(r => !r.Ok);
        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                dir = Path.GetFileName(Path.GetFullPath(dir)),
                hosts = rows.Select(r => new { name = r.Name, mode = r.Mode, ok = r.Ok, problems = r.Problems, notes = r.Notes }),
                bad,
            }, SemanticJsonOpts));
        }
        else
        {
            foreach (var r in rows)
            {
                string status = !r.Ok ? string.Join("; ", r.Problems)
                    : r.Mode is "bind" or "?" ? "OK" : "N/A（非真机复测）";
                if (r.Ok && r.Notes.Count > 0) status += "（提示: " + string.Join("; ", r.Notes) + "）";
                stdout.WriteLine($"{r.Name}\t{status}");
            }
            stdout.WriteLine($"合计 {rows.Count} 个 host-*，不合规 {bad} 个");
        }
        return args.Contains("--strict") && bad > 0 ? 1 : 0;
    }

    private static string? ReadPrepareMode(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return doc.RootElement.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>sha256sum 风格工件：单行、64 位十六进制、空格、星号、非空路径。</summary>
    private static bool IsShaArtifact(string path)
    {
        string text = File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd('\n');
        if (text.Contains('\n')) return false;
        if (text.Length < 67 || text[64] != ' ' || text[65] != '*' || char.IsWhiteSpace(text[66])) return false;
        for (int i = 0; i < 64; i++)
        {
            char c = text[i];
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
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
            // 不变量⑦（脱敏）：--report/stdout 只落文件名（仿 prepare/verify 的 Path.GetFileName
            // 匿名对象），不落绝对路径；BaseDeriveReport 记录本体（含 ArchPath/ElecPath）不动。
            if (reportPath is not null)
            {
                var reportObj = new
                {
                    archFile = Path.GetFileName(arch), elecFile = Path.GetFileName(elec),
                    archLayers = report.ArchLayers, report.Matched, report.Dropped, report.Hidden, report.Gray,
                    layers = report.Layers, warnings = report.Warnings,
                };
                File.WriteAllText(reportPath, JsonSerializer.Serialize(reportObj, SemanticJsonOpts));
            }
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                outYaml = Path.GetFileName(outYaml), archLayers = report.ArchLayers, report.Matched, report.Dropped, report.Hidden, report.Gray, warnings = report.Warnings,
            }, SemanticJsonOpts));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ACadSharp.Exceptions.DwgException or InvalidRuleException or InvalidOperationException)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int BasePrepare(string[] args, string[] positional, string agentDir, string session, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: base prepare <建筑图.dwg> --out <宿主.dwg> [--rules <yaml>] [--report <json>] [--xref-name <名>] [--bind]");
            return 1;
        }
        string arch = positional[2];
        string outPath = RequireOption(args, "--out");
        string? rulesPath = GetOption(args, "--rules");
        string? reportPath = GetOption(args, "--report");
        string xrefName = GetOption(args, "--xref-name") ?? BaseDrawingBuilder.DefaultXrefName;
        var warnings = new List<string>();
        BaseRuleSet rules;
        try { rules = BaseRuleSources.Load(agentDir, rulesPath, warnings); }
        catch (InvalidRuleException ex) { stderr.WriteLine(ex.Message); return 1; }
        foreach (string w in warnings) stderr.WriteLine("base warning: " + w);
        string? degradedFromBind = null;
        if (args.Contains("--bind"))
        {
            var bound = BaseBindRunner.TryBind(() => CreateRuntimeInstance("acad"), arch, outPath, rules);
            if (bound.Bound)
            {
                using (var audit = OpenAudit(agentDir))
                {
                    var op = (IdentityOverride ?? Identity(agentDir)).Current;
                    audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session, "base", "base-bound", Path.GetFileName(outPath),
                        JsonSerializer.Serialize(new { xref = xrefName, mode = "bind" }), "", "", "", ""));
                }
                // R8：单层 drop 降级 hide 的告警（drop degraded to hide: …）随结果带出，不静默丢弃
                var bindWarnings = warnings.Concat(bound.Warnings).ToList();
                var bindReport = new { mode = "bind", outputFile = Path.GetFileName(outPath), warnings = bindWarnings };
                if (reportPath is not null) WriteJsonReport(reportPath, bindReport);
                stdout.WriteLine(JsonSerializer.Serialize(new { outFile = Path.GetFileName(outPath), mode = "bind", warnings = bindWarnings }, SemanticJsonOpts));
                return 0;
            }
            degradedFromBind = bound.DegradedReason;
            warnings.AddRange(bound.Warnings);   // R8：降级前已发生的单层 hide 降级告警随 ref 报告保留
            warnings.Add("bind degraded to ref: " + degradedFromBind);
            try
            {
                using var audit = OpenAudit(agentDir);
                var op = (IdentityOverride ?? Identity(agentDir)).Current;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session, "base", "base-bind-failed", Path.GetFileName(outPath),
                    JsonSerializer.Serialize(new { reason = degradedFromBind }), "", "", "", ""));
            }
            catch { /* 审计失败不阻断降级 */ }
        }
        try
        {
            var result = BaseDrawingBuilder.Build(arch, outPath, rules, xrefName);
            var allWarnings = warnings.Concat(result.Warnings).ToList();
            using (var audit = OpenAudit(agentDir))
            {
                var op = (IdentityOverride ?? Identity(agentDir)).Current;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session, "base", "base-prepared", Path.GetFileName(outPath),
                    JsonSerializer.Serialize(new { xref = xrefName, layers = result.Plan.Count, degraded = result.Plan.Count(p => p.RequestedAction == BaseAction.Drop), mode = "ref" }),
                    "", "", "", ""));
            }
            var report = new
            {
                mode = "ref", outputFile = Path.GetFileName(outPath), xrefName = result.XrefName, xrefFile = Path.GetFileName(result.XrefPath),
                layers = result.Plan.Select(p => new { p.ArchLayer, action = p.Action.ToString(), requested = p.RequestedAction.ToString(), p.RulePattern, p.Exact, degraded = p.RequestedAction == BaseAction.Drop }),
                warnings = allWarnings,
                degradedFromBind,   // --bind 降级引用式时的失败原因（未降级=null；mode 仍为 "ref"）
            };
            if (reportPath is not null) WriteJsonReport(reportPath, report);
            stdout.WriteLine(JsonSerializer.Serialize(new { outFile = Path.GetFileName(outPath), xref = xrefName, mode = "ref", layers = result.Plan.Count, warnings = allWarnings }, SemanticJsonOpts));
            return 0;
        }
        // 编译强制偏差：brief 写 ACadSharp.IO.DwgException——3.8.35 无此类型（实测 CS0234），异常在 ACadSharp.Exceptions。
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ACadSharp.Exceptions.DwgException or ArgumentException)
        { stderr.WriteLine(ex.Message); return 1; }
    }

    private static int BaseVerify(string[] args, string[] positional, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: base verify <宿主.dwg> --arch <建筑图.dwg> [--against <电气图.dwg>] [--rules <yaml>] [--report <json>] [--xref-name <名>]");
            return 1;
        }
        string host = positional[2];
        string arch = RequireOption(args, "--arch");
        string? against = GetOption(args, "--against");
        string? rulesPath = GetOption(args, "--rules");
        string? reportPath = GetOption(args, "--report");
        string xrefName = GetOption(args, "--xref-name") ?? BaseDrawingBuilder.DefaultXrefName;
        var warnings = new List<string>();
        BaseRuleSet rules;
        try { rules = BaseRuleSources.Load(agentDir, rulesPath, warnings); }
        catch (InvalidRuleException ex) { stderr.WriteLine(ex.Message); return 1; }
        try
        {
            var report = BaseDrawingVerifier.Verify(host, arch, against, rules, xrefName);
            var obj = new
            {
                hostFile = report.HostFile, archFile = report.ArchFile, elecFile = report.ElecFile,
                criteria = report.Criteria.Select(c => new { name = c.Name, passed = c.Passed, summary = c.Summary }),
                diffs = report.Diffs, warnings,
            };
            if (reportPath is not null) WriteJsonReport(reportPath, obj);
            stdout.WriteLine(JsonSerializer.Serialize(obj, SemanticJsonOpts));
            return 0;   // 不设硬门禁：差异只进报告
        }
        // 编译强制偏差（同 BasePrepare）：brief 写 ACadSharp.IO.DwgException——3.8.35 无此类型，异常在 ACadSharp.Exceptions。
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ACadSharp.Exceptions.DwgException or ArgumentException)
        { stderr.WriteLine(ex.Message); return 1; }
    }

    private static void WriteJsonReport(string path, object report)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(report, SemanticJsonOpts));
    }
}
