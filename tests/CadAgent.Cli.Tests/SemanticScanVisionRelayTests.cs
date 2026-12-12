using CadAgent.Data.Tests;

namespace CadAgent.Cli.Tests;

/// <summary>
/// 视觉接线 T3：semantic scan --vision → 独立 View 进程 headless 入口 relay。
/// Cli 不 using Avalonia（ViewLaunch 先例）：进程拉起经 VisionScanSpawn seam 可注入
/// （测试捕获 args/返回码；生产 Process dotnet ViewDll + 重定向转发）。
/// 无 --vision → legacy 在进程扫描逐字不变（seam 置抛异常钉住不得误入 relay）。
/// </summary>
public class SemanticScanVisionRelayTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), $"visionrelay-{Guid.NewGuid():N}");
    private readonly string _drawing;

    public SemanticScanVisionRelayTests()
    {
        Directory.CreateDirectory(_project);
        _drawing = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        CommandRouter.VisionScanSpawn = null;
        Directory.Delete(_project, true);
        File.Delete(_drawing);
    }

    private (int code, string stdout, string stderr) Run(params string[] args)
    {
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_project).ToArray(), outW, errW);
        return (code, outW.ToString(), errW.ToString());
    }

    [Fact]
    public void SemanticScan_Vision_RelaySpawnSeam_ArgsForwarded()
    {
        string[]? captured = null;
        CommandRouter.VisionScanSpawn = a => { captured = a; return 0; };

        var (code, stdout, _) = Run("semantic", "scan", "--vision", "--drawing", _drawing, "--confirm-egress");

        Assert.Equal(0, code);
        Assert.NotNull(captured);
        // --vision-scan 头 + --drawing/--project/--confirm-egress 转发（顺序钉住）
        Assert.Equal(
            new[] { "--vision-scan", "--drawing", _drawing, "--project", _project, "--confirm-egress" },
            captured);
        Assert.Empty(stdout); // seam 模式不产在进程 stdout（relay 转发由生产进程路径负责）
    }

    [Fact]
    public void SemanticScan_Vision_NameForwarded()
    {
        string[]? captured = null;
        CommandRouter.VisionScanSpawn = a => { captured = a; return 0; };

        var (code, _, _) = Run("semantic", "scan", "--vision", "--drawing", _drawing, "--name", "prof1");

        Assert.Equal(0, code);
        Assert.NotNull(captured);
        Assert.Contains("--name", captured!);
        int i = Array.IndexOf(captured!, "--name");
        Assert.Equal("prof1", captured![i + 1]);
        Assert.DoesNotContain("--confirm-egress", captured!); // 未给定不转发
    }

    [Fact]
    public void SemanticScan_Vision_SeamExitCodeRelayed()
    {
        CommandRouter.VisionScanSpawn = _ => 3;
        var (code, _, _) = Run("semantic", "scan", "--vision", "--drawing", _drawing);
        Assert.Equal(3, code); // View 进程退出码透传
    }

    [Fact]
    public void SemanticScan_NoVision_LegacyInProcess()
    {
        // seam 置抛异常：无 --vision 绝不得走 relay；legacy scan stdout 契约保持
        CommandRouter.VisionScanSpawn = _ => throw new InvalidOperationException("legacy scan 不得经 relay seam");

        var (code, stdout, stderr) = Run("semantic", "scan", "--drawing", _drawing);

        Assert.Equal(0, code);
        // T7b2 起默认自动深读在非 acad 运行时打一行降级指引——本用例只钉「未走 relay」。
        Assert.Empty(SemanticScanStderr.WithoutDeepReadDegrade(stderr));
        // legacy stdout 四键（version/annotations/ambiguous/sheets）逐字契约（既有 SemanticCommandTests 钉住全文）
        Assert.Contains("\"version\"", stdout);
        Assert.Contains("\"annotations\"", stdout);
        Assert.Contains("\"ambiguous\"", stdout);
        Assert.Contains("\"sheets\"", stdout);
        Assert.DoesNotContain("\"ok\"", stdout); // 非 vision-scan JSON 形状
    }

    [Fact]
    public void SemanticScan_VisionWithSkill_UsageRefused_NoRelay()
    {
        // R9（视觉接线 T4 顺带修）：--vision 与 --skill 并存 → 用法拒绝 exit 1。
        // relay 不转发 --skill（View headless 入口无别名通道）——静默丢弃=诚实缺口，
        // 须响亮拒绝且不得进入 relay（seam 捕获必须为 null），先于一切副作用。
        string[]? captured = null;
        CommandRouter.VisionScanSpawn = a => { captured = a; return 0; };

        var (code, stdout, stderr) = Run("semantic", "scan", "--vision", "--skill", @"C:\skillpkg", "--drawing", _drawing);

        Assert.Equal(1, code);
        Assert.Null(captured); // 不得进入 relay
        Assert.Empty(stdout);
        Assert.Contains("--vision", stderr);
        Assert.Contains("--skill", stderr);
    }

    [Fact]
    public void SemanticScan_Vision_MaxTilesForwarded()
    {
        // T4 成本闸：--max-tiles 瓦片预算转发 View 进程（顺序钉住：--name 之后追加）。
        string[]? captured = null;
        CommandRouter.VisionScanSpawn = a => { captured = a; return 0; };

        var (code, _, _) = Run("semantic", "scan", "--vision", "--drawing", _drawing, "--max-tiles", "6");

        Assert.Equal(0, code);
        Assert.NotNull(captured);
        Assert.Equal(
            new[] { "--vision-scan", "--drawing", _drawing, "--project", _project, "--max-tiles", "6" },
            captured);
    }

    [Fact]
    public void BuildVisionScanArgs_QuotesValuesNotFlags()
    {
        // 与 BuildViewArgs 同口径：dll/值加引号，flag 裸追加（arg-builder 单测，不真启动进程）
        string args = CommandRouter.BuildVisionScanArgs(@"C:\bin\CadAgent.View.dll",
            new[] { "--vision-scan", "--drawing", @"C:\d\f.dxf", "--project", @"C:\proj", "--confirm-egress" });
        Assert.Equal(
            "\"C:\\bin\\CadAgent.View.dll\" --vision-scan --drawing \"C:\\d\\f.dxf\" --project \"C:\\proj\" --confirm-egress",
            args);
    }

    [Fact]
    public void SemanticScan_VisionWithBareSkill_UsageRefused_NoRelay()
    {
        // R11④：裸 --skill（末位无值）也须拒绝——GetOptionValues 取不到值，但 flag 存在
        // 本身即冲突（静默丢弃=诚实缺口，R9 同口径）；不得进入 relay，先于一切副作用。
        string[]? captured = null;
        CommandRouter.VisionScanSpawn = a => { captured = a; return 0; };
        var outW = new StringWriter(); var errW = new StringWriter();
        int code = CommandRouter.Run(
            new[] { "semantic", "scan", "--vision", "--drawing", _drawing, "--project", _project, "--skill" },
            outW, errW);

        Assert.Equal(1, code);
        Assert.Null(captured); // 不得进入 relay
        Assert.Empty(outW.ToString());
        Assert.Contains("--skill", errW.ToString());
        Assert.Contains("--vision", errW.ToString());
    }

    // ---- B9（技术债批次B）：--vision 与 --native/--explode 并存 → 用法拒绝 ----

    [Theory]
    [InlineData("--native")]
    [InlineData("--explode")]
    public void SemanticScan_VisionWithNativeOrExplode_UsageRefused_NoRelay(string conflictingFlag)
    {
        // relay 只转发视觉读图参数（View headless 入口无 COM 原生读参/桥深读通道）；
        // 静默丢弃 --native/--explode=诚实缺口。拒绝须先于 relay 与一切副作用
        //（镜像 --vision+--skill 先例）：seam 捕获必须为 null，stdout 空。
        string[]? captured = null;
        CommandRouter.VisionScanSpawn = a => { captured = a; return 0; };

        var (code, stdout, stderr) = Run(
            "semantic", "scan", "--vision", conflictingFlag, "--drawing", _drawing);

        Assert.Equal(1, code);
        Assert.Null(captured);                 // 不得进入 relay
        Assert.Empty(stdout);                  // 无任何扫描输出（先于副作用）
        Assert.Contains("用法", stderr);
        Assert.Contains("--vision", stderr);
        Assert.Contains(conflictingFlag, stderr);
    }

    [Fact]
    public void SemanticScan_NativeAlone_NotUsageRejected()
    {
        // B9 对照：无 --vision 时 --native 照常走 legacy 语义扫描（不得被并存闸误伤）。
        // 厂商解析钉为 zwcad（生产降级路径：不构造厂商运行时、不触 COM）→ exit 0 + 加性三键。
        var origSelector = CommandRouter.RuntimeSelector;
        // C-I7：保存/还原原工厂（不得硬编码 null 收尾——生产/上层可能已注入自定义工厂，
        // 硬编码 null 会把后续用例的注入静默抹掉）。
        var origFactory = CommandRouter.RuntimeFactory;
        CommandRouter.RuntimeSelector = () => "zwcad";
        CommandRouter.RuntimeFactory = null;
        try
        {
            var (code, stdout, stderr) = Run("semantic", "scan", "--native", "--drawing", _drawing);

            Assert.Equal(0, code);
            Assert.DoesNotContain("用法", stderr);
            Assert.Contains("\"nativeRead\"", stdout);
            Assert.Contains("--native 需 CADAGENT_RUNTIME=acad", stderr);
        }
        finally
        {
            CommandRouter.RuntimeSelector = origSelector;
            CommandRouter.RuntimeFactory = origFactory;
        }
    }

    [Fact]
    public void SemanticScan_Vision_SessionForwarded()
    {
        // R11⑤：--session 转发 View 进程（View 入口读 --session；不转发则 relay 链审计会话断档）。
        string[]? captured = null;
        CommandRouter.VisionScanSpawn = a => { captured = a; return 0; };

        var (code, _, _) = Run("semantic", "scan", "--vision", "--drawing", _drawing, "--session", "sess-42");

        Assert.Equal(0, code);
        Assert.NotNull(captured);
        Assert.Contains("--session", captured!);
        int i = Array.IndexOf(captured!, "--session");
        Assert.Equal("sess-42", captured![i + 1]);
    }
}
