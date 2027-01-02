using System.Diagnostics;
using System.Runtime.CompilerServices;
using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 复审第二轮**结构性守卫**：装配级模块初始化器把 <see cref="AcadRuntime.CreateComInstance"/>
/// 的**默认值**换成 **fail-loud 桩**——忘记注入即让用例**变红**，绝不真的拉起 AutoCAD。
/// <para>
/// 根因（结构性、非个体失误）：<c>AcadRuntime.CreateComInstance</c> 默认是
/// <c>Activator.CreateInstance</c>，而多个测试类并不注入它——任何新增的、能走到
/// <c>EnsureApp()</c> 的调用都会**真的启动 AutoCAD**（上一轮曾因此意外拉起两个真实实例）。
/// 靠「写用例时记得注入」是纪律约束，不是结构约束；本初始化器把它变成结构约束。
/// </para>
/// <para>
/// <b>T9 复审第三轮 Important-2：守卫覆盖面补齐两条真机路径。</b> 上一轮只换了
/// <c>CreateComInstance</c>，但还有两条**同样会真拉起 AutoCAD** 的路径没有覆盖：
/// ① <c>AcadProbe</c> 里的 <c>Activator.CreateInstance(type)</c>（**正是此前事故中拉起实例的路径**，
/// 只要读到 <see cref="AcadProbe.Available"/> 就会走到）；② <c>AcadRuntime.ProcessLauncher</c>
/// 默认 <c>Process.Start(acad.exe /p …)</c>（<c>EnsureAppTArch</c> 路径）。这两条此前只靠
/// <c>Category!=RequiresAutoCAD</c> filter 排除——那是**纪律而非结构**。现同时换成 fail-loud 默认。
/// </para>
/// <para>
/// <b>真机类必须显式声明意图</b>：需要真实 COM 激活 / 真实进程启动 / 真实探针求值的类
/// （全部带 <c>[Trait("Category","RequiresAutoCAD")]</c>）在构造函数里显式调用对应的
/// <c>AllowReal*</c>，并在 <c>Dispose</c> 里用对应的 <c>Restore*</c> 还原——声明是显式的、
/// 可审计的，且**不会**泄漏给后续单测（还原回 fail-loud）。
/// </para>
/// <para>
/// 本守卫**不弱化任何既有断言**：它只改变「未注入时的默认行为」，
/// 注入过的用例（<c>AcadRuntime.CreateComInstance = ...</c> / <c>ProcessLauncher = ...</c>）
/// 行为逐字不变。
/// </para>
/// </summary>
internal static class TestComActivationGuard
{
    private static readonly Func<Type, object?> FailLoud = _ => throw new InvalidOperationException(
        "【结构性守卫】CadAgent.Adapters.Acad.Tests 默认禁止真实 COM 激活：" +
        "本用例未注入 AcadRuntime.CreateComInstance（默认已被装配级模块初始化器换成 fail-loud 桩，" +
        "以免忘记注入时真的拉起 AutoCAD）。" +
        "若这是普通单测，请注入假 app（零 COM）；" +
        "若这确实需要真机 AutoCAD，该类必须带 [Trait(\"Category\",\"RequiresAutoCAD\")] " +
        "并在构造函数里显式调用 TestComActivationGuard.AllowRealComActivation()。");

    private static readonly Func<string, Process?> LaunchFailLoud = _ => throw new InvalidOperationException(
        "【结构性守卫】CadAgent.Adapters.Acad.Tests 默认禁止真实启动 CAD 进程：" +
        "本用例未注入 AcadRuntime.ProcessLauncher（默认已被装配级模块初始化器换成 fail-loud 桩，" +
        "以免忘记注入时真的 Process.Start(acad.exe /p …)）。" +
        "若这是普通单测，请注入假 Process（零进程）；" +
        "若这确实需要真机启动，该类必须带 [Trait(\"Category\",\"RequiresAutoCAD\")] " +
        "并在构造函数里显式调用 TestComActivationGuard.AllowRealProcessLaunch()。");

