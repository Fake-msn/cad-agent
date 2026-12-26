# 设计：UI 重设计——无边框画布 + 悬浮面板 + 设计系统

日期：2026-12-26
状态：brainstorming 定稿（六问全 A + 设置保留回滚选项），含版式稿
版式稿：`outputs/ui-redesign-mockup/preview.png`（源 `index.html`；真实现遵照其布局语汇）

## 0. 背景与目标

主窗口是固定栅格（左 220px TabControl 7 Tab / 右 320px 问题清单 / 底 96+160px 签核审计 /
顶工具条），画布只是 LastChildFill 剩余区，控件挤在一起、未做系统样式。目标：**画布无边框
铺满 + 面板按需悬浮 + 统一设计系统**，并在设置里保留一键回滚到经典布局。

技术栈事实（非 WPF/WinForms）：**Avalonia 11.3.2 Fluent**；UI 为 code-only（无 App.axaml），
`App.cs` 与 `tests/CadAgent.View.Tests/HeadlessTestApp.cs` 均 `Styles.Add(new FluentTheme())`。

## 1. 已定分叉（六问全 A）+ 追加

| # | 分叉 | 裁定 |
|---|---|---|
| Q1 | 总布局骨架 | **A. 画布铺满 + 左图标轨 + 同窗悬浮层** |
| Q2 | 悬浮机制 | **A. 同窗 overlay 层**（非 Popup/独立窗） |
| Q3 | 钉住语义 | **A. 不钉=纯悬浮不挤压；钉住=贴边固定栏（画布让位）** |
| Q4 | 工具栏/问题/签核/审计/状态 | **A. 全部并入悬浮体系**（工具岛/浮卡/状态浮签） |
| Q5 | 设计系统与主题 | **A. 深色单主题 + 自研轻量设计系统（令牌+ControlTheme）** |
| Q6 | 范围 | **A. 一次做全一个切片** |
| 追加 | 回滚 | **设置面板保留「界面布局」切换**：悬浮（默认）/经典栅格（回滚），即时生效+持久化 |

## 2. 设计系统（新 `Themes/` 资源字典）

- `src/CadAgent.View/Themes/DesignTokens.axaml`（ResourceDictionary）：
  - 色板：canvas `#0A0C10` / bg `#0E1116` / surface `#151A21` / surface2 `#1B222C` /
    stroke `#2A3340` / text `#E6EDF3` / textDim `#8B98A5` / primary `#3B82F6` /
    success `#22C55E` / warning `#F59E0B` / danger `#EF4444`
  - 圆角 8/12；间距 4/8/12/16；字阶 11/12/13/15（FontSize）。
  - 一律 `StaticResource` 引用（无运行时换主题）。
- `src/CadAgent.View/Themes/Controls.axaml`：ControlTheme/Style 覆盖常用控件——
  Button（默认/主色/危险/幽灵）、TextBox、ComboBox、CheckBox、ListBoxItem、TabItem（经典模式用）；
  统一悬停/按下/聚焦态。**不用 `DropShadowEffect`**（浮卡阴影用 Border `BoxShadow` 轻量实现）。
- 挂载：`App.cs` Initialize 挂（FluentTheme + 设计系统）；`HeadlessTestApp.cs` 同步挂；
  不改任何控件公开 API/事件/命名。
- 浮卡自绘部分用 `Classes` 语义类（如 `hoverable`）+ 内联令牌样式（`StaticResource` 引用）。

## 3. 无边框窗口 + 自绘标题栏

- `Window.ExtendClientAreaToDecorationsHint = true` + `ExtendClientAreaChromeHints = NoChrome`：
  保留系统级缩放/贴靠/最大化命中区（不自绘 WM 命中测试）。
- 自绘标题栏高 36（Row0，半透明 surface 叠在画布顶）：左=「CadAgent — <图纸名>」；
  右=窗控三钮（最小化/最大化/关闭），按钮用模板样式（hover 高亮、关闭红底）。
- 拖动：标题栏 PointerPressed → `BeginMoveDrag`；双击 → 最大化/还原切换。
- 最小化/最大化/关闭在 headless 只断言存在与绑定，不真调窗口状态。

## 4. 悬浮层骨架（单 Grid 根，双布局共用同一批面板控件实例）

```
Window.Content = Grid (root)
 ├ Row0 标题栏 (36px)
 └ Row1 Grid:
     ├ Canvas（100% 铺满；钉住时仅 Canvas.Margin.Left = RailW + PanelW 让位一次）
     ├ 左 Rail（52px 常驻；上组 7 面板 + 分隔 + 下组 问题/签核/审计；短标签+ToolTip）
     ├ Overlay Host（横跨 Row1）：
     │    ├ 面板浮卡（宽 340–420，左贴 rail + 8；RenderTransform 位移 + Opacity 动画）
     │    ├ 顶部悬浮工具岛（圆角浮条，两行：幅面 ComboBox+工具钮；属性输入组；可折叠小把手）
     │    └ 右下角状态浮签（render items｜Zoom｜幅面｜只读警示）+ 左下项目浮签
     └ 经典布局容器（回滚模式替换为现 DockPanel 结构，含 LeftTabs）
```

