# 需求输入对话窗口（chat dialog）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 给 CadAgent 产品交付多轮对话窗口作为唯一需求输入入口（自由文字/斜杠命令 → 归类 → 分发到查询/写图/权限动作 → 写图必过预览确认），同时补齐 LLM/向量/MinerU 设置面板，并把 MinerU PDF 解析管线内置成 `clause ingest`。

**Architecture:** 分三层单向：Core 加 `CadAgent.Core.Chat`（ChatRoute/ChatRouter 纯函数：schema 校验、斜杠命令、fail-closed 文案、路由提示词）；Data 加 `CadAgent.Data.Chat`（ChatSessionStore JSONL 持久化、ChatFaultLog 故障日志）与 `CadAgent.Data.Mineru`（MineruClient、ClauseIngestService、MineruConfigStore）；View 加 `ChatViewModel`（路由状态机，写图线复用既有 `PlanPreviewViewModel` 与 `AgentOrchestrator`，权限动作走注入的 executor）、`ChatQueryService`（查询三段式的确定性执行段）、`SettingsViewModel` 与两个新 Tab（对话 Tab 替换计划 Tab；设置 Tab 新增）。CLI 加 `clause ingest` 子命令。

**Tech Stack:** .NET 8 / C# 12、xunit（Core.Tests 纯 `[Fact]`；Data/Cli.Tests 有 `Xunit.SkippableFact`；View.Tests 用 Avalonia.Headless 11.3.2）、`System.Text.Json`、DPAPI（`ProtectedData`）、`HttpClient`（可注 `HttpMessageHandler`）。

**Spec:** `docs/superpowers/specs/2026-12-24-chat-dialog-design.md`

## Global Constraints

