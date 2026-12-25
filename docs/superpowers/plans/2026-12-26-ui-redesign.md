# UI 重设计（无边框画布 + 悬浮面板 + 设计系统）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 主窗口改为无边框画布铺满 + 左侧图标轨 + 同窗悬浮面板（可钉住让位）+ 顶部悬浮工具岛（中文统一+绘制工具下拉抽屉）+ 自研深色设计系统，并在设置保留「经典布局」一键回滚。

**Architecture:** 设计系统=独立 XAML Styles（资源令牌 + Button ControlTheme），App 与 HeadlessTestApp 双挂；MainWindow 改为「无边框壳（自绘 36px 标题栏）+ 可替换布局宿主」；同一批面板控件实例由 `BuildClassicLayout()`/`BuildFloatingLayout()` 两构建器装配（`ApplyLayout` 摘旧挂新）；悬浮布局=画布+左 52px rail+浮卡/钉住卡+工具岛+状态浮签；`UiLayoutStore` 持久化 `.cadagent/ui-layout.json`。

**Tech Stack:** Avalonia 11.3.2（code-only UI，无 App.axaml）/ xUnit + Avalonia.Headless（真 Skia 帧）/ .NET 8。

**Spec:** `docs/superpowers/specs/2026-12-26-ui-redesign-design.md`（executor 必读：色板/布局/回滚/测试清单）
版式稿：`outputs/ui-redesign-mockup/preview.png`

## Global Constraints

- worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-chat-dialog`，分支 **feat/ui-redesign**（基于 origin/main `0cbdd3b`，不 push）。
- 提交身份用环境变量（绝不改 git config）：
  `GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "..."`
- TDD：每任务先写失败测试→红→最小实现→绿→提交；关键行为做一次变异自检（改坏必红→还原）。
- 全部 UI 文案中文；注释中文；不引第三方包；不用 `DropShadowEffect`（用 Border `BoxShadow`）；动画只动 `RenderTransform`/`Opacity`（200ms，`Easing.OutCubic`）；资源用 `StaticResource`。
- **既有公开成员契约**：保留 `Canvas`/`ChatInput`/`ChatSendButton`/`ChatMessagesList`/`PlanPreview`/`Issues`/…所有既有公开字段/属性（`LeftTabs` 改为可空、仅经典布局非 null）；既有行为/审计/命令不变；面板内容构造代码不动。
- 测试命令：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~<Class>" --nologo -v q`；每任务提交前跑整个 CadAgent.View.Tests 程序集（当前基线 826 通过 / 0 失败 / 4 跳过；Task 8 前允许因适配未完成而红——各任务只保证本任务范围通过 + 注明）。
  **注意**：Task 1-7 期间既有测试会因布局/工具文案变更而部分红，属预期；**Task 8 统一适配到全绿**，期间不要为了让旧测试绿而回退设计（旧断言与新设计冲突时按 spec 改测试）。
- GUI 运行锁 exe 时先 `powershell -NoProfile -Command "Stop-Process -Name CadAgent.View -Force -ErrorAction SilentlyContinue"`。

---

## File Structure

| 文件 | 责任 |
|---|---|
| 新建 `src/CadAgent.View/Themes/DesignSystem.axaml` | 颜色/圆角/字号令牌 + Button ControlTheme + 常用控件 Style |
| 新建 `src/CadAgent.View/Services/UiLayoutStore.cs` | `UiLayout` 枚举 + `.cadagent/ui-layout.json` 读写（缺失/坏 JSON→Floating） |
| 新建 `tests/CadAgent.View.Tests/UiFixture.cs` | 悬浮壳类测试的共享 headless 夹具（镜像 MainWindowHeadlessTests 建窗法） |
| 新建 `tests/CadAgent.View.Tests/UiDesignSystemTests.cs` | 设计系统资源/样式断言 |
| 新建 `tests/CadAgent.View.Tests/UiLayoutStoreTests.cs` | 存储往返/缺省/坏 JSON |
| 新建 `tests/CadAgent.View.Tests/UiShellTests.cs` | 无边框壳/标题栏/双布局/浮卡/钉住/Esc/工具岛/抽屉/回滚 全部 headless 行为 |
| 修改 `src/CadAgent.View/App.cs` | 挂设计系统 + 深色 Variant 显式定 |
| 修改 `tests/CadAgent.View.Tests/HeadlessTestApp.cs` | 同挂（否则 headless 看不到样式） |
| 修改 `src/CadAgent.View/CadAgent.View.csproj` | 若 axaml 未自动入包：加 `<AvaloniaResource Include="Themes\*.axaml" />` |
| 修改 `src/CadAgent.View/MainWindow.cs` | 核心：无边框壳/标题栏/双布局构建器/ApplyLayout/ActivatePanel/浮卡·钉住/工具岛·抽屉/设置布局项 |
| 修改 6 个既有测试文件 | `LeftTabs.SelectedIndex` → `ActivatePanel`；`TabItem.Header` → `PanelTitles`；工具文本/计数断言同步（Task 8） |

---

### Task 1: 设计系统（DesignSystem.axaml + 挂载）

**Files:**
- Create: `src/CadAgent.View/Themes/DesignSystem.axaml`
- Modify: `src/CadAgent.View/App.cs`（Initialize）
- Modify: `tests/CadAgent.View.Tests/HeadlessTestApp.cs`（Initialize）
- Modify: `src/CadAgent.View/CadAgent.View.csproj`（如资源未自动打包）
- Test: `tests/CadAgent.View.Tests/UiDesignSystemTests.cs`

**Interfaces:**
- Produces：浏览器可解析的资源键：`CanvasBrush/BgBrush/SurfaceBrush/Surface2Brush/StrokeBrush/TextBrush/TextDimBrush/PrimaryBrush/SuccessBrush/WarningBrush/DangerBrush/Radius8/Radius12/Font11/Font12/Font13/Font15`；全局 `Button` ControlTheme（默认=表面2+描边+圆角8，`.primary`=主色、`.danger`、`.ghost`）。

- [ ] **Step 1: 写失败测试**

```csharp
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
```

