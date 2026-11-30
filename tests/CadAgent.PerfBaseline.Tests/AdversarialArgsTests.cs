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

    // ---- Task 6 移交④：--only 惰性构造（不再先物化全部内存场景） ----

    [Fact]
    public void InMemoryFactories_NamesPinAdversarialScope()
    {
        // Task6 移交④：Program 只挂工厂、--only 过滤后才物化——million-lines 不再被无关运行白建。
        // 工厂表=8 个内存场景（AllCaseNames 去掉 deep-blocks/dxf-only 两个 DXF 支撑）。
        // 惰性行为的端到端证据在真实运行日志（t6-only-outliers.log：scope=outliers 仅 1.3s 完成，
        // 旧实现需先物化 1,000,000 项）；本测试不跑场景，避免在 xUnit 宿主里初始化 Avalonia
        // 污染同进程其余渲染测试（Reentrancy 实验证）。
        var factoryNames = Adversarial.InMemoryFactories.Select(f => f.Name).ToArray();
        Assert.Equal(
            new[] { "million-lines", "text-storm", "giant-hatch", "many-layers", "dense-cluster", "outliers", "non-finite", "zero-length" },
            factoryNames);
        Assert.Equal(Adversarial.AllCaseNames.Except(new[] { "deep-blocks", "dxf-only" }), factoryNames);
    }

    // ---- Task6 复审 Minor：惰性「只挂工厂」从日志证据升级为直接断言（构造计数器） ----

    [Fact]
    public void SelectInMemory_FilterDoesNotConstruct_MaterializeOnlyRequested()
    {
        // 断言语义（替代旧「仅日志证据」口径）：
        // ① SelectInMemory 本身 0 次物化（所有场景计数增量=0）；
        // ② 物化选中项只 +1 该场景，million-lines 等大场景计数纹丝不动。
        string[] names = Adversarial.InMemoryFactories.Select(f => f.Name).ToArray();
        int[] before = names.Select(Adversarial.ConstructionCalls).ToArray();

        var selected = Adversarial.SelectInMemory("outliers").ToList();
        Assert.Single(selected);
        Assert.Equal("outliers", selected[0].Name);

        for (int i = 0; i < names.Length; i++)
            Assert.Equal(before[i], Adversarial.ConstructionCalls(names[i])); // 选择=不构造

        _ = selected[0].Build(); // outliers 轻量（≤20 项）
        Assert.Equal(before[System.Array.IndexOf(names, "outliers")] + 1, Adversarial.ConstructionCalls("outliers"));
        Assert.Equal(before[System.Array.IndexOf(names, "million-lines")], Adversarial.ConstructionCalls("million-lines"));
    }
}
