using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data;
using CadAgent.Data.Clauses;
using CadAgent.Data.Relations;
using CadAgent.Data.Semantic;
using CadAgent.Llm;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    private static readonly JsonSerializerOptions RelationArchJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static int Relate(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2)
        {
            stderr.WriteLine("relate 需要子命令: extract|list|room|system|show|ask");
            return 1;
        }
        return positional[1] switch
        {
            "extract" => RelateExtract(args, positional, agentDir, session, stdout, stderr),
            "list" => RelateList(args, agentDir, stdout, stderr),
            "room" => RelateRoomOrSystem(args, positional, agentDir, stdout, stderr, byRoom: true),
            "system" => RelateRoomOrSystem(args, positional, agentDir, stdout, stderr, byRoom: false),
            "show" => RelateShow(args, positional, agentDir, stdout, stderr),
            "ask" => RelateAsk(args, positional, agentDir, session, stdout, stderr),
            _ => UnknownRelateSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownRelateSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 relate 子命令: {sub}（可用: extract|list|room|system|show|ask）");
        return 1;
    }

    /// <summary>
    /// Important 2 测试缝：RelateExtract 在 RelationExtractor.Extract 之后、SHA-after 核对之前
    /// 注入（仅测试用：中途改写源图验证原件只读不变量；生产恒 null 不调用）。与 VisionScanSpawn 同口径。
    /// </summary>
    internal static Action? RelateExtractProbeForTests;

    /// <summary>测试缝：--vision 图形读图 relay（生产 null → 拉起 View dll 进程）。</summary>
    internal static Func<string[], (int Code, string Stdout, string Stderr)>? VisionGraphicRunnerForTests;

    private static (int Code, string Stdout, string Stderr) RunVisionGraphic(string[] gargs)
    {
        if (VisionGraphicRunnerForTests is { } fake) return fake(gargs);
        string viewDll = Path.Combine(AppContext.BaseDirectory, "CadAgent.View.dll");
        if (!File.Exists(viewDll)) return (1, "", "未找到视图程序集");
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet", BuildVisionScanArgs(viewDll, gargs))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        var o = proc.StandardOutput.ReadToEndAsync();
        var e = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, o.GetAwaiter().GetResult(), e.GetAwaiter().GetResult());
    }

    /// <summary>relate extract <图纸> [--project] [--rules]：纯读原件→work copy→提取→落盘→审计。</summary>
    private static int RelateExtract(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: cadagent relate extract <图纸路径> [--project <dir>] [--rules <yaml>]");
            return 1;
        }
        string source = positional[2];
        if (!File.Exists(source)) { stderr.WriteLine($"图纸不存在: {Path.GetFileName(source)}"); return 1; }

        string semanticPath = Path.Combine(agentDir, "semantic.json");
        if (!File.Exists(semanticPath))
        {
            stderr.WriteLine("缺少 semantic.json：请先 semantic scan --drawing <图纸> [--skill <技能包>]");
            return 1;
        }
        // Minor 6（TOCTOU）：semantic 哈希在 Load 之前算——记录的哈希=被消费字节。
        var semanticHash = RelationStore.Sha256Hex(semanticPath);
        SemanticOverlay overlay;
        try { overlay = SemanticOverlay.Load(semanticPath); }
        catch (Exception ex) { stderr.WriteLine($"semantic.json 损坏: {ex.Message}"); return 1; }
        if (overlay.RoomCandidates.Count == 0)
        {
            stderr.WriteLine("无 RoomCandidates：请先运行 semantic rooms（房间候选）");
            return 1;
        }
        if (overlay.Storeys.Count == 0)
        {
            stderr.WriteLine("无 Storeys：请先运行 semantic storeys（楼层归属）");
            return 1;
        }

        var warnings = new List<string>();
        var rules = RelationRuleSources.Load(agentDir, GetOption(args, "--rules"), warnings, out var rulesHash);

        var shaBefore = Sha256(source);
        var dir = RelationStore.DirFor(agentDir);
        Directory.CreateDirectory(dir);
        var workCopy = Path.Combine(dir, Path.GetFileNameWithoutExtension(source) + ".work" + Path.GetExtension(source));
        File.Copy(source, workCopy, overwrite: true);
        DeleteStaleWorkingSidecar(workCopy);
        DrawingSession doc;
        try { doc = DrawingSession.Load(workCopy); }
        catch (Exception ex) { stderr.WriteLine($"读图失败: {ex.Message}"); return 1; }
        var walked = BlockWalker.Walk(doc.Doc, doc.Sheets).ToList();

        ArchFacts? archInfo = null;
        string archPath = Path.Combine(agentDir, "archinfo", "arch-info.json");
        if (File.Exists(archPath))
        {
            try { archInfo = JsonSerializer.Deserialize<ArchFacts>(File.ReadAllText(archPath), RelationArchJsonOpts); }
            catch (Exception ex) { warnings.Add($"arch-info 对账跳过（读取失败: {ex.GetType().Name}）"); }
        }
        else warnings.Add("arch-info 对账跳过（无 arch-info.json）");

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["semantic"] = semanticHash,
            ["archinfo"] = File.Exists(archPath) ? RelationStore.Sha256Hex(archPath) : "<absent>",
            ["rules"] = rulesHash,
        };

        IReadOnlyList<SemanticAnnotation>? extraAnn = null;
        IReadOnlyList<RelationLabelHint>? labelHints = null;
        List<RelationAmbiguity>? visionAmb = null;
        if (args.Contains("--vision"))
        {
            if (!args.Contains("--confirm-egress"))
            {
                stderr.WriteLine("--vision 需 --confirm-egress 明确确认首次云端出境");
                return 1;
            }
            int maxBlocks = 20;
            if (GetOption(args, "--vision-max-blocks") is { Length: > 0 } mb && (!int.TryParse(mb, out maxBlocks) || maxBlocks <= 0))
            { stderr.WriteLine($"--vision-max-blocks 须为正整数: {mb}"); return 1; }
            var candidates = RelationVisionGate.FindCandidates(overlay, walked, maxBlocks);
            if (candidates.Count == 0) warnings.Add("--vision：无认不出块（候选 0），跳过视觉补盲");
            else
            {
                string blocksPath = Path.Combine(dir, "vision-blocks.json");
                File.WriteAllText(blocksPath, JsonSerializer.Serialize(candidates.Select(c => new { block = c.BlockName, handle = c.Handle })));
                var gargs = new List<string> { "--vision-graphic", "--drawing", workCopy,
                    "--project", Path.GetDirectoryName(Path.GetFullPath(agentDir))!, "--blocks", blocksPath, "--confirm-egress" };
                if (GetOption(args, "--profile") is { Length: > 0 } vp) { gargs.Add("--name"); gargs.Add(vp); }
                var (vrc, vout, verr) = RunVisionGraphic(gargs.ToArray());
                if (vrc != 0) { stderr.WriteLine($"视觉补盲读图失败（exit {vrc}）: {verr.Trim()}"); return 1; }
                var gated = RelationVisionGate.Gate(candidates, RelationVisionGate.ParseGraphicResults(vout), walked);
                extraAnn = gated.ExtraAnnotations;
                labelHints = gated.LabelHints;
                visionAmb = gated.Ambiguities.ToList();
            }
        }
        var facts = RelationExtractor.Extract(new RelationInput(overlay, walked, archInfo, rules,
            Path.GetFileName(source), hashes, ExtraAnnotations: extraAnn, LabelHints: labelHints));
        if (visionAmb is { Count: > 0 }) facts = facts with { Ambiguities = facts.Ambiguities.Concat(visionAmb).ToList() };
        // 拼接顺序沿 T4 修复轮 Minor 7（先 facts 后 CLI，对齐 CommandRouter.ArchInfo 先例）——
        // 计划原文 warnings 先序为修复前旧口径，不回退。
        facts = facts with { Warnings = facts.Warnings.Concat(warnings).ToList() };

        RelateExtractProbeForTests?.Invoke();   // 测试缝：生产恒 null 不调用（Extract 后、SHA-after 核对前）

        if (Sha256(source) != shaBefore) { stderr.WriteLine("原件 SHA 变化——中止（违反不变量 9）"); return 1; }

        RelationStore.Save(RelationStore.PathFor(agentDir), facts);
        File.WriteAllText(RelationStore.ReportPathFor(agentDir), RelationReport.Render(facts, Path.GetFileName(source)));

        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "relate", "relate-extract", Path.GetFileName(source),
                JsonSerializer.Serialize(new
                {
                    components = facts.Components.Count,
                    systemEdges = facts.SystemEdges.Count,
                    roomEdges = facts.RoomEdges.Count,
                    floorEdges = facts.FloorEdges.Count,
                    ambiguities = facts.Ambiguities.Count,
                    noSystem = facts.Residuals.NoSystem.Count,
                    noRoom = facts.Residuals.NoRoom.Count,
                    noFloor = facts.Residuals.NoFloor.Count,
                    sourceHashes = hashes.ToDictionary(kv => kv.Key, kv => kv.Value.Length > 8 ? kv.Value[..8] : kv.Value),
                }), "", "", "", ""));
        }
        stdout.WriteLine(RelationJson.Serialize(facts));
        return 0;
    }

    private sealed record RelateRow(string FactId, string Handle, string? SheetId, string Class,
        string? Name, string? Code, string System, string? RoomId, string? RoomName, int? FloorNumber, string? Kind);

    private static (RelationFacts? Facts, int Code) LoadRelationsOrFail(string[] args, string agentDir, TextWriter stderr)
    {
        string path = RelationStore.PathFor(agentDir);
        if (!File.Exists(path)) { stderr.WriteLine("关系事实未建：请先 relate extract <图纸>"); return (null, 1); }
        RelationFacts? facts;
        try { facts = RelationStore.Load(path); }
        catch (Exception ex) { stderr.WriteLine($"relations.json 损坏: {ex.Message}"); return (null, 1); }
        var current = RelationStore.ComputeSourceHashes(agentDir, GetOption(args, "--rules"), new List<string>());
        var stale = RelationStore.CheckStale(facts!, current);
        if (stale is not null) { stderr.WriteLine(stale); return (null, 1); }
        return (facts, 0);
    }

    private static List<RelateRow> BuildRelateRows(RelationFacts f, string? system, string? roomId, int? floor, string? cls)
    {
        var rows = new List<RelateRow>();
        foreach (var c in f.Components)
        {
            string sy = f.SystemEdges.FirstOrDefault(e => e.ComponentId == c.FactId)?.System ?? "";
            var rm = f.RoomEdges.FirstOrDefault(e => e.ComponentId == c.FactId);
            var fls = f.FloorEdges.Where(e => e.ComponentId == c.FactId).ToList();
            if (fls.Count == 0) rows.Add(new RelateRow(c.FactId, c.Handle, c.SheetId, c.Class.ToString(), c.Name, c.Code, sy, rm?.RoomId, rm?.RoomName, null, null));
            else foreach (var fe in fls)
                rows.Add(new RelateRow(c.FactId, c.Handle, c.SheetId, c.Class.ToString(), c.Name, c.Code, sy, rm?.RoomId, rm?.RoomName, fe.FloorNumber, fe.Kind?.ToString()));
        }
        return rows
            .Where(r => system is null || string.Equals(r.System, system, StringComparison.OrdinalIgnoreCase))
            .Where(r => roomId is null || string.Equals(r.RoomId, roomId, StringComparison.Ordinal))
            .Where(r => floor is null || r.FloorNumber == floor)
            .Where(r => cls is null || string.Equals(r.Class, cls, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.System, StringComparer.Ordinal).ThenBy(r => r.RoomId ?? "", StringComparer.Ordinal)
            .ThenBy(r => r.Handle, StringComparer.Ordinal).ThenBy(r => r.FloorNumber ?? 0)
            .ToList();
    }

    private static string RelateLine(RelateRow r) =>
        $"{r.FactId}\t{r.System}\t{r.RoomName ?? "-"}\t{r.FloorNumber?.ToString() ?? "-"}\t{r.Class}\t{r.Name ?? ""}";

    private static int RelateList(string[] args, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        int? floor = null;
        if (GetOption(args, "--floor") is { Length: > 0 } fl)
        {
            if (!int.TryParse(fl, out int fv)) { stderr.WriteLine($"--floor 不是整数: {fl}"); return 1; }
            floor = fv;
        }
        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;
        var rows = BuildRelateRows(load.Facts, GetOption(args, "--system"), GetOption(args, "--room"), floor, GetOption(args, "--class"));
        if (rows.Count == 0) { stdout.WriteLine("无命中"); return 2; }
        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                rows = rows.Select(r => new
                {
                    factId = r.FactId, handle = r.Handle, sheetId = r.SheetId, @class = r.Class,
                    name = r.Name, code = r.Code, system = r.System, roomId = r.RoomId,
                    roomName = r.RoomName, floorNumber = r.FloorNumber, kind = r.Kind,
                }),
                count = rows.Count,
            }, SemanticJsonOpts));
            return 0;
        }
        foreach (var r in rows) stdout.WriteLine(RelateLine(r));
        return 0;
    }

    private static int RelateRoomOrSystem(string[] args, string[] positional, string agentDir,
        TextWriter stdout, TextWriter stderr, bool byRoom)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine(byRoom ? "用法: cadagent relate room <roomId>" : "用法: cadagent relate system <系统code>");
            return 1;
        }
        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;
        var rows = byRoom
            ? BuildRelateRows(load.Facts, null, positional[2], null, null)
            : BuildRelateRows(load.Facts, positional[2], null, null, null);
        if (rows.Count == 0) { stdout.WriteLine("无命中"); return 2; }
        foreach (var r in rows) stdout.WriteLine(RelateLine(r));
        stdout.WriteLine($"计数: {rows.Count}");
        return 0;
    }

    private static int RelateShow(string[] args, string[] positional, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: cadagent relate show <factId>"); return 1; }
        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;
        var f = load.Facts;
        var c = f.Components.FirstOrDefault(x => string.Equals(x.FactId, positional[2], StringComparison.Ordinal));
        if (c is null) { stdout.WriteLine("无命中"); return 2; }
        var sy = f.SystemEdges.FirstOrDefault(e => e.ComponentId == c.FactId);
        var rm = f.RoomEdges.FirstOrDefault(e => e.ComponentId == c.FactId);
        var fls = f.FloorEdges.Where(e => e.ComponentId == c.FactId).ToList();
        stdout.WriteLine($"Id: {c.FactId}");
        stdout.WriteLine($"Handle: {c.Handle}  Sheet: {c.SheetId ?? "-"}  Class: {c.Class}");
        stdout.WriteLine($"Name: {c.Name ?? ""}  Code: {c.Code ?? ""}");
        stdout.WriteLine($"X,Y: {c.X:0.###},{c.Y:0.###}  Confidence: {c.Confidence}  Provenance: {c.Provenance}  Evidence: {c.Evidence}");
        if (sy is not null) stdout.WriteLine($"System: {sy.System}  Rule: {sy.RuleId}  Confidence: {sy.Confidence}  Evidence: {sy.Evidence}");
        if (rm is not null) stdout.WriteLine($"Room: {rm.RoomId} {rm.RoomName ?? ""}  Confirmed: {rm.RoomConfirmed}  Evidence: {rm.Evidence}");
        foreach (var fe in fls) stdout.WriteLine($"Floor: {fe.FloorNumber?.ToString() ?? "-"} {fe.Kind}  Confidence: {fe.Confidence}  Evidence: {fe.Evidence}");
        return 0;
    }

    private static int RelateAsk(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: cadagent relate ask <问题> [--top-k 16] [--profile <name>] [--confirm-egress] [--rules <yaml>]");
            return 1;
        }
        string question = positional[2];
        int topK = 16;
        if (GetOption(args, "--top-k") is { Length: > 0 } tk && (!int.TryParse(tk, out topK) || topK <= 0))
        { stderr.WriteLine($"--top-k 须为正整数: {tk}"); return 1; }

        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;

        var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
        string? chatName = GetOption(args, "--profile") ?? store.ActiveProfileName;
        var chatProfile = chatName is null ? null
            : store.Profiles.FirstOrDefault(p => string.Equals(p.Name, chatName, StringComparison.OrdinalIgnoreCase));
        if (chatProfile is null) { stderr.WriteLine("未配置聊天 profile（llm add/llm use，或 --profile <name>）"); return 1; }
        var egress = new EgressPolicy(agentDir);
        var decision = egress.Evaluate(chatProfile, drawingData: true);
        if (decision == EgressDecision.BlockedLocalOnly)
        { stderr.WriteLine($"数据出境被本地约束阻止（local-only 或 profile 仅限 localhost，profile={chatProfile.Name}）"); return 1; }
        if (decision == EgressDecision.NeedsFirstCloudConsent)
        {
            if (!args.Contains("--confirm-egress"))
            { stderr.WriteLine($"LLM 出境未确认（profile={chatProfile.Name}, policy={chatProfile.DataPolicy}）：加 --confirm-egress 确认"); return 1; }
            egress.ConfirmCloudConsent();
            using (var consentAudit = OpenAudit(agentDir))
            {
                var op = Identity(agentDir).Current;
                consentAudit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "relate", "egress-consent", chatProfile.Name,
                    JsonSerializer.Serialize(new { profile = chatProfile.Name, endpoint = chatProfile.Endpoint }), "", "", "", ""));
            }
        }
        var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
        string? chatKey = DpapiKeyProtector.ResolveKey(protector, chatProfile.Name);
        if (string.IsNullOrEmpty(chatKey)) { stderr.WriteLine($"未找到档案 {chatProfile.Name} 的密钥（<agentDir>/keys/ 或 CADAGENT_LLM_API_KEY）"); return 1; }

        var hits = RelationRecall.Search(load.Facts!, question, topK);
        if (hits.Count == 0) { stderr.WriteLine("召回为空，拒答"); return 1; }

        RelationAskResult result;
        ILlmClient client = LlmClientFactory?.Invoke(chatProfile, chatKey) ?? new OpenAiClient(chatProfile, chatKey);
        try { result = RelationAskService.Ask(question, hits, client); }
        finally { (client as IDisposable)?.Dispose(); }

        string qHash = ClauseAskService.HashQuestion(question);
        var recalledIds = hits.Select(h => h.FactId).ToList();
        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "relate", "relate-ask", qHash,
                JsonSerializer.Serialize(new
                {
                    questionHash = qHash, recalled = recalledIds, cited = result.CitedIds,
                    model = result.Model ?? chatProfile.Model, refused = !result.Ok, reason = result.RefusalReason,
                }), "", "", "", ""));
        }
        if (!result.Ok)
        {
            int code = result.Answer is null ? 1 : 3;
            stderr.WriteLine(code == 3 ? $"拒答（引用链 fail-closed）: {result.RefusalReason}" : $"拒答: {result.RefusalReason}");
            return code;
        }
        stdout.WriteLine("派生回答，非原文（仅供参考，[fact:ID] 回指关系事实）：");
        stdout.WriteLine(result.Answer);
        stdout.WriteLine($"引用: {string.Join(", ", result.CitedIds)}");
        return 0;
    }
}
