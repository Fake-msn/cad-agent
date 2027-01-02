using System.Diagnostics;
using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>T9 复审第四轮 New-3</b>：钉住**模块初始化器本身**（不是 <c>InstallFailLoudDefault()</c> 这个方法）。
/// <para>
/// 缺口：既有守卫用例（<c>AcadOwnershipProofRound3Tests</c> / <c>AcadOwnershipProofRound2Tests</c>）
/// **全部自调</b> <c>TestComActivationGuard.InstallFailLoudDefault()</c>——它们钉的是**方法**，
/// 不是 <c>[ModuleInitializer]</c>。删掉 <c>[ModuleInitializer]</c> 特性、或删掉初始化器体内任一行，
/// 全部守卫用例**仍然绿**，装配级保护可被静默移除。
/// </para>
/// <para>
/// 本类**不自调安装**：用静态只读字段在首次访问时捕获三条缝的当前值。CLR 保证
/// <c>[ModuleInitializer]</c> 先于模块内首个静态字段访问运行，故捕获到的就是**装配级默认值**。
/// </para>
/// <para>
/// **安全探针纪律**：先做**身份断言**（只比较 <c>Delegate.Method</c>，不调用任何被测委托、
/// 不求值 <see cref="AcadProbe"/>），守卫被摘掉时第一条断言即红，后续**不会执行**，
/// 因此本类**绝不可能**拉起 AutoCAD 或启动任何 CAD 进程。
/// </para>
/// </summary>
[Collection("AcadLive")]
public class AcadAssemblyGuardRound4Tests
{
    // 模块初始化器先于模块内首个静态字段访问运行 → 这里捕获到的就是装配级默认。
    private static readonly Func<string, Process?> CapturedLauncher = AcadRuntime.ProcessLauncher;
    private static readonly Func<Type, object?> CapturedComCreate = AcadRuntime.CreateComInstance;
    private static readonly Func<Type, object?> CapturedProbeCreate = AcadProbe.CreateComInstance;
    // ISTQB 复审 Minor-1：模块初始化器必须把启动期弹框看门狗默认关闭（否则假进程单测可命中宿主真实 acad 弹框）。
    private static readonly bool CapturedStartupWatchdogEnabled = AcadRuntime.StartupDialogWatchdogEnabled;

    [Fact]
    public void ModuleInitializer_InstallsFailLoudDefaults_WithoutAnyExplicitInstall()
    {
        // 身份参照物：真实委托（取委托不调用、不激活、不启动任何进程）。
        var realLauncher = (Func<string, Process?>)AcadRuntime.DefaultProcessLauncher;
        var realCom = TestComActivationGuard.AllowRealComActivation();
        var realProbe = TestComActivationGuard.RealProbeActivationDelegate();

        // ① 身份断言（**先做**，不调用被测委托）：三条缝的装配级默认都不得是真实实现。
        Assert.NotEqual(realLauncher.Method, CapturedLauncher.Method);
        Assert.NotEqual(realCom.Method, CapturedComCreate.Method);
        Assert.NotEqual(realProbe.Method, CapturedProbeCreate.Method);

        // ② 行为断言（身份已成立 → 绝不可能真的激活/启动）：三条缝都必须 fail-loud。
        var launchEx = Assert.Throws<InvalidOperationException>(() => CapturedLauncher("TElec20V5"));
        Assert.Contains("结构性守卫", launchEx.Message);
        Assert.Contains("未注入 AcadRuntime.ProcessLauncher", launchEx.Message);

        var comEx = Assert.Throws<InvalidOperationException>(() => CapturedComCreate(typeof(object)));
        Assert.Contains("结构性守卫", comEx.Message);

        var probeEx = Assert.Throws<InvalidOperationException>(() => CapturedProbeCreate(typeof(object)));
        Assert.Contains("结构性守卫", probeEx.Message);
        Assert.Contains("AcadProbe", probeEx.Message);

        // ④ ISTQB 复审 Minor-1：装配级默认必须关闭启动期弹框看门狗（删掉初始化器该行即红）。
        Assert.False(CapturedStartupWatchdogEnabled);
    }

    [Fact]
    public void S1DeliveryEvidenceTests_Dispose_DoesNotOverrideOthersExplicitOptIn()
    {
        // T9 复审第四轮 Minor-7：`TchLiveS1DeliveryEvidenceTests` 既已不再 opt-in，
        // 它的 Dispose 就**不得**再无条件 Restore* 三条缝——那会跨类覆盖他人**显式**的 opt-in。
        // 本用例模拟「另一真机类已显式 opt-in」，构造并 Dispose 该钉子类后 opt-in 必须仍在。
        var realCom = TestComActivationGuard.AllowRealComActivation();
        var realLauncher = (Func<string, Process?>)AcadRuntime.DefaultProcessLauncher;
        // T9 收口轮（第五轮）Minor-4：**补钉第 3 条缝**。旧用例只钉 CreateComInstance / ProcessLauncher，
        // 「单独回退 RestoreProbeFailLoudDefault()」这条缺口抓不到。取委托不调用、不激活任何 CAD。
        var realProbe = TestComActivationGuard.RealProbeActivationDelegate();
        try
        {
            AcadRuntime.CreateComInstance = realCom;
            AcadRuntime.ProcessLauncher = realLauncher;
            AcadProbe.CreateComInstance = realProbe;

            using (var pin = new TchLiveS1DeliveryEvidenceTests())
            {
                // 构造本身不得改写任何缝（该类从不激活）。
                Assert.Equal(realCom.Method, AcadRuntime.CreateComInstance.Method);
                Assert.Equal(realProbe.Method, AcadProbe.CreateComInstance.Method);
            }   // Dispose 在此执行

            Assert.Equal(realCom.Method, AcadRuntime.CreateComInstance.Method);
            Assert.Equal(realLauncher.Method, AcadRuntime.ProcessLauncher.Method);
            // 第五轮补钉：Dispose 后探针激活缝的显式 opt-in 也必须仍在。
            Assert.Equal(realProbe.Method, AcadProbe.CreateComInstance.Method);
        }
        finally
        {
            TestComActivationGuard.RestoreFailLoudDefault();
            TestComActivationGuard.RestoreProcessLaunchFailLoudDefault();
            TestComActivationGuard.RestoreProbeFailLoudDefault();
        }
    }
}
