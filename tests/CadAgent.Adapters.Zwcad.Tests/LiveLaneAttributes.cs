using CadAgent.Core.Cad;
using Xunit;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// <b>T10（2027-01-01）：真机通道授权闸属性（ZWCAD 侧）。</b>
/// <para>
/// 口径：未设 <c>CADAGENT_LIVE_LANE=1</c> 时，**所有**带
/// <c>[Trait("Category","RequiresZwcad")]</c> 的用例必须落**显式「未取证」Skip**
/// （<see cref="LiveLaneGate.NotTakenMarker"/>），**不得写成通过、不得静默**；
/// 且**门禁不得自行拉起 ZWCAD**。
/// </para>
/// <para>
/// <b>为什么用发现期（discovery-time）Skip 属性而不是在方法体里 Skip：</b>
/// 发现期 Skip 的用例**根本不会被执行**，真机类构造函数里的
/// <c>TestComActivationGuard.AllowRealComActivation()</c>（把 fail-loud 桩换成真实 COM 激活）
/// **一次都不会被调用**——「未授权 ⇒ 绝不触碰 CAD」因此是<b>结构约束</b>而非纪律。
/// </para>
/// <para>
/// 授权时（<c>CADAGENT_LIVE_LANE=1</c>）行为与 <see cref="FactAttribute"/> **逐字相同**。
/// </para>
/// </summary>
public sealed class LiveLaneFactAttribute : FactAttribute
{
    /// <summary>未授权时以「未取证」原因跳过；授权时与 <see cref="FactAttribute"/> 逐字相同。</summary>
    public LiveLaneFactAttribute()
    {
        if (!LiveLaneGate.IsAuthorized) Skip = LiveLaneGate.NotTakenReason;
    }
}

/// <summary>真机通道授权闸（Theory 形态）。</summary>
public sealed class LiveLaneTheoryAttribute : TheoryAttribute
{
    /// <summary>未授权时以「未取证」原因跳过；授权时与 <see cref="TheoryAttribute"/> 逐字相同。</summary>
    public LiveLaneTheoryAttribute()
    {
        if (!LiveLaneGate.IsAuthorized) Skip = LiveLaneGate.NotTakenReason;
    }
}
