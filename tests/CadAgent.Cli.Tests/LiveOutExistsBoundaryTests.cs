using CadAgent.Cli;
using Xunit;

namespace CadAgent.Cli.Tests;

/// <summary>复审 I-3：liveOutExists「本轮写出」判据的会话时间容差边界（起点 -2s 容差）。</summary>
public class LiveOutExistsBoundaryTests
{
    private static readonly DateTime Start = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, true)]    // 恰好会话起点
    [InlineData(1, true)]    // 起点后 1s
    [InlineData(-1, true)]   // 落盘滞后 1s（容差内）
    [InlineData(-2, true)]   // 恰好容差边界
    [InlineData(-3, false)]  // 超出容差（过旧/上一轮残留）
    public void IsLiveOutWrittenInSession_TimeBoundaries(int offsetSeconds, bool expected)
    {
        Assert.Equal(expected,
            CommandRouter.IsLiveOutWrittenInSession(true, Start.AddSeconds(offsetSeconds), Start));
    }

    [Fact]
    public void IsLiveOutWrittenInSession_MissingFile_NeverCounts()
    {
        Assert.False(CommandRouter.IsLiveOutWrittenInSession(false, Start.AddSeconds(5), Start));
    }
}
