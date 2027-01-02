using CadAgent.Core.Cad;
using Xunit;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>T10（2027-01-01）：真机通道授权闸属性（AutoCAD 侧）。</b>
/// <para>
/// 口径：未设 <c>CADAGENT_LIVE_LANE=1</c> 时，**所有**带
/// <c>[Trait("Category","RequiresAutoCAD")]</c> 的用例必须落**显式「未取证」Skip**
/// （<see cref="LiveLaneGate.NotTakenMarker"/>），**不得写成通过、不得静默**；
/// 且**门禁不得自行拉起 AutoCAD**（<see cref="AcadProbe"/> 的自拉起受同一道闸约束）。
/// </para>
/// <para>
/// <b>为什么用发现期（discovery-time）Skip 属性而不是在方法体里 <c>Skip.IfNot</c>：</b>
/// 发现期 Skip 的用例**根本不会被执行**，因此真机类的**构造函数也不会运行**——
/// 构造函数里那些 <c>TestComActivationGuard.AllowReal*()</c>（把 fail-loud 桩换成真实 COM 激活 /
/// 真实进程启动 / 真实探针求值）**一次都不会被调用**。这使「未授权 ⇒ 绝不触碰 CAD」成为
/// <b>结构约束</b>，而不是「每个方法体都记得写第一行」这条纪律。
/// </para>
/// <para>
/// 授权时（<c>CADAGENT_LIVE_LANE=1</c>）行为与 <see cref="FactAttribute"/> /
/// <see cref="TheoryAttribute"/> / <c>SkippableFact</c> / <c>SkippableTheory</c> **逐字相同**
/// （<c>Skip</c> 保持 null）。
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

/// <summary>真机通道授权闸（SkippableFact 形态：保留方法体内的动态 Skip 能力）。</summary>
public sealed class LiveLaneSkippableFactAttribute : SkippableFactAttribute
{
    /// <summary>未授权时以「未取证」原因跳过；授权时与 <c>[SkippableFact]</c> 逐字相同。</summary>
    public LiveLaneSkippableFactAttribute()
    {
        if (!LiveLaneGate.IsAuthorized) Skip = LiveLaneGate.NotTakenReason;
    }
}

/// <summary>真机通道授权闸（SkippableTheory 形态：保留方法体内的动态 Skip 能力）。</summary>
public sealed class LiveLaneSkippableTheoryAttribute : SkippableTheoryAttribute
{
    /// <summary>未授权时以「未取证」原因跳过；授权时与 <c>[SkippableTheory]</c> 逐字相同。</summary>
    public LiveLaneSkippableTheoryAttribute()
    {
        if (!LiveLaneGate.IsAuthorized) Skip = LiveLaneGate.NotTakenReason;
    }
}
