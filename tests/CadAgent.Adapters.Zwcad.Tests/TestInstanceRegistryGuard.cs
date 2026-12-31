using System.Runtime.CompilerServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// T9 复审第二轮 N-4 的**结构性兜底**（ZWCAD 侧）：装配级模块初始化器把
/// <see cref="VendorInstanceRegistry.PathProvider"/> 的默认值重定向到**进程级临时目录**，
/// 使任何忘记注入该缝的用例都不会污染用户真实目录
/// （<c>%LOCALAPPDATA%\CadAgent\instances\</c>）。
/// <para>显式注入该缝的测试类行为逐字不变。</para>
/// </summary>
internal static class TestInstanceRegistryGuard
{
    private static readonly string Directory =
        Path.Combine(Path.GetTempPath(), "cadagent-test-registry-zwcad-" + Environment.ProcessId);

    internal static string TempDirectory => Directory;

    [ModuleInitializer]
    internal static void RedirectRegistryAwayFromUserDirectory()
    {
        VendorInstanceRegistry.PathProvider = () => Directory;
    }
}