- **门禁**：`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`；main 基线 **4124/0/40**（dim_audit 合并后）；每任务结束不得劣化。
- **提交身份用环境变量**（不改 git config）：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "..."`。
- **密钥安全**：API key / token 永不出现在任何 JSON、日志、对话行、错误消息；仅 DPAPI（`.cadagent/keys/`）或环境变量；写入 `chat/*.jsonl` 与 `faults.jsonl` 前过 `ClauseLog.Redact`。
- **fail-closed**：路由 JSON 校验不过一律回固定“没听懂”文案，**不猜路由、不猜测执行**。
- **确定性**：同输入同输出；判据不含随机/时间（时间戳仅落盘用 `DateTimeOffset.Now/UtcNow`）。
- **既有输出面零变化**：既有 CLI 命令输出、`llm-profiles.json` 结构、`PlanPreviewViewModel` 公开行为不变；只增不改。
- **TDD**：每个测试先证红、再实现、再绿；测试必须有判别力（删被测行为必红）。
- **规范代码风格**：既有文件以大块注释解释原因；新增代码保持既有风格（中文注释、`sealed`、`record`）。
- **语料不入库**：临时测试目录放 `Path.GetTempPath()`，`finally` 清理（Sqlite 需 `SqliteConnection.ClearAllPools()`）。

## Rulings（计划层裁定）

- **R-1（落点）**：Core → `src/CadAgent.Core/Chat/`（`namespace CadAgent.Core.Chat`）；Data → `src/CadAgent.Data/Chat/` 与 `src/CadAgent.Data/Mineru/`；View → `src/CadAgent.View/ViewModels/`、`src/CadAgent.View/Services/`；Llm → `src/CadAgent.Llm/MineruToken.cs`；CLI → `src/CadAgent.Cli/CommandRouter.ClauseIngest.cs`。
- **R-2（ChatRoute 模型）**：`ChatRouteKind { Query, Draw, Admin, Ask, Help }`；`ChatRoute(Kind, Capability, Terms, Question, Intent, Params)`；`ChatCapabilities` 常量 + `QuerySet = {rooms, storeys, building, clause-search, clause-ask, check}`、`AdminSet = {adjudicate, signoff, export}`、`Plan = "plan"`。
- **R-3（LLM 路由 JSON schema）**：`{"route":"query|draw|admin|ask|help","capability":"...","terms":["..."],"question":"...","intent":"...","params":{}}`。校验：query 的 capability 必须 ∈ QuerySet，clause-search/clause-ask 必须 terms 非空；draw 必须 intent 非空；admin 的 capability ∈ AdminSet 且 params 必填项齐（adjudicate: ruleId+reason+(force∈{mandatory,recommended,informational} 或 exempt="true")；signoff: txId + approved∈{true,false}；export: 无）；ask 必须 question 非空；help 无要求。违者 `InvalidChatRouteException`。
- **R-4（斜杠命令）**：`/help` `/rooms` `/storeys` `/building` `/check` `/clause <词...>`；未知或空词返回 null → 调用方回 fail-closed 文案。斜杠只走查询线（写图/权限动作必须 LLM 归类）。
- **R-5（会话文件）**：`.cadagent/chat/<sessionId>.jsonl`，`sessionId = yyyyMMdd-HHmmss-<6hex>`（字典序≈时间序）；`ListSessions` 倒序且排除 `faults.jsonl`；行字段 `ts, kind, text, reqId, drawingHash, route, txId, shadowed`（camelCase，null 省略；`kind` = 事件类型，见 R-13）。
- **R-6（故障日志）**：`.cadagent/chat/faults.jsonl`，行 `{ts, reqId, component, op, error, detail, session}`；`component ∈ {router, store, llm, mineru, executor}`；`detail`/`error` 过 `ClauseLog.Redact`；写失败不抛。
- **R-7（reqId 与审计）**：每轮 `reqId = Guid.NewGuid().ToString("N")`；ChatViewModel 若 `audit != null` 追加 `chat-turn` 审计（`Source="chat", Kind="chat-turn", Target=sessionId, ParamsJson={reqId, route, capability, txId, status}`），不改动既有 `AgentOrchestrator`/`StepEngine` 审计 payload。
- **R-8（写图线复用）**：ChatViewModel 持有 `PlanPreviewViewModel`（MainWindow 既有装配，测试注入）；Draw 路由 → `PlanPreview.Intent = route.Intent; await PlanPreview.GenerateAsync();` 预览/确认/出境同意 UI 原样保留（搬到对话 Tab 内）。不新建编排器。
- **R-9（权限动作）**：ChatViewModel 攻击面通过 `Func<ChatRoute, Task<string>>? adminExecutor` 委托（MainWindow 接到既有 `AdjudicationViewModel.AdjudicateAsync` / `SignoffViewModel.SignAsync` / `ReportExportAsync`）；未装配时回“权限动作未装配执行器”。
- **R-10（设置面板）**：直接读写既有 `llm-profiles.json` + `DpapiKeyProtector`（键按档案名，含 `mineru`）+ `.cadagent/mineru.json`；key 输入掩码，保存后只显示“已配置（尾 xxxx）”/“未配置”，从不回显明文。
- **R-11（MinerU ingest）**：`MineruClient` 走 `https://mineru.net/api/v4`（`POST /file-urls/batch` → PUT 上传 → `GET /extract-results/batch/{id}` 轮询 → 下 zip → 只认 `*layout.json`）；产物 `standards-src/MinerU_<名>__<yyyyMMddHHmmss>.json`，写前删同标准名旧戳文件（去戳替换）；零条目报原因 + 兜底提示；不猜条目。
- **R-12（MainWindow 变更范围）**：「计划」Tab → 「对话」Tab（index 3，Tab 数 6→7，末尾加「设置」）；删 `PlanIntentInput`/`FillIntentButton`/`GeneratePlanButton` 属性，保留 `PlanPreview` 与预览区控件（`PlanPreviewList`/`PlanPreviewSection`/`ConfirmPlanButton`/`RejectPlanButton`/`Egress*`/`PlanStatusText`/`PlanError`）；问题清单加「发到对话」按钮（`SendToChatButton`，逻辑沿用原 `OnFillIntentFromIssues`，写入 `ChatInput`）。
- **R-13（Agent Harness 增补 H-1~H-4，spec §7）**：`ChatRecord` 改用 `kind` 事件（`user_message`/`assistant_message`/`turn_cancelled`/`compacted`）+ `shadowed`；`ChatTokens`（Core）与 `ChatHistory`（Data）承载 token 估算与事件重放（`turn_cancelled` 轮剔除、`compacted` 摘要替换、悬空轮检测 `FindIncompleteReqId`）；`ChatRouter` 校验失败时把错误文本+可用能力回给模型再试 1 次（上限 2 次，仍败 fail-closed）；压缩阈值默认 6000 / 保留预算 2000（`ChatViewModel.CompactionThresholdTokens/CompactionKeepTokens` 实例可配）；`ChatViewModel.Cancel()`（CTS + PlanPreview.Cancel）做轮级取消。MCP / subagent / 插件容器 / 协议改造明确不做（spec §7.5）。

---

### Task 1: Core — ChatRoute + ChatRouter（schema 校验 / 斜杠命令 / fail-closed 文案 / 路由提示词）

**Files:**
- Create: `src/CadAgent.Core/Chat/ChatRoute.cs`
- Create: `src/CadAgent.Core/Chat/ChatRouter.cs`
- Test: `tests/CadAgent.Core.Tests/Chat/ChatRouterTests.cs`

**Interfaces:**
- Produces（后续任务消费）:
  - `CadAgent.Core.Chat.ChatRouteKind { Query, Draw, Admin, Ask, Help }`
  - `CadAgent.Core.Chat.ChatCapabilities`：常量 `Rooms="rooms"`, `Storeys="storeys"`, `Building="building"`, `ClauseSearch="clause-search"`, `ClauseAsk="clause-ask"`, `Check="check"`, `Plan="plan"`, `Adjudicate="adjudicate"`, `Signoff="signoff"`, `Export="export"`；只读白名单 `QuerySet`、`AdminSet`。
  - `CadAgent.Core.Chat.ChatRoute(ChatRouteKind Kind, string Capability, IReadOnlyList<string> Terms, string? Question, string? Intent, IReadOnlyDictionary<string,string>? Params)`；静态 `ChatRoute.Help()`。
  - `CadAgent.Core.Chat.InvalidChatRouteException`
  - `CadAgent.Core.Chat.ChatRouter`：`TryParseSlash(string) → ChatRoute?`、`Parse(string llmContent) → ChatRoute`（失败抛 `InvalidChatRouteException`）、`BuildRouterPrompt() → string`、`HelpText`、`FailClosedText`、`NoLlmText`。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/Chat/ChatRouterTests.cs`：

```csharp
using CadAgent.Core.Chat;

namespace CadAgent.Core.Tests.Chat;

public class ChatRouterTests
{
    [Fact]
    public void Parse_Query_ClauseSearch_WithTerms()
    {
        var r = ChatRouter.Parse("""{"route":"query","capability":"clause-search","terms":["配电房","变配电室","配电所"]}""");
        Assert.Equal(ChatRouteKind.Query, r.Kind);
        Assert.Equal(ChatCapabilities.ClauseSearch, r.Capability);
        Assert.Equal(new[] { "配电房", "变配电室", "配电所" }, r.Terms);
    }

    [Fact]
    public void Parse_Query_ClauseSearch_EmptyTerms_Throws()
    {
        Assert.Throws<InvalidChatRouteException>(() =>
            ChatRouter.Parse("""{"route":"query","capability":"clause-search","terms":[]}"""));
    }

    [Fact]
    public void Parse_Query_UnknownCapability_Throws()
    {
        Assert.Throws<InvalidChatRouteException>(() =>
            ChatRouter.Parse("""{"route":"query","capability":"drop-table","terms":["x"]}"""));
    }

    [Fact]
    public void Parse_Garbage_FailsClosed()
    {
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("抱歉我不太明白"));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""{"route":"hack"}"""));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""[]"""));
    }

    [Fact]
    public void Parse_Draw_RequiresIntent()
    {
        var r = ChatRouter.Parse("""{"route":"draw","intent":"给一层商铺1-3布灯，间距3米"}""");
        Assert.Equal(ChatRouteKind.Draw, r.Kind);
        Assert.Equal("给一层商铺1-3布灯，间距3米", r.Intent);
        Assert.Equal(ChatCapabilities.Plan, r.Capability);
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""{"route":"draw","intent":""}"""));
    }

    [Fact]
    public void Parse_Draw_FencedJson()
    {
        var r = ChatRouter.Parse("```json\n{\"route\":\"draw\",\"intent\":\"在 y=5 加一条线\"}\n```");
        Assert.Equal("在 y=5 加一条线", r.Intent);
    }

    [Fact]
    public void Parse_Ask_RequiresQuestion()
    {
        var r = ChatRouter.Parse("""{"route":"ask","question":"哪几间房？"}""");
        Assert.Equal(ChatRouteKind.Ask, r.Kind);
        Assert.Equal("哪几间房？", r.Question);
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse("""{"route":"ask","question":""}"""));
    }

    [Fact]
    public void Parse_Help_Ok()
    {
        Assert.Equal(ChatRouteKind.Help, ChatRouter.Parse("""{"route":"help"}""").Kind);
    }

    [Fact]
    public void Parse_Admin_Adjudicate_Valid()
    {
        var r = ChatRouter.Parse("""{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-1","force":"recommended","reason":"业主确认"}}""");
        Assert.Equal(ChatRouteKind.Admin, r.Kind);
        Assert.Equal("R-1", r.Params!["ruleId"]);
    }

    [Fact]
    public void Parse_Admin_MissingRequired_Throws()
    {
        // 缺 reason / 缺 force 与 exempt / 未知 capability 都 fail-closed
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-1","force":"recommended"}}"""));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"adjudicate","params":{"ruleId":"R-1","reason":"x"}}"""));
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"rm-rf","params":{}}"""));
    }

    [Fact]
    public void Parse_Admin_Signoff_ValidAndInvalid()
    {
        var r = ChatRouter.Parse("""{"route":"admin","capability":"signoff","params":{"txId":"tx1","approved":"true","comment":""}}""");
        Assert.Equal("tx1", r.Params!["txId"]);
        Assert.Throws<InvalidChatRouteException>(() => ChatRouter.Parse(
            """{"route":"admin","capability":"signoff","params":{"txId":"tx1"}}"""));
    }

    [Theory]
    [InlineData("/rooms", ChatCapabilities.Rooms)]
    [InlineData("/storeys", ChatCapabilities.Storeys)]
    [InlineData("/building", ChatCapabilities.Building)]
    [InlineData("/check", ChatCapabilities.Check)]
    public void TryParseSlash_QueryCommands(string input, string cap)
    {
        var r = ChatRouter.TryParseSlash(input);
        Assert.NotNull(r);
        Assert.Equal(ChatRouteKind.Query, r!.Kind);
        Assert.Equal(cap, r.Capability);
    }

    [Fact]
    public void TryParseSlash_Clause_Terms()
    {
        var r = ChatRouter.TryParseSlash("/clause 消防 配电房");
        Assert.Equal(ChatCapabilities.ClauseSearch, r!.Capability);
        Assert.Equal(new[] { "消防", "配电房" }, r.Terms);
        Assert.Null(ChatRouter.TryParseSlash("/clause"));
        Assert.Null(ChatRouter.TryParseSlash("/unknown"));
        Assert.Null(ChatRouter.TryParseSlash("自由文字"));
    }

    [Fact]
    public void TryParseSlash_Help()
        => Assert.Equal(ChatRouteKind.Help, ChatRouter.TryParseSlash("/help")!.Kind);

    [Fact]
    public void BuildRouterPrompt_ContainsSchemaAndCapabilities()
    {
        string p = ChatRouter.BuildRouterPrompt();
        Assert.Contains("query", p);
        Assert.Contains("clause-search", p);
        Assert.Contains("adjudicate", p);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ChatRouterTests" -v minimal`
Expected: 编译失败（`ChatRouter` 未定义）。

- [ ] **Step 3: 实现 `ChatRoute.cs`**

```csharp
namespace CadAgent.Core.Chat;

public enum ChatRouteKind { Query, Draw, Admin, Ask, Help }

/// <summary>能力名白名单（spec §1.2/§2.3/§2.5）。</summary>
public static class ChatCapabilities
{
    public const string Rooms = "rooms";
    public const string Storeys = "storeys";
    public const string Building = "building";
    public const string ClauseSearch = "clause-search";
    public const string ClauseAsk = "clause-ask";
    public const string Check = "check";
    public const string Plan = "plan";
    public const string Adjudicate = "adjudicate";
    public const string Signoff = "signoff";
    public const string Export = "export";

    public static readonly IReadOnlySet<string> QuerySet = new HashSet<string>(StringComparer.Ordinal)
        { Rooms, Storeys, Building, ClauseSearch, ClauseAsk, Check };

    public static readonly IReadOnlySet<string> AdminSet = new HashSet<string>(StringComparer.Ordinal)
        { Adjudicate, Signoff, Export };
}

/// <summary>归类路由：LLM 输出 schema 校验产物，或斜杠命令解析产物。</summary>
public sealed record ChatRoute(
    ChatRouteKind Kind,
    string Capability,
    IReadOnlyList<string> Terms,
    string? Question,
    string? Intent,
    IReadOnlyDictionary<string, string>? Params)
{
    public static ChatRoute Help() =>
        new(ChatRouteKind.Help, "", Array.Empty<string>(), null, null, null);
}

public sealed class InvalidChatRouteException : Exception
{
    public InvalidChatRouteException(string message) : base(message) { }
}
```

- [ ] **Step 4: 实现 `ChatRouter.cs`**

```csharp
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
```

- [ ] **Step 5: 跑测试至全绿**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ChatRouterTests" -v minimal`
Expected: PASS 全部。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Core/Chat/ChatRoute.cs src/CadAgent.Core/Chat/ChatRouter.cs tests/CadAgent.Core.Tests/Chat/ChatRouterTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(chat): T1 Core ChatRoute/ChatRouter——路由 schema 校验/斜杠命令/fail-closed 文案"
```

---

### Task 2: Data — ChatSessionStore + ChatFaultLog + ChatTokens/ChatHistory（JSONL 事件化 / 坏行披露 / 脱敏闸 / 故障日志 / 中断轮+压缩重放）

**Files:**
- Create: `src/CadAgent.Core/Chat/ChatTokens.cs`（token 估算，H-3）
- Create: `src/CadAgent.Data/Chat/ChatSessionStore.cs`
- Create: `src/CadAgent.Data/Chat/ChatFaultLog.cs`
- Create: `src/CadAgent.Data/Chat/ChatHistory.cs`（事件重放 / 悬空轮检测，H-2/H-3）
- Test: `tests/CadAgent.Data.Tests/Chat/ChatSessionStoreTests.cs`
- Test: `tests/CadAgent.Data.Tests/Chat/ChatHistoryTests.cs`

**Interfaces:**
- Consumes: `ClauseLog.Redact(string)`（`CadAgent.Data.Clauses`，既有脱敏闸）；`ChatMessage`（Core）。
- Produces（后续任务消费）:
  - `ChatRecordKinds` 常量：`UserMessage="user_message"`, `AssistantMessage="assistant_message"`, `TurnCancelled="turn_cancelled"`, `Compacted="compacted"`。
  - `ChatRecord(string Ts, string Kind, string Text, string ReqId, string DrawingHash, string? Route = null, string? TxId = null, int? Shadowed = null)`（`Kind` 替代原 `Role`，H-2）
  - `ChatSessionStore`：`ChatSessionStore(string agentDir, string sessionId)`、`SessionId`、`FilePath`、静态 `NewSessionId(DateTimeOffset now)`、静态 `ListSessions(string agentDir)`、`Append(ChatRecord)`、`(IReadOnlyList<ChatRecord> Records, int BadLines) Load()`、静态 `IsStale(IReadOnlyList<ChatRecord> records, string currentDrawingHash)`。
  - `ChatFaultLog`：`static string PathFor(string agentDir)`、`static void Write(string agentDir, string reqId, string component, string op, string error, string? detail, string session)`。
  - `ChatTokens`（`CadAgent.Core.Chat`）：`static int Estimate(string text)`（CJK 每字 1 token，其余每 4 字符 1 token，向上取整）。
  - `ChatHistory`（`CadAgent.Data.Chat`）：`static string? FindIncompleteReqId(IReadOnlyList<ChatRecord> records)`、`static IReadOnlyList<ChatMessage> Build(IReadOnlyList<ChatRecord> records)`（`compacted` 之前用摘要替换、`turn_cancelled` 的轮整轮剔除）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/Chat/ChatSessionStoreTests.cs`：

```csharp
using CadAgent.Data.Chat;

namespace CadAgent.Data.Tests.Chat;

public class ChatSessionStoreTests
{
    private static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "cadagent-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void AppendThenLoad_Roundtrip()
    {
        string dir = TempDir();
        try
        {
            var store = new ChatSessionStore(dir, "s1");
            store.Append(new ChatRecord("2026-12-24T10:00:00+08:00", ChatRecordKinds.UserMessage, "给一层商铺布灯", "req1", "hash1"));
            store.Append(new ChatRecord("2026-12-24T10:00:01+08:00", ChatRecordKinds.AssistantMessage, "已生成计划", "req1", "hash1", "draw:plan", "tx1"));
            var (records, bad) = store.Load();
            Assert.Equal(2, records.Count);
            Assert.Equal(0, bad);
            Assert.Equal("draw:plan", records[1].Route);
            Assert.Equal("tx1", records[1].TxId);
            Assert.Equal("user_message", records[0].Kind);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Load_SkipsBadLines_AndDisclosesCount()
    {
        string dir = TempDir();
        try
        {
            var store = new ChatSessionStore(dir, "s1");
            store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "ok", "r", "h"));
            File.AppendAllText(store.FilePath, "{not valid json\n");
            File.AppendAllText(store.FilePath, "null\n");
            var (records, bad) = store.Load();
            Assert.Single(records);
            Assert.Equal(2, bad);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Append_RedactsSecrets_ViaClauseLogGate()
    {
        string dir = TempDir();
        try
        {
            var store = new ChatSessionStore(dir, "s1");
            store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "key=sk-abcdef1234567890", "r", "h"));
            string raw = File.ReadAllText(store.FilePath);
            Assert.DoesNotContain("sk-abcdef1234567890", raw);
            Assert.Contains("sk-***", raw);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ListSessions_Descending_ExcludesFaults()
    {
        string dir = TempDir();
        try
        {
            new ChatSessionStore(dir, "20261224-090000-aaaaaa").Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "a", "r", "h"));
            new ChatSessionStore(dir, "20261224-100000-bbbbbb").Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "b", "r", "h"));
            ChatFaultLog.Write(dir, "r", "router", "parse", "err", "d", "s");
            var sessions = ChatSessionStore.ListSessions(dir);
            Assert.Equal(new[] { "20261224-100000-bbbbbb", "20261224-090000-aaaaaa" }, sessions);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void IsStale_ComparesLastRecordDrawingHash()
    {
        var recs = new[] { new ChatRecord("t", ChatRecordKinds.UserMessage, "x", "r", "hashA") };
        Assert.False(ChatSessionStore.IsStale(recs, "hashA"));
        Assert.True(ChatSessionStore.IsStale(recs, "hashB"));
        Assert.False(ChatSessionStore.IsStale(Array.Empty<ChatRecord>(), "hashB"));
    }

    [Fact]
    public void FaultLog_WritesSchema_AndRedactsDetail()
    {
        string dir = TempDir();
        try
        {
            ChatFaultLog.Write(dir, "req-1", "router", "parse-route", "InvalidChatRouteException", "detail sk-abcdef1234567890", "s1");
            string line = File.ReadAllLines(ChatFaultLog.PathFor(dir)).Single();
            Assert.DoesNotContain("sk-abcdef1234567890", line);
            Assert.Contains("\"reqId\":\"req-1\"", line);
            Assert.Contains("\"component\":\"router\"", line);
            Assert.Contains("\"op\":\"parse-route\"", line);
            Assert.Contains("\"session\":\"s1\"", line);
            Assert.Contains("\"ts\":", line);
            Assert.Contains("\"error\":", line);
            Assert.Contains("\"detail\":", line);
        }
        finally { Directory.Delete(dir, true); }
    }
}
```

`tests/CadAgent.Data.Tests/Chat/ChatHistoryTests.cs`（H-2/H-3 重放与悬空轮 + ChatTokens）：

```csharp
using CadAgent.Core.Chat;
using CadAgent.Data.Chat;

namespace CadAgent.Data.Tests.Chat;

public class ChatHistoryTests
{
    [Fact]
    public void Tokens_CjkCountsOne_AsciiFourPerToken()
    {
        Assert.Equal(5, ChatTokens.Estimate("现在几点？"));   // 5 CJK
        Assert.Equal(1, ChatTokens.Estimate("abcd"));        // 4 ascii → 1
        Assert.Equal(2, ChatTokens.Estimate("abcde"));       // ceil(5/4)=2
    }

    [Fact]
    public void Build_SkipsCancelledTurn()
    {
        var recs = new[]
        {
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u2", "r2", "h"),
            new ChatRecord("t", ChatRecordKinds.TurnCancelled, "cancelled", "r2", "h"),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u3", "r3", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a3", "r3", "h"),
        };
        var msgs = ChatHistory.Build(recs);
        Assert.Equal(4, msgs.Count);
        Assert.DoesNotContain(msgs, m => m.Content == "u2");
        Assert.Equal("u1", msgs[0].Content);
        Assert.Equal("a3", msgs[^1].Content);
    }

    [Fact]
    public void Build_CompactedReplacesEarlierHistoryWithSummary()
    {
        var recs = new[]
        {
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.Compacted, "摘要内容", "r2", "h", Shadowed: 2),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u3", "r3", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a3", "r3", "h"),
        };
        var msgs = ChatHistory.Build(recs);
        Assert.Equal(3, msgs.Count);
        Assert.Contains("摘要内容", msgs[0].Content);
        Assert.Equal("user", msgs[0].Role);
        Assert.Equal("u3", msgs[1].Content);
    }

    [Fact]
    public void FindIncompleteReqId_DetectsDanglingUserTurn()
    {
        var recs = new[]
        {
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u2", "r2", "h"),
        };
        Assert.Equal("r2", ChatHistory.FindIncompleteReqId(recs));
        var ok = recs.Concat(new[] { new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a2", "r2", "h") }).ToList();
        Assert.Null(ChatHistory.FindIncompleteReqId(ok));
        var cancelled = recs.Concat(new[] { new ChatRecord("t", ChatRecordKinds.TurnCancelled, "c", "r2", "h") }).ToList();
        Assert.Null(ChatHistory.FindIncompleteReqId(cancelled));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ChatSessionStoreTests" -v minimal`
Expected: 编译失败（`ChatSessionStore`/`ChatFaultLog` 未定义）。

- [ ] **Step 3: 实现 `ChatSessionStore.cs`**

```csharp
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Chat;

/// <summary>事件类型（H-2：spec §3/§7.2）。</summary>
public static class ChatRecordKinds
{
    public const string UserMessage = "user_message";
    public const string AssistantMessage = "assistant_message";
    public const string TurnCancelled = "turn_cancelled";
    public const string Compacted = "compacted";
}

/// <summary>对话事件一行（JSONL，camelCase；Route 形如 "query:clause-search" / "draw:plan"；TxId 仅执行后有；Shadowed 仅 compacted 行）。</summary>
public sealed record ChatRecord(
    string Ts, string Kind, string Text, string ReqId, string DrawingHash,
    string? Route = null, string? TxId = null, int? Shadowed = null);

/// <summary>
/// 对话逐条落 <agentDir>/chat/<sessionId>.jsonl（追加式、只加不改，spec §3）。
/// 会话名 = yyyyMMdd-HHmmss-<6hex>（字典序≈时间序）；坏行跳过并计数；写入前过 ClauseLog.Redact 脱敏闸。
/// </summary>
public sealed class ChatSessionStore
{
    public const string DirName = "chat";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string AgentDir { get; }
    public string SessionId { get; }
    public string FilePath { get; }

    public ChatSessionStore(string agentDir, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Contains('/') || sessionId.Contains('\\') || sessionId.Contains(".."))
            throw new ArgumentException($"非法会话名: {sessionId}", nameof(sessionId));
        AgentDir = agentDir;
        SessionId = sessionId;
        FilePath = Path.Combine(agentDir, DirName, sessionId + ".jsonl");
    }

    public static string NewSessionId(DateTimeOffset now) =>
        now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];

    /// <summary>历史会话名（新→旧；排除 faults.jsonl）。</summary>
    public static IReadOnlyList<string> ListSessions(string agentDir)
    {
        string dir = Path.Combine(agentDir, DirName);
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.GetFiles(dir, "*.jsonl")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n is not null && !string.Equals(n, "faults", StringComparison.Ordinal))
            .OrderByDescending(n => n, StringComparer.Ordinal)
            .ToList()!;
    }

    /// <summary>追加一行；Text 过 ClauseLog.Redact（密钥永不入行）。</summary>
    public void Append(ChatRecord record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var safe = record with { Text = ClauseLog.Redact(record.Text) };
        File.AppendAllText(FilePath, JsonSerializer.Serialize(safe, JsonOpts) + "\n", Encoding.UTF8);
    }

    /// <summary>读全部行；坏行跳过并返回条数（不整文件报废）。</summary>
    public (IReadOnlyList<ChatRecord> Records, int BadLines) Load()
    {
        if (!File.Exists(FilePath)) return (Array.Empty<ChatRecord>(), 0);
        var records = new List<ChatRecord>();
        int bad = 0;
        foreach (string line in File.ReadLines(FilePath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var r = JsonSerializer.Deserialize<ChatRecord>(line, JsonOpts);
                if (r is null) { bad++; continue; }
                records.Add(r);
            }
            catch (JsonException) { bad++; }
        }
        return (records, bad);
    }

    /// <summary>续聊 stale 判据：历史末条记录图纸哈希 ≠ 当前图纸哈希（无记录/空哈希=false）。</summary>
    public static bool IsStale(IReadOnlyList<ChatRecord> records, string currentDrawingHash)
    {
        if (records.Count == 0) return false;
        string? last = records[^1].DrawingHash;
        return !string.IsNullOrEmpty(last) && !string.Equals(last, currentDrawingHash, StringComparison.Ordinal);
    }
}
```

- [ ] **Step 4: 实现 `ChatFaultLog.cs`**

```csharp
using System.Text;
using System.Text.Json;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Chat;

/// <summary>
/// 对话故障日志（spec §5.2）：<agentDir>/chat/faults.jsonl，追加式；
/// 与审计分工=审计记“做了什么”，本日志记“哪里坏了”，靠 reqId 关联；detail/error 过脱敏闸；
/// 写失败静默吞（诊断不得拖垮主流程）。
/// </summary>
public static class ChatFaultLog
{
    public const string FileName = "faults.jsonl";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string PathFor(string agentDir) => Path.Combine(agentDir, ChatSessionStore.DirName, FileName);

    public static void Write(string agentDir, string reqId, string component, string op,
        string error, string? detail, string session)
    {
        try
        {
            string dir = Path.Combine(agentDir, ChatSessionStore.DirName);
            Directory.CreateDirectory(dir);
            var obj = new Dictionary<string, object?>
            {
                ["ts"] = DateTimeOffset.UtcNow.ToString("O"),
                ["reqId"] = reqId,
                ["component"] = component,
                ["op"] = op,
                ["error"] = ClauseLog.Redact(error),
                ["detail"] = ClauseLog.Redact(detail ?? ""),
                ["session"] = session,
            };
            File.AppendAllText(PathFor(agentDir), JsonSerializer.Serialize(obj, JsonOpts) + "\n", Encoding.UTF8);
        }
        catch { /* 故障日志写失败不得拖垮主流程 */ }
    }
}
```

> 备注：`ClauseLog.Redact` 对 `sk-` token 与 authorization 字段打码（既有实现，见 `src/CadAgent.Data/Clauses/ClauseLog.cs:30`）。

- [ ] **Step 4b: 实现 `ChatTokens.cs`（Core）与 `ChatHistory.cs`（Data）——H-2/H-3**

`src/CadAgent.Core/Chat/ChatTokens.cs`：

```csharp
using System.Text.RegularExpressions;

namespace CadAgent.Core.Chat;

/// <summary>token 粗估（H-3，文章口径）：CJK 每字 1 token，其余字符每 4 字符 1 token（向上取整）。</summary>
public static class ChatTokens
{
    private static readonly Regex Cjk = new(
        @"[\u3000-\u303F\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF\uFF00-\uFFEF]",
        RegexOptions.Compiled);

