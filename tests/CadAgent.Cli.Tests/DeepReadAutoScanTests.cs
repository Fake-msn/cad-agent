using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Cli;
using CadAgent.Data.Tests;   // DxfFixture（CreateTempTchDxf 合成 census 夹具）

namespace CadAgent.Cli.Tests;

/// <summary>切片#2 T7b2：scan 默认自动深读——census-zero/显式 --no-deep/显式 --native 三条路径都不得
/// 激活 COM；判定理由逐字取自 <c>DeepReadPolicy</c>（R21：优先序是唯一口径，CLI 不二次判定）；
/// <c>--auto-deep</c> 是默认等价别名（不强制任何通道）；stdout 加性三键恒在；旧键逐字不变。
/// PR#44 合并前修复波 F1：census>0 的降级/产物披露面（census-failed fail-closed R17、
/// runtime-not-acad 披露、产物块真跑 + room-candidates/obstacles-collected 审计、R14
/// arcWallsExcluded stdout 披露）在此以 fake seams（ProcessNames/RuntimeFactory/桥 DLL 环境变量）钉住，
/// 全程零 COM。census 事实用 <see cref="DxfFixture.CreateTempTchDxf"/> 通知通道（合成 TCH_WALL）——
/// 注意 semantic scan 走裸 <c>DrawingSession.Load</c>（不读 sidecar），DXF 通知 census 是唯一通路。</summary>
public class DeepReadAutoScanTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deepread-scan-" + Guid.NewGuid().ToString("N"));
    private readonly Func<ICadRuntime?>? _origFactory = CommandRouter.RuntimeFactory;
    private readonly string? _origRuntime = Environment.GetEnvironmentVariable("CADAGENT_RUNTIME");
    private readonly string? _origBridge = Environment.GetEnvironmentVariable("CADAGENT_BRIDGE_DLL");
    private readonly Func<IEnumerable<string>> _origProcs = DeepReadPreflight.ProcessNames;
    private readonly List<string> _tempFiles = new();
    private int _runtimeCreations;

    public DeepReadAutoScanTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        CommandRouter.RuntimeFactory = _origFactory;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", _origRuntime);
        Environment.SetEnvironmentVariable("CADAGENT_BRIDGE_DLL", _origBridge);
        DeepReadPreflight.ProcessNames = _origProcs;
        foreach (var f in _tempFiles) { try { File.Delete(f); } catch { } }
        try { Directory.Delete(_dir, true); } catch { }
    }

    private ICadRuntime? MustNotCreateRuntime()
    {
        _runtimeCreations++;
        throw new InvalidOperationException("降级路径不得构造运行时");
    }

    private string PlainDxf()
    {
        string p = Path.Combine(_dir, "plain.dxf");
        File.WriteAllText(p, "0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n");
        return p;              // 无天正类 → census 0
    }

    /// <summary>合成天正 DXF（R11 夹具）：TCH_WALL 经 DxfReader 通知通道进 census（计数 1）。</summary>
    private string TchDxf()
    {
        string p = DxfFixture.CreateTempTchDxf();   // withClass=true（默认）
        _tempFiles.Add(p);
        return p;
    }

    private string AuditPath => Path.Combine(_dir, ".cadagent", "audit.db");

    /// <summary>钉住外来实例探测（不读真实进程表——本机若恰有 AutoCAD 在跑不得让用例抖动）。</summary>
    private void PinNoForeignInstance() => DeepReadPreflight.ProcessNames = () => Array.Empty<string>();

    /// <summary>钉住桥不可用：CADAGENT_BRIDGE_DLL 指向不存在路径 → ProbeBridgeDll=dll-missing（纯只读）。</summary>
    private void PinBridgeUnavailable() =>
        Environment.SetEnvironmentVariable("CADAGENT_BRIDGE_DLL", Path.Combine(_dir, "no-such-bridge.dll"));

    private (int Code, string Stdout, string Stderr) Scan(params string[] extra)
    {
        var args = new List<string> { "semantic", "scan", "--drawing", PlainDxf(), "--project", _dir };
        args.AddRange(extra);
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private (int Code, string Stdout, string Stderr) TchScan(params string[] extra)
    {
        var args = new List<string> { "semantic", "scan", "--drawing", TchDxf(), "--project", _dir };
        args.AddRange(extra);
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private static JsonElement Json(string stdout) => JsonDocument.Parse(stdout).RootElement;

    [Fact]
    public void Scan_CensusZero_SkipsDeepReadWithoutTouchingRuntime()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");

        var (code, stdout, _) = Scan();

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("census-zero", deep.GetProperty("reason").GetString());
        Assert.False(deep.GetProperty("degraded").GetBoolean());
        Assert.Equal(0, Json(stdout).GetProperty("roomCandidates").GetInt32());
        Assert.Equal(0, Json(stdout).GetProperty("obstacles").GetInt32());
    }

    [Fact]
    public void Scan_NoDeepFlag_ReportsOptedOutAndKeepsLegacyKeys()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");

        var (code, stdout, _) = Scan("--no-deep");

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var root = Json(stdout);
        Assert.Equal("opted-out", root.GetProperty("deepRead").GetProperty("reason").GetString());
        foreach (var legacy in new[] { "version", "annotations", "ambiguous", "sheets" })
            Assert.True(root.TryGetProperty(legacy, out _), $"旧键缺失: {legacy}");
    }

    [Fact]
    public void Scan_CensusZeroBeatsRuntimeNotAcad_NoDegradeNoStderr()
    {
        // R21：`DeepReadPolicy` 的优先序是唯一口径（census-zero 先于 runtime-not-acad），
        // 故 zwcad 下 census-0 夹具同样判为 census-zero——「无需深读」的正常结论，
        // 不算降级、不打降级指引行（stderr 为空）。runtime-not-acad 的理由与指引文本
        // 由 tests/CadAgent.Data.Tests/DeepReadPolicyTests.Decide_RuntimeNotAcad_SkipsWithEnvGuidance 覆盖。
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");

        var (code, stdout, stderr) = Scan();

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("census-zero", deep.GetProperty("reason").GetString());
        Assert.False(deep.GetProperty("degraded").GetBoolean());
        Assert.Empty(stderr);
    }

    [Fact]
    public void Scan_AutoDeepFlag_IsNoOpAliasOfDefault()
    {
        // 计划 §9：--auto-deep 是默认行为（自动深读）的可读性别名——不得强制任何通道。
        // census-0 夹具下与无旗标同判：census-zero、非降级、不构造运行时、stderr 为空。
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");

        var (code, stdout, stderr) = Scan("--auto-deep");

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("census-zero", deep.GetProperty("reason").GetString());
        Assert.False(deep.GetProperty("degraded").GetBoolean());
        Assert.Equal(0, deep.GetProperty("native").GetInt32());
        Assert.Equal(0, deep.GetProperty("explode").GetInt32());
        Assert.Empty(stderr);
    }

    [Fact]
    public void Scan_ExplicitNativeFlag_ReportsExplicitFlagAndKeepsOldCounter()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");

        var (code, stdout, _) = Scan("--native");

        Assert.Equal(0, code);
        var root = Json(stdout);
        Assert.Equal("explicit-flag", root.GetProperty("deepRead").GetProperty("reason").GetString());
        Assert.Equal(0, root.GetProperty("nativeRead").GetInt32());
        Assert.Equal(0, root.GetProperty("roomCandidates").GetInt32());
    }

    [Fact]
    public void Scan_NoDeep_StillEmitsAdditiveKeysWithZeroCounts()
    {
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        var (_, stdout, _) = Scan("--no-deep");
        var root = Json(stdout);
        Assert.True(root.TryGetProperty("roomCandidates", out var rc));
        Assert.True(root.TryGetProperty("obstacles", out var ob));
        Assert.True(root.TryGetProperty("deepRead", out var dr));
        Assert.Equal(0, rc.GetInt32());
        Assert.Equal(0, ob.GetInt32());
        Assert.Equal(0, dr.GetProperty("native").GetInt32());
        Assert.Equal(0, dr.GetProperty("explode").GetInt32());
    }

    // ---- F1（PR#44 合并前修复波）：census>0 降级/产物披露面（此前零覆盖） ----

    [Fact]
    public void Scan_CensusPresent_PreflightProbeThrows_FailClosedCensusFailed()
    {
        // R17 fail-closed：前置采集任何异常 ≠ census-zero（后者是「无需深读」的确定事实，
        // 失败只是「不知道」）→ census-failed：exit 0 + degraded=true + stderr 降级行 +
        // deep-read-degraded{reason:"census-failed",error} 审计；两通道都不跑（工厂不触达）。
        // 注（实现口径）：失败闭锁路径不记 deep-read-attempted——采集失败=无判定事实，
        // 可审计的只有降级条目；attempted 条目由有判定的路径（下两例）覆盖。
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        DeepReadPreflight.ProcessNames = () => throw new IOException("probe-x");
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;

        var (code, stdout, stderr) = TchScan();

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("census-failed", deep.GetProperty("reason").GetString());
        Assert.True(deep.GetProperty("degraded").GetBoolean());
        Assert.Equal(0, deep.GetProperty("native").GetInt32());
        Assert.Equal(0, deep.GetProperty("explode").GetInt32());
        Assert.Equal(0, Json(stdout).GetProperty("nativeRead").GetInt32());
        Assert.Equal(0, Json(stdout).GetProperty("explodeRead").GetInt32());
        Assert.Contains("自动深读降级", stderr);
        Assert.Contains("census-failed", stderr);
        using var audit = new SqliteAuditStore(AuditPath);
        var rows = audit.ReadAll();
        Assert.DoesNotContain(rows, r => r.Entry.Kind == "deep-read-attempted");
        var degraded = Assert.Single(rows, r => r.Entry.Kind == "deep-read-degraded");
        Assert.Contains("\"reason\":\"census-failed\"", degraded.Entry.ParamsJson);
        Assert.Contains("probe-x", degraded.Entry.ParamsJson);
    }

    [Fact]
    public void Scan_CensusPresent_RuntimeZwcad_DegradedWithAttemptedAndDisclosure()
    {
        // R21：census>0 但运行时是 zwcad → runtime-not-acad：exit 0 + degraded=true +
        // attempted（含判定事实）与 degraded（reason 指引）两条审计 + stderr 降级行；
        // 运行时绝不构造。
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");
        PinNoForeignInstance();
        CommandRouter.RuntimeFactory = MustNotCreateRuntime;

        var (code, stdout, stderr) = TchScan();

        Assert.Equal(0, code);
        Assert.Equal(0, _runtimeCreations);
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal("runtime-not-acad", deep.GetProperty("reason").GetString());
        Assert.True(deep.GetProperty("degraded").GetBoolean());
        Assert.Equal(0, deep.GetProperty("native").GetInt32());
        Assert.Equal(0, deep.GetProperty("explode").GetInt32());
        Assert.Contains("自动深读降级", stderr);
        using var audit = new SqliteAuditStore(AuditPath);
        var rows = audit.ReadAll();
        var attempted = Assert.Single(rows, r => r.Entry.Kind == "deep-read-attempted");
        Assert.Contains("\"skipReason\":\"runtime-not-acad\"", attempted.Entry.ParamsJson);
        Assert.Contains("\"tchClasses\":1", attempted.Entry.ParamsJson);
        var degraded = Assert.Single(rows, r => r.Entry.Kind == "deep-read-degraded");
        Assert.Contains("\"reason\":\"runtime-not-acad\"", degraded.Entry.ParamsJson);
    }

    [Fact]
    public void Scan_CensusPresent_BridgeUnavailable_ProductBlockRuns_NoArcWalls()
    {
        // F1c 产物块真跑（部分降级）：census>0 + acad + 桥不可用 → RunNative=true/RunExplode=
        // false（skipReason=bridge-unavailable）→ COM 读参走 fake（恰一次构造），候选/障碍
        // 收敛块执行 → room-candidates（walls=1）与 obstacles-collected 审计 + stdout 三键；
        // 直墙（IsArc 缺失）→ arcWallsExcluded=0、无弧墙 stderr 行。
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        PinNoForeignInstance();
        PinBridgeUnavailable();
        var rt = new NativeParamsRuntime(isArc: false);
        CommandRouter.RuntimeFactory = () => { _runtimeCreations++; return rt; };

        var (code, stdout, stderr) = TchScan();

        Assert.Equal(0, code);
        Assert.Equal(1, _runtimeCreations);
        var root = Json(stdout);
        Assert.True(root.TryGetProperty("roomCandidates", out _));
        Assert.True(root.TryGetProperty("obstacles", out _));
        var deep = root.GetProperty("deepRead");
        Assert.Equal("bridge-unavailable", deep.GetProperty("reason").GetString());
        Assert.True(deep.GetProperty("degraded").GetBoolean());   // explode 通道被跳过=部分降级
        Assert.Equal(1, deep.GetProperty("native").GetInt32());
        Assert.Equal(0, deep.GetProperty("arcWallsExcluded").GetInt32());   // F2 键恒在
        Assert.DoesNotContain("弧墙", stderr);
        Assert.Equal(1, root.GetProperty("nativeRead").GetInt32());
        Assert.Equal(0, root.GetProperty("explodeRead").GetInt32());
        Assert.Equal(0, root.GetProperty("roomCandidates").GetInt32());     // 无房名锚点
        using var audit = new SqliteAuditStore(AuditPath);
        var rows = audit.ReadAll();
        var room = Assert.Single(rows, r => r.Entry.Kind == "room-candidates");
        Assert.Contains("\"walls\":1", room.Entry.ParamsJson);
        Assert.Contains("\"arcWallsExcluded\":0", room.Entry.ParamsJson);
        Assert.Contains(rows.Select(r => r.Entry.Kind), k => k == "obstacles-collected");
    }

    [Fact]
    public void Scan_CensusPresent_ArcWallNative_ExcludedCountDisclosed()
    {
        // F2/R14：唯一墙是弧墙（原生参数 IsArc=1）→ WallGeometryBuilder 透传 IsArc、
        // RoomReconstructor 弧墙剔除 → deepRead.arcWallsExcluded==1 + guidance 追加弧墙提示
        // + stderr 一行「环缺失可能由弧墙引起…」——不得静默吞掉（ExtractRings 契约）。
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        PinNoForeignInstance();
        PinBridgeUnavailable();
        var rt = new NativeParamsRuntime(isArc: true);
        CommandRouter.RuntimeFactory = () => { _runtimeCreations++; return rt; };

        var (code, stdout, stderr) = TchScan();

        Assert.Equal(0, code);
        Assert.Equal(1, _runtimeCreations);
        var deep = Json(stdout).GetProperty("deepRead");
        Assert.Equal(1, deep.GetProperty("arcWallsExcluded").GetInt32());
        Assert.Contains("弧墙", stderr);
        Assert.Contains("环缺失可能由弧墙引起（arcWallsExcluded=1），房间候选可能偏少", stderr);
        Assert.Contains("环缺失可能由弧墙引起", deep.GetProperty("guidance").GetString());
        using var audit = new SqliteAuditStore(AuditPath);
        var room = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "room-candidates");
        Assert.Contains("\"arcWallsExcluded\":1", room.Entry.ParamsJson);
    }

    [Fact]
    public void Scan_ExplicitNative_ProductBlockNotRun_NoRoomAudit()
    {
        // 对照：显式 --native（无自动深读）→ 产物块不执行：无 room-candidates 审计、
        // roomCandidates=0、deepRead.arcWallsExcluded 键仍在（=0）、reason=explicit-flag。
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        PinNoForeignInstance();
        PinBridgeUnavailable();
        var rt = new NativeParamsRuntime(isArc: false);
        CommandRouter.RuntimeFactory = () => { _runtimeCreations++; return rt; };

        var (code, stdout, _) = TchScan("--native");

        Assert.Equal(0, code);
        Assert.Equal(1, _runtimeCreations);
        var root = Json(stdout);
        Assert.Equal("explicit-flag", root.GetProperty("deepRead").GetProperty("reason").GetString());
        Assert.Equal(0, root.GetProperty("deepRead").GetProperty("arcWallsExcluded").GetInt32());
        Assert.Equal(0, root.GetProperty("roomCandidates").GetInt32());
        Assert.Equal(1, root.GetProperty("nativeRead").GetInt32());
        using var audit = new SqliteAuditStore(AuditPath);
        Assert.DoesNotContain(audit.ReadAll(), r => r.Entry.Kind == "room-candidates");
        Assert.DoesNotContain(audit.ReadAll(), r => r.Entry.Kind == "obstacles-collected");
    }

    /// <summary>F1c fake 运行时（非 COM）：ReadNativeParams 返回预置单条 TDbWall 参数
    /// （6 分量 bbox 生产者口径；isArc 经 Params["IsArc"]="1" 透传）；写入/会话成员一律
    /// 响亮拒绝（降级面不得触达），GetInfo/Dispose 除外。</summary>
    private sealed class NativeParamsRuntime : ICadRuntime
    {
        private readonly NativeEntityParam _parm;
        public NativeParamsRuntime(bool isArc)
        {
            _parm = new NativeEntityParam(
                "2A5", "TDbWall", SemanticClass.Wall,
                isArc
                    ? new Dictionary<string, string> { ["IsArc"] = "1" }
                    : new Dictionary<string, string>(),
                new double[] { 0, 0, 0, 6000, 240, 0 },
                DateTimeOffset.UtcNow, ReadOk: true);
        }
        public RuntimeInfo GetInfo() => new("Fake", "1", true);
        public void Open(string path) => throw new NotImplementedException("fake 运行时不得 Open");
        public void SaveAs(string path) => throw new NotImplementedException("fake 运行时不得 SaveAs");
        public void Close(bool save) => throw new NotImplementedException("fake 运行时不得 Close");
        public void Restart() => throw new NotImplementedException("fake 运行时不得 Restart");
        public void AddLine(double x1, double y1, double x2, double y2, string? layer = null) => throw new NotImplementedException();
        public void AddText(double x, double y, string text, double height, string? layer = null) => throw new NotImplementedException();
        public void AddCircle(double x, double y, double radius, string? layer = null) => throw new NotImplementedException();
        public void AddInsert(string blockName, double x, double y, double scale = 1, double rotation = 0, string? layer = null) => throw new NotImplementedException();
        public void EnsureBlock(string blockName, IReadOnlyList<BlockPrimitive> primitives) => throw new NotImplementedException();
        public int EntityCount() => throw new NotImplementedException();
        public void Dispose() { }
        public IReadOnlyList<NativeEntityParam> ReadNativeParams(string? drawingPath = null) => new[] { _parm };
    }
}
