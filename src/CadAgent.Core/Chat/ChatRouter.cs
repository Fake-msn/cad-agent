using System.Text.Json;
using System.Text.RegularExpressions;

namespace CadAgent.Core.Chat;

public static class ChatRouter
{
    public const string HelpText =
        "可用斜杠命令：\n" +
        "/rooms 房间清单 · /storeys 楼层清单 · /building 楼层描述 · /clause <关键词> 条款检索 · /check 规范检查 · /help 帮助\n" +
        "也可以直接写需求（如“给一层商铺布灯，间距3米”）或说裁定/签核/导出。";

    public const string FailClosedText = "没听懂这个请求（路由校验未通过，已拒答，未执行任何动作）。\n" + HelpText;

    public const string NoLlmText =
        "还没配置模型，无法理解自由文字。请到「设置」页添加 LLM 档案（或 CLI 执行 llm add）。\n" + HelpText;

    private static readonly Regex FenceRx = new(@"```(?:json)?\s*(.*?)```", RegexOptions.Singleline | RegexOptions.Compiled);

    public static ChatRoute? TryParseSlash(string input)
    {
        string s = input.Trim();
        if (!s.StartsWith('/')) return null;
        int sp = s.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
        string cmd = (sp < 0 ? s : s[..sp]).ToLowerInvariant();
        string rest = sp < 0 ? "" : s[(sp + 1)..].Trim();
        switch (cmd)
        {
            case "/help": return ChatRoute.Help();
            case "/rooms": return Query(ChatCapabilities.Rooms);
            case "/storeys": return Query(ChatCapabilities.Storeys);
            case "/building": return Query(ChatCapabilities.Building);
            case "/check": return Query(ChatCapabilities.Check);
            case "/clause" when rest.Length > 0:
                return new ChatRoute(ChatRouteKind.Query, ChatCapabilities.ClauseSearch,
                    rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), null, null, null);
            default: return null;
        }
    }

    private static ChatRoute Query(string cap) =>
        new(ChatRouteKind.Query, cap, Array.Empty<string>(), null, null, null);

    public static ChatRoute Parse(string llmContent)
    {
        string? json = ExtractJson(llmContent);
        if (json is null) throw new InvalidChatRouteException("响应不含 JSON 路由对象");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new InvalidChatRouteException($"路由 JSON 非法: {ex.Message}"); }
        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidChatRouteException("路由 JSON 须为对象");
            string route = (Str(root, "route") ?? "").Trim().ToLowerInvariant();
            switch (route)
            {
                case "query": return ParseQuery(root);
                case "draw":
                {
                    string intent = (Str(root, "intent") ?? "").Trim();
                    if (intent.Length == 0) throw new InvalidChatRouteException("draw 需要非空 intent");
                    return new ChatRoute(ChatRouteKind.Draw, ChatCapabilities.Plan,
                        Array.Empty<string>(), null, intent, null);
                }
                case "admin": return ParseAdmin(root);
                case "ask":
                {
                    string q = (Str(root, "question") ?? "").Trim();
                    if (q.Length == 0) throw new InvalidChatRouteException("ask 需要非空 question");
                    return new ChatRoute(ChatRouteKind.Ask, "", Array.Empty<string>(), q, null, null);
                }
                case "help": return ChatRoute.Help();
                default: throw new InvalidChatRouteException($"未知 route: {route}");
            }
        }
    }

    private static ChatRoute ParseQuery(JsonElement root)
    {
        string cap = (Str(root, "capability") ?? "").Trim().ToLowerInvariant();
        if (!ChatCapabilities.QuerySet.Contains(cap)) throw new InvalidChatRouteException($"query 能力不在白名单: {cap}");
        var terms = StrArray(root, "terms").Select(t => t.Trim()).Where(t => t.Length > 0).Distinct().ToList();
        if ((cap == ChatCapabilities.ClauseSearch || cap == ChatCapabilities.ClauseAsk) && terms.Count == 0)
            throw new InvalidChatRouteException($"{cap} 需要非空 terms");
        return new ChatRoute(ChatRouteKind.Query, cap, terms, null, null, null);
    }

    private static ChatRoute ParseAdmin(JsonElement root)
    {
        string cap = (Str(root, "capability") ?? "").Trim().ToLowerInvariant();
        if (!ChatCapabilities.AdminSet.Contains(cap)) throw new InvalidChatRouteException($"admin 能力不在白名单: {cap}");
        var p = StrMap(root, "params");
        switch (cap)
        {
            case ChatCapabilities.Adjudicate:
                if (!p.TryGetValue("ruleId", out var rid) || string.IsNullOrWhiteSpace(rid))
                    throw new InvalidChatRouteException("adjudicate 缺 ruleId");
                if (!p.TryGetValue("reason", out var reason) || string.IsNullOrWhiteSpace(reason))
                    throw new InvalidChatRouteException("adjudicate 缺 reason");
                bool hasForce = p.TryGetValue("force", out var f) && f is "mandatory" or "recommended" or "informational";
                bool hasExempt = p.TryGetValue("exempt", out var ex) && ex == "true";
                if (!hasForce && !hasExempt) throw new InvalidChatRouteException("adjudicate 需要 force 或 exempt");
                break;
            case ChatCapabilities.Signoff:
                if (!p.TryGetValue("txId", out var tx) || string.IsNullOrWhiteSpace(tx))
                    throw new InvalidChatRouteException("signoff 缺 txId");
                if (!p.TryGetValue("approved", out var ap) || ap is not ("true" or "false"))
                    throw new InvalidChatRouteException("signoff 需要 approved=true|false");
                break;
        }
        return new ChatRoute(ChatRouteKind.Admin, cap, Array.Empty<string>(), null, null, p);
    }

    public static string BuildRouterPrompt() => """
        你是 CAD 施工图智能体的需求路由器。阅读用户输入与对话历史，只输出一个 JSON 对象，不要输出任何其他文字。
        JSON 字段：
        {"route":"query|draw|admin|ask|help","capability":"...","terms":["..."],"question":"...","intent":"...","params":{}}
        规则：
        - query：查询类。capability ∈ rooms|storeys|building|clause-search|clause-ask|check。
          clause-search / clause-ask 必须给 terms：第一个是主词，后面是口语到标准术语的扩展词组（如“配电房”→["配电房","变配电室","配电所","变压器室"]）。
        - draw：写图类。capability 填 "plan"，intent 写结合对话历史补全指代后的完整意图文本。
        - admin：权限动作。capability ∈ adjudicate|signoff|export。
          adjudicate 的 params 需 {ruleId, reason, force|exempt}；signoff 需 {txId, approved, comment}；export 需 {}。
        - ask：信息不足需要反问。question 写反问文本。
        - help：用户要帮助。
        若信息不全，输出 ask 反问，不要猜。
        """;

    private static string? ExtractJson(string s)
    {
        var m = FenceRx.Match(s);
        if (m.Success) return m.Groups[1].Value.Trim();
        int first = s.IndexOf('{'), last = s.LastIndexOf('}');
        return first >= 0 && last > first ? s[first..(last + 1)] : null;
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static List<string> StrArray(JsonElement root, string name)
    {
        var list = new List<string>();
        if (root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Array)
            foreach (var item in e.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? "");
        return list;
    }

    private static Dictionary<string, string> StrMap(JsonElement root, string name)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                map[p.Name] = p.Value.ValueKind == JsonValueKind.String
                    ? p.Value.GetString() ?? ""
                    : p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? p.Value.GetBoolean().ToString().ToLowerInvariant()
                        : p.Value.GetRawText().Trim('"');
        return map;
    }
}