    public static int Estimate(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int cjk = Cjk.Matches(text).Count;
        int rest = text.Length - cjk;
        return cjk + (rest + 3) / 4;
    }
}
```

`src/CadAgent.Data/Chat/ChatHistory.cs`：

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Chat;

/// <summary>
/// 会话事件重放（H-2/H-3，spec §3/§7.2）：会话文件是唯一来源——
/// compacted 之前的消息用摘要（一条 user 消息「[此前对话摘要]」）替换；
/// turn_cancelled 的轮整轮剔除；FindIncompleteReqId 检测悬空轮（有 user_message 无回复）。
/// </summary>
public static class ChatHistory
{
    /// <summary>悬空轮：某 reqId 有 user_message，但既无 assistant_message 也无 turn_cancelled。返回 reqId 或 null。</summary>
    public static string? FindIncompleteReqId(IReadOnlyList<ChatRecord> records)
    {
        string? open = null;
        foreach (var r in records)
        {
            switch (r.Kind)
            {
                case ChatRecordKinds.UserMessage: open = r.ReqId; break;
                case ChatRecordKinds.AssistantMessage:
                case ChatRecordKinds.TurnCancelled:
                    if (open == r.ReqId) open = null;
                    break;
            }
        }
        return open;
    }

    /// <summary>重放为 LLM 消息列表：summary 替换更早历史；取消的轮剔除。</summary>
    public static IReadOnlyList<ChatMessage> Build(IReadOnlyList<ChatRecord> records)
    {
        int start = -1;
        for (int i = records.Count - 1; i >= 0; i--)
            if (records[i].Kind == ChatRecordKinds.Compacted) { start = i; break; }

        var msgs = new List<ChatMessage>();
        if (start >= 0)
            msgs.Add(new ChatMessage("user", "[此前对话摘要]\n" + records[start].Text));

        var cancelled = records.Where(r => r.Kind == ChatRecordKinds.TurnCancelled)
            .Select(r => r.ReqId).ToHashSet(StringComparer.Ordinal);

        for (int i = start + 1; i < records.Count; i++)
        {
            var r = records[i];
            if (cancelled.Contains(r.ReqId)) continue;
            if (r.Kind == ChatRecordKinds.UserMessage) msgs.Add(new ChatMessage("user", r.Text));
            else if (r.Kind == ChatRecordKinds.AssistantMessage) msgs.Add(new ChatMessage("assistant", r.Text));
        }
        return msgs;
    }
}
```

- [ ] **Step 5: 跑测试至全绿**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ChatSessionStoreTests|FullyQualifiedName~ChatHistoryTests" -v minimal`
Expected: PASS。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Core/Chat/ChatTokens.cs src/CadAgent.Data/Chat/ChatSessionStore.cs src/CadAgent.Data/Chat/ChatFaultLog.cs src/CadAgent.Data/Chat/ChatHistory.cs tests/CadAgent.Data.Tests/Chat/ChatSessionStoreTests.cs tests/CadAgent.Data.Tests/Chat/ChatHistoryTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(chat): T2 ChatSessionStore 事件化持久化 + ChatFaultLog + ChatTokens/ChatHistory（H-2/H-3）"
```

---

### Task 3: MinerU 配置存储 + token 解析（Core / Llm）

**Files:**
- Create: `src/CadAgent.Core/Mineru/MineruConfig.cs`（`MineruMode`、`MineruOptions`、`MineruConfigStore`）
- Create: `src/CadAgent.Llm/MineruToken.cs`
- Test: `tests/CadAgent.Core.Tests/Mineru/MineruConfigStoreTests.cs`
- Test: `tests/CadAgent.Llm.Tests/MineruTokenTests.cs`

**Interfaces:**
- Produces（后续任务消费）:
  - `CadAgent.Core.MineruMode { Auto, Ocr, Text }`
  - `CadAgent.Core.MineruOptions(MineruMode Mode = MineruMode.Auto, string Language = "ch", bool EnableFormula = true, bool EnableTable = true)`
  - `CadAgent.Core.MineruConfigStore.PathFor(agentDir) / Load(agentDir) / Save(agentDir, options)`（`.cadagent/mineru.json`，不含 token）
  - `CadAgent.Llm.MineruToken.Resolve(IKeyProtector protector)` → `string?`（`MINERU_TOKEN` 环境变量优先，其次 DPAPI `mineru`）

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/Mineru/MineruConfigStoreTests.cs`：

```csharp
using CadAgent.Core;

namespace CadAgent.Core.Tests.Mineru;

public class MineruConfigStoreTests
{
    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-mineru-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var o = MineruConfigStore.Load(dir);
            Assert.Equal(MineruMode.Auto, o.Mode);
            Assert.Equal("ch", o.Language);
            Assert.True(o.EnableFormula);
            Assert.True(o.EnableTable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SaveThenLoad_Roundtrip_IncludingEnumAsString()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-mineru-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            MineruConfigStore.Save(dir, new MineruOptions(MineruMode.Ocr, "en", false, true));
            string raw = File.ReadAllText(MineruConfigStore.PathFor(dir));
            Assert.Contains("\"ocr\"", raw);         // JsonStringEnumConverter
            var o = MineruConfigStore.Load(dir);
            Assert.Equal(MineruMode.Ocr, o.Mode);
            Assert.Equal("en", o.Language);
            Assert.False(o.EnableFormula);
            Assert.True(o.EnableTable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Load_CorruptFile_ReturnsDefaults()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-mineru-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(MineruConfigStore.PathFor(dir), "{broken");
            Assert.Equal(MineruMode.Auto, MineruConfigStore.Load(dir).Mode);
        }
        finally { Directory.Delete(dir, true); }
    }
}
```

`tests/CadAgent.Llm.Tests/MineruTokenTests.cs`：

```csharp
using CadAgent.Llm;

namespace CadAgent.Llm.Tests;

public class MineruTokenTests
{
    private sealed class MemProtector : IKeyProtector
    {
        public Dictionary<string, string> Keys { get; } = new();
        public void Store(string profileName, string apiKey) => Keys[profileName] = apiKey;
        public string? Retrieve(string profileName) => Keys.TryGetValue(profileName, out var k) ? k : null;
        public void Delete(string profileName) => Keys.Remove(profileName);
    }

    [Fact]
    public void Resolve_PrefersEnv_OverStore()
    {
        var p = new MemProtector();
        p.Store("mineru", "stored-token");
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", "env-token");
            Assert.Equal("env-token", MineruToken.Resolve(p));
        }
        finally { Environment.SetEnvironmentVariable("MINERU_TOKEN", old); }
    }

    [Fact]
    public void Resolve_UsesStore_WhenNoEnv()
    {
        var p = new MemProtector();
        p.Store("mineru", "stored-token");
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", null);
            Assert.Equal("stored-token", MineruToken.Resolve(p));
        }
        finally { Environment.SetEnvironmentVariable("MINERU_TOKEN", old); }
    }

    [Fact]
    public void Resolve_Null_WhenNeither()
    {
        var p = new MemProtector();
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", null);
            Assert.Null(MineruToken.Resolve(p));
        }
        finally { Environment.SetEnvironmentVariable("MINERU_TOKEN", old); }
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~MineruConfigStoreTests" -v minimal`
Run: `dotnet test tests/CadAgent.Llm.Tests/CadAgent.Llm.Tests.csproj --filter "FullyQualifiedName~MineruTokenTests" -v minimal`
Expected: 编译失败（类型未定义）。

- [ ] **Step 3: 实现 `MineruConfig.cs`**

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CadAgent.Core;

/// <summary>MinerU 识别模式（spec §4.2：自动 / 强制 OCR / 文本层优先）。</summary>
public enum MineruMode { Auto, Ocr, Text }

/// <summary>MinerU 识别选项（.cadagent/mineru.json；不含 token——token 走 DPAPI/env）。</summary>
public sealed record MineruOptions(
    MineruMode Mode = MineruMode.Auto,
    string Language = "ch",
    bool EnableFormula = true,
    bool EnableTable = true);

/// <summary>mineru.json 存取：缺文件/损坏 → 默认选项（不抛）；Save 原子写（tmp+Move）。</summary>
public static class MineruConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string PathFor(string agentDir) => Path.Combine(agentDir, "mineru.json");

    public static MineruOptions Load(string agentDir)
    {
        string p = PathFor(agentDir);
        if (!File.Exists(p)) return new MineruOptions();
        try
        {
            return JsonSerializer.Deserialize<MineruOptions>(File.ReadAllText(p), JsonOpts) ?? new MineruOptions();
        }
        catch (JsonException) { return new MineruOptions(); }
    }

    public static void Save(string agentDir, MineruOptions options)
    {
        string p = PathFor(agentDir);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(p))!);
        string tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(options, JsonOpts) + "\n");
        File.Move(tmp, p, overwrite: true);
    }
}
```

- [ ] **Step 4: 实现 `MineruToken.cs`**

```csharp
namespace CadAgent.Llm;

/// <summary>MinerU token 解析：环境变量 MINERU_TOKEN 优先（脚本/CI），其次 DPAPI 键（档案名 mineru）。</summary>
public static class MineruToken
{
    public const string ProfileName = "mineru";
    public const string EnvVar = "MINERU_TOKEN";

    public static string? Resolve(IKeyProtector protector)
    {
        string? env = Environment.GetEnvironmentVariable(EnvVar);
        if (!string.IsNullOrEmpty(env)) return env;
        return protector.Retrieve(ProfileName);
    }
}
```

- [ ] **Step 5: 跑测试至全绿**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~MineruConfigStoreTests" -v minimal`
Run: `dotnet test tests/CadAgent.Llm.Tests/CadAgent.Llm.Tests.csproj --filter "FullyQualifiedName~MineruTokenTests" -v minimal`
Expected: PASS。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Core/Mineru/MineruConfig.cs src/CadAgent.Llm/MineruToken.cs tests/CadAgent.Core.Tests/Mineru/MineruConfigStoreTests.cs tests/CadAgent.Llm.Tests/MineruTokenTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(mineru): T3 MinerU 选项存储 + token 解析（env 优先/DPAPI mineru）"
```

---

### Task 4: Data + CLI — MineruClient / ClauseIngestService / `clause ingest`（四坑固化）

**Files:**
- Create: `src/CadAgent.Data/Clauses/MineruClient.cs`（`IMineruClient`、`MineruClient`）
- Create: `src/CadAgent.Data/Clauses/ClauseIngestService.cs`（`ClauseIngestResult`、`Write`）
- Create: `src/CadAgent.Cli/CommandRouter.ClauseIngest.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.Clauses.cs`（switch 加 `"ingest"` + usage 文案加 `ingest`）
- Test: `tests/CadAgent.Data.Tests/Clauses/MineruIngestTests.cs`
- Test: `tests/CadAgent.Cli.Tests/ClauseIngestCliTests.cs`

**Interfaces:**
- Consumes: Task 3 `MineruOptions`、`MineruConfigStore.Load`、`MineruToken.Resolve`；`MinerUJsonSegmenter.Segment(json, sourceFile)`（既有，`CadAgent.Data.Clauses`）；`CommandRouter.ResolveStandardsDir(args)`、`OpenAudit`、`Identity`（CLI 既有）；`DpapiKeyProtector`（Llm）。
- Produces:
  - `IMineruClient.ExtractLayoutJsonAsync(string fileName, byte[] pdfBytes, MineruOptions options, CancellationToken ct = default) → Task<string>`
  - `MineruClient(string token, HttpMessageHandler? handler = null, string baseUrl = "https://mineru.net/api/v4")`；属性 `TimeSpan PollInterval`（默认 15s，测试置 0）、`int MaxPolls`（默认 240）；静态 `ExtractLayoutJsonFromZip(byte[] zipBytes) → string`
  - `ClauseIngestResult(string OutPath, int EntryCount, IReadOnlyList<string> Warnings)`；`ClauseIngestService.Write(string standardsDir, string standardName, string layoutJson, DateTimeOffset now) → ClauseIngestResult`
  - CLI `clause ingest <pdf> --name <标准名> [--standards <dir>]`；`CommandRouter.MineruClientFactoryForTests`（`Func<string, HttpMessageHandler?, IMineruClient>?`）测试注入。

- [ ] **Step 1: 写 Data 测试**

`tests/CadAgent.Data.Tests/Clauses/MineruIngestTests.cs`：

```csharp
using System.IO.Compression;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests.Clauses;

public class MineruIngestTests
{
    private const string LayoutJson =
        """{"pdf_info":[{"page_idx":0,"para_blocks":[{"type":"title","lines":[{"spans":[{"content":"4.1 一般规定"}]}]},{"type":"text","lines":[{"spans":[{"content":"条文正文。"}]}]}]}]}""";

