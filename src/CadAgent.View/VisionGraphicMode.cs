using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using CadAgent.Data.Vision;
using CadAgent.Llm;
using CadAgent.View.Rendering;

namespace CadAgent.View;

/// <summary>relate --vision 的 headless 图形读图入口：blocks JSON → 逐块渲染瓦片 → VisionReader.ReadGraphicTileAsync → stdout JSON。</summary>
internal static class VisionGraphicMode
{
    private const int TileSize = 400;
    private const double HalfWorld = 500.0;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    // blocks JSON 入参（CLI 侧匿名对象 camelCase block/handle）——STJ 默认大小写敏感，
    // BlockReq 属性为 PascalCase，须开 PropertyNameCaseInsensitive 才能吃下 CLI 产物。
    private static readonly JsonSerializerOptions InOpts = new() { PropertyNameCaseInsensitive = true };

    private sealed class BlockReq { public string? Block { get; set; } public string? Handle { get; set; } }

    /// <summary>
    /// 入口：exit 0=逐块读图完成（stdout claims JSON）；exit 1=用法/出境/缺 key/异常拒绝。
    /// clientOverride/profileOverride 仅测试注入（fake 不触网）；生产路径 LlmConfigStore + DPAPI 解析。
    /// renderOptions（VisionScanMode I-1 同口径）：瓦片快照 provider 的生效配置——生产入口传 env
    /// CADAGENT_RENDER_CONFIG 载入结果；null → RenderOptions.Default（默认零变化）。
    /// R7 线程契约（VisionScanMode 同口径）：阶段一主调线程同步预渲染全部瓦片，阶段二才顺序读图
    /// （Task.Run 线程池执行，不捕获主调线程上下文）；await 后绝不再渲染。
    /// </summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr,
        ILlmClient? clientOverride = null, ProviderProfile? profileOverride = null,
        RenderOptions? renderOptions = null)
    {
        try
        {
            return RunCore(args, stdout, stderr, clientOverride, profileOverride, renderOptions);
        }
        catch (Exception ex)
        {
            // 异常兜底（VisionScanMode 同口径）：stderr + exit 1，不崩进程栈（网络/读图/渲染失败）
            // ——本入口无审计（extract 侧 relate-extract 审计收口），仅诚实报错。
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int RunCore(string[] args, TextWriter stdout, TextWriter stderr,
        ILlmClient? clientOverride, ProviderProfile? profileOverride, RenderOptions? renderOptions)
    {
        string? drawing = GetOption(args, "--drawing");
        string? blocksPath = GetOption(args, "--blocks");
        if (drawing is null || blocksPath is null || !File.Exists(blocksPath))
        {
            stderr.WriteLine("用法: CadAgent.View --vision-graphic --drawing <file> --project <dir> --blocks <json> [--confirm-egress] [--name <profile>]");
            return 1;
        }
        string project = GetOption(args, "--project") ?? Directory.GetCurrentDirectory();
        string agentDir = Path.Combine(project, ".cadagent");
        bool confirmEgress = args.Contains("--confirm-egress");

        ProviderProfile? profile = profileOverride;
        if (profile is null)
        {
            var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
            string? name = GetOption(args, "--name") ?? store.ActiveProfileName;
            if (name is null) { stderr.WriteLine("无活动 profile，请先 llm use 或 --name 指定"); return 1; }
            profile = store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (profile is null) { stderr.WriteLine($"profile 不存在: {name}"); return 1; }
        }
        string? key = null;
        if (clientOverride is null)
        {
            var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
            key = DpapiKeyProtector.ResolveKey(protector, profile.Name);
            if (string.IsNullOrEmpty(key)) { stderr.WriteLine("无可用密钥（llm add --key 或 CADAGENT_LLM_API_KEY）"); return 1; }
        }
        // 出境闸先于任何网络调用（渲染为本地；读图才触网）。
        var egress = new EgressPolicy(agentDir);
        var decision = egress.Evaluate(profile, drawingData: true);
        if (decision == EgressDecision.BlockedLocalOnly) { stderr.WriteLine("数据出境被本地约束阻止（local-only）"); return 1; }
        if (decision == EgressDecision.NeedsFirstCloudConsent)
        {
            if (!confirmEgress) { stderr.WriteLine($"首次云端出境需 --confirm-egress 明确确认（图纸数据将发送至 {profile.Endpoint}）"); return 1; }
            egress.ConfirmCloudConsent();
        }

        var doc = DrawingSession.Load(drawing);
        var walked = BlockWalker.Walk(doc.Doc, doc.Sheets).ToList();
        var byHandle = walked.GroupBy(w => w.HandlePath).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var reqs = JsonSerializer.Deserialize<List<BlockReq>>(File.ReadAllText(blocksPath), InOpts) ?? new();
        var provider = new RenderSnapshotProvider(doc, renderOptions ?? RenderOptions.Default);
        ILlmClient client = clientOverride ?? new OpenAiClient(profile!, key!);
        var reader = new VisionReader(client);

        // 阶段一（R7）：主调线程同步预渲染全部瓦片 PNG。
        var rendered = new List<(string Block, byte[] Png)>();
        foreach (var r in reqs)
        {
            if (r.Block is null || r.Handle is null) continue;
            if (!byHandle.TryGetValue(r.Handle, out var w) || w.SheetId is null) continue;
            var rect = (w.WorldX - HalfWorld, w.WorldY - HalfWorld, w.WorldX + HalfWorld, w.WorldY + HalfWorld);
            rendered.Add((r.Block, provider.RenderPng(w.SheetId, rect, TileSize, TileSize)));
        }
        // 阶段二（R7）：渲染全部完成后才顺序读图（Task.Run 线程池执行，不捕获主调线程上下文）。
        var results = Task.Run(async () =>
        {
            var list = new List<object>();
            foreach (var (block, png) in rendered)
            {
                // spec §7：单块读图失败（网络/HTTP LlmException 等）→ 该块空 claims+parseError 降级，
                // 不中断整批；parseError 只带异常类型名（脱敏：不带消息里的密钥/路径）。
                try
                {
                    var read = await reader.ReadGraphicTileAsync(png).ConfigureAwait(false);
                    list.Add(new { block, claims = read.Claims, parseError = read.ParseError });
                }
                catch (Exception ex)
                {
                    list.Add(new { block, claims = Array.Empty<VisionGraphicClaim>(), parseError = ex.GetType().Name });
                }
            }
            return list;
        }).GetAwaiter().GetResult();
        stdout.WriteLine(JsonSerializer.Serialize(new { results }, JsonOpts));
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
