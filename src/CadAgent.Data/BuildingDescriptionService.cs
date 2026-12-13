using System.Text;
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data;

public sealed record DescriptionResult(string Markdown, DescriptionMode Mode, string? Reason);

/// <summary>
/// 逐层描述渲染（切片#6 spec §7/§10）。事实模板是唯一真相源；LLM 模式只做散文改写，
/// 校验器不过即退回模板（失败输出不入交付物）。降级三态留痕：validation-failed / llm-error / no-provider（后者由 CLI 判定）。
/// </summary>
public static class BuildingDescriptionService
{
    private static readonly Regex CitationRx = new(@"\[fact:(?<id>[^\]]+)\]\s*$", RegexOptions.Compiled);
    private static readonly Regex CitationMarkRx = new(@"\[fact:[^\]]+\]", RegexOptions.Compiled);
    private static readonly Regex NumberRx = new(@"\d+(?:\.\d+)?", RegexOptions.Compiled);

    public static string RenderFacts(BuildingFacts facts, string drawingName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {drawingName} 逐层描述");
        sb.AppendLine();
        sb.AppendLine("> 模式: 纯事实（每条陈述可回指 `[fact:…]`）");
        if (facts.RoomsStale) sb.AppendLine("> **房间事实已过期**（RoomSourceHash 与当前图纸不符），请重扫后再描述");
        sb.AppendLine();

        sb.AppendLine("## 楼层");
        if (facts.Floors.Count == 0) sb.AppendLine("（无可归属楼层）");
        foreach (var f in facts.Floors)
        {
            sb.AppendLine($"### {(f.Number is null ? f.Label : $"{f.Label} 层")} [fact:{f.FactId}]");
            foreach (var s in f.OwnSheets)
                sb.AppendLine($"- 独立平面：{s.Name}（图号 {s.Number ?? "-"}）[fact:{s.FactId}]");
            foreach (var s in f.SharedSheets)
                sb.AppendLine($"- 共享平面：{s.Name}（覆盖 {string.Join("/", s.PendingFloors)} 层）[fact:{s.FactId}]");
            foreach (var r in f.Rooms)
                sb.AppendLine($"- 房间：{r.Name} {r.AreaM2:F2} m²（{r.State}"
                    + (r.SharedAcross.Count > 0 ? $"，共享自 {string.Join("/", r.SharedAcross)} 层图纸" : "")
                    + $"）[fact:{r.FactId}]");
            sb.AppendLine();
        }

        sb.AppendLine("## 待确认归属");
        if (facts.UnassignedSheets.Count == 0) sb.AppendLine("（无）");
        foreach (var s in facts.UnassignedSheets)
            sb.AppendLine($"- 幅面 {s.Name}（候选楼层 {(s.PendingFloors.Count > 0 ? string.Join("/", s.PendingFloors) : "无")}）"
                + $"，需 `semantic confirm-storey --sheet {s.SheetId} --floors <…>` [fact:{s.FactId}]");

        sb.AppendLine();
        sb.AppendLine("## 未归属房间");
        if (facts.UnassignedRooms.Count == 0) sb.AppendLine("（无）");
        foreach (var r in facts.UnassignedRooms)
            sb.AppendLine($"- {r.Name} {r.AreaM2:F2} m²（{r.State}）[fact:{r.FactId}]");

        sb.AppendLine();
        sb.AppendLine("## 核对");
        var rc = facts.Reconciliation;
        sb.AppendLine($"- 权威层数：{(rc.AuthoritativeAbove is null && rc.AuthoritativeBelow is null ? "未提供" : $"地上 {rc.AuthoritativeAbove?.ToString() ?? "未提供"} / 地下 {rc.AuthoritativeBelow?.ToString() ?? "未提供"}")} [fact:building:floors]");
        sb.AppendLine($"- 独立平面覆盖：{(rc.IndependentFloors.Count == 0 ? "无" : string.Join(",", rc.IndependentFloors))} [fact:building:floors]");
        sb.AppendLine($"- 共享平面覆盖：{(rc.SharedFloors.Count == 0 ? "无" : string.Join(",", rc.SharedFloors))} [fact:building:floors]");
        sb.AppendLine($"- 缺失：{(rc.Missing.Count == 0 ? "无" : string.Join(",", rc.Missing))} [fact:building:floors]");
        sb.AppendLine($"- 超出：{(rc.Extra.Count == 0 ? "无" : string.Join(",", rc.Extra))} [fact:building:floors]");
        return sb.ToString();
    }