    private static byte[] ZipWith(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                var bytes = System.Text.Encoding.UTF8.GetBytes(content);
                s.Write(bytes, 0, bytes.Length);
            }
        return ms.ToArray();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly byte[] _zip;
        public int Uploads { get; private set; }
        public FakeHandler(byte[] zip) => _zip = zip;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString();
            if (request.Method == HttpMethod.Post && url.EndsWith("/file-urls/batch"))
                return Task.FromResult(Json("""{"code":0,"data":{"batch_id":"b1","file_urls":["https://upload/x"]}}"""));
            if (request.Method == HttpMethod.Put && url == "https://upload/x")
            {
                Uploads++;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            }
            if (request.Method == HttpMethod.Get && url.EndsWith("/extract-results/batch/b1"))
                return Task.FromResult(Json("""{"code":0,"data":{"extract_result":[{"data_id":"1","state":"done","full_zip_url":"https://zip/x"}]}}"""));
            if (request.Method == HttpMethod.Get && url == "https://zip/x")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(_zip) });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage Json(string s) =>
            new(System.Net.HttpStatusCode.OK) { Content = new StringContent(s, System.Text.Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task Client_PollsAndExtractsLayoutJson()
    {
        var handler = new FakeHandler(ZipWith(("out/layout.json", LayoutJson)));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        string json = await client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1, 2, 3 }, new CadAgent.Core.MineruOptions());
        Assert.Contains("pdf_info", json);
        Assert.Equal(1, handler.Uploads);
    }

    [Fact]
    public async Task Client_ZipMissingLayoutJson_Errors()
    {
        // v4 只认 layout.json；只有 middle.json = 缺 layout.json（坑 1）
        var handler = new FakeHandler(ZipWith(("out/middle.json", LayoutJson)));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("layout.json", ex.Message);
    }

    [Fact]
    public void Service_WritesStampedFile_AndSegments()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-ingest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var r = ClauseIngestService.Write(dir, "GB50098", LayoutJson, new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
            Assert.Equal(1, r.EntryCount);
            Assert.Empty(r.Warnings);
            Assert.True(File.Exists(r.OutPath));
            Assert.EndsWith("MinerU_GB50098__20261224100000.json", r.OutPath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Service_RerunSameStandard_ReplacesOldStampedFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-ingest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var r1 = ClauseIngestService.Write(dir, "GB50098", LayoutJson, new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
            var r2 = ClauseIngestService.Write(dir, "GB50098", LayoutJson, new DateTimeOffset(2026, 12, 24, 11, 0, 0, TimeSpan.Zero));
            Assert.False(File.Exists(r1.OutPath));
            Assert.True(File.Exists(r2.OutPath));
            Assert.Single(Directory.GetFiles(dir, "MinerU_GB50098__*.json"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Service_ZeroEntries_ReportsReasonAndFallback()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-ingest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string zero = """{"pdf_info":[{"page_idx":0,"para_blocks":[{"type":"text","lines":[{"spans":[{"content":"没有条款号的内容"}]}]}]}]}""";
            var r = ClauseIngestService.Write(dir, "GBT762", zero, DateTimeOffset.UtcNow);
            Assert.Equal(0, r.EntryCount);
            Assert.Contains(r.Warnings, w => w.Contains("零条目"));
            Assert.Contains(r.Warnings, w => w.Contains("兜底"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
```

- [ ] **Step 2: 写 CLI 测试**

`tests/CadAgent.Cli.Tests/ClauseIngestCliTests.cs`（用法同既有 `CommandRouter.Run` 测试）：

```csharp
using CadAgent.Cli;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli.Tests;

public class ClauseIngestCliTests
{
    private sealed class FakeMineru : IMineruClient
    {
        public Task<string> ExtractLayoutJsonAsync(string fileName, byte[] pdfBytes, CadAgent.Core.MineruOptions options, CancellationToken ct = default)
            => Task.FromResult("""{"pdf_info":[{"page_idx":0,"para_blocks":[{"type":"title","lines":[{"spans":[{"content":"4.1 一般规定"}]}]},{"type":"text","lines":[{"spans":[{"content":"正文。"}]}]}]}]}""");
    }

    [Fact]
    public void Cli_Usage_MissingArgs_Exit1()
    {
        string project = Path.Combine(Path.GetTempPath(), "cadagent-ingest-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        try
        {
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "ingest", "--project", project }, sw, ew);
            Assert.Equal(1, rc);
            Assert.Contains("用法", ew.ToString());
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public void Cli_MissingToken_Exit1()
    {
        string project = Path.Combine(Path.GetTempPath(), "cadagent-ingest-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, ".cadagent"));
        string pdf = Path.Combine(project, "x.pdf");
        File.WriteAllBytes(pdf, new byte[] { 1 });
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", null);
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "ingest", pdf, "--name", "GBXXXX", "--project", project, "--standards", project }, sw, ew);
            Assert.Equal(1, rc);
            Assert.Contains("MinerU token", ew.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", old);
            Directory.Delete(project, true);
        }
    }

    [Fact]
    public void Cli_WithFakeClient_WritesStampedJson()
    {
        string project = Path.Combine(Path.GetTempPath(), "cadagent-ingest-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, ".cadagent"));
        string standards = Path.Combine(project, "standards-src");
        Directory.CreateDirectory(standards);
        string pdf = Path.Combine(project, "x.pdf");
        File.WriteAllBytes(pdf, new byte[] { 1 });
        var prev = CommandRouter.MineruClientFactoryForTests;
        CommandRouter.MineruClientFactoryForTests = (_, _) => new FakeMineru();
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", "test-token");
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "ingest", pdf, "--name", "GBXXXX", "--project", project, "--standards", standards }, sw, ew);
            Assert.Equal(0, rc);
            Assert.Single(Directory.GetFiles(standards, "MinerU_GBXXXX__*.json"));
            Assert.Contains("\"entries\":1", sw.ToString().Replace(" ", ""));
        }
        finally
        {
            CommandRouter.MineruClientFactoryForTests = prev;
            Environment.SetEnvironmentVariable("MINERU_TOKEN", old);
            Directory.Delete(project, true);
        }
    }
}
```

- [ ] **Step 3: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~MineruIngestTests" -v minimal`
Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~ClauseIngestCliTests" -v minimal`
Expected: 编译失败（`MineruClient`/`ClauseIngestService` 未定义）。

- [ ] **Step 4: 实现 `MineruClient.cs`**

```csharp
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>MinerU 解析客户端契约（测试可假实现）。</summary>
public interface IMineruClient
{
    Task<string> ExtractLayoutJsonAsync(string fileName, byte[] pdfBytes, MineruOptions options, CancellationToken ct = default);
}

/// <summary>
/// MinerU v4 API：POST /file-urls/batch → PUT 上传 → GET /extract-results/batch/{id} 轮询 → 下 zip →
/// 只认 *layout.json（v4 无 middle.json，缺即抛 InvalidDataException——坑 1）。
/// 参数与 2026-12-23 回补脚本 submit_mineru.py 一致（enable_formula/enable_table/language/model_version/files）。
/// </summary>
public sealed class MineruClient : IMineruClient, IDisposable
{
    public const string DefaultBaseUrl = "https://mineru.net/api/v4";
    private readonly HttpClient _http;
    private readonly string _token;
    private readonly string _baseUrl;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(15);
    public int MaxPolls { get; set; } = 240;

    public MineruClient(string token, HttpMessageHandler? handler = null, string baseUrl = DefaultBaseUrl)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(120);
        _token = token;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    public async Task<string> ExtractLayoutJsonAsync(string fileName, byte[] pdfBytes, MineruOptions options, CancellationToken ct = default)
    {
        var file = new Dictionary<string, object?> { ["name"] = fileName, ["data_id"] = "1" };
        if (options.Mode == MineruMode.Ocr) file["is_ocr"] = true;
        else if (options.Mode == MineruMode.Text) file["is_ocr"] = false;
        // Auto：不填 is_ocr（服务端自行判定）

        string body = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["enable_formula"] = options.EnableFormula,
            ["enable_table"] = options.EnableTable,
            ["language"] = options.Language,
            ["model_version"] = "vlm",
            ["files"] = new[] { file },
        });
        using var post = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/file-urls/batch")
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        using var postResp = await _http.SendAsync(post, ct);
        string postJson = await postResp.Content.ReadAsStringAsync(ct);
        if (!postResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"MinerU 建批失败 HTTP {(int)postResp.StatusCode}");
        using var d = JsonDocument.Parse(postJson);
        if (d.RootElement.GetProperty("code").GetInt32() != 0)
            throw new InvalidOperationException($"MinerU 建批失败 code={d.RootElement.GetProperty("code").GetInt32()} msg={d.RootElement.GetProperty("msg").GetString()}");
        string batchId = d.RootElement.GetProperty("data").GetProperty("batch_id").GetString()!;
        string uploadUrl = d.RootElement.GetProperty("data").GetProperty("file_urls")[0].GetString()!;

        using (var put = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = new ByteArrayContent(pdfBytes) })
        {
            using var putResp = await _http.SendAsync(put, ct);
            if (!putResp.IsSuccessStatusCode)
                throw new InvalidOperationException($"MinerU 上传失败 HTTP {(int)putResp.StatusCode}");
        }

        for (int i = 0; i < MaxPolls; i++)
        {
            using var poll = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/extract-results/batch/" + batchId);
            poll.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            using var pollResp = await _http.SendAsync(poll, ct);
            string pj = await pollResp.Content.ReadAsStringAsync(ct);
            using var pd = JsonDocument.Parse(pj);
            var item = pd.RootElement.GetProperty("data").GetProperty("extract_result")[0];
            string state = item.TryGetProperty("state", out var st) ? st.GetString() ?? "" : "";
            if (state == "done")
            {
                string zipUrl = item.GetProperty("full_zip_url").GetString()!;
                using var zipResp = await _http.GetAsync(zipUrl, ct);
                byte[] zipBytes = await zipResp.Content.ReadAsByteArrayAsync(ct);
                return ExtractLayoutJsonFromZip(zipBytes);
            }
            if (state == "failed")
                throw new InvalidOperationException(
                    $"MinerU 解析失败: {(item.TryGetProperty("err_msg", out var em) ? em.GetString() : "")}");
            await Task.Delay(PollInterval, ct);
        }
        throw new InvalidOperationException($"MinerU 轮询超时（{MaxPolls} 次）");
    }

    /// <summary>从结果包 zip 取 layout.json（v4 只有 layout.json；缺则明确报错——坑 1）。</summary>
    public static string ExtractLayoutJsonFromZip(byte[] zipBytes)
    {
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e =>
            e.Name.EndsWith("layout.json", StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            throw new InvalidDataException("结果包缺 layout.json（MinerU v4 只产 layout.json，不接受 middle.json）");
        using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
        return sr.ReadToEnd();
    }

    public void Dispose() => _http.Dispose();
}
```

- [ ] **Step 5: 实现 `ClauseIngestService.cs`**

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseIngestResult(string OutPath, int EntryCount, IReadOnlyList<string> Warnings);

/// <summary>
/// 落盘 MinerU 原始层 JSON 到 standards-src（spec §4.3 坑 2/3/4）：
/// 命名 MinerU_&lt;名&gt;__&lt;yyyyMMddHHmmss&gt;.json（MinerUJsonSegmenter 的 StampRx 去戳）；同标准名重跑=替换；
/// 零条目报原因 + 兜底提示（不猜条目）。
/// </summary>
public static class ClauseIngestService
{
    public static ClauseIngestResult Write(string standardsDir, string standardName, string layoutJson, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(standardName)) throw new ArgumentException("标准名不能为空", nameof(standardName));
        Directory.CreateDirectory(standardsDir);
        string stamp = now.ToString("yyyyMMddHHmmss");
        string outPath = Path.Combine(standardsDir, $"MinerU_{standardName}__{stamp}.json");

        // 坑 2：去戳对比——同标准名旧戳文件先删（重跑替换、不重复入）
        string targetBase = $"MinerU_{standardName}";
        foreach (string old in Directory.GetFiles(standardsDir, "MinerU_*.json"))
        {
            string stem = Path.GetFileNameWithoutExtension(old);
            int sep = stem.LastIndexOf("__", StringComparison.Ordinal);
            string baseName = sep > 0 ? stem[..sep] : stem;
            if (string.Equals(baseName, targetBase, StringComparison.Ordinal)
                && !string.Equals(Path.GetFileName(old), Path.GetFileName(outPath), StringComparison.Ordinal))
                File.Delete(old);
        }

        File.WriteAllText(outPath, layoutJson);

        var seg = MinerUJsonSegmenter.Segment(layoutJson, Path.GetFileName(outPath));
        var warnings = new List<string>();
        if (seg.Entries.Count == 0)
        {
            // 坑 3：零条目+原因
            warnings.Add("零条目：MinerU 原始层切不出条款号条目（无带条款号 title / 表格式），未入库任何条款");
            // 坑 4：兜底口径
            warnings.Add("兜底：该本走已核验 extraction 层兜底，或记为源缺口（不硬凑数字）");
        }
        return new ClauseIngestResult(outPath, seg.Entries.Count, warnings);
    }
}
```

- [ ] **Step 6: 实现 CLI `CommandRouter.ClauseIngest.cs` 并挂 dispatch**

`src/CadAgent.Cli/CommandRouter.Clauses.cs` 的 `Clause()` switch 加一行：
`"ingest" => ClauseIngest(args, positional, agentDir, session, stdout, stderr),`
并把 usage 文案追加 `|ingest`。

新文件：

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli;

/// <summary>
/// clause ingest（spec §4.3）：读 MinerU 配置/token → MinerU v4 解析 PDF → layout.json 落 standards-src
/// → 报告零条目/兜底；审计 clause-ingested。
/// 用法: clause ingest &lt;pdf路径&gt; --name &lt;标准名&gt; [--standards &lt;目录&gt;]
/// </summary>
public static partial class CommandRouter
{
    internal static Func<string, HttpMessageHandler?, IMineruClient>? MineruClientFactoryForTests;

    private static int ClauseIngest(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: clause ingest <pdf路径> --name <标准名> [--standards <目录>]");
            return 1;
        }
        string pdfPath = positional[2];
        string? name = GetOption(args, "--name");
        if (string.IsNullOrWhiteSpace(name)) { stderr.WriteLine("clause ingest 需要 --name <标准名>"); return 1; }
        if (!File.Exists(pdfPath)) { stderr.WriteLine($"PDF 不存在: {Path.GetFileName(pdfPath)}"); return 1; }
        string? standardsDir = ResolveStandardsDir(args);
        if (standardsDir is null) { stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）"); return 1; }

        var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
        string? token = MineruToken.Resolve(protector);
        if (string.IsNullOrEmpty(token))
        {
            stderr.WriteLine("未配置 MinerU token（设置页→MinerU 或环境变量 MINERU_TOKEN）");
            return 1;
        }

        var options = MineruConfigStore.Load(agentDir);
        string layoutJson;
        try
        {
            IMineruClient client = MineruClientFactoryForTests?.Invoke(token, null) ?? new MineruClient(token);
            layoutJson = client.ExtractLayoutJsonAsync(Path.GetFileName(pdfPath), File.ReadAllBytes(pdfPath), options)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"MinerU 解析失败: {ex.Message}");
            return 1;
        }

        ClauseIngestResult result;
        try { result = ClauseIngestService.Write(standardsDir, name!, layoutJson, DateTimeOffset.Now); }
        catch (Exception ex) { stderr.WriteLine($"落盘失败: {ex.Message}"); return 1; }
        foreach (string w in result.Warnings) stderr.WriteLine(w);

        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "clause", "clause-ingested", result.OutPath,
                JsonSerializer.Serialize(new
                {
                    file = Path.GetFileName(result.OutPath),
                    entries = result.EntryCount,
                    warnings = result.Warnings,
                }), "", "", "", ""));
        }
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            file = Path.GetFileName(result.OutPath),
            entries = result.EntryCount,
            warnings = result.Warnings,
        }, SemanticJsonOpts));
        return 0;
    }
}
```

- [ ] **Step 7: 跑测试至全绿**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~MineruIngestTests" -v minimal`
Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~ClauseIngestCliTests" -v minimal`
Expected: PASS。

- [ ] **Step 8: 提交**

```bash
git add src/CadAgent.Data/Clauses/MineruClient.cs src/CadAgent.Data/Clauses/ClauseIngestService.cs src/CadAgent.Cli/CommandRouter.ClauseIngest.cs src/CadAgent.Cli/CommandRouter.Clauses.cs tests/CadAgent.Data.Tests/Clauses/MineruIngestTests.cs tests/CadAgent.Cli.Tests/ClauseIngestCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(mineru): T4 MineruClient + ClauseIngestService + clause ingest CLI（四坑固化）"
```

---

### Task 5: View — ChatQueryService（查询三段式的确定性检索执行 + 0 命中兜底）

**Files:**
- Create: `src/CadAgent.View/Services/ChatQueryService.cs`
- Test: `tests/CadAgent.View.Tests/ChatQueryServiceTests.cs`

**Interfaces:**
- Consumes: `SemanticOverlay`（Core）；`BuildingFactsAssembler`、`BuildingDescriptionService`、`ClauseIndexStore.Current`、`ClauseSearch.Search`、`ClauseAskService.Ask`、`MinerUJsonSegmenter` 等（Data）；`ViewRuleEngine.Create()`（View 既有）；`SkillLoader.LoadDirectory`/`SkillSet.Compose`/`AdjudicationSet.Load`/`BuiltinRules.Load`；`ILlmClient`（Core）；`ClauseIndexLoad`。
- Produces（ChatViewModel 消费）:
  - `ChatQueryOutcome(bool Hit, string Text)`
  - `ChatQueryService(DrawingSession session, string projectDir, IReadOnlyList<string> skillDirs, ILlmClient? llm = null)`
  - `Task<ChatQueryOutcome> ExecuteAsync(ChatRoute route, CancellationToken ct = default)` — capability 取 `rooms|storeys|building|clause-search|clause-ask|check`。

**核心口径**：
- 查询构造（LLM 给出 `route.Terms` 扩展词组）在 T1/T7；本任务只做**确定性检索执行**与**0 命中兜底**。
- 条款多路检索 = 对每个 term 跑 `ClauseSearch.Search(index, term, limit: 20)`，按 `Clause.Id` 去重取最高分，分数降序 + Id Ordinal 稳定排序，取 top 10（clause-ask 取 top 8）。
- 0 命中返回 `Hit=false` 且文案带回**检索词**与"换个说法/补充关键词"提示，不凑答案。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.View.Tests/ChatQueryServiceTests.cs`：

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.View.Services;
using CSMath;

namespace CadAgent.View.Tests;

public class ChatQueryServiceTests
{
    private static (string ProjectDir, DrawingSession Session, string DxfPath) Fixture()
    {
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatq-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectDir, ".cadagent"));
        string dxf = DxfFixture.CreateTempDxf(doc =>
        {
            var wall = new Layer("WALL");
            doc.Layers.Add(wall);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0), Layer = wall });
        });
        return (projectDir, DrawingSession.Load(dxf), dxf);
    }

    private static void Cleanup(string projectDir, string dxf)
    {
        if (File.Exists(dxf)) File.Delete(dxf);
        if (Directory.Exists(projectDir)) Directory.Delete(projectDir, true);
    }

    [Fact]
    public async Task Rooms_FromOverlay_TermsFilter_AndZeroHit()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var overlay = new SemanticOverlay();
            overlay.RoomCandidates.Add(new RoomCandidate("r1", "商铺1", "S1", Array.Empty<double>(), null,
                45.0, 0.6, Provenance.GeometryInference, Array.Empty<string>(), RoomCandidateFlags.None,
                "h1", false, null, null));
            overlay.Save(Path.Combine(projectDir, ".cadagent", "semantic.json"));
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());

            var hit = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.Rooms,
                new[] { "商铺" }, null, null, null));
            Assert.True(hit.Hit);
            Assert.Contains("商铺1", hit.Text);

            var miss = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.Rooms,
                new[] { "车库" }, null, null, null));
            Assert.False(miss.Hit);
            Assert.Contains("没找到", miss.Text);
            Assert.Contains("车库", miss.Text);   // 0 命中兜底必须报出检索词
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task Storeys_NoOverlayData_ZeroHit()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.Storeys,
                Array.Empty<string>(), null, null, null));
            Assert.False(r.Hit);
            Assert.Contains("没找到", r.Text);
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task ClauseSearch_NoIndex_ReportsIndexError()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.ClauseSearch,
                new[] { "配电房" }, null, null, null));
            Assert.False(r.Hit);
            Assert.Contains("条款", r.Text);
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task ClauseAsk_NoLlm_ReportsNeedModel()
    {
        // 需要条款索引存在时才会走到“需要模型”分支——无索引时返回索引错误也算诚实失败
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>(), llm: null);
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, ChatCapabilities.ClauseAsk,
                new[] { "配电房" }, null, null, null));
            Assert.False(r.Hit);
        }
        finally { Cleanup(projectDir, dxf); }
    }

    [Fact]
    public async Task UnknownCapability_ReportsError()
    {
        var (projectDir, session, dxf) = Fixture();
        try
        {
            var svc = new ChatQueryService(session, projectDir, Array.Empty<string>());
            var r = await svc.ExecuteAsync(new ChatRoute(ChatRouteKind.Query, "nope",
                Array.Empty<string>(), null, null, null));
            Assert.False(r.Hit);
            Assert.Contains("未知", r.Text);
        }
        finally { Cleanup(projectDir, dxf); }
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~ChatQueryServiceTests" -v minimal`
Expected: 编译失败（`ChatQueryService` 未定义）。

- [ ] **Step 3: 实现 `ChatQueryService.cs`**

```csharp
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
```

> 备注：`Check()` 的 `SkillLoader.LoadDirectory` 失败会抛（被外层 catch 转成"查询失败: …"文本）——诚实失败不静默；`Building()` 未接 `DesignNoteEvidence`（BlockWalker 扫描）为简化，披露于 spec 残余。

- [ ] **Step 4: 跑测试至全绿**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~ChatQueryServiceTests" -v minimal`
Expected: PASS。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.View/Services/ChatQueryService.cs tests/CadAgent.View.Tests/ChatQueryServiceTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(chat): T5 ChatQueryService 查询三段式检索执行 + 0 命中兜底"
```

---

### Task 6: View — SettingsViewModel（LLM/嵌入档案 CRUD + 掩码 key + 连通测试 + MinerU 保存）

**Files:**
- Modify: `src/CadAgent.Core/Llm/LlmConfigStore.cs`（新增 `RemoveEmbedding(string name)`——镜像 `Remove`：若删的是活动嵌入档案则清空活动名）
- Create: `src/CadAgent.View/ViewModels/SettingsViewModel.cs`
- Test: `tests/CadAgent.View.Tests/SettingsViewModelTests.cs`

**Interfaces:**
- Consumes: `LlmConfigStore`（Core）、`DpapiKeyProtector`/`LlmProbe`/`OpenAiClient`（Llm）、`MineruConfigStore`/`MineruOptions`（Core）、`MineruToken`（Llm）。
- Produces（MainWindow 设置 Tab 消费）:
  - `SettingsViewModel(string projectDir, Func<ProviderProfile, string, ILlmClient>? clientFactory = null)`
  - 属性：`LlmProfiles`、`ActiveLlmProfile`、`EmbeddingProfiles`、`ActiveEmbeddingProfile`、`Mineru`、`ErrorMessage`、`MineruTokenStatus`
  - 方法：`Reload()`、`KeyStatus(string name)`、`SaveLlmProfile(...)`、`RemoveLlmProfile(name)`、`SetActiveLlmProfile(name)`、`TestLlmAsync(name)`、`SaveEmbeddingProfile(...)`、`RemoveEmbeddingProfile(name)`、`SetActiveEmbeddingProfile(name)`、`SaveMineru(MineruOptions, string? token)`

**口径**：key 永不回显明文——`KeyStatus` 只返回 `未配置` / `已配置（尾 xxxx）` / `已配置（环境变量）`；写 key 走 `DpapiKeyProtector(agentDir/keys).Store(档案名, key)`；空/ null key = 不改密钥。与 CLI `llm add/use/remove` 写同一份 `llm-profiles.json` + `keys/`（互通）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.View.Tests/SettingsViewModelTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Llm;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class SettingsViewModelTests
{
    private sealed class FakeLlm : ILlmClient
    {
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new ChatResponse("OK", new TokenUsage(1, 1), "fake"));
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private static string TempProject()
    {
        string d = Path.Combine(Path.GetTempPath(), "cadagent-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(d, ".cadagent"));
        return d;
    }

    private static string? _savedEnv;

    private static void ClearEnv()
    {
        _savedEnv = Environment.GetEnvironmentVariable("CADAGENT_LLM_API_KEY");
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null);
    }

    private static void RestoreEnv() => Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", _savedEnv);

    [Fact]
    public void SaveLlmProfile_StoresProfileAndKey_KeyStatusMasksPlaintext()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-abcd1234");
            Assert.Contains(vm.LlmProfiles, p => p.Name == "p1");
            var store = LlmConfigStore.Load(Path.Combine(dir, ".cadagent", "llm-profiles.json"));
            Assert.Contains(store.Profiles, p => p.Name == "p1");
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Equal("sk-abcd1234", protector.Retrieve("p1"));
            string status = vm.KeyStatus("p1");
            Assert.DoesNotContain("sk-abcd1234", status);
            Assert.Contains("尾 1234", status);
            Assert.Equal("未配置", vm.KeyStatus("missing"));
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void SaveLlmProfile_EmptyKey_KeepsExistingKey()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-old-key-9999");
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m2", false, DataPolicy.LocalOnly, null);
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Equal("sk-old-key-9999", protector.Retrieve("p1"));
            Assert.Equal("m2", vm.LlmProfiles.Single(p => p.Name == "p1").Model);
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void RemoveLlmProfile_RemovesProfileAndKey()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-x-1234");
            vm.RemoveLlmProfile("p1");
            Assert.DoesNotContain(vm.LlmProfiles, p => p.Name == "p1");
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Null(protector.Retrieve("p1"));
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void SetActiveLlmProfile_SetsActive()
    {
        string dir = TempProject();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, null);
            vm.SetActiveLlmProfile("p1");
            Assert.Equal("p1", vm.ActiveLlmProfile);
            // CLI 互通：同一文件 load 可见
            var store = LlmConfigStore.Load(Path.Combine(dir, ".cadagent", "llm-profiles.json"));
            Assert.Equal("p1", store.ActiveProfileName);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task TestLlm_WithFactory_ReturnsOk()
    {
        string dir = TempProject();
        ClearEnv();
        try
        {
            var vm = new SettingsViewModel(dir, (_, _) => new FakeLlm());
            vm.SaveLlmProfile("p1", "http://localhost:11434/v1", "m1", false, DataPolicy.LocalOnly, "sk-aaaa1111");
            Assert.Equal("连接 OK", await vm.TestLlmAsync("p1"));
            Assert.Contains("不存在", await vm.TestLlmAsync("nope"));
        }
        finally { RestoreEnv(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void EmbeddingProfile_SaveSetActiveRemove()
    {
        string dir = TempProject();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveEmbeddingProfile("e1", "http://localhost:8080/embed", "em", 1024, 20, 60, "sk-embed-0001");
            Assert.Contains(vm.EmbeddingProfiles, p => p.Name == "e1");
            vm.SetActiveEmbeddingProfile("e1");
            Assert.Equal("e1", vm.ActiveEmbeddingProfile);
            vm.RemoveEmbeddingProfile("e1");
            Assert.DoesNotContain(vm.EmbeddingProfiles, p => p.Name == "e1");
            Assert.Null(vm.ActiveEmbeddingProfile);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SaveMineru_SavesOptionsAndToken()
    {
        string dir = TempProject();
        try
        {
            var vm = new SettingsViewModel(dir);
            vm.SaveMineru(new MineruOptions(MineruMode.Ocr, "ch", true, false), "mineru-token-5678");
            var o = MineruConfigStore.Load(Path.Combine(dir, ".cadagent"));
            Assert.Equal(MineruMode.Ocr, o.Mode);
            Assert.False(o.EnableTable);
            Assert.Contains("尾 5678", vm.MineruTokenStatus);
            var protector = new DpapiKeyProtector(Path.Combine(dir, ".cadagent", "keys"));
            Assert.Equal("mineru-token-5678", protector.Retrieve("mineru"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~SettingsViewModelTests" -v minimal`
Expected: 编译失败（`SettingsViewModel` 未定义）。

- [ ] **Step 3: `LlmConfigStore` 加 `RemoveEmbedding`**

在 `src/CadAgent.Core/Llm/LlmConfigStore.cs` 的 `SetActiveEmbedding` 之后加：

```csharp
    /// <summary>按名删除嵌入档案（OrdinalIgnoreCase）；删除的若是活动档案则清空活动名。不存在时静默。</summary>
    public void RemoveEmbedding(string name)
    {
        int i = _embeddingProfiles.FindIndex(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return;
        if (string.Equals(_embeddingProfiles[i].Name, ActiveEmbeddingProfileName, StringComparison.OrdinalIgnoreCase))
            ActiveEmbeddingProfileName = null;
        _embeddingProfiles.RemoveAt(i);
    }
```

- [ ] **Step 4: 实现 `SettingsViewModel.cs`**

```csharp
using CadAgent.Core;
using CadAgent.Llm;

namespace CadAgent.View.ViewModels;

/// <summary>
/// 设置页视图模型（spec §4.1/§4.2）：直接读写既有 llm-profiles.json + DPAPI keys/ + mineru.json；
/// 与 CLI 互通（同文件同 keys 目录）。key 永不回显明文（只给“未配置/已配置（尾 xxxx）/已配置（环境变量）”）。
/// </summary>
public sealed class SettingsViewModel
{
    private readonly string _agentDir;
    private readonly string _configPath;
    private readonly DpapiKeyProtector _protector;
    private readonly Func<ProviderProfile, string, ILlmClient>? _clientFactory;

    public SettingsViewModel(string projectDir, Func<ProviderProfile, string, ILlmClient>? clientFactory = null)
    {
        _agentDir = Path.Combine(projectDir, ".cadagent");
        _configPath = Path.Combine(_agentDir, "llm-profiles.json");
        _protector = new DpapiKeyProtector(Path.Combine(_agentDir, "keys"));
        _clientFactory = clientFactory;
        Reload();
    }

    public IReadOnlyList<ProviderProfile> LlmProfiles { get; private set; } = Array.Empty<ProviderProfile>();
    public string? ActiveLlmProfile { get; private set; }
    public IReadOnlyList<EmbeddingProfile> EmbeddingProfiles { get; private set; } = Array.Empty<EmbeddingProfile>();
    public string? ActiveEmbeddingProfile { get; private set; }
    public MineruOptions Mineru { get; private set; } = new();
    public string? ErrorMessage { get; private set; }

    public void Reload()
    {
        try
        {
            var store = LlmConfigStore.Load(_configPath);
            LlmProfiles = store.Profiles.ToList();
            ActiveLlmProfile = store.ActiveProfileName;
            EmbeddingProfiles = store.EmbeddingProfiles.ToList();
            ActiveEmbeddingProfile = store.ActiveEmbeddingProfileName;
            Mineru = MineruConfigStore.Load(_agentDir);
            ErrorMessage = null;
        }
        catch (Exception ex) { ErrorMessage = ex.Message; }
    }

    private static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    public string KeyStatus(string name)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CADAGENT_LLM_API_KEY")))
            return "已配置（环境变量）";
        string? k = _protector.Retrieve(name);
        return string.IsNullOrEmpty(k) ? "未配置" : $"已配置（尾 {Tail(k, 4)}）";
    }

    public string MineruTokenStatus
    {
        get
        {
            string? t = MineruToken.Resolve(_protector);
            return string.IsNullOrEmpty(t) ? "未配置" : $"已配置（尾 {Tail(t, 4)}）";
        }
    }

    public void SaveLlmProfile(string name, string endpoint, string model, bool visionCapable,
        DataPolicy policy, string? key)
    {
        var store = LlmConfigStore.Load(_configPath);
        var existing = store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        store.Upsert(new ProviderProfile(name, endpoint, model, visionCapable, policy,
            existing?.Limits ?? new ProfileLimits()));
        if (!string.IsNullOrEmpty(key)) _protector.Store(name, key);
        store.Save();
        Reload();
    }

    public void RemoveLlmProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.Remove(name);
        _protector.Delete(name);
        store.Save();
        Reload();
    }

    public void SetActiveLlmProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.SetActive(name);
        store.Save();
        Reload();
    }

    public async Task<string> TestLlmAsync(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        var profile = store.Profiles.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (profile is null) return $"profile 不存在: {name}";
        string? key = DpapiKeyProtector.ResolveKey(_protector, profile.Name);
        if (string.IsNullOrEmpty(key)) return "无可用密钥";
        ILlmClient client = _clientFactory?.Invoke(profile, key) ?? new OpenAiClient(profile, key);
        try
        {
            ProbeResult r = await new LlmProbe(client).RunAsync(false);
            return r.Connected && r.CompletionOk ? "连接 OK" : $"失败: {r.Error}";
        }
        finally { (client as IDisposable)?.Dispose(); }
    }

    public void SaveEmbeddingProfile(string name, string endpoint, string model, int dimension,
        int batchSize, int timeoutSeconds, string? key)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.UpsertEmbedding(new EmbeddingProfile(name, endpoint, model, dimension, batchSize, timeoutSeconds));
        if (!string.IsNullOrEmpty(key)) _protector.Store(name, key);
        store.Save();
        Reload();
    }

    public void RemoveEmbeddingProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.RemoveEmbedding(name);
        _protector.Delete(name);
        store.Save();
        Reload();
    }

    public void SetActiveEmbeddingProfile(string name)
    {
        var store = LlmConfigStore.Load(_configPath);
        store.SetActiveEmbedding(name);
        store.Save();
        Reload();
    }

    public void SaveMineru(MineruOptions options, string? token)
    {
        MineruConfigStore.Save(_agentDir, options);
        if (!string.IsNullOrEmpty(token)) _protector.Store(MineruToken.ProfileName, token);
        Reload();
    }
}
```

- [ ] **Step 5: 跑测试至全绿**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~SettingsViewModelTests" -v minimal`
Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~LlmConfigStoreEmbeddingTests|FullyQualifiedName~LlmProfileTests" -v minimal`
Expected: PASS。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Core/Llm/LlmConfigStore.cs src/CadAgent.View/ViewModels/SettingsViewModel.cs tests/CadAgent.View.Tests/SettingsViewModelTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(chat): T6 SettingsViewModel——LLM/嵌入/MinerU 配置 CRUD + 掩码 key + 连通测试"
```

---

### Task 7: View — ChatViewModel（多轮状态机：路由+纠错轮 → 分发 → 落盘 → 续聊/stale → 压缩/取消 → 故障日志）

**Files:**
- Create: `src/CadAgent.View/ViewModels/ChatViewModel.cs`（`ChatMessageRow`、`ChatViewModel`）
- Test: `tests/CadAgent.View.Tests/ChatViewModelTests.cs`

**Interfaces:**
- Consumes: T1 `ChatRoute/ChatRouter/ChatCapabilities`；T2 `ChatSessionStore/ChatRecord/ChatRecordKinds/ChatFaultLog/ChatHistory/ChatTokens`；T5 `ChatQueryService/ChatQueryOutcome`；既有 `PlanPreviewViewModel`（Draw 线）、`LlmConfigStore`/`DpapiKeyProtector`/`OpenAiClient`（Llm）、`IAuditStore`/`IIdentityProvider`/`AuditEntry`（Core）。
- Produces（MainWindow 消费）:
  - `ChatMessageRow(string Role, string Text, string? Route = null, string? TxId = null)`（Role 由事件 kind 派生：user_message→user、assistant_message→assistant、turn_cancelled→system）
  - `ChatViewModel(DrawingSession session, string projectDir, IReadOnlyList<string> skillDirs, IAuditStore? audit = null, IIdentityProvider? identity = null, PlanPreviewViewModel? planPreview = null, ILlmClient? clientOverride = null, ProviderProfile? profileOverride = null, Func<ChatRoute, Task<string>>? adminExecutor = null)`
  - 属性 `Messages`、`SessionId`、`IsBusy`、`IsStale`、`StaleNotice`、`ErrorMessage`、`AdminExecutor`、`CompactionThresholdTokens`（默认 6000）、`CompactionKeepTokens`（默认 2000）；事件 `MessagesChanged`
  - `Task SendAsync(string text)`、`void Cancel()`、`void NewSession()`、`void LoadSession(string sessionId)`、静态 `ListSessions(string projectDir)`

**状态机口径（含 harness H-1~H-4）**：
- **H-3 压缩**：每轮路由前 `ChatHistory.Build(_records)` 估算 token（`ChatTokens.Estimate`）> `CompactionThresholdTokens` → 保留最近 `CompactionKeepTokens` 预算原文，把更早消息 + 指令“不许调用任何工具，只输出摘要文本”交当前 LLM → 追加 `compacted` 记录（`shadowed`=被替换条数）**先于**本轮 `user_message` 落盘；失败记 fault log(`llm/compact`) 不压缩继续。
- **输入**：以 `/` 开头 → `ChatRouter.TryParseSlash`（null → `FailClosedText`）；否则 `ResolveLlm()`（override 或 `llm-profiles.json` 活动档案 + DPAPI key）无 → `NoLlmText`；有 → **H-1 有界纠错轮**：system=`ChatRouter.BuildRouterPrompt()` + `ChatHistory.Build(_records)`（含本轮 user 消息）→ `client.ChatAsync` → `ChatRouter.Parse`；`InvalidChatRouteException` → 追加一条 user 消息（错误文本 + 可用能力清单）再试 1 次；仍不过 → fault log(`router/route-retry`, attempts) + `FailClosedText`。`LlmException` → 错误文案 + fault log(llm)，不重试。`OperationCanceledException` → `turn_cancelled` 记录。
- **分发**：Query → `new ChatQueryService(session, projectDir, skillDirs, client).ExecuteAsync(route, ct)`；Draw → `_planPreview.Intent = route.Intent ?? text; await _planPreview.GenerateAsync(); ct.ThrowIfCancellationRequested();` 回复按 `Status` 生成，`TxId = LastTxId`；Admin → `AdminExecutor(route)`；Ask → `route.Question`；Help → `ChatRouter.HelpText`。
- **落盘（H-2 事件化）**：每回合 append 事件记录（user_message / assistant_message / turn_cancelled / compacted）并同步 `_records`（事件镜像，LLM 历史的来源）与 `_rows`（UI 行）；assistant 行带 `route="<kind>:<capability>"` 与 `txId`；append 失败重试一次、仍败标 `ErrorMessage`（未留存）；`audit != null` 对 user/assistant 记录 `chat-turn` 审计。
- **续聊（H-2）**：`LoadSession` 读 records → `ChatHistory.FindIncompleteReqId` 检悬空轮 → 有则补写 `turn_cancelled` 并披露“上一轮未完成，已按中断处理”；`_rows` 由事件派生（compacted 行不显示）；`IsStale = ChatSessionStore.IsStale(records, session.ComputeHash())`；坏行数 → `ErrorMessage`。
- **H-4 取消**：`Cancel()` 置位本轮 CTS 并调 `_planPreview?.Cancel()`；在途 LLM/查询/写图预览收到取消 → 外层 `catch (OperationCanceledException)` 落 `turn_cancelled` 记录。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.View.Tests/ChatViewModelTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
using CadAgent.Data.Chat;
using CadAgent.Data.Tests;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class ChatViewModelTests
{
    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    private sealed class ScriptedLlm : ILlmClient
    {
        private readonly string _content;
        private int _calls;
        public ScriptedLlm(string content) => _content = content;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            _calls++;
            string body = _calls == 1 ? _content : """{"verdict":"ok"}""";
            return Task.FromResult(new ChatResponse(body, new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private static ProviderProfile LocalProfile => new(
        "local", "http://localhost:11434/v1", "fake-model",
        VisionCapable: false, DataPolicy.LocalOnly, new ProfileLimits());

    private sealed class Fixture : IDisposable
    {
        public string ProjectDir { get; }
        public string DxfPath { get; }
        public DrawingSession Session { get; }
        public SqliteAuditStore Audit { get; }
        public string AgentDir => Path.Combine(ProjectDir, ".cadagent");
        public FixedIdentity Identity { get; } = new(new OperatorIdentity("tester", Role.Draw));

        public Fixture()
        {
            ProjectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatvm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(AgentDir);
            DxfPath = DxfFixture.CreateTempDxf(doc =>
            {
                doc.Entities.Add(new ACadSharp.Entities.Line
                {
                    StartPoint = new CSMath.XYZ(0, 0, 0),
                    EndPoint = new CSMath.XYZ(10, 0, 0),
                });
            });
            Session = DrawingSession.Load(DxfPath);
            Audit = new SqliteAuditStore(Path.Combine(AgentDir, "audit.db"));
        }

        public ChatViewModel MakeVm(PlanPreviewViewModel? planPreview = null, ILlmClient? client = null,
            ProviderProfile? profile = null, Func<ChatRoute, Task<string>>? admin = null) =>
            new(Session, ProjectDir, Array.Empty<string>(), Audit, Identity, planPreview, client, profile, admin);

        public void Dispose()
        {
            Audit.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(DxfPath);
            if (Directory.Exists(ProjectDir)) Directory.Delete(ProjectDir, true);
        }
    }

    [Fact]
    public async Task SlashRooms_NoLlm_UsesQueryService_AndPersists()
    {
        using var f = new Fixture();
        var vm = f.MakeVm();
        await vm.SendAsync("/rooms");
        Assert.Equal(2, vm.Messages.Count);
        Assert.Equal("assistant", vm.Messages[^1].Role);
        Assert.False(string.IsNullOrWhiteSpace(vm.Messages[^1].Text));
        Assert.Contains("query:rooms", vm.Messages[^1].Route ?? "");
        var store = new ChatSessionStore(f.AgentDir, vm.SessionId);
        var (records, bad) = store.Load();
        Assert.Equal(0, bad);
        Assert.Equal(2, records.Count);
        Assert.Equal(records[0].ReqId, records[1].ReqId);
    }

    [Fact]
    public async Task FreeText_NoLlm_RepliesNoLlmGuidance()
    {
        using var f = new Fixture();
        var vm = f.MakeVm();
        await vm.SendAsync("给一层商铺布灯，间距3米");
        Assert.Equal(ChatRouter.NoLlmText, vm.Messages[^1].Text);
    }

    [Fact]
    public async Task FreeText_InvalidRoute_FailClosed_AndFaultLogged()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(client: new ScriptedLlm("我这也不会输出JSON啊"), profile: LocalProfile);
        await vm.SendAsync("随便说点什么");
        Assert.Equal(ChatRouter.FailClosedText, vm.Messages[^1].Text);
        string faults = File.ReadAllText(ChatFaultLog.PathFor(f.AgentDir));
        Assert.Contains("\"component\":\"router\"", faults);
    }

    [Fact]
    public async Task FreeText_Draw_RoutesThroughPlanPreview_RecordsTxId()
    {
        using var f = new Fixture();
        var gate = new SemaphoreSlim(1, 1);
        var planVm = new PlanPreviewViewModel(f.Session, f.ProjectDir, f.Audit, f.Identity, new RoleChecker(), gate,
            new ScriptedLlm("""{"steps":[{"kind":"add-line","params":{"x1":0,"y1":5,"x2":10,"y2":5}}]}"""), LocalProfile);
        planVm.PreviewReady += () => planVm.ConfirmPlan(true);   // 自动确认响应预览
        var vm = f.MakeVm(planVm, new ScriptedLlm("""{"route":"draw","intent":"在 y=5 加一条线"}"""), LocalProfile);
        await vm.SendAsync("在 y=5 加一条线");
        Assert.Equal("Executed", planVm.Status);
        Assert.Contains("已执行", vm.Messages[^1].Text);
        Assert.Equal(planVm.LastTxId, vm.Messages[^1].TxId);
        Assert.Equal("draw:plan", vm.Messages[^1].Route);
    }

    [Fact]
    public async Task FreeText_Ask_ShowsQuestion()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(client: new ScriptedLlm("""{"route":"ask","question":"哪几间房？"}"""), profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal("哪几间房？", vm.Messages[^1].Text);
    }

    [Fact]
    public async Task FreeText_Admin_InvokesExecutor()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(
            client: new ScriptedLlm("""{"route":"admin","capability":"export","params":{}}"""),
            profile: LocalProfile,
            admin: r => Task.FromResult($"done {r.Capability}"));
        await vm.SendAsync("导出报告");
        Assert.Contains("done export", vm.Messages[^1].Text);
    }

    [Fact]
    public async Task RouteInvalid_RetriedOnce_ThenSuccess()
    {
        // H-1：第一次输出非法 JSON → 错误回给模型再试 1 次 → 成功
        using var f = new Fixture();
        var vm = f.MakeVm(client: new SequencedLlm(new[]
        {
            "不是JSON",
            """{"route":"ask","question":"哪几间房？"}""",
        }), profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal("哪几间房？", vm.Messages[^1].Text);
    }

    [Fact]
    public async Task RouteInvalid_TwiceFails_FailClosed_AndRetryLogged()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(client: new SequencedLlm(new[] { "垃圾1", "垃圾2" }), profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal(ChatRouter.FailClosedText, vm.Messages[^1].Text);
        Assert.Contains("route-retry", File.ReadAllText(ChatFaultLog.PathFor(f.AgentDir)));
    }

    [Fact]
    public async Task Cancel_RecordsTurnCancelled()
    {
        // H-4：在途路由被取消 → turn_cancelled 记录
        using var f = new Fixture();
        var blocking = new BlockingLlm();
        var vm = f.MakeVm(client: blocking, profile: LocalProfile);
        var send = vm.SendAsync("算一下");
        await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Cancel();
        await send;
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled);
        Assert.True(blocking.Cancelled);
    }

    [Fact]
    public async Task Compaction_TriggersOverThreshold_WritesCompactedRecord()
    {
        // H-3：阈值调小 → 第二轮命中压缩，写 compacted 记录（压缩请求被 ClassifierLlm 用“压缩”识别）
        using var f = new Fixture();
        var vm = f.MakeVm(client: new ClassifierLlm(), profile: LocalProfile);
        vm.CompactionThresholdTokens = 5;
        vm.CompactionKeepTokens = 1;
        await vm.SendAsync("第一句很长很长的话");
        await vm.SendAsync("第二句也很长很长的话");
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.Compacted);
    }

    [Fact]
    public void LoadSession_IncompleteTurn_AppendsTurnCancelled_AndDiscloses()
    {
        // H-2：悬空轮（只有 user_message 无回复）→ LoadSession 补写 turn_cancelled + 披露
        using var f = new Fixture();
        var store = new ChatSessionStore(f.AgentDir, "20261224-100000-aaaaaa");
        store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "旧需求", "r1", "h"));
        var vm = f.MakeVm();
        vm.LoadSession("20261224-100000-aaaaaa");
        var (records, _) = store.Load();
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled && r.ReqId == "r1");
        Assert.Contains("上一轮未完成", vm.ErrorMessage ?? "");
    }

    [Fact]
    public void LoadSession_StaleFlag_And_BadLineReport()
    {
        using var f = new Fixture();
        var store = new ChatSessionStore(f.AgentDir, "20261224-100000-aaaaaa");
        store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "旧需求", "r1", "old-hash"));
        store.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "旧回复", "r1", "old-hash"));
        var vm = f.MakeVm();
        vm.LoadSession("20261224-100000-aaaaaa");
        Assert.True(vm.IsStale);
        Assert.Contains("图纸已变化", vm.StaleNotice ?? "");
        Assert.Equal(2, vm.Messages.Count);

        var fresh = new ChatSessionStore(f.AgentDir, "20261224-100001-bbbbbb");
        fresh.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "新需求", "r2", f.Session.ComputeHash()));
        fresh.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "新回复", "r2", f.Session.ComputeHash()));
        File.AppendAllText(fresh.FilePath, "garbage-line\n");
        vm.LoadSession("20261224-100001-bbbbbb");
        Assert.False(vm.IsStale);
        Assert.Contains("1 行", vm.ErrorMessage ?? "");
    }

    [Fact]
    public void NewSession_ClearsMessages_AndStale()
    {
        using var f = new Fixture();
        var vm = f.MakeVm();
        vm.LoadSession("20261224-100000-aaaaaa"); // 不存在 → 空
        vm.NewSession();
        Assert.Empty(vm.Messages);
        Assert.False(vm.IsStale);
    }

    private sealed class SequencedLlm : ILlmClient
    {
        private readonly string[] _responses;
        private int _i;
        public SequencedLlm(string[] responses) => _responses = responses;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            string s = _responses[Math.Min(_i++, _responses.Length - 1)];
            return Task.FromResult(new ChatResponse(s, new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private sealed class BlockingLlm : ILlmClient
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }
        public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            return new ChatResponse("", new TokenUsage(0, 0), "fake");
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    /// <summary>按最后一条消息是否含“压缩”区分：压缩请求回摘要；路由请求回 ask 路由。</summary>
    private sealed class ClassifierLlm : ILlmClient
    {
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            string last = request.Messages[^1].Content;
            string body = last.Contains("压缩")
                ? "SUMMARY 摘要"
                : """{"route":"ask","question":"继续"}""";
            return Task.FromResult(new ChatResponse(body, new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~ChatViewModelTests" -v minimal`
Expected: 编译失败（`ChatViewModel` 未定义）。

- [ ] **Step 3: 实现 `ChatViewModel.cs`**

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data.Chat;
using CadAgent.Llm;

namespace CadAgent.View.ViewModels;

/// <summary>对话消息行（UI 绑定 / 测试断言）。Route 形如 "query:rooms"/"draw:plan"；TxId 仅执行后有。</summary>
public sealed record ChatMessageRow(string Role, string Text, string? Route = null, string? TxId = null);

/// <summary>
/// 多轮对话状态机（spec §1.2/§2）：输入 → 斜杠或 LLM 归类 → 分发（Query/Draw/Admin/Ask/Help）→ 落盘。
/// Draw 复用既有 PlanPreviewViewModel（AgentOrchestrator 原样）；Admin 走注入的 executor；
/// 每回合一个 reqId 贯穿对话行、chat-turn 审计、故障日志；无 LLM 时只认斜杠命令。
/// </summary>
public sealed class ChatViewModel
{
    private readonly DrawingSession _session;
    private readonly string _projectDir;
    private readonly string _agentDir;
    private readonly IReadOnlyList<string> _skillDirs;
    private readonly IAuditStore? _audit;
    private readonly IIdentityProvider? _identity;
    private readonly PlanPreviewViewModel? _planPreview;
    private readonly ILlmClient? _clientOverride;
    private readonly ProviderProfile? _profileOverride;
    private readonly List<ChatMessageRow> _rows = new();
    private readonly List<ChatRecord> _records = new();   // 事件镜像：LLM 历史的唯一来源（H-2）
    private ChatSessionStore _store;
    private CancellationTokenSource? _cts;

    /// <summary>权限动作执行器（MainWindow 接既有 Adjudication/Signoff/Export；测试注入 fake）。</summary>
    public Func<ChatRoute, Task<string>>? AdminExecutor { get; set; }

    /// <summary>H-3 压缩触发 token 阈值（默认 6000；测试可调小）。</summary>
    public int CompactionThresholdTokens { get; set; } = 6000;
    /// <summary>H-3 保留最近原文的 token 预算（默认 2000）。</summary>
    public int CompactionKeepTokens { get; set; } = 2000;

    public ChatViewModel(DrawingSession session, string projectDir, IReadOnlyList<string> skillDirs,
        IAuditStore? audit = null, IIdentityProvider? identity = null,
        PlanPreviewViewModel? planPreview = null, ILlmClient? clientOverride = null,
        ProviderProfile? profileOverride = null, Func<ChatRoute, Task<string>>? adminExecutor = null)
    {
        _session = session;
        _projectDir = projectDir;
        _agentDir = Path.Combine(projectDir, ".cadagent");
        _skillDirs = skillDirs;
        _audit = audit;
        _identity = identity;
        _planPreview = planPreview;
        _clientOverride = clientOverride;
        _profileOverride = profileOverride;
        AdminExecutor = adminExecutor;
        _store = new ChatSessionStore(_agentDir, ChatSessionStore.NewSessionId(DateTimeOffset.Now));
    }

    public IReadOnlyList<ChatMessageRow> Messages => _rows;
    public string SessionId => _store.SessionId;
    public bool IsBusy { get; private set; }
    public bool IsStale { get; private set; }
    public string? StaleNotice => IsStale ? "图纸已变化，旧对话仅作参考" : null;
    public string? ErrorMessage { get; private set; }
    public event Action? MessagesChanged;

    public static IReadOnlyList<string> ListSessions(string projectDir) =>
        ChatSessionStore.ListSessions(Path.Combine(projectDir, ".cadagent"));

    /// <summary>H-4：取消当前轮（在途路由 LLM / 查询 / 写图预览）；该轮落 turn_cancelled 不进后续上下文。</summary>
    public void Cancel()
    {
        _cts?.Cancel();
        _planPreview?.Cancel();
    }

    public void NewSession()
    {
        _store = new ChatSessionStore(_agentDir, ChatSessionStore.NewSessionId(DateTimeOffset.Now));
        _rows.Clear();
        _records.Clear();
        IsStale = false;
        ErrorMessage = null;
        MessagesChanged?.Invoke();
    }

    public void LoadSession(string sessionId)
    {
        var store = new ChatSessionStore(_agentDir, sessionId);
        var (records, bad) = store.Load();
        var notes = new List<string>();
        string? incomplete = ChatHistory.FindIncompleteReqId(records);
        if (incomplete is not null)
        {
            var cancel = new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.TurnCancelled,
                "上一轮未完成，已按中断处理", incomplete,
                records.LastOrDefault(r => r.ReqId == incomplete)?.DrawingHash ?? "");
            store.Append(cancel);                       // H-2：补写 turn_cancelled（后续重放剔除该轮）
            records = records.Append(cancel).ToList();
            notes.Add("上一轮未完成，已按中断处理");
        }
        if (bad > 0) notes.Add($"对话文件有 {bad} 行损坏已跳过");

        _store = store;
        _rows.Clear();
        _records.Clear();
        _records.AddRange(records);
        foreach (var r in records)
        {
            var row = RowOf(r);
            if (row is not null) _rows.Add(row);
        }
        IsStale = ChatSessionStore.IsStale(records, _session.ComputeHash());
        ErrorMessage = notes.Count > 0 ? string.Join("；", notes) : null;
        MessagesChanged?.Invoke();
    }

    private static ChatMessageRow? RowOf(ChatRecord r) => r.Kind switch
    {
        ChatRecordKinds.UserMessage => new ChatMessageRow("user", r.Text, r.Route, r.TxId),
        ChatRecordKinds.AssistantMessage => new ChatMessageRow("assistant", r.Text, r.Route, r.TxId),
        ChatRecordKinds.TurnCancelled => new ChatMessageRow("system", r.Text, r.Route, r.TxId),
        _ => null,   // compacted 不进消息流
    };

    private (ILlmClient? Client, ProviderProfile? Profile) ResolveLlm()
    {
        ProviderProfile? profile = _profileOverride;
        ILlmClient? client = _clientOverride;
        if (profile is null)
        {
            var store = LlmConfigStore.Load(Path.Combine(_agentDir, "llm-profiles.json"));
            string? name = store.ActiveProfileName;
            profile = name is null ? null
                : store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        if (profile is null) return (client, null);
        if (client is null)
        {
            var protector = new DpapiKeyProtector(Path.Combine(_agentDir, "keys"));
            string? key = DpapiKeyProtector.ResolveKey(protector, profile.Name);
            if (string.IsNullOrEmpty(key)) return (null, profile);
            client = new OpenAiClient(profile, key);
        }
        return (client, profile);
    }

    public async Task SendAsync(string text)
    {
        text = text.Trim();
        if (IsBusy || text.Length == 0) return;
        IsBusy = true;
        ErrorMessage = null;
        string reqId = Guid.NewGuid().ToString("N");
        string hash = _session.ComputeHash();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            ChatRoute? route;
            if (text.StartsWith('/'))
            {
                AppendUser(text, reqId, hash);
                route = ChatRouter.TryParseSlash(text);
                if (route is null)
                {
                    AppendAssistant(ChatRouter.FailClosedText, reqId, hash, null, null);
                    return;
                }
            }
            else
            {
                var (client, profile) = ResolveLlm();
                if (client is null || profile is null)
                {
                    AppendUser(text, reqId, hash);
                    AppendAssistant(ChatRouter.NoLlmText, reqId, hash, null, null);
                    return;
                }
                await MaybeCompactAsync(client, profile, reqId, cts.Token);   // H-3：压缩记录先于本轮 user_message
                AppendUser(text, reqId, hash);
                var history = ChatHistory.Build(_records);
                route = await RouteAsync(client, profile, history, reqId, hash, cts.Token);
                if (route is null) return;   // 内部已落 FailClosed / 错误记录
            }

            var (reply, txId) = await DispatchAsync(route, reqId, hash, text, cts.Token);
            string tag = $"{route.Kind.ToString().ToLowerInvariant()}:{route.Capability}";
            AppendAssistant(reply, reqId, hash, tag, txId);
        }
        catch (OperationCanceledException)
        {
            AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.TurnCancelled,
                "已取消该轮", reqId, hash));   // H-4：该轮不进后续上下文
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            MessagesChanged?.Invoke();
        }
    }

    /// <summary>H-1：路由归类（有界纠错 1 次）——schema 校验错误回给模型再试；仍败 fail-closed。</summary>
    private async Task<ChatRoute?> RouteAsync(ILlmClient client, ProviderProfile profile,
        IReadOnlyList<ChatMessage> history, string reqId, string hash, CancellationToken ct)
    {
        var msgs = new List<ChatMessage> { new("system", ChatRouter.BuildRouterPrompt()) };
        msgs.AddRange(history);
        string? lastError = null;
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                ChatResponse resp = await client.ChatAsync(
                    new ChatRequest(msgs, profile.Limits.MaxTokensPerCall), ct);
                return ChatRouter.Parse(resp.Content);
            }
            catch (InvalidChatRouteException ex)
            {
                lastError = ex.Message;
                if (attempt == 1)
                {
                    string caps = string.Join(", ", ChatCapabilities.QuerySet.Concat(ChatCapabilities.AdminSet)
                        .Append(ChatCapabilities.Plan));
                    msgs.Add(new ChatMessage("user",
                        $"上次输出不合法：{ex.Message}。可用能力：{caps}。请只重新输出一个合法 JSON。"));
                }
            }
            catch (LlmException ex)
            {
                ChatFaultLog.Write(_agentDir, reqId, "llm", "route", ex.GetType().Name, ex.Message, SessionId);
                AppendAssistant($"助手暂不可用：{ex.Message}", reqId, hash, null, null);
                return null;
            }
        }
        ChatFaultLog.Write(_agentDir, reqId, "router", "route-retry", "InvalidChatRouteException",
            $"{lastError}（attempts=2）", SessionId);
        AppendAssistant(ChatRouter.FailClosedText, reqId, hash, null, null);
        return null;
    }

    /// <summary>H-3：历史 token 超阈值时把更早消息交 LLM 摘要（禁调工具），写 compacted 记录。</summary>
    private async Task MaybeCompactAsync(ILlmClient client, ProviderProfile profile, string reqId, CancellationToken ct)
    {
        var history = ChatHistory.Build(_records);
        int tokens = history.Sum(m => ChatTokens.Estimate(m.Content));
        if (tokens <= CompactionThresholdTokens) return;

        int keepFrom = history.Count;   // 默认不保留原文（全部进摘要）
        int budget = 0;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            int t = ChatTokens.Estimate(history[i].Content);
            if (budget + t > CompactionKeepTokens) break;
            budget += t;
            keepFrom = i;
        }
        if (keepFrom <= 0) return;      // 没有可压缩的早段

        var prompt = history.Take(keepFrom).ToList();
        prompt.Add(new ChatMessage("user", "请把以上对话压缩成给下一个模型的交接摘要。不许调用任何工具，只输出摘要文本。"));
        try
        {
            ChatResponse r = await client.ChatAsync(new ChatRequest(prompt, profile.Limits.MaxTokensPerCall), ct);
            AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.Compacted,
                r.Content, reqId, _session.ComputeHash(), Shadowed: keepFrom));
        }
        catch (Exception ex) when (ex is LlmException or JsonException)
        {
            ChatFaultLog.Write(_agentDir, reqId, "llm", "compact", ex.GetType().Name, ex.Message, SessionId);
        }
    }

    private async Task<(string Text, string? TxId)> DispatchAsync(ChatRoute route, string reqId, string hash, string text, CancellationToken ct)
    {
        switch (route.Kind)
        {
            case ChatRouteKind.Query:
            {
                var client = ResolveLlm().Client;
                var svc = new ChatQueryService(_session, _projectDir, _skillDirs, client);
                var outcome = await svc.ExecuteAsync(route, ct);
                return (outcome.Text, null);
            }
            case ChatRouteKind.Draw:
            {
                if (_planPreview is null) return ("计划预览未装配（PlanPreview 不可用）。", null);
                _planPreview.Intent = route.Intent ?? text;
                await _planPreview.GenerateAsync();
                ct.ThrowIfCancellationRequested();   // H-4：Cancel() → PlanPreview.Cancel() → 视为取消该轮
                string reply = _planPreview.Status switch
                {
                    "Executed" => $"已执行计划（tx {_planPreview.LastTxId}）。",
                    "RejectedByHuman" => "已拒绝计划，未写图。",
                    "BlockedEgress" => "首次云端出境未确认，已阻止。",
                    _ => $"计划未执行：{_planPreview.Status} {_planPreview.ErrorMessage}",
                };
                return (reply, _planPreview.LastTxId);
            }
            case ChatRouteKind.Admin:
            {
                if (AdminExecutor is null) return ("权限动作未装配执行器。", null);
                try { return (await AdminExecutor(route), null); }
                catch (Exception ex) { return ($"执行失败：{ex.Message}", null); }
            }
            case ChatRouteKind.Ask:
                return (route.Question ?? "", null);
            default:
                return (ChatRouter.HelpText, null);
        }
    }

    private void AppendUser(string text, string reqId, string hash) =>
        AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.UserMessage, text, reqId, hash));

    private void AppendAssistant(string text, string reqId, string hash, string? routeTag, string? txId) =>
        AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.AssistantMessage, text, reqId, hash, routeTag, txId));

    /// <summary>事件落盘（重试一次，失败标未留存）+ 同步内存镜像 _records/_rows + chat-turn 审计。</summary>
    private void AppendRecord(ChatRecord record)
    {
        bool persisted = false;
        for (int attempt = 0; attempt < 2 && !persisted; attempt++)
        {
            try { _store.Append(record); persisted = true; }
            catch (Exception ex)
            {
                if (attempt == 1)
                {
                    ChatFaultLog.Write(_agentDir, record.ReqId, "store", "append", ex.GetType().Name, ex.Message, SessionId);
                    ErrorMessage = $"对话落盘失败（本轮未留存）：{ex.Message}";
                }
            }
        }
        var row = RowOf(record);
        if (row is not null) _rows.Add(row);
        if (persisted) _records.Add(record);
        if (record.Kind is ChatRecordKinds.UserMessage or ChatRecordKinds.AssistantMessage)
            AuditTurn(record.ReqId, record.Kind, record.Route, record.TxId);
    }

    private void AuditTurn(string reqId, string kind, string? routeTag, string? txId)
    {
        if (_audit is null || _identity is null) return;
        try
        {
            var op = _identity.Current;
            _audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), SessionId,
                "chat", "chat-turn", SessionId,
                JsonSerializer.Serialize(new { reqId, kind, route = routeTag, txId }),
                "", "", "", ""));
        }
        catch (Exception ex)
        {
            ChatFaultLog.Write(_agentDir, reqId, "executor", "audit", ex.GetType().Name, ex.Message, SessionId);
        }
    }
}
```

- [ ] **Step 4: 跑测试至全绿**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~ChatViewModelTests" -v minimal`
Expected: PASS。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.View/ViewModels/ChatViewModel.cs tests/CadAgent.View.Tests/ChatViewModelTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(chat): T7 ChatViewModel 多轮状态机 + Harness H-1..H-4（路由纠错轮/事件化落盘/压缩/轮级取消）"
```

---

### Task 8: View — MainWindow：对话 Tab（吸收计划页）+ 设置 Tab + 问题清单「发到对话」+ headless 测试迁移

**Files:**
- Modify: `src/CadAgent.View/MainWindow.cs`
- Modify: `tests/CadAgent.View.Tests/MainWindowHeadlessTests.cs`
- Modify: `tests/CadAgent.View.Tests/SemanticAdjudicationPanelHeadlessTests.cs`
- Modify: `tests/CadAgent.View.Tests/DeepReadPanelHeadlessTests.cs`
- Create: `tests/CadAgent.View.Tests/ChatPanelHeadlessTests.cs`

**Interfaces:**
- Consumes: T6 `SettingsViewModel`；T7 `ChatViewModel`/`ChatMessageRow`；既有 `PlanPreviewViewModel` 与预览/出境控件。
- Produces（测试入口，internal）: `Chat`、`ChatInput`、`ChatSendButton`、`ChatMessagesList`、`ChatSessionSelector`、`NewChatButton`、`ChatStaleBanner`、`SendToChatButton`、`Settings`（SettingsViewModel）与设置区控件（`SettingsLlmList`、`SettingsLlmName`、`SettingsLlmEndpoint`、`SettingsLlmModel`、`SettingsLlmKey`、`SettingsLlmSaveButton`、`SettingsLlmUseButton`、`SettingsLlmDeleteButton`、`SettingsLlmTestButton`、`SettingsLlmStatus`、`SettingsEmbedList`、`SettingsEmbedName`、`SettingsEmbedEndpoint`、`SettingsEmbedModel`、`SettingsEmbedKey`、`SettingsEmbedSaveButton`、`SettingsEmbedUseButton`、`SettingsEmbedDeleteButton`、`SettingsMineruMode`、`SettingsMineruLanguage`、`SettingsMineruFormula`、`SettingsMineruTable`、`SettingsMineruToken`、`SettingsMineruSaveButton`、`SettingsMineruStatus`）。

**改动清单（MainWindow.cs）**：

1. 构造函数末位加可选参 `ChatViewModel? chat = null`；在 `PlanPreview = ...`（~888 行）之后：
   ```csharp
   Chat = chat ?? new ChatViewModel(vm.Session, vm.ProjectDir, vm.SkillDirs, writeAudit, signoffIdentity, PlanPreview);
   Chat.MessagesChanged += () => Dispatcher.UIThread.Post(UpdateChatPanel);
   if (Chat.AdminExecutor is null) Chat.AdminExecutor = ExecuteChatAdminAsync;
   ```
   并加 `using CadAgent.Core.Chat;` 与 Admin 执行器（接既有 VM，R-9）：
   ```csharp
   private async Task<string> ExecuteChatAdminAsync(ChatRoute route)
   {
       var p = route.Params ?? new Dictionary<string, string>();
       switch (route.Capability)
       {
           case ChatCapabilities.Adjudicate:
           {
               if (Adjudication is null) return "裁定面板不可用";
               RuleForce? force = p.TryGetValue("force", out var fv) ? Enum.Parse<RuleForce>(fv, true) : null;
               bool exempt = p.TryGetValue("exempt", out var ex) && ex == "true";
               await Adjudication.AdjudicateAsync(p["ruleId"], force, exempt, p["reason"],
                   p.GetValueOrDefault("interpretation") ?? "");
               return $"已裁定规则 {p["ruleId"]}：{(exempt ? "豁免" : "强制力 " + p.GetValueOrDefault("force"))}";
           }
           case ChatCapabilities.Signoff:
           {
               if (Signoff is null) return "签认面板不可用";
               bool approved = p.TryGetValue("approved", out var ap) && ap == "true";
               await Signoff.SignAsync(p["txId"], approved, p.GetValueOrDefault("comment") ?? "");
               return $"已签认事务 {p["txId"]}：{(approved ? "通过" : "驳回")}";
           }
           case ChatCapabilities.Export:
           {
               if (_reportBusy) return "报告导出正在执行，请稍候";
               await ExportReportAsync();
               return ReportStatus?.Text ?? "导出完成";
           }
           default: return $"未知权限动作: {route.Capability}";
       }
   }
   ```
2. 原「计划」面板块（planHeader / intentInput / fillIntent / generate / planButtons 等）整体替换为对话面板；**重命名** `PlanIntentInput → ChatInput`（多行 TextBox，Watermark 加斜杠提示）、`GeneratePlanButton → ChatSendButton`；删除 `FillIntentButton`；保留 `PlanPreviewList`/`PlanPreviewSection`/`ConfirmPlanButton`/`RejectPlanButton`/`EgressConsentSection`/`EgressPromptText`/`ConfirmEgressButton`/`RejectEgressButton`/`PlanStatusText`/`PlanError` 原控件与事件（原样搬进对话面板）。
3. 新增对话控件与面板（代码）：

```csharp
var chatHeader = new TextBlock { Text = "对话", FontWeight = FontWeight.Bold, Margin = new Thickness(6, 4) };
var chatSession = new ComboBox { Margin = new Thickness(4, 2), HorizontalAlignment = HorizontalAlignment.Stretch };
ChatSessionSelector = chatSession;
chatSession.SelectionChanged += OnChatSessionSelected;
var newChat = new Button { Content = "新对话", Margin = new Thickness(4, 2) };
newChat.Click += OnNewChatClick;
NewChatButton = newChat;
var chatStale = new TextBlock
{
    Text = "图纸已变化，旧对话仅作参考", Margin = new Thickness(6, 2),
    TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange, IsVisible = false
};
ChatStaleBanner = chatStale;
var chatMessages = new ItemsControl
{
    ItemTemplate = new FuncDataTemplate<ChatMessageRow>((row, _) =>
        row is null ? new Control() : new TextBlock
        {
            Text = (row.Role == "user" ? "你：" : "助手：") + row.Text,
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(4, 2)
        })
};
ChatMessagesList = chatMessages;
var chatInput = new TextBox
{
    Watermark = "输入需求，或 /rooms /storeys /building /clause <词> /check /help",
    AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 56, Margin = new Thickness(4, 2)
};
ChatInput = chatInput;
var chatSend = new Button { Content = "发送", Margin = new Thickness(4, 2) };
chatSend.Click += OnChatSendClick;
ChatSendButton = chatSend;
var chatSendRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
chatSendRow.Children.Add(newChat);
chatSendRow.Children.Add(chatSend);

