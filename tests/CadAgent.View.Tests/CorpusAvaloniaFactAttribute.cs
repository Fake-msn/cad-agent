using Xunit;
using Xunit.Sdk;

namespace CadAgent.View.Tests;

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
