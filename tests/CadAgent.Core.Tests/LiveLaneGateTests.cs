using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// <b>T10（2027-01-01）：真机通道授权闸 <see cref="LiveLaneGate"/> 的非空断言用例。</b>
/// <para>
/// 全程**只读环境变量**：不启动、不附着、不关闭、不杀死任何 CAD 进程。
/// </para>
/// </summary>
public class LiveLaneGateTests : IDisposable
{
    private readonly Func<bool> _origAuthorized = LiveLaneGate.Authorized;
    private readonly string? _origEnv = Environment.GetEnvironmentVariable(LiveLaneGate.Variable);

    public void Dispose()
    {
        LiveLaneGate.Authorized = _origAuthorized;
        Environment.SetEnvironmentVariable(LiveLaneGate.Variable, _origEnv);
    }

    [Fact]
    public void VariableName_IsPinned()
    {
        // 授权闸的环境变量名是承重契约（控制器实跑时按它设值），不得被静默改名。
        Assert.Equal("CADAGENT_LIVE_LANE", LiveLaneGate.Variable);
    }

    [Fact]
    public void Default_IsOff_WhenVariableUnset()
    {
        Environment.SetEnvironmentVariable(LiveLaneGate.Variable, null);

        Assert.False(LiveLaneGate.DefaultAuthorizedForTest()());
        Assert.False(LiveLaneGate.IsAuthorized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("true")]
    [InlineData("yes")]
    [InlineData("11")]
    [InlineData("1;1")]
    public void Default_IsOff_ForEveryValueOtherThanExactOne(string value)
    {
        Environment.SetEnvironmentVariable(LiveLaneGate.Variable, value);

        Assert.False(LiveLaneGate.DefaultAuthorizedForTest()(),
            $"CADAGENT_LIVE_LANE={value} 不得被当作已授权（只有去空白后逐字等于 1 才授权）");
        Assert.False(LiveLaneGate.IsAuthorized);
    }

    [Theory]
    [InlineData("1")]
    [InlineData(" 1 ")]
    public void Default_IsOn_OnlyForExactOne_AfterTrim(string value)
    {
        Environment.SetEnvironmentVariable(LiveLaneGate.Variable, value);

        Assert.True(LiveLaneGate.DefaultAuthorizedForTest()());
        Assert.True(LiveLaneGate.IsAuthorized);
    }

    [Fact]
    public void SeamThrows_IsFailClosed_NotAuthorized()
    {
        // 判定缝抛异常 → 一律当作未授权（绝不因判定不可用而放行真机）。
        LiveLaneGate.Authorized = () => throw new InvalidOperationException("环境变量读取不可用");

        Assert.False(LiveLaneGate.IsAuthorized);
    }

    [Fact]
    public void NotTakenReason_IsExplicitUntakenMarker_NotAPass()
    {
        string reason = LiveLaneGate.NotTakenReason;

        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains("未取证", reason, StringComparison.Ordinal);
        Assert.Equal(LiveLaneGate.NotTakenMarker, reason);
        // 明确写出「未启动 / 未附着 / 未关闭 / 未杀死任何 CAD 进程」——不得含糊成「跳过即通过」。
        Assert.Contains("未启动", reason, StringComparison.Ordinal);
        Assert.Contains("未杀死", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void SeamOverride_Authorized_And_Restored()
    {
        LiveLaneGate.Authorized = () => true;
        Assert.True(LiveLaneGate.IsAuthorized);

        LiveLaneGate.Authorized = _origAuthorized;
        Assert.Equal(_origAuthorized, LiveLaneGate.Authorized);
    }
}