- [ ] **Step 2: 跑红**：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "FullyQualifiedName~UiDesignSystemTests" --nologo -v q` → 红（资源缺失/默认 Fluent 按钮背景不符）。

- [ ] **Step 3: 建 `DesignSystem.axaml` 并挂载**

`src/CadAgent.View/Themes/DesignSystem.axaml`：

```xml
<Styles xmlns="https://github.com/avaloniaui"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Styles.Resources>
    <SolidColorBrush x:Key="CanvasBrush" Color="#0A0C10"/>
    <SolidColorBrush x:Key="BgBrush" Color="#0E1116"/>
    <SolidColorBrush x:Key="SurfaceBrush" Color="#151A21"/>
    <SolidColorBrush x:Key="Surface2Brush" Color="#1B222C"/>
    <SolidColorBrush x:Key="StrokeBrush" Color="#2A3340"/>
    <SolidColorBrush x:Key="TextBrush" Color="#E6EDF3"/>
    <SolidColorBrush x:Key="TextDimBrush" Color="#8B98A5"/>
    <SolidColorBrush x:Key="PrimaryBrush" Color="#3B82F6"/>
    <SolidColorBrush x:Key="SuccessBrush" Color="#22C55E"/>
    <SolidColorBrush x:Key="WarningBrush" Color="#F59E0B"/>
    <SolidColorBrush x:Key="DangerBrush" Color="#EF4444"/>
    <CornerRadius x:Key="Radius8">8</CornerRadius>
    <CornerRadius x:Key="Radius12">12</CornerRadius>
    <x:Double x:Key="Font11">11</x:Double>
    <x:Double x:Key="Font12">12</x:Double>
    <x:Double x:Key="Font13">13</x:Double>
    <x:Double x:Key="Font15">15</x:Double>

    <ControlTheme x:Key="{x:Type Button}" TargetType="Button">
      <Setter Property="Background" Value="{DynamicResource Surface2Brush}"/>
      <Setter Property="Foreground" Value="{DynamicResource TextBrush}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource StrokeBrush}"/>
      <Setter Property="BorderThickness" Value="1"/>
      <Setter Property="CornerRadius" Value="{DynamicResource Radius8}"/>
      <Setter Property="Padding" Value="10,4"/>
      <Setter Property="FontSize" Value="{DynamicResource Font12}"/>
      <Setter Property="MinHeight" Value="28"/>
      <Setter Property="Template">
        <ControlTemplate>
          <Border Name="B" Background="{TemplateBinding Background}"
                  BorderBrush="{TemplateBinding BorderBrush}"
                  BorderThickness="{TemplateBinding BorderThickness}"
                  CornerRadius="{TemplateBinding CornerRadius}"
                  Padding="{TemplateBinding Padding}">
            <ContentPresenter Content="{TemplateBinding Content}"
                              ContentTemplate="{TemplateBinding ContentTemplate}"
                              HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                              VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
          </Border>
        </ControlTemplate>
      </Setter>
      <Style Selector="^:pointerover /template/ Border#B"><Setter Property="Opacity" Value="0.88"/></Style>
      <Style Selector="^:pressed /template/ Border#B"><Setter Property="Opacity" Value="0.72"/></Style>
      <Style Selector="^:disabled"><Setter Property="Opacity" Value="0.4"/></Style>
      <Style Selector="^:focus-visible /template/ Border#B"><Setter Property="BorderBrush" Value="{DynamicResource PrimaryBrush}"/></Style>
    </ControlTheme>
  </Styles.Resources>

  <Style Selector="Window">
    <Setter Property="Background" Value="{StaticResource BgBrush}"/>
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
  </Style>
  <Style Selector="Button.primary">
    <Setter Property="Background" Value="{StaticResource PrimaryBrush}"/>
    <Setter Property="Foreground" Value="White"/>
    <Setter Property="BorderBrush" Value="Transparent"/>
  </Style>
  <Style Selector="Button.danger">
    <Setter Property="Background" Value="{StaticResource DangerBrush}"/>
    <Setter Property="Foreground" Value="White"/>
    <Setter Property="BorderBrush" Value="Transparent"/>
  </Style>
  <Style Selector="Button.ghost">
    <Setter Property="Background" Value="Transparent"/>
    <Setter Property="BorderBrush" Value="Transparent"/>
    <Setter Property="Foreground" Value="{StaticResource TextDimBrush}"/>
  </Style>
  <Style Selector="TextBox">
    <Setter Property="Background" Value="{StaticResource Surface2Brush}"/>
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
    <Setter Property="BorderBrush" Value="{StaticResource StrokeBrush}"/>
    <Setter Property="CornerRadius" Value="{StaticResource Radius8}"/>
    <Setter Property="FontSize" Value="{StaticResource Font12}"/>
  </Style>
  <Style Selector="ComboBox">
    <Setter Property="Background" Value="{StaticResource Surface2Brush}"/>
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
    <Setter Property="BorderBrush" Value="{StaticResource StrokeBrush}"/>
    <Setter Property="CornerRadius" Value="{StaticResource Radius8}"/>
    <Setter Property="FontSize" Value="{StaticResource Font12}"/>
  </Style>
  <Style Selector="CheckBox">
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
    <Setter Property="FontSize" Value="{StaticResource Font12}"/>
  </Style>
  <Style Selector="ListBoxItem">
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
    <Setter Property="FontSize" Value="{StaticResource Font12}"/>
    <Setter Property="Padding" Value="8,4"/>
  </Style>
  <Style Selector="ListBoxItem:pointerover /template/ ContentPresenter">
    <Setter Property="Background" Value="{StaticResource Surface2Brush}"/>
  </Style>
  <Style Selector="ListBoxItem:selected /template/ ContentPresenter">
    <Setter Property="Background" Value="{StaticResource Surface2Brush}"/>
  </Style>
  <Style Selector="TabItem">
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
    <Setter Property="FontSize" Value="{StaticResource Font12}"/>
    <Setter Property="MinHeight" Value="30"/>
  </Style>
  <Style Selector="TextBlock">
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
  </Style>
</Styles>
```

挂载（两处同形）：
- `src/CadAgent.View/App.cs` `Initialize()` 改为：
  ```csharp
  public override void Initialize()
  {
      RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark; // 显式深色，不跟系统
      Styles.Add(new FluentTheme());
      Styles.Add(new StyleInclude(new Uri("avares://CadAgent.View/"))
      {
          Source = new Uri("avares://CadAgent.View/Themes/DesignSystem.axaml")
      });
  }
  ```
- `tests/CadAgent.View.Tests/HeadlessTestApp.cs` 同形改 `Initialize()`（加 RequestedThemeVariant.Dark + StyleInclude）。
- `using Avalonia.Markup.Xaml.Styling;` 加入两文件。

若构建报找不到 `avares://CadAgent.View/Themes/DesignSystem.axaml`：在 `CadAgent.View.csproj` 加
`<ItemGroup><AvaloniaResource Include="Themes\*.axaml" /></ItemGroup>`。

- [ ] **Step 4: 跑绿**：`--filter "FullyQualifiedName~UiDesignSystemTests"` → 2/2 PASS。
- [ ] **Step 5: 变异自检**（把 PrimaryBrush 色值改错 → 测试 1 必红；还原）。
- [ ] **Step 6: 提交**：`git add src/CadAgent.View/Themes/DesignSystem.axaml src/CadAgent.View/App.cs src/CadAgent.View/CadAgent.View.csproj tests/CadAgent.View.Tests/HeadlessTestApp.cs tests/CadAgent.View.Tests/UiDesignSystemTests.cs` + commit `feat(ui): 设计系统——令牌+Button ControlTheme+常用控件样式（App/HeadlessTestApp 双挂，深色显式）`

---

### Task 2: UiLayoutStore（布局偏好持久化）

**Files:**
- Create: `src/CadAgent.View/Services/UiLayoutStore.cs`
- Test: `tests/CadAgent.View.Tests/UiLayoutStoreTests.cs`

**Interfaces:**
- Produces:
  - `public enum UiLayout { Floating, Classic }`（CadAgent.View.Services）
  - `public sealed record UiLayoutLoadResult(UiLayout Layout, bool Corrupt)`（Corrupt=true 表示文件坏已回退默认，调用方披露）
  - `public static class UiLayoutStore`：`const string FileName = "ui-layout.json"`；`UiLayoutLoadResult Load(string projectDir)`（缺失→Floating 且 Corrupt=false；坏 JSON/未知值→Floating 且 Corrupt=true）；`void Save(string projectDir, UiLayout layout)`（写 `.cadagent/ui-layout.json`，内容 `{"layout":"floating"|"classic"}`；目录不存在则建）。

- [ ] **Step 1: 写失败测试**

```csharp
using CadAgent.View.Services;
using Xunit;

namespace CadAgent.View.Tests;

public class UiLayoutStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cadagent-uilayout-" + Guid.NewGuid().ToString("N"));
    public UiLayoutStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Load_Missing_DefaultsToFloating_NotCorrupt()
    {
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, r.Layout);
        Assert.False(r.Corrupt);
    }

    [Fact]
    public void Save_ThenLoad_RoundTrips()
    {
        UiLayoutStore.Save(_dir, UiLayout.Classic);
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "ui-layout.json")));
        Assert.Equal(UiLayout.Classic, UiLayoutStore.Load(_dir).Layout);
        UiLayoutStore.Save(_dir, UiLayout.Floating);
        Assert.Equal(UiLayout.Floating, UiLayoutStore.Load(_dir).Layout);
    }

    [Fact]
    public void Load_CorruptJson_DefaultsToFloating_AndFlagsCorrupt()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "ui-layout.json"), "{ not json");
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, r.Layout);
        Assert.True(r.Corrupt);
    }

    [Fact]
    public void Load_UnknownValue_DefaultsToFloating_AndFlagsCorrupt()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "ui-layout.json"), """{"layout":"weird"}""");
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, r.Layout);
        Assert.True(r.Corrupt);
    }
}
```

- [ ] **Step 2: 跑红**（类型未定义）。
- [ ] **Step 3: 实现**

