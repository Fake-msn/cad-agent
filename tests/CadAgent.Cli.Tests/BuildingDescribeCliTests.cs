using CadAgent.Core;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>切片#6 T6：building describe 三态降级与退出码；confirm-floors 人工权威层数。
/// R4 落实：exit-2 用空事实直测（BuildingDescribeFromFacts 缝）；纯 DXF 夹具（R3 实测
/// Sheets.Count=1 "S0(单幅面)"、TEXT 不进 SheetRecord.Name）走 confirm-storey 产生 floor:3，
/// 并新增「空 overlay → exit 0 + 待确认归属 S0 披露」诚实输出用例。</summary>
public class BuildingDescribeCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "building-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _dwg;
    private readonly Func<ProviderProfile, string, ILlmClient>? _origFactory = CommandRouter.LlmClientFactory;

    public BuildingDescribeCliTests()
    {
        Directory.CreateDirectory(_dir);
        _dwg = Path.Combine(_dir, "plan.dxf");
        File.WriteAllText(_dwg, "0\nSECTION\n2\nENTITIES\n0\nTEXT\n8\n0\n10\n0\n20\n0\n40\n250\n1\n三层平面图\n0\nENDSEC\n0\nEOF\n");
    }

    public void Dispose()
    {
        CommandRouter.LlmClientFactory = _origFactory;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    [Fact]
    public void Describe_NoLlmFlag_FactsModeAndWritesMarkdown()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        // R3 夹具口径：TEXT "三层平面图" 不进 SheetRecord.Name——楼层事实经人工确认产生（floor:3 断言前提）。
        Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S0", "--floor", "3");
        string outMd = Path.Combine(_dir, "desc.md");
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--no-llm");

        Assert.Equal(0, code);
        Assert.True(File.Exists(outMd));
        string md = File.ReadAllText(outMd);
        Assert.Contains("纯事实", md);
        Assert.Contains("floor:3", md);
        Assert.Contains("building:floors", md);
        Assert.Contains("mode=facts", stdout);
    }

    [Fact]
    public void Describe_NoProviderConfigured_DegradesWithNoProvider()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg);
        Assert.Equal(0, code);
        Assert.Contains("no-provider", stdout);
    }

    [Fact]
    public void Describe_CloudProfileWithoutEgressConfirm_DegradesWithEgressReason()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        // 写入一个 CloudAllowed 的活动 profile（无 key 也能判定出境闸）
        WriteProfile(name: "cloud", endpoint: "https://api.example.com/v1", policy: DataPolicy.CloudAllowed);
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg);
        Assert.Equal(0, code);
        Assert.Contains("egress-not-confirmed", stdout);
    }

    [Fact]
    public void Describe_EmptyOverlay_ExitsZeroAndDisclosesUnassignedS0()
    {
        // R4：纯 DXF + 空 overlay → Assemble 产 UnassignedSheets=[S0(单幅面)] → 事实非空 →
        // exit 0 且如实披露「待确认归属」/S0（诚实输出，不硬凑 exit 2）。
        string outMd = Path.Combine(_dir, "empty.md");
        var (code, _, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--no-llm");
        Assert.Equal(0, code);
        string md = File.ReadAllText(outMd);
        Assert.Contains("待确认归属", md);
        Assert.Contains("S0", md);
    }

    [Fact]
    public void Describe_NoFacts_ExitsTwoWithGuidance()
    {
        // R4：exit-2 路径用空事实直测（构造全空 BuildingFacts 直测路由分支——纯 DXF 夹具不可达该分支）。
        var facts = new BuildingFacts(
            Array.Empty<FloorFact>(), Array.Empty<SheetFact>(), Array.Empty<RoomFact>(),
            new Reconciliation(null, null, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>()),
            Array.Empty<FloorEvidence>(), false);
        var so = new StringWriter(); var se = new StringWriter();
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        using var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        int code = CommandRouter.BuildingDescribeFromFacts(new[] { "--no-llm" }, facts, _dwg, _dir,
            "sess", audit, new OperatorIdentity("tester", Role.Draw), so, se);
        Assert.Equal(2, code);
        Assert.Contains("semantic scan", se.ToString());
    }

    [Fact]
    public void Describe_CorruptOverlay_ExitsOneWithIntakeRejected()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "semantic.json"), "{ broken");
        var (code, _, _) = Run("building", "describe", "--drawing", _dwg, "--no-llm");
        Assert.Equal(1, code);
        var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "intake-rejected");
    }

    [Fact]
    public void ConfirmFloors_WritesBuildingJsonAndAudit()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        var (code, _, _) = Run("building", "confirm-floors", "--floors", "3", "--below", "1");
        Assert.Equal(0, code);

        string path = Path.Combine(_dir, ".cadagent", "building.json");
        Assert.True(File.Exists(path));
        Assert.Contains("\"Above\":3", File.ReadAllText(path));
        var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "building-floors-confirmed");
    }

    [Fact]
    public void Describe_WithAuthoritativeFloors_DisclosesMissing()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S0", "--floor", "3"); // 实图覆盖 3 层
        Run("building", "confirm-floors", "--floors", "3");           // 权威地上 3 层
        string outMd = Path.Combine(_dir, "recon.md");
        var (code, _, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--no-llm");
        Assert.Equal(0, code);
        string md = File.ReadAllText(outMd);
        Assert.Contains("权威层数", md);
        Assert.Contains("缺失", md);
        Assert.Contains("1,2", md);                                   // 1、2 层平面缺失
    }

    private void WriteProfile(string name, string endpoint, DataPolicy policy)
    {
        // 夹具按真实 store 落盘格式（brief Step 4 授权）：文件名 llm-profiles.json（CommandRouter.Llm.cs
        // 既有模式）、DTO 字段名 camelCase（LlmConfigStore JsonOpts：activeProfileName/name/…）。
        string configPath = Path.Combine(_dir, ".cadagent", "llm-profiles.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        File.WriteAllText(configPath,
            "{\"activeProfileName\":\"" + name + "\",\"profiles\":[{\"name\":\"" + name + "\",\"endpoint\":\"" + endpoint +
            "\",\"model\":\"m\",\"visionCapable\":false,\"dataPolicy\":\"" + policy +
            "\",\"limits\":{\"timeoutSeconds\":60}}]}");
    }
}
