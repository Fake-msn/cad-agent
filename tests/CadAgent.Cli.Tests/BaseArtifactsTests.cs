using System.Text.Json;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>
/// base artifacts：底图化真机复测工件齐性只读自检。
/// 每个 host-* 前缀须齐 5 件：.dwg、.prepare.json、.stdout.log（非空）、
/// .orig-before.sha256、.orig-after.sha256（单行 `<64位hex> *<路径>`）。
/// mode=ref 记 N/A；prepare.json 无法解析/缺 mode/未知 mode 记为问题（不按 N/A 放行）。
/// 默认只报告（exit 0）；--strict 时任一不合规 exit 1；--json 结构化输出（不落绝对路径）。
/// </summary>
public class BaseArtifactsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "base-artifacts-" + Guid.NewGuid().ToString("N"));

    private const string GoodSha =
        "1596b4c1da62304238f8fd30550cec91e696d97f8b162cf46067a6eef2ee595d *D:/x/原图.dwg";

    public BaseArtifactsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void WriteHost(string prefix, bool dwg = true, bool prepare = true, bool log = true, bool logEmpty = false,
        bool before = true, bool after = true, string? beforeContent = null, string? afterContent = null,
        string mode = "bind", string? prepareContent = null)
    {
        if (dwg) File.WriteAllBytes(Path.Combine(_dir, prefix + ".dwg"), new byte[] { 1, 2, 3 });
        if (prepare) File.WriteAllText(Path.Combine(_dir, prefix + ".prepare.json"), prepareContent ?? "{\"mode\":\"" + mode + "\"}");
        if (log) File.WriteAllText(Path.Combine(_dir, prefix + ".stdout.log"), logEmpty ? "" : "exit=0\n");
        if (before) File.WriteAllText(Path.Combine(_dir, prefix + ".orig-before.sha256"), beforeContent ?? GoodSha + "\n");
        if (after) File.WriteAllText(Path.Combine(_dir, prefix + ".orig-after.sha256"), afterContent ?? GoodSha + "\n");
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    [Fact]
    public void Artifacts_MissingDirectory_ExitsOneWithMessage()
    {
        var (code, _, err) = Run("base", "artifacts", Path.Combine(_dir, "nope"));
        Assert.Equal(1, code);
        Assert.Contains("不存在", err);
    }

    [Fact]
    public void Artifacts_NoHostFiles_ExitsZeroWithMessage()
    {
        var (code, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Equal(0, code);
        Assert.Contains("无 host-*", stdout);
    }

    [Fact]
    public void Artifacts_CompliantHost_ReportsOkAndStrictPasses()
    {
        WriteHost("host-a");
        var (code, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Equal(0, code);
        Assert.Contains("host-a", stdout);
        Assert.Contains("OK", stdout);
        Assert.Equal(0, Run("base", "artifacts", _dir, "--strict").Code);
    }

    [Fact]
    public void Artifacts_MissingAfterArtifact_ReportsProblemAndStrictExitsOne()
    {
        WriteHost("host-b", after: false);
        var (code, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Equal(0, code);                                   // 默认只报告
        Assert.Contains("host-b", stdout);
        Assert.Contains("orig-after.sha256", stdout);
        Assert.Equal(1, Run("base", "artifacts", _dir, "--strict").Code);
    }

    [Fact]
    public void Artifacts_MalformedBeforeArtifact_ReportsFormatProblem()
    {
        // v2 真实坏格式：行首多一个反斜杠、路径为双反斜杠
        WriteHost("host-c", beforeContent:
            "\\1596b4c1da62304238f8fd30550cec91e696d97f8b162cf46067a6eef2ee595d *D:\\\\x\\\\原图.dwg\n");
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("host-c", stdout);
        Assert.Contains("格式异常", stdout);
        Assert.Contains("orig-before.sha256", stdout);
    }

    [Fact]
    public void Artifacts_EmptyStdoutLog_ReportsEmptyProblem()
    {
        WriteHost("host-d", logEmpty: true);
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("host-d", stdout);
        Assert.Contains("stdout.log", stdout);
        Assert.Contains("空", stdout);
    }

    [Fact]
    public void Artifacts_Json_ListsHostsWithOkAndProblems()
    {
        WriteHost("host-ok");
        WriteHost("host-bad", after: false);
        var (code, stdout, _) = Run("base", "artifacts", _dir, "--json");
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        var hosts = doc.RootElement.GetProperty("hosts");
        Assert.Equal(2, hosts.GetArrayLength());
        var ok = hosts.EnumerateArray().Single(h => h.GetProperty("name").GetString() == "host-ok");
        Assert.True(ok.GetProperty("ok").GetBoolean());
        var bad = hosts.EnumerateArray().Single(h => h.GetProperty("name").GetString() == "host-bad");
        Assert.False(bad.GetProperty("ok").GetBoolean());
        Assert.Contains("orig-after.sha256", bad.GetProperty("problems").EnumerateArray().First().GetString()!);
    }

    // 引用式对拍产物（mode=ref）不是真机复测，不做工件齐性检查、不计不合规。
    [Fact]
    public void Artifacts_RefModeHost_IsNotApplicableAndStrictPasses()
    {
        WriteHost("host-ref", mode: "ref", log: false, before: false, after: false);
        var (code, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Equal(0, code);
        Assert.Contains("host-ref", stdout);
        Assert.Contains("N/A", stdout);
        Assert.Contains("不合规 0", stdout);
        Assert.Equal(0, Run("base", "artifacts", _dir, "--strict").Code);
    }

    // 真机复测（mode=bind）缺 stdout.log 只记提示（v1 无此习惯）；存在但为空仍算问题（另例覆盖）。
    [Fact]
    public void Artifacts_BindHostMissingLog_IsOkWithNote()
    {
        WriteHost("host-old", log: false);
        var (code, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Equal(0, code);
        Assert.Contains("host-old", stdout);
        Assert.Contains("OK", stdout);
        Assert.Contains("提示", stdout);
        Assert.Contains(".stdout.log", stdout);
        Assert.Contains("不合规 0", stdout);
        Assert.Equal(0, Run("base", "artifacts", _dir, "--strict").Code);
    }

    // prepare.json 无法解析不得按 N/A 放行：记问题、--strict exit 1。
    [Fact]
    public void Artifacts_CorruptPrepareJson_ReportsProblemNotNa()
    {
        WriteHost("host-e", prepareContent: "{not json");
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("host-e", stdout);
        Assert.Contains("无法解析或缺 mode", stdout);
        Assert.DoesNotContain("N/A", stdout);
        Assert.Equal(1, Run("base", "artifacts", _dir, "--strict").Code);
    }

    [Fact]
    public void Artifacts_MissingMode_ReportsProblem()
    {
        WriteHost("host-e2", prepareContent: "{}");
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("无法解析或缺 mode", stdout);
        Assert.Equal(1, Run("base", "artifacts", _dir, "--strict").Code);
    }

    [Fact]
    public void Artifacts_UnknownMode_ReportsProblem()
    {
        WriteHost("host-e3", mode: "weird");
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("未知 mode: weird", stdout);
        Assert.DoesNotContain("N/A", stdout);
        Assert.Equal(1, Run("base", "artifacts", _dir, "--strict").Code);
    }

    [Fact]
    public void Artifacts_MissingPrepareJson_ReportsProblemAndStrictExitsOne()
    {
        WriteHost("host-f0", prepare: false);
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("缺 .prepare.json", stdout);
        Assert.Equal(1, Run("base", "artifacts", _dir, "--strict").Code);
    }

    [Fact]
    public void Artifacts_BindHostMissingDwgAndBefore_ReportBothProblems()
    {
        WriteHost("host-f", dwg: false, before: false);
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("缺 .dwg", stdout);
        Assert.Contains("缺 .orig-before.sha256", stdout);
    }

    // 哈希工件边界：64 位 hex + " *" 但路径为空 → 格式异常（不是合法 sha256sum 行）。
    [Fact]
    public void Artifacts_ShaArtifactEmptyPath_ReportsFormatProblem()
    {
        WriteHost("host-g0", beforeContent: new string('a', 64) + " *\n");
        var (_, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Contains("格式异常", stdout);
        Assert.Contains("orig-before.sha256", stdout);
    }

    // mode 大小写：BIND 仍按 bind 检查，且文本状态显示 OK 而不是 N/A。
    [Fact]
    public void Artifacts_ModeCaseInsensitive_BindIsCheckedAndLabeledOk()
    {
        WriteHost("host-g", mode: "BIND");
        var (code, stdout, _) = Run("base", "artifacts", _dir);
        Assert.Equal(0, code);
        Assert.Contains("OK", stdout);
        Assert.DoesNotContain("N/A", stdout);
        Assert.Equal(0, Run("base", "artifacts", _dir, "--strict").Code);
    }

    // --json 不落绝对路径：dir 只给目录名。
    [Fact]
    public void Artifacts_Json_DoesNotLeakAbsoluteDir()
    {
        WriteHost("host-h");
        var (_, stdout, _) = Run("base", "artifacts", _dir, "--json");
        Assert.DoesNotContain(_dir, stdout);
        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal(Path.GetFileName(_dir), doc.RootElement.GetProperty("dir").GetString());
    }
}
