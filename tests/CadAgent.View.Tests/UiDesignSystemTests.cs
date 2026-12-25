using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Xunit;

namespace CadAgent.View.Tests;

public class UiDesignSystemTests
{
    [AvaloniaFact]
    public void Tokens_AreResolvable_FromApplication()
    {
        var app = Application.Current!;
        foreach (string key in new[] { "BgBrush", "SurfaceBrush", "Surface2Brush", "StrokeBrush",
                     "TextBrush", "TextDimBrush", "PrimaryBrush", "DangerBrush", "Radius8", "Radius12", "Font12", "Font13" })
            Assert.True(app.TryFindResource(key, out var v) && v is not null, $"缺少资源 {key}");
        Assert.True(app.TryFindResource("PrimaryBrush", out var pb));
        Assert.Equal(Color.Parse("#3B82F6"), ((ISolidColorBrush)pb!).Color);
    }

    [AvaloniaFact]
    public void ButtonControlTheme_AppliesSurface2Background_AndPrimaryClass()
    {
        var plain = new Button { Content = "x" };
        var primary = new Button { Content = "p" };
        primary.Classes.Add("primary");
        var panel = new StackPanel { Children = { plain, primary } };
        var w = new Window { Content = panel, Width = 200, Height = 100 };
        w.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(Color.Parse("#1B222C"), ((ISolidColorBrush)plain.Background!).Color);
        Assert.Equal(Color.Parse("#3B82F6"), ((ISolidColorBrush)primary.Background!).Color);
        w.Close();
    }
}
