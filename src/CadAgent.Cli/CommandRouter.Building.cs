using System.Globalization;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using CadAgent.Llm;

namespace CadAgent.Cli;

/// <summary>切片#6：building confirm-floors / describe（spec §8/§9/§10）。描述层只读，不参与闸口。</summary>
public static partial class CommandRouter
{
    private static string BuildingRecordPath(string agentDir) => Path.Combine(agentDir, "building.json");

    private static BuildingRecord? LoadBuildingRecord(string agentDir, SqliteAuditStore audit,
        OperatorIdentity op, string session, TextWriter stderr)
    {
        string p = BuildingRecordPath(agentDir);
        if (!File.Exists(p)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<BuildingRecord>(File.ReadAllText(p));
            return r;
        }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "building", "building-facts-failed", p,
                JsonSerializer.Serialize(new { reason = "building.json 损坏", error = ex.Message }), "", "", "", ""));
            stderr.WriteLine($"building.json 损坏，按未录入处理: {ex.Message}");
            return null;                                   // 视为未录入，绝不猜层数
        }
    }

    private static int BuildingConfirmFloors(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string floors = RequireOption(args, "--floors");
        if (!int.TryParse(floors, NumberStyles.Integer, CultureInfo.InvariantCulture, out int above) || above <= 0)
        { stderr.WriteLine($"用法: --floors 须为正整数（收到 {floors}）"); return 1; }
        int? below = null;
        string? belowRaw = GetOption(args, "--below");
        int b = 0;                       // 先声明后 out（短路条件中 out 变量在 else 分支非确定赋值，CS0165）
        if (belowRaw is not null && (!int.TryParse(belowRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out b) || b < 0))
        { stderr.WriteLine($"用法: --below 须为非负整数（收到 {belowRaw}）"); return 1; }
        else if (belowRaw is not null) below = b;

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        var rec = new BuildingRecord(above, below, op.Account, DateTimeOffset.UtcNow);
        string p = BuildingRecordPath(agentDir);
        string tmp = p + ".tmp";
        // 偏差②（brief 测试逐字 `"Above":3`）：紧凑序列化（WriteIndented 会产 `"Above": 3` 带空格）。
        File.WriteAllText(tmp, JsonSerializer.Serialize(rec));
        File.Move(tmp, p, overwrite: true);
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "building", "building-floors-confirmed", p,
            JsonSerializer.Serialize(new { above, below }), "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new { above, below, confirmedBy = op.Account }, JsonOpts));
        return 0;
    }

    private static int BuildingDescribe(string[] args, string drawingPath, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        BuildingFacts facts;
        try
        {
            var drawing = DrawingSession.Load(drawingPath);
            var walked = BlockWalker.Walk(drawing.Doc, drawing.Sheets).ToList();
            var building = LoadBuildingRecord(agentDir, audit, op, session, stderr);
            facts = BuildingFactsAssembler.Assemble(overlay, drawing.Sheets, building, drawing.ComputeHash())
                with { DesignNoteEvidence = DesignNoteFloorScanner.Scan(walked) };
        }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "building", "building-facts-failed", drawingPath,
                JsonSerializer.Serialize(new { error = ex.Message }), "", "", "", ""));
            stderr.WriteLine($"事实组装失败: {ex.Message}");
            return 1;
        }

        return BuildingDescribeFromFacts(args, facts, drawingPath, agentDir, session, audit, op, stdout, stderr);
    }

    /// <summary>
    /// describe 的事实后半段（R4 空事实直测缝）：exit-2 判据 → 渲染 → 先落盘后审计 building-described。
    /// 判据=四桶全空（R4 逐字）：Floors（含各层 Own/Shared Sheets）/ UnassignedSheets /
    /// UnassignedRooms / 其余事实（DesignNoteEvidence）。纯 DXF 夹具恒有默认幅面 S0 →
    /// UnassignedSheets 非空 → 该分支 CLI 不可达，故留此 internal 缝供空事实直测。
    /// </summary>
    internal static int BuildingDescribeFromFacts(string[] args, BuildingFacts facts, string drawingPath,
        string agentDir, string session, SqliteAuditStore audit, OperatorIdentity op,
        TextWriter stdout, TextWriter stderr)
    {
        if (facts.Floors.Count == 0 && facts.UnassignedSheets.Count == 0
            && facts.UnassignedRooms.Count == 0 && facts.DesignNoteEvidence.Count == 0)
        { stderr.WriteLine("无事实可描述：请先 semantic scan（含自动深读）后重试"); return 2; }

        string drawingName = Path.GetFileName(drawingPath);
        DescriptionResult result;
        if (args.Contains("--no-llm"))
            result = new DescriptionResult(BuildingDescriptionService.RenderFacts(facts, drawingName), DescriptionMode.Facts, "no-llm");
        else
            result = TryRenderWithLlm(args, facts, drawingName, agentDir, audit, op, session, stderr);

        string outPath = GetOption(args, "--out")
            ?? Path.Combine("outputs", "building-describe", $"{Path.GetFileNameWithoutExtension(drawingPath)}-{DateTime.Now:yyyyMMdd-HHmmss}.md");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllText(outPath, result.Markdown);           // 先落盘后审计（#2 save-before-audit）

        string mode = result.Mode == DescriptionMode.Llm ? "llm" : "facts";
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "building", "building-described", drawingPath,
            JsonSerializer.Serialize(new
            {
                mode,
                reason = result.Reason,
                floors = facts.Floors.Count,
                rooms = facts.Floors.Sum(f => f.Rooms.Count) + facts.UnassignedRooms.Count,
                facts = facts.Floors.Sum(f => f.Rooms.Count) + facts.UnassignedRooms.Count + facts.UnassignedSheets.Count + 1,
                outPath,
            }), "", "", "", ""));

        // 偏差①（brief 测试逐字断言 `mode=facts`）：stdout 用 key=value 摘要行——JSON `"mode": "facts"`
        // 无 `=` 子串，二者不可兼得，测试逐字优先（见报告）。
        stdout.WriteLine($"mode={mode} reason={result.Reason ?? ""} floors={facts.Floors.Count} outPath={outPath}");
        return 0;
    }

    private static DescriptionResult TryRenderWithLlm(string[] args, BuildingFacts facts, string drawingName,
        string agentDir, SqliteAuditStore audit, OperatorIdentity op, string session, TextWriter stderr)
    {
        string factsMd = BuildingDescriptionService.RenderFacts(facts, drawingName);
        // profile/key 解析：照抄 CommandRouter.Llm.cs:20-30 的 configPath/keysDir 推导（llm-profiles.json 同源）。
        string configPath = Path.Combine(agentDir, "llm-profiles.json");
        string keysDir = Path.Combine(agentDir, "keys");
        var store = LlmConfigStore.Load(configPath);
        string? name = GetOption(args, "--profile") ?? store.ActiveProfileName;
        if (name is null) return new DescriptionResult(factsMd, DescriptionMode.Facts, "no-provider");
        var profile = store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return new DescriptionResult(factsMd, DescriptionMode.Facts, "no-provider");

        // 出境闸：复用 EgressPolicy(agentDir)（Agent/Repl/VisionScan 同源口径，VisionScanMode:179-181）——
        // .cadagent/local-only.txt 硬约束覆盖一切（--confirm-egress 亦不可绕开）；
        // CloudAllowed 首次出境须 --confirm-egress 显式确认（flag 即确认通道：持久化 cloud-consent.json + 留痕）。
        var egress = new EgressPolicy(agentDir);
        var decision = egress.Evaluate(profile, drawingData: true);
        if (decision == EgressDecision.BlockedLocalOnly)
        {
            stderr.WriteLine($"数据出境被本地约束阻止（local-only，profile={profile.Name}）：降级纯事实模式");
            return new DescriptionResult(factsMd, DescriptionMode.Facts, "egress-blocked");
        }
        if (decision == EgressDecision.NeedsFirstCloudConsent)
        {
            if (!args.Contains("--confirm-egress"))
            {
                stderr.WriteLine($"LLM 出境未确认（profile={profile.Name}, policy={profile.DataPolicy}）：降级纯事实模式");
                return new DescriptionResult(factsMd, DescriptionMode.Facts, "egress-not-confirmed");
            }
            egress.ConfirmCloudConsent();
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "building", "egress-consent", profile.Name,
                JsonSerializer.Serialize(new { profile = profile.Name, endpoint = profile.Endpoint }), "", "", "", ""));
        }

        var protector = new DpapiKeyProtector(keysDir);
        string? key = DpapiKeyProtector.ResolveKey(protector, profile.Name);
        if (string.IsNullOrEmpty(key)) return new DescriptionResult(factsMd, DescriptionMode.Facts, "no-provider");

        ILlmClient client = LlmClientFactory?.Invoke(profile, key) ?? new OpenAiClient(profile, key);
        return BuildingDescriptionService.RenderWithLlm(facts, client, drawingName);
    }

    private static int UnknownBuildingSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"building 未知子命令: {sub}（confirm-floors|describe）");
        return 1;
    }
}
