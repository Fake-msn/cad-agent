using System.Runtime.CompilerServices;
using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9 复审第三轮 Minor-8：<c>CadAgent.Core.Tests</c> 的**装配级**登记目录兜底。
/// <para>
/// 根因（结构性）：<see cref="VendorInstanceRegistry.PathProvider"/> 默认落
/// <c>%LOCALAPPDATA%\CadAgent\instances\</c>（**用户真实目录**）。Acad/Zwcad 两个测试装配
/// 上一轮已加模块初始化器兜底，<b>Core.Tests 漏了</b>——任何新增/改动用例只要走到登记或
/// 拒绝分支而忘记注入该缝，就会污染用户真实目录（并可能因真实 PID 恰在而等满
/// <see cref="VendorGuard.ExitWait"/>）。靠「每个类都记得注入」是纪律约束；本初始化器把它
/// 变成结构约束。
/// </para>
/// <para>显式注入 <c>VendorInstanceRegistry.PathProvider</c> 的测试类**行为逐字不变**
/// （它们在自己的构造函数里覆盖本默认值，并在 <c>Dispose</c> 里还原回本默认值）。</para>
/// </summary>
internal static class TestInstanceRegistryGuard
{
    private static readonly string Directory =
        Path.Combine(Path.GetTempPath(), "cadagent-test-registry-core-" + Environment.ProcessId);

    /// <summary>本装配统一的临时登记目录（只读暴露，便于排障）。</summary>
    internal static string TempDirectory => Directory;

    [ModuleInitializer]
    internal static void RedirectRegistryAwayFromUserDirectory()
    {
        VendorInstanceRegistry.PathProvider = () => Directory;
    }
}
