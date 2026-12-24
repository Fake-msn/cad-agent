using System.Text;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
using CadAgent.Data.Clauses;
using CadAgent.Data.Rules;
using CadAgent.Data.Semantic;

namespace CadAgent.View.Services;

public sealed record ChatQueryOutcome(bool Hit, string Text);

/// <summary>
/// 查询线「检索执行 + 0 命中兜底」段（spec §2.3）：确定性、零改写、每条挂来源。
/// 查询构造（术语扩展词组）由 ChatRouter/LLM 产出的 route.Terms 提供，本类不调 LLM
/// （clause-ask 例外：检索后交 ClauseAskService 组织答案，引文校验/拒答沿用原口径）。
/// </summary>
public sealed class ChatQueryService
{
    private readonly DrawingSession _session;
    private readonly string _projectDir;
    private readonly string _agentDir;
    private readonly IReadOnlyList<string> _skillDirs;
    private readonly ILlmClient? _llm;
    private string? _standardsCache;

    public ChatQueryService(DrawingSession session, string projectDir,
        IReadOnlyList<string> skillDirs, ILlmClient? llm = null)
    {
        _session = session;
        _projectDir = projectDir;
        _agentDir = Path.Combine(projectDir, ".cadagent");
        _skillDirs = skillDirs;
        _llm = llm;
    }

    public async Task<ChatQueryOutcome> ExecuteAsync(ChatRoute route, CancellationToken ct = default)
    {
        try
        {
            return route.Capability switch
            {
                ChatCapabilities.Rooms => Rooms(route),
                ChatCapabilities.Storeys => Storeys(route),
                ChatCapabilities.Building => Building(),
                ChatCapabilities.ClauseSearch => ClauseSearchRoute(route),
                ChatCapabilities.ClauseAsk => await ClauseAskAsync(route, ct),
                ChatCapabilities.Check => Check(),
                _ => new ChatQueryOutcome(false, $"未知查询能力: {route.Capability}"),
            };
        }
        catch (Exception ex)
        {
            return new ChatQueryOutcome(false, $"查询失败: {ex.Message}");
        }
    }

    private SemanticOverlay LoadOverlay()
    {
        string p = Path.Combine(_agentDir, "semantic.json");
        return File.Exists(p) ? SemanticOverlay.Load(p) : new SemanticOverlay();
    }

    private static ChatQueryOutcome ZeroHit(ChatRoute route, string what) =>
        new(false, $"没找到{what}（检索词：{string.Join("、", route.Terms)}）。可以换个说法，或补充更具体的关键词。");

