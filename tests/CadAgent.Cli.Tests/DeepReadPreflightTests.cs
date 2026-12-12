using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

public class DeepReadPreflightTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deepread-pre-" + Guid.NewGuid().ToString("N"));
    private readonly Func<IEnumerable<string>> _origProcs = DeepReadPreflight.ProcessNames;
    private readonly Func<IEnumerable<string>> _origInstalledFontDirs = DeepReadPreflight.InstalledFontDirs;
    private readonly string? _origRuntime = Environment.GetEnvironmentVariable("CADAGENT_RUNTIME");
    private readonly string? _origFonts = Environment.GetEnvironmentVariable("CADAGENT_FONT_PATHS");
    private readonly string? _origSkipFont = Environment.GetEnvironmentVariable("CADAGENT_SKIP_FONT_PREFLIGHT");

    public DeepReadPreflightTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        DeepReadPreflight.ProcessNames = _origProcs;
        DeepReadPreflight.InstalledFontDirs = _origInstalledFontDirs;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", _origRuntime);
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", _origFonts);
        Environment.SetEnvironmentVariable("CADAGENT_SKIP_FONT_PREFLIGHT", _origSkipFont);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void WriteDrawing(string path, string shxName)
    {
        var doc = new ACadSharp.CadDocument();
        var style = new ACadSharp.Tables.TextStyle("T") { Filename = shxName };
        doc.TextStyles.Add(style);
        using var fs = File.Create(path);
        new ACadSharp.IO.DxfWriter(fs, doc, false).Write();
    }

    private DrawingSession DrawingWithFont(string shxName)
    {
        string path = Path.Combine(_dir, "font-" + Guid.NewGuid().ToString("N") + ".dxf");
        WriteDrawing(path, shxName);
        return DrawingSession.Load(path);
    }

    [Fact]
    public void CheckFonts_MissingShx_ReportsHint()
    {
        string fonts = Path.Combine(_dir, "fonts");
        Directory.CreateDirectory(fonts);
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", fonts);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("definitely-missing.shx"));
        Assert.False(r.Ok);
        Assert.Contains("definitely-missing.shx", r.MissingHint);
        // I3：提示须带可执行的补救口径（不是「用 --no-deep 绕过」——那是关闭整个深读）。
        Assert.Contains("（可将 SHX 所在目录加入 CADAGENT_FONT_PATHS）", r.MissingHint);
    }

    [Fact]
    public void CheckFonts_PresentInExtraPath_IsOk()
    {
        string fonts = Path.Combine(_dir, "fonts");
        Directory.CreateDirectory(fonts);
        File.WriteAllText(Path.Combine(fonts, "present.shx"), "x");
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", fonts);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("present.shx"));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void CheckFonts_RootedNameAbsent_FallsBackToBasenameInSearchDirs()
    {
        // I1：图纸引用作者机绝对路径（该路径在本机不存在）——不得短路判缺失，
        // 应退回按文件名在各搜索目录里找。
        string fonts = Path.Combine(_dir, "fonts");
        Directory.CreateDirectory(fonts);
        File.WriteAllText(Path.Combine(fonts, "absent.shx"), "x");
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", fonts);
        string rooted = Path.Combine(_dir, "nope", "absent.shx"); // _dir/nope 不存在
        Assert.False(File.Exists(rooted));
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont(rooted));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void CheckFonts_RelativeDrawingPath_StillSearchesDrawingDir()
    {
        // I2：相对源路径载入时图纸目录曾是 ""——图纸旁 SHX 一律误判缺失。
        File.WriteAllText(Path.Combine(_dir, "near.shx"), "x");
        WriteDrawing(Path.Combine(_dir, "rel.dxf"), "near.shx");
        File.WriteAllText(Path.Combine(_dir, "rel.dwg"), "not-a-real-dwg"); // 只要求并存，不载入
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", null);
        DeepReadPreflight.InstalledFontDirs = () => Array.Empty<string>(); // 只剩图纸目录 / Windows Fonts

        string origCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(_dir);
            var drawing = DrawingSession.Load("rel.dxf"); // 相对路径
            var r = DeepReadPreflight.CheckFonts(drawing);
            Assert.True(r.Ok);
            Assert.Null(r.MissingHint);
        }
        finally
        {
            Directory.SetCurrentDirectory(origCwd);
        }
    }

    [Fact]
    public void CheckFonts_PresentInInstalledAcadFonts_IsOk()
    {
        // I3：真实 SHX 住在 AutoCAD 安装目录的 Fonts 下（注册表 AcadLocation\Fonts），
        // 而非 %WINDIR%\Fonts——三源搜索会把绝大多数真图误判为缺字体。
        string installed = Path.Combine(_dir, "acad-fonts");
        Directory.CreateDirectory(installed);
        File.WriteAllText(Path.Combine(installed, "installed.shx"), "x");
        DeepReadPreflight.InstalledFontDirs = () => new[] { installed };
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", null);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("installed.shx"));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void CheckFonts_ExtensionLessStyleName_FindsShxOnDisk()
    {
        // 真机验收诊断（2026-12-12）：AutoCAD 样式字体名**不带扩展名**（TXT/SIMPLEX/GBENOR…），
        // 磁盘文件是 TXT.shx 等——只试原样必误判缺失（deepRead.reason=font-missing 假阳性）。
        string fonts = Path.Combine(_dir, "fonts");
        Directory.CreateDirectory(fonts);
        File.WriteAllText(Path.Combine(fonts, "TXT.shx"), "x");
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", fonts);
        DeepReadPreflight.InstalledFontDirs = () => Array.Empty<string>();
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("TXT"));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void CheckFonts_ExtensionLessName_InInstalledAcadFonts_IsOk()
    {
        // INSTALLDIR seam 注入：安装目录 Fonts 含 SIMPLEX.shx，样式名 SIMPLEX（无扩展名，
        // 按扩展名变体补 .shx 命中）→ Ok。真机上 SIMPLEX.shx 不存在（只有 SIMPLEX8），
        // 该图属于「仍缺失需人工决定」的情形，这里只钉住命中路径本身。
        string installed = Path.Combine(_dir, "acad-fonts");
        Directory.CreateDirectory(installed);
        File.WriteAllText(Path.Combine(installed, "SIMPLEX.shx"), "x");
        DeepReadPreflight.InstalledFontDirs = () => new[] { installed };
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", null);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("SIMPLEX"));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void CheckFonts_SkipPreflightOverride_OkButHintKept()
    {
        // 人工「忽略」开关（协议 §1）：CADAGENT_SKIP_FONT_PREFLIGHT=1 = 记录在案的「忽略」
        // 决定——门放行（Ok=true），缺失清单仍随 MissingHint 披露（决定被披露，绝不静默）。
        Environment.SetEnvironmentVariable("CADAGENT_SKIP_FONT_PREFLIGHT", "1");
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", null);
        DeepReadPreflight.InstalledFontDirs = () => Array.Empty<string>();
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("genuinely-absent.shx"));
        Assert.True(r.Ok);
        Assert.NotNull(r.MissingHint);
        Assert.Contains("genuinely-absent.shx", r.MissingHint!);
        // 开关语义：未设时同名照常判缺失（开关不是永真放行）。
        Environment.SetEnvironmentVariable("CADAGENT_SKIP_FONT_PREFLIGHT", null);
        var strict = DeepReadPreflight.CheckFonts(DrawingWithFont("genuinely-absent.shx"));
        Assert.False(strict.Ok);
        Assert.Contains("genuinely-absent.shx", strict.MissingHint!);
    }

    [Fact]
    public void CollectInputs_MapsRuntimeCensusOptOutAndForeign()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "notepad" };
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        var i = DeepReadPreflight.CollectInputs(new[] { "semantic", "scan" },
            DrawingWithFont("whatever.shx"), tchClassCount: 3257);
        Assert.True(i.RuntimeIsAcad);
        Assert.Equal(3257, i.TchClassCount);
        Assert.False(i.UserOptedOut);
        Assert.False(i.ForeignInstanceRunning);
    }

    [Fact]
    public void CollectInputs_ForeignAcadDetected_AndOptOutFlag()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "Acad" };
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        var i = DeepReadPreflight.CollectInputs(new[] { "semantic", "scan", "--no-deep" },
            DrawingWithFont("whatever.shx"), 10);
        Assert.True(i.ForeignInstanceRunning);
        Assert.True(i.UserOptedOut);
    }

    [Fact]
    public void CollectInputs_NonAcadRuntime_IsNotAcad()
    {
        DeepReadPreflight.ProcessNames = () => Array.Empty<string>();
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");
        var i = DeepReadPreflight.CollectInputs(Array.Empty<string>(), DrawingWithFont("whatever.shx"), 1);
        Assert.False(i.RuntimeIsAcad);
    }
}
