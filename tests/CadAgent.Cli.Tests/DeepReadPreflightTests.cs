using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

public class DeepReadPreflightTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deepread-pre-" + Guid.NewGuid().ToString("N"));
    private readonly Func<IEnumerable<string>> _origProcs = DeepReadPreflight.ProcessNames;
    private readonly Action<VendorProfile> _origOwnershipGuard = DeepReadPreflight.OwnershipGuard;
    private readonly Func<IEnumerable<string>> _origInstalledFontDirs = DeepReadPreflight.InstalledFontDirs;
    private readonly Func<IEnumerable<string>> _origUserDataCacheFontDirs = DeepReadPreflight.UserDataCacheFontDirs;
    private readonly Func<IEnumerable<string>> _origTangentFontRoots = DeepReadPreflight.TangentFontRoots;
    private readonly string? _origRuntime = Environment.GetEnvironmentVariable("CADAGENT_RUNTIME");
    private readonly string? _origFonts = Environment.GetEnvironmentVariable("CADAGENT_FONT_PATHS");
    private readonly string? _origSkipFont = Environment.GetEnvironmentVariable("CADAGENT_SKIP_FONT_PREFLIGHT");
    private readonly string? _origTangentRoots = Environment.GetEnvironmentVariable("CADAGENT_TANGENT_ROOTS");

    public DeepReadPreflightTests()
    {
        Directory.CreateDirectory(_dir);
        // 默认隔离本机文件系统：G5-2 新增发现源（天正 SYS / UserDataCache）默认置空，
        // 需钉住的测试显式注入临时目录。
        DeepReadPreflight.UserDataCacheFontDirs = () => Array.Empty<string>();
        DeepReadPreflight.TangentFontRoots = () => Array.Empty<string>();
        Environment.SetEnvironmentVariable("CADAGENT_TANGENT_ROOTS", null);
    }

    public void Dispose()
    {
        DeepReadPreflight.ProcessNames = _origProcs;
        DeepReadPreflight.OwnershipGuard = _origOwnershipGuard;
        DeepReadPreflight.InstalledFontDirs = _origInstalledFontDirs;
        DeepReadPreflight.UserDataCacheFontDirs = _origUserDataCacheFontDirs;
        DeepReadPreflight.TangentFontRoots = _origTangentFontRoots;
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", _origRuntime);
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", _origFonts);
        Environment.SetEnvironmentVariable("CADAGENT_SKIP_FONT_PREFLIGHT", _origSkipFont);
        Environment.SetEnvironmentVariable("CADAGENT_TANGENT_ROOTS", _origTangentRoots);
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
        // T9 复审 I-2：本用例的夹具由「进程名命中即视为外来实例」改为**归属判定**——
        // 用户会话在场 → 必须停手并如实报告（不代为关闭）。断言本身（ForeignInstanceRunning=true /
        // UserOptedOut=true）逐字保留；另加「不得静默降级」的归属明细断言。
        DeepReadPreflight.ProcessNames = () => new[] { "Acad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new CadRuntimeException(
            "检测到用户 AutoCAD 会话在场（PID=555，窗口标题=\"Drawing1.dwg - AutoCAD 2017\"）：" +
            "本工具**不代为关闭**用户会话，也不静默跳过。");
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");
        var i = DeepReadPreflight.CollectInputs(new[] { "semantic", "scan", "--no-deep" },
            DrawingWithFont("whatever.shx"), 10);
        Assert.True(i.ForeignInstanceRunning);
        Assert.True(i.UserOptedOut);
        Assert.NotNull(i.ForeignInstanceDetail);
        Assert.Contains("不代为关闭", i.ForeignInstanceDetail!);
    }

    // ---- T9 复审 I-2：深读前置不得再「有 acad 进程即降级」，必须按归属分流 ----

    [Fact]
    public void I2_NoAcadProcess_DoesNotInvokeOwnershipGuard()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "notepad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new InvalidOperationException("无本厂商进程时不得做归属判定");

        var (mustStop, reason) = DeepReadPreflight.ForeignInstanceDisposition();

        Assert.False(mustStop);
        Assert.Null(reason);
    }

    [Fact]
    public void I2_OwnResidueClearedUnderAuthorization_ContinuesDeepRead()
    {
        // 本工具残留 + 已获显式授权并清除 → 继续深读（**不得**因为「有 CAD 进程」降级）。
        int guardCalls = 0;
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => guardCalls++;

        var (mustStop, reason) = DeepReadPreflight.ForeignInstanceDisposition();

        Assert.False(mustStop);
        Assert.Null(reason);
        Assert.Equal(1, guardCalls);   // 归属判定真的被调用过（不是被进程名快路径短路掉）
    }

    [Fact]
    public void I2_OwnResidueNotAuthorized_StopsAndReportsHonestly()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new CadRuntimeException(
            "检测到本工具残留 AutoCAD 实例（PID=2852）：清除需**显式授权**（设 CADAGENT_ALLOW_KILL_OWN_INSTANCE=1）；" +
            "未授权不代为清除，也不静默跳过。");

        var (mustStop, reason) = DeepReadPreflight.ForeignInstanceDisposition();

        Assert.True(mustStop);
        Assert.NotNull(reason);
        Assert.Contains("本工具残留", reason!);
        Assert.Contains("显式授权", reason!);
    }

    [Fact]
    public void I2_UnknownInstance_PollsThenReportsHonestly()
    {
        // 另一任务派发（无窗口且未登记）→ 轮询等待至超时后如实报告（不是静默跳过）。
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new CadRuntimeException(
            "轮询等待超时（00:00:10）：仍有未登记且无可见窗口的 AutoCAD 实例（PID=777），可能是另一任务派发；" +
            "不静默跳过——请待其结束后重试。");

        var (mustStop, reason) = DeepReadPreflight.ForeignInstanceDisposition();

        Assert.True(mustStop);
        Assert.NotNull(reason);
        Assert.Contains("轮询等待超时", reason!);
        Assert.Contains("另一任务派发", reason!);
    }

    [Fact]
    public void I2_UserSession_StopsAndSaysNotClosedForUser()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new CadRuntimeException(
            "检测到用户 AutoCAD 会话在场（PID=555）：本工具**不代为关闭**用户会话，也不静默跳过。");

        var (mustStop, reason) = DeepReadPreflight.ForeignInstanceDisposition();

        Assert.True(mustStop);
        Assert.NotNull(reason);
        Assert.Contains("用户会话", reason!);
        Assert.Contains("不代为关闭", reason!);
    }

    [Fact]
    public void I2_CollectInputs_CarriesOwnershipDetailNotJustBool()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new CadRuntimeException(
            "检测到用户 AutoCAD 会话在场（PID=555）：本工具**不代为关闭**用户会话，也不静默跳过。");
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");

        var i = DeepReadPreflight.CollectInputs(new[] { "semantic", "scan" },
            DrawingWithFont("whatever.shx"), tchClassCount: 10);

        Assert.True(i.ForeignInstanceRunning);
        Assert.Contains("不代为关闭", i.ForeignInstanceDetail!);
    }

    [Fact]
    public void CollectInputs_NonAcadRuntime_IsNotAcad()
    {
        DeepReadPreflight.ProcessNames = () => Array.Empty<string>();
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "zwcad");
        var i = DeepReadPreflight.CollectInputs(Array.Empty<string>(), DrawingWithFont("whatever.shx"), 1);
        Assert.False(i.RuntimeIsAcad);
    }

    // ---- G5-2：天正 SYS 与 AutoCAD UserDataCache\Support 字体目录发现 ----

    [Fact]
    public void DiscoverTangentSysDirs_FindsProductSysDirs_PresentOnly_OrderedDeduped()
    {
        string root = Path.Combine(_dir, "Tangent");
        string tarch19 = Path.Combine(root, "TArchT20V10", "sys19x64");
        string tarch24 = Path.Combine(root, "TArchT20V10", "sys24x64");
        string telecSys = Path.Combine(root, "TElecT20V5", "sys");
        string notSys = Path.Combine(root, "TArchT20V10", "support");
        foreach (string d in new[] { tarch19, tarch24, telecSys, notSys }) Directory.CreateDirectory(d);
        Directory.CreateDirectory(Path.Combine(root, "EmptyProduct")); // 无 sys* → 不产出
        string fileRoot = Path.Combine(_dir, "file-root");
        File.WriteAllText(fileRoot, "x"); // 根是文件 → GetDirectories 抛 IOException，须安静跳过

        var dirs = DeepReadPreflight.DiscoverTangentSysDirs(new[]
        {
            root, root, Path.Combine(_dir, "no-such-root"), fileRoot, " "
        });

        Assert.Contains(dirs, d => string.Equals(d, tarch19, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(dirs, d => string.Equals(d, notSys, StringComparison.OrdinalIgnoreCase));
        // 确定性顺序：根序 → 产品名序（TArchT20V10 在 TElecT20V5 前）→ SYS 名序（sys19x64 在 sys24x64 前）。
        Assert.Equal(new[] { tarch19, tarch24, telecSys }, dirs);
        // 同根重复传入 → 大小写不敏感去重。
        Assert.Equal(dirs.Count, dirs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void DefaultTangentFontRoots_IncludesTangentRootThenEnvExtras_Deduped()
    {
        string extra = Path.Combine(_dir, "TangentExtra");
        Environment.SetEnvironmentVariable("CADAGENT_TANGENT_ROOTS", extra + ";c:\\tangent");
        var roots = DeepReadPreflight.DefaultTangentFontRoots().ToList();
        Assert.Equal(0, roots.IndexOf(@"C:\Tangent"));
        Assert.Contains(roots, r => string.Equals(r, extra, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, roots.Count(r => string.Equals(r, @"C:\Tangent", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void CheckFonts_FontInTangentSysDir_IsOk()
    {
        // 天正把 SHX 放在 <root>\<产品>\sys*（如 TElecT20V5\sys），既不在 Windows Fonts 也不在
        // AutoCAD Fonts——缺该来源会把天正图误判为缺字体并关停深读。
        string root = Path.Combine(_dir, "Tangent");
        string sys = Path.Combine(root, "TElecT20V5", "sys");
        Directory.CreateDirectory(sys);
        File.WriteAllText(Path.Combine(sys, "t20v5.shx"), "x");
        DeepReadPreflight.TangentFontRoots = () => new[] { root };
        DeepReadPreflight.InstalledFontDirs = () => Array.Empty<string>();
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", null);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("t20v5.shx"));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void CheckFonts_FontInUserDataCacheSupport_IsOk()
    {
        // AutoCAD 2014 的 UserDataCache\Support（<INSTALLDIR>\UserDataCache\Support）带随安装下发的 SHX，
        // 不在 <INSTALLDIR>\Fonts 里。
        string support = Path.Combine(_dir, "AutoCAD 2014", "UserDataCache", "Support");
        Directory.CreateDirectory(support);
        File.WriteAllText(Path.Combine(support, "udc.shx"), "x");
        DeepReadPreflight.UserDataCacheFontDirs = () => new[] { support };
        DeepReadPreflight.InstalledFontDirs = () => Array.Empty<string>();
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", null);
        var r = DeepReadPreflight.CheckFonts(DrawingWithFont("udc.shx"));
        Assert.True(r.Ok);
        Assert.Null(r.MissingHint);
    }

    [Fact]
    public void DiscoverUserDataCacheSupportDirs_FindsInstallAndRoamingSupports_PresentOnly()
    {
        string install = Path.Combine(_dir, "AutoCAD 2014");
        string installSupport = Path.Combine(install, "UserDataCache", "Support");
        string appData = Path.Combine(_dir, "Autodesk");
        string roamingSupport = Path.Combine(appData, "AutoCAD 2014", "R19.1", "chs", "Support");
        string directSupport = Path.Combine(appData, "AutoCAD 2017", "R20.0", "Support");
        foreach (string d in new[] { installSupport, roamingSupport, directSupport }) Directory.CreateDirectory(d);
        Directory.CreateDirectory(Path.Combine(install, "Fonts")); // 非 UserDataCache\Support → 不得混入

        var dirs = DeepReadPreflight.DiscoverUserDataCacheSupportDirs(
            new[] { install, Path.Combine(_dir, "no-such-install") }, appData);

        Assert.Contains(dirs, d => string.Equals(d, installSupport, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(dirs, d => string.Equals(d, roamingSupport, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(dirs, d => string.Equals(d, directSupport, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, dirs.Count);
        Assert.Equal(dirs.Count, dirs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        // 缺失/空根不抛，返回空集。
        Assert.Empty(DeepReadPreflight.DiscoverUserDataCacheSupportDirs(
            new[] { Path.Combine(_dir, "missing-install") }, Path.Combine(_dir, "missing-appdata")));
        Assert.Empty(DeepReadPreflight.DiscoverUserDataCacheSupportDirs(null, null));
    }

    /// <summary>
    /// G5-2 遗留 Minor（P0 批次 ledger `:22` ⑤）：UDC 发现用例此前只断「存在 + 去重 + 计数」，
    /// **没有顺序断言**——而 <see cref="DeepReadPreflight.DiscoverUserDataCacheSupportDirs"/> 的契约明确写
    /// 「顺序确定（产品名/版本/语言均序数排序）」，顺序漂移（字体探测命中目录变化 → 缺字体判定变化）不可见。
    /// 本用例钉住完整序列：① 安装目录按**入参顺序**产出 <c>UserDataCache\Support</c>（入参故意给成
    /// 与字典序相反的 2019 → 2014，字典序实现会红）；② 漫游根下产品名序数排序（2014 先于 2017）；
    /// ③ 每个 release 内先 <c>&lt;release&gt;\Support</c>、再按语言名**序数忽略大小写**排序的
    /// <c>&lt;release&gt;\&lt;lang&gt;\Support</c>。
    /// 大小写判别力（如实说明）：<c>&lt;release&gt;\Support</c> 是在语言目录循环**之前**单独加入的，
    /// 所以 R20.0 里 <c>Support</c> 与 <c>chs</c> 的先后**不能**判别大小写；真正钉住大小写的是 R19.1 下
    /// 故意大小写混合的 <c>chs</c> + <c>ENU</c>——<c>Ordinal</c> 会把 <c>ENU</c>（0x45）排到 <c>chs</c>（0x63）之前而转红，
    /// 只有 <c>OrdinalIgnoreCase</c> 给出 chs → ENU。夹具自带自检断言（见下），防止后续改动悄悄丢掉该判别力。
    /// </summary>
    [Fact]
    public void DiscoverUserDataCacheSupportDirs_OrderIsDeterministic_InstallsThenRoamingSorted()
    {
        string install2019 = Path.Combine(_dir, "AutoCAD 2019");
        string install2014 = Path.Combine(_dir, "AutoCAD 2014");
        string udc2019 = Path.Combine(install2019, "UserDataCache", "Support");
        string udc2014 = Path.Combine(install2014, "UserDataCache", "Support");

        string appData = Path.Combine(_dir, "Autodesk");
        string roamingChs = Path.Combine(appData, "AutoCAD 2014", "R19.1", "chs", "Support");
        string roamingEnu = Path.Combine(appData, "AutoCAD 2014", "R19.1", "ENU", "Support"); // 故意大写
        string directSupport = Path.Combine(appData, "AutoCAD 2017", "R20.0", "Support");
        string langSupport = Path.Combine(appData, "AutoCAD 2017", "R20.0", "chs", "Support");

        // 创建顺序故意与期望顺序相反（ENU 先于 chs、2017 先于 2014），确保顺序来自排序而非目录枚举序。
        foreach (string d in new[] { udc2014, udc2019, roamingEnu, roamingChs, langSupport, directSupport })
            Directory.CreateDirectory(d);

        // 夹具自检：语言目录名必须在 Ordinal 与 OrdinalIgnoreCase 下给出**不同**顺序，
        // 否则本用例的顺序断言不判别大小写（会退化成假绿）。
        Assert.NotEqual(
            new[] { roamingChs, roamingEnu }.OrderBy(p => p, StringComparer.Ordinal).ToArray(),
            new[] { roamingChs, roamingEnu }.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());

        var dirs = DeepReadPreflight.DiscoverUserDataCacheSupportDirs(
            new[] { install2019, install2014, Path.Combine(_dir, "no-such-install") }, appData);

        Assert.Equal(new[] { udc2019, udc2014, roamingChs, roamingEnu, directSupport, langSupport }, dirs);
    }

    [Fact]
    public void FontSearchDirectories_OrderDedupe_AndEnvOverrideAppendedLast()
    {
        string acadFonts = Path.Combine(_dir, "acad-fonts");
        string udcSupport = Path.Combine(_dir, "AutoCAD 2014", "UserDataCache", "Support");
        string tangentRoot = Path.Combine(_dir, "Tangent");
        string tangentSys = Path.Combine(tangentRoot, "TArchT20V10", "sys24x64");
        string envExtra = Path.Combine(_dir, "env-extra");
        foreach (string d in new[] { acadFonts, udcSupport, tangentSys, envExtra }) Directory.CreateDirectory(d);

        DeepReadPreflight.InstalledFontDirs = () => new[] { acadFonts };
        DeepReadPreflight.UserDataCacheFontDirs = () => new[] { udcSupport, acadFonts }; // 含重复项
        DeepReadPreflight.TangentFontRoots = () => new[] { tangentRoot };
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS",
            envExtra + ";" + tangentSys + ";" + acadFonts); // 与发现源重复 → 不重复追加

        var dirs = DeepReadPreflight.FontSearchDirectories(DrawingWithFont("order.shx"));
        int Index(string d) => dirs.FindIndex(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(0, Index(_dir)); // 图纸目录恒第一（DXF 建在 _dir）
        string windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrWhiteSpace(windowsFonts)) Assert.True(Index(windowsFonts) < Index(acadFonts));
        Assert.True(Index(acadFonts) < Index(udcSupport));
        Assert.True(Index(udcSupport) < Index(tangentSys));
        Assert.True(Index(tangentSys) < Index(envExtra)); // CADAGENT_FONT_PATHS 恒在末尾
        foreach (string d in new[] { acadFonts, udcSupport, tangentSys, envExtra })
            Assert.Equal(1, dirs.Count(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void CheckFonts_MissingDiscoveryRootsOrThrowingSources_StillDecidesWithoutThrowing()
    {
        Environment.SetEnvironmentVariable("CADAGENT_FONT_PATHS", null);
        DeepReadPreflight.InstalledFontDirs = () => Array.Empty<string>();
        DeepReadPreflight.UserDataCacheFontDirs = () => new[] { Path.Combine(_dir, "no-such-support") };
        DeepReadPreflight.TangentFontRoots = () => new[] { Path.Combine(_dir, "no-such-tangent") };

        // 发现根不存在 → 该来源为空，判定照常（缺失仍判缺失，不是静默放行）。
        var missingRoot = DeepReadPreflight.CheckFonts(DrawingWithFont("absent-root.shx"));
        Assert.False(missingRoot.Ok);
        Assert.Contains("absent-root.shx", missingRoot.MissingHint!);

        // 发现源抛异常（权限/非法路径）→ 该来源缺失，字体门照常判定，不得整体抛出。
        DeepReadPreflight.TangentFontRoots = () => throw new IOException("probe-tangent");
        DeepReadPreflight.UserDataCacheFontDirs = () => throw new IOException("probe-udc");
        var throwing = DeepReadPreflight.CheckFonts(DrawingWithFont("absent-throw.shx"));
        Assert.False(throwing.Ok);
        Assert.Contains("absent-throw.shx", throwing.MissingHint!);
    }
}
