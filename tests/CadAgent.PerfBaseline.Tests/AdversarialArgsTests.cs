using Xunit;

namespace CadAgent.PerfBaseline.Tests;

/// <summary>
/// Task 5 --adversarial 参数面（全为错误/早退路径 → 不跑场景、无副作用）：
/// 重复、--only 缺主模式、与其它模式互斥、--only 未知场景名在重活前按参数错误 rc=2 拒绝。
/// 正向全量运行由 outputs/perf-baseline/generalization/adversarial.{md,log} 实证。
/// </summary>
public class AdversarialArgsTests
{
    [Fact]
    public void Adversarial_Duplicate_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--adversarial", "--adversarial" }));
    }

    [Fact]
    public void Only_WithoutAdversarial_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--synth", "20k", "--only", "text-storm" }));
        Assert.Equal(2, Program.Run(new[] { "--only", "text-storm" }));
    }

    [Fact]
    public void Only_Duplicate_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--adversarial", "--only", "a", "--only", "b" }));
    }

    [Fact]
    public void Adversarial_MissingOnlyValue_Rejected()
    {
        Assert.Equal(2, Program.Run(new[] { "--adversarial", "--only" }));
        Assert.Equal(2, Program.Run(new[] { "--adversarial", "--only", "--out", "x.md" }));
    }

    [Fact]
    public void Adversarial_ExclusiveModes_Rejected()
    {
        var cases = new[]
        {
            new[] { "--adversarial", "--corpus", "dir" },
            new[] { "--adversarial", "--synth", "20k" },
            new[] { "--adversarial", "--render-config", "cfg.json" },
            new[] { "--adversarial", "--baseline", "b.json", "--compare" },
            new[] { "--adversarial", "--write-baseline", "b.json" },
            new[] { "--adversarial", "--calibrate", "--corpus", "dir" },
            new[] { "--adversarial", "--reserialize", "in.json", "out.json" },
            new[] { "--adversarial", "--no-recursive" },
        };
        Assert.All(cases, args => Assert.Equal(2, Program.Run(args)));
    }

    [Fact]
    public void Adversarial_UnknownOnlyCase_RejectedBeforeHeavyRun()
    {
        // 未知场景名 = 参数错误（rc 2），且在 EnsureAvalonia/场景构造前返回。
        Assert.Equal(2, Program.Run(new[] { "--adversarial", "--only", "no-such-case" }));
    }
}
