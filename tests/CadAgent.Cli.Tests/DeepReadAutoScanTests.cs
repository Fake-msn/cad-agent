using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>切片#2 T7b2：scan 默认自动深读——census-zero/显式 --no-deep/显式 --native 三条路径都不得
/// 激活 COM；判定理由逐字取自 <c>DeepReadPolicy</c>（R21：优先序是唯一口径，CLI 不二次判定）；
/// <c>--auto-deep</c> 是默认等价别名（不强制任何通道）；stdout 加性三键恒在；旧键逐字不变。</summary>
public class DeepReadAutoScanTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deepread-scan-" + Guid.NewGuid().ToString("N"));
    private readonly Func<ICadRuntime?>? _origFactory = CommandRouter.RuntimeFactory;
    private readonly string? _origRuntime = Environment.GetEnvironmentVariable("CADAGENT_RUNTIME");
    private int _runtimeCreations;

    public DeepReadAutoScanTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        CommandRouter.RuntimeFactory = _origFactory;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", _origRuntime);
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

    private (int Code, string Stdout, string Stderr) Scan(params string[] extra)
    {
        var args = new List<string> { "semantic", "scan", "--drawing", PlainDxf(), "--project", _dir };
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
}