```csharp
// src/CadAgent.View/Services/UiLayoutStore.cs
using System.Text.Json;

namespace CadAgent.View.Services;

public enum UiLayout { Floating, Classic }

public sealed record UiLayoutLoadResult(UiLayout Layout, bool Corrupt);

public static class UiLayoutStore
{
    public const string FileName = "ui-layout.json";

    public static string PathOf(string projectDir) => Path.Combine(projectDir, ".cadagent", FileName);

    public static UiLayoutLoadResult Load(string projectDir)
    {
        string p = PathOf(projectDir);
        if (!File.Exists(p)) return new UiLayoutLoadResult(UiLayout.Floating, false);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            string? v = doc.RootElement.TryGetProperty("layout", out var el) && el.ValueKind == JsonValueKind.String
                ? el.GetString() : null;
            return v?.Trim().ToLowerInvariant() switch
            {
                "floating" => new UiLayoutLoadResult(UiLayout.Floating, false),
                "classic" => new UiLayoutLoadResult(UiLayout.Classic, false),
                _ => new UiLayoutLoadResult(UiLayout.Floating, true),
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new UiLayoutLoadResult(UiLayout.Floating, true);
        }
    }

    public static void Save(string projectDir, UiLayout layout)
    {
        string p = PathOf(projectDir);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, JsonSerializer.Serialize(new { layout = layout == UiLayout.Classic ? "classic" : "floating" }));
    }
}
```

- [ ] **Step 4: 跑绿**（4/4）+ 变异（把 Unknown 分支改回 Floating,false → 用例 4 必红）。
- [ ] **Step 5: 提交** `feat(ui): UiLayoutStore——界面布局偏好持久化（缺省浮动/坏 JSON 回退披露）`

---

### Task 3: 无边框窗口壳 + 自绘标题栏

**Files:**
- Modify: `src/CadAgent.View/MainWindow.cs`（构造器：窗口 chrome 属性 + 壳 Grid + 标题栏；`TitleText` 等公开属性）
- Test: `tests/CadAgent.View.Tests/UiFixture.cs`（新，共享夹具）+ `tests/CadAgent.View.Tests/UiShellTests.cs`（新）

**Interfaces:**
- Produces（MainWindow 新增公开成员，测试/后续任务用）：
  - `public Controls.Control? TitleBar { get; }`（Grid：左标题文本 + 右三钮）
  - `public TextBlock? TitleText { get; }`
  - `public Button? WindowMinimizeButton { get; }` / `WindowMaximizeButton` / `WindowCloseButton`
  - 壳结构：`Content = Grid{ Row0: TitleBar(36), Row1: `_layoutHost`(ContentControl) }`（本任务 Row1 暂时放现有 dock，Task 4 改双构建器）
  - `WindowState` 切换方法：`Minimize→WindowState.Minimized`、`Maximize→Maximized/Normal 切换（双击标题栏同）`、`Close→Close()`

- [ ] **Step 1: 建共享夹具 `UiFixture`（镜像 MainWindowHeadlessTests 建窗法）**

```csharp
// tests/CadAgent.View.Tests/UiFixture.cs
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantics; // 如实际命名空间不同按既有测试 using 对齐
using CadAgent.View;
using CadAgent.View.ViewModels;
using Xunit;

namespace CadAgent.View.Tests;

/// <summary>UI 壳类 headless 测试的共享夹具（镜像 MainWindowHeadlessTests 建窗法）。</summary>
internal sealed class UiFixture : IDisposable
{
    public string ProjectDir { get; }
    public string DxfPath { get; }
    public MainViewModel Vm { get; }
    public MainWindow Window { get; }
    private readonly SqliteAuditStore _audit = null!;

    public UiFixture(UiLayout initialLayout = UiLayout.Floating)
    {
        ProjectDir = Path.Combine(Path.GetTempPath(), "cadagent-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(ProjectDir, ".cadagent"));
        CadAgent.View.Services.UiLayoutStore.Save(ProjectDir, initialLayout);
        DxfPath = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Line
            { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(100, 0, 0) }));
        string auditDbPath = Path.Combine(ProjectDir, ".cadagent", "audit.db");
        using (var seed = new SqliteAuditStore(auditDbPath)) { }
        Vm = new MainViewModel(DxfPath, ProjectDir);
        var audit = new SqliteAuditStore(auditDbPath);
        var gate = new SemaphoreSlim(1, 1);
        var identity = new FixedIdentity(new OperatorIdentity("tester", Role.Draw));
        var planVm = new PlanPreviewViewModel(Vm.Session, ProjectDir, audit, identity,
            new RoleChecker(), gate, new FakeLlmClient("""{"steps":[]}"""), LocalProfile());
        var chatVm = new ChatViewModel(Vm.Session, ProjectDir, Vm.SkillDirs, audit, identity, planVm,
            clientOverride: new FakeLlmClient("""{"steps":[]}"""), profileOverride: LocalProfile());
        Window = new MainWindow(Vm, identity, gate, planVm, chat: chatVm);
        Window.Show();
        Dispatcher.UIThread.RunJobs();
    }

    private static ProviderProfile LocalProfile() => new(
        "local", "http://localhost:11434/v1", "fake-model",
        VisionCapable: false, DataPolicy.LocalOnly, new ProfileLimits());

    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    public void Dispose()
    {
        try { Window.Close(); } catch { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(ProjectDir, true); } catch { }
        try { File.Delete(DxfPath); } catch { }
    }
}
```
> **对齐提示**：既有 `FakeLlmClient` 在 `tests/CadAgent.View.Tests/PlanPreviewViewModelTests.cs` 是 `internal sealed class FakeLlmClient : ILlmClient`（同程序集可见，直接复用）；`FixedIdentity`/`LocalProfile` 若与既有类重名，把夹具里的改为私有嵌套或复用既有（如 `PlanPreviewViewModelTests` 中的并非 public——照 MainWindowHeadlessTests 的私有副本写法，命名避免冲突，如 `UiFixedIdentity`/`UiLocalProfile`）。**按实际编译结果改成员名，行为不变**。

- [ ] **Step 2: 写失败测试**（`UiShellTests.cs` 第一批）

```csharp
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace CadAgent.View.Tests;

public class UiShellTests
{
    [AvaloniaFact]
    public void Window_IsBorderless_AndHasCustomTitleBar()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.True(w.ExtendClientAreaToDecorationsHint);
        Assert.NotNull(w.TitleBar);
        Assert.NotNull(w.TitleText);
        Assert.Contains("CadAgent", w.TitleText!.Text);
        Assert.Contains(w.Vm.Title, w.TitleText.Text);
        Assert.NotNull(w.WindowMinimizeButton);
        Assert.NotNull(w.WindowMaximizeButton);
        Assert.NotNull(w.WindowCloseButton);
    }

    [AvaloniaFact]
    public void TitleBar_Buttons_AreWired()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.False(w.WindowCloseButton!.IsEffectivelyEnabled == false);
        // 双击标题栏切换最大化（headless 下 WindowState 可直接读写）
        w.WindowState = Avalonia.Controls.WindowState.Normal;
        w.WindowMaximizeButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Controls.WindowState.Maximized, w.WindowState);
        w.WindowMaximizeButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Controls.WindowState.Normal, w.WindowState);
    }
}
```

- [ ] **Step 3: 跑红**（成员不存在）。
- [ ] **Step 4: 实现（MainWindow 构造器）**

在 `MainWindow` 构造器 `Title = ...; Width = 1200; Height = 800;` 之后加：

```csharp
ExtendClientAreaToDecorationsHint = true;
ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
```

