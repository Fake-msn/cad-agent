using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

public sealed class AcceptanceStatusTests
{
    [Theory]
    [InlineData(AcceptanceStatus.Pass, 0)]
    [InlineData(AcceptanceStatus.Fail, 1)]
    [InlineData(AcceptanceStatus.NotRun, 2)]
    [InlineData(AcceptanceStatus.Partial, 2)]
    public void ExitCode_IsStable(AcceptanceStatus status, int expected)
        => Assert.Equal(expected, AcceptanceExitCodes.For(status));

    [Fact]
    public void ExitCode_UnknownStatus_IsInvalid()
        => Assert.Equal(AcceptanceExitCodes.Invalid, AcceptanceExitCodes.For((AcceptanceStatus)999));
}