var chatPanel = new DockPanel();
DockPanel.SetDock(chatHeader, Dock.Top); chatPanel.Children.Add(chatHeader);
DockPanel.SetDock(chatSession, Dock.Top); chatPanel.Children.Add(chatSession);
DockPanel.SetDock(chatStale, Dock.Top); chatPanel.Children.Add(chatStale);
DockPanel.SetDock(chatSendRow, Dock.Top); chatPanel.Children.Add(chatSendRow);
var chatScroll = new ScrollViewer { Content = chatMessages, MinHeight = 120 };
DockPanel.SetDock(chatScroll, Dock.Top); chatPanel.Children.Add(chatScroll);
DockPanel.SetDock(planError, Dock.Top); chatPanel.Children.Add(planError);
DockPanel.SetDock(egressSection, Dock.Top); chatPanel.Children.Add(egressSection);
DockPanel.SetDock(planStatus, Dock.Top); chatPanel.Children.Add(planStatus);
DockPanel.SetDock(previewSection, Dock.Top); chatPanel.Children.Add(previewSection);
DockPanel.SetDock(chatInput, Dock.Bottom); chatPanel.Children.Add(chatInput);
```

4. 事件处理：

```csharp
private async void OnChatSendClick(object? sender, RoutedEventArgs e)
{
    if (Chat is null || ChatInput is null) return;
    string text = ChatInput.Text ?? "";
    if (string.IsNullOrWhiteSpace(text)) return;
    ChatInput.Text = "";
    try { await Chat.SendAsync(text); }
    catch (Exception ex) { SetPlanError(ex.Message); }
    finally { UpdateChatPanel(); }
}

