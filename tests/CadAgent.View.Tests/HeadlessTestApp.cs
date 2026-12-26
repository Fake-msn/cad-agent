using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;

// Avalonia.Headless.XUnit 11.3.2 setup: [AvaloniaFact] tests run on the Avalonia
// dispatcher; the assembly attribute points at the BuildAvaloniaApp entry below.
// UseHeadlessDrawing=false -> real Skia rendering (via Avalonia.Desktop reference),
// so CaptureRenderedFrame returns actual pixels and Render exceptions surface.
[assembly: AvaloniaTestApplication(typeof(CadAgent.View.Tests.HeadlessTestApp))]

namespace CadAgent.View.Tests;

/// <summary>Headless test application (plan 4 task 3): Fluent theme + Skia frames.</summary>
public sealed class HeadlessTestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark; // 显式深色，不跟系统
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://CadAgent.View/"))
        {
            Source = new Uri("avares://CadAgent.View/Themes/DesignSystem.axaml")
        });
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia(); // UseHeadlessDrawing=false 不自动注册渲染后端，需显式 Skia
}
