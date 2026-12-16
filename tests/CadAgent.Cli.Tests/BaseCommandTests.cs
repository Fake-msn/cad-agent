using System.Text.RegularExpressions;
using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Tables;

namespace CadAgent.Cli.Tests;

/// <summary>
/// 合并前补测（ISTQB I3）：base 子命令 CLI 胶水零测试补强——
/// ① prepare 缺 --out 守卫 exit 1；② verify 报告 JSON 脱敏（Path.GetFileName 不落盘符）；③ derive-rules 用法守卫 exit 1。
/// 仿 ExportCommandTests 惯例：临时项目目录 + Run 追加 --project。
/// </summary>
public class BaseCommandTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), $"basecli-{Guid.NewGuid():N}");
    private readonly string _arch;

    public BaseCommandTests()
    {
        Directory.CreateDirectory(_project);
        _arch = WriteArchDwg();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_project, true);
        File.Delete(_arch);
    }

    private (int code, string stdout, string stderr) Run(params string[] args)
    {
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_project).ToArray(), outW, errW);
        return (code, outW.ToString(), errW.ToString());
    }

    /// <summary>建筑图夹具：默认层 0 + A-WALL（内置默认规则均为 gray 保留，无 glob 冲突）。</summary>
    private static string WriteArchDwg()
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        doc.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
        string p = Path.Combine(Path.GetTempPath(), $"basecli-arch-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(p)) new DwgWriter(fs, doc).Write();
        return p;
    }

    [Fact]
    public void BasePrepare_MissingOutOption_Exits1()
    {
        var (code, _, stderr) = Run("base", "prepare", _arch);
        Assert.Equal(1, code);
        Assert.Contains("缺少必需选项 --out", stderr);
    }

    [Fact]
    public void BaseVerify_ReportJson_PathBasenameSanitized_NoDriveLetters()
    {
        string host = Path.Combine(_project, "host.dwg");
        var (prepCode, _, prepErr) = Run("base", "prepare", _arch, "--out", host);
        Assert.Equal(0, prepCode);
        Assert.True(File.Exists(host));

        string report = Path.Combine(_project, "verify-report.json");
        var (code, stdout, stderr) = Run("base", "verify", host, "--arch", _arch, "--report", report);
        Assert.Equal(0, code);
        Assert.True(File.Exists(report));

        // 脱敏口径：报告/输出只落 Path.GetFileName 文件名——grep 盘符模式 [A-Za-z]: 必须零命中
        string json = File.ReadAllText(report);
        Assert.Contains("hostFile", json);
        Assert.Empty(Regex.Matches(json, "[A-Za-z]:"));
        Assert.Empty(Regex.Matches(stdout, "[A-Za-z]:"));
    }

    [Fact]
    public void BaseDeriveRules_MissingArgs_Exits1WithUsage()
    {
        var (code, _, stderr) = Run("base", "derive-rules");
        Assert.Equal(1, code);
        Assert.Contains("用法: base derive-rules", stderr);
    }

    [Fact]
    public void BaseDeriveRules_MissingOutOption_Exits1()
    {
        var (code, _, stderr) = Run("base", "derive-rules", _arch, _arch);
        Assert.Equal(1, code);
        Assert.Contains("缺少必需选项 --out", stderr);
    }
}