    private static readonly Func<Type, object?> ProbeFailLoud = _ => throw new InvalidOperationException(
        "【结构性守卫】CadAgent.Adapters.Acad.Tests 默认禁止求值真机探针：" +
        "AcadProbe 的 COM 激活缝默认已被装配级模块初始化器换成 fail-loud 桩" +
        "（读到 AcadProbe.Available / SkipReason 即会求值，旧实现直接 Activator.CreateInstance 拉起 AutoCAD）。" +
        "若这是普通单测，请只读 AcadProbe.Evaluations（计数器不触发求值）；" +
        "若这确实需要真机探针，该类必须带 [Trait(\"Category\",\"RequiresAutoCAD\")] " +
        "并在构造函数里显式调用 TestComActivationGuard.AllowRealProbeActivation()。");

    /// <summary>装配级模块初始化器：任何测试代码执行前先安装三条 fail-loud 默认 + 关闭启动期弹框看门狗。</summary>
    [ModuleInitializer]
    internal static void InstallFailLoudDefault()
    {
        AcadRuntime.CreateComInstance = FailLoud;
        AcadRuntime.ProcessLauncher = LaunchFailLoud;
        AcadProbe.CreateComInstance = ProbeFailLoud;
        // ISTQB 复审 Minor-1：启动期弹框看门狗默认关闭——单测假 app/假进程下 PID 常不可得，
        // 若开启则按 acad 进程名匹配，可能命中开发者机上真实 acad 的白名单弹框（如保存确认）。
        // 测试需验证启动期接线时显式 AllowStartupDialogWatchdog() 并在 Dispose 还原。
        AcadRuntime.StartupDialogWatchdogEnabled = false;
    }

    /// <summary>测试显式启用启动期弹框看门狗（用毕 RestoreStartupDialogWatchdogDefault 还原）。</summary>
    internal static void AllowStartupDialogWatchdog() => AcadRuntime.StartupDialogWatchdogEnabled = true;

    /// <summary>还原启动期弹框看门狗默认（关闭）。</summary>
    internal static void RestoreStartupDialogWatchdogDefault() => AcadRuntime.StartupDialogWatchdogEnabled = false;

    /// <summary>
    /// 真机类**显式**声明「本类需要真实 COM 激活」。返回的委托可直接赋给
    /// <see cref="AcadRuntime.CreateComInstance"/>；<see cref="RestoreFailLoudDefault"/> 负责还原。
    /// </summary>
    internal static Func<Type, object?> AllowRealComActivation() => AcadRuntime.DefaultCreateComInstance;

    /// <summary>还原 COM 激活 fail-loud 默认（真机类 <c>Dispose</c> 里调用，防止泄漏给后续单测）。</summary>
    internal static void RestoreFailLoudDefault() => AcadRuntime.CreateComInstance = FailLoud;

    /// <summary>
    /// 真机类**显式**声明「本类需要真实启动 CAD 进程（<c>acad.exe /p …</c>）」。
    /// 返回 <see cref="AcadRuntime.DefaultProcessLauncher"/>（生产默认实现，逐字不变）。
    /// </summary>
    internal static Func<string, Process?> AllowRealProcessLaunch() => AcadRuntime.DefaultProcessLauncher;

    /// <summary>还原进程启动 fail-loud 默认。</summary>
    internal static void RestoreProcessLaunchFailLoudDefault() => AcadRuntime.ProcessLauncher = LaunchFailLoud;

    /// <summary>
    /// 探针真实激活委托的**只读取用**（**不赋值、不调用、不激活任何 CAD**）——
    /// 供「身份断言优先」的安全探针比对 <c>Delegate.Method</c>。
    /// </summary>
    internal static Func<Type, object?> RealProbeActivationDelegate() => AcadProbe.DefaultCreateComInstance;

    /// <summary>真机类**显式**声明「本类会求值 <see cref="AcadProbe"/>（=可能 COM 激活 AutoCAD）」。</summary>
    internal static void AllowRealProbeActivation() => AcadProbe.CreateComInstance = AcadProbe.DefaultCreateComInstance;

    /// <summary>还原探针激活 fail-loud 默认。</summary>
    internal static void RestoreProbeFailLoudDefault() => AcadProbe.CreateComInstance = ProbeFailLoud;
}
