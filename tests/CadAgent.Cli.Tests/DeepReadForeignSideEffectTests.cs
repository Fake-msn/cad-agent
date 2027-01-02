using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

/// <summary>
/// T9 复审第二轮 N-7：<c>ForeignInstanceRunning()</c> 的语义已由「纯只读探测」变为
/// 「可能经守卫清除本工具残留」——方法名与 <c>CommandRouter</c> 审计字段 <c>foreignInstance</c>
/// 都未体现这一副作用。审计必须补「是否调用了归属守卫 / 是否发生了清除」。
/// <para>全程只读 + 缝注入：**不启动、不附着、不关闭、不杀死任何进程**。</para>
/// </summary>
public class DeepReadForeignSideEffectTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deepread-n7-" + Guid.NewGuid().ToString("N"));
    private readonly Func<IEnumerable<string>> _origProcs = DeepReadPreflight.ProcessNames;
    private readonly Action<VendorProfile> _origOwnershipGuard = DeepReadPreflight.OwnershipGuard;
    private readonly Func<IEnumerable<string>> _origInstalledFontDirs = DeepReadPreflight.InstalledFontDirs;
    private readonly Func<IEnumerable<string>> _origUserDataCacheFontDirs = DeepReadPreflight.UserDataCacheFontDirs;
    private readonly Func<IEnumerable<string>> _origTangentFontRoots = DeepReadPreflight.TangentFontRoots;
    private readonly string? _origRuntime = Environment.GetEnvironmentVariable("CADAGENT_RUNTIME");
    private readonly string? _origFonts = Environment.GetEnvironmentVariable("CADAGENT_FONT_PATHS");
    private readonly string? _origSkipFont = Environment.GetEnvironmentVariable("CADAGENT_SKIP_FONT_PREFLIGHT");
    private readonly string? _origTangentRoots = Environment.GetEnvironmentVariable("CADAGENT_TANGENT_ROOTS");

    public DeepReadForeignSideEffectTests()
    {
        Directory.CreateDirectory(_dir);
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

    private DrawingSession DrawingWithFont(string shxName)
    {
        string path = Path.Combine(_dir, "font-" + Guid.NewGuid().ToString("N") + ".dxf");
        var doc = new ACadSharp.CadDocument();
        doc.TextStyles.Add(new ACadSharp.Tables.TextStyle("T") { Filename = shxName });
        using var fs = File.Create(path);
        new ACadSharp.IO.DxfWriter(fs, doc, false).Write();
        return DrawingSession.Load(path);
    }

    [Fact]
    public void N7_NoAcadProcess_GuardNotInvoked_AndNoClear()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "notepad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new InvalidOperationException("无本厂商进程时不得做归属判定");

        var d = DeepReadPreflight.ForeignInstanceDispositionDetail();

        Assert.False(d.MustStop);
        Assert.Null(d.Reason);
        Assert.False(d.GuardInvoked);   // 副作用披露：守卫根本没被调用（纯只读快路径）
        Assert.Equal(0, d.Cleared);
    }

    [Fact]
    public void N7_GuardInvoked_IsDisclosed_EvenWhenNothingCleared()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => { };

        var d = DeepReadPreflight.ForeignInstanceDispositionDetail();

        Assert.False(d.MustStop);
        Assert.True(d.GuardInvoked);    // 「调用了归属守卫」这一事实必须可审计
        Assert.Equal(0, d.Cleared);
    }

    [Fact]
    public void N7_GuardThrows_StillDisclosesGuardInvocation()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => throw new CadRuntimeException(
            "检测到用户 AutoCAD 会话在场（PID=555）：本工具**不代为关闭**用户会话，也不静默跳过。");

        var d = DeepReadPreflight.ForeignInstanceDispositionDetail();

        Assert.True(d.MustStop);
        Assert.True(d.GuardInvoked);
        Assert.Contains("不代为关闭", d.Reason!);
    }

    [Fact]
    public void N7_CollectInputs_CarriesSideEffectFields()
    {
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => { };
        Environment.SetEnvironmentVariable("CADAGENT_RUNTIME", "acad");

        var i = DeepReadPreflight.CollectInputs(new[] { "semantic", "scan" },
            DrawingWithFont("whatever.shx"), tchClassCount: 10);

        Assert.False(i.ForeignInstanceRunning);
        Assert.True(i.ForeignGuardInvoked);      // 审计字段：是否调用了归属守卫
        Assert.Equal(0, i.ForeignInstancesCleared);   // 审计字段：是否发生了清除
    }

    [Fact]
    public void N7_LegacyTupleOverload_StillReturnsTwoFields()
    {
        // 既有调用方/测试依赖二元组口径——不得破坏。
        DeepReadPreflight.ProcessNames = () => new[] { "acad" };
        DeepReadPreflight.OwnershipGuard = _ => { };

        var (mustStop, reason) = DeepReadPreflight.ForeignInstanceDisposition();

        Assert.False(mustStop);
        Assert.Null(reason);
    }

    [Fact]
    public void N7_ClearedInstanceCount_IsPubliclyReadable()
    {
        // 只读观测计数必须对 CLI 程序集可读（否则审计字段无从填充）。
        Assert.True(VendorGuard.ClearedInstanceCount >= 0);
    }
}