构造器尾部（原 `Content = dock;` 行改为壳）：
```csharp
// ---- 无边框壳：Row0 自绘标题栏(36) + Row1 布局宿主（Task 4 起由 ApplyLayout 装双布局）----
var titleText = new TextBlock
{
    Text = $"CadAgent — {vm.Title}",
    FontSize = 13, FontWeight = FontWeight.SemiBold,
    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0),
    Foreground = (IBrush?)this.FindResource("TextBrush") ?? Brushes.White,
};
TitleText = titleText;
Button WinBtn(string glyph, string tip, Action onClick, string? cls = null)
{
    var b = new Button
    {
        Content = glyph, [ToolTip.TipProperty] = tip, Width = 44, Height = 36,
        Padding = new Thickness(0), MinHeight = 0, CornerRadius = new CornerRadius(0),
        BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    if (cls is not null) b.Classes.Add(cls);
    b.Click += (_, _) => onClick();
    return b;
}
WindowMinimizeButton = WinBtn("─", "最小化", () => WindowState = WindowState.Minimized);
WindowMaximizeButton = WinBtn("▢", "最大化/还原", () => WindowState =
    WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
WindowCloseButton = WinBtn("✕", "关闭", Close, "danger");
var titleSpacer = new Border { HorizontalAlignment = HorizontalAlignment.Stretch };
var titleBtns = new StackPanel { Orientation = Orientation.Horizontal };
titleBtns.Children.Add(WindowMinimizeButton);
titleBtns.Children.Add(WindowMaximizeButton);
titleBtns.Children.Add(WindowCloseButton);
var titleGrid = new Grid();
titleGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
titleGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
Grid.SetColumn(titleSpacer, 0); titleGrid.Children.Add(titleSpacer);
Grid.SetColumn(titleBtns, 1); titleGrid.Children.Add(titleBtns);
titleGrid.Children.Add(titleText); // 标题叠在 star 列左侧
var titleBar = new Border
{
    Height = 36,
    Background = (IBrush?)this.FindResource("SurfaceBrush") ?? Brushes.Black,
    BorderBrush = (IBrush?)this.FindResource("StrokeBrush") ?? Brushes.DimGray,
    BorderThickness = new Thickness(0, 0, 0, 1),
    Child = titleGrid,
};
TitleBar = titleBar;
titleBar.PointerPressed += (_, e) =>
{
    if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { try { BeginMoveDrag(e); } catch { } }
};
titleBar.DoubleTapped += (_, _) => WindowState =
    WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

var layoutHost = new ContentControl();
_layoutHost = layoutHost;
var shell = new Grid();
shell.RowDefinitions.Add(new RowDefinition(new GridLength(36)));
shell.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
Grid.SetRow(titleBar, 0); shell.Children.Add(titleBar);
Grid.SetRow(layoutHost, 1); shell.Children.Add(layoutHost);
Content = shell;
```
（`titleGrid.Children.Add(titleText)` 位置：把 titleText 放在 Grid 第 0 列前——需 `Grid.SetColumn(titleText, 0)`；在 star 列上它与其他子元素重叠但 `titleSpacer` 占满 star 列作拖动热区——文字不挡拖动也可；直接 `Grid.SetColumn(titleText, 0); titleGrid.Children.Add(titleText);`。`_layoutHost` 字段待 Task 4 声明 `private ContentControl? _layoutHost;`，本任务先加。）

原 `Content = dock;` 改为 `layoutHost.Content = dock;`。
字段/属性：`public Control? TitleBar { get; }`、`public TextBlock? TitleText { get; }`、`public Button? WindowMinimizeButton { get; }`、`public Button? WindowMaximizeButton { get; }`、`public Button? WindowCloseButton { get; }`、`private ContentControl? _layoutHost;`。

- [ ] **Step 5: 跑绿**（UiShellTests 2/2）+ 变异（删 `ExtendClientAreaToDecorationsHint=true` → 测试 1 必红，还原）。
- [ ] **Step 6: 提交** `feat(ui): 无边框窗口壳+自绘标题栏（BeginMoveDrag/双击最大化/三窗控钮）`

---

### Task 4: 双布局构建器 + ApplyLayout + ActivatePanel

**Files:**
- Modify: `src/CadAgent.View/MainWindow.cs`
- Test: `tests/CadAgent.View.Tests/UiShellTests.cs`（追加）

**Interfaces:**
- Produces:
  - `public UiLayout CurrentLayout { get; private set; }`（`CadAgent.View.Services.UiLayout`）
  - `public IReadOnlyList<string> PanelTitles { get; }` = `["图层","纠偏","裁定","对话","天读证据","房间候选","设置"]`
  - `public void ActivatePanel(int index)`：经典=切 `LeftTabs` 第 index 项；悬浮=打开第 index 张浮卡（0..6）
  - `public void ApplyLayout(UiLayout layout)`：摘旧布局→重建→挂 `_layoutHost.Content`；`CurrentLayout` 更新；`LeftTabs` 仅经典非 null
  - 面板控件字段（把构造器局部提升为字段）：`_layersPanel/_semanticPanel/_adjudicationPanel/_chatPanel/_deepReadPanel/_roomCandidatePanel/_settingsPanel/_issuesPanel/_auditPanel/_signoffPanel/_toolbar/_statusText`
  - 默认布局：构造器读 `UiLayoutStore.Load(_projectDir)` → 初始 `ApplyLayout(result.Layout)`；`Corrupt` 时错误披露走 `SetPlanError`/状态注记（坏 JSON 不崩）
  - `LeftTabs` 由 get-only 改 `public TabControl? LeftTabs { get; private set; }`

- [ ] **Step 1: 写失败测试**

```csharp
    [AvaloniaFact]
    public void FloatingLayout_IsDefault_HasRailCanvasIsland_NoLeftTabs()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.Equal(CadAgent.View.Services.UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.Equal(new[] { "图层", "纠偏", "裁定", "对话", "天读证据", "房间候选", "设置" }, w.PanelTitles);
        Assert.NotNull(w.RailHost);
        Assert.NotNull(w.FloatingCard);
        Assert.NotNull(w.ToolbarIsland);
        Assert.NotNull(w.StatusPill);
    }

    [AvaloniaFact]
    public void ActivatePanel_Floating_OpensCard_WithThatPanelContent()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(3); // 对话
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.FloatingCard!.IsVisible);
        Assert.Same(w.ChatInput, w.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => string.Equals(t.Name, "ChatInput", StringComparison.Ordinal)) ?? w.ChatInput); // 以实际字段形态为准：断言对话面板进入视觉树
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "对话");
    }

    [AvaloniaFact]
    public void ActivatePanel_Classic_SwitchesTab()
    {
        using var f = new UiFixture(CadAgent.View.Services.UiLayout.Classic);
        var w = f.Window;
        Assert.Equal(CadAgent.View.Services.UiLayout.Classic, w.CurrentLayout);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(7, w.LeftTabs!.ItemCount);
        Assert.Equal(0, w.LeftTabs.SelectedIndex);
        w.ActivatePanel(3);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.LeftTabs.SelectedIndex);
    }

    [AvaloniaFact]
    public void ApplyLayout_Toggles_AndKeepsCanvasInstance()
    {
        using var f = new UiFixture();
        var w = f.Window;
        var canvasBefore = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        w.ApplyLayout(CadAgent.View.Services.UiLayout.Classic);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LeftTabs);
        Assert.Null(w.RailHost);
        w.ApplyLayout(CadAgent.View.Services.UiLayout.Floating);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.LeftTabs);
        Assert.NotNull(w.RailHost);
        var canvasAfter = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        Assert.Same(canvasBefore, canvasAfter); // 画布控件实例复用（不重建）
    }
```

- [ ] **Step 2: 跑红**。
- [ ] **Step 3: 实现（MainWindow 重构骨架）**

1) 构造器把局部变量提升为字段：
```csharp
private Control? _layersPanel, _semanticPanel, _adjudicationPanel, _chatPanel, _deepReadPanel,
    _roomCandidatePanel, _settingsPanel, _issuesPanel, _auditPanel, _signoffPanel;
private StackPanel? _toolbar;
private TextBlock? _statusText;
```
构造器里 `panel` → `_layersPanel`、`semanticPanel` → `_semanticPanel`、`adjudicationPanel` → `_adjudicationPanel`、`chatPanel` → `_chatPanel`、`deepReadPanel` → `_deepReadPanel`、`roomCandidatePanel` → `_roomCandidatePanel`、`settingsPanel` → `_settingsPanel`、`issuesPanel` → `_issuesPanel`、`auditPanel` → `_auditPanel`、`signoffPanel` → `_signoffPanel`、`toolbar` → `_toolbar`（`StackPanel`）、`status` → `_statusText`（注意保留各 public 属性赋值如 `Status = status` 处改引用字段）。
并去掉这些面板容器上的固定尺寸（`panel = new DockPanel { Width = 220 }` → `new DockPanel()`；`issuesPanel` 去 `Width=320`；`auditPanel` 去 `Height=160`；`signoffPanel` 去 `Height=96`）——尺寸改由布局构建器设置。