    private ChatQueryOutcome Rooms(ChatRoute route)
    {
        var overlay = LoadOverlay();
        var terms = route.Terms;
        var rooms = overlay.RoomCandidates
            .Where(c => !c.Rejected)
            .Where(c => terms.Count == 0 || terms.Any(t => (c.Name ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (rooms.Count == 0) return ZeroHit(route, "房间候选");
        var sb = new StringBuilder();
        sb.AppendLine($"房间候选 {rooms.Count} 个：");
        foreach (var r in rooms)
            sb.AppendLine($"- {r.Id} {r.Name ?? "(未命名)"}｜幅面 {r.SheetId ?? "-"}｜面积 {r.AreaM2:F1} m²｜置信度 {r.Confidence:F2}｜{(r.Confirmed ? "已确认" : "待确认")}");
        return new ChatQueryOutcome(true, sb.ToString().TrimEnd());
    }

    private ChatQueryOutcome Storeys(ChatRoute route)
    {
        var overlay = LoadOverlay();
        if (overlay.Storeys.Count == 0) return ZeroHit(route, "楼层归属");
        var sb = new StringBuilder();
        sb.AppendLine($"楼层归属 {overlay.Storeys.Count} 条：");
        foreach (var s in overlay.Storeys)
            sb.AppendLine($"- {s.SheetId}｜{(string.IsNullOrEmpty(s.FloorLabel) ? s.Kind.ToString() : s.FloorLabel)}｜楼层 [{string.Join(",", s.Floors)}]｜{(s.Confirmed ? "已确认" : s.RequiresConfirmation ? "待确认" : "自动")}");
        return new ChatQueryOutcome(true, sb.ToString().TrimEnd());
    }

    private ChatQueryOutcome Building()
    {
        var overlay = LoadOverlay();
        BuildingRecord? building = null;
        string bp = Path.Combine(_agentDir, "building.json");
        if (File.Exists(bp))
        {
            try { building = JsonSerializer.Deserialize<BuildingRecord>(File.ReadAllText(bp)); }
            catch (JsonException) { building = null; }
        }
        BuildingFacts facts = BuildingFactsAssembler.Assemble(overlay, _session.Sheets, building, _session.ComputeHash());
        if (facts.Floors.Count == 0 && facts.UnassignedSheets.Count == 0 && facts.UnassignedRooms.Count == 0)
            return new ChatQueryOutcome(false, "暂无楼层事实（请先 semantic scan 并确认楼层归属）");
        string md = BuildingDescriptionService.RenderFacts(facts, Path.GetFileName(_session.SourcePath));
        return new ChatQueryOutcome(true, md);
    }

    private string? FindStandardsDir()
    {
        if (_standardsCache is not null) return _standardsCache;
        var dir = new DirectoryInfo(_projectDir);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string c = Path.Combine(dir.FullName, "standards-src");
            if (Directory.Exists(c)) { _standardsCache = c; return c; }
        }
        return null;
    }

    /// <summary>多词合并去重检索（确定性）：按 Id 取最高分，分数降序 + Id Ordinal，取 top limit。</summary>
    private List<ClauseHit>? Retrieve(ChatRoute route, out string? error, int limit = 10)
    {
        error = null;
        string? standards = FindStandardsDir();
        if (standards is null) { error = "未找到 standards-src（条款索引不可用）"; return null; }
        var load = ClauseIndexStore.Current(_agentDir, standards, Path.Combine(_agentDir, "clauses-src"));
        if (load.Index is null) { error = load.Error ?? "条款索引不可用"; return null; }
        var merged = new Dictionary<string, ClauseHit>(StringComparer.Ordinal);
        foreach (string term in route.Terms)
            foreach (var hit in ClauseSearch.Search(load.Index, term, limit: 20))
                if (!merged.TryGetValue(hit.Clause.Id, out var cur) || hit.Score > cur.Score)
                    merged[hit.Clause.Id] = hit;
        return merged.Values
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Clause.Id, StringComparer.Ordinal)
            .Take(limit)
            .ToList();
    }

    private static string Excerpt(string text, int max)
    {
        string s = text.Replace("\r", "").Replace("\n", " ");
        return s.Length <= max ? s : s[..max] + "…";
    }

    private ChatQueryOutcome ClauseSearchRoute(ChatRoute route)
    {
        var hits = Retrieve(route, out string? err);
        if (hits is null) return new ChatQueryOutcome(false, err!);
        if (hits.Count == 0) return ZeroHit(route, "条款");
        var sb = new StringBuilder();
        sb.AppendLine($"条款命中 {hits.Count} 条（检索词：{string.Join("、", route.Terms)}）：");
        foreach (var h in hits)
        {
            var c = h.Clause;
            sb.AppendLine($"- [{c.StandardKey} {c.Clause}] {c.Title}（{c.SourceFile}）：{Excerpt(c.Text, 120)}");
        }
        return new ChatQueryOutcome(true, sb.ToString().TrimEnd());
    }

    private async Task<ChatQueryOutcome> ClauseAskAsync(ChatRoute route, CancellationToken ct)
    {
        var hits = Retrieve(route, out string? err, limit: 8);
        if (hits is null) return new ChatQueryOutcome(false, err!);
        if (hits.Count == 0) return ZeroHit(route, "条款");
        if (_llm is null)
            return new ChatQueryOutcome(false, "条款问答需要聊天模型（请先在设置页配置 LLM 档案）");
        string question = string.Join(" ", route.Terms);
        ClauseAskResult r;
        try { r = await Task.Run(() => ClauseAskService.Ask(question, hits, _llm), ct); }
        catch (Exception ex) { return new ChatQueryOutcome(false, $"条款问答失败: {ex.Message}"); }
        return r.Ok
            ? new ChatQueryOutcome(true, r.Answer ?? "")
            : new ChatQueryOutcome(false, $"支撑不住，拒答：{r.RefusalReason}");
    }

    private ChatQueryOutcome Check()
    {
        var packages = _skillDirs.Select(SkillLoader.LoadDirectory).ToList();
        SkillSet ruleSet = SkillSet.Compose(BuiltinRules.Load(), packages);
        var adjudications = AdjudicationSet.Load(Path.Combine(_agentDir, "adjudications.json"));
        var overlay = LoadOverlay();
        CheckSummary summary = ViewRuleEngine.Create().Evaluate(ruleSet.AllRules, _session, overlay, adjudications);
        var sb = new StringBuilder();
        sb.AppendLine($"检查完成：执行 {summary.RulesRun} 条规则，跳过 {summary.RulesSkipped} 条，问题 {summary.Issues.Count} 条。");
        foreach (var i in summary.Issues.Take(20))
            sb.AppendLine($"- [{i.Force}] {i.RuleId} {i.Message}");
        if (summary.Issues.Count > 20) sb.AppendLine($"…其余 {summary.Issues.Count - 20} 条见问题清单");
        return new ChatQueryOutcome(true, sb.ToString().TrimEnd());
    }
}