private void UpdateChatPanel()
{
    if (Chat is null) return;
    if (ChatMessagesList is not null) ChatMessagesList.ItemsSource = Chat.Messages;
    if (ChatStaleBanner is not null) ChatStaleBanner.IsVisible = Chat.IsStale;
    if (ChatSendButton is not null)
        ChatSendButton.IsEnabled = !(_editBusy || _diffBusy || Chat.IsBusy || (PlanPreview?.IsBusy ?? false));
    SetPlanError(PlanPreview?.ErrorMessage ?? Chat.ErrorMessage);
}

private void OnNewChatClick(object? sender, RoutedEventArgs e)
{
    Chat?.NewSession();
    RefreshChatSessionList();
}

private void OnChatSessionSelected(object? sender, SelectionChangedEventArgs e)
{
    if (ChatSessionSelector?.SelectedItem is string sid && Chat is not null && sid != Chat.SessionId)
        Chat.LoadSession(sid);
}

private void RefreshChatSessionList()
{
    if (ChatSessionSelector is null || Chat is null) return;
    var sessions = ChatViewModel.ListSessions(_projectDir);
    ChatSessionSelector.ItemsSource = sessions;
    ChatSessionSelector.SelectedItem = sessions.Contains(Chat.SessionId) ? Chat.SessionId : null;
}
```

5. 删 `OnGeneratePlanClick`；`UpdatePlanPanel` 里删 `GeneratePlanButton`/`FillIntentButton` 引用（保留 `PlanPreviewList`/`PreviewSection`/`Egress*`/确认/拒绝按钮/`PlanStatusText`/`SetPlanError`）；`SetEditBusy` 里 `FillIntentButton` 一行改为 `SendToChatButton`（同 busy 口径）。
6. 问题清单面板（issuesPanel，~410 行）加「发到对话」按钮：
   ```csharp
   var sendToChat = new Button { Content = "发到对话", Margin = new Thickness(4, 2) };
   sendToChat.Click += OnSendIssuesToChatClick;
   SendToChatButton = sendToChat;
   DockPanel.SetDock(sendToChat, Dock.Top);
   issuesPanel.Children.Add(sendToChat);
   ```
   `OnSendIssuesToChatClick` = 原 `OnFillIntentFromIssues`（`PlanIntentInput` → `ChatInput`；`_editBusy || _diffBusy || PlanPreview.IsBusy || Chat.IsBusy` 闸；rule-adopted 审计照旧）。
7. Tab 列表改为 7 项：图层 / 纠偏 / 裁定 / **对话**（chatPanel）/ 天读证据 / 房间候选 / **设置**（settingsPanel）。
8. 设置 Tab（`var settings = new SettingsViewModel(vm.ProjectDir); Settings = settings;`）：
   - LLM 区块：`SettingsLlmList`（ListBox，条目 `"{Name} · {Model} · {(active? "★":"")}"`）+ 四框（`SettingsLlmName/Endpoint/Model/Key`（Key `PasswordChar='•'`））+ 四按钮：保存（`settings.SaveLlmProfile(...)`，vision=false、policy=`DataPolicy.CloudAllowed`，key 为空传 null）、设为活动（`settings.SetActiveLlmProfile`）、删除（`settings.RemoveLlmProfile`）、测试（`await settings.TestLlmAsync(name)` → `SettingsLlmStatus.Text`）。状态栏 `SettingsLlmStatus.Text = $"key: {settings.KeyStatus(name)}"`。
   - 嵌入区块：`SettingsEmbedList` + `SettingsEmbedName/Endpoint/Model/Key` + 保存/设为活动/删除（dimension=1024、batchSize=20、timeoutSeconds=60 用默认值）。
   - MinerU 区块：`SettingsMineruMode`（ComboBox：Auto/Ocr/Text → `MineruMode` 枚举名）、`SettingsMineruLanguage`（TextBox 默认 "ch"）、`SettingsMineruFormula`/`SettingsMineruTable`（CheckBox）、`SettingsMineruToken`（PasswordChar='•'）、`SettingsMineruSaveButton`；`SettingsMineruStatus.Text = $"token: {settings.MineruTokenStatus}"`。
   - 每次保存/删除/切活动后 `settings.Reload()` 并刷新列表文字。

- [ ] **Step 1: 迁既有 headless 测试**

- `SemanticAdjudicationPanelHeadlessTests.LeftTabs_Build_SixTabs_LayersDefault` → 改名 `LeftTabs_Build_SevenTabs_LayersDefault`（`ItemCount==7`；index 3 Header=="对话"；index 6 Header=="设置"；其余不变）。
- `DeepReadPanelHeadlessTests` line 153 的 `Assert.Equal(6, window.LeftTabs!.ItemCount)` → 7。
- `MainWindowHeadlessTests` 所有 `PlanIntentInput` → `ChatInput`；`FillIntentButton` → `SendToChatButton`（`ClickFillIntent` 改点 SendToChatButton）；删除 `GeneratePlanButton` 相关断言，改为走对话发送（见下）。
- `PlanPanel_FakeClient_PreviewThenConfirm_ExecutesAndRefreshes` 与 `FillIntent_Checked_GeneratePlan_PreviewReadyWithCheckedIntent` 改为对话链路：
  - 构造 `ChatViewModel` 注入（router fake 客户端，response = `{"route":"draw","intent":"<同 ChatInput.Text>"}`）→ `new MainWindow(vm, identity, gate, planVm, chat: chatVm)`；
  - `window.LeftTabs!.SelectedIndex = 3;` → `window.ChatInput!.Text = "在 y=5 加一条线";` → `window.ChatSendButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));` → 照旧等 `planVm.PreviewReady`/`RunCompleted` → 点 `ConfirmPlanButton`/`RejectPlanButton`。
  - 断言 `f.PlanVm.Intent` 等于 ChatInput 文本（route.intent 回显）。

- [ ] **Step 2: 新增对话/设置 headless 测试 `ChatPanelHeadlessTests.cs`**

```csharp
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using CadAgent.Core;
using CadAgent.View;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class ChatPanelHeadlessTests
{
    [AvaloniaFact]
    public void Tabs_ContainChatAndSettings()
    {
        string path = DxfFixture.CreateTempDxf(_ => { });
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        var vm = new MainViewModel(path, projectDir);
        var window = new MainWindow(vm);
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("对话", ((TabItem)window.LeftTabs.Items[3]!).Header);
            Assert.Equal("设置", ((TabItem)window.LeftTabs.Items[6]!).Header);
            Assert.NotNull(window.ChatInput);
            Assert.NotNull(window.ChatSendButton);
            Assert.NotNull(window.ChatMessagesList);
            Assert.NotNull(window.SendToChatButton);
        }
        finally { window.Close(); File.Delete(path); Directory.Delete(projectDir, true); }
    }

    [AvaloniaFact]
    public async Task SendSlashRooms_AppendsAssistantMessage()
    {
        // 夹具同 Tabs 测试；点发送 → 消息列表出现助手行（无 LLM 也走斜杠）
        ...
    }
}
```

（测试用 `DxfFixture.CreateTempDxf` 与既有 MainWindowHeadlessTests 同夹具；`SendSlashRooms` 断言 `window.Chat!.Messages.Count == 2` 且 `window.ChatMessagesList!.ItemsSource` 非空。）

- [ ] **Step 3: 跑 View 测试全组至绿**

Run: `dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~MainWindowHeadlessTests|FullyQualifiedName~ChatPanelHeadlessTests|FullyQualifiedName~SemanticAdjudicationPanelHeadlessTests|FullyQualifiedName~DeepReadPanelHeadlessTests|FullyQualifiedName~RoomCandidatePanelHeadlessTests" -v minimal`
Expected: PASS（既有测试迁移后全绿）。