2) 把现 `dock` 装配段（构造器尾部，从 `var dock = new DockPanel();` 到 `Content = dock;` 之前）搬进新方法 `private DockPanel BuildClassicLayout()`（经典布局原样）：
```csharp
private DockPanel BuildClassicLayout()
{
    _layersPanel!.Width = 220; _issuesPanel!.Width = 320;
    _auditPanel!.Height = 160; _signoffPanel!.Height = 96;
    var tabs = new TabControl { Width = 220 };
    tabs.Items.Add(new TabItem { Header = "图层", Content = _layersPanel });
    tabs.Items.Add(new TabItem { Header = "纠偏", Content = _semanticPanel });
    tabs.Items.Add(new TabItem { Header = "裁定", Content = _adjudicationPanel });
    tabs.Items.Add(new TabItem { Header = "对话", Content = _chatPanel });
    tabs.Items.Add(new TabItem { Header = "天读证据", Content = _deepReadPanel });
    tabs.Items.Add(new TabItem { Header = "房间候选", Content = _roomCandidatePanel });
    tabs.Items.Add(new TabItem { Header = "设置", Content = _settingsPanel });
    LeftTabs = tabs;
    var dock = new DockPanel();
    DockPanel.SetDock(_statusText!, Dock.Bottom); dock.Children.Add(_statusText);
    DockPanel.SetDock(_auditPanel, Dock.Bottom); dock.Children.Add(_auditPanel);
    DockPanel.SetDock(_signoffPanel, Dock.Bottom); dock.Children.Add(_signoffPanel);
    DockPanel.SetDock(_toolbar!, Dock.Top); dock.Children.Add(_toolbar);
    DockPanel.SetDock(tabs, Dock.Left); dock.Children.Add(tabs);
    DockPanel.SetDock(_issuesPanel, Dock.Right); dock.Children.Add(_issuesPanel);
    if (StateNote is not null) { DockPanel.SetDock(StateNote, Dock.Bottom); dock.Children.Add(StateNote); }
    dock.Children.Add(_canvasControl); // LastChildFill
    return dock;
}
```
（注：`tabs` 每次重建新的 TabControl；切经典→悬浮必须先把旧 tabs 里 TabItem.Content 置 null，见 Detach。）

3) 新方法 `private Grid BuildFloatingLayout()`（本任务先给骨架，交互在 T5/T6 完善）：
```csharp
public Border? RailHost { get; private set; }
public Border? FloatingCard { get; private set; }
public Border? ToolbarIsland { get; private set; }
public Border? StatusPill { get; private set; }
private Control? _floatCardContentHost; // 面板内容宿主（ContentControl）
private TextBlock? _floatCardTitle;
private int _openPage = 0; // 悬浮默开展示第 0 页（图层），与经典默认选中一致

private Grid BuildFloatingLayout()
{
    var root = new Grid(); // 画布铺满，overlay 全部叠在其上
    _canvasControl.Margin = new Thickness(0);
    root.Children.Add(_canvasControl);

    // rail：52px 常驻左轨（上 7 + 下 3 问题/签核/审计）——按钮构建见 T5
    RailHost = BuildRail(out _); // T4 先建骨架：ToggleButton 列表
    root.Children.Add(RailHost);

    // 浮卡（overlay 左贴 rail）
    FloatingCard = BuildFloatCard(out _floatCardTitle, out _floatCardContentHost);
    root.Children.Add(FloatingCard);

    // 工具岛（T6 完善）与状态浮签
    ToolbarIsland = BuildIsland();
    root.Children.Add(ToolbarIsland);
    StatusPill = BuildStatusPill();
    root.Children.Add(StatusPill);

    ShowCard(_openPage);
    return root;
}
```
T4 只需最小可编译实现（占位：`ShowCard(page)` 设 `_floatCardContentHost = content`、`_floatCardTitle` 文本、`FloatingCard.IsVisible=true`）。`BuildRail/BuildFloatCard/BuildIsland/BuildStatusPill/ShowCard` 的方法体在 T4 先给最小版（rail=10 个 Button 挂 `Click→OpenFromRail(i)`；island=包含 `_toolbar` 的 Border；statusPill=含 `_statusText` 的 Border）——完整交互 T5/T6 收。

4) `DetachLayout()` + `ApplyLayout(UiLayout)`：
```csharp
private void DetachLayout()
{
    if (_layoutHost?.Content is DockPanel old)
    {
        old.Children.Clear();
        LeftTabs = null;
    }
    if (_floatCardContentHost is ContentControl cc) cc.Content = null;
    _floatCardContentHost = null;
    if (FloatingCard is not null) { FloatingCard.IsVisible = false; }
    RailHost = null; FloatingCard = null; ToolbarIsland = null; StatusPill = null;
    _layoutHost!.Content = null;
}

public void ApplyLayout(UiLayout layout)
{
    DetachLayout();
    CurrentLayout = layout;
    _layoutHost!.Content = layout == UiLayout.Classic ? BuildClassicLayout() : BuildFloatingLayout();
}
```
注意：经典布局里 tabs 的 TabItem.Content 在 `old.Children.Clear()` 后仍会持有面板子级——`DetachLayout` 必须先把 tabs 里 TabItem.Content 置 null 再清：
```csharp
if (_layoutHost?.Content is DockPanel old)
{
    if (LeftTabs is not null)
    {
        foreach (var ti in LeftTabs.Items.OfType<TabItem>()) ti.Content = null;
        LeftTabs.Items.Clear();
    }
    old.Children.Clear();
    LeftTabs = null;
}
```
5) 构造器尾部原 `Content = dock;` 替换为：
```csharp
var initial = CadAgent.View.Services.UiLayoutStore.Load(_projectDir);
_layoutHost = new ContentControl();
...
ApplyLayout(initial.Layout);
if (initial.Corrupt) SetPlanError("界面布局配置文件损坏，已回退为悬浮布局（ui-layout.json）");
```
（`SetPlanError` 存在（MainWindow 既有）——若此刻 plan UI 未挂，可改 `_stateNote` 追加文案；选既有安全通道，实现时对齐。）

6) `ActivatePanel`：
```csharp
public void ActivatePanel(int index)
{
    if (CurrentLayout == UiLayout.Classic)
    {
        if (LeftTabs is not null && index >= 0 && index < LeftTabs.ItemCount) LeftTabs.SelectedIndex = index;
        return;
    }
    ShowCard(index); // T5 起含开合/互斥/钉住口径
}

// T4 最小可编译版（T5 完整实现交互/钉住/关闭）：
public void OpenFromRail(int page) => ShowCard(page);
public void CloseCard() { OpenCardPage = null; if (FloatingCard is not null) FloatingCard.IsVisible = false; if (_floatCardContentHost is ContentControl cc) cc.Content = null; }

public IReadOnlyList<string> PanelTitles { get; } =
    new[] { "图层", "纠偏", "裁定", "对话", "天读证据", "房间候选", "设置" };
```
（`ActivatePanel` 在悬浮下只对 0..6 有意义——T5 扩展 7..9。）

- [ ] **Step 4: 跑绿**（UiShellTests 6/6 目标含 T3 两条）+ 跑 View 全程序集记录现状（预期既有 41 处 LeftTabs 失败——T8 适配；本任务不追它们）。
- [ ] **Step 5: 提交** `feat(ui): 双布局构建器+ApplyLayout+ActivatePanel（悬浮默认/经典回滚，画布实例复用）`

---

### Task 5: Rail + 浮卡开合/钉住/互斥/Esc/外点/动画

**Files:**
- Modify: `src/CadAgent.View/MainWindow.cs`
- Test: `tests/CadAgent.View.Tests/UiShellTests.cs`（追加）

