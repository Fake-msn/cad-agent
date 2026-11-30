using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>
/// Task 3 --render-config 参数面（严格解析，全为错误路径 → 不跑基准、无副作用）：
/// 重复报错、纯 JSON 对比模式（--compare-current 不跑基准）拒绝、缺值报错、
/// 与 --reserialize 互斥。正向注入由工具冒烟（t3-smoke.md）实证。
/// </summary>
public class RenderConfigArgsTests
{
    [Fact]
    public void RenderConfig_Duplicate_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--synth", "20k", "--render-config", "a.json", "--render-config", "b.json" }));
    }

    [Fact]
    public void RenderConfig_PureCompareCurrentMode_Rejected()
    {
        // 纯 JSON 对比（不跑基准）：注入无处生效 → 拒绝（rc=2，早于任何 IO 基准路径）。
        Assert.Equal(2, Program.Run(new[]
        {
            "--baseline", "base.json", "--compare-current", "cur.json", "--render-config", "cfg.json",
        }));
    }

    [Fact]
    public void RenderConfig_MissingValue_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--synth", "20k", "--render-config" }));
        Assert.Equal(2, Program.Run(new[] { "--synth", "20k", "--render-config", "--out", "x.md" }));
    }

    [Fact]
    public void RenderConfig_ReserializeMutuallyExclusive_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--reserialize", "in.json", "out.json", "--render-config", "cfg.json" }));
    }
}
