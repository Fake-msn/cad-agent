using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>
/// G6-1① CLI `sheet export`：View 子进程 relay + 测试缝（SheetExportRunnerForTests）。
/// 覆盖：缺参/未知子命令用法守卫（不拉起 runner）、成功透传 stdout/参数（含 C5 --project 口径）、
/// 非 0 退出码透传与 stderr 转发。I7：每个用例 try/finally 复位测试缝为 null。
/// </summary>
public class SheetExportCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sheet-export-cli-").FullName;

    public void Dispose()
    {
        CommandRouter.SheetExportRunnerForTests = null;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string? ValueAfter(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>缺 --out / 缺 --drawing：用法 + 非零，且不得拉起 runner。</summary>
    [Fact]
    public void SheetExport_RequiresDrawingAndOut()
    {
        bool called = false;
        CommandRouter.SheetExportRunnerForTests = _ => { called = true; return (0, "", ""); };
        try
        {
            string dwg = Path.Combine(_dir, "a.dwg");
            foreach (var argv in new[]
            {
                new[] { "sheet", "export", "--drawing", dwg, "--project", _dir },
                new[] { "sheet", "export", "--out", Path.Combine(_dir, "out"), "--project", _dir },
            })
            {
                var sw = new StringWriter();
                var ew = new StringWriter();
                int rc = CommandRouter.Run(argv, sw, ew);
                Assert.NotEqual(0, rc);
                Assert.Contains("用法", ew.ToString());
            }
            Assert.False(called);
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>未知子命令（含缺子命令）：用法 + 非零，且不得拉起 runner；未知子命令额外给出具体提示。</summary>
    [Fact]
    public void SheetExport_UnknownSubcommand_ShowsUsage()
    {
        bool called = false;
        CommandRouter.SheetExportRunnerForTests = _ => { called = true; return (0, "", ""); };
        try
        {
            // 缺子命令（sheet --project ...）：仅用法，不误报未知子命令。
            var sw0 = new StringWriter();
            var ew0 = new StringWriter();
            int rc0 = CommandRouter.Run(new[] { "sheet", "--project", _dir }, sw0, ew0);
            Assert.NotEqual(0, rc0);
            Assert.Contains("用法", ew0.ToString());
            Assert.DoesNotContain("未知子命令", ew0.ToString());

            // 未知子命令：先报 `未知子命令: foo` 再给用法。
            var sw1 = new StringWriter();
            var ew1 = new StringWriter();
            int rc1 = CommandRouter.Run(new[] { "sheet", "foo", "--project", _dir }, sw1, ew1);
            Assert.NotEqual(0, rc1);
            Assert.Contains("未知子命令: foo", ew1.ToString());
            Assert.Contains("用法", ew1.ToString());
            Assert.False(called);
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>View 成功：exit 0、stdout 原样写回、参数按契约透传（C5：--project = agentDir 父目录全路径）。</summary>
    [Fact]
    public void SheetExport_PassesThroughViewDecision()
    {
        string dwg = Path.Combine(_dir, "图框.dwg");
        string outDir = Path.Combine(_dir, "out");
        string[]? seen = null;
        CommandRouter.SheetExportRunnerForTests = gargs =>
        {
            seen = gargs;
            return (0, "{\"sheets\":[]}", "");
        };
        try
        {
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(
                new[] { "sheet", "export", "--drawing", dwg, "--out", outDir, "--width", "1200", "--project", _dir },
                sw, ew);
            Assert.Equal(0, rc);
            Assert.Contains("\"sheets\"", sw.ToString());
            Assert.Equal("", ew.ToString());
            Assert.NotNull(seen);
            Assert.Contains("--sheet-export", seen!);
            Assert.Equal(dwg, ValueAfter(seen!, "--drawing"));
            Assert.Equal(outDir, ValueAfter(seen!, "--out"));
            Assert.Equal("1200", ValueAfter(seen!, "--width"));
            Assert.Equal(Path.GetFullPath(_dir), ValueAfter(seen!, "--project"));
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>--width 缺省不传给 View（由 View 取 DefaultWidthPx）；--width 合法性由 View 校验（M2）。</summary>
    [Fact]
    public void SheetExport_OmitsWidthWhenNotGiven()
    {
        string[]? seen = null;
        CommandRouter.SheetExportRunnerForTests = gargs =>
        {
            seen = gargs;
            return (0, "{\"sheets\":[]}", "");
        };
        try
        {
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(
                new[]
                {
                    "sheet", "export",
                    "--drawing", Path.Combine(_dir, "a.dwg"),
                    "--out", Path.Combine(_dir, "out"),
                    "--project", _dir,
                }, sw, ew);
            Assert.Equal(0, rc);
            Assert.NotNull(seen);
            Assert.DoesNotContain("--width", seen!);
            Assert.DoesNotContain("--max-pixels", seen!);
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>--max-pixels 有则原样透传给 View（合法性由 View 校验；非法值也只透传）。</summary>
    [Fact]
    public void SheetExport_PassesThroughMaxPixels()
    {
        string[]? seen = null;
        CommandRouter.SheetExportRunnerForTests = gargs =>
        {
            seen = gargs;
            return (0, "{\"sheets\":[],\"skipped\":[]}", "");
        };
        try
        {
            foreach (string value in new[] { "10000", "abc" })
            {
                var sw = new StringWriter();
                var ew = new StringWriter();
                int rc = CommandRouter.Run(
                    new[]
                    {
                        "sheet", "export",
                        "--drawing", Path.Combine(_dir, "a.dwg"),
                        "--out", Path.Combine(_dir, "out"),
                        "--project", _dir,
                        "--max-pixels", value,
                    }, sw, ew);
                Assert.Equal(0, rc);
                Assert.NotNull(seen);
                Assert.Equal(value, ValueAfter(seen!, "--max-pixels"));
            }
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>View 返回 2（有跳过，部分成功）：退出码原样透传（含 2）+ View stdout JSON 写回 CLI stdout（结构化 skipped 可见）+ runner stderr 转发。</summary>
    [Fact]
    public void SheetExport_PropagatesExit2_WithSkippedStderr()
    {
        CommandRouter.SheetExportRunnerForTests = _ =>
            (2,
             "{\"sheets\":[],\"skipped\":[{\"sheetId\":\"S1\",\"name\":\"退化\",\"reason\":\"幅面边界退化（宽 0 × 高 100 非正或非有限）\"}]}",
             "跳过幅面 S1（退化）：幅面边界退化（宽 0 × 高 100 非正或非有限）\n共跳过 1 个幅面（详见 skipped）");
        try
        {
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(
                new[]
                {
                    "sheet", "export",
                    "--drawing", Path.Combine(_dir, "a.dwg"),
                    "--out", Path.Combine(_dir, "out"),
                    "--project", _dir,
                }, sw, ew);
            Assert.Equal(2, rc);
            // structured skipped 在 CLI 边界可见：View stdout JSON 原样写回 CLI stdout。
            string cliOut = sw.ToString();
            Assert.Contains("\"skipped\":[", cliOut);
            Assert.Contains("\"sheetId\":\"S1\"", cliOut);
            Assert.Contains("幅面边界退化（宽 0 × 高 100 非正或非有限）", cliOut);
            Assert.Contains("跳过幅面 S1", ew.ToString());
            Assert.Contains("共跳过 1 个幅面", ew.ToString());
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>成功路径（exit 0）：View stderr 非空须转发到 CLI stderr（不得静默吞掉）。</summary>
    [Fact]
    public void SheetExport_ForwardsViewStderrOnSuccess()
    {
        CommandRouter.SheetExportRunnerForTests = _ =>
            (0, "{\"sheets\":[],\"skipped\":[]}", "视图提示：无幅面\n");
        try
        {
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(
                new[]
                {
                    "sheet", "export",
                    "--drawing", Path.Combine(_dir, "a.dwg"),
                    "--out", Path.Combine(_dir, "out"),
                    "--project", _dir,
                }, sw, ew);
            Assert.Equal(0, rc);
            Assert.Contains("\"sheets\"", sw.ToString());
            Assert.Contains("视图提示：无幅面", ew.ToString());
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>--width/--max-pixels 旗标存在但无值 → 向 View 传空串（由 View 报用法错误），不得静默忽略。</summary>
    [Fact]
    public void SheetExport_FlagWithoutValue_PassesEmptyStringToView()
    {
        string[]? seen = null;
        CommandRouter.SheetExportRunnerForTests = gargs =>
        {
            seen = gargs;
            return (0, "{\"sheets\":[]}", "");
        };
        try
        {
            // --width 末尾无值。
            int rc1 = CommandRouter.Run(
                new[]
                {
                    "sheet", "export",
                    "--drawing", Path.Combine(_dir, "a.dwg"),
                    "--out", Path.Combine(_dir, "out"),
                    "--project", _dir,
                    "--width",
                }, new StringWriter(), new StringWriter());
            Assert.Equal(0, rc1);
            Assert.NotNull(seen);
            Assert.Contains("--width", seen!);
            Assert.Equal("", ValueAfter(seen!, "--width"));

            // --max-pixels 显式空串。
            seen = null;
            int rc2 = CommandRouter.Run(
                new[]
                {
                    "sheet", "export",
                    "--drawing", Path.Combine(_dir, "a.dwg"),
                    "--out", Path.Combine(_dir, "out"),
                    "--project", _dir,
                    "--max-pixels", "",
                }, new StringWriter(), new StringWriter());
            Assert.Equal(0, rc2);
            Assert.NotNull(seen);
            Assert.Contains("--max-pixels", seen!);
            Assert.Equal("", ValueAfter(seen!, "--max-pixels"));

            // --max-pixels 末尾无值。
            seen = null;
            int rc3 = CommandRouter.Run(
                new[]
                {
                    "sheet", "export",
                    "--drawing", Path.Combine(_dir, "a.dwg"),
                    "--out", Path.Combine(_dir, "out"),
                    "--project", _dir,
                    "--max-pixels",
                }, new StringWriter(), new StringWriter());
            Assert.Equal(0, rc3);
            Assert.NotNull(seen);
            Assert.Contains("--max-pixels", seen!);
            Assert.Equal("", ValueAfter(seen!, "--max-pixels"));
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }

    /// <summary>View 启动失败消息：单前缀（null 分支裸因由不再叠加前缀）；空白 Message 兜底类型名（不悬空 `: `）。</summary>
    [Fact]
    public void SheetExportStartFailureMessage_SinglePrefixAndTypeNameFallback()
    {
        Assert.Equal(
            "View 进程启动失败: Process.Start 返回 null",
            CommandRouter.FormatSheetStartFailure(new InvalidOperationException("Process.Start 返回 null")));
        Assert.Equal(
            "View 进程启动失败: InvalidOperationException",
            CommandRouter.FormatSheetStartFailure(new InvalidOperationException("   ")));
        Assert.Equal(
            "View 进程启动失败: InvalidOperationException",
            CommandRouter.FormatSheetStartFailure(new InvalidOperationException("")));
    }

    /// <summary>View 非 0：透传退出码 + stderr 转发（不向 stdout 写半成品）。</summary>
    [Fact]
    public void SheetExport_PropagatesNonZeroFromView()
    {
        CommandRouter.SheetExportRunnerForTests = _ => (1, "", "boom");
        try
        {
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(
                new[]
                {
                    "sheet", "export",
                    "--drawing", Path.Combine(_dir, "a.dwg"),
                    "--out", Path.Combine(_dir, "out"),
                    "--project", _dir,
                }, sw, ew);
            Assert.Equal(1, rc);
            Assert.Contains("boom", ew.ToString());
            Assert.Equal("", sw.ToString());
        }
        finally { CommandRouter.SheetExportRunnerForTests = null; }
    }
}