**Interfaces:**
- Produces:
  - `public int? OpenCardPage { get; }`（悬浮未钉浮卡当前页或 null）
  - `public int? PinnedPage { get; }`
  - `public bool IsCardOpen(int page)`
  - `public void OpenFromRail(int page)` / `public void CloseCard()` / `public void PinToggle()` / `internal void RaiseEscForTest()`（Esc 处理与 `HandleEsc` 同一函数）
  - 交互：rail 点击开/关/换卡（同屏一未钉浮卡互斥）；`钉住` → 固定侧栏 + `Canvas` 左让位（`_canvasControl.Margin.Left = 52 + 360`）、取消钉住→回悬浮；Esc 关未钉浮卡；点画布空白（未钉时）收起——用 `_canvasControl.PointerPressed` 或 canvas 的 ToolClickHandler 前拦（**要与工具点击不冲突**：仅当 `OpenCardPage is not null` 且未钉且该次点击未命中图元？——简化：浮卡可见时点画布任意处先收起卡并消费本次点击（`Eat`）——`OnCanvasToolClick` 开头 `if (TryCloseFloatCardOnCanvasClick()) return true;`：仅未钉浮卡开时收起并消费，不执行绘图（用户下一击再画））。

- [ ] **Step 1: 写失败测试**

```csharp
    [AvaloniaFact]
    public void RailClick_OpensCard_DoesNotShrinkCanvas()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.CloseCard(); // 先关掉默认图层卡
        Dispatcher.UIThread.RunJobs();
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        var before = canvas.Bounds;
        Assert.False(w.FloatingCard!.IsVisible);
        w.OpenFromRail(3); // 点 rail「对话」
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.FloatingCard.IsVisible);
        Assert.Equal(3, w.OpenCardPage);
        Assert.Equal(before.Width, canvas.Bounds.Width, 2); // 不挤压
        Assert.Equal(before.Height, canvas.Bounds.Height, 2);
    }

    [AvaloniaFact]
    public void RailClick_SameTwice_TogglesClosed_OtherReplaces()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        w.OpenFromRail(4); Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, w.OpenCardPage); // 换卡
        w.OpenFromRail(4); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard!.IsVisible);
    }

    [AvaloniaFact]
    public void Pin_ShrinksCanvasLeft_AndUnpinRestores()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        double before = canvas.Bounds.Width;
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.True(canvas.Bounds.Width < before - 300); // 左让位 ~52+360
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(before, canvas.Bounds.Width, 2);
    }

    [AvaloniaFact]
    public void Esc_ClosesUnpinnedCard_NotPinned()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        w.RaiseEscForTest(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        w.OpenFromRail(3); w.PinToggle(); Dispatcher.UIThread.RunJobs();
        w.RaiseEscForTest(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage); // 钉住卡 Esc 不关
    }

    [AvaloniaFact]
    public void CanvasClick_ClosesUnpinnedCard_ButNotPinned()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        w.Canvas!.ToolClickHandler!(0, 0); // 等价点画布
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
    }
```
> 注：`RaiseEscForTest()` 可在 MainWindow 提供一个 `internal void RaiseEscForTest()` → 调公共处理 `HandleEsc()`（`KeyDown` 处理体同一函数）——headless 无焦点按键可靠通道。

- [ ] **Step 2: 跑红**。
- [ ] **Step 3: 实现**（要点，全部在 MainWindow）：
  - 状态字段：`public int? OpenCardPage { get; private set; } public int? PinnedPage { get; private set; }`
  - `OpenFromRail(int page)`：`if (PinnedPage == page) { Unpin(); return; } if (OpenCardPage == page) { CloseCard(); return; } ShowCard(page);`
  - `ShowCard(int page)`：设 `OpenCardPage = page`；`_floatCardTitle!.Text = PageTitle(page)`；`(_floatCardContentHost as ContentControl)!.Content = PanelContent(page)`；`FloatingCard!.IsVisible = true; FloatingCard.Opacity = 1;`；`OffsetZero()`（`RenderTransform = new TranslateTransform(0,0)`）；若 PinnedPage 有值且 != page：钉住卡保留 ⚠️ —— 为控复杂度，**裁定：钉住互斥=开另一页浮卡时自动取消前一页钉住（钉住只保留一页；旧钉住页回滚为关闭）**（在计划台账记 Ruling；若实现要保住 spec 双卡，可在下轮升级）。`CloseCard()`：`OpenCardPage=null; FloatingCard.IsVisible=false; content=null;`。
  
  ⚠️ **与 spec 的取舍**：spec §4 写「钉住互斥（一屏一钉；钉 A 时开 B 浮卡允许浮在画布上）」——本任务先实现**单卡模型**（同一时刻仅 1 张卡：浮或钉），开 B 浮卡时自动取消 A 钉住；spec 的"双卡并行"作为后续增强（记入台账 deferred）。若实现者做双卡更顺手可自行实现双卡（pinnedContentHost + floatContentHost 两个 ContentControl），测试以可观察行为为准（Pin_ShrinksCanvasLeft_AndUnpinRestores / RailClick 用例不依赖双卡）。

  - `PinToggle()`：若 `OpenCardPage is int p` 且 `PinnedPage is null`：`PinnedPage = p; OpenCardPage = null;` → 钉住卡内容=该页；`FloatingCard` 变为**贴边固定栏**（同一边框控件）——实现：`FloatingCard.Margin = new Thickness(52, 8, 0, 8)` 且 `HorizontalAlignment=Left`、`_canvasControl.Margin = new Thickness(52 + 360, 0, 0, 0)`；`VerticalAlignment=Stretch`。若 `PinnedPage is not null`：取消：`PinnedPage = null; _canvasControl.Margin = new Thickness(0);`、`OpenCardPage = p;`（回到悬浮态）——**同一控件 FloatingCard 同时承载浮/钉两态**（IsVisible 保持 true）。
  - 动画：给 `FloatingCard` 配 `Transitions`（`OpacityTransition(200ms OutCubic)` + `TransformOperationsTransition` 或对 RenderTransform 的 Transitions），`ShowCard` 从 `TranslateTransform(-16,0)` + Opacity 0 起，`Dispatcher.UIThread.Post` 一次后置 0/1（或直接设目标值依赖 Transitions 过渡）。
  - Esc：MainWindow `KeyDown += (_, e) => { if (e.Key == Key.Escape && HandleEsc()) e.Handled = true; };`；`internal bool HandleEsc()`：`if (OpenCardPage is not null) { CloseCard(); return true; } return false;`；`internal void RaiseEscForTest() => HandleEsc();`
  - 画布点击：在 `OnCanvasToolClick` 最前（`if (_editBusy...)` 之后）加：`if (CurrentLayout == UiLayout.Floating && OpenCardPage is not null && PinnedPage is null) { CloseCard(); return true; }`（消费这一击，不画图）。
  - `PanelContent(page)`：0..6 → 7 面板；7→`_issuesPanel` 8→`_auditPanel` 9→`_signoffPanel`（T5 里 rail 的 10 项都可用）。
  - 公共插槽方法供测试断言视觉树：可选。

- [ ] **Step 4: 跑绿**（UiShellTests 全部新增 5 条）+ 变异（把 `OpenFromRail` 里 `OpenCardPage == page` 分支删掉 → toggles 用例红）。
- [ ] **Step 5: 提交** `feat(ui): 悬浮卡开合/钉住让位/Esc/画布点击收起（RenderTransform 动画）`

---

### Task 6: 工具岛 + 绘制抽屉 + 中文统一

**Files:**
- Modify: `src/CadAgent.View/MainWindow.cs`
- Test: `tests/CadAgent.View.Tests/UiShellTests.cs`（追加）

