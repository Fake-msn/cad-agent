using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Llm;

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
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();   // 临时库删除前清连接池（隔离收口）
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
        // 隔离收口：--out 指向本类 GUID 临时目录（原缺省落测试进程 CWD 的 outputs/ 不清理），随 Dispose 一并删除。
        string outMd = Path.Combine(_dir, "no-provider.md");
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd);
        Assert.Equal(0, code);
        Assert.Contains("no-provider", stdout);
    }

    [Fact]
    public void Describe_CloudProfileWithoutEgressConfirm_DegradesWithEgressReason()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        // 写入一个 CloudAllowed 的活动 profile（无 key 也能判定出境闸）
        WriteProfile(name: "cloud", endpoint: "https://api.example.com/v1", policy: DataPolicy.CloudAllowed);
        // 隔离收口：--out 指向本类 GUID 临时目录（原缺省落测试进程 CWD 的 outputs/ 不清理），随 Dispose 一并删除。
        string outMd = Path.Combine(_dir, "egress-not-confirmed.md");
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd);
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
        using var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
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
        using var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "building-floors-confirmed");
    }

    /// <summary>major①（spec §10）：building.json 损坏→审计 building-facts-failed + 视为未录入，不崩不猜。
    /// 变异心算：删 LoadBuildingRecord 的 catch→异常穿到 describe 外层 catch（exit 1、无输出）——
    /// 本例 exit 0 / stderr 逐字 / 权威层数披露三处必红；catch 静默吞掉（不记审计不报错）——
    /// stderr 与 building-facts-failed 断言必红。</summary>
    [Fact]
    public void Describe_CorruptBuildingJson_TreatedAsUnrecordedWithBuildingFactsFailedAudit()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        Run("building", "confirm-floors", "--floors", "3");           // 先有合法录入，再损坏
        string bpath = Path.Combine(_dir, ".cadagent", "building.json");
        File.WriteAllText(bpath, "{\"Above\":3,");                    // 截断 JSON（损坏夹具）
        string outMd = Path.Combine(_dir, "corrupt-building.md");

        var (code, _, err) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--no-llm");

        Assert.Equal(0, code);                                        // 不崩：按未录入降级继续描述
        Assert.Contains("building.json 损坏", err);                    // 如实报错（静默吞掉即红）
        Assert.Contains("按未录入处理", err);
        string md = File.ReadAllText(outMd);
        Assert.Contains("权威层数：未提供", md);                       // 行为等同未录入：无权威层数、绝不猜
        using (var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db")))
            Assert.Contains(audit.ReadAll(), r => r.Entry.Kind == "building-facts-failed"
                && r.Entry.Target.EndsWith("building.json", StringComparison.Ordinal));   // 钉损坏分支（非 describe 外层）

        // 视为未录入的另一半口径：可重新录入——损坏文件不挡 confirm-floors，重写后权威层数恢复披露
        var (reCode, _, _) = Run("building", "confirm-floors", "--floors", "2");
        Assert.Equal(0, reCode);
        Assert.Contains("\"Above\":2", File.ReadAllText(bpath));
        string outMd2 = Path.Combine(_dir, "building-recovered.md");
        var (code2, _, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd2, "--no-llm");
        Assert.Equal(0, code2);
        Assert.Contains("地上 2", File.ReadAllText(outMd2));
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

    /// <summary>假 ILlmClient：LlmClientFactory seam 真注入；回复须过事实校验器（只引 building:floors、无数字）。</summary>
    private sealed class FakeDescribeClient : ILlmClient
    {
        public int Calls;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ChatResponse("- 各层平面以事实为准 [fact:building:floors]", new TokenUsage(10, 5), "m"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "m" });
    }

    [Fact]
    public void Describe_LocalOnlyProfileLocalhost_UsesLlmViaFactory()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        WriteProfile(name: "local", endpoint: "http://localhost:11434/v1", policy: DataPolicy.LocalOnly);
        StoreKey("local", "sk-local-key");
        var fake = new FakeDescribeClient();
        CommandRouter.LlmClientFactory = (p, k) => fake;
        string outMd = Path.Combine(_dir, "llm-local.md");
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd);

        Assert.Equal(0, code);
        Assert.Contains("mode=llm", stdout);
        Assert.Equal(1, fake.Calls);                                 // 假 client 真被调用（注入生效）
        Assert.Contains("LLM 改写", File.ReadAllText(outMd));
    }

    [Fact]
    public void Describe_LocalOnlyProfileCloudEndpoint_DegradesToFacts()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        WriteProfile(name: "local", endpoint: "https://api.example.com/v1", policy: DataPolicy.LocalOnly);
        StoreKey("local", "sk-local-key");                           // 有 key 也必须被 LocalOnly 硬约束挡住
        var fake = new FakeDescribeClient();
        CommandRouter.LlmClientFactory = (p, k) => fake;
        string outMd = Path.Combine(_dir, "facts-local.md");
        var (code, stdout, stderr) = Run("building", "describe", "--drawing", _dwg, "--out", outMd);

        Assert.Equal(0, code);
        Assert.Contains("mode=facts", stdout);
        Assert.Contains("egress-blocked", stdout);                   // EgressPolicy BlockedLocalOnly 专门语义
        Assert.Equal(0, fake.Calls);                                 // 不得发送
        Assert.Contains("数据出境被本地约束阻止", stderr);
    }

    [Fact]
    public void Describe_CloudProfileWithConfirmEgress_UsesLlmViaFactory()
    {
        Run("semantic", "scan", "--drawing", _dwg);
        WriteProfile(name: "cloud", endpoint: "https://api.example.com/v1", policy: DataPolicy.CloudAllowed);
        StoreKey("cloud", "sk-cloud-key");
        var fake = new FakeDescribeClient();
        CommandRouter.LlmClientFactory = (p, k) => fake;
        string outMd = Path.Combine(_dir, "llm-cloud.md");
        var (code, stdout, _) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--confirm-egress");

        Assert.Equal(0, code);
        Assert.Contains("mode=llm", stdout);
        Assert.Equal(1, fake.Calls);
        Assert.Contains("LLM 改写", File.ReadAllText(outMd));
        // 既有调用方语义：flag 即确认通道 → cloud-consent.json 持久化 + egress-consent 留痕
        using var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db"));
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "egress-consent");
    }

    [Fact]
    public void Describe_LocalOnlyFile_BlockedEvenWithConfirmEgress()
    {
        // R1 回归锁：local-only.txt 硬约束覆盖一切——即使 --confirm-egress 也不得发送。
        Run("semantic", "scan", "--drawing", _dwg);
        WriteProfile(name: "cloud", endpoint: "https://api.example.com/v1", policy: DataPolicy.CloudAllowed);
        StoreKey("cloud", "sk-cloud-key");
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "local-only.txt"), "图纸数据禁止出境");
        var fake = new FakeDescribeClient();
        CommandRouter.LlmClientFactory = (p, k) => fake;
        string outMd = Path.Combine(_dir, "blocked.md");
        var (code, stdout, stderr) = Run("building", "describe", "--drawing", _dwg, "--out", outMd, "--confirm-egress");

        Assert.Equal(0, code);
        Assert.Contains("mode=facts", stdout);
        Assert.Contains("egress-blocked", stdout);
        Assert.Equal(0, fake.Calls);                                 // 一票否决，client 不得被触达
        Assert.Contains("数据出境被本地约束阻止", stderr);
        Assert.Contains("纯事实", File.ReadAllText(outMd));
    }

    private void StoreKey(string name, string key) =>
        new DpapiKeyProtector(Path.Combine(_dir, ".cadagent", "keys")).Store(name, key);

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