- **面板清单**：左组 7（图层/纠偏/裁定/对话/天读证据/房间候选/设置）+ 下组 3（问题/签核/审计）；
  面板内容=既有控件树（内容构造代码不动，只换宿主容器）。浮卡宽：对话/问题清单 360，其余 340。
- **开/关**：点 rail 项 → 浮卡滑入（画布不动不挤压）；再点同项 / 点画布空白（仅未钉时）/ Esc → 收起
  （Esc = 窗口级 KeyDown，若有未钉浮卡则收起之，不拦截其他处理）；切换他项 → 直接换卡（同一浮卡位）。
  未钉浮卡同屏仅 1 个（互斥）。
- **钉住**：卡头「钉住」chip → 该面板成固定左侧栏：`Canvas.Margin.Left = 52 + 卡宽`（一次性让位，不做宽度动画），
  再点「取消钉住」→ 恢复悬浮态。钉住互斥（一屏一钉；钉 A 时开 B 浮卡允许浮在画布上）。
- **工具岛**：语言统一为中文（与浮卡/面板用词一致）：选择/文字/移动/删除/改图层/插入块/改文字/撤销/子图元；
  属性输入提示中文（文字内容/字高/块名/缩放/旋转）。**绘制工具收进一个下拉抽屉（split 按钮）**：
  主按钮显示"上一次绘制所选工具"（默认「直线」；会话内记忆），右侧 ▾ 打开抽屉列出 直线/多段线/矩形，
  选中即激活该工具并更新主按钮文字。第 1 行=幅面选择器 + 工具钮；第 2 行=属性输入组；右上角折叠把手。
  浮卡 z 高于工具岛；工具岛宽度不足以避让时以浮卡为上位（叠压可接受，稿同）。
- **动画**：仅动 `RenderTransform`（TranslateX −16→0）+ `Opacity`（0→1），200ms `Easing.OutCubic`；
  不做 Width/Margin 动画（钉住让位为一次性布局跳变）。
- 全部既有公开成员保留（`Canvas`/`ChatInput`/`ChatSendButton`/`LeftTabs`（经典模式有效）/各面板控件字段等）；
  新增 `MainWindow.ActivatePanel(int index)`（兼容测试：经典=LeftTabs.SelectedIndex=index；悬浮=打开对应浮卡）。

## 5. 回滚选项（设置面板）

- 设置浮卡新增「界面布局」小节：下拉「悬浮布局（默认）」「经典布局（回滚）」+ 说明「切换即时生效」。
- 持久化：`.cadagent/ui-layout.json` `{"layout":"floating"|"classic"}`（新 `UiLayoutStore`，
  缺失→floating；坏 JSON→回退 floating 并在设置错误行披露，不崩）。
- 即时生效：`MainWindow.ApplyLayout(UiLayout)`：摘旧根容器的全部子项 → 按模式重建根布局树
  （经典=复刻现 DockPanel 骨架：LeftTabs/问题清单/签核/审计/工具条/状态栏；悬浮=新骨架）；
  同一批面板控件实例复用（先摘后挂，不丢状态、不重建 VM）。
- 启动读取（单点）：`MainWindow` 构造时读 `UiLayoutStore.Load(projectDir)`（缺失/坏 JSON→floating；
  坏 JSON 经错误行披露），默认悬浮。

## 6. 测试与验收

- headless（Avalonia.Headless 真实 Skia 帧）：
  - 资源可解析：`Application.Current` 资源含色板/圆角键（真机 App 与 HeadlessTestApp 都挂）。
  - 悬浮骨架：默认布局下无 LeftTabs、有 Rail/浮卡宿主/工具岛/状态浮签；
    点 rail 项→浮卡可见（卡片控件在树上）；再点同项→收起；Esc→收起；
    **开卡不改变 Canvas.Bounds**（不挤压）；钉住→Canvas.Bounds.Width 减少（让位）；取消钉住→恢复。
  - `ActivatePanel(n)` 双布局一致（悬浮=开第 n 卡，经典=切第 n Tab）。
  - 回滚：设置切经典→`window.LeftTabs` 非 null、旧 DockPanel 结构存在（Canvas 在 fill 区）；
    切换写 ui-layout.json；重启读回（UiLayoutStore 往返）；切回悬浮。
  - 绘制抽屉：默认主按钮文字=「直线」；开抽屉→三选项（直线/多段线/矩形）中文；选「多段线」→ 激活工具且主按钮文字变「多段线」；再开选「直线」→ 变回。
  - 工具岛中文统一：工具/属性标签全中文（既有按 Content 文本找控件的用例同步更新）。
  - 既有 804 用例适配后全绿（41 处 `LeftTabs.SelectedIndex=N` 机械替换为 `ActivatePanel(N)`）。
- 真机：起 GUI 截图验收——标题栏拖动/最大化、rail 开合滑入、钉住让位、工具岛折叠、设置里回滚经典并切回；
  证据落 `outputs/ui-redesign-acceptance/`。
- 性能口径：无 DropShadowEffect；无 Width/Margin 动画；静态资源引用；列表沿用既有虚拟化。

## 7. 非目标

- 深浅双主题切换；Dock 拖拽/多浮窗；Popup 独立窗可拖出主窗口；引第三方控件库换皮；
  工具岛菜单化重排；面板内容重设计（只换宿主与视觉统一，功能布局照旧）。