**Interfaces:**
- Produces：
  - 工具按钮全中文（`Tool("选择", EditTool.Select…)`、`直线/文字/移动/删除/改图层/插入块/改文字/撤销/子图元`）——**直线/矩形/多段线三个绘制工具收进下拉抽屉**；
  - `private readonly Button? _drawSplitButton; public Button? DrawToolButton { get; }`（主按钮显示上次所选绘制工具：默认「直线」）；抽屉 `public Border? DrawToolDrawer { get; }`（含 直线/多段线/矩形 三选项按钮 `DrawLineOption/DrawPolylineOption/DrawRectOption` 或按内容文本查询）；
  - `private EditTool _lastDrawTool = EditTool.Line;`；`DrawToolButton.Content = DrawToolLabel(_lastDrawTool)`；点主按钮→激活上次绘制工具；点 ▾（`DrawToolChevronButton`）→ 开合抽屉；选项点击→`SetActiveTool` + `_lastDrawTool=…` + 更新主按钮文字 + 关抽屉。
  - 中文属性输入 watermark：`EditTextInput.Watermark="文字内容"`、`EditBlockInput.Watermark="块名"`（字高/缩放/旋转已中文；`旋转°` 保留）。
  - 工具岛结构：`ToolbarIsland = Border{ 圆角12 + SurfaceBrush + BoxShadow(0,8,24,0,#000 0.45A) + 内 StackPanel: [行1: _toolbar], [行2: _toolbarInputs], 折叠把手按钮 `_islandFoldButton`(切换 `_islandBody.IsVisible`） }`。
    需把现有输入控件（textInput/blockInput/heightInput/scaleInput/rotationInput/layerSelector）从 `_toolbar` 拆出另一行：新建 `_toolbarInputs` StackPanel（水平），把这些控件加它而非 `_toolbar`（经典布局把两行叠放：`BuildClassicLayout` 里把 `_toolbar` 与 `_toolbarInputs` 放进一个 Vertical StackPanel 作为顶栏——**经典布局的工具栏仍是两行**）。
  - 折叠：`public bool IslandBodyVisible`/`ToggleIslandFold()` + 测试可达 `FoldIslandButton`。

- [ ] **Step 1: 写失败测试**

```csharp
    [AvaloniaFact]
    public void Toolbar_AllChinese_Labels_And_DrawerContainsThreeDrawTools()
    {
        using var f = new UiFixture();
        var w = f.Window;
        var texts = w.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).Where(t => t is not null).ToList();
        foreach (var zh in new[] { "选择", "文字", "移动", "删除", "改图层", "插入块", "改文字", "撤销", "子图元" })
            Assert.Contains(zh, texts);
        // 旧英文与独立绘制按钮不再出现
        foreach (var en in new[] { "Select", "Line", "ChangeLayer", "InsertBlock", "Undo" })
            Assert.DoesNotContain(en, texts);
        Assert.Equal("直线", w.DrawToolButton!.Content);
        Assert.NotNull(w.DrawToolDrawer);
        var opts = w.DrawToolDrawer!.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).ToList();
        Assert.Contains("直线", opts);
        Assert.Contains("多段线", opts);
        Assert.Contains("矩形", opts);
    }

    [AvaloniaFact]
    public void Drawer_PickPolyline_ActivatesTool_AndSplitShowsLastTool()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ShowDrawToolDrawer(true);
        w.PickDrawTool(EditTool.Polyline); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Polyline, w.Edit!.ActiveTool);
        Assert.Equal("多段线", w.DrawToolButton!.Content);
        w.ShowDrawToolDrawer(true);
        w.PickDrawTool(EditTool.Rect); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Rect, w.Edit.ActiveTool);
        Assert.Equal("矩形", w.DrawToolButton.Content);
        w.ShowDrawToolDrawer(true);
        w.PickDrawTool(EditTool.Line); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Line, w.Edit.ActiveTool);
        Assert.Equal("直线", w.DrawToolButton.Content);
    }
```
（`w.Edit` 是既有公开属性 EditViewModel 吗？——是 `Edit`（MainWindow 既有）。若名为其它按实际对齐。）

- [ ] **Step 2: 跑红**。
- [ ] **Step 3: 实现**：
  - 工具按钮中文改造（`Tool(...)` 调用与 `delete/undo/子图元` 按钮标签，保持各 `Button` 引用与既有字段：`DeleteButton`、`UndoButton`、`SubEntityToggle` 等名字不变只改 Content）。
  - 抽屉组：`var drawGroup = new StackPanel { Orientation = Horizontal };` 内放 `DrawToolButton`（Click → `SetActiveTool(_lastDrawTool)`；`ToolTip` 说明）+ `DrawToolChevronButton`（"▾"，Click → `ShowDrawToolDrawer(!drawerOpen)`）；抽屉本体 `DrawToolDrawer = new Border{...}` 挂 overlay（`ToolbarIsland` 或 floating root 顶端，绝对定位在按钮下方）；三个选项按钮（Click → `PickDrawTool(EditTool.Line/Polyline/Rect)` → `SetActiveTool` + 更新主按钮文字 + 关抽屉）。`PickDrawTool(EditTool t)`：`_lastDrawTool = t; DrawToolButton.Content = Label(t); SetActiveTool(t); ShowDrawToolDrawer(false);`。
  - 原独立 `Tool("矩形", EditTool.Rect…)` 与 `Tool("多段线", EditTool.Polyline…)` 调用删除（改由抽屉承载）；`Tool("Line",…)` 删除（抽屉主按钮承载）；保留 `Select/Text/Move/…` 中文按钮。
  - 输入行拆分：`_toolbarInputs = new StackPanel{Orientation=Horizontal}` 放 textInput/blockInput/heightInput/scaleInput/rotationInput/layerSelector/editError？—— `editError` 保留在 `_toolbar` 或岛第二行末尾；实现按现有顺序把"最后 6 个输入控件"移入 `_toolbarInputs`。经典布局顶栏= `var top = new VerticalStackPanel? -> StackPanel{ _toolbar, _toolbarInputs }`，Dock.Top 加 top。
  - 画布顶行需给 island 留 top margin：island 用 `HorizontalAlignment=Center, VerticalAlignment=Top, Margin=new Thickness(0,8,0,0)`；overlay z 高于 canvas。
  - Island 折叠：`_islandBody = StackPanel{ _toolbar, _toolbarInputs }`；`_islandFoldButton` 是 island 右上小按钮（or 在 Body 外侧行）→ `_islandBody.IsVisible = !_islandBody.IsVisible`；测试 `FoldIslandButton` 公开；断言 toggle。
- [ ] **Step 4: 跑绿**（2 条）+ 变异（把 `PickDrawTool` 里更新主按钮文字删掉 → 用例 2 必红）。
- [ ] **Step 5: 提交** `feat(ui): 工具岛——全中文工具/输入标签 + 绘制工具下拉抽屉（主按钮显示上次所选）`

---

### Task 7: 设置「界面布局」回滚项 + 即时切换 + 持久化

**Files:**
- Modify: `src/CadAgent.View/MainWindow.cs`（设置面板构建块 ~1285-1570 区 + `settings` 区）
- Test: `tests/CadAgent.View.Tests/UiShellTests.cs`（追加）

**Interfaces:**
- Produces：
  - 设置面板新增「界面布局」小节：`ComboBox LayoutCombo`（项：「悬浮布局（默认）」「经典布局（回滚）」）或两个 RadioButton——`public ComboBox? LayoutCombo { get; }`；选中变化 → `UiLayoutStore.Save(_projectDir, layout)` + `ApplyLayout(layout)`（即时）；保存抛异常 → `SetSettingsError`/设置错误行（既有错误行变量）明文披露不崩。
  - 初始选中=启动读到的布局。
  - 公开便捷方法 `public void SetLayoutForTest(UiLayout layout)`（测试与下拉同一路径：保存+ApplyLayout）。

- [ ] **Step 1: 写失败测试**

```csharp
    [AvaloniaFact]
    public void Settings_ChangeLayout_AppliesImmediately_AndPersists()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LayoutCombo);
        w.SetLayoutForTest(CadAgent.View.Services.UiLayout.Classic);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(CadAgent.View.Services.UiLayout.Classic, w.CurrentLayout);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(CadAgent.View.Services.UiLayout.Classic, CadAgent.View.Services.UiLayoutStore.Load(f.ProjectDir).Layout);
        w.SetLayoutForTest(CadAgent.View.Services.UiLayout.Floating);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(CadAgent.View.Services.UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.Equal(CadAgent.View.Services.UiLayout.Floating, CadAgent.View.Services.UiLayoutStore.Load(f.ProjectDir).Layout);
    }

    [AvaloniaFact]
    public void Restart_ReadsPersistedClassic()
    {
        using var f = new UiFixture(CadAgent.View.Services.UiLayout.Classic);
        Assert.Equal(CadAgent.View.Services.UiLayout.Classic, f.Window.CurrentLayout);
        Assert.NotNull(f.Window.LeftTabs);
    }
```
（`f.ProjectDir` 需在 UiFixture 公开——已在夹具里。）

