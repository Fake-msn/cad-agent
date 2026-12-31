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
/// <b>真机类必须显式声明意图</b>：需要真实 COM 激活的类（全部带
/// <c>[Trait("Category","RequiresAutoCAD")]</c>）在构造函数里调用
/// <see cref="AllowRealComActivation"/>，并在 <c>Dispose</c> 里用
/// <see cref="RestoreFailLoudDefault"/> 还原——声明是显式的、可审计的，
/// 且**不会**泄漏给后续单测（还原回 fail-loud）。
/// </para>
/// <para>
/// 本守卫**不弱化任何既有断言**：它只改变「未注入时的默认行为」，
/// 注入过的用例（<c>AcadRuntime.CreateComInstance = ...</c>）行为逐字不变。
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

    /// <summary>装配级模块初始化器：任何测试代码执行前先安装 fail-loud 默认。</summary>
    [ModuleInitializer]
    internal static void InstallFailLoudDefault()
    {
        AcadRuntime.CreateComInstance = FailLoud;
    }

    /// <summary>
    /// 真机类**显式**声明「本类需要真实 COM 激活」。返回的委托可直接赋给
    /// <see cref="AcadRuntime.CreateComInstance"/>；<see cref="RestoreFailLoudDefault"/> 负责还原。
    /// </summary>
    internal static Func<Type, object?> AllowRealComActivation() => t => Activator.CreateInstance(t);

    /// <summary>还原 fail-loud 默认（真机类 <c>Dispose</c> 里调用，防止泄漏给后续单测）。</summary>
    internal static void RestoreFailLoudDefault() => AcadRuntime.CreateComInstance = FailLoud;
}
