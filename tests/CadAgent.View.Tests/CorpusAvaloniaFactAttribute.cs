using Xunit;
using Xunit.Sdk;

namespace CadAgent.View.Tests;

// 简报要求继承 AvaloniaFactAttribute，但 Avalonia.Headless.XUnit 11.3.2 中该类型为 sealed，
// 派生会产生 CS0509，故这里绑定同一个 AvaloniaUIFactDiscoverer 以保持发现语义完全一致。
// 升级 Avalonia 时需要重验：若 AvaloniaFactAttribute 解除 sealed 且 discoverer 类型/程序集变更，
// 应改为继承它或同步更新下面的 discoverer 名称。
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
[XunitTestCaseDiscoverer("Avalonia.Headless.XUnit.AvaloniaUIFactDiscoverer", "Avalonia.Headless.XUnit")]
public sealed class CorpusAvaloniaFactAttribute : FactAttribute
{
    public CorpusAvaloniaFactAttribute()
    {
        if (CorpusTestLocator.Resolve() is null)
        {
            Skip = "真实泛化语料未配置或不存在";
        }
    }
}