- [ ] **Step 2: 跑红**。
- [ ] **Step 3: 实现**（在设置面板构建代码 `settingsSections` 里加「界面布局」区块）：

```csharp
var layoutHeader = new TextBlock { Text = "界面布局", FontWeight = FontWeight.Bold, Margin = new Thickness(0, 8, 0, 2) };
var layoutCombo = new ComboBox { ItemsSource = new[] { "悬浮布局（默认）", "经典布局（回滚）" }, Width = 220 };
layoutCombo.SelectedIndex = CurrentLayout == UiLayout.Classic ? 1 : 0;
layoutCombo.SelectionChanged += (_, _) =>
{
    try
    {
        var target = layoutCombo.SelectedIndex == 1 ? UiLayout.Classic : UiLayout.Floating;
        if (target != CurrentLayout) SetLayoutForTest(target);
    }
    catch (Exception ex) { /* 既有设置错误行通道 */ settingsError.Text = ex.Message; }
};
LayoutCombo = layoutCombo;
settingsSections.Children.Add(layoutHeader);
settingsSections.Children.Add(layoutCombo);
```
`SetLayoutForTest(UiLayout layout)`：
```csharp
public void SetLayoutForTest(UiLayout layout)
{
    UiLayoutStore.Save(_projectDir, layout);
    ApplyLayout(layout);
}
```
（Combo 的 SelectedIndex 初始化不要触发保存——SelectionChanged 挂接放在设索引之后；切换后 ApplyLayout 重建布局不动 settings 控件实例自身…… ApplyLayout 只重建底层布局树，settings 面板控件仍在 `_settingsPanel` 里被带入新布局，不会销毁控件——`layoutCombo.SelectedIndex` 在 ApplyLayout 后仍有效。⚠️ 注意：即时切换时 `settingsPanel` 本身被换宿主（经典→悬浮），但其子控件不受影响。）

- [ ] **Step 4: 跑绿**（2 条）+ 变异（把 `SetLayoutForTest` 里 Save 行删掉 → 持久化断言红）。
- [ ] **Step 5: 提交** `feat(ui): 设置面板「界面布局」——悬浮/经典即时切换+持久化（UiLayoutStore）`

---

### Task 8: 测试适配（41 处 LeftTabs + 旧文本断言）+ 全程序集绿

**Files:**
- Modify: `tests/CadAgent.View.Tests/ChatPanelHeadlessTests.cs`
- Modify: `tests/CadAgent.View.Tests/DeepReadPanelHeadlessTests.cs`
- Modify: `tests/CadAgent.View.Tests/MainWindowHeadlessTests.cs`
- Modify: `tests/CadAgent.View.Tests/MakeRoomUiTests.cs`
- Modify: `tests/CadAgent.View.Tests/RoomCandidatePanelHeadlessTests.cs`
- Modify: `tests/CadAgent.View.Tests/SemanticAdjudicationPanelHeadlessTests.cs`
- Modify: `tests/CadAgent.View.Tests/IntegrationHeadlessTests.cs`（按钮计数/文案断言同步）
- Test: 全 `CadAgent.View.Tests` 程序集

**步骤（机械替换，按 grep 实际位置逐条改）：**

- [ ] **Step 1:** 全局替换 `window.LeftTabs!.SelectedIndex = N;` / `window.LeftTabs.SelectedIndex = N;`（N=0..6）→ `window.ActivatePanel(N);`（用 `for`/`grep` 辅助 —— 注意 `window.LeftTabs` 可能为 null 断言位不在此列）。
- [ ] **Step 2:** 断言 Tab 标题/ItemCount 的用例改写：
  - `ChatPanelHeadlessTests.cs:82-83` `Assert.Equal("对话", ((TabItem)window.LeftTabs.Items[3]!).Header); ...` → `Assert.Equal("对话", window.PanelTitles[3]); Assert.Equal("设置", window.PanelTitles[6]);`
  - `ChatPanelHeadlessTests.cs:104` `headers = window.LeftTabs!.Items.OfType<TabItem>()` → `window.PanelTitles`
  - `DeepReadPanelHeadlessTests.cs:154-156` → `Assert.Equal(7, w.PanelTitles.Count); Assert.Equal("天读证据", w.PanelTitles[4]); w.ActivatePanel(4);`
  - `SemanticAdjudicationPanelHeadlessTests.cs:154-172` `LeftTabs_Build_SevenTabs_LayersDefault` → 改为「悬浮默认：PanelTitles 7 项顺序正确 + 默认卡片=图层（ActivatePanel(0) 可开/或无卡）」，并**新增**一条经典模式断言：`using var f = new UiFixture(UiLayout.Classic); Assert.Equal(7, window.LeftTabs!.ItemCount); headers match PanelTitles; SelectedIndex 默认 0`。
  - `ChatPanelHeadlessTests` 其它 `LeftTabs` 断言行按同规则改 `PanelTitles`/`ActivatePanel`。
- [ ] **Step 3:** 工具文案/计数断言：`IntegrationHeadlessTests` 里涉及工具按钮文案/数量的断言（旧 `"Select"`/`"Line"`/`矩形`/`多段线` 等）按 Task 6 新文案与新数量同步；`MainWindowHeadlessTests` 里如断言了旧工具栏文本同理。
- [ ] **Step 4:** 全程序集跑：`dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --nologo -v q` → 全绿（基线 826 通过 / 0 失败 / 4 跳过 + 本切片新增用例全部通过）。若有测试语义与新设计冲突（如断言默认有 LeftTabs）按 spec 改测试并在报告列出每条改动理由。
- [ ] **Step 5: 提交** `test(view): UI 重设计后测试适配——LeftTabs→ActivatePanel/PanelTitles 与工具文案断言同步`

---

### Task 9: 真机验收 + 证据归档

**Files:**
- Evidence: `outputs/ui-redesign-acceptance/`（截图/记录，不入 git）

- [ ] **Step 1:** 重建：`dotnet build src/CadAgent.View/CadAgent.View.csproj -v q`（若有 GUI 运行锁 exe 先停）。
- [ ] **Step 2:** 起 GUI 于真标本（`--drawing "E:\随机任务 ·Qoder·\outputs\tarch-elec\16#1116_t3.dwg"` 或先前 work/ 副本），逐项截图：
  - ① 无边框标题栏 + 画布铺满（起始态）
  - ② 点 rail「对话」→ 浮卡滑出（不挤压画布）
  - ③ 点「钉住」→ 画布左让位
  - ④ 工具岛：中文字样 + 「直线 ▾」抽屉展开（三选项）
  - ⑤ 设置面板「界面布局」下拉 → 切「经典布局（回滚）」→ 截图（旧 DockPanel 结构回来）→ 切回悬浮
  - ⑥ 标题栏拖动/最大化（手动或脚本）
- [ ] **Step 3:** 关 GUI、`git status` 干净；证据落 `outputs/ui-redesign-acceptance/` 并在交付说明登记（不入 git）。

---

## Self-Review 备注

- Spec 覆盖：§2 设计系统→T1；§3 无边框/标题栏→T3；§4 悬浮骨架/浮卡/钉住/Esc/动画→T4/T5；工具岛+抽屉+中文→T6；§5 回滚→T2/T7；§6 测试→T1-T8；真机→T9。无缺口。
- 已知取舍（T5）：钉住双卡并行（spec §4 括号）在计划里先做单卡模型（开 B 浮卡自动取消 A 钉住），测试不依赖双卡——如需双卡作为后续增强。
- 命名一致性：`UiLayout`/`UiLayoutStore`/`ActivatePanel`/`ApplyLayout`/`PanelTitles`/`CurrentLayout`/`OpenCardPage`/`PinnedPage`/`OpenFromRail`/`PinToggle`/`CloseCard`/`DrawToolButton`/`DrawToolDrawer`/`PickDrawTool`/`ShowDrawToolDrawer`/`LayoutCombo`/`SetLayoutForTest` 全计划同名。
- 待实现对齐的既有成员名（步骤已注明）：`Edit` 属性名、`SetPlanError`/设置错误行变量名、`FakeLlmClient` 可见性、`_canvasControl` 访问方式。