    public static DescriptionResult RenderWithLlm(BuildingFacts facts, ILlmClient client, string drawingName)
    {
        string factsMd = RenderFacts(facts, drawingName);
        string prompt =
            "你是施工图描述助手。下面是结构化事实 Markdown，每条陈述都以 [fact:ID] 结尾。\n" +
            "请只把这些事实改写成中文散文式的逐层描述，要求：\n" +
            "1) 每条陈述必须以 [fact:ID] 结尾，ID 只能来自原文；\n" +
            "2) 不得引入原文没有的数字、名称或楼层；\n" +
            "3) 不要输出标题行与代码块。\n\n" + factsMd;
        string reply;
        try
        {
            var resp = client.ChatAsync(new ChatRequest(new[]
            {
                new ChatMessage("system", "只做事实改写，不得新增事实。"),
                new ChatMessage("user", prompt),
            }, MaxTokens: 2000)).GetAwaiter().GetResult();
            reply = resp.Content ?? "";
        }
        catch (Exception ex) when (ex is LlmException or HttpRequestException or TaskCanceledException)
        {
            return new DescriptionResult(factsMd, DescriptionMode.Facts, "llm-error");
        }

        if (!Validate(reply, facts, out string reason))
            return new DescriptionResult(factsMd, DescriptionMode.Facts, "validation-failed");
        return new DescriptionResult($"# {drawingName} 逐层描述\n\n> 模式: LLM 改写（已通过事实校验器）\n\n{reply.Trim()}\n",
            DescriptionMode.Llm, null);
    }

    internal static bool Validate(string body, BuildingFacts facts, out string reason)
    {
        reason = "";
        var ids = new HashSet<string>(StringComparer.Ordinal) { "building:floors" };
        var numbersById = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var f in facts.Floors)
        {
            ids.Add(f.FactId);
            numbersById[f.FactId] = Numbers(f.Number?.ToString(), f.Label);
            foreach (var s in f.OwnSheets.Concat(f.SharedSheets))
            {
                ids.Add(s.FactId); numbersById[s.FactId] = Numbers(s.Name, s.Number);
            }
            foreach (var r in f.Rooms)
            {
                ids.Add(r.FactId);
                numbersById[r.FactId] = Numbers(r.Name, r.AreaM2.ToString("F2"), r.AreaM2.ToString("0.##"));
            }
        }
        foreach (var s in facts.UnassignedSheets) { ids.Add(s.FactId); numbersById[s.FactId] = Numbers(s.Name, s.Number); }
        foreach (var r in facts.UnassignedRooms)
        {
            ids.Add(r.FactId);
            numbersById[r.FactId] = Numbers(r.Name, r.AreaM2.ToString("F2"), r.AreaM2.ToString("0.##"));
        }

        var bullets = body.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("- ") || l.StartsWith("* ")).ToList();
        if (bullets.Count == 0) { reason = "no-bullets"; return false; }

        foreach (string line in bullets)
        {
            var m = CitationRx.Match(line);
            if (!m.Success) { reason = "missing-citation"; return false; }
            string id = m.Groups["id"].Value;
            if (!ids.Contains(id)) { reason = $"unknown-fact:{id}"; return false; }

            var allowed = numbersById.TryGetValue(id, out var set) ? set : new HashSet<string>();
            if (id == "building:floors")
                allowed = new HashSet<string>(facts.Reconciliation.IndependentFloors
                    .Concat(facts.Reconciliation.SharedFloors).Concat(facts.Reconciliation.Missing)
                    .Concat(facts.Reconciliation.Extra)
                    .Select(x => x.ToString())
                    .Concat(new[] { facts.Reconciliation.AuthoritativeAbove?.ToString() ?? "", facts.Reconciliation.AuthoritativeBelow?.ToString() ?? "" })
                    .Where(s => s.Length > 0).SelectMany(s => NumberRx.Matches(s).Select(x => x.Value)), StringComparer.Ordinal);

            // R1：FactId 可含数字（sheet:S0→"0"），引用段不算陈述数字——只对剥掉 [fact:…] 后的陈述文本抽数字。
            foreach (Match num in NumberRx.Matches(CitationMarkRx.Replace(line, "")))
                if (!allowed.Contains(num.Value)) { reason = $"number-not-in-fact:{id}:{num.Value}"; return false; }
        }
        return true;
    }

    private static HashSet<string> Numbers(params string?[] texts)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in texts.Where(t => !string.IsNullOrEmpty(t)))
            foreach (Match m in NumberRx.Matches(t!)) set.Add(m.Value);
        return set;
    }
}
