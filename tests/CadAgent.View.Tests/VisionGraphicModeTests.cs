using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using Avalonia.Headless.XUnit;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Relations;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.View.Tests;

/// <summary>
/// 视觉补盲 T8：--vision-graphic headless 入口（fake ILlmClient/profile 注入 seam，不触网）。
/// 覆盖 brief CLI 测试集未触达的接缝：blocks JSON（CLI 侧 camelCase block/handle 匿名对象产物）
/// 反序列化 → 逐块渲染瓦片 → ReadGraphicTileAsync → stdout claims JSON，
/// 并按生产消费口径回灌 RelationVisionGate.ParseGraphicResults（round-trip 钉住 CLI↔View JSON 契约）。
/// 用法错误先于一切副作用（不渲染不读图）。
/// </summary>
public class VisionGraphicModeTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), $"visiongraphic-{Guid.NewGuid():N}");
    private readonly string _drawing;

    public VisionGraphicModeTests()
    {
        Directory.CreateDirectory(_project);
        var doc = new CadDocument();
        // CadDocument 自带默认层 "0"，再 Add 同名层会撞表（RelateExtractCliTests 先例）——取既有默认层。
        var layer = doc.Layers.First(l => l.Name == "0");
        var blk = new BlockRecord("BLK-X");
        doc.BlockRecords.Add(blk);
        var ins = new Insert(blk) { InsertPoint = new XYZ(500, 500, 0), Layer = layer };
        doc.Entities.Add(ins);
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(520, 500, 0), Value = "PF-1", Height = 30, Layer = layer });
        // 第二块（I-1 逐块降级测试用）：与 BLK-X 分开摆放，互不干扰瓦片。
        var blkY = new BlockRecord("BLK-Y");
        doc.BlockRecords.Add(blkY);
        doc.Entities.Add(new Insert(blkY) { InsertPoint = new XYZ(3000, 3000, 0), Layer = layer });
        _drawing = Path.Combine(_project, "a.dxf");
        using var fs = File.Create(_drawing);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
    }

    public void Dispose()
    {
        try { Directory.Delete(_project, true); } catch { }
    }

    /// <summary>fake VL 客户端：同步完成（Task.FromResult，VisionScanModeTests 同口径）；计次供"零读图"断言。</summary>
    private sealed class FakeVisionClient : ILlmClient
    {
        private readonly string _content;
        public int Calls;
        public FakeVisionClient(string content) => _content = content;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ChatResponse(_content, new TokenUsage(100, 50), "fake-vl"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake-vl" });
    }

    /// <summary>fake VL 客户端：第 1 次调用抛 LlmException（网络/HTTP 失败模拟），其后正常返回。</summary>
    private sealed class ThrowFirstFakeVisionClient : ILlmClient
    {
        private readonly string _content;
        public int Calls;
        public ThrowFirstFakeVisionClient(string content) => _content = content;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            if (Calls == 1) throw new LlmException("simulated network failure");
            return Task.FromResult(new ChatResponse(_content, new TokenUsage(100, 50), "fake-vl"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake-vl" });
    }

    private static ProviderProfile FakeProfile() =>
        new("fake-vl", "https://api.test/v1", "fake-vl", VisionCapable: true, DataPolicy.CloudAllowed, new ProfileLimits());

    [AvaloniaFact]
    public void VisionGraphic_CamelCaseBlocksJson_RoundTripsThroughParseGraphicResults()
    {
        var d = DrawingSession.Load(_drawing);
        var walked = BlockWalker.Walk(d.Doc, d.Sheets).ToList();
        var ins = walked.First(w => w.Entity is Insert);
        // 与 CLI 生产端逐字同形（camelCase block/handle 匿名对象序列化）。
        string blocksPath = Path.Combine(_project, "vision-blocks.json");
        File.WriteAllText(blocksPath, JsonSerializer.Serialize(new[] { new { block = "BLK-X", handle = ins.HandlePath } }));

        var client = new FakeVisionClient("""{"claims":[{"kind":"symbol-class","text":"Equipment","region":"center","confidence":0.9}]}""");
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = VisionGraphicMode.Run(new[]
        {
            "--vision-graphic", "--drawing", _drawing, "--project", _project,
            "--blocks", blocksPath, "--confirm-egress",
        }, outW, errW, client, FakeProfile());

        Assert.Equal(0, code);
        Assert.Equal(1, client.Calls);
        var dict = RelationVisionGate.ParseGraphicResults(outW.ToString());
        Assert.True(dict.ContainsKey("BLK-X"), $"stdout={outW}");
        var claims = dict["BLK-X"].Claims;
        Assert.Single(claims);
        Assert.Equal("symbol-class", claims[0].Kind);
        Assert.Equal("Equipment", claims[0].Text);
        Assert.Equal("center", claims[0].Region);
        Assert.Equal(0.9, claims[0].Confidence);
    }

    [AvaloniaFact]
    public void VisionGraphic_MissingBlocks_UsageExit1_ZeroReads()
    {
        var client = new FakeVisionClient("{}");
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = VisionGraphicMode.Run(new[]
        {
            "--vision-graphic", "--drawing", _drawing, "--project", _project, "--confirm-egress",
        }, outW, errW, client, FakeProfile());
        Assert.Equal(1, code);
        Assert.Contains("用法", errW.ToString());
        Assert.Equal(0, client.Calls);
    }

    [AvaloniaFact]
    public void VisionGraphic_FirstTileReadThrows_PerBlockDegrade_NotAbortBatch()
    {
        // I-1：第 1 块 ReadGraphicTileAsync 抛（网络/HTTP 失败）、第 2 块正常 →
        // 不抛不中止整批，stdout 仍含 2 条 results；第 1 条 claims 空 + parseError 非空（脱敏=异常类型名）。
        var d = DrawingSession.Load(_drawing);
        var walked = BlockWalker.Walk(d.Doc, d.Sheets).ToList();
        var byName = walked.Where(w => w.Entity is Insert)
            .ToDictionary(w => ((Insert)w.Entity).Block!.Name, StringComparer.Ordinal);
        string blocksPath = Path.Combine(_project, "vision-blocks-2.json");
        File.WriteAllText(blocksPath, JsonSerializer.Serialize(new[]
        {
            new { block = "BLK-X", handle = byName["BLK-X"].HandlePath },
            new { block = "BLK-Y", handle = byName["BLK-Y"].HandlePath },
        }));

        var client = new ThrowFirstFakeVisionClient("""{"claims":[{"kind":"symbol-class","text":"Equipment","region":"center","confidence":0.9}]}""");
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = VisionGraphicMode.Run(new[]
        {
            "--vision-graphic", "--drawing", _drawing, "--project", _project,
            "--blocks", blocksPath, "--confirm-egress",
        }, outW, errW, client, FakeProfile());

        Assert.Equal(0, code);
        Assert.Equal(2, client.Calls);
        using var jd = JsonDocument.Parse(outW.ToString());
        var arr = jd.RootElement.GetProperty("results");
        Assert.Equal(2, arr.GetArrayLength());
        Assert.Equal("BLK-X", arr[0].GetProperty("block").GetString());
        Assert.Equal(0, arr[0].GetProperty("claims").GetArrayLength());
        Assert.Equal("LlmException", arr[0].GetProperty("parseError").GetString()); // 脱敏：只留异常类型名
        Assert.Equal("BLK-Y", arr[1].GetProperty("block").GetString());
        Assert.Equal(1, arr[1].GetProperty("claims").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, arr[1].GetProperty("parseError").ValueKind);
    }

    /// <summary>C1 出境三态①：local-only 硬约束（&lt;project&gt;/.cadagent/local-only.txt）→ exit 1，
    /// 带 --confirm-egress 也必须拒绝（确认通道不得覆盖硬约束），且零读图（client.Calls==0）。</summary>
    [AvaloniaFact]
    public void Run_LocalOnly_HardBlocked_ExitOne_ZeroReads_EvenWithConfirm()
    {
        string agent = Path.Combine(_project, ".cadagent");
        Directory.CreateDirectory(agent);
        File.WriteAllText(Path.Combine(agent, "local-only.txt"), "本项目禁止数据出境\n");
        string blocksPath = Path.Combine(_project, "vision-blocks-localonly.json");
        File.WriteAllText(blocksPath, "[]");
        var client = new FakeVisionClient("{}");
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = VisionGraphicMode.Run(new[]
        {
            "--vision-graphic", "--drawing", _drawing, "--project", _project,
            "--blocks", blocksPath, "--confirm-egress",   // 即使带确认也须拒
        }, outW, errW, client, FakeProfile());

        Assert.Equal(1, code);
        Assert.Contains("出境", errW.ToString());
        Assert.Contains("local-only", errW.ToString());
        Assert.Equal(0, client.Calls);                    // 零读图调用
    }

    /// <summary>C1 出境三态②：云端 profile 首次出境（NeedsFirstCloudConsent）且无 --confirm-egress →
    /// exit 1 + 零读图；文案须回指 --confirm-egress 确认通道。</summary>
    [AvaloniaFact]
    public void Run_NeedsFirstCloudConsent_WithoutConfirm_ExitOne_ZeroReads()
    {
        // FakeProfile：CloudAllowed + 非 localhost 端点；project 下无 cloud-consent.json → 首次云端出境。
        string blocksPath = Path.Combine(_project, "vision-blocks-consent.json");
        File.WriteAllText(blocksPath, "[]");
        var client = new FakeVisionClient("{}");
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = VisionGraphicMode.Run(new[]
        {
            "--vision-graphic", "--drawing", _drawing, "--project", _project,
            "--blocks", blocksPath,                       // 无 --confirm-egress
        }, outW, errW, client, FakeProfile());

        Assert.Equal(1, code);
        Assert.Contains("--confirm-egress", errW.ToString());
        Assert.Contains("出境", errW.ToString());
        Assert.Equal(0, client.Calls);                    // 零读图调用
    }
}
