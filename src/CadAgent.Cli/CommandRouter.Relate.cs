using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Relations;
using CadAgent.Data.Semantic;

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

        var facts = RelationExtractor.Extract(new RelationInput(overlay, walked, archInfo, rules,
            Path.GetFileName(source), hashes));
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
}
