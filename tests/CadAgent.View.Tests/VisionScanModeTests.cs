using System.Security.Cryptography;
using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using Avalonia.Headless.XUnit;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using CadAgent.Data.Tests;
using CadAgent.Data.Vision;
using CSMath;

namespace CadAgent.View.Tests;

/// <summary>
/// 视觉接线 T3：--vision-scan headless 入口编排（fake ILlmClient/profile 注入 seam，不触网）。
/// 夹具镜像 VisionCrossCheckerTests（图框块+设备属性 Insert A=深照型灯）；census 经 sidecar
/// 注入（普通 DXF + .cadagent/unparsed.json 源哈希匹配）→ Yellow（有原生+未解析，只读审查继续）；
/// 空文档+census → Red（拒绝留痕，零渲染零 llm）。
/// 闸口/出境/审计契约：Red→run-rejected+exit 1；NeedsFirstCloudConsent 无 --confirm-egress→
/// egress-blocked+exit 1（不静默发送）；有→ConfirmCloudConsent+egress-consent 留痕；
/// llm-call 每 tile（镜像 AgentOrchestrator.AuditLlmCall payload：model/usage/attempt）；
/// 无 seeded 不写 overlay（防空覆盖）。
/// R3：测试内 --confirm-egress=行使显式确认通道（用户先前授权云端测试）；生产须人工 flag（T4 协议注记）。
/// </summary>
public class VisionScanModeTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), $"visionscan-{Guid.NewGuid():N}");
    private readonly string _drawing;

    public VisionScanModeTests()
    {
        Directory.CreateDirectory(_project);
        // 单幅面视觉夹具：图框 (0,0)-(1000,700) + 图号属性 + 幅面名文字 + 设备 Insert（A=深照型灯）。
        _drawing = DxfFixture.CreateTempDxf(PopulateSingleSheet);
    }

    /// <summary>图框/图名/设备夹具（DXF 与 DWG 共用；DWG 用于「已验证空免重读源」路径）。</summary>
    private static void PopulateSingleSheet(CadDocument doc)
    {
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        var frameIns = new Insert(frame) { InsertPoint = new XYZ(0, 0, 0) };
        frameIns.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "Z-E01" });
        doc.Entities.Add(frameIns);
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(500, 650, 0), Value = "一层电力平面图", Height = 30, Layer = new Layer("图框") });
        var e = new BlockRecord("E");
        e.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 50 });
        doc.BlockRecords.Add(e);
        var layer = new Layer("EQUIP-照明");
        doc.Layers.Add(layer);
        var ins = new Insert(e) { InsertPoint = new XYZ(100, 100, 0), Layer = layer };
        ins.Attributes.Add(new AttributeEntity { Tag = "A", Value = "深照型灯" });
        doc.Entities.Add(ins);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_project, true);
        File.Delete(_drawing);
    }

    /// <summary>sidecar 注入 census（TCH_OPENING×2，源哈希匹配）→ Yellow（有原生+未解析）。</summary>
    private void InjectCensus(string? drawing = null) =>
        UnparsedCensusStore.Save(_project, drawing ?? _drawing,
            new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_OPENING", 2) }));

    private static ProviderProfile FakeProfile() =>
        new("fake-vl", "https://api.test/v1", "fake-vl", VisionCapable: true, DataPolicy.CloudAllowed, new ProfileLimits());

    private (int code, string stdout, string stderr) RunWith(ILlmClient client, params string[] extraArgs)
    {
        var outW = new StringWriter(); var errW = new StringWriter();
        var args = new List<string> { "--vision-scan", "--drawing", _drawing, "--project", _project };
        args.AddRange(extraArgs);
        int code = VisionScanMode.Run(args.ToArray(), outW, errW, client, FakeProfile());
        return (code, outW.ToString(), errW.ToString());
    }

    /// <summary>带 renderOptions 注入的运行（I-1 判别测试用；null=默认路径）。</summary>
    private (int code, string stdout, string stderr) RunWith(ILlmClient client,
        CadAgent.View.Rendering.RenderOptions? renderOptions, params string[] extraArgs)
    {
        var outW = new StringWriter(); var errW = new StringWriter();
        var args = new List<string> { "--vision-scan", "--drawing", _drawing, "--project", _project };
        args.AddRange(extraArgs);
        int code = VisionScanMode.Run(args.ToArray(), outW, errW, client, FakeProfile(), renderOptions);
        return (code, outW.ToString(), errW.ToString());
    }

    /// <summary>指定图纸路径的运行（DWG 夹具用）。</summary>
    private (int code, string stdout, string stderr) RunFor(string drawing, ILlmClient client, params string[] extraArgs)
    {
        var outW = new StringWriter(); var errW = new StringWriter();
        var args = new List<string> { "--vision-scan", "--drawing", drawing, "--project", _project };
        args.AddRange(extraArgs);
        int code = VisionScanMode.Run(args.ToArray(), outW, errW, client, FakeProfile());
        return (code, outW.ToString(), errW.ToString());
    }

    private List<AuditRecord> AuditRecords()
    {
        using var audit = new SqliteAuditStore(Path.Combine(_project, ".cadagent", "audit.db"));
        return audit.ReadAll().ToList();
    }

    /// <summary>fake VL 客户端：同步完成（Task.FromResult，仓库既有 fake 口径）；计次供"零 llm"断言；
    /// ImageChars 累计每次请求 data-url 长度（I-1 判别：注入 options 改变瓦片 PNG→入参体积随之变）。</summary>
    private sealed class FakeVisionClient : ILlmClient
    {
        private readonly string _content;
        public int Calls;
        public long ImageChars;
        public FakeVisionClient(string content) => _content = content;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            ImageChars += request.ImageUrl?.Length ?? 0;
            return Task.FromResult(new ChatResponse(_content, new TokenUsage(100, 50), "fake-vl"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake-vl" });
    }

    private const string MatchingClaims = """{"claims":[{"text":"深照型灯","region":"tile-1","confidence":0.8}]}""";

    [AvaloniaFact]
    public void VisionScan_LitClassCensus_NoOverlay_GateYellow_NotGreen()
    {
        // DXF 源 + sidecar census TCH_WALL×2（无 overlay 产物）：会话有效矩阵不点亮已点亮类 →
        // gate 为 Yellow（非 Green），扫描按只读审查继续，stdout level=Yellow；
        // 审计留 vision-scan（非 run-rejected），level 不冒充 Green。
        UnparsedCensusStore.Save(_project, _drawing,
            new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_WALL", 2) }));
        var client = new FakeVisionClient(MatchingClaims);

        var (code, stdout, stderr) = RunWith(client, "--confirm-egress");

        Assert.Equal(0, code);
        using (var doc = JsonDocument.Parse(stdout))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("Yellow", doc.RootElement.GetProperty("level").GetString());
        }
        var records = AuditRecords();
        Assert.DoesNotContain(records, r => r.Entry.Kind == "run-rejected");
        var scan = Assert.Single(records, r => r.Entry.Kind == "vision-scan");
        using (var p = JsonDocument.Parse(scan.Entry.ParamsJson))
            Assert.Equal("Yellow", p.RootElement.GetProperty("level").GetString());
        Assert.True(client.Calls >= 1);
        using var audit = new SqliteAuditStore(Path.Combine(_project, ".cadagent", "audit.db"));
        Assert.True(audit.VerifyChain(out _));
    }

    [AvaloniaFact]
    public void VisionScan_AnnotationOnlyCensus_Advisory_ContinuesAndAuditsLevel()
    {
        // 纯标注 census（TCH_TEXT×2，无 overlay）→ Advisory：扫描继续，stdout/审计 level=Advisory。
        UnparsedCensusStore.Save(_project, _drawing,
            new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_TEXT", 2) }));
        var client = new FakeVisionClient(MatchingClaims);

        var (code, stdout, stderr) = RunWith(client, "--confirm-egress");

        Assert.Equal(0, code);
        using (var doc = JsonDocument.Parse(stdout))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("Advisory", doc.RootElement.GetProperty("level").GetString());
        }
        var records = AuditRecords();
        Assert.DoesNotContain(records, r => r.Entry.Kind == "run-rejected");
        var scan = Assert.Single(records, r => r.Entry.Kind == "vision-scan");
        using (var p = JsonDocument.Parse(scan.Entry.ParamsJson))
            Assert.Equal("Advisory", p.RootElement.GetProperty("level").GetString());
        Assert.True(client.Calls >= 1);
        using var audit = new SqliteAuditStore(Path.Combine(_project, ".cadagent", "audit.db"));
        Assert.True(audit.VerifyChain(out _));
    }

    [AvaloniaFact]
    public void VisionScan_YellowSpecimen_FakeClient_SeedsAndAudits()
    {
        InjectCensus();
        var client = new FakeVisionClient(MatchingClaims);

        var (code, stdout, stderr) = RunWith(client, "--confirm-egress");

        Assert.Equal(0, code);
        using (var doc = JsonDocument.Parse(stdout))
        {
            var r = doc.RootElement;
            Assert.True(r.GetProperty("ok").GetBoolean());
            Assert.Equal("Yellow", r.GetProperty("level").GetString()); // Yellow 只读审查继续（不拒）
            int tiles = r.GetProperty("tiles").GetInt32();
            Assert.True(tiles >= 1);
            Assert.True(r.GetProperty("claims").GetInt32() >= 1);
            Assert.True(r.GetProperty("seeded").GetInt32() >= 1);
            // usage 合计 = tiles × (100,50)
            Assert.Equal(tiles * 100, r.GetProperty("usage").GetProperty("promptTokens").GetInt32());
            Assert.Equal(tiles * 50, r.GetProperty("usage").GetProperty("completionTokens").GetInt32());
            Assert.Equal(tiles, client.Calls); // 每 tile 一次读图
        }
        // overlay semantic.json 含 LlmInference 标注（视觉声称经矢量佐证种子）
        var overlay = SemanticOverlay.Load(Path.Combine(_project, ".cadagent", "semantic.json"));
        Assert.Contains(overlay.Annotations, a => a.Provenance == Provenance.LlmInference && a.Class == SemanticClass.Lighting);
        // 审计：llm-call/egress-consent/vision-scan + 链完整
        var records = AuditRecords();
        Assert.Contains(records, x => x.Entry.Kind == "llm-call" && x.Entry.Source == "llm");
        Assert.Contains(records, x => x.Entry.Kind == "egress-consent");
        Assert.Contains(records, x => x.Entry.Kind == "vision-scan");
        Assert.True(File.Exists(Path.Combine(_project, ".cadagent", "cloud-consent.json")));
        // llm-call payload 镜像 AuditLlmCall：model/usage/attempt（无图纸内容/密钥）
        var llm = records.First(x => x.Entry.Kind == "llm-call");
        using (var p = JsonDocument.Parse(llm.Entry.ParamsJson))
        {
            Assert.Equal("fake-vl", p.RootElement.GetProperty("model").GetString());
            Assert.Equal(100, p.RootElement.GetProperty("PromptTokens").GetInt32());
            Assert.Equal(50, p.RootElement.GetProperty("CompletionTokens").GetInt32());
            Assert.True(p.RootElement.GetProperty("attempt").GetInt32() >= 1);
        }
        Assert.DoesNotContain("api.test", stdout); // stdout 不含 endpoint/密钥面
        using var audit = new SqliteAuditStore(Path.Combine(_project, ".cadagent", "audit.db"));
        Assert.True(audit.VerifyChain(out _));
    }

    [AvaloniaFact]
    public void VisionScan_NoConsentFlag_RefusesEgress()
    {
        // Green 标本 + CloudAllowed 云端 profile + 无 --confirm-egress → NeedsFirstCloudConsent 拒绝
        var client = new FakeVisionClient(MatchingClaims);

        var (code, stdout, stderr) = RunWith(client); // 无 --confirm-egress

        Assert.Equal(1, code);
        Assert.Contains("--confirm-egress", stderr); // 指引明确确认通道
        Assert.Equal(0, client.Calls); // 零 llm（不静默发送）
        var records = AuditRecords();
        Assert.Contains(records, x => x.Entry.Kind == "egress-blocked");
        Assert.DoesNotContain(records, x => x.Entry.Kind == "llm-call");
        Assert.False(File.Exists(Path.Combine(_project, ".cadagent", "cloud-consent.json")));
    }

    [AvaloniaFact]
    public void VisionScan_RedSpecimen_Refused()
    {
        // proxy-only Red：空文档（零原生实体）+ census sidecar → Red 拒绝（零渲染零 llm）
        string redDrawing = DxfFixture.CreateTempDxf(_ => { });
        try
        {
            InjectCensus(redDrawing);
            var client = new FakeVisionClient(MatchingClaims);
            var outW = new StringWriter(); var errW = new StringWriter();
            int code = VisionScanMode.Run(
                new[] { "--vision-scan", "--drawing", redDrawing, "--project", _project, "--confirm-egress" },
                outW, errW, client, FakeProfile());

            Assert.Equal(1, code);
            Assert.Contains("图形导出", errW.ToString()); // T3Guidance
            Assert.Equal(0, client.Calls);
            var records = AuditRecords();
            var rejected = Assert.Single(records, r => r.Entry.Kind == "run-rejected");
            using (var p = JsonDocument.Parse(rejected.Entry.ParamsJson))
                Assert.Equal("Red", p.RootElement.GetProperty("level").GetString());
            Assert.DoesNotContain(records, r => r.Entry.Kind == "llm-call");
            Assert.DoesNotContain(records, r => r.Entry.Kind == "vision-scan");
            Assert.False(File.Exists(Path.Combine(_project, ".cadagent", "semantic.json")));
        }
        finally { File.Delete(redDrawing); }
    }

    [AvaloniaFact]
    public void VisionScan_NoSeeded_DoesNotWriteOverlay()
    {
        // 无矢量佐证 claim → seeded=0 → 既有 overlay 逐字不动（防空覆盖，Version 不++）
        string overlayPath = Path.Combine(_project, ".cadagent", "semantic.json");
        var pre = new SemanticOverlay();
        pre.UpsertAnnotation(new SemanticAnnotation("H1", SemanticClass.Wall, Provenance.HumanConfirmed, 1.0, "人工确认"));
        pre.Save(overlayPath);
        byte[] before = File.ReadAllBytes(overlayPath);
        var client = new FakeVisionClient("""{"claims":[{"text":"碳素波纹管","region":"说明区","confidence":0.9}]}""");

        var (code, stdout, _) = RunWith(client, "--confirm-egress");

        Assert.Equal(0, code);
        using (var doc = JsonDocument.Parse(stdout))
        {
            Assert.Equal(0, doc.RootElement.GetProperty("seeded").GetInt32());
            Assert.True(doc.RootElement.GetProperty("ambiguous").GetArrayLength() >= 1); // 歧义不静默
        }
        Assert.Equal(before, File.ReadAllBytes(overlayPath));
    }

    [AvaloniaFact]
    public void VisionScan_LocalOnlyProject_Refused()
    {
        // local-only.txt 硬约束（.cadagent 内，与 agent/llm 命令同口径）→ BlockedLocalOnly 拒绝
        Directory.CreateDirectory(Path.Combine(_project, ".cadagent"));
        File.WriteAllText(Path.Combine(_project, ".cadagent", "local-only.txt"), "");
        var client = new FakeVisionClient(MatchingClaims);

        var (code, _, stderr) = RunWith(client, "--confirm-egress");

        Assert.Equal(1, code);
        Assert.NotEmpty(stderr);
        Assert.Equal(0, client.Calls);
        Assert.Contains(AuditRecords(), x => x.Entry.Kind == "egress-blocked");
    }

    [AvaloniaFact]
    public void VisionScan_NoProfile_GuidanceExit1()
    {
        // 生产解析路径：无 override + 无 llm-profiles.json → stderr 指引 exit 1（零 llm）
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = VisionScanMode.Run(
            new[] { "--vision-scan", "--drawing", _drawing, "--project", _project }, outW, errW);
        Assert.Equal(1, code);
        Assert.Contains("profile", errW.ToString());
        Assert.DoesNotContain(AuditRecords(), x => x.Entry.Kind == "llm-call");
    }

    [Fact]
    public void VisionScan_MissingDrawing_UsageExit1()
    {
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = VisionScanMode.Run(new[] { "--vision-scan" }, outW, errW);
        Assert.Equal(1, code);
        Assert.Contains("--drawing", errW.ToString());
    }

    // ===== 项3 §5.1 / 合并前审查：已验证空 census 的二次打开与只读 sidecar =====

    [AvaloniaFact]
    public void VisionScan_SecondOpen_VerifiedEmpty_Green_DoesNotRewriteSourceOrSidecar()
    {
        // DWG 首载物化 working + 空 census → 侧车 VerifiedEmpty=true；二次打开经
        // LoadTrusted 信任 Empty（不重读源 DWG），CLI 同规则：已信任空 → 不回写 sidecar。
        string dwg = DxfFixture.CreateTempDwg(PopulateSingleSheet);
        try
        {
            string sidecar = Path.Combine(_project, ".cadagent", "unparsed.json");
            var (code1, stdout1, _) = RunFor(dwg, new FakeVisionClient(MatchingClaims), "--confirm-egress");
            Assert.Equal(0, code1);
            Assert.True(File.Exists(sidecar), "首载须写 census sidecar（CLI LoadWithCensus 同规则）");
            using (var d = JsonDocument.Parse(File.ReadAllText(sidecar)))
            {
                Assert.True(d.RootElement.GetProperty("VerifiedEmpty").GetBoolean());
                Assert.Equal(0, d.RootElement.GetProperty("Classes").GetArrayLength());
            }
            byte[] sidecarBefore = File.ReadAllBytes(sidecar);
            DateTime sidecarMtime = File.GetLastWriteTimeUtc(sidecar);
            DateTime sourceMtime = File.GetLastWriteTimeUtc(dwg);
            string sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dwg)));

            var (code2, stdout2, _) = RunFor(dwg, new FakeVisionClient(MatchingClaims), "--confirm-egress");

            Assert.Equal(0, code2);
            // 源文件不被扫描改写（mtime/内容哈希不变）。
            Assert.Equal(sourceMtime, File.GetLastWriteTimeUtc(dwg));
            Assert.Equal(sourceHash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dwg))));
            // 已信任空 → 不回写：sidecar 字节与 mtime 均不变（若信任丢失则会被重写）。
            Assert.Equal(sidecarBefore, File.ReadAllBytes(sidecar));
            Assert.Equal(sidecarMtime, File.GetLastWriteTimeUtc(sidecar));
            using var d2 = JsonDocument.Parse(stdout2);
            Assert.True(d2.RootElement.GetProperty("tiles").GetInt32() >= 1);
        }
        finally { File.Delete(dwg); }
    }

    [AvaloniaFact]
    public void VisionScan_UnwritableSidecar_StillScans()
    {
        // .cadagent/unparsed.json 被同名目录占位 → Save 尽力写失败（IOException 被吞），
        // 扫描不得因此失败（只读项目可开）。
        string sidecar = Path.Combine(_project, ".cadagent", "unparsed.json");
        Directory.CreateDirectory(sidecar);
        var (code, stdout, _) = RunWith(new FakeVisionClient(MatchingClaims), "--confirm-egress");
        Assert.Equal(0, code);
        Assert.True(Directory.Exists(sidecar));
        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
    }

    [AvaloniaFact]
    public void VisionScan_CensusFingerprintChanged_RewritesSidecar_MatchingCliRule()
    {
        // CLI 规则：未信任（mtime 变→指纹不符）+ 源在 → 总是回写。若 View 侧误把
        // 旧 sidecar 当已信任 Empty，则不会重写（字节不变）——本测试可判别。
        string sidecar = Path.Combine(_project, ".cadagent", "unparsed.json");
        var (code1, _, _) = RunWith(new FakeVisionClient(MatchingClaims), "--confirm-egress");
        Assert.Equal(0, code1);
        byte[] before = File.ReadAllBytes(sidecar);

        DateTime changed = File.GetLastWriteTimeUtc(_drawing).AddHours(1);
        File.SetLastWriteTimeUtc(_drawing, changed);

        var (code2, _, _) = RunWith(new FakeVisionClient(MatchingClaims), "--confirm-egress");
        Assert.Equal(0, code2);
        byte[] after = File.ReadAllBytes(sidecar);
        Assert.NotEqual(before, after); // 未信任 → 回写新指纹
        using var doc = JsonDocument.Parse(File.ReadAllText(sidecar));
        Assert.Equal(changed, doc.RootElement.GetProperty("SourceMtimeUtc").GetDateTime().ToUniversalTime());
        Assert.True(doc.RootElement.GetProperty("VerifiedEmpty").GetBoolean());
    }

    // ===== T4：--max-tiles 瓦片预算（真实云端成本控制；截断必须披露，不静默）=====

    /// <summary>多瓦夹具：图框 (0,0)-(1000,700) + 小字高文字（Height=2 → regionW≈233/regionH≈146
    /// 远小于幅面）+ 设备 Insert（A=深照型灯，GT 佐证面）。tile-coverage T1 密度格网口径：
    /// overview+图签瓦+2 密度格瓦=4 瓦（旧偏移网格 7 瓦口径随 T1 sanctioned 同步）。</summary>
    private static string CreateMultiTileDrawing() => DxfFixture.CreateTempDxf(doc =>
    {
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        var frameIns = new Insert(frame) { InsertPoint = new XYZ(0, 0, 0) };
        frameIns.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "Z-E01" });
        doc.Entities.Add(frameIns);
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(500, 650, 0), Value = "一层电力平面图", Height = 2, Layer = new Layer("图框") });
        var e = new BlockRecord("E");
        e.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 50 });
        doc.BlockRecords.Add(e);
        var layer = new Layer("EQUIP-照明");
        doc.Layers.Add(layer);
        var ins = new Insert(e) { InsertPoint = new XYZ(100, 100, 0), Layer = layer };
        ins.Attributes.Add(new AttributeEntity { Tag = "A", Value = "深照型灯" });
        doc.Entities.Add(ins);
    });

    [AvaloniaFact]
    public void VisionScan_MaxTiles_CapsReads_DisclosesTruncation()
    {
        string drawing = CreateMultiTileDrawing();
        try
        {
            InjectCensus(drawing);
            var client = new FakeVisionClient(MatchingClaims);
            var outW = new StringWriter(); var errW = new StringWriter();
            int code = VisionScanMode.Run(
                new[] { "--vision-scan", "--drawing", drawing, "--project", _project, "--confirm-egress", "--max-tiles", "2" },
                outW, errW, client, FakeProfile());

            Assert.Equal(0, code);
            Assert.Equal(2, client.Calls); // 预算闸：仅读前 2 瓦（云端成本上限）
            using (var doc = JsonDocument.Parse(outW.ToString()))
            {
                var r = doc.RootElement;
                Assert.Equal(2, r.GetProperty("tiles").GetInt32());
                Assert.Equal(4, r.GetProperty("tilesTotal").GetInt32()); // 截断披露：预算前总瓦数（T1 密度格网口径）
                Assert.Equal(2, r.GetProperty("maxTiles").GetInt32());
                Assert.Equal(2 * 100, r.GetProperty("usage").GetProperty("promptTokens").GetInt32());
                // tile-coverage T2：预算 shape 同样披露 coverage/regionW/heightBasis（加性字段）。
                // coverage=全量切瓦口径（截断前 TilingResult 聚合，非已读瓦覆盖率）；
                // 字高单峰 2 → median 口径 regionW=2800×2/24；8 inSheet 实体 5 被覆盖=5/8。
                Assert.Equal(5.0 / 8, r.GetProperty("coverage").GetDouble(), 6);
                Assert.Equal(2800 * 2.0 / 24, r.GetProperty("regionW").GetDouble(), 6);
                Assert.Equal("median", r.GetProperty("heightBasis").GetString());
            }
            Assert.Contains("--max-tiles", errW.ToString()); // 截断不静默（stderr 披露）
            Assert.Contains("4", errW.ToString());
            // 审计 vision-scan payload 同步披露（tilesTotal/maxTiles）
            var scan = AuditRecords().Single(r => r.Entry.Kind == "vision-scan");
            using (var p = JsonDocument.Parse(scan.Entry.ParamsJson))
            {
                Assert.Equal(2, p.RootElement.GetProperty("tiles").GetInt32());
                Assert.Equal(4, p.RootElement.GetProperty("tilesTotal").GetInt32());
                Assert.Equal(2, p.RootElement.GetProperty("maxTiles").GetInt32());
            }
            // llm-call 恰 2 条（每瓦一次，预算外零调用）
            Assert.Equal(2, AuditRecords().Count(r => r.Entry.Kind == "llm-call"));
        }
        finally { File.Delete(drawing); }
    }

    [AvaloniaTheory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("abc")]
    public void VisionScan_MaxTilesInvalid_UsageExit1_BeforeSideEffects(string value)
    {
        var client = new FakeVisionClient(MatchingClaims);
        var (code, stdout, stderr) = RunWith(client, "--confirm-egress", "--max-tiles", value);
        Assert.Equal(1, code);
        Assert.Contains("--max-tiles", stderr);
        Assert.Empty(stdout);
        Assert.Equal(0, client.Calls);
        // 用法错误先于一切副作用：不建 .cadagent/audit.db（check --skill 冲突先例）
        Assert.False(File.Exists(Path.Combine(_project, ".cadagent", "audit.db")));
    }

    [AvaloniaFact]
    public void VisionScan_NoMaxTiles_ShapeIncludesCoverage()
    {
        // sanctioned 契约演进（tile-coverage T2）：无预算 shape 加性披露 coverage/regionW/heightBasis；
        // 预算字段仍不得出现（无 --max-tiles → tilesTotal/maxTiles 缺如，T3 预算契约逐字保持）。
        // 默认夹具字高 30 → 单视口已覆盖整幅（早返）→ 诚实披露 coverage=0/regionW=0/heightBasis="none"。
        InjectCensus();
        var client = new FakeVisionClient(MatchingClaims);
        var (code, stdout, _) = RunWith(client, "--confirm-egress");
        Assert.Equal(0, code);
        Assert.DoesNotContain("tilesTotal", stdout);
        Assert.DoesNotContain("maxTiles", stdout);
        using var doc = JsonDocument.Parse(stdout);
        var r = doc.RootElement;
        Assert.Equal(0, r.GetProperty("coverage").GetDouble());
        Assert.Equal(0, r.GetProperty("regionW").GetDouble());
        Assert.Equal("none", r.GetProperty("heightBasis").GetString());
    }

    // ===== tile-coverage T2：TilingResult 消费 + stdout coverage/regionW/heightBasis 披露 =====

    /// <summary>双峰字高夹具：图框 (0,0)-(1000,700) + 图名文字 Height=5（图框层，锚层）+
    /// 微字 Height=0.5（DIM 层）——倍率 10≥8 判双峰 → 上峰 5 反算 regionW≈583.33&lt;幅宽
    /// （单视口不覆盖整幅，必切瓦）；图签瓦+密度格瓦覆盖内容 → coverage&gt;0。
    /// 设备 Insert（A=深照型灯）保持 GT 佐证面（fake claims 可种子）。</summary>
    private static string CreateBimodalDrawing() => DxfFixture.CreateTempDxf(doc =>
    {
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        var frameIns = new Insert(frame) { InsertPoint = new XYZ(0, 0, 0) };
        frameIns.Attributes.Add(new AttributeEntity { Tag = "图号", Value = "Z-E01" });
        doc.Entities.Add(frameIns);
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(500, 650, 0), Value = "一层电力平面图", Height = 5, Layer = new Layer("图框") });
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(900, 50, 0), Value = "微字标注", Height = 0.5, Layer = new Layer("DIM") });
        var e = new BlockRecord("E");
        e.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 50 });
        doc.BlockRecords.Add(e);
        var layer = new Layer("EQUIP-照明");
        doc.Layers.Add(layer);
        var ins = new Insert(e) { InsertPoint = new XYZ(100, 100, 0), Layer = layer };
        ins.Attributes.Add(new AttributeEntity { Tag = "A", Value = "深照型灯" });
        doc.Entities.Add(ins);
    });

    [AvaloniaFact]
    public void VisionScan_StdoutIncludesCoverageAndBasis()
    {
        // fake client + 双峰字高夹具 → stdout JSON 含 coverage>0 + heightBasis=="bimodal-upper" + regionW>0
        string drawing = CreateBimodalDrawing();
        try
        {
            InjectCensus(drawing);
            var client = new FakeVisionClient(MatchingClaims);
            var outW = new StringWriter(); var errW = new StringWriter();
            int code = VisionScanMode.Run(
                new[] { "--vision-scan", "--drawing", drawing, "--project", _project, "--confirm-egress" },
                outW, errW, client, FakeProfile());

            Assert.Equal(0, code);
            using var doc = JsonDocument.Parse(outW.ToString());
            var r = doc.RootElement;
            double coverage = r.GetProperty("coverage").GetDouble();
            Assert.True(coverage > 0 && coverage <= 1);
            Assert.Equal(8.0 / 9, coverage, 6); // 9 inSheet 实体，8 被≥1 非 overview 瓦覆盖（角点 (1000,700) 无瓦）
            Assert.Equal("bimodal-upper", r.GetProperty("heightBasis").GetString());
            Assert.Equal(2800 * 5.0 / 24, r.GetProperty("regionW").GetDouble(), 6); // 上峰字高 5 反算（非微字 0.5）
        }
        finally { File.Delete(drawing); }
    }

    // ===== tile-coverage T3：T2 遗留 minor 闭合——多幅面加权聚合 + 首非 none basis 直接钉住 =====

    /// <summary>双幅面夹具（镜像 SheetRegistryTests.TwoSheetDoc 双图框布局 + 本文件设备 Insert）：
    /// 幅面1 (0..1000) 图名 Height=5（图框层）+ 微字 Height=0.5×3（DIM 层）→ 倍率 10≥8 判双峰
    /// （bimodal-upper，上峰 5），inSheet 11 实体；幅面2 (2000..3000) 图名 Height=2 单峰
    /// （median），inSheet 8 实体。两幅权重不等（11 vs 8）、basis 相异、覆盖率相异 →
    /// 加权平均≠简单平均、首非 none≠任取，聚合公式可判别。</summary>
    private static string CreateTwoSheetDrawing() => DxfFixture.CreateTempDxf(doc =>
    {
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        for (int i = 0; i < 2; i++)
        {
            var frameIns = new Insert(frame) { InsertPoint = new XYZ(i * 2000, 0, 0) };
            frameIns.Attributes.Add(new AttributeEntity { Tag = "图号", Value = $"Z-E0{i + 1}" });
            doc.Entities.Add(frameIns);
        }
        var frameLayer = new Layer("图框");
        var dimLayer = new Layer("DIM");
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(500, 650, 0), Value = "一层电力平面图", Height = 5, Layer = frameLayer });
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(200, 200, 0), Value = "微字甲", Height = 0.5, Layer = dimLayer });
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(400, 300, 0), Value = "微字乙", Height = 0.5, Layer = dimLayer });
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(600, 200, 0), Value = "微字丙", Height = 0.5, Layer = dimLayer });
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(2500, 650, 0), Value = "二层电力平面图", Height = 2, Layer = frameLayer });
        var e = new BlockRecord("E");
        e.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 50 });
        doc.BlockRecords.Add(e);
        var layer = new Layer("EQUIP-照明");
        doc.Layers.Add(layer);
        foreach (double x in new[] { 100.0, 2100.0 })
        {
            var ins = new Insert(e) { InsertPoint = new XYZ(x, 100, 0), Layer = layer };
            ins.Attributes.Add(new AttributeEntity { Tag = "A", Value = "深照型灯" });
            doc.Entities.Add(ins);
        }
    });

    [AvaloniaFact]
    public void VisionScan_TwoSheets_WeightedCoverage_FirstNonNoneBasis()
    {
        // T2 聚合路径直接钉住（fake client 不触网）：coverage=实体数加权平均（非简单平均），
        // regionW/heightBasis=首幅非 none 值（幅面1 bimodal-upper 先于幅面2 median）。
        // 期望值独立重算：逐幅直调 SheetTiler.Tiles + walked 实体数加权（钉聚合公式，
        // 不硬编码几何脆值；T1/T2 实现先行，本测试钉住非驱动）。
        string drawing = CreateTwoSheetDrawing();
        try
        {
            var client = new FakeVisionClient(MatchingClaims);
            var outW = new StringWriter(); var errW = new StringWriter();
            int code = VisionScanMode.Run(
                new[] { "--vision-scan", "--drawing", drawing, "--project", _project, "--confirm-egress" },
                outW, errW, client, FakeProfile());
            Assert.Equal(0, code);

            var session = DrawingSession.Load(drawing);
            Assert.Equal(2, session.Sheets.Count);
            var walked = BlockWalker.Walk(session.Doc, session.Sheets).ToList();
            var tilings = session.Sheets.Select(s => SheetTiler.Tiles(s, walked)).ToList();
            var counts = session.Sheets.Select(s => walked.Count(w => w.SheetId == s.SheetId)).ToList();
            Assert.Equal(11, counts[0]); // 权重可判别：11 vs 8（属性不 walk，T2 探针口径）
            Assert.Equal(8, counts[1]);
            Assert.Equal("bimodal-upper", tilings[0].HeightBasis);
            Assert.Equal("median", tilings[1].HeightBasis); // 两幅 basis 相异→首非 none 可判别
            Assert.True(tilings[0].ContentCoverage > 0 && tilings[1].ContentCoverage > 0);
            double weighted = (tilings[0].ContentCoverage * counts[0] + tilings[1].ContentCoverage * counts[1])
                / (counts[0] + counts[1]);
            double simple = (tilings[0].ContentCoverage + tilings[1].ContentCoverage) / 2;
            Assert.True(Math.Abs(weighted - simple) > 1e-9, "夹具须使加权≠简单平均（权重可判别）");

            using var doc = JsonDocument.Parse(outW.ToString());
            var r = doc.RootElement;
            Assert.Equal(weighted, r.GetProperty("coverage").GetDouble(), 6); // 实体数加权聚合
            Assert.Equal("bimodal-upper", r.GetProperty("heightBasis").GetString()); // 首非 none=幅面1
            Assert.Equal(2800 * 5.0 / 24, r.GetProperty("regionW").GetDouble(), 6); // 首非 none 幅面区域宽
        }
        finally { File.Delete(drawing); }
    }

    // ===== R11②：consent 后异常 → 终态失败审计（审计者区分崩溃与完成，§9 缺口闭合）=====

    /// <summary>恒抛 fake：模拟 consent 后网络失败（HttpRequestException 经 ReadTilesAsync 逸出）。</summary>
    private sealed class ThrowingVisionClient : ILlmClient
    {
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default) =>
            throw new HttpRequestException("模拟网络失败");
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake-vl" });
    }

    /// <summary>首瓦成功后抛：模拟读图中途 timeout（部分 llm-call 已留痕的失败形态）。</summary>
    private sealed class FailAfterFirstClient : ILlmClient
    {
        private readonly FakeVisionClient _inner = new(MatchingClaims);
        public int Calls;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            if (Calls > 1) throw new TimeoutException("模拟超时");
            return _inner.ChatAsync(request, ct);
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake-vl" });
    }

    [AvaloniaFact]
    public void VisionScan_ClientThrows_FailureAudited_ChainGreen()
    {
        InjectCensus();
        var (code, stdout, stderr) = RunWith(new ThrowingVisionClient(), "--confirm-egress");

        Assert.Equal(1, code);
        Assert.Empty(stdout);
        Assert.Contains("模拟网络失败", stderr);
        var records = AuditRecords();
        Assert.Contains(records, x => x.Entry.Kind == "egress-consent"); // 失败发生于 consent 后
        // 终态失败条目：kind vision-scan + status=failed（成功 payload 无 status，加性区分）
        var failed = Assert.Single(records, r => r.Entry.Kind == "vision-scan");
        using (var p = JsonDocument.Parse(failed.Entry.ParamsJson))
        {
            Assert.Equal("failed", p.RootElement.GetProperty("status").GetString());
            Assert.Contains("模拟网络失败", p.RootElement.GetProperty("error").GetString());
            Assert.Equal(0, p.RootElement.GetProperty("tilesDone").GetInt32());
            Assert.Equal(0, p.RootElement.GetProperty("claimsSoFar").GetInt32());
        }
        using var audit = new SqliteAuditStore(Path.Combine(_project, ".cadagent", "audit.db"));
        Assert.True(audit.VerifyChain(out _)); // 失败留痕后链仍完整
    }

    [AvaloniaFact]
    public void VisionScan_MidReadFailure_ProgressAudited()
    {
        // 多瓦夹具首瓦读成功后 timeout：失败条目携带进度（tilesDone/claimsSoFar），
        // 与已留痕 llm-call 计数一致——审计者可重建中断点，不假装完成。
        string drawing = CreateMultiTileDrawing();
        try
        {
            InjectCensus(drawing);
            var client = new FailAfterFirstClient();
            var outW = new StringWriter(); var errW = new StringWriter();
            int code = VisionScanMode.Run(
                new[] { "--vision-scan", "--drawing", drawing, "--project", _project, "--confirm-egress" },
                outW, errW, client, FakeProfile());

            Assert.Equal(1, code);
            Assert.Equal(2, client.Calls); // 首瓦成功 + 次瓦抛
            Assert.Contains("模拟超时", errW.ToString());
            var records = AuditRecords();
            Assert.Single(records, r => r.Entry.Kind == "llm-call"); // 首瓦已留痕
            var failed = Assert.Single(records, r => r.Entry.Kind == "vision-scan");
            using (var p = JsonDocument.Parse(failed.Entry.ParamsJson))
            {
                Assert.Equal("failed", p.RootElement.GetProperty("status").GetString());
                Assert.Equal(1, p.RootElement.GetProperty("tilesDone").GetInt32());
                Assert.Equal(1, p.RootElement.GetProperty("claimsSoFar").GetInt32());
            }
            using var audit = new SqliteAuditStore(Path.Combine(_project, ".cadagent", "audit.db"));
            Assert.True(audit.VerifyChain(out _));
        }
        finally { File.Delete(drawing); }
    }

    [AvaloniaFact]
    public void VisionScan_InjectedRenderOptions_ReachesTilePng_DataUrlShrinks()
    {
        // I-1（Task3 复审）判别式：同夹具两次 Run——仅 renderOptions 变量不同（--max-tiles 1 限定单瓦，控负载）。
        // 极端注入（tinyExtentPx=1000 全线塌缩 + textSkipBelowPx=1000 文字全跳，测试 seam 直注不经 Load 校验，
        // 与 RenderOptions 优先级链「注入最高」语义一致）须让 fake 客户端收到的瓦片 data-url 体积骤减；
        // 若 options 在 VisionScanMode→RenderSnapshotProvider 路径被丢弃，两次合计逐字节相同 → 本测试失败。
        InjectCensus();
        var dflt = new FakeVisionClient(MatchingClaims);
        var (codeD, _, _) = RunWith(dflt, (CadAgent.View.Rendering.RenderOptions?)null, "--confirm-egress", "--max-tiles", "1");
        Assert.Equal(0, codeD);
        Assert.Equal(1, dflt.Calls);
        Assert.True(dflt.ImageChars > 0);

        var extreme = ExtremeCollapseOptions();
        var inj = new FakeVisionClient(MatchingClaims);
        var (codeI, _, _) = RunWith(inj, extreme, "--confirm-egress", "--max-tiles", "1");
        Assert.Equal(0, codeI);
        Assert.Equal(dflt.Calls, inj.Calls); // 同图同瓦数——唯一变量是配置
        // 判别裕度：opts 若被丢弃则逐字节相同；实测极端档 ≈ 默认 57%（暗背景 PNG 有压缩地板，阈值取 85%）。
        Assert.True(inj.ImageChars < dflt.ImageChars * 0.85,
            $"极端塌缩档瓦片 data-url 应显著小于默认档（{inj.ImageChars} vs {dflt.ImageChars}）——options 未到达扫描快照路径");
    }

    /// <summary>两档 tinyExtentPx/textSkipBelowPx 注大（其余逐值取默认，排除混淆变量）。</summary>
    private static CadAgent.View.Rendering.RenderOptions ExtremeCollapseOptions()
    {
        var d = new CadAgent.View.Rendering.QualityOptions();
        static CadAgent.View.Rendering.QualityThresholds Collapse(CadAgent.View.Rendering.QualityThresholds s) => new()
        {
            HatchMinAreaPx2 = s.HatchMinAreaPx2,
            HatchMaxPoints = s.HatchMaxPoints,
            TinyExtentPx = 1000,
            SimplifyStepPx = s.SimplifyStepPx,
            TextSkipBelowPx = 1000,
            TextSimplifyBelowPx = 1000,
        };
        return new CadAgent.View.Rendering.RenderOptions
        {
            Quality = new CadAgent.View.Rendering.QualityOptions
            {
                Refined = Collapse(d.Refined),
                Interactive = Collapse(d.Interactive),
            },
        };
    }
}