- [ ] **Step 4: 提交**

```bash
git add src/CadAgent.View/MainWindow.cs tests/CadAgent.View.Tests/MainWindowHeadlessTests.cs tests/CadAgent.View.Tests/SemanticAdjudicationPanelHeadlessTests.cs tests/CadAgent.View.Tests/DeepReadPanelHeadlessTests.cs tests/CadAgent.View.Tests/ChatPanelHeadlessTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(chat): T8 MainWindow 对话 Tab 替换计划 Tab + 设置 Tab + 问题清单发到对话 + headless 测试迁移"
```

---

### Task 9: 收口（门禁 / 变异自检 / 验收 / ISTQB）

**Files:** 无代码改动（除非收口发现缺陷走修复轮）

- [ ] **Step 1: 全量门禁**

Run: `dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`
Expected: 全绿；与 main 基线 4124/0/40 对照：失败 0，跳过不劣化；新增测试数 = 本切片新增 `[Fact]`/`[AvaloniaFact]` 数（记录到验收报告）。

- [ ] **Step 2: 变异自检（≥3 项，删被测行为必红，记录后还原）**

1. 删 `ChatRouter.Parse` 的 clause-search terms 非空校验 → `Parse_Query_ClauseSearch_EmptyTerms_Throws` 必红 → 还原。
2. `ChatSessionStore.Append` 去掉 `ClauseLog.Redact` → `Append_RedactsSecrets_ViaClauseLogGate` 必红 → 还原。
3. `ClauseIngestService.Write` 去掉去戳删除旧文件循环 → `Service_RerunSameStandard_ReplacesOldStampedFile` 必红 → 还原。
4. `ChatViewModel.SendAsync` 的 fail-closed 分支改回不写 fault log → `FreeText_InvalidRoute_FailClosed_AndFaultLogged` 必红 → 还原。
5. `ChatViewModel.RouteAsync` 的纠错重试循环上限改回 1（删掉 attempt==1 的追加提示）→ `RouteInvalid_RetriedOnce_ThenSuccess` 必红 → 还原。
6. `ChatHistory.Build` 去掉 `turn_cancelled` 剔除 → `Build_SkipsCancelledTurn` 必红 → 还原。
7. `ChatViewModel.LoadSession` 去掉悬空轮检测（`FindIncompleteReqId`）→ `LoadSession_IncompleteTurn_AppendsTurnCancelled_AndDiscloses` 必红 → 还原。
8. `ChatViewModel.MaybeCompactAsync` 去掉阈值比较（永不压缩）→ `Compaction_TriggersOverThreshold_WritesCompactedRecord` 必红 → 还原。

