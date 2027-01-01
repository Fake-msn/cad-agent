using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9 复审第三轮 Minor-8：<c>CadAgent.Core.Tests</c> 必须有**装配级**登记目录兜底
/// （<see cref="TestInstanceRegistryGuard"/>）——否则任何新增/改动用例只要走到登记或拒绝分支而忘记
/// 注入 <see cref="VendorInstanceRegistry.PathProvider"/>，就会写用户真实目录
/// <c>%LOCALAPPDATA%\CadAgent\instances\</c>（并可能因真实 PID 恰在而等满
/// <see cref="VendorGuard.ExitWait"/>）。
/// <para>本类只断言「默认落点不在用户真实目录」，**不写任何文件、不触碰任何进程**。</para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class TestInstanceRegistryGuardTests
{
    [Fact]
    public void AssemblyLevelGuard_RedirectsRegistryAwayFromUserDirectory()
    {
        string path = VendorInstanceRegistry.FilePathFor("acad");

        // 默认登记目录必须是本装配的进程级临时目录，而不是用户真实目录。
        Assert.StartsWith(TestInstanceRegistryGuard.TempDirectory, path);
        Assert.DoesNotContain(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CadAgent"),
            path);
        Assert.EndsWith("acad.json", path);
    }
}
