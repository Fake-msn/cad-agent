using CadAgent.Adapters.Zwcad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// <b>T9 复审第四轮 New-4</b>：钉住 ZWCAD 侧**装配级 COM 激活 fail-loud 模块初始化器**。
/// <para>
/// 缺口：ZWCAD 侧此前只有 <see cref="TestInstanceRegistryGuard"/>（登记目录重定向），
/// <b>没有</b> COM 激活 fail-loud 初始化器——<c>ZwcadRuntime.CreateComInstance</c> 仍默认真实
/// <c>Activator.CreateInstance</c>，「忘记注入即真的拉起 ZWCAD」在结构上仍可能，
/// 只靠 <c>Category!=RequiresZwcad</c> filter 这条**纪律**挡住。
/// </para>
/// <para>
/// 本类**不自调安装**：用静态只读字段在首次访问时捕获当前值（CLR 保证
/// <c>[ModuleInitializer]</c> 先于模块内首个静态字段访问运行）。
/// </para>
/// <para>
/// **安全探针纪律**：先做**身份断言**（只比较 <c>Delegate.Method</c>，不调用任何被测委托），
/// 守卫被摘掉时第一条断言即红，后续**不会执行**，因此本类**绝不可能**激活 ZWCAD。
/// </para>
/// </summary>
[Collection("ZwcadLive")]
public class ZwcadAssemblyGuardRound4Tests
{
    // 模块初始化器先于模块内首个静态字段访问运行 → 这里捕获到的就是装配级默认。
    private static readonly Func<Type, object?> CapturedComCreate = ZwcadRuntime.CreateComInstance;

    [Fact]
    public void ModuleInitializer_InstallsFailLoudDefault_WithoutAnyExplicitInstall()
    {
        // 身份参照物：真实委托（取委托不调用、不激活任何 CAD）。
        var real = TestComActivationGuard.AllowRealComActivation();

        // ① 身份断言（**先做**，不调用被测委托）：装配级默认不得是真实实现。
        Assert.NotEqual(real.Method, CapturedComCreate.Method);

        // ② 行为断言（身份已成立 → 绝不可能真的激活）：必须 fail-loud。
        var ex = Assert.Throws<InvalidOperationException>(() => CapturedComCreate(typeof(object)));
        Assert.Contains("结构性守卫", ex.Message);
        Assert.Contains("未注入 ZwcadRuntime.CreateComInstance", ex.Message);
    }

    [Fact]
    public void RealOptIn_IsExplicitAndRestorable()
    {
        // 显式 opt-in 后必须真的换成真实实现，且可还原回 fail-loud（不得泄漏给后续单测）。
        var original = ZwcadRuntime.CreateComInstance;
        try
        {
            ZwcadRuntime.CreateComInstance = TestComActivationGuard.AllowRealComActivation();
            // typeof(object) 不是 COM 类型：Activator.CreateInstance 只造一个普通对象，不激活任何 CAD。
            Assert.NotNull(ZwcadRuntime.CreateComInstance(typeof(object)));

            TestComActivationGuard.RestoreFailLoudDefault();
            Assert.Throws<InvalidOperationException>(() => ZwcadRuntime.CreateComInstance(typeof(object)));
        }
        finally
        {
            ZwcadRuntime.CreateComInstance = original;
        }
    }
}
