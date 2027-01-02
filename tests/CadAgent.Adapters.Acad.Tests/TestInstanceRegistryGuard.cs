using System.Runtime.CompilerServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 复审第二轮 N-4 的**结构性兜底**：装配级模块初始化器把
/// <see cref="VendorInstanceRegistry.PathProvider"/> 的默认值重定向到**进程级临时目录**。
/// <para>
/// 根因（结构性）：登记目录缝默认落 <c>%LOCALAPPDATA%\CadAgent\instances\</c>（**用户真实目录**）。
/// 任何新增/改动用例只要走到登记或拒绝分支而忘记注入该缝，就会污染用户真实目录
/// （并可能因真实 PID 恰在而等满 <see cref="VendorGuard.ExitWait"/>）。
/// 靠「每个类都记得注入」是纪律约束；本初始化器把它变成结构约束。
/// </para>
/// <para>
/// 显式注入 <c>VendorInstanceRegistry.PathProvider</c> 的测试类**行为逐字不变**
/// （它们在自己的构造函数里覆盖本默认值，并在 <c>Dispose</c> 里还原回本默认值）。
/// </para>
/// </summary>
internal static class TestInstanceRegistryGuard
{
    private static readonly string Directory =
        Path.Combine(Path.GetTempPath(), "cadagent-test-registry-acad-" + Environment.ProcessId);

    /// <summary>本装配统一的临时登记目录（只读暴露，便于排障）。</summary>
    internal static string TempDirectory => Directory;

    [ModuleInitializer]
    internal static void RedirectRegistryAwayFromUserDirectory()
    {
        VendorInstanceRegistry.PathProvider = () => Directory;
    }
}
