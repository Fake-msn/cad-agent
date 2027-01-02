using System.Runtime.CompilerServices;
using CadAgent.Adapters.Zwcad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// <b>T9 复审第四轮 New-4</b>：ZWCAD 侧**装配级 COM 激活 fail-loud 结构性守卫**。
/// <para>
/// 缺口：Acad 侧已有 <c>TestComActivationGuard</c>（<c>[ModuleInitializer]</c> 把
/// <c>AcadRuntime.CreateComInstance</c> / <c>ProcessLauncher</c> / <c>AcadProbe.CreateComInstance</c>
/// 的默认值换成 fail-loud 桩），而 ZWCAD 侧**只有</b>
/// <see cref="TestInstanceRegistryGuard"/>（登记目录重定向），**没有** COM 激活 fail-loud 初始化器
/// ——<c>ZwcadRuntime.CreateComInstance</c> 仍默认真实 <c>Activator.CreateInstance</c>。
/// 于是「忘记注入即真的拉起 ZWCAD」在 ZWCAD 侧仍是**结构可能**，只靠
/// <c>Category!=RequiresZwcad</c> filter 这条**纪律**挡住。
/// </para>
/// <para>
/// 本初始化器把它变成**结构约束**：任何未显式 opt-in 的类读到默认缝都只会**变红**，
/// 绝不真的激活 ZWCAD。真机类（全部带 <c>[Trait("Category","RequiresZwcad")]</c>）
/// 在构造函数里显式调用 <see cref="AllowRealComActivation"/>，在 <c>Dispose</c> 里用
/// <see cref="RestoreFailLoudDefault"/> 还原——声明是显式的、可审计的，且不会泄漏给后续单测。
/// </para>
/// <para>
/// 本守卫**不弱化任何既有断言**：只改变「未注入时的默认行为」，注入过的用例行为逐字不变。
/// </para>
/// </summary>
internal static class TestComActivationGuard
{
    private static readonly Func<Type, object?> FailLoud = _ => throw new InvalidOperationException(
        "【结构性守卫】CadAgent.Adapters.Zwcad.Tests 默认禁止真实 COM 激活：" +
        "本用例未注入 ZwcadRuntime.CreateComInstance（默认已被装配级模块初始化器换成 fail-loud 桩，" +
        "以免忘记注入时真的拉起 ZWCAD）。" +
        "若这是普通单测，请注入假 app（零 COM）；" +
        "若这确实需要真机 ZWCAD，该类必须带 [Trait(\"Category\",\"RequiresZwcad\")] " +
        "并在构造函数里显式调用 TestComActivationGuard.AllowRealComActivation()。");

    /// <summary>装配级模块初始化器：任何测试代码执行前先安装 fail-loud 默认。</summary>
    [ModuleInitializer]
    internal static void InstallFailLoudDefault()
    {
        ZwcadRuntime.CreateComInstance = FailLoud;
    }

    /// <summary>
    /// 真机类**显式**声明「本类需要真实 COM 激活」。返回的委托可直接赋给
    /// <see cref="ZwcadRuntime.CreateComInstance"/>；<see cref="RestoreFailLoudDefault"/> 负责还原。
    /// </summary>
    internal static Func<Type, object?> AllowRealComActivation() => ZwcadRuntime.DefaultCreateComInstance;

    /// <summary>还原 fail-loud 默认（真机类 <c>Dispose</c> 里调用，防止泄漏给后续单测）。</summary>
    internal static void RestoreFailLoudDefault() => ZwcadRuntime.CreateComInstance = FailLoud;
}