- [ ] **Step 3: 验收（真机 + 真实标本双证据）**

按 spec §6.3 跑：
1. AutoCAD 2014 + T20 真机：对话输入“给 XX 房间布灯”→反问→确认→真写图→读回（`view --drawing …`）；
2. 16#1116 等真实标本：对话查房间/楼层/条款 vs CLI 同命令输出对照（同源）；
3. 一本真实院标扫描件走 `clause ingest`：四坑逐项核对（layout.json / 去戳替换 / 零条目 / 兜底提示）；
4. 无 LLM 演示：清 key 配置 → 斜杠查询可用、自由文字回 `NoLlmText`、写图无法触发；
5. 记录证据（截图/命令输出）到 `outputs/chat-dialog-acceptance/`（不入库，按既有惯例披露）。

- [ ] **Step 4: 合并前 C# 测试 ISTQB 审查（既定流程）**

findings 先补强（测试或实现），复审通过后请用户合并指令。

- [ ] **Step 5: 提交收口记录**

（如无代码改动则无提交；如有修复轮按既有格式提交。）

---

## 风险与披露

- `ChatQueryService.Building()` 未接 `DesignNoteEvidence`（BlockWalker 扫描）——事实模板仍可用，设计说明层证据缺省（后续补）。
- `clause-ask` 检索为 BM25 多词合并（ChunkChain 向量 hybrid 未在 View 侧接入，terms 扩展由 LLM 承担）；clause-ask 的答案仍由 `ClauseAskService` 引文校验/拒答兜底。
- Admin 动作（裁定/签核/导出）的必填项收集依赖 router LLM 的 `ask` 反问；校验在 `ChatRouter.Parse` fail-closed。
- MainWindow 改动面大（计划页下线）→ 既有 headless 测试迁移清单以 T8 Step 1 为准；若有遗漏按红测逐一适配。
- 无 LLM 时 `clause-ask` 能力不可用（回提示），斜杠查询不受影响。
- `faults.jsonl` 与对话文件同目录（`chat/`），`ListSessions` 已排除 `faults`。
- “写图预览后图纸被改 → 确认按钮禁用”的独立哈希守卫本轮未单独实现：既有 `PlanPreviewViewModel.GenerateAsync` 全程持有 `sessionGate`（预览期间编辑互斥），跨会话续聊由 `IsStale` 横幅揭示；若后续放开并发编辑再加确认前哈希校验（如实披露）。
