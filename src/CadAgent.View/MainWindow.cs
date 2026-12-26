using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Blocks;
using CadAgent.Data.Handlers;
using CadAgent.Data.Rules;
using CadAgent.Report;
using CadAgent.View.Controls;
using CadAgent.View.Editing;
using CadAgent.View.Rendering;
using CadAgent.View.Services;
using CadAgent.View.ViewModels;

namespace CadAgent.View;

/// <summary>
/// code-driven 主窗口（无 XAML）：T4 起为左栏图层面板（复选框可见性 + 色样 +
/// 计数；双击隔离；Show all 恢复）+ 中央 DrawingCanvas + 底部状态栏
/// （选中实体显示真实 DXF 句柄/类型/图层）。加载失败时展示 ErrorMessage。
/// 面板/状态栏通过 CanvasViewModel.RenderInvalidated 与画布同步刷新。
/// T5：右栏问题清单面板——Refresh 触发 in-process 规范检查（IssuesViewModel），
/// 行内效力徽章（Mandatory 红/Recommended 黄/Informational 灰）+ 规则 Id/条款/
/// 消息，展开显示原文摘录/建议/检测依据；点击行 → 画布高亮 Targets 句柄并居中；
/// 头部显示 mandatory 计数与跳过计数（跳过原因见头部 tooltip）。
/// T6：底部审计时间线——事务列表（短号/操作者/时间/commit ✓/failed ✗），
/// 选择事务 → 画布高亮 step 目标句柄 + 状态栏摘要（只读回放不改图）；
/// Diff 切换 → 快照前后对比叠加（before 灰/after 正常/added 绿/removed 红删除线），
/// 快照缺失等失败 → 行内错误 + 切换回退。无 audit.db → 空时间线（不创建库）。
/// T7：审计面板上方签认面板——事务选择 + 意见框 + Approve/Reject（Role>=Review
/// 才可点；自审拒绝行内报错）+ 每事务签认状态；签认写 signoffs.json + 审计
/// review-signed（身份默认 WindowsIdentityProvider + .cadagent/roles.yaml，
/// 可注入 IIdentityProvider 供测试）。
/// T8：左栏改为三 tab（图层/纠偏/裁定）。纠偏 tab：Scan → SemanticViewModel
/// 扫描（overlay.Save + 审计 semantic-scan），不明确图层列表带证据（计数/名称
/// 提示/样例句柄）+ 语义类下拉 + Map（HumanConfirmed 1.0 + 审计 semantic-map）
/// + Isolate（画布隐藏其他层）。裁定 tab：规则列表（builtin）+ 强制力覆盖下拉/
/// 豁免勾选 + 理由/解读框 + Apply（校验同 CLI，拒绝行内报错）；裁定成功 →
/// 问题清单自动刷新（AdjudicationsChanged → Issues.RefreshAsync 联动）。
/// 写审计：audit.db 存在 → 复用 T6 存储；缺失 → 首次写入惰性建库
/// （打开窗口仍不建库，沿用 T6 只读回放约定）。skill 目录接线留 T10。
/// T9：顶部编辑工具栏（Select/Line/Text/Move/Delete/ChangeLayer/InsertBlock/Undo
/// + 文本/块名输入 + 目标层下拉）。**所有编辑经 EditViewModel→StepEngine——
/// 无直接 Doc 修改、无审计旁路**（view-edit 请求审计先于 tx）。Line 两点点击
/// （第一击画布预览锚点）；Text/InsertBlock 工具栏输入+点击；Move 选中+目标
/// 点击（dx/dy 相对图元首点）；Delete 选中后再次点击工具栏按钮确认；
/// ChangeLayer 选中+层下拉。编辑/撤销完成 → RenderModelBuilder 重建 →
/// Canvas.Refresh + Layers.Refresh（T4 承接）+ 状态栏计数。会话闸
/// （SemaphoreSlim）共享给编辑与后台 session 读（diff/check/scan）；
/// UI 层编辑期间禁用 Diff 切换、diff 加载期间禁用工具栏（互斥）。
/// T10：编辑重入硬闸（_editBusy 标志——在途编辑期间画布点击/删除确认/撤销/
/// 改层一律忽略，不依赖调度时序）；--skill 经 MainViewModel.SkillDirs 接线
/// Issues/Adjudication/Semantic；状态栏补缩放倍率；工具栏全按钮 tooltip；
/// 窗口标题 CadAgent — 图纸名；徽章深红/深灰 WCAG 修正（见 IssueEntry.ForceBrush）。
/// 最终审查修复波：①编辑边界 Red 准入闸（EditViewModel 镜像 CLI RunPlan）；
/// ②驳回签认→快照回滚（RollbackTx→EditViewModel.UndoAsync，仅已提交 tx 可签认）；
/// ③状态文件损坏优雅降级（audit.db/roles.yaml/signoffs.json → ErrorMessage/
/// StateNote 提示，窗口照常打开、图纸照常渲染）；SetActiveTool 补 _editBusy 硬闸。
/// 视图闭环 T5：审计时间线 live-rebuild（RefreshAfterEdit → Audit.Rebuild →
/// TimelineChanged 刷新列表，编辑/撤销后无需重开窗口）；_diffBusy 硬闸
/// （diff 加载期间画布点击/工具切换/撤销/删除/改层一律忽略，镜像 _editBusy）。
/// 视图闭环 T9：编辑 UX 收尾——字高/缩放/旋转°输入框（非法输入 fallback
/// 3.5/1/0；旋转 UI 度→handler 弧度）；Delete 第二击经 ConfirmDialog 模态确认
/// （取消保持选中不清状态；headless 测试经 ConfirmDeleteOverride seam 注入，
/// 真模态走 Task 11 真机协议）。删除仍经 EditViewModel→StepEngine，无审计旁路。
/// 视图闭环 T10：④纠偏计划预览面板（左栏"计划"tab，spec §4.1④）——意图→
/// AgentOrchestrator（Core 零改动，confirmPlan/confirmCloudEgress 回调即预览钩子）
/// →人工确认→StepEngine 执行（无审计旁路）；首次云端出境同意提示；执行成功→
/// 全视图刷新 + 问题清单重评 + 审计 live-rebuild。编排期间会话闸粗粒度持有
/// （编辑/问题刷新在闸上阻塞——计划明示）。
/// 幅面感知 T5 修复波：①布局幅面编辑硬闸（旧语义，项2 A 已替换为空间路由：布局幅面 =
/// 纸面视图，视口内可编辑模型（纸→模型逆映射）；项2 Plan-2 T5 起纸面编辑启用——
/// 移动/删除/改层/新建线·字/改文字按 space:"paper"+layout 落盘；块子图元经「子图元」模式
/// 按块定义编辑（项2 Plan-3，全实例生效））；
/// ②OnSheetSelected 补
/// _editBusy 硬闸（在途编辑期间幅面不切换，selector 索引恢复，防 torn read）。
/// §4.1④ 勾选→意图补全（Imp#5 deferred 闭合）：问题行 CheckBox（TwoWay IsChecked）
/// → 填充意图勾选项优先（"{RuleId} [{Force}]: {Suggestion}"）+ 零勾选 mandatory
/// 兜底（旧格式保持）+ recommended 采纳审计 rule-adopted（Source=rule，经既有
/// writeAudit/signoffIdentity 同源实例，无旁路）；忽略=未勾选正常决策不留痕。
/// 天读证据（只读）：左栏第五 tab——DeepReadViewModel 从 .cadagent/semantic.json
/// 重建五区（原生参数/炸开证据/符号候选/块定义/证据状态）+ 中心线叠加开关
/// （Canvas.ShowCenterlines，有中心线才可勾选）；a/b/e 区行点击 → Canvas.SelectByHandle
/// 定位；未命中（TDb 实体仅存在于深读证据）→ 清画布选中/高亮 + 状态栏提示
/// （下一次成功定位/选中接管清除）。块定义区来源哈希不一致 → 行内明示"图纸可能
/// 已编辑或来自他图"（tooltip 同口径），哈希缺失 → "—"（不猜）。
/// 刷新=初始 / 语义扫描·映射完成（SemanticChanged）/ 编辑后 RefreshAfterEdit；
/// 面板只读（不写审计、不落盘），overlay 损坏 → 行内错误 + 五区清空。
/// 对话/设置 Tab（chat-dialog T8）：原「计划」tab 重构为「对话」tab（index 3）——
/// 计划页输入/生成按钮退役，意图入口=对话输入（斜杠或 LLM 路由 → Query/Draw/Admin/
/// Ask/Help 分发）；预览/出境/确认拒绝控件原样保留在对话面板（PlanPreview 装配不变）；
/// 问题清单「发到对话」=原勾选→意图填充（rule-adopted 审计照旧，写入 ChatInput）；
/// Admin 路由经 ExecuteChatAdminAsync 接既有 Adjudication/Signoff/Export（R-9）。
/// 末尾新增「设置」tab（SettingsViewModel：LLM/嵌入档案 CRUD + MinerU 选项，
/// key 输入框掩码，状态行只显三态不回显明文）。
/// </summary>
public sealed class MainWindow : Window
{
    /// <summary>纠偏下拉可选语义类（Unknown 不是确认目标，排除）。</summary>
    private static readonly string[] ClassOptions =
        Enum.GetNames<SemanticClass>().Where(n => n != nameof(SemanticClass.Unknown)).ToArray();

    /// <summary>T9 文本工具默认字高（GB 50001 字高系列常用值；视图闭环 T9 起
    /// 字高输入框可覆盖，非法/≤0 输入回落此值）。</summary>
    private const double DefaultTextHeight = 3.5;

    /// <summary>项2 Plan-3 T6：子图元模式关闭时布局幅面块子图元的行内拒绝文案
    /// （模式开启后编辑块定义，全实例生效——Plan-3 已落地，旧「后续切片」文案退役）。</summary>
    private const string BlockChildToggleOffMessage = "块子图元需开启「子图元」模式（全实例生效）";

    /// <summary>项2 Plan-3 T6 防御：渲染项未戳记来源句柄（正常路径恒有）→ 无法定位块内实体。</summary>
    private const string BlockChildSourceMissingMessage = "渲染来源缺失，无法定位块内实体";

    /// <summary>块子图元插入链缺失（病态渲染项）：不得把空链当恒等增量执行，须 fail-closed。</summary>
    private const string BlockChainMissingMessage = "插入链缺失，无法计算块局部增量";

    /// <summary>子图元模式开启时的状态栏提示（块内编辑=全实例生效）。</summary>
    private const string SubEntityModeHint = "子图元模式：块内编辑=全实例生效";

    /// <summary>两击跨空间（模型/纸面）不成线——不得混空间成图元。</summary>
    private const string CrossSpaceMessage = "两击跨空间（模型/纸面），请在视图内同一空间完成";

    /// <summary>纸面写参数固定值（handlers 契约：space 仅支持 paper，须配 layout）。</summary>
    private const string PaperSpace = "paper";

    /// <summary>路由给 Paper 但当前布局无布局名（纸面写参数 layout 缺失）——纸面不可用。</summary>
    private const string MissingLayoutNameMessage = "当前布局缺少布局名，纸面编辑不可用";

    /// <summary>Route 契约违约兜底（模型意图却无原因）：仅防御分支可达。</summary>
    private const string NoViewportMessage = "当前布局无有效视口，无法编辑模型";

    private string _baseStatus = "";
    private string _diffSummary = "";
    private TextBlock? _semanticHeader;

    /// <summary>天读证据五区小节名（与 <see cref="_deepReadSectionHeaders"/> 同序）。</summary>
    private static readonly string[] DeepReadSectionNames =
        { "原生参数", "炸开证据", "符号候选", "块定义", "证据状态" };

    /// <summary>天读证据五区小节标题（含计数；随 Reload 刷新；与 DeepReadSectionNames 同序）。</summary>
    private readonly TextBlock[] _deepReadSectionHeaders = new TextBlock[5];

    /// <summary>T10：--skill 目录（MainViewModel 承载）——Issues/Adjudication/Semantic 共用。</summary>
    private readonly IReadOnlyList<string> _skillDirs;

    /// <summary>
    /// T10 编辑重入闸（结构性保证，不依赖调度时序）：RunEditAsync 置位、完成复位；
    /// 画布工具点击/删除确认/撤销/改层在位期间一律忽略——工具栏 IsEnabled 只是
    /// 视觉提示，RaiseEvent/画布点击可绕过禁用态，标志位才是硬闸。
    /// </summary>
    private bool _editBusy;

    /// <summary>
    /// I4（终审修复波）：对话轮在途闸（反向 torn-read）——查询在途时编辑不得发起
    /// （查询读到半编辑状态）。与 _editBusy/_diffBusy 并列进各编辑入口 busy 公式，
    /// 口径照抄 SetEditBusy 里 ChatSendButton 公式（Chat?.IsBusy ?? false）。
    /// </summary>
    private bool ChatBusy => Chat?.IsBusy ?? false;

    /// <summary>视图闭环 T7：最近一次编辑的非空 Warning（Yellow 闸口警示 / run-regression
    /// 回归警告）——拼入状态栏尾部；新编辑/撤销/切换工具时清除，避免陈旧警示误导。</summary>
    private string _editWarning = "";

    /// <summary>
    /// Diff 加载重入闸（视图闭环 T5，镜像 _editBusy 结构性保证）：ApplyDiffAsync
    /// 置位、完成复位；Diff 加载期间画布点击/工具切换/撤销/删除/改层一律忽略——
    /// IsEnabled 只是视觉提示，RaiseEvent/画布点击可绕过禁用态，标志位才是硬闸。
    /// </summary>
    private bool _diffBusy;

    /// <summary>T9 Move 工具：选中图元的首点（dx/dy 基准）；目标点击后清除。</summary>
    private (double X, double Y)? _moveBase;

    /// <summary>manual-room T5 多段线工具：已点顶点的模型坐标缓冲（点回首点闭环收尾；
    /// 切换工具/切换幅面清空，防跨工具/跨幅面坐标混用；<see cref="_polyFirstClick"/> 为
    /// 首击原始画布坐标，闭合容差判定用）。</summary>
    private readonly List<(double X, double Y)> _polyPoints = new();
    private (double X, double Y)? _polyFirstClick;

    /// <summary>最终审查顺手修（T10 deferred）：预览确认/拒绝按钮的轮次闸。
    /// PreviewReady 处理时置位（启用按钮）；确认/拒绝点击后立即复位（禁用）——
    /// 防纠正循环二次 confirmPlan 时，用户在下一轮 PreviewReady 的 Post 处理前
    /// 点击确认（确认到尚未显示的旧计划）。仅 PreviewReady 重新启用，RunCompleted 不复位。</summary>
    private bool _planConfirmPending;

    // ===== 幅面感知 T5：视图幅面选择 =====
    /// <summary>图纸文档（布局视口查找用）。</summary>
    private ACadSharp.CadDocument _doc = null!;
    /// <summary>图纸会话（视图闭环 T8：Layers.Refresh 图层表并集——空图层显示；PR#20 合并接线）。</summary>
    private CadAgent.Data.DrawingSession _session = null!;
    /// <summary>全模型渲染图元（模型幅面按 FrameBounds 锚点裁剪自此）。</summary>
    private IReadOnlyList<RenderItem> _fullModelItems = Array.Empty<RenderItem>();
    /// <summary>幅面登记簿（模型幅面在前，布局幅面在后）。</summary>
    private IReadOnlyList<SheetRecord> _sheets = Array.Empty<SheetRecord>();
    /// <summary>当前选中幅面 Id/名（编辑重建后按 Id 保持选择；状态栏幅面名）。</summary>
    private string? _currentSheetId;
    private string _currentSheetName = "";
    /// <summary>画布控件引用（切换幅面后按新内容 bounds 重新 Fit）。</summary>
    private DrawingCanvas? _canvasControl;
    /// <summary>程序性刷新幅面下拉时抑制 SelectionChanged（避免编辑重建二次刷新/重 Fit）。</summary>
    private bool _suppressSheetSelection;
    /// <summary>
    /// 幅面类型标志：布局幅面（纸面/模型双空间）激活——模型编辑经纸→模型逆映射、纸面编辑
    /// 原值落盘（space:"paper"+layout）；模型幅面保持直通语义（纸面=模型坐标系）。
    /// </summary>
    private bool _layoutSheetActive;

    /// <summary>
    /// 当前布局幅面的视口上下文（纸→模型逆映射/视口矩形）；模型幅面或无可用视口
    /// （纸边界/退化）为 null。由 ItemsForSheet 与图元同源计算，空间判定唯一经
    /// <see cref="EditRouting.Route"/>（本类不重复推导 Space/Locked/twist 谓词）。
    /// </summary>
    private LayoutViewportContext? _layoutViewport;

    /// <summary>项2 Plan-2 T5：当前布局幅面的布局名（SheetRecord.LayoutName，ApplySheet 同源）——
    /// 纸面写参数 space:"paper"+layout 的唯一来源；模型幅面为空串。</summary>
    private string _currentLayoutName = "";
    /// <summary>窗口标题图纸名（状态栏 _baseStatus 重建用）。</summary>
    private string _title = "";

    /// <summary>§4.1④ 采纳审计存储（构造期 writeAudit 同源实例：Issues/Edit/Adjudication
    /// 共用的 T8 写审计——audit.db 存在复用/缺失惰性建库）；加载失败短路分支为 null。</summary>
    private readonly IAuditStore? _writeAudit;

    /// <summary>§4.1④ 采纳审计身份（构造期 signoffIdentity 同源：签认/编辑/裁定共用）。</summary>
    private readonly IIdentityProvider? _auditIdentity;

    /// <summary>审图报告导出：与 Issues/编辑/签认共用写审计实例（无第二存储）。</summary>
    private readonly IAuditStore? _reportAuditStore;

    /// <summary>审图报告导出：签认记录来源（导出前 Load 刷新磁盘态）。</summary>
    private ReviewSignoffStore? _signoffStore;

    /// <summary>审图报告导出重入闸（结构性，不依赖按钮 IsEnabled——RaiseEvent 可绕过）。</summary>
    private bool _reportBusy;

    /// <summary>项目目录（报告默认输出 &lt;项目&gt;/reports；报告元数据）。</summary>
    private readonly string _projectDir;

    /// <summary>会话闸（报告取图纸哈希与编辑/后台读互斥）。</summary>
    private readonly SemaphoreSlim? _sessionGate;

    /// <summary>§4.1④ 零勾选兜底状态栏提示（镜像 _editWarning 机制：OnCanvasInvalidated
    /// 拼接待显文本；checked 路径/新填充动作清除，避免陈旧提示误导）。</summary>
    private string _fillIntentNote = "";

    /// <summary>行点击定位失败提示文案：句柄只存在于深读证据（TDb 实体不在渲染图元）。</summary>
    internal const string LocateMissNote = "该句柄不在当前渲染图元中（TDb 实体仅存在于深读证据）";

    /// <summary>天读证据行点击定位失败提示（镜像 _editWarning 机制：OnCanvasInvalidated
    /// 拼接到状态栏尾部；下一次成功定位/选中态接管时清除，避免陈旧提示误导）。</summary>
    private string _deepReadLocateNote = "";

    /// <summary>房间候选定位失败提示（无几何/假定候选）：拼在面板状态文本尾部。</summary>
    private string _roomLocateNote = "";

    /// <summary>
    /// 修复轮 I1：房间候选面板刷新的重入护栏。面板刷新现已由多条通道驱动
    /// （Confirmed/Changed 事件、StatusMessage/IsStale/SelectedRow 的 PropertyChanged、
    /// 定位回调），且刷新过程中可能再触发 VM 属性通知——同一轮内不重复执行。
    /// </summary>
    private bool _updatingRoomPanel;

    /// <summary>房间候选/障碍叠加的数据源 overlay（切片#2 T9；与 VM 持同一实例，
    /// 重扫刷新时同步换绑——画布叠加与面板行必须同源）。</summary>
    private SemanticOverlay? _roomOverlay;

    /// <summary>overlay 文件路径（.cadagent/semantic.json，写入型确认落盘目标）。</summary>
    private string _roomOverlayPath = "";

    /// <summary>Task 3：渲染配置载入警告状态栏注（非空即拼到 _baseStatus 尾部；无告警为空串）。</summary>
    private string _renderConfigNote = "";

    /// <summary>
    /// 项3b Task 8：悬空块引用占位保留披露（B 类防静默丢实体的诚实注记）。
    /// N&gt;0 → 「悬空块引用 N 个已占位保留」拼入 _baseStatus 尾部；N=0 → 空串（状态栏逐字不变）。
    /// 残余风险披露口径：占位块无几何，渲染结果与修复前一致（保的是数据不是显示）。
    /// </summary>
    private string DanglingNote =>
        _session is { DanglingInsertCount: > 0 } s
            ? $" | 悬空块引用 {s.DanglingInsertCount} 个已占位保留"
            : "";

    // I-1（Task3 复审）：缩略图/快照路径与主画布同一批生效配置（ctor 注入优先，
    // 否则 vm.RenderOptions=env CADAGENT_RENDER_CONFIG 载入结果）。null → provider 自带默认。
    private CadAgent.View.Rendering.RenderOptions? _thumbnailRenderOptions;

    // Task 3：无边框壳——Row0 自绘标题栏(36) + Row1 布局宿主（Task 4 起由 ApplyLayout 装双布局）。
    /// <summary>自绘标题栏（Grid：左标题文本 + 右三窗控钮 min/max/close）。</summary>
    public Control? TitleBar { get; private set; }

    /// <summary>标题栏左侧标题文本（CadAgent — 图纸名）。</summary>
    public TextBlock? TitleText { get; private set; }

    /// <summary>标题栏最小化钮（WindowState.Minimized）。</summary>
    public Button? WindowMinimizeButton { get; private set; }

    /// <summary>标题栏最大化/还原切换钮（Maximized ↔ Normal，双击标题栏同）。</summary>
    public Button? WindowMaximizeButton { get; private set; }

    /// <summary>标题栏关闭钮（Close）。</summary>
    public Button? WindowCloseButton { get; private set; }

    /// <summary>Row1 布局宿主（ContentControl）：由 ApplyLayout 装双布局（经典/悬浮）。</summary>
    private ContentControl? _layoutHost;

    // ---- Task 4：双布局构建器——面板/工具栏/状态栏提升为字段 ----
    // 经典（DockPanel）与悬浮（overlay Grid）共用同一批控件实例：ApplyLayout 摘旧挂新，
    // 画布/面板实例不重建。面板尺寸不再硬编码在控件上，由布局构建器设置
    // （经典 220/320/160/96；悬浮卡内重置为 NaN 由卡片宽度自适应）。
    private DockPanel? _layersPanel;
    private DockPanel? _semanticPanel;
    private DockPanel? _adjudicationPanel;
    private DockPanel? _chatPanel;
    private DockPanel? _deepReadPanel;
    private DockPanel? _roomCandidatePanel;
    private DockPanel? _settingsPanel;
    private DockPanel? _issuesPanel;
    private DockPanel? _auditPanel;
    private DockPanel? _signoffPanel;
    private StackPanel? _toolbar;
    private StackPanel? _toolbarInputs; // T6：工具岛/经典顶栏第二行（文本/块名/字高/缩放/旋转/目标层/错误）
    private StackPanel? _islandBody;    // T6：工具岛主体（两行），折叠把手切换其显隐
    private TextBlock? _statusText;

    /// <summary>悬浮左轨（52px，T4 最小按钮版；T5 完整交互）。</summary>
    public Border? RailHost { get; private set; }

    /// <summary>悬浮浮卡（标题 + 面板内容宿主；T5 扩展开合/钉住）。</summary>
    public Border? FloatingCard { get; private set; }

    /// <summary>浮卡卡头「钉住」chip 按钮（真机验收修复：PinToggle 的 UI 入口）。
    /// 未钉文案「钉住」、已钉「取消钉住」；点击调 PinToggle。</summary>
    public Button? PinButton { get; private set; }

    private const string PinLabel = "钉住";
    private const string UnpinLabel = "取消钉住";
    private const string PinTooltip = "钉住为固定左侧栏（画布让位）";
    private const string UnpinTooltip = "取消钉住，恢复悬浮";

    /// <summary>悬浮工具岛（T6：圆角 12 + Surface 底 + 投影；内两行工具/输入 + 折叠把手）。</summary>
    public Border? ToolbarIsland { get; private set; }

    // ---- T6：绘制工具 split 下拉（直线/多段线/矩形 收进抽屉）----
    private EditTool _lastDrawTool = EditTool.Line;
    private bool _drawDrawerOpen;

    /// <summary>T6：绘制工具主按钮（显示上一次所选绘制工具，默认「直线」；点击即激活上次所选）。</summary>
    public Button? DrawToolButton { get; private set; }

    /// <summary>T6：绘制工具下拉 ▾ 钮（开合 DrawToolDrawer）。</summary>
    public Button? DrawToolChevronButton { get; private set; }

    /// <summary>T6：绘制工具抽屉（直线/多段线/矩形 三选项；IsVisible 开合，控件常驻树内）。</summary>
    public Border? DrawToolDrawer { get; private set; }

    /// <summary>T6：抽屉「直线」选项钮。</summary>
    public Button? DrawLineOption { get; private set; }

    /// <summary>T6：抽屉「多段线」选项钮。</summary>
    public Button? DrawPolylineOption { get; private set; }

    /// <summary>T6：抽屉「矩形」选项钮。</summary>
    public Button? DrawRectOption { get; private set; }

    /// <summary>T6：工具岛折叠把手（切换 _islandBody 显隐；仅悬浮布局存在）。</summary>
    public Button? FoldIslandButton { get; private set; }

    /// <summary>悬浮状态浮签（包 _statusText 的 Border）。</summary>
    public Border? StatusPill { get; private set; }

    private Control? _floatCardContentHost;
    private TextBlock? _floatCardTitle;

    /// <summary>当前布局（构造器读 UiLayoutStore.Load 决定；ApplyLayout 更新）。</summary>
    public UiLayout CurrentLayout { get; private set; }

    /// <summary>T7：设置面板「界面布局」下拉（0=悬浮布局（默认），1=经典布局（回滚））；
    /// 初始选中=启动读到的布局；用户改选 → 保存 + ApplyLayout 即时切换。</summary>
    public ComboBox? LayoutCombo { get; private set; }

    /// <summary>T7：布局下拉选中回写重入护栏（初始赋值/失败回滚不应再触发保存）。</summary>
    private bool _syncingLayoutCombo;

    /// <summary>七类面板标题（顺序与经典 LeftTabs / 悬浮 rail 0..6 一致）。</summary>
    public IReadOnlyList<string> PanelTitles { get; } =
        new[] { "图层", "纠偏", "裁定", "对话", "天读证据", "房间候选", "设置" };

    /// <summary>T5：悬浮未钉浮卡当前页（null=未开浮卡）；单卡模型——同时仅 1 张卡（浮或钉）。</summary>
    public int? OpenCardPage { get; private set; }

    /// <summary>T5：钉住页（null=未钉住）；钉住时卡贴左 rail 侧固定、画布左让位。</summary>
    public int? PinnedPage { get; private set; }

    /// <summary>T5：该页卡当前是否打开（浮卡或钉住卡任一）。</summary>
    public bool IsCardOpen(int page) => OpenCardPage == page || PinnedPage == page;

    // T5：浮卡/钉住卡形态（同一 FloatingCard 控件承载两态）。
    private static readonly Thickness FloatCardMargin = new(60, 12, 0, 0);
    private static readonly Thickness PinnedCardMargin = new(RailWidth, 8, 0, 8);
    /// <summary>左 rail 宽（spec §4：52px 常驻）。</summary>
    private const double RailWidth = 52;
    /// <summary>浮卡宽（spec §4：对话(3)/问题清单(7) 360，其余 340）。</summary>
    private const double FloatCardWidthWide = 360;
    private const double FloatCardWidthDefault = 340;

    /// <summary>页号 → 浮卡/钉住卡宽度（3=对话、7=问题清单 360；其余 340）。</summary>
    private static double CardWidthFor(int page) => page is 3 or 7 ? FloatCardWidthWide : FloatCardWidthDefault;
    private const double FloatCardMaxHeight = 560;
    private static readonly TimeSpan CardTransitionDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TransformOperations CardHiddenTransform = TransformOperations.Parse("translateX(-16px)");
    private static readonly TransformOperations CardShownTransform = TransformOperations.Identity;

    // Task 3：renderOptions 显式注入（headless 测试用）优先；null → vm.RenderOptions
    // （env CADAGENT_RENDER_CONFIG 载入结果）。类型全限定——本文件同时 using
    // Avalonia.Media（同名 RenderOptions）与 CadAgent.View.Rendering。
    public MainWindow(MainViewModel vm, IIdentityProvider? identity = null, SemaphoreSlim? sessionGate = null,
        PlanPreviewViewModel? planPreview = null, CadAgent.View.Rendering.RenderOptions? renderOptions = null,
        ChatViewModel? chat = null)
    {
        DataContext = vm;
        _skillDirs = vm.SkillDirs;
        _projectDir = vm.ProjectDir;
        // Task 4：界面布局偏好（坏 JSON 回退悬浮 + 披露，不崩窗口）。
        var initialLayout = UiLayoutStore.Load(_projectDir);
        Title = $"CadAgent — {vm.Title}"; // T10：窗口标题含应用名 + 图纸名
        Width = 1200;
        Height = 800;

        if (vm.ErrorMessage is not null)
        {
            // 审查 Finding 1：错误窗保留原生装饰（不设无边框壳，否则无原生装饰又无
            // 自绘标题栏 → 无法拖动/关闭）。chrome 设置必须在短路分支之后。
            Content = new TextBlock
            {
                Margin = new Thickness(16),
                TextWrapping = TextWrapping.Wrap,
                Text = vm.ErrorMessage
            };
            return;
        }

        // 无边框壳：正常路径才去掉原生装饰，由自绘标题栏接管拖动/窗控。
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.NoChrome;

        // T5：全模型渲染 + 幅面登记簿；默认首幅面（R4 sanctioned：模型幅面按框内锚点裁剪，
        // 布局幅面经 BuildViewport 纸面映射）。单幅面/无布局图纸 bounds=ModelBounds → 全保留（legacy 无感）。
        // 项3 终审：Items/Sheets 由 MainViewModel 在加载期（LoadAsync 后台线程）构建，
        // 此处直接消费，不在 UI 线程重复 Build。
        _title = vm.Title;
        _doc = vm.Session.Doc;
        _session = vm.Session;
        // Task 3：渲染配置告警入状态栏（不弹窗）；空告警 → 零变化。
        _renderConfigNote = vm.RenderConfigWarnings.Count > 0
            ? $" | 渲染配置: {vm.RenderConfigWarnings.Count} 项告警"
            : "";
        _fullModelItems = vm.Items;
        _sheets = vm.Sheets;
        SheetRecord firstSheet = _sheets[0];
        _currentSheetId = firstSheet.SheetId;
        _currentSheetName = firstSheet.Name;
        _layoutSheetActive = firstSheet.LayoutName is not null;
        _currentLayoutName = firstSheet.LayoutName ?? "";
        IReadOnlyList<RenderItem> items = ItemsForSheet(firstSheet, out _layoutViewport);
        var canvasOptions = renderOptions ?? vm.RenderOptions;
        _thumbnailRenderOptions = canvasOptions; // I-1：快照路径（缩略图）与画布同源配置
        Canvas = new CanvasViewModel(items, canvasOptions);
        // T8：传 session → 图层面板 = renderItems ∪ 图层表（空图层计数 0+表色样）。
        var layers = new LayersViewModel(items, Canvas, vm.Session);
        Layers = layers;

        // T9 会话闸：编辑/撤销（EditViewModel）与后台 session 读（diff/check/scan）
        // 共享同一互斥闸——off-thread 读绝不看到被编辑撕扯的 Doc（T6 承接）。
        // T10：可注入（headless 测试持闸制造确定性 in-flight 编辑）。
        sessionGate ??= new SemaphoreSlim(1, 1);
        _sessionGate = sessionGate;

        _baseStatus = $"{vm.Title} — {items.Count} render items" + _renderConfigNote + DanglingNote;
        _statusText = new TextBlock { Margin = new Thickness(8, 4), Text = $"{_baseStatus} | Zoom {Canvas.Zoom:0.##}x | 幅面 {_currentSheetName}" };
        Status = _statusText;

        var showAll = new Button { Content = "Show all", Margin = new Thickness(4, 2) };
        showAll.Click += (_, _) => layers.ShowAll();

        var layerList = new ListBox
        {
            ItemsSource = layers.Layers,
            ItemTemplate = new FuncDataTemplate<LayerEntry>((entry, _) =>
                entry is null ? new Control() : BuildLayerRow(entry, layers))
        };
        layerList.DoubleTapped += OnLayerDoubleTapped;
        LayerList = layerList;

        var header = new TextBlock
        {
            Text = "Layers",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4)
        };
        _layersPanel = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        _layersPanel.Children.Add(header);
        DockPanel.SetDock(showAll, Dock.Top);
        _layersPanel.Children.Add(showAll);
        _layersPanel.Children.Add(layerList); // LastChildFill：列表占满面板其余区域

        // T5：右栏问题清单 UI（VM 构造移至 writeAudit/signoffIdentity 声明之后——
        // 视图闭环 T6：Issues 刷新留 check-run 审计需要两者）。
        var issuesHeader = new TextBlock
        {
            Text = "Issues",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4),
            TextWrapping = TextWrapping.Wrap
        };
        IssuesHeader = issuesHeader;

        var refresh = new Button { Content = "Refresh", Margin = new Thickness(4, 2) };
        refresh.Click += OnRefreshIssuesClick;
        RefreshIssuesButton = refresh;

        var issuesError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        IssuesError = issuesError;

        var issueList = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<IssueEntry>((entry, _) =>
                entry is null ? new Control() : BuildIssueRow(entry))
        };
        issueList.SelectionChanged += OnIssueSelected;
        IssueList = issueList;

        // 审图报告导出（全量）：与 CLI report export 共用 ReviewReportExporter；
        // 导出前重评问题清单（留 check-run 审计），成功后追加 report-exported 审计。
        var exportReport = new Button { Content = "导出报告", Margin = new Thickness(4, 2) };
        exportReport.Click += OnExportReportClick;
        ExportReportButton = exportReport;
        var reportStatus = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.MediumSeaGreen,
            IsVisible = false
        };
        ReportStatus = reportStatus;

        _issuesPanel = new DockPanel();
        DockPanel.SetDock(issuesHeader, Dock.Top);
        _issuesPanel.Children.Add(issuesHeader);
        DockPanel.SetDock(refresh, Dock.Top);
        _issuesPanel.Children.Add(refresh);
        // chat-dialog T8：问题清单「发到对话」——原「从问题填充」入口迁移到对话输入
        // （勾选优先 + rule-adopted 审计照旧，写入 ChatInput）。
        var sendToChat = new Button { Content = "发到对话", Margin = new Thickness(4, 2) };
        sendToChat.Click += OnSendIssuesToChatClick;
        SendToChatButton = sendToChat;
        DockPanel.SetDock(sendToChat, Dock.Top);
        _issuesPanel.Children.Add(sendToChat);
        DockPanel.SetDock(exportReport, Dock.Top);
        _issuesPanel.Children.Add(exportReport);
        DockPanel.SetDock(reportStatus, Dock.Top);
        _issuesPanel.Children.Add(reportStatus);
        DockPanel.SetDock(issuesError, Dock.Top);
        _issuesPanel.Children.Add(issuesError);
        _issuesPanel.Children.Add(issueList); // LastChildFill

        // T6：底部审计时间线（只读回放）。audit.db 不存在 → 空存储占位，不创建库文件。
        // 最终审查修复③：损坏 audit.db → 降级空时间线 + 提示（窗口仍打开，图纸仍渲染）。
        string agentDir = Path.Combine(vm.ProjectDir, ".cadagent");
        string auditDbPath = Path.Combine(agentDir, "audit.db");
        var stateNotes = new List<string>();
        // Task 4：界面布局偏好损坏 → 已回退悬浮（构造器尾部 ApplyLayout 走 UiLayoutStore 结果）。
        if (initialLayout.Corrupt) stateNotes.Add("界面布局配置文件损坏，已回退为悬浮布局（ui-layout.json）");
        // 防假 Green 切片 T3 + 支持矩阵点亮：census 警示按**会话级有效矩阵**拆分——未点亮类/
        // 本会话未解出几何的类计入「未解析」，仅本次会话实际解出几何的已点亮类显示「已解析显示」
        // （文案单点来源 SupportMatrixNotes）。
        stateNotes.AddRange(SupportMatrixNotes.Build(vm.Session.Unparsed, vm.Session.TchSupport));
        IAuditStore auditStore;
        if (!File.Exists(auditDbPath))
        {
            // Fix Round 1：创建前 ReadAll 空库语义等价 EmptyAuditStore；与 writeAudit
            // 同实例 → 首写后 live-rebuild 可见（首 tx 无需重开窗口）。打开窗口不建库
            // 约定不变——Ensure 仅首 Append 触发。
            auditStore = new LazyWriteAuditStore(auditDbPath);
        }
        else
        {
            try
            {
                auditStore = new SqliteAuditStore(auditDbPath);
            }
            catch (Exception ex)
            {
                auditStore = new EmptyAuditStore();
                stateNotes.Add($"审计库损坏，时间线不可用（{ex.Message}）");
            }
        }
        var audit = new AuditViewModel(auditStore,
            new SnapshotStore(Path.Combine(agentDir, "snapshots")), vm.Session, Canvas, sessionGate);
        Audit = audit;

        var auditHeader = new TextBlock
        {
            Text = "Audit",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        var diffToggle = new ToggleButton { Content = "Diff", Margin = new Thickness(4, 2) };
        // IsCheckedChanged 在值翻转后触发（Click 时序不保证 Toggle 先行）。
        diffToggle.IsCheckedChanged += OnDiffCheckedChanged;
        DiffToggle = diffToggle;

        var auditError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        AuditError = auditError;

        var auditList = new ListBox
        {
            ItemsSource = audit.Transactions,
            ItemTemplate = new FuncDataTemplate<TxGroup>((group, _) =>
                group is null ? new Control() : BuildTxRow(group))
        };
        auditList.SelectionChanged += OnTxSelected;
        AuditList = auditList;
        // 视图闭环 T5：Rebuild 完成（成功或失败）→ live 刷新事务列表（无需重开窗口）。
        audit.TimelineChanged += () =>
        {
            if (AuditList is not null && Audit is not null)
                AuditList.ItemsSource = Audit.Transactions;
        };

        var auditTopRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        auditTopRow.Children.Add(auditHeader);
        auditTopRow.Children.Add(diffToggle);
        if (audit.ErrorMessage is not null)
        {
            auditError.Text = audit.ErrorMessage;
            auditError.IsVisible = true;
        }

        _auditPanel = new DockPanel();
        DockPanel.SetDock(auditTopRow, Dock.Top);
        _auditPanel.Children.Add(auditTopRow);
        DockPanel.SetDock(auditError, Dock.Top);
        _auditPanel.Children.Add(auditError);
        _auditPanel.Children.Add(auditList); // LastChildFill

        // T7：审查签认面板（审计面板上方）。身份默认 Windows 账号 + roles.yaml；
        // 测试可注入 FixedIdentity。Draw 角色 → 按钮禁用；自审 → 行内拒绝信息。
        // 最终审查修复③：roles.yaml 损坏 → 默认 Draw 角色 + 提示；signoffs.json 损坏 →
        // 空签认存储 + 提示（后续 Save 原子写覆盖修复）。窗口构造绝不因状态文件损坏崩溃。
        IIdentityProvider signoffIdentity;
        if (identity is not null)
        {
            signoffIdentity = identity;
        }
        else
        {
            RoleConfig roleConfig;
            try
            {
                roleConfig = RoleConfig.Load(Path.Combine(agentDir, "roles.yaml"));
            }
            catch (Exception ex)
            {
                roleConfig = RoleConfig.Parse("roles: {}"); // 全员默认 Draw
                stateNotes.Add($"roles.yaml 损坏，已降级为默认 Draw 角色（{ex.Message}）");
            }
            signoffIdentity = new WindowsIdentityProvider(roleConfig);
        }
        string signoffPath = Path.Combine(agentDir, "signoffs.json");
        ReviewSignoffStore signoffStore;
        try
        {
            signoffStore = new ReviewSignoffStore(signoffPath);
        }
        catch (Exception ex)
        {
            signoffStore = new ReviewSignoffStore(signoffPath, loadOnConstruct: false);
            stateNotes.Add($"signoffs.json 损坏，签认历史不可用（{ex.Message}）");
        }
        _signoffStore = signoffStore;
        var signoff = new SignoffViewModel(auditStore, signoffStore,
            signoffIdentity, new RoleChecker(), audit.Transactions);
        Signoff = signoff;
        signoff.SignoffsChanged += UpdateSignoffStatus;

        var signoffHeader = new TextBlock
        {
            Text = "Signoff",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        var txSelector = new ComboBox
        {
            ItemsSource = audit.Transactions,
            Width = 300,
            Margin = new Thickness(4, 2),
            ItemTemplate = new FuncDataTemplate<TxGroup>((group, _) =>
                group is null ? new Control() : new TextBlock
                {
                    Text = $"{(group.TxId.Length > 8 ? group.TxId[..8] : group.TxId)} · {group.Operator} · {group.Status}"
                })
        };
        txSelector.SelectionChanged += OnSignoffTxSelected;
        SignoffTxSelector = txSelector;

        var comment = new TextBox { Watermark = "Comment", Width = 240, Margin = new Thickness(4, 2) };
        SignoffComment = comment;

        var approve = new Button { Content = "Approve", Margin = new Thickness(4, 2), IsEnabled = signoff.CanSign };
        approve.Click += (_, _) => _ = SignCoreAsync(approved: true);
        ApproveButton = approve;
        var reject = new Button { Content = "Reject", Margin = new Thickness(4, 2), IsEnabled = signoff.CanSign };
        reject.Click += (_, _) => _ = SignCoreAsync(approved: false);
        RejectButton = reject;

        var signoffStatus = new TextBlock { Margin = new Thickness(6, 2), TextWrapping = TextWrapping.Wrap };
        SignoffStatus = signoffStatus;
        var signoffError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        SignoffError = signoffError;

        // UI 重设计修复：悬浮浮卡宽 340，签核行总宽约 700+ 会被排到卡外（Approve/Reject
        // 不可点）。WrapPanel 按可用宽度换行：340 浮卡内逐行堆叠、经典底栏宽屏保持单行。
        var signoffTopRow = new WrapPanel { Orientation = Orientation.Horizontal };
        signoffTopRow.Children.Add(signoffHeader);
        signoffTopRow.Children.Add(txSelector);
        signoffTopRow.Children.Add(comment);
        signoffTopRow.Children.Add(approve);
        signoffTopRow.Children.Add(reject);

        _signoffPanel = new DockPanel();
        DockPanel.SetDock(signoffTopRow, Dock.Top);
        _signoffPanel.Children.Add(signoffTopRow);
        DockPanel.SetDock(signoffError, Dock.Top);
        _signoffPanel.Children.Add(signoffError);
        _signoffPanel.Children.Add(signoffStatus); // LastChildFill

        // T8：写审计存储——audit.db 存在 → 复用 T6 存储；缺失 → 惰性建库占位
        // （首次 Append 才创建 .cadagent/audit.db；打开窗口不建库，沿用 T6 约定）。
        // Fix Round 1：无库分支 auditStore 已是 LazyWriteAuditStore → 复用同实例
        // （读/写同源，首 tx 后 Audit.Rebuild 即可见）；损坏降级分支仍另建惰性占位。
        IAuditStore writeAudit = auditStore is SqliteAuditStore or LazyWriteAuditStore
            ? auditStore
            : new LazyWriteAuditStore(auditDbPath);
        // §4.1④：采纳审计（rule-adopted）经同一写审计实例 + 同一身份（无第二存储/旁路）。
        _writeAudit = writeAudit;
        _auditIdentity = signoffIdentity;
        _reportAuditStore = writeAudit; // 报告导出审计同源（审计失败→撤销报告）

        // T5：右栏问题清单 VM（in-process check；T10：--skill 目录经 MainViewModel 接线）。
        // 视图闭环 T6：刷新留 check-run 审计（parity CLI check）——写审计复用 T8 存储，
        // 身份与签认同源；构造位于 writeAudit/signoffIdentity 声明之后。
        var issues = new IssuesViewModel(vm.Session, vm.ProjectDir, _skillDirs, Canvas, sessionGate,
            audit: writeAudit, identity: signoffIdentity);
        Issues = issues;
        issues.IssuesChanged += UpdateIssuesPanel;

        // T9：手动编辑视图模型——所有编辑经 StepEngine（无旁路）；写审计复用 T8
        // 存储；身份/角色与签认同源；语义闸口由 VM 按 overlay 存在性注入（镜像 CLI）。
        var edit = new EditViewModel(vm.Session, writeAudit,
            new SnapshotStore(Path.Combine(agentDir, "snapshots")),
            signoffIdentity, new RoleChecker(), vm.ProjectDir, sessionGate: sessionGate);
        Edit = edit;
        edit.EditCompleted += () => RefreshAfterEdit(vm);
        // 最终审查修复②：驳回签认 → 快照回滚（spec §4.1⑥/§5.4）。回调走
        // EditViewModel.UndoAsync（StepEngine.Rollback，无旁路）；UndoAsync 自身
        // 不抛出（失败落 ErrorMessage），这里转成异常供签认 VM 记 ErrorMessage
        // （签认记录已先行落盘，不回撤）。回滚完成触发 EditCompleted → 视图重建。
        signoff.RollbackTx = async txId =>
        {
            await edit.UndoAsync(txId);
            if (edit.ErrorMessage is not null)
                throw new InvalidOperationException(edit.ErrorMessage);
        };

        _toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(4, 2) };
        EditToolbar = _toolbar;
        // T6：输入控件（文字内容/块名/字高/缩放/旋转°/目标层/错误）拆到第二行，
        // 工具岛与经典顶栏共用（两行上下叠放）。
        _toolbarInputs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(4, 2) };
        // T5：幅面选择下拉（入工具栏顶栏，不动主 DockPanel 子序——LastChildFill 教训）。
        // items=幅面名+SheetId；默认首幅面（初始 items 已按首幅面构建，SelectedIndex 先于事件接线）。
        var sheetSelector = new ComboBox
        {
            ItemsSource = _sheets,
            Width = 220,
            Margin = new Thickness(2, 0),
            [ToolTip.TipProperty] = "选择幅面：模型幅面按图框裁剪，布局幅面按视口纸面映射",
            ItemTemplate = new FuncDataTemplate<SheetRecord>((s, _) => s is null ? new Control() : new TextBlock
            {
                Text = $"{s.Name} · {s.SheetId}"
            })
        };
        sheetSelector.SelectedIndex = 0;
        sheetSelector.SelectionChanged += OnSheetSelected;
        SheetSelector = sheetSelector;
        _toolbar.Children.Add(sheetSelector);
        Button Tool(string label, EditTool tool, string tip)
        {
            var b = new Button { Content = label, Margin = new Thickness(2, 0), [ToolTip.TipProperty] = tip };
            b.Click += (_, _) => SetActiveTool(tool);
            _toolbar.Children.Add(b);
            return b;
        }
        // T6：全中文工具标签。
        Tool("选择", EditTool.Select, "选择：点击选中实体（默认工具）");
        // T6：绘制工具（直线/多段线/矩形）收进 split 下拉抽屉——主按钮显示上一次所选绘制工具，
        // 点击即激活；▾ 开合抽屉选工具（经审计管线，见抽屉选项 tooltip）。
        var drawBtn = new Button
        {
            Content = DrawToolLabel(_lastDrawTool),
            Margin = new Thickness(2, 0),
            [ToolTip.TipProperty] = "绘制工具（上一次所选）：点击即激活；▾ 展开选直线/多段线/矩形"
        };
        drawBtn.Click += (_, _) => SetActiveTool(_lastDrawTool);
        DrawToolButton = drawBtn;
        var drawChevron = new Button
        {
            Content = "▾",
            Margin = new Thickness(0, 0, 2, 0),
            Padding = new Thickness(6, 0),
            [ToolTip.TipProperty] = "展开绘制工具：直线 / 多段线 / 矩形"
        };
        drawChevron.Click += (_, _) => ShowDrawToolDrawer(!_drawDrawerOpen);
        DrawToolChevronButton = drawChevron;
        var drawGroup = new StackPanel { Orientation = Orientation.Horizontal };
        drawGroup.Children.Add(drawBtn);
        drawGroup.Children.Add(drawChevron);
        _toolbar.Children.Add(drawGroup);
        Tool("文字", EditTool.Text, "文字：先在工具栏输入内容，再点击放置（字高取输入框，默认 3.5）");
        Tool("移动", EditTool.Move, "移动：点击实体选中，再点击目标点（相对首点位移）");
        // Delete 两段式：首按激活工具 → 画布点击选中 → 再按本按钮确认删除。
        var delete = new Button
        {
            Content = "删除",
            Margin = new Thickness(2, 0),
            [ToolTip.TipProperty] = "选中实体后再次点击确认删除"
        };
        delete.Click += (_, _) => _ = OnDeleteClickAsync();
        _toolbar.Children.Add(delete);
        Tool("改图层", EditTool.ChangeLayer, "改层：点击实体选中，再从层下拉选择目标层");
        Tool("插入块", EditTool.InsertBlock, "插块：先在工具栏输入块名，再点击放置");
        // 项2 Plan-2 T5：改文字——点击文字/属性图元（或先用其他工具选中），按文字内容框内容改写
        // （空=清空；实例级，无块定义确认）。目标须文字类实体或 Insert 属性（AttributeTag）。
        Tool("改文字", EditTool.SetText, "改文字：点击文字/属性图元，用文字内容框内容改写（空=清空）");
        // manual-room T5：矩形/多段线 与 直线 收进绘制抽屉（见 DrawToolDrawer/PickDrawTool）：
        // 矩形两击对角点 → 闭合多段线；多段线逐点点击、点回首点成环收尾（kind 均 add-polyline，
        // 经既有编辑管道：view-edit 审计 + 准入闸，Yellow 拦）。
        var undo = new Button
        {
            Content = "撤销",
            Margin = new Thickness(2, 0),
            IsEnabled = false,
            [ToolTip.TipProperty] = "撤销最近一次编辑事务（StepEngine.Rollback，审计留痕）"
        };
        undo.Click += OnUndoClick;
        _toolbar.Children.Add(undo);
        UndoButton = undo;

        // 项2 Plan-3 T6：子图元模式 Toggle（默认关）。开=块子图元按块定义编辑（全实例生效，
        // 每次执行前模态确认 + 实例计数）；关=旧语义（模型幅面整父、布局幅面行内提示）。
        var subEntityToggle = new ToggleButton
        {
            Content = "子图元",
            Margin = new Thickness(2, 0),
            IsChecked = false,
            [ToolTip.TipProperty] = "子图元模式：块内编辑影响所有引用实例（默认关）"
        };
        subEntityToggle.IsCheckedChanged += (_, _) => Canvas?.Invalidate(); // 状态栏提示同步
        SubEntityToggle = subEntityToggle;
        _toolbar.Children.Add(subEntityToggle);

        // T6：中文 watermark（文字内容/块名；字高/缩放/旋转° 原已中文）。
        var textInput = new TextBox { Watermark = "文字内容", Width = 140, Margin = new Thickness(2, 0) };
        EditTextInput = textInput;
        _toolbarInputs.Children.Add(textInput);
        var blockInput = new TextBox { Watermark = "块名", Width = 120, Margin = new Thickness(2, 0) };
        EditBlockInput = blockInput;
        _toolbarInputs.Children.Add(blockInput);
        // 视图闭环 T9：字高/缩放/旋转°输入（镜像 textInput/blockInput 装配模式）。
        var heightInput = new TextBox { Watermark = "字高", Width = 60, Margin = new Thickness(2, 0), Text = "3.5" };
        TextHeightInput = heightInput;
        _toolbarInputs.Children.Add(heightInput);
        var scaleInput = new TextBox { Watermark = "缩放", Width = 60, Margin = new Thickness(2, 0), Text = "1" };
        BlockScaleInput = scaleInput;
        _toolbarInputs.Children.Add(scaleInput);
        var rotationInput = new TextBox { Watermark = "旋转°", Width = 60, Margin = new Thickness(2, 0), Text = "0" };
        BlockRotationInput = rotationInput;
        _toolbarInputs.Children.Add(rotationInput);
        var layerSelector = new ComboBox
        {
            ItemsSource = layers.Layers.Select(l => l.Name).ToList(),
            PlaceholderText = "layer",
            Width = 120,
            Margin = new Thickness(2, 0)
        };
        layerSelector.SelectionChanged += OnEditLayerSelected;
        EditLayerSelector = layerSelector;
        _toolbarInputs.Children.Add(layerSelector);
        var editError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            Foreground = Brushes.IndianRed,
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center
        };
        EditError = editError;
        _toolbarInputs.Children.Add(editError);

        // T6：绘制工具抽屉（直线/多段线/矩形）——控件常驻树内，IsVisible 开合。
        DrawToolDrawer = BuildDrawToolDrawer();

        Canvas.ToolClickHandler = OnCanvasToolClick;

        // T8 纠偏 tab：Scan → 不明确图层列表（证据 + 类下拉 + Map + Isolate）。
        // T10：--skill 别名经 ScanAsync(_skillDirs) 接线（别名命中层不再不明确）。
        var semantic = new SemanticViewModel(vm.Session, vm.ProjectDir, Canvas, writeAudit, signoffIdentity,
            sessionGate: sessionGate);
        Semantic = semantic;
        semantic.SemanticChanged += UpdateSemanticPanel;
        // 天读证据：扫描/映射落盘后重读 overlay（DeepRead 在下方构造——事件首触发前已就绪）。
        semantic.SemanticChanged += ReloadDeepRead;

        var semanticHeader = new TextBlock
        {
            Text = "语义纠偏",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4),
            TextWrapping = TextWrapping.Wrap
        };
        _semanticHeader = semanticHeader;
        var scan = new Button { Content = "Scan", Margin = new Thickness(4, 2) };
        scan.Click += OnScanClick;
        SemanticScanButton = scan;

        var semanticError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        SemanticError = semanticError;

        var ambiguousList = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<AmbiguousLayer>((a, _) =>
                a is null ? new Control() : BuildAmbiguousRow(a))
        };
        AmbiguousList = ambiguousList;

        _semanticPanel = new DockPanel();
        DockPanel.SetDock(semanticHeader, Dock.Top);
        _semanticPanel.Children.Add(semanticHeader);
        DockPanel.SetDock(scan, Dock.Top);
        _semanticPanel.Children.Add(scan);
        DockPanel.SetDock(semanticError, Dock.Top);
        _semanticPanel.Children.Add(semanticError);
        _semanticPanel.Children.Add(ambiguousList); // LastChildFill

        // T8 裁定 tab：规则列表 + 强制力覆盖/豁免 + 理由/解读 + Apply；
        // 裁定成功 → 问题清单自动刷新（事件联动，无需手动 Refresh）。
        var adjudication = new AdjudicationViewModel(vm.ProjectDir, _skillDirs, writeAudit, signoffIdentity);
        Adjudication = adjudication;
        adjudication.AdjudicationsChanged += () =>
        {
            UpdateAdjudicationPanel();
            _ = issues.RefreshAsync(); // 联动：裁定生效 → 问题清单重评
        };

        var adjudicationHeader = new TextBlock
        {
            Text = "规则裁定",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4)
        };
        var ruleList = new ListBox
        {
            ItemsSource = adjudication.Rules,
            Height = 160,
            ItemTemplate = new FuncDataTemplate<Rule>((r, _) =>
                r is null ? new Control() : new TextBlock
                {
                    Text = $"{r.Id} · {r.Force} · {r.Source.Clause}",
                    Margin = new Thickness(4, 2),
                    TextWrapping = TextWrapping.Wrap
                })
        };
        AdjudicationRuleList = ruleList;

        var forceSelector = new ComboBox
        {
            ItemsSource = new[] { "(default)", "Mandatory", "Recommended", "Informational" },
            SelectedIndex = 0,
            Width = 150,
            Margin = new Thickness(4, 2)
        };
        ForceOverrideSelector = forceSelector;
        var exempt = new CheckBox { Content = "Exempt", Margin = new Thickness(4, 2) };
        ExemptCheck = exempt;
        var forceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        forceRow.Children.Add(forceSelector);
        forceRow.Children.Add(exempt);

        var reason = new TextBox { Watermark = "Reason (必填)", Margin = new Thickness(4, 2) };
        AdjudicationReason = reason;
        var interpretation = new TextBox { Watermark = "Interpretation", Margin = new Thickness(4, 2) };
        AdjudicationInterpretation = interpretation;
        var apply = new Button { Content = "Apply", Margin = new Thickness(4, 2) };
        apply.Click += OnAdjudicateClick;
        AdjudicationApplyButton = apply;

        var adjudicationError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        AdjudicationError = adjudicationError;

        var adjudicationList = new ListBox
        {
            ItemsSource = adjudication.Adjudications,
            ItemTemplate = new FuncDataTemplate<Adjudication>((a, _) =>
                a is null ? new Control() : new TextBlock
                {
                    Text = $"{a.RuleId} → {(a.Exempt ? "exempt" : a.ForceOverride?.ToString() ?? "default")} · {a.Reason}",
                    Margin = new Thickness(4, 2),
                    TextWrapping = TextWrapping.Wrap
                })
        };
        AdjudicationList = adjudicationList;

        var adjudicationControls = new StackPanel { Spacing = 2 };
        adjudicationControls.Children.Add(forceRow);
        adjudicationControls.Children.Add(reason);
        adjudicationControls.Children.Add(interpretation);
        adjudicationControls.Children.Add(apply);

        _adjudicationPanel = new DockPanel();
        DockPanel.SetDock(adjudicationHeader, Dock.Top);
        _adjudicationPanel.Children.Add(adjudicationHeader);
        DockPanel.SetDock(ruleList, Dock.Top);
        _adjudicationPanel.Children.Add(ruleList);
        DockPanel.SetDock(adjudicationControls, Dock.Top);
        _adjudicationPanel.Children.Add(adjudicationControls);
        DockPanel.SetDock(adjudicationError, Dock.Top);
        _adjudicationPanel.Children.Add(adjudicationError);
        _adjudicationPanel.Children.Add(adjudicationList); // LastChildFill：当前裁定列表

        // 视图闭环 T10：④纠偏计划预览面板（spec §4.1④）。生产装配复用
        // writeAudit/signoffIdentity/sessionGate（与编辑/签认同源，无审计旁路）；
        // headless 测试经 planPreview 可选参注入 fake client VM。
        PlanPreview = planPreview ?? new PlanPreviewViewModel(vm.Session, vm.ProjectDir,
            writeAudit, signoffIdentity, new RoleChecker(), sessionGate);

        // chat-dialog T8：多轮对话 VM（吸收计划页输入/生成入口）。生产装配与计划预览
        // 同源（writeAudit/signoffIdentity/PlanPreview）；headless 测试经 chat 可选参注入
        // fake route 客户端 VM。MessagesChanged 经 Dispatcher.Post 回 UI 线程刷新面板。
        Chat = chat ?? new ChatViewModel(vm.Session, vm.ProjectDir, vm.SkillDirs, writeAudit, signoffIdentity, PlanPreview);
        Chat.MessagesChanged += () => Dispatcher.UIThread.Post(UpdateChatPanel);
        if (Chat.AdminExecutor is null) Chat.AdminExecutor = ExecuteChatAdminAsync;

        var chatHeader = new TextBlock { Text = "对话", FontWeight = FontWeight.Bold, Margin = new Thickness(6, 4) };
        var chatSession = new ComboBox { Margin = new Thickness(4, 2), HorizontalAlignment = HorizontalAlignment.Stretch };
        ChatSessionSelector = chatSession;
        chatSession.SelectionChanged += OnChatSessionSelected;
        var newChat = new Button { Content = "新对话", Margin = new Thickness(4, 2) };
        newChat.Click += OnNewChatClick;
        NewChatButton = newChat;
        var chatStale = new TextBlock
        {
            Text = "图纸已变化，旧对话仅作参考", Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange, IsVisible = false
        };
        ChatStaleBanner = chatStale;
        var chatMessages = new ItemsControl
        {
            ItemTemplate = new FuncDataTemplate<ChatMessageRow>((row, _) =>
                row is null ? new Control() : new TextBlock
                {
                    Text = (row.Role == "user" ? "你：" : "助手：") + row.Text,
                    TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(4, 2)
                })
        };
        ChatMessagesList = chatMessages;
        var chatInput = new TextBox
        {
            Watermark = "输入需求，或 /rooms /storeys /building /clause <词> /check /help",
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 56, Margin = new Thickness(4, 2)
        };
        ChatInput = chatInput;
        var chatSend = new Button { Content = "发送", Margin = new Thickness(4, 2) };
        chatSend.Click += OnChatSendClick;
        ChatSendButton = chatSend;
        // T8 修复轮 1（发现 2）：取消当前轮按钮（spec §5.1 用户取消 H-4 入口）——
        // 仅 Chat.IsBusy 时可用（UpdateChatPanel 同步），Click → Chat.Cancel()。
        var chatCancel = new Button { Content = "取消", Margin = new Thickness(4, 2), IsEnabled = false };
        chatCancel.Click += OnChatCancelClick;
        ChatCancelButton = chatCancel;
        var chatSendRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        chatSendRow.Children.Add(newChat);
        chatSendRow.Children.Add(chatSend);
        chatSendRow.Children.Add(chatCancel);

        var planError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        PlanError = planError;

        // 出境同意提示（首次云端出境；ConfirmEgress(true/false) 应答编排回调）。
        var egressPrompt = new TextBlock { Margin = new Thickness(6, 2), TextWrapping = TextWrapping.Wrap };
        EgressPromptText = egressPrompt;
        var egressConfirm = new Button { Content = "确认发送", Margin = new Thickness(4, 2) };
        egressConfirm.Click += (_, _) => { PlanPreview?.ConfirmEgress(true); UpdatePlanPanel(); };
        ConfirmEgressButton = egressConfirm;
        var egressReject = new Button { Content = "拒绝", Margin = new Thickness(4, 2) };
        egressReject.Click += (_, _) => { PlanPreview?.ConfirmEgress(false); UpdatePlanPanel(); };
        RejectEgressButton = egressReject;
        var egressButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        egressButtons.Children.Add(egressConfirm);
        egressButtons.Children.Add(egressReject);
        var egressSection = new StackPanel { Spacing = 2, IsVisible = false };
        egressSection.Children.Add(egressPrompt);
        egressSection.Children.Add(egressButtons);
        EgressConsentSection = egressSection;

        // 预览步骤列表（kind + params JSON 文本）+ 确认执行/拒绝（ConfirmPlan 应答）。
        var previewList = new ItemsControl
        {
            ItemTemplate = new FuncDataTemplate<StepSpec>((s, _) =>
                s is null ? new Control() : new TextBlock
                {
                    Text = $"{s.Kind} {s.Params.GetRawText()}",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11,
                    Margin = new Thickness(4, 2)
                })
        };
        PlanPreviewList = previewList;
        var confirmPlan = new Button { Content = "确认执行", Margin = new Thickness(4, 2) };
        confirmPlan.Click += (_, _) => { _planConfirmPending = false; PlanPreview?.ConfirmPlan(true); UpdatePlanPanel(); };
        ConfirmPlanButton = confirmPlan;
        var rejectPlan = new Button { Content = "拒绝", Margin = new Thickness(4, 2) };
        rejectPlan.Click += (_, _) => { _planConfirmPending = false; PlanPreview?.ConfirmPlan(false); UpdatePlanPanel(); };
        RejectPlanButton = rejectPlan;
        var previewButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        previewButtons.Children.Add(confirmPlan);
        previewButtons.Children.Add(rejectPlan);
        var previewSection = new DockPanel { IsVisible = false };
        DockPanel.SetDock(previewButtons, Dock.Bottom);
        previewSection.Children.Add(previewButtons);
        previewSection.Children.Add(new ScrollViewer { Content = previewList }); // LastChildFill
        PlanPreviewSection = previewSection;

        var planStatus = new TextBlock { Margin = new Thickness(6, 2), TextWrapping = TextWrapping.Wrap };
        PlanStatusText = planStatus;

        // 对话面板（chat-dialog T8）：吸收原计划页——预览/出境/状态/错误控件原样搬入，
        // 输入与发送=对话链路（Draw 路由复用 PlanPreview 编排，无审计旁路）。
        _chatPanel = new DockPanel();
        DockPanel.SetDock(chatHeader, Dock.Top); _chatPanel.Children.Add(chatHeader);
        DockPanel.SetDock(chatSession, Dock.Top); _chatPanel.Children.Add(chatSession);
        DockPanel.SetDock(chatStale, Dock.Top); _chatPanel.Children.Add(chatStale);
        DockPanel.SetDock(chatSendRow, Dock.Top); _chatPanel.Children.Add(chatSendRow);
        var chatScroll = new ScrollViewer { Content = chatMessages, MinHeight = 120 };
        DockPanel.SetDock(chatScroll, Dock.Top); _chatPanel.Children.Add(chatScroll);
        DockPanel.SetDock(planError, Dock.Top); _chatPanel.Children.Add(planError);
        DockPanel.SetDock(egressSection, Dock.Top); _chatPanel.Children.Add(egressSection);
        DockPanel.SetDock(planStatus, Dock.Top); _chatPanel.Children.Add(planStatus);
        DockPanel.SetDock(previewSection, Dock.Top); _chatPanel.Children.Add(previewSection);
        DockPanel.SetDock(chatInput, Dock.Bottom); _chatPanel.Children.Add(chatInput);

        // 事件 marshal：VM 事件在编排线程触发（Task.Run）→ Dispatcher.Post 回 UI 线程。
        // PreviewReady 处理时置位轮次闸（启用确认/拒绝按钮）——新一轮计划已显示方可应答。
        PlanPreview.PreviewReady += () => Dispatcher.UIThread.Post(() => { _planConfirmPending = true; UpdatePlanPanel(); });
        PlanPreview.RunCompleted += () => Dispatcher.UIThread.Post(UpdatePlanPanel);
        PlanPreview.EgressConsentRequired += () => Dispatcher.UIThread.Post(UpdatePlanPanel);
        PlanPreview.PlanExecuted += () => Dispatcher.UIThread.Post(() =>
        {
            RefreshAfterEdit(vm);
            _ = Issues?.RefreshAsync();
            Audit?.Rebuild();
        });

        // 天读证据 tab（只读）：从 .cadagent/semantic.json 重建五区（原生参数/炸开证据/
        // 符号候选/块定义/证据状态）+ 中心线叠加开关。不写审计、不落盘；刷新时机=
        // 初始加载 / 语义扫描·映射完成（SemanticChanged 追加订阅）/ 编辑后 RefreshAfterEdit。
        var deepRead = new DeepReadViewModel(
            Path.Combine(vm.ProjectDir, ".cadagent"), () => SafeDrawingHash(vm));
        DeepRead = deepRead;

        var deepReadHeader = new TextBlock
        {
            Text = "天读证据",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4),
            TextWrapping = TextWrapping.Wrap
        };
        DeepReadHeader = deepReadHeader;

        var showCenterlines = new CheckBox
        {
            Content = "显示中心线",
            IsChecked = false,
            Margin = new Thickness(4, 2)
        };
        showCenterlines.IsCheckedChanged += (_, _) =>
        {
            if (Canvas is not null) Canvas.ShowCenterlines = showCenterlines.IsChecked == true;
        };
        DeepReadShowCenterlines = showCenterlines;

        var deepReadError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        DeepReadError = deepReadError;

        ListBox nativeList = DeepReadSection<NativeParamRow>(deepRead.NativeRows, r =>
            $"{r.Handle} · {r.ObjectName} · {r.Class} · {r.Layer} · {(r.ReadOk ? "可读" : "读参失败")}"
            + $"{Environment.NewLine}{r.ParamsSummary}"
            + (r.FailReason is null ? "" : $" · 原因：{r.FailReason}"));
        ListBox explodeList = DeepReadSection<ExplodeRow>(deepRead.ExplodeRows, r =>
            $"{r.Handle} · {r.RxClass} · {(r.FullyExplodable ? "全炸" : "未全炸")}"
            + $" · 基元 {r.PrimitiveCount} · 残 TDb {r.NestedTdbCount}{(r.Degenerate ? " · 退化" : "")}"
            + (r.FailReasonsSummary is null ? "" : $"{Environment.NewLine}{r.FailReasonsSummary}"));
        ListBox symbolList = DeepReadSection<SymbolCandidateRow>(deepRead.SymbolRows, r =>
            $"{r.Handle} · {r.BlockName} · {r.Kind} · {r.ClassHint}");
        ListBox blockDefList = DeepReadSection<BlockDefRow>(deepRead.BlockDefRows,
            FormatBlockDefRow,
            r => r.IsCurrentDrawing == false
                ? "来源哈希不一致（图纸可能已编辑或来自他图）：块定义计数不得与当前图纸混读"
                : null);
        ListBox evidenceList = DeepReadSection<EvidenceStateRow>(deepRead.EvidenceRows, r =>
            $"{r.Handle} · 参数 {r.ParamsState} · 炸开 {r.ExplodeState}{Environment.NewLine}{r.Advisory}");
        DeepReadNativeList = nativeList;
        DeepReadExplodeList = explodeList;
        DeepReadSymbolList = symbolList;
        DeepReadBlockDefList = blockDefList;
        DeepReadEvidenceList = evidenceList;

        // 行点击 → 画布按句柄定位（a/b/e 区有句柄；块定义区无句柄不接）。
        nativeList.SelectionChanged += (_, _) =>
        {
            if (nativeList.SelectedItem is NativeParamRow row) LocateDeepReadHandle(row.Handle);
        };
        explodeList.SelectionChanged += (_, _) =>
        {
            if (explodeList.SelectedItem is ExplodeRow row) LocateDeepReadHandle(row.Handle);
        };
        evidenceList.SelectionChanged += (_, _) =>
        {
            if (evidenceList.SelectedItem is EvidenceStateRow row) LocateDeepReadHandle(row.Handle);
        };

        _deepReadSectionHeaders[0] = DeepReadSectionHeader("原生参数");
        _deepReadSectionHeaders[1] = DeepReadSectionHeader("炸开证据");
        _deepReadSectionHeaders[2] = DeepReadSectionHeader("符号候选");
        _deepReadSectionHeaders[3] = DeepReadSectionHeader("块定义");
        _deepReadSectionHeaders[4] = DeepReadSectionHeader("证据状态");

        var deepReadSections = new StackPanel { Spacing = 2 };
        ListBox[] deepReadLists = { nativeList, explodeList, symbolList, blockDefList, evidenceList };
        for (int i = 0; i < deepReadLists.Length; i++)
        {
            deepReadSections.Children.Add(_deepReadSectionHeaders[i]);
            deepReadSections.Children.Add(deepReadLists[i]);
        }

        _deepReadPanel = new DockPanel();
        DockPanel.SetDock(deepReadHeader, Dock.Top);
        _deepReadPanel.Children.Add(deepReadHeader);
        DockPanel.SetDock(showCenterlines, Dock.Top);
        _deepReadPanel.Children.Add(showCenterlines);
        DockPanel.SetDock(deepReadError, Dock.Top);
        _deepReadPanel.Children.Add(deepReadError);
        _deepReadPanel.Children.Add(new ScrollViewer { Content = deepReadSections }); // LastChildFill

        // 切片#2 T9：房间候选确认 tab（列表 + 确认/驳回 + 房间/障碍只读叠加开关）。
        // 确认/驳回一律走 RoomConfirmationService（与 CLI 同一入口，不变量 10）；View 不触发 COM
        // 深读——overlay 无候选时只提示「需先在 CLI 跑 semantic scan」。
        // 审计/落盘用注入委托：writeAudit（同源 IAuditStore）+ overlay.Save（先落盘后审计）。
        // 修复轮 I2：错误行控件必须先于 overlay 加载赋值——TryLoadRoomOverlay 失败时
        // SetRoomOverlayError 才能把「semantic.json 读取失败」落到红字行（原先错误行在
        // 加载之后才创建，打开窗口时的损坏被静默吞掉，只剩「无候选」提示误导操作者）。
        var roomError = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            IsVisible = false
        };
        RoomCandidateError = roomError;

        _roomOverlayPath = Path.Combine(agentDir, "semantic.json");
        _roomOverlay = TryLoadRoomOverlay();
        var roomCandidates = new RoomCandidateViewModel(
            _roomOverlay,
            () => SafeDrawingHash(vm) ?? "",
            entry => _writeAudit?.Append(entry),
            () => _roomOverlay!.Save(_roomOverlayPath),
            _auditIdentity);
        RoomCandidates = roomCandidates;
        // 修复轮 I1：确认与驳回成功都走 Changed → 重推画布叠加（驳回后 Rejected=true）与
        // 头部计数；所有拒绝路径（stale/已驳回/未选中/落盘失败）经 StatusMessage 的
        // PropertyChanged 同样驱动 UpdateRoomPanel，拒绝理由落到面板状态文本。
        roomCandidates.Changed += UpdateRoomPanel;
        roomCandidates.PropertyChanged += OnRoomCandidatePropertyChanged;

        var roomHeader = new TextBlock
        {
            Text = "房间候选",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4),
            TextWrapping = TextWrapping.Wrap
        };
        RoomCandidateHeader = roomHeader;

        var showRooms = new CheckBox
        {
            Content = "显示房间",
            IsChecked = false,
            Margin = new Thickness(4, 2)
        };
        showRooms.IsCheckedChanged += (_, _) =>
        {
            if (Canvas is not null) Canvas.ShowRooms = showRooms.IsChecked == true;
        };
        ShowRoomsCheck = showRooms;

        var showObstacles = new CheckBox
        {
            Content = "显示障碍",
            IsChecked = false,
            Margin = new Thickness(4, 2)
        };
        showObstacles.IsCheckedChanged += (_, _) =>
        {
            if (Canvas is not null) Canvas.ShowObstacles = showObstacles.IsChecked == true;
        };
        ShowObstaclesCheck = showObstacles;

        var roomOverlayToggles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        roomOverlayToggles.Children.Add(showRooms);
        roomOverlayToggles.Children.Add(showObstacles);

        // manual-room T6：「从选中图形设为房间」+ 房间名输入框（可留空）——Click 走
        // TryMakeRoomFromSelection（与 CLI semantic make-room 同一服务 ManualRoomService，
        // 无第二套几何/去重逻辑；只改 overlay 不动图纸）。
        var roomNameInput = new TextBox
        {
            Watermark = "房间名（可留空）",
            Margin = new Thickness(4, 2)
        };
        RoomNameInput = roomNameInput;
        var makeRoom = new Button { Content = "从选中图形设为房间", Margin = new Thickness(4, 2) };
        makeRoom.Click += (_, _) => TryMakeRoomFromSelection();
        MakeRoomButton = makeRoom;
        var makeRoomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        makeRoomRow.Children.Add(makeRoom);
        makeRoomRow.Children.Add(roomNameInput);

        ListBox roomList = DeepReadSection<RoomCandidateRow>(roomCandidates.Rows, r =>
            $"{r.Id} · {r.Name ?? "—"} · {r.SheetId ?? "—"} · {r.AreaText} · {r.ConfidenceText}"
            + $"{Environment.NewLine}{r.StateText}");
        roomList.Height = 220;
        roomList.SelectionChanged += (_, _) =>
        {
            roomCandidates.SelectedRow = roomList.SelectedItem as RoomCandidateRow;
            LocateRoomRow(roomCandidates.SelectedRow);
        };
        RoomCandidateList = roomList;

        var confirmRoom = new Button { Content = "确认", Margin = new Thickness(4, 2) };
        confirmRoom.Click += (_, _) => roomCandidates.ConfirmCommand.Execute(null);
        RoomConfirmButton = confirmRoom;
        var rejectRoom = new Button { Content = "驳回", Margin = new Thickness(4, 2) };
        rejectRoom.Click += (_, _) => roomCandidates.RejectCommand.Execute(null);
        RoomRejectButton = rejectRoom;
        var refreshRoom = new Button { Content = "刷新", Margin = new Thickness(4, 2) };
        refreshRoom.Click += (_, _) => ReloadRoomCandidates(); // 重读磁盘 overlay + 重推叠加/面板
        var roomButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        roomButtons.Children.Add(confirmRoom);
        roomButtons.Children.Add(rejectRoom);
        roomButtons.Children.Add(refreshRoom);

        var roomStatus = new TextBlock { Margin = new Thickness(6, 2), TextWrapping = TextWrapping.Wrap };
        RoomCandidateStatus = roomStatus;

        _roomCandidatePanel = new DockPanel();
        DockPanel.SetDock(roomHeader, Dock.Top);
        _roomCandidatePanel.Children.Add(roomHeader);
        DockPanel.SetDock(roomError, Dock.Top);
        _roomCandidatePanel.Children.Add(roomError);
        DockPanel.SetDock(roomOverlayToggles, Dock.Top);
        _roomCandidatePanel.Children.Add(roomOverlayToggles);
        DockPanel.SetDock(makeRoomRow, Dock.Top);
        _roomCandidatePanel.Children.Add(makeRoomRow);
        DockPanel.SetDock(roomButtons, Dock.Top);
        _roomCandidatePanel.Children.Add(roomButtons);
        DockPanel.SetDock(roomStatus, Dock.Top);
        _roomCandidatePanel.Children.Add(roomStatus);
        _roomCandidatePanel.Children.Add(roomList); // LastChildFill：列表占满其余区域

        // 刷新时机：初始加载（构造内已 Refresh）/ 语义扫描·映射完成（SemanticChanged）/ 画布下拉“刷新”。
        semantic.SemanticChanged += ReloadRoomCandidates;
        UpdateRoomPanel();

        // chat-dialog T8：设置 tab（SettingsViewModel 直接读写 .cadagent 侧车配置，
        // 与 CLI 互通；key 输入框 PasswordChar 掩码、状态行只显三态不回显明文）。
        var settings = new SettingsViewModel(vm.ProjectDir);
        Settings = settings;

        var settingsHeader = new TextBlock
        {
            Text = "设置",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 4)
        };

        // ---- LLM 档案区块：列表 + 四框 + 保存/设为活动/删除/测试 ----
        var llmHeader = new TextBlock
        {
            Text = "LLM 档案",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 2)
        };
        var llmList = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<ProviderProfile>((p, _) =>
                p is null ? new Control() : new TextBlock
                {
                    Text = $"{p.Name} · {p.Model} · {(string.Equals(p.Name, settings.ActiveLlmProfile, StringComparison.OrdinalIgnoreCase) ? "★" : "")}",
                    Margin = new Thickness(2, 1)
                })
        };
        SettingsLlmList = llmList;
        var llmName = new TextBox { Watermark = "名称", Margin = new Thickness(4, 2) };
        SettingsLlmName = llmName;
        var llmEndpoint = new TextBox { Watermark = "Endpoint", Margin = new Thickness(4, 2) };
        SettingsLlmEndpoint = llmEndpoint;
        var llmModel = new TextBox { Watermark = "模型", Margin = new Thickness(4, 2) };
        SettingsLlmModel = llmModel;
        // 密钥掩码：PasswordChar 遮蔽输入；空=保持既有 key 不覆盖（SaveLlmProfile 口径）。
        var llmKey = new TextBox { Watermark = "API Key（空=保持不变）", PasswordChar = '•', Margin = new Thickness(4, 2) };
        SettingsLlmKey = llmKey;
        var llmStatus = new TextBlock { Margin = new Thickness(6, 2), TextWrapping = TextWrapping.Wrap };
        SettingsLlmStatus = llmStatus;
        void RefreshSettingsStatus()
        {
            string name = llmName.Text?.Trim() ?? "";
            llmStatus.Text = name.Length == 0 ? "" : $"key: {settings.KeyStatus(name)}";
            string ename = SettingsEmbedName?.Text?.Trim() ?? "";
            if (SettingsEmbedStatus is not null)
                SettingsEmbedStatus.Text = ename.Length == 0 ? "" : $"key: {settings.KeyStatus(ename)}";
            if (SettingsMineruStatus is not null)
                SettingsMineruStatus.Text = $"token: {settings.MineruTokenStatus}";
        }
        // 保存/删除/切活动后刷新列表文字（条目含活动星标）。
        void RefreshSettingsLists()
        {
            settings.Reload();
            llmList.ItemsSource = settings.LlmProfiles;
            if (SettingsEmbedList is not null) SettingsEmbedList.ItemsSource = settings.EmbeddingProfiles;
            RefreshSettingsStatus();
        }
        llmList.SelectionChanged += (_, _) =>
        {
            if (llmList.SelectedItem is not ProviderProfile p) return;
            llmName.Text = p.Name;
            llmEndpoint.Text = p.Endpoint;
            llmModel.Text = p.Model;
            llmKey.Text = ""; // 密钥永不回显
            RefreshSettingsStatus();
        };
        var llmSave = new Button { Content = "保存", Margin = new Thickness(4, 2) };
        llmSave.Click += (_, _) =>
        {
            // C1（终审修复波）：非法输入（endpoint/model）经 ProfileValidator 抛
            // InvalidProfileException——同步 Click lambda 无 catch 即崩进程。镜像
            // OnChatSendClick catch 口径：异常入错误通道（状态行）绝不崩进程（Imp#2 降级不变量）。
            try
            {
                string name = llmName.Text?.Trim() ?? "";
                if (name.Length == 0) { llmStatus.Text = "请先填写档案名"; return; }
                string key = llmKey.Text ?? "";
                // C2：vision=false、policy=CloudAllowed 仅为新建档案默认值；编辑既有档案
                // 保留其 vision/DataPolicy（SaveLlmProfile 内部取 existing），出境策略保真。
                settings.SaveLlmProfile(name, llmEndpoint.Text ?? "", llmModel.Text ?? "",
                    visionCapable: false, DataPolicy.CloudAllowed, key.Length == 0 ? null : key);
                RefreshSettingsLists();
            }
            catch (Exception ex) { llmStatus.Text = ex.Message; }
        };
        SettingsLlmSaveButton = llmSave;
        var llmUse = new Button { Content = "设为活动", Margin = new Thickness(4, 2) };
        llmUse.Click += (_, _) =>
        {
            try
            {
                string name = llmName.Text?.Trim() ?? "";
                if (name.Length == 0) { llmStatus.Text = "请先选择或填写档案名"; return; }
                settings.SetActiveLlmProfile(name);
                RefreshSettingsLists();
            }
            catch (Exception ex) { llmStatus.Text = ex.Message; } // C1：未存档名 SetActive 抛 → 状态行
        };
        SettingsLlmUseButton = llmUse;
        var llmDelete = new Button { Content = "删除", Margin = new Thickness(4, 2) };
        llmDelete.Click += (_, _) =>
        {
            try
            {
                string name = llmName.Text?.Trim() ?? "";
                if (name.Length == 0) { llmStatus.Text = "请先选择或填写档案名"; return; }
                settings.RemoveLlmProfile(name);
                RefreshSettingsLists();
            }
            catch (Exception ex) { llmStatus.Text = ex.Message; } // C1：文件 IO 异常 → 状态行
        };
        SettingsLlmDeleteButton = llmDelete;
        var llmTest = new Button { Content = "测试", Margin = new Thickness(4, 2) };
        llmTest.Click += async (_, _) =>
        {
            try
            {
                string name = llmName.Text?.Trim() ?? "";
                if (name.Length == 0) { llmStatus.Text = "请先选择或填写档案名"; return; }
                llmStatus.Text = await settings.TestLlmAsync(name);
            }
            catch (Exception ex) { llmStatus.Text = ex.Message; } // C1：测试链异常 → 状态行（async void 同口径）
        };
        SettingsLlmTestButton = llmTest;
        var llmButtons = new WrapPanel { Margin = new Thickness(2, 0) };
        llmButtons.Children.Add(llmSave);
        llmButtons.Children.Add(llmUse);
        llmButtons.Children.Add(llmDelete);
        llmButtons.Children.Add(llmTest);

        // ---- 嵌入档案区块：列表 + 四框 + 保存/设为活动/删除（dimension/batch/timeout 用默认值）----
        var embedHeader = new TextBlock
        {
            Text = "嵌入档案",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 2)
        };
        var embedList = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<EmbeddingProfile>((p, _) =>
                p is null ? new Control() : new TextBlock
                {
                    Text = $"{p.Name} · {p.Model} · {(string.Equals(p.Name, settings.ActiveEmbeddingProfile, StringComparison.OrdinalIgnoreCase) ? "★" : "")}",
                    Margin = new Thickness(2, 1)
                })
        };
        SettingsEmbedList = embedList;
        var embedName = new TextBox { Watermark = "名称", Margin = new Thickness(4, 2) };
        SettingsEmbedName = embedName;
        var embedEndpoint = new TextBox { Watermark = "Endpoint", Margin = new Thickness(4, 2) };
        SettingsEmbedEndpoint = embedEndpoint;
        var embedModel = new TextBox { Watermark = "模型", Margin = new Thickness(4, 2) };
        SettingsEmbedModel = embedModel;
        var embedKey = new TextBox { Watermark = "API Key（空=保持不变）", PasswordChar = '•', Margin = new Thickness(4, 2) };
        SettingsEmbedKey = embedKey;
        var embedStatus = new TextBlock { Margin = new Thickness(6, 2), TextWrapping = TextWrapping.Wrap };
        SettingsEmbedStatus = embedStatus;
        embedList.SelectionChanged += (_, _) =>
        {
            if (embedList.SelectedItem is not EmbeddingProfile p) return;
            embedName.Text = p.Name;
            embedEndpoint.Text = p.Endpoint;
            embedModel.Text = p.Model;
            embedKey.Text = ""; // 密钥永不回显
            RefreshSettingsStatus();
        };
        var embedSave = new Button { Content = "保存", Margin = new Thickness(4, 2) };
        embedSave.Click += (_, _) =>
        {
            try // C1：非法输入/IO 异常 → 状态行，不崩进程（镜像 llmSave 口径）
            {
                string name = embedName.Text?.Trim() ?? "";
                if (name.Length == 0) { embedStatus.Text = "请先填写档案名"; return; }
                string key = embedKey.Text ?? "";
                // C2：dimension/batch/timeout 仅为新建档案默认值；编辑既有档案保留既有
                // dimension（与向量索引对齐，防 1024 重置错配），见 SaveEmbeddingProfile。
                settings.SaveEmbeddingProfile(name, embedEndpoint.Text ?? "", embedModel.Text ?? "",
                    dimension: 1024, batchSize: 20, timeoutSeconds: 60, key.Length == 0 ? null : key);
                RefreshSettingsLists();
            }
            catch (Exception ex) { embedStatus.Text = ex.Message; }
        };
        SettingsEmbedSaveButton = embedSave;
        var embedUse = new Button { Content = "设为活动", Margin = new Thickness(4, 2) };
        embedUse.Click += (_, _) =>
        {
            try
            {
                string name = embedName.Text?.Trim() ?? "";
                if (name.Length == 0) { embedStatus.Text = "请先选择或填写档案名"; return; }
                settings.SetActiveEmbeddingProfile(name);
                RefreshSettingsLists();
            }
            catch (Exception ex) { embedStatus.Text = ex.Message; } // C1：未存档名 SetActiveEmbedding 抛 → 状态行
        };
        SettingsEmbedUseButton = embedUse;
        var embedDelete = new Button { Content = "删除", Margin = new Thickness(4, 2) };
        embedDelete.Click += (_, _) =>
        {
            try
            {
                string name = embedName.Text?.Trim() ?? "";
                if (name.Length == 0) { embedStatus.Text = "请先选择或填写档案名"; return; }
                settings.RemoveEmbeddingProfile(name);
                RefreshSettingsLists();
            }
            catch (Exception ex) { embedStatus.Text = ex.Message; } // C1：文件 IO 异常 → 状态行
        };
        SettingsEmbedDeleteButton = embedDelete;
        var embedButtons = new WrapPanel { Margin = new Thickness(2, 0) };
        embedButtons.Children.Add(embedSave);
        embedButtons.Children.Add(embedUse);
        embedButtons.Children.Add(embedDelete);

        // ---- MinerU 区块：模式/语言/公式/表格/Token + 保存 ----
        var mineruHeader = new TextBlock
        {
            Text = "MinerU",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 2)
        };
        var mineruMode = new ComboBox
        {
            ItemsSource = Enum.GetNames<MineruMode>(),
            Margin = new Thickness(4, 2),
            SelectedIndex = (int)settings.Mineru.Mode
        };
        SettingsMineruMode = mineruMode;
        var mineruLanguage = new TextBox { Watermark = "语言（默认 ch）", Text = settings.Mineru.Language, Margin = new Thickness(4, 2) };
        SettingsMineruLanguage = mineruLanguage;
        var mineruFormula = new CheckBox { Content = "公式", IsChecked = settings.Mineru.EnableFormula, Margin = new Thickness(4, 2) };
        SettingsMineruFormula = mineruFormula;
        var mineruTable = new CheckBox { Content = "表格", IsChecked = settings.Mineru.EnableTable, Margin = new Thickness(4, 2) };
        SettingsMineruTable = mineruTable;
        var mineruToken = new TextBox { Watermark = "Token（空=保持不变）", PasswordChar = '•', Margin = new Thickness(4, 2) };
        SettingsMineruToken = mineruToken;
        var mineruStatus = new TextBlock { Margin = new Thickness(6, 2), TextWrapping = TextWrapping.Wrap };
        SettingsMineruStatus = mineruStatus;
        var mineruSave = new Button { Content = "保存", Margin = new Thickness(4, 2) };
        mineruSave.Click += (_, _) =>
        {
            try // C1：Enum.Parse/文件 IO 异常 → 状态行，不崩进程（镜像 llmSave 口径）
            {
                MineruMode mode = mineruMode.SelectedItem is string s ? Enum.Parse<MineruMode>(s) : MineruMode.Auto;
                var options = new MineruOptions(mode, mineruLanguage.Text ?? "ch",
                    mineruFormula.IsChecked == true, mineruTable.IsChecked == true);
                string token = mineruToken.Text ?? "";
                settings.SaveMineru(options, token.Length == 0 ? null : token);
                RefreshSettingsLists();
            }
            catch (Exception ex) { mineruStatus.Text = ex.Message; }
        };
        SettingsMineruSaveButton = mineruSave;

        // ---- 界面布局区块（T7）：悬浮（默认）/ 经典（回滚）即时切换 + 持久化 ----
        var layoutHeader = new TextBlock
        {
            Text = "界面布局",
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, 8, 0, 2)
        };
        var layoutCombo = new ComboBox
        {
            ItemsSource = new[] { "悬浮布局（默认）", "经典布局（回滚）" },
            Width = 220,
            Margin = new Thickness(4, 2),
            // 初始选中=启动读到的布局（此处 CurrentLayout 尚未由 ApplyLayout 赋值，取 initialLayout）；
            // 先设 SelectedIndex 再挂 SelectionChanged → 初始赋值不触发保存。
            SelectedIndex = initialLayout.Layout == UiLayout.Classic ? 1 : 0
        };
        var layoutStatus = new TextBlock
        {
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            // 错误行用设计令牌 DangerBrush（不用硬编码色；未命中时回退内置红）
            Foreground = this.TryFindResource("DangerBrush", out var dangerObj) && dangerObj is IBrush dangerBrush
                ? dangerBrush
                : Brushes.IndianRed
        };
        SettingsLayoutStatus = layoutStatus;
        // Spec §5：说明文案「切换即时生效」——令牌暗色小字（TextDimBrush / Font11）。
        var layoutHint = new TextBlock
        {
            Text = "切换即时生效",
            Margin = new Thickness(6, 2),
            TextWrapping = TextWrapping.Wrap,
            FontSize = this.TryFindResource("Font11", out var hintFontObj) && hintFontObj is double hintFontSize
                ? hintFontSize
                : 11d,
            Foreground = this.TryFindResource("TextDimBrush", out var dimObj) && dimObj is IBrush dimBrush
                ? dimBrush
                : Brushes.Gray
        };
        layoutCombo.SelectionChanged += (_, _) =>
        {
            if (_syncingLayoutCombo) return;
            if (layoutCombo.SelectedIndex is not (0 or 1)) { SyncLayoutCombo(); return; }
            var target = layoutCombo.SelectedIndex == 1 ? UiLayout.Classic : UiLayout.Floating;
            if (target == CurrentLayout) return; // 选已是当前布局：no-op（不重建、不保存）
            SetLayoutForTest(target); // 保存失败在内部入状态行并回滚选中，不抛
        };
        LayoutCombo = layoutCombo;

        var settingsSections = new StackPanel { Spacing = 2 };
        settingsSections.Children.Add(llmHeader);
        settingsSections.Children.Add(llmList);
        settingsSections.Children.Add(llmName);
        settingsSections.Children.Add(llmEndpoint);
        settingsSections.Children.Add(llmModel);
        settingsSections.Children.Add(llmKey);
        settingsSections.Children.Add(llmButtons);
        settingsSections.Children.Add(llmStatus);
        settingsSections.Children.Add(embedHeader);
        settingsSections.Children.Add(embedList);
        settingsSections.Children.Add(embedName);
        settingsSections.Children.Add(embedEndpoint);
        settingsSections.Children.Add(embedModel);
        settingsSections.Children.Add(embedKey);
        settingsSections.Children.Add(embedButtons);
        settingsSections.Children.Add(embedStatus);
        settingsSections.Children.Add(mineruHeader);
        settingsSections.Children.Add(mineruMode);
        settingsSections.Children.Add(mineruLanguage);
        settingsSections.Children.Add(mineruFormula);
        settingsSections.Children.Add(mineruTable);
        settingsSections.Children.Add(mineruToken);
        settingsSections.Children.Add(mineruSave);
        settingsSections.Children.Add(mineruStatus);
        settingsSections.Children.Add(layoutHeader);
        settingsSections.Children.Add(layoutCombo);
        settingsSections.Children.Add(layoutHint);
        settingsSections.Children.Add(layoutStatus);

        _settingsPanel = new DockPanel();
        DockPanel.SetDock(settingsHeader, Dock.Top);
        _settingsPanel.Children.Add(settingsHeader);
        _settingsPanel.Children.Add(new ScrollViewer { Content = settingsSections }); // LastChildFill
        RefreshSettingsLists(); // 初始装配：列表/状态行就位

        // Task 4：面板装配移至 BuildClassicLayout / BuildFloatingLayout（双布局共用同一批控件实例）。
        // 最终审查修复③：状态文件损坏降级提示汇总（窗口照常构造、图纸照常渲染）。
        // 必须先于 DrawingCanvas 加入经典 dock：DockPanel LastChildFill 只填充最后一个子控件。
        if (stateNotes.Count > 0)
        {
            ErrorMessage = string.Join("；", stateNotes);
            var note = new TextBlock
            {
                Margin = new Thickness(8, 2),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.IndianRed,
                Text = ErrorMessage
            };
            StateNote = note;
        }
        _canvasControl = new DrawingCanvas(Canvas, canvasOptions);

        // ---- 无边框壳：Row0 自绘标题栏(36) + Row1 布局宿主（Task 4 起由 ApplyLayout 装双布局）----
        var titleText = new TextBlock
        {
            Text = $"CadAgent — {vm.Title}",
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0),
            Foreground = (IBrush?)this.FindResource("TextBrush") ?? Brushes.White,
        };
        TitleText = titleText;
        Button WinBtn(string glyph, string tip, Action onClick, string? cls = null)
        {
            var b = new Button
            {
                Content = glyph,
                [ToolTip.TipProperty] = tip,
                Width = 44,
                Height = 36,
                Padding = new Thickness(0),
                MinHeight = 0,
                CornerRadius = new CornerRadius(0),
                BorderThickness = new Thickness(0),
                // 审查 Finding 2：不设局部 Background（否则压过 .danger 样式）——
                // 普通钮走 Button ControlTheme 默认底，关闭钮由 class "danger" 给红底。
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
        Grid.SetColumn(titleSpacer, 0);
        titleGrid.Children.Add(titleSpacer);
        Grid.SetColumn(titleText, 0);
        titleGrid.Children.Add(titleText); // 标题叠在 star 列左侧（spacer 占满 star 列作拖动热区）
        Grid.SetColumn(titleBtns, 1);
        titleGrid.Children.Add(titleBtns);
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

        _layoutHost = new ContentControl();
        var layoutHost = _layoutHost;
        _layoutHost = layoutHost;
        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition(new GridLength(36)));
        shell.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
        Grid.SetRow(titleBar, 0);
        shell.Children.Add(titleBar);
        Grid.SetRow(layoutHost, 1);
        shell.Children.Add(layoutHost);
        Content = shell;

        // T5：Esc 关未钉浮卡（钉住不关）；与 RaiseEscForTest/HandleEsc 同一处理函数。
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && HandleEsc()) e.Handled = true;
        };

        // Task 4：按界面布局偏好装配双布局之一（缺省悬浮；坏 JSON → 已回退悬浮并披露）。
        ApplyLayout(initialLayout.Layout);

        Canvas.RenderInvalidated += OnCanvasInvalidated;
        // 项3 T5：画布注记在 Render 末尾才产出（RenderInvalidated 早于渲染）——改由注记事件驱动
        // 状态栏文本刷新；只改 Status 文本，绝不再触发画布重绘。窗口关闭时解绑（防事件滞留）。
        _canvasControl.RenderNoteChanged += OnCanvasRenderNoteChanged;
        Closed += OnWindowClosed;
        UpdateIssuesPanel();
        UpdateSemanticPanel();
        UpdateAdjudicationPanel();
        UpdatePlanPanel();
        UpdateChatPanel(); // 对话面板初始装配（消息列表/发送按钮态/会话下拉）
        UpdateDeepReadPanel(); // 天读证据：初始加载已在 VM 构造完成，此处发布行/计数/开关态
        if (adjudication.ErrorMessage is not null) SetAdjudicationError(adjudication.ErrorMessage);
        // 坏 ui-layout.json → 回退悬浮 + 走既有错误披露通道（置于 UpdatePlanPanel 之后，防被清空）。
        if (initialLayout.Corrupt)
            SetPlanError("界面布局配置文件损坏，已回退为悬浮布局（ui-layout.json）");
    }

    // ===== Task 4：双布局构建器 + ApplyLayout + ActivatePanel =====

    /// <summary>
    /// 经典布局（原 dock 装配原样）：左 TabControl(220) + 顶工具栏 + 右问题清单(320)
    /// + 底审计(160)/签核(96)/状态栏 + 画布填充（LastChildFill 必须在最后）。
    /// </summary>
    private DockPanel BuildClassicLayout()
    {
        // 面板尺寸由布局构建器设置（控件本身不再硬编码；悬浮卡内重置为 NaN 自适应）。
        _layersPanel!.Width = 220;
        _issuesPanel!.Width = 320;
        _auditPanel!.Height = 160;
        _signoffPanel!.Height = 96;
        _canvasControl!.Margin = new Thickness(0);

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
        // T6：经典顶栏 = 工具行 + 输入行 上下两行（+ 绘制抽屉默认隐藏的一行）。
        var toolbarRow = new StackPanel { Orientation = Orientation.Vertical };
        toolbarRow.Children.Add(_toolbar!);
        if (_toolbarInputs is not null) toolbarRow.Children.Add(_toolbarInputs);
        if (DrawToolDrawer is Border classicDrawer) toolbarRow.Children.Add(classicDrawer);
        DockPanel.SetDock(toolbarRow, Dock.Top); dock.Children.Add(toolbarRow);
        DockPanel.SetDock(tabs, Dock.Left); dock.Children.Add(tabs);
        DockPanel.SetDock(_issuesPanel, Dock.Right); dock.Children.Add(_issuesPanel);
        if (StateNote is not null)
        {
            StateNote.HorizontalAlignment = HorizontalAlignment.Stretch;
            StateNote.VerticalAlignment = VerticalAlignment.Stretch;
            StateNote.Margin = new Thickness(8, 2);
            DockPanel.SetDock(StateNote, Dock.Bottom); dock.Children.Add(StateNote);
        }
        dock.Children.Add(_canvasControl); // LastChildFill
        return dock;
    }

    /// <summary>
    /// 悬浮布局（T4 最小骨架，交互 T5/T6 完善）：画布铺满 + 52px 左轨 + 浮卡 + 工具岛 + 状态浮签。
    /// 所有 overlay 叠在画布之上（Grid 子序：画布最底）。
    /// </summary>
    private Grid BuildFloatingLayout()
    {
        var root = new Grid(); // 画布铺满，overlay 全部叠在其上
        _canvasControl!.Margin = new Thickness(0);
        root.Children.Add(_canvasControl);

        // 悬浮卡内面板不继承经典固定尺寸（由卡片宽度自适应）。
        _layersPanel!.Width = double.NaN;
        _issuesPanel!.Width = double.NaN;
        _auditPanel!.Height = double.NaN;
        _signoffPanel!.Height = double.NaN;

        RailHost = BuildRail();
        root.Children.Add(RailHost);

        // 真机验收修复：浮卡 z 须高于工具岛（spec §4「浮卡 z 高于工具岛（叠压可接受，稿同）」）——
        // 先加工具岛、后加浮卡，使宽窗口下工具岛不再盖住卡头（✕/钉住 chip 可达）。
        ToolbarIsland = BuildIsland();
        root.Children.Add(ToolbarIsland);

        FloatingCard = BuildFloatCard(out _floatCardTitle, out _floatCardContentHost);
        root.Children.Add(FloatingCard);

        if (DrawToolDrawer is Border drawer)
        {
            // T6：绘制抽屉叠在岛上（root 子序在岛之后 → z 更高；常驻树内，IsVisible 开合）。
            // 子序仍在浮卡之后：临时下拉菜单可显示在卡上。
            drawer.IsVisible = _drawDrawerOpen;
            root.Children.Add(drawer);
        }
        StatusPill = BuildStatusPill();
        root.Children.Add(StatusPill);

        if (StateNote is not null)
        {
            // 悬浮下状态注记仍可见（底左，避开状态浮签）。
            StateNote.HorizontalAlignment = HorizontalAlignment.Left;
            StateNote.VerticalAlignment = VerticalAlignment.Bottom;
            StateNote.Margin = new Thickness(60, 0, 12, 48);
            root.Children.Add(StateNote);
        }

        ShowCard(0); // 默认打开第 0 页（图层），与经典默认选中第 0 Tab 对齐
        return root;
    }

    /// <summary>T5 rail：52px 左轨，视觉顺序=上组 7 面板（0..6）+ 分隔线 + 下组 问题(7)/签核(9)/审计(8)；
    /// 页号语义不变（7=问题清单 8=审计 9=签核），10 项全接线。</summary>
    private Border BuildRail()
    {
        // 下组视觉顺序 问题 → 签核 → 审计，但页号仍为 7/9/8（PanelContent/PageTitle/OpenFromRail 按页号）。
        var upper = PanelTitles.Select((t, i) => (Title: t, Page: i)).ToList();
        var lower = new List<(string Title, int Page)> { ("问题", 7), ("签核", 9), ("审计", 8) };
        var stack = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4, Margin = new Thickness(4) };
        foreach (var (title, page) in upper) stack.Children.Add(BuildRailButton(title, page));
        // 分组分隔线（1px 水平线，宽约 26 居中，StrokeBrush）。
        stack.Children.Add(new Border
        {
            Name = "RailSeparator",
            Width = 26,
            Height = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4),
            Background = (IBrush?)this.FindResource("StrokeBrush") ?? Brushes.DimGray,
        });
        foreach (var (title, page) in lower) stack.Children.Add(BuildRailButton(title, page));
        return new Border
        {
            Width = RailWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = (IBrush?)this.FindResource("SurfaceBrush") ?? Brushes.Black,
            BorderBrush = (IBrush?)this.FindResource("StrokeBrush") ?? Brushes.DimGray,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { Content = stack },
        };
    }

    /// <summary>rail 单项按钮（Tag=page、Click→OpenFromRail(page)、ToolTip=标题；标签按 2 字换行）。</summary>
    private Button BuildRailButton(string title, int page)
    {
        // 真机验收修复：52px 轨内单行 4 字标签被截断（「天读证据」→「天读证」）——
        // 改用可换行 TextBlock（4 字按 2+2 断行），10 项完整可读；Tag/Click/ToolTip 不变。
        var label = new TextBlock
        {
            Text = WrapRailTitle(title),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = this.TryFindResource("Font11", out var railFontObj) && railFontObj is double railFontSize
                ? railFontSize
                : 11,
            LineHeight = 14,
            Foreground = this.TryFindResource("TextBrush", out var railFgObj) && railFgObj is IBrush railFg
                ? railFg
                : Brushes.White,
        };
        var b = new Button
        {
            Content = label,
            Tag = page,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(0, 6),
            [ToolTip.TipProperty] = title,
        };
        b.Click += (_, _) => OpenFromRail(page); // T5：10 项全接线（开/关/换卡/钉住切换）
        return b;
    }

    /// <summary>rail 标签断行：≤2 字单行；更长按每 2 字一行（4 字 → 「天读\n证据」「房间\n候选」）。</summary>
    private static string WrapRailTitle(string title)
    {
        if (title.Length <= 2) return title;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < title.Length; i++)
        {
            if (i > 0 && i % 2 == 0) sb.Append('\n');
            sb.Append(title[i]);
        }
        return sb.ToString();
    }

    /// <summary>T4 最小浮卡：标题行（含钉住 chip + 关闭）+ 面板内容宿主；T5 扩展开合/钉住/动画。</summary>
    private Border BuildFloatCard(out TextBlock title, out Control contentHost)
    {
        title = new TextBlock
        {
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 6),
            Text = PageTitle(0),
        };
        var pin = new Button
        {
            Content = PinLabel,
            Margin = new Thickness(4, 4, 0, 4),
            Padding = new Thickness(6, 0),
            MinHeight = 0,
            [ToolTip.TipProperty] = PinTooltip,
        };
        pin.Click += (_, _) => PinToggle();
        PinButton = pin;
        var close = new Button
        {
            Content = "✕",
            Margin = new Thickness(4),
            Padding = new Thickness(6, 0),
            MinHeight = 0,
            [ToolTip.TipProperty] = "关闭",
        };
        close.Click += (_, _) => CloseCard();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        header.Children.Add(title);
        Grid.SetColumn(pin, 1);
        header.Children.Add(pin);
        Grid.SetColumn(close, 2);
        header.Children.Add(close);
        UpdatePinButton();

        var host = new ContentControl();
        contentHost = host;
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        body.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
        Grid.SetRow(header, 0);
        body.Children.Add(header);
        Grid.SetRow(host, 1);
        body.Children.Add(host);

        return new Border
        {
            Width = FloatCardWidthDefault, // 初始 340；ShowCard 按页改 360/340（对话/问题清单 360）
            MaxHeight = FloatCardMaxHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = FloatCardMargin,
            Background = (IBrush?)this.FindResource("SurfaceBrush") ?? Brushes.Black,
            BorderBrush = (IBrush?)this.FindResource("StrokeBrush") ?? Brushes.DimGray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = body,
            // T5：开卡入场过渡（RenderTransform −16→0 + Opacity 0→1，200ms OutCubic）。
            // ShowCard 直接置目标值（本地值立即可读），过渡由 Transitions 驱动。
            Opacity = 0,
            RenderTransform = CardHiddenTransform,
            Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = CardTransitionDuration,
                    Easing = new CubicEaseOut(),
                },
                new TransformOperationsTransition
                {
                    Property = Visual.RenderTransformProperty,
                    Duration = CardTransitionDuration,
                    Easing = new CubicEaseOut(),
                },
            },
        };
    }

    /// <summary>T6 工具岛：圆角 12 + Surface 底 + 投影；主体两行（工具行 + 输入行），
    /// 折叠把手（FoldIslandButton）切换 _islandBody 显隐。</summary>
    private Border BuildIsland()
    {
        _islandBody = new StackPanel { Orientation = Orientation.Vertical };
        _islandBody.Children.Add(_toolbar!);
        if (_toolbarInputs is not null) _islandBody.Children.Add(_toolbarInputs);

        var fold = new Button
        {
            Content = "收起",
            Margin = new Thickness(2),
            Padding = new Thickness(6, 0),
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            [ToolTip.TipProperty] = "折叠/展开工具岛",
        };
        fold.Click += (_, _) => ToggleIslandFold();
        FoldIslandButton = fold;

        var outer = new StackPanel { Orientation = Orientation.Vertical };
        outer.Children.Add(fold);
        outer.Children.Add(_islandBody);

        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(4, 2, 4, 4),
            Background = (IBrush?)this.FindResource("SurfaceBrush") ?? Brushes.Black,
            BorderBrush = (IBrush?)this.FindResource("StrokeBrush") ?? Brushes.DimGray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 8, Blur = 24, Spread = 0, Color = Color.FromArgb(0x73, 0, 0, 0) }),
            Child = outer,
        };
    }

    /// <summary>T6 绘制工具抽屉（默认收起，控件常驻树内）：直线/多段线/矩形 三选项。</summary>
    private Border BuildDrawToolDrawer()
    {
        Button Option(string label, EditTool tool, string tip)
        {
            var b = new Button
            {
                Content = label,
                Margin = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                [ToolTip.TipProperty] = tip,
            };
            b.Click += (_, _) => PickDrawTool(tool);
            return b;
        }
        var line = Option("直线", EditTool.Line, "画线：第一击设起点，第二击提交（经审计管线）");
        var polyline = Option("多段线", EditTool.Polyline, "画闭合多段线：逐点点击，点回首点成环收尾（模型空间）");
        var rect = Option("矩形", EditTool.Rect, "画矩形：两击对角点 → 闭合多段线（经审计管线，Yellow 图拦）");
        DrawLineOption = line;
        DrawPolylineOption = polyline;
        DrawRectOption = rect;
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        stack.Children.Add(line);
        stack.Children.Add(polyline);
        stack.Children.Add(rect);
        return new Border
        {
            MinWidth = 96,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 96, 0, 0), // 近似落在岛上工具行下方（抽屉浮层）
            Padding = new Thickness(2),
            Background = (IBrush?)this.FindResource("SurfaceBrush") ?? Brushes.Black,
            BorderBrush = (IBrush?)this.FindResource("StrokeBrush") ?? Brushes.DimGray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 8, Blur = 24, Spread = 0, Color = Color.FromArgb(0x73, 0, 0, 0) }),
            Child = stack,
            IsVisible = false,
        };
    }

    /// <summary>T6：绘制工具显示名（主按钮/抽屉统一口径）。</summary>
    private static string DrawToolLabel(EditTool tool) => tool switch
    {
        EditTool.Polyline => "多段线",
        EditTool.Rect => "矩形",
        _ => "直线",
    };

    /// <summary>T6：开合绘制抽屉（IsVisible 切换；控件常驻树内）。</summary>
    public void ShowDrawToolDrawer(bool open)
    {
        _drawDrawerOpen = open;
        if (DrawToolDrawer is not null) DrawToolDrawer.IsVisible = open;
    }

    /// <summary>T6：抽屉选绘制工具——记上次所选 + 主按钮文字同步 + 激活工具 + 关抽屉。</summary>
    public void PickDrawTool(EditTool tool)
    {
        if (_editBusy || _diffBusy || ChatBusy) return; // T6 修复轮 1：忙态结构闸（镜像 SetActiveTool；防先改 _lastDrawTool/主按钮文案而 SetActiveTool 被拦 → 文案-工具不一致）
        if (tool is not (EditTool.Line or EditTool.Polyline or EditTool.Rect)) return;
        _lastDrawTool = tool;
        if (DrawToolButton is not null) DrawToolButton.Content = DrawToolLabel(tool);
        SetActiveTool(tool);
        ShowDrawToolDrawer(false);
    }

    /// <summary>T6：工具岛主体当前是否展开（悬浮布局）。</summary>
    public bool IslandBodyVisible => _islandBody?.IsVisible ?? false;

    /// <summary>T6：折叠把手——切换工具岛主体显隐并同步把手文案。</summary>
    public void ToggleIslandFold()
    {
        if (_islandBody is null) return;
        _islandBody.IsVisible = !_islandBody.IsVisible;
        if (FoldIslandButton is not null) FoldIslandButton.Content = _islandBody.IsVisible ? "收起" : "展开";
    }

    /// <summary>T4 最小状态浮签：包 _statusText 的 Border。</summary>
    private Border BuildStatusPill()
    {
        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(60, 0, 0, 8),
            Padding = new Thickness(4, 0),
            Background = (IBrush?)this.FindResource("SurfaceBrush") ?? Brushes.Black,
            BorderBrush = (IBrush?)this.FindResource("StrokeBrush") ?? Brushes.DimGray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = _statusText,
        };
    }

    /// <summary>页号 → 面板控件（0..6 七面板 + 7=问题清单 8=审计 9=签核）。</summary>
    private Control? PanelContent(int page) => page switch
    {
        0 => _layersPanel,
        1 => _semanticPanel,
        2 => _adjudicationPanel,
        3 => _chatPanel,
        4 => _deepReadPanel,
        5 => _roomCandidatePanel,
        6 => _settingsPanel,
        7 => _issuesPanel,
        8 => _auditPanel,
        9 => _signoffPanel,
        _ => null,
    };

    /// <summary>页号 → 卡标题（0..6 用 PanelTitles；7..9 问题清单/审计/签核）。</summary>
    private string PageTitle(int page) =>
        page >= 0 && page < PanelTitles.Count ? PanelTitles[page] : page switch
        {
            7 => "问题清单",
            8 => "审计",
            9 => "签核",
            _ => "",
        };

    /// <summary>浮卡悬浮形态：左贴 rail 右、顶对齐、限高 560。</summary>
    private void ApplyFloatCardForm()
    {
        if (FloatingCard is null) return;
        FloatingCard.Margin = FloatCardMargin;
        FloatingCard.HorizontalAlignment = HorizontalAlignment.Left;
        FloatingCard.VerticalAlignment = VerticalAlignment.Top;
        FloatingCard.MaxHeight = FloatCardMaxHeight;
    }

    /// <summary>钉住形态：贴左 rail 侧固定通栏、画布左让位（52 + 当前卡宽：对话/问题清单 412，其余 392）。</summary>
    private void ApplyPinnedCardForm()
    {
        if (FloatingCard is not null)
        {
            FloatingCard.Margin = PinnedCardMargin;
            FloatingCard.HorizontalAlignment = HorizontalAlignment.Left;
            FloatingCard.VerticalAlignment = VerticalAlignment.Stretch;
            FloatingCard.MaxHeight = double.PositiveInfinity;
        }
        if (_canvasControl is not null)
        {
            double cardWidth = FloatingCard is not null && !double.IsNaN(FloatingCard.Width)
                ? FloatingCard.Width
                : FloatCardWidthDefault;
            _canvasControl.Margin = new Thickness(RailWidth + cardWidth, 0, 0, 0);
        }
    }

    /// <summary>卡头钉住 chip 文案/ToolTip 同步（未钉=「钉住」；已钉=「取消钉住」）。</summary>
    private void UpdatePinButton()
    {
        if (PinButton is null) return;
        bool pinned = PinnedPage is not null;
        PinButton.Content = pinned ? UnpinLabel : PinLabel;
        ToolTip.SetTip(PinButton, pinned ? UnpinTooltip : PinTooltip);
    }

    /// <summary>恢复画布满幅（取消钉住/关闭钉住卡）。</summary>
    private void RestoreCanvasFullWidth()
    {
        if (_canvasControl is not null) _canvasControl.Margin = new Thickness(0);
    }

    /// <summary>
    /// T5 浮卡展示（单卡模型）：设 OpenCardPage、切标题/面板内容；若旧卡钉住则自动取消钉住
    /// （钉住只保留一页；旧钉住页回滚为关闭）；悬浮形态 + 入场动画目标值。
    /// </summary>
    private void ShowCard(int page)
    {
        Control? content = PanelContent(page);
        if (content is null || FloatingCard is null) return;
        if (PinnedPage is not null)
        {
            PinnedPage = null;
            RestoreCanvasFullWidth();
        }
        UpdatePinButton(); // 新卡/切页恒为悬浮态 → chip 回「钉住」
        FloatingCard.Width = CardWidthFor(page); // 宽度先设：后续钉住让位按当前卡宽计算
        if (_floatCardTitle is not null) _floatCardTitle.Text = PageTitle(page);
        if (_floatCardContentHost is ContentControl cc)
        {
            cc.Content = null; // 先摘旧页，保证同一时刻仅一页在浮卡内
            cc.Content = content;
        }
        OpenCardPage = page;
        ApplyFloatCardForm();
        FloatingCard.IsVisible = true;
        FloatingCard.Opacity = 1; // 目标值（过渡 0→1 由 Transitions 驱动）
        FloatingCard.RenderTransform = CardShownTransform; // 目标值（过渡 −16→0）
    }

    /// <summary>摘旧布局：清旧容器子级与 TabItem.Content，释放共享控件的父级（画布/面板实例保留）。</summary>
    private void DetachLayout()
    {
        if (_layoutHost?.Content is DockPanel old)
        {
            // 经典：先摘 TabItem.Content（否则面板仍挂在旧 TabItem 上），再清 dock 子级。
            if (LeftTabs is not null)
            {
                foreach (var ti in LeftTabs.Items.OfType<TabItem>()) ti.Content = null;
                LeftTabs.Items.Clear();
            }
            old.Children.Clear();
            LeftTabs = null;
        }
        else if (_layoutHost?.Content is Panel oldPanel)
        {
            // 悬浮：清 root Grid 子级（画布/rail/浮卡/工具岛/状态浮签/注记一并摘除）。
            oldPanel.Children.Clear();
        }
        // 浮卡内容宿主/工具岛/状态浮签仍持有面板/工具栏/状态文本的父级——必须先摘除，
        // 否则换布局重新挂入同一实例会因“已有父级”失败。
        if (_floatCardContentHost is ContentControl cc) cc.Content = null;
        _floatCardContentHost = null;
        if (FloatingCard is not null) { FloatingCard.Child = null; FloatingCard.IsVisible = false; }
        if (ToolbarIsland is not null) ToolbarIsland.Child = null;
        // T6：工具行/输入行/绘制抽屉可能仍挂在旧包装 StackPanel（岛主体或经典顶栏行）内——
        // 必须先摘离父级，否则换布局重挂同一实例会因“已有父级”失败。
        DetachFromParent(_toolbar);
        DetachFromParent(_toolbarInputs);
        DetachFromParent(DrawToolDrawer);
        if (StatusPill is not null) StatusPill.Child = null;
        if (RailHost is not null) RailHost.Child = null;
        RailHost = null; FloatingCard = null; ToolbarIsland = null; StatusPill = null;
        PinButton = null;
        _islandBody = null;
        FoldIslandButton = null;
        _drawDrawerOpen = false;
        if (DrawToolDrawer is not null) DrawToolDrawer.IsVisible = false;
        OpenCardPage = null;
        PinnedPage = null;
        RestoreCanvasFullWidth();
        if (_layoutHost is not null) _layoutHost.Content = null;
    }

    /// <summary>T6：把控件从其父容器摘离（Panel/Border/ContentControl 三种包装）。</summary>
    private static void DetachFromParent(Control? c)
    {
        if (c is null) return;
        switch (c.Parent)
        {
            case Panel p: p.Children.Remove(c); break;
            case Border b when ReferenceEquals(b.Child, c): b.Child = null; break;
            case ContentControl cc when ReferenceEquals(cc.Content, c): cc.Content = null; break;
        }
    }

    /// <summary>切换布局：摘旧 → 重建 → 挂 _layoutHost.Content；CurrentLayout 更新，LeftTabs 仅经典非 null。</summary>
    public void ApplyLayout(UiLayout layout)
    {
        DetachLayout();
        CurrentLayout = layout;
        _layoutHost!.Content = layout == UiLayout.Classic ? BuildClassicLayout() : BuildFloatingLayout();
    }

    /// <summary>
    /// T7：切换并持久化界面布局（设置下拉与测试同一路径：Save → ApplyLayout）。
    /// 保存失败不抛：错误明文入设置布局状态行，下拉选中回滚到实际 CurrentLayout，
    /// 不留「选中≠实际布局」的半切换态；成功清空状态行。
    /// </summary>
    public void SetLayoutForTest(UiLayout layout)
    {
        try
        {
            UiLayoutStore.Save(_projectDir, layout);
        }
        catch (Exception ex)
        {
            if (SettingsLayoutStatus is not null) SettingsLayoutStatus.Text = "布局保存失败：" + ex.Message;
            SyncLayoutCombo();
            return;
        }
        ApplyLayout(layout);
        if (SettingsLayoutStatus is not null) SettingsLayoutStatus.Text = "";
        SyncLayoutCombo();
    }

    /// <summary>T7：把设置下拉选中同步到 CurrentLayout（重入护栏内，不触发保存）。</summary>
    private void SyncLayoutCombo()
    {
        if (LayoutCombo is null) return;
        _syncingLayoutCombo = true;
        try { LayoutCombo.SelectedIndex = CurrentLayout == UiLayout.Classic ? 1 : 0; }
        finally { _syncingLayoutCombo = false; }
    }

    /// <summary>经典=切 LeftTabs 第 index 项；悬浮=打开第 index 张卡（0..9 全接线，T5）。</summary>
    public void ActivatePanel(int index)
    {
        if (CurrentLayout == UiLayout.Classic)
        {
            if (LeftTabs is not null && index >= 0 && index < LeftTabs.ItemCount) LeftTabs.SelectedIndex = index;
            return;
        }
        ShowCard(index);
    }

    // T5 交互（单卡模型：同一时刻仅 1 张卡，浮或钉；rail 开/关/换卡/钉住/Esc/画布点击收起）：
    /// <summary>
    /// rail 点击入口：点已钉住页 → 取消钉住回悬浮；点当前未钉页 → 关闭（toggle）；
    /// 其他页 → 开卡（换卡/自动取消旧钉住）。
    /// </summary>
    public void OpenFromRail(int page)
    {
        if (PanelContent(page) is null) return;
        if (PinnedPage == page) { Unpin(); return; }
        if (OpenCardPage == page) { CloseCard(); return; }
        ShowCard(page);
    }

    /// <summary>关闭卡（浮卡或钉住卡）；清内容 + 隐藏 + 复位入场过渡起点；钉住时恢复画布满幅。</summary>
    public void CloseCard()
    {
        bool wasPinned = PinnedPage is not null;
        OpenCardPage = null;
        PinnedPage = null;
        if (_floatCardContentHost is ContentControl cc) cc.Content = null;
        if (FloatingCard is not null)
        {
            FloatingCard.IsVisible = false;
            FloatingCard.Opacity = 0;
            FloatingCard.RenderTransform = CardHiddenTransform;
        }
        if (wasPinned)
        {
            ApplyFloatCardForm();
            RestoreCanvasFullWidth();
        }
        UpdatePinButton(); // 关闭后（含钉住卡）chip 恒回「钉住」
    }

    /// <summary>
    /// 钉住切换：浮卡 → 钉住（贴左 rail 侧通栏 + 画布左让位 52+360）；
    /// 钉住 → 取消钉住（回悬浮态，画布恢复满幅）。无卡时 no-op。
    /// </summary>
    public void PinToggle()
    {
        if (PinnedPage is not null) { Unpin(); return; }
        if (OpenCardPage is int p) Pin(p);
    }

    private void Pin(int page)
    {
        PinnedPage = page;
        OpenCardPage = null;
        if (FloatingCard is not null) FloatingCard.Width = CardWidthFor(page); // 宽度先设再算让位
        ApplyPinnedCardForm();
        if (FloatingCard is not null) FloatingCard.IsVisible = true;
        UpdatePinButton();
    }

    private void Unpin()
    {
        if (PinnedPage is not int p) return;
        PinnedPage = null;
        OpenCardPage = p; // 回到悬浮态（同一控件 FloatingCard 承载两态，IsVisible 保持 true）
        ApplyFloatCardForm();
        RestoreCanvasFullWidth();
        UpdatePinButton();
    }

    /// <summary>Esc 处理：未钉浮卡开 → 关并消费；钉住卡/无卡 → 不处理。KeyDown 与 RaiseEscForTest 共用。</summary>
    internal bool HandleEsc()
    {
        if (OpenCardPage is not null)
        {
            CloseCard();
            return true;
        }
        return false;
    }

    /// <summary>headless 测试通道：等价 Esc 按键（调同一 HandleEsc；返回是否已消费 = 是否置 e.Handled）。</summary>
    internal bool RaiseEscForTest() => HandleEsc();

    /// <summary>
    /// 状态文件损坏降级提示（最终审查修复③；audit.db/roles.yaml/signoffs.json）
    /// + census 警示（支持矩阵拆分口径：未点亮类/本会话未解出几何的类 → 「含 N 个未解析天正对象，
    /// 显示不完整（只读审查）」；本会话实际解出几何的已点亮类 → 「另 M 个已支持天正对象已解析显示」）。
    /// null=全部状态健康且无 census 警示。图纸加载失败走 MainViewModel.ErrorMessage（先行短路）。
    /// </summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>降级/警示文本块（有降级或 census 警示时可见，位于底部面板区上方）。</summary>
    public TextBlock? StateNote { get; private set; }

    /// <summary>画布视图模型（加载成功时非 null）——图层面板/选择联动入口。</summary>
    public CanvasViewModel? Canvas { get; }

    /// <summary>图层面板视图模型（加载成功时非 null）。</summary>
    public LayersViewModel? Layers { get; }

    /// <summary>图层列表控件（headless 测试/后续面板任务入口）。</summary>
    public ListBox? LayerList { get; }

    /// <summary>底部状态栏文本控件。</summary>
    public TextBlock? Status { get; }

    /// <summary>问题清单视图模型（T5，加载成功时非 null）。</summary>
    public IssuesViewModel? Issues { get; }

    /// <summary>问题列表控件（T5，headless 测试入口）。</summary>
    public ListBox? IssueList { get; }

    /// <summary>问题清单刷新按钮（T5）。</summary>
    public Button? RefreshIssuesButton { get; }

    /// <summary>审图报告导出按钮（View 入口；与 CLI report export 共用导出器）。</summary>
    public Button? ExportReportButton { get; }

    /// <summary>报告导出状态/错误文本（成功绿/失败红；null=隐藏）。</summary>
    public TextBlock? ReportStatus { get; }

    /// <summary>问题清单头部（含 mandatory/skipped 计数；跳过原因 tooltip）。</summary>
    public TextBlock? IssuesHeader { get; }

    /// <summary>问题清单错误文本（刷新失败时可见）。</summary>
    public TextBlock? IssuesError { get; }

    /// <summary>审计时间线视图模型（T6，加载成功时非 null）。</summary>
    public AuditViewModel? Audit { get; }

    /// <summary>事务列表控件（T6，headless 测试入口）。</summary>
    public ListBox? AuditList { get; }

    /// <summary>前后对比切换（T6）。</summary>
    public ToggleButton? DiffToggle { get; }

    /// <summary>子图元模式开关（项2 Plan-3 T6：默认关；开=块子图元按块定义编辑，全实例生效）。</summary>
    internal ToggleButton? SubEntityToggle { get; }

    /// <summary>审计/对比错误文本（快照缺失等失败时可见）。</summary>
    public TextBlock? AuditError { get; }

    /// <summary>审查签认视图模型（T7，加载成功时非 null）。</summary>
    public SignoffViewModel? Signoff { get; }

    /// <summary>签认事务选择器（T7，headless 测试入口）。</summary>
    public ComboBox? SignoffTxSelector { get; }

    /// <summary>签认意见输入框（T7）。</summary>
    public TextBox? SignoffComment { get; }

    /// <summary>通过按钮（T7；Role&lt;Review 时禁用）。</summary>
    public Button? ApproveButton { get; }

    /// <summary>驳回按钮（T7；Role&lt;Review 时禁用）。</summary>
    public Button? RejectButton { get; }

    /// <summary>选中事务的签认状态文本（T7：unsigned / approved ✓ / rejected ✗）。</summary>
    public TextBlock? SignoffStatus { get; }

    /// <summary>签认错误文本（角色拒绝/自审拒绝/未选事务等，可见时非空）。</summary>
    public TextBlock? SignoffError { get; }

    /// <summary>左栏 tab 容器（仅经典布局非 null；悬浮布局为 null——面板改由浮卡承载）。</summary>
    public TabControl? LeftTabs { get; private set; }

    /// <summary>语义纠偏视图模型（T8，加载成功时非 null）。</summary>
    public SemanticViewModel? Semantic { get; }

    /// <summary>规则裁定视图模型（T8，加载成功时非 null）。</summary>
    public AdjudicationViewModel? Adjudication { get; }

    /// <summary>纠偏扫描按钮（T8，headless 测试入口）。</summary>
    public Button? SemanticScanButton { get; }

    /// <summary>不明确图层列表（T8，headless 测试入口）。</summary>
    public ListBox? AmbiguousList { get; }

    /// <summary>纠偏错误文本（扫描/映射失败时可见）。</summary>
    public TextBlock? SemanticError { get; }

    /// <summary>裁定规则列表（T8，builtin+skill；headless 测试入口）。</summary>
    public ListBox? AdjudicationRuleList { get; }

    /// <summary>强制力覆盖下拉（T8：(default)/Mandatory/Recommended/Informational）。</summary>
    public ComboBox? ForceOverrideSelector { get; }

    /// <summary>豁免勾选（T8，与强制力覆盖互斥）。</summary>
    public CheckBox? ExemptCheck { get; }

    /// <summary>裁定理由输入框（T8，必填）。</summary>
    public TextBox? AdjudicationReason { get; }

    /// <summary>裁定解读输入框（T8，可选）。</summary>
    public TextBox? AdjudicationInterpretation { get; }

    /// <summary>裁定应用按钮（T8，headless 测试入口）。</summary>
    public Button? AdjudicationApplyButton { get; }

    /// <summary>裁定错误文本（校验拒绝/存储故障时可见）。</summary>
    public TextBlock? AdjudicationError { get; }

    /// <summary>当前裁定列表（T8，同 RuleId 最新裁定生效）。</summary>
    public ListBox? AdjudicationList { get; }

    /// <summary>天读证据视图模型（只读 overlay 五区；加载成功时非 null）。</summary>
    public DeepReadViewModel? DeepRead { get; }

    /// <summary>天读证据头部（五区计数 + 非放行依据注记）。</summary>
    public TextBlock? DeepReadHeader { get; }

    /// <summary>原生参数区列表（headless 测试入口）。</summary>
    public ListBox? DeepReadNativeList { get; }

    /// <summary>炸开证据区列表（headless 测试入口）。</summary>
    public ListBox? DeepReadExplodeList { get; }

    /// <summary>符号候选区列表（headless 测试入口）。</summary>
    public ListBox? DeepReadSymbolList { get; }

    /// <summary>块定义区列表（headless 测试入口）。</summary>
    public ListBox? DeepReadBlockDefList { get; }

    /// <summary>证据状态区列表（headless 测试入口）。</summary>
    public ListBox? DeepReadEvidenceList { get; }

    /// <summary>中心线叠加开关（有中心线才可勾选；headless 测试入口）。</summary>
    public CheckBox? DeepReadShowCenterlines { get; }

    /// <summary>天读证据错误文本（overlay 损坏/IO 失败时可见）。</summary>
    public TextBlock? DeepReadError { get; }

    /// <summary>房间候选确认视图模型（切片#2 T9，加载成功时非 null；无候选时 Rows 为空）。</summary>
    public RoomCandidateViewModel? RoomCandidates { get; }

    /// <summary>房间候选列表（headless 测试入口；行=RoomCandidateRow）。</summary>
    public ListBox? RoomCandidateList { get; }

    /// <summary>房间候选确认按钮（确认走 RoomConfirmationService 单一入口）。</summary>
    public Button? RoomConfirmButton { get; }

    /// <summary>房间候选驳回按钮。</summary>
    public Button? RoomRejectButton { get; }

    /// <summary>房间候选头部（计数 + stale 徽章）。</summary>
    public TextBlock? RoomCandidateHeader { get; }

    /// <summary>房间候选状态文本（VM.StatusMessage + 定位失败提示）。</summary>
    public TextBlock? RoomCandidateStatus { get; }

    /// <summary>房间候选 overlay 错误文本（semantic.json 损坏/IO 失败时可见）。</summary>
    public TextBlock? RoomCandidateError { get; }

    /// <summary>手动设房间：房间名输入框（manual-room T6；可留空 → 候选名 null）。</summary>
    public TextBox? RoomNameInput { get; }

    /// <summary>手动设房间按钮「从选中图形设为房间」（manual-room T6；Click → TryMakeRoomFromSelection）。</summary>
    public Button? MakeRoomButton { get; }

    /// <summary>房间叠加开关（有房间才可勾选；默认关）。</summary>
    public CheckBox? ShowRoomsCheck { get; }

    /// <summary>障碍叠加开关（有障碍才可勾选；默认关）。</summary>
    public CheckBox? ShowObstaclesCheck { get; }

    /// <summary>手动编辑视图模型（T9，加载成功时非 null；所有编辑经 StepEngine）。</summary>
    public EditViewModel? Edit { get; }

    /// <summary>编辑工具栏（T9：七工具 + Undo + 文本/块名输入 + 目标层下拉 + 错误文本）。</summary>
    public StackPanel? EditToolbar { get; }

    /// <summary>幅面选择下拉（T5，internal 测试可达；加载成功时非 null）。items=幅面名+SheetId，默认首幅面。</summary>
    internal ComboBox? SheetSelector { get; }

    /// <summary>撤销按钮（T9：撤销最近事务；无事务时禁用）。</summary>
    public Button? UndoButton { get; }

    /// <summary>文本工具内容输入框（T9）。</summary>
    public TextBox? EditTextInput { get; }

    /// <summary>块插入工具块名输入框（T9）。</summary>
    public TextBox? EditBlockInput { get; }

    /// <summary>字高输入框（视图闭环 T9：Text 工具字高；非法/≤0 回落 3.5。headless 测试可达）。</summary>
    internal TextBox? TextHeightInput { get; }

    /// <summary>缩放输入框（视图闭环 T9：InsertBlock 缩放；非法/≤0 回落 1。headless 测试可达）。</summary>
    internal TextBox? BlockScaleInput { get; }

    /// <summary>旋转输入框（视图闭环 T9：InsertBlock 旋转，UI 度→handler 弧度；非法回落 0。headless 测试可达）。</summary>
    internal TextBox? BlockRotationInput { get; }

    /// <summary>
    /// Delete 确认 seam（视图闭环 T9，headless 测试注入）：null → 真模态
    /// ConfirmDialog.ShowDialog&lt;bool&gt;；非 null → 测试代理确认结果
    /// （headless 无 owner 消息泵不测 ShowDialog，真模态走 Task 11 真机协议）。
    /// </summary>
    internal Func<string, Task<bool>>? ConfirmDeleteOverride;

    /// <summary>
    /// 块定义变更确认 seam（项2 Plan-3 T6）：null → 真模态 ConfirmDialog.ShowDialog&lt;bool&gt;；
    /// 非 null → 测试代理（headless 无 owner 消息泵不测 ShowDialog）。每次块定义变更
    /// （移动/删除/改层/改文字）执行前必经此确认，取消 → 不开始 tx。
    /// </summary>
    internal Func<string, Task<bool>>? ConfirmEditOverride;

    /// <summary>改层工具目标层下拉（T9：ChangeLayer 激活且选中实体时选择即应用）。</summary>
    public ComboBox? EditLayerSelector { get; }

    /// <summary>编辑错误/引导文本（T9，可见时非空）。</summary>
    public TextBlock? EditError { get; }

    /// <summary>纠偏计划预览视图模型（视图闭环 T10，加载成功时非 null；headless 测试可达）。</summary>
    internal PlanPreviewViewModel? PlanPreview { get; }

    /// <summary>对话视图模型（chat-dialog T8，加载成功时非 null；headless 测试可达）。</summary>
    internal ChatViewModel? Chat { get; }

    /// <summary>对话输入框（多行，斜杠命令提示；原 PlanIntentInput 重命名迁移）。</summary>
    internal TextBox? ChatInput { get; }

    /// <summary>发送按钮（原 GeneratePlanButton 重命名迁移；busy 期间禁用 + Chat.IsBusy 重入闸）。</summary>
    internal Button? ChatSendButton { get; }

    /// <summary>取消当前轮按钮（T8 修复轮 1：spec §5.1 用户取消 H-4 入口；仅 Chat.IsBusy 时可用）。</summary>
    internal Button? ChatCancelButton { get; }

    /// <summary>对话消息列表（ChatMessageRow 行：你/助手 前缀 + 文本）。</summary>
    internal ItemsControl? ChatMessagesList { get; }

    /// <summary>历史会话选择器（.cadagent/chat/*.jsonl 倒序；选中即 LoadSession）。</summary>
    internal ComboBox? ChatSessionSelector { get; }

    /// <summary>新对话按钮（NewSession + 会话下拉刷新）。</summary>
    internal Button? NewChatButton { get; }

    /// <summary>图纸变化 stale 横幅（LoadSession 后 IsStale 时可见）。</summary>
    internal TextBlock? ChatStaleBanner { get; }

    /// <summary>
    /// 问题清单「发到对话」按钮（原 FillIntentButton 迁移；§4.1④：勾选项优先（force 标签）+
    /// 零勾选 mandatory 兜底 + recommended 采纳审计，写入 ChatInput）。
    /// </summary>
    internal Button? SendToChatButton { get; }

    /// <summary>预览步骤列表（视图闭环 T10：kind + params JSON 文本）。</summary>
    internal ItemsControl? PlanPreviewList { get; }

    /// <summary>预览区段（视图闭环 T10：IsPreviewVisible 联动可见性；headless 测试可达）。</summary>
    internal DockPanel? PlanPreviewSection { get; }

    /// <summary>确认执行按钮（视图闭环 T10：ConfirmPlan(true)）。</summary>
    internal Button? ConfirmPlanButton { get; }

    /// <summary>拒绝计划按钮（视图闭环 T10：ConfirmPlan(false)）。</summary>
    internal Button? RejectPlanButton { get; }

    /// <summary>出境同意区段（视图闭环 T10：首次云端出境时可见）。</summary>
    internal StackPanel? EgressConsentSection { get; }

    /// <summary>出境同意提示文本（视图闭环 T10：EgressPrompt）。</summary>
    internal TextBlock? EgressPromptText { get; }

    /// <summary>确认发送按钮（视图闭环 T10：ConfirmEgress(true)）。</summary>
    internal Button? ConfirmEgressButton { get; }

    /// <summary>拒绝出境按钮（视图闭环 T10：ConfirmEgress(false)）。</summary>
    internal Button? RejectEgressButton { get; }

    /// <summary>计划状态文本（视图闭环 T10：Status + LastTxId 短号）。</summary>
    internal TextBlock? PlanStatusText { get; }

    /// <summary>计划错误/引导文本（视图闭环 T10：ErrorMessage/填充引导，可见时非空）。</summary>
    internal TextBlock? PlanError { get; }

    // ===== chat-dialog T8：设置 tab（SettingsViewModel + 区块控件，headless 测试入口） =====

    /// <summary>设置视图模型（LLM/嵌入/MinerU 配置 CRUD；加载成功时非 null）。</summary>
    internal SettingsViewModel? Settings { get; }

    /// <summary>LLM 档案列表（条目 "{Name} · {Model} · 活动星标"；选中回填四框）。</summary>
    internal ListBox? SettingsLlmList { get; }

    /// <summary>LLM 档案名输入框。</summary>
    internal TextBox? SettingsLlmName { get; }

    /// <summary>LLM endpoint 输入框。</summary>
    internal TextBox? SettingsLlmEndpoint { get; }

    /// <summary>LLM 模型名输入框。</summary>
    internal TextBox? SettingsLlmModel { get; }

    /// <summary>LLM API key 输入框（PasswordChar 掩码；空=保存时保持既有 key）。</summary>
    internal TextBox? SettingsLlmKey { get; }

    /// <summary>LLM 保存按钮（SaveLlmProfile：vision=false、policy=CloudAllowed）。</summary>
    internal Button? SettingsLlmSaveButton { get; }

    /// <summary>LLM 设为活动按钮（SetActiveLlmProfile）。</summary>
    internal Button? SettingsLlmUseButton { get; }

    /// <summary>LLM 删除按钮（RemoveLlmProfile）。</summary>
    internal Button? SettingsLlmDeleteButton { get; }

    /// <summary>LLM 连通测试按钮（TestLlmAsync → 状态行）。</summary>
    internal Button? SettingsLlmTestButton { get; }

    /// <summary>LLM 状态行（key 三态 / 测试结果；不回显明文）。</summary>
    internal TextBlock? SettingsLlmStatus { get; }

    /// <summary>嵌入档案列表（条目同 LLM 口径）。</summary>
    internal ListBox? SettingsEmbedList { get; }

    /// <summary>嵌入档案名输入框。</summary>
    internal TextBox? SettingsEmbedName { get; }

    /// <summary>嵌入 endpoint 输入框。</summary>
    internal TextBox? SettingsEmbedEndpoint { get; }

    /// <summary>嵌入模型名输入框。</summary>
    internal TextBox? SettingsEmbedModel { get; }

    /// <summary>嵌入 API key 输入框（PasswordChar 掩码；空=保持既有 key）。</summary>
    internal TextBox? SettingsEmbedKey { get; }

    /// <summary>嵌入保存按钮（SaveEmbeddingProfile：dimension=1024/batch=20/timeout=60 默认值）。</summary>
    internal Button? SettingsEmbedSaveButton { get; }

    /// <summary>嵌入设为活动按钮（SetActiveEmbeddingProfile）。</summary>
    internal Button? SettingsEmbedUseButton { get; }

    /// <summary>嵌入删除按钮（RemoveEmbeddingProfile）。</summary>
    internal Button? SettingsEmbedDeleteButton { get; }

    /// <summary>嵌入状态行（key 三态；镜像 LLM 状态行口径，不回显明文）。</summary>
    internal TextBlock? SettingsEmbedStatus { get; }

    /// <summary>MinerU 模式下拉（Auto/Ocr/Text 枚举名）。</summary>
    internal ComboBox? SettingsMineruMode { get; }

    /// <summary>MinerU 语言输入框（默认 ch）。</summary>
    internal TextBox? SettingsMineruLanguage { get; }

    /// <summary>MinerU 公式开关。</summary>
    internal CheckBox? SettingsMineruFormula { get; }

    /// <summary>MinerU 表格开关。</summary>
    internal CheckBox? SettingsMineruTable { get; }

    /// <summary>MinerU token 输入框（PasswordChar 掩码；空=保持既有 token）。</summary>
    internal TextBox? SettingsMineruToken { get; }

    /// <summary>MinerU 保存按钮（SaveMineru）。</summary>
    internal Button? SettingsMineruSaveButton { get; }

    /// <summary>MinerU 状态行（token 三态；不回显明文）。</summary>
    internal TextBlock? SettingsMineruStatus { get; }

    /// <summary>T7：界面布局状态行（保存失败明文披露；成功清空）。</summary>
    internal TextBlock? SettingsLayoutStatus { get; private set; }

    /// <summary>全模型渲染图元（终审 seam：应即 <see cref="MainViewModel.Items"/> 同一实例——
    /// 证明 MainWindow 不再于 UI 线程调用 RenderModelBuilder.Build）。</summary>
    internal IReadOnlyList<RenderItem> FullModelItemsForTests => _fullModelItems;

    /// <summary>幅面登记簿（终审 seam：应即 <see cref="MainViewModel.Sheets"/> 同一实例）。</summary>
    internal IReadOnlyList<SheetRecord> SheetsForTests => _sheets;

    /// <summary>
    /// 行模板：复选框（仅勾选框本体，可见性）+ 色样 + 名称（计数）。Click → Toggle。
    /// T10（真机验证发现）：色样/名称置于 CheckBox 之外——旧结构整行是 CheckBox
    /// 内容，双击名字被 Toggle 消费（两次翻转抵消）且 DoubleTapped 不冒泡，
    /// 隔离失效；现在名字/色样/空白区的指针事件不被处理，双击冒泡到 ListBox 隔离。
    /// 行根 DataContext=entry：CheckBox 经继承 DataContext 供状态栏同步循环识别。
    /// </summary>
    private static StackPanel BuildLayerRow(LayerEntry entry, LayersViewModel layers)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, DataContext = entry };
        var check = new CheckBox
        {
            IsChecked = entry.IsVisible,
            Margin = new Thickness(4, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        check.Click += (_, _) => layers.Toggle(entry.Name);
        row.Children.Add(check);
        row.Children.Add(new Border
        {
            Width = 12,
            Height = 12,
            Background = new SolidColorBrush(Color.Parse(entry.ColorBrush)),
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new TextBlock
        {
            Text = $"{entry.Name} ({entry.EntityCount})",
            VerticalAlignment = VerticalAlignment.Center
        });
        return row;
    }

    /// <summary>双击行 → 隔离该图层（ListBox 先选中行，DoubleTapped 取 SelectedItem）。</summary>
    private void OnLayerDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (LayerList?.SelectedItem is LayerEntry entry) Layers!.Isolate(entry.Name);
    }

    /// <summary>
    /// T5 问题行模板：Expander 头部 = 效力徽章（红/黄/灰）+ 规则 Id（条款）+ 消息；
    /// 展开 = 标准引用 + 原文摘录 + 整改建议 + 检测依据 + 目标句柄。
    /// 行级 PointerPressed（handledEventsToo）→ 定位：Expander 头部 ToggleButton
    /// 会标记指针事件已处理，ListBoxItem 选中不一定触发，故在行根上兜底。
    /// §4.1④：行首加勾选 CheckBox（content 空，徽章/RuleId 仍在 Expander）——
    /// IsChecked TwoWay 绑定 IssueEntry.IsChecked（INPC），勾选→填充意图优先取勾选项；
    /// 复选框在 Expander 之外，点击不触发行级定位（镜像 BuildLayerRow 结构教训）。
    /// </summary>
    private Control BuildIssueRow(IssueEntry entry)
    {
        var badge = new Border
        {
            Background = new SolidColorBrush(Color.Parse(entry.ForceBrush)),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = entry.Force.ToString(),
                FontSize = 11,
                // 黄底黑字保证对比度；深红/深灰底白字（T10 WCAG AA ≥4.5:1）。
                Foreground = entry.Force == RuleForce.Recommended ? Brushes.Black : Brushes.White
            }
        };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        topRow.Children.Add(badge);
        topRow.Children.Add(new TextBlock
        {
            Text = $"{entry.RuleId} ({entry.Clause})",
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var rowHeader = new StackPanel { Spacing = 2 };
        rowHeader.Children.Add(topRow);
        rowHeader.Children.Add(new TextBlock
        {
            Text = entry.Message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        });

        var details = new StackPanel { Spacing = 4, Margin = new Thickness(4) };
        details.Children.Add(new TextBlock
        {
            Text = $"{entry.Standard} {entry.Clause}",
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        details.Children.Add(new TextBlock
        {
            Text = entry.Excerpt,
            TextWrapping = TextWrapping.Wrap,
            FontStyle = FontStyle.Italic
        });
        details.Children.Add(new TextBlock
        {
            Text = "Suggestion: " + entry.Suggestion,
            TextWrapping = TextWrapping.Wrap
        });
        details.Children.Add(new TextBlock
        {
            Text = "Detection basis: " + entry.DetectionBasis,
            TextWrapping = TextWrapping.Wrap
        });
        details.Children.Add(new TextBlock
        {
            Text = "Targets: " + string.Join(", ", entry.Targets),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11
        });

        var expander = new Expander
        {
            Header = rowHeader,
            Content = details,
            Margin = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        expander.AddHandler(PointerPressedEvent,
            new EventHandler<PointerPressedEventArgs>((_, _) => Issues!.LocateIssue(entry)),
            RoutingStrategies.Bubble, handledEventsToo: true);

        // §4.1④ 勾选框：DataContext=entry → TwoWay 绑定 IsChecked（勾选态跨刷新由
        // IssuesViewModel key 集恢复，UI 只反映条目状态）。
        var check = new CheckBox
        {
            DataContext = entry,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(2, 6, 0, 0),
            [!ToggleButton.IsCheckedProperty] = new Binding(nameof(IssueEntry.IsChecked), BindingMode.TwoWay)
        };
        var row = new DockPanel();
        DockPanel.SetDock(check, Dock.Left);
        row.Children.Add(check);
        row.Children.Add(expander); // LastChildFill：Expander 占满行其余区域
        return row;
    }

    /// <summary>T5：选中问题行（键盘导航等）→ 画布高亮 Targets 句柄并居中。</summary>
    private void OnIssueSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (IssueList?.SelectedItem is IssueEntry entry) Issues!.LocateIssue(entry);
    }

    /// <summary>T5：Refresh → in-process 检查（评估期间禁用按钮防重入）。</summary>
    private async void OnRefreshIssuesClick(object? sender, RoutedEventArgs e)
    {
        if (Issues is null || RefreshIssuesButton is null) return;
        RefreshIssuesButton.IsEnabled = false;
        try { await Issues.RefreshAsync(); }
        finally { RefreshIssuesButton.IsEnabled = true; }
    }

    /// <summary>T5：刷新完成 → 重建列表 + 计数头部 + 错误/跳过原因展示。</summary>
    private void UpdateIssuesPanel()
    {
        if (Issues is null || IssueList is null || IssuesHeader is null) return;
        IssueList.ItemsSource = Issues.Issues;
        IssuesHeader.Text =
            $"Issues — {Issues.Issues.Count} issues, {Issues.MandatoryCount} mandatory, {Issues.RulesSkipped} skipped";
        ToolTip.SetTip(IssuesHeader, Issues.SkippedReasons.Count > 0
            ? string.Join("\n", Issues.SkippedReasons.Select(s => $"[{s.Category}] {s.RuleId}: {s.Message}"))
            : null);
        if (IssuesError is not null)
        {
            IssuesError.Text = Issues.ErrorMessage ?? "";
            IssuesError.IsVisible = Issues.ErrorMessage is not null;
        }
    }

    /// <summary>审图报告导出按钮（与 CLI report export 共用导出器；异步防重入）。</summary>
    private async void OnExportReportClick(object? sender, RoutedEventArgs e) => await ExportReportAsync();

    /// <summary>
    /// 导出审图报告（全量：问题/跳过/裁定/签认/审计验链/当前幅面缩略图）。
    /// 先 RefreshAsync 重评（与 CLI check 同语义并留 check-run 审计）；评估失败不导出。
    /// 缩略图渲染失败→报告标注"未生成"（不阻断）。导出成功后追加 report-exported 审计，
    /// 审计写入失败→删除本次产物（无审计不留产物）。默认落盘 &lt;项目&gt;/reports/。
    /// </summary>
    internal async Task ExportReportAsync()
    {
        if (_reportBusy || Issues is null || _reportAuditStore is null || _auditIdentity is null) return;
        _reportBusy = true;
        if (ExportReportButton is not null) ExportReportButton.IsEnabled = false;
        SetReportStatus(null, error: false);
        try
        {
            await Issues.RefreshAsync();
            if (Issues.ErrorMessage is not null)
            {
                SetReportStatus($"审查评估失败，未导出: {Issues.ErrorMessage}", error: true);
                return;
            }
            OperatorIdentity op = _auditIdentity.Current;
            IReadOnlyList<AuditRecord> auditAll = _reportAuditStore.ReadAll();
            bool chainOk = _reportAuditStore.VerifyChain(out string chainError);
            var auditSummary = new ReportAuditSummary(auditAll.Count, chainOk,
                chainOk ? null : chainError,
                auditAll.Count > 0 ? auditAll[^1].Seq : 0,
                auditAll.Count > 0 ? auditAll[^1].Hash : null);

            var verifications = new Dictionary<string, string>(StringComparer.Ordinal);
            string? rulePackVersion = null;
            try
            {
                SkillSet ruleSet = SkillSet.Compose(BuiltinRules.Load(),
                    _skillDirs.Select(SkillLoader.LoadDirectory).ToList());
                rulePackVersion = ruleSet.RulePackVersion;
                foreach (Rule rule in ruleSet.AllRules)
                    verifications[rule.Id] = rule.Source.Verification;
            }
            catch { /* 规则集重载失败：报告缺核对方式/版本字段，不阻断主数据 */ }

            IReadOnlyList<ReportSignoff> signoffs;
            try
            {
                _signoffStore?.Load();
                signoffs = _signoffStore is null
                    ? Array.Empty<ReportSignoff>()
                    : _signoffStore.Items.Select(s => new ReportSignoff(
                        s.TxId, s.Operator, s.Role.ToString(), s.Approved, s.Comment, s.Ts)).ToList();
            }
            catch { signoffs = Array.Empty<ReportSignoff>(); }

            IReadOnlyList<Adjudication> adjudications;
            string? adjudicationHash = null;
            try
            {
                AdjudicationSet set = AdjudicationSet.Load(
                    Path.Combine(_projectDir, ".cadagent", "adjudications.json"));
                adjudications = set.Items;
                adjudicationHash = set.Fingerprint();
            }
            catch { adjudications = Array.Empty<Adjudication>(); }

            byte[]? thumbnail = TryRenderThumbnail();
            DateTimeOffset issuedAt = DateTimeOffset.Now;
            string outPath = Path.Combine(_projectDir, "reports",
                $"{Path.GetFileNameWithoutExtension(_title)}-{issuedAt:yyyyMMdd-HHmmss}-review.pdf");
            IReadOnlyList<Issue> issueSnapshot = Issues.Issues.Select(ToIssue).ToList();
            int issueCount = issueSnapshot.Count;

            // 哈希须与导出时的会话状态一致，且不得在 UI 线程等待会话闸（在途编辑
            // 持闸时整窗冻结）——放入后台任务：闸内取哈希，随后生成 PDF。
            string hash = "";
            ReviewReportResult result = await Task.Run(() =>
            {
                if (_sessionGate is not null) _sessionGate.Wait();
                try { hash = _session.ComputeHash(); }
                finally { _sessionGate?.Release(); }

                var input = new ReviewReportInput
                {
                    DrawingPath = _session.SourcePath,
                    ProjectDir = _projectDir,
                    Identity = new ReportIdentity(op.Account, op.Role.ToString()),
                    IssuedAt = issuedAt,
                    DrawingHash = hash,
                    RulePackVersion = rulePackVersion,
                    AdjudicationHash = adjudicationHash,
                    OverlayPresent = Issues.OverlayPresent,
                    Issues = issueSnapshot,
                    RulesRun = Issues.RulesRun,
                    RulesSkipped = Issues.RulesSkipped,
                    Skipped = Issues.SkippedReasons,
                    Adjudications = adjudications,
                    Signoffs = signoffs,
                    Audit = auditSummary,
                    ThumbnailPng = thumbnail,
                    RuleVerifications = verifications
                };
                return ReviewReportExporter.Export(input, outPath);
            });

            try
            {
                // 审计先行（spec §9 无审计旁路）：失败即撤销本次报告（与 CLI 共用 helper）。
                ReportAuditCommit.Commit(_reportAuditStore, new AuditEntry(DateTimeOffset.UtcNow,
                    op.Account, op.Role.ToString(), "view", "view-report", "report-exported",
                    _session.SourcePath,
                    JsonSerializer.Serialize(new
                    {
                        outPath = result.Path,
                        issueCount,
                        mandatoryViolations = Issues.MandatoryCount,
                        auditChainOk = result.AuditChainOk,
                        thumbnail = thumbnail is not null
                    }),
                    hash, hash, "", ""), result.Path);
            }
            catch (Exception ex)
            {
                // 审计块内任何异常同样不得留下无审计产物（helper 已自删；此处幂等补删）。
                try { File.Delete(result.Path); } catch { /* 撤销清理失败不掩盖审计错误 */ }
                SetReportStatus(ex is ReviewReportException
                    ? ex.Message
                    : $"审计写入失败，已撤销报告: {ex.Message}", error: true);
                return;
            }

            SetReportStatus($"已导出: {result.Path}", error: false);
        }
        catch (Exception ex)
        {
            SetReportStatus($"导出失败: {ex.Message}", error: true);
        }
        finally
        {
            _reportBusy = false;
            if (ExportReportButton is not null) ExportReportButton.IsEnabled = true;
        }
    }

    private static Issue ToIssue(IssueEntry entry) => new(
        entry.RuleId, entry.Clause, entry.Standard, entry.Excerpt, entry.Force, entry.Severity,
        entry.Targets, entry.Message, entry.Suggestion, entry.DetectionBasis);

    /// <summary>当前幅面缩略图（离屏 Skia；失败→null，报告如实标注未生成）。
    /// internal：Task3 复审 I-1 判别测试直调（options 是否真正到达快照路径）。
    /// 快照 provider 传主画布同一批 options（env 注入对缩略图同样生效）。</summary>
    internal byte[]? TryRenderThumbnail()
    {
        try
        {
            SheetRecord sheet = _sheets.FirstOrDefault(s => s.SheetId == _currentSheetId) ?? _sheets[0];
            var provider = new RenderSnapshotProvider(_session, _thumbnailRenderOptions);
            return provider.RenderPng(sheet.SheetId, sheet.FrameBounds, 640, 480);
        }
        catch
        {
            return null;
        }
    }

    private void SetReportStatus(string? message, bool error)
    {
        if (ReportStatus is null) return;
        ReportStatus.Text = message ?? "";
        ReportStatus.IsVisible = message is not null;
        ReportStatus.Foreground = error ? Brushes.IndianRed : Brushes.MediumSeaGreen;
    }

    /// <summary>
    /// 画布注记变化（Render 末尾）→ 仅刷新状态栏文本（OnCanvasInvalidated 不含重绘）。
    /// 事件在渲染过程中抛出，直接改 Text 会「render pass 内失效可视化」——编组到下一轮 UI 队列。
    /// </summary>
    private void OnCanvasRenderNoteChanged() => Dispatcher.UIThread.Post(OnCanvasInvalidated);

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_canvasControl is not null)
            _canvasControl.RenderNoteChanged -= OnCanvasRenderNoteChanged;
        Closed -= OnWindowClosed;
    }

    /// <summary>画布状态变化（选择/图层可见性/视图）→ 状态栏 + 复选框同步。</summary>
    private void OnCanvasInvalidated()
    {
        if (Status is not null)
        {
            RenderItem? selected = Canvas!.SelectedItem;
            // 天读证据定位失败提示：任一选中态接管（成功定位/画布点击选择）即清除。
            if (selected is not null) _deepReadLocateNote = "";
            // T10 状态栏收尾：图纸名/实体计数（_baseStatus）+ 缩放 + 选择 + 审计摘要。
            // T5：幅面名（当前选中幅面）。
            string status = $"{_baseStatus} | Zoom {Canvas.Zoom:0.##}x | 幅面 {_currentSheetName}";
            // 项2 B（Plan-2 T5）：布局幅面 = 纸面/模型双空间（视口内模型 + 纸面均可编辑）。
            if (_layoutSheetActive) status += "（纸面/模型双空间）";
            // 项2 Plan-3 T6：子图元模式开启 → 醒目提示块内编辑=全实例生效。
            if (SubEntityToggle?.IsChecked == true) status += $" | {SubEntityModeHint}";
            if (selected is not null)
            {
                status += $" | Selected {selected.Handle} ({selected.Kind}, layer {selected.Layer})";
                // 项2 Plan-3 T6/R6：目标空间——锁定框（只读）> 块子图元（模式关提示）> 纸面/模型。
                bool subEntityMode = SubEntityToggle?.IsChecked == true;
                status += selected.Locked
                    ? selected.Handle.StartsWith(TchRenderItems.HandlePrefix, StringComparison.Ordinal)
                        ? " | 目标 天正对象（只读）"
                        : " | 目标 视口框（只读）"
                    : selected.BlockName is not null
                        ? $" | 目标 块定义 {selected.BlockName}" + (subEntityMode ? "" : "（需子图元模式）")
                        : selected.Space == RenderSpace.PaperSpace ? " | 目标 纸面" : " | 目标 模型";
            }
            if (Audit?.SelectedSummary is string summary) status += $" | Tx {summary}";
            if (_diffSummary.Length > 0) status += $" | {_diffSummary}";
            // T7：编辑警示（Yellow 闸口 / run-regression 回归警告）入状态栏尾部。
            if (_editWarning.Length > 0) status += $" | {_editWarning}";
            // §4.1④：零勾选兜底填充提示（checked 路径/新填充动作清除）。
            if (_fillIntentNote.Length > 0) status += $" | {_fillIntentNote}";
            // 天读证据：行点击定位失败提示（下一次成功定位/选中接管时清除）。
            if (_deepReadLocateNote.Length > 0) status += $" | {_deepReadLocateNote}";
            // 项3 T5：画布状态注记（「概览」/「高亮为包围盒（图元过密）」）——LOD 降级诚实披露。
            if (_canvasControl?.LastRenderNote is { Length: > 0 } renderNote) status += $" | {renderNote}";
            Status.Text = status;
        }
        if (LayerList is not null)
        {
            foreach (CheckBox check in LayerList.GetVisualDescendants().OfType<CheckBox>())
                if (check.DataContext is LayerEntry entry)
                    check.IsChecked = entry.IsVisible;
        }
    }

    /// <summary>T6 事务行：短号 · 操作者 · 本地时间 · 状态（commit ✓ 绿 / failed ✗ 红 / open 灰）· 步数。</summary>
    private static TextBlock BuildTxRow(TxGroup group)
    {
        string shortId = group.TxId.Length > 8 ? group.TxId[..8] : group.TxId;
        return new TextBlock
        {
            Text = $"{shortId} · {group.Operator} · {group.StartTs.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {group.Status} · {group.Steps.Count} steps",
            Margin = new Thickness(4, 2),
            Foreground = group.HasFailed ? Brushes.IndianRed
                : group.HasCommit ? Brushes.MediumSeaGreen
                : Brushes.Gray
        };
    }

    /// <summary>T6：选择事务 → 只读回放高亮 step 目标句柄；Diff 开启时随选择重载对比。</summary>
    private void OnTxSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (AuditList?.SelectedItem is not TxGroup group) return;
        Audit!.SelectTx(group.TxId);
        if (DiffToggle?.IsChecked == true) _ = ApplyDiffAsync(group.TxId);
    }

    /// <summary>
    /// T6：Diff 切换——开 → 加载选中事务的前后对比；关 → 清除叠加层。
    /// 程序性回退（IsChecked=false）会再次进入关分支（幂等），错误信息须在回退后设置。
    /// </summary>
    private void OnDiffCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (DiffToggle is null || Canvas is null || Audit is null) return;
        if (DiffToggle.IsChecked != true)
        {
            Canvas.SetDiffOverlay(null);
            _diffSummary = "";
            SetAuditError(null);
            Canvas.Invalidate();
            return;
        }
        if (Audit.SelectedTxId is not string txId)
        {
            DiffToggle.IsChecked = false;
            SetAuditError("Select a transaction first");
            return;
        }
        _ = ApplyDiffAsync(txId);
    }

    /// <summary>
    /// T6：加载对比并施加叠加层（评估期间禁用切换防重入）。失败 → 行内错误 +
    /// 切换回退；等待期间选择了别的事务 → 丢弃过期结果。
    /// 视图闭环 T5：_diffBusy 硬闸——加载在途时重入一律忽略（IsEnabled 只是视觉提示）。
    /// </summary>
    private async Task ApplyDiffAsync(string txId)
    {
        if (_diffBusy) return; // 硬闸：diff 加载在途时重入一律忽略（RaiseEvent 可绕过禁用态）
        if (DiffToggle is null || Canvas is null || Audit is null) return;
        _diffBusy = true;
        DiffToggle.IsEnabled = false;
        if (EditToolbar is not null) EditToolbar.IsEnabled = false; // T9：diff 加载期间禁止编辑（互斥）
        if (_toolbarInputs is not null) _toolbarInputs.IsEnabled = false; // T6：输入行同步禁用
        if (DrawToolDrawer is not null) DrawToolDrawer.IsEnabled = false; // T6 修复轮 1：抽屉不在 _toolbar 内，须单独同步禁用
        try
        {
            DiffResult result = await Audit.LoadDiffAsync(txId);
            if (Audit.SelectedTxId != txId) return; // 过期结果（等待期间切换了事务）
            if (result.ErrorMessage is not null)
            {
                DiffToggle.IsChecked = false; // 关分支会清错误 → 错误信息在回退后设置
                Canvas.SetDiffOverlay(null);
                _diffSummary = "";
                SetAuditError(result.ErrorMessage);
            }
            else
            {
                SetAuditError(null);
                Canvas.SetDiffOverlay(new DiffOverlay(result.BeforeItems, result.AddedHandles, result.RemovedHandles));
                _diffSummary = $"Diff +{result.AddedHandles.Count} -{result.RemovedHandles.Count} ~{result.ChangedHandles.Count}";
            }
            Canvas.Invalidate(); // 状态栏摘要刷新
        }
        finally
        {
            _diffBusy = false;
            DiffToggle.IsEnabled = true;
            if (EditToolbar is not null) EditToolbar.IsEnabled = true;
            if (_toolbarInputs is not null) _toolbarInputs.IsEnabled = true;
            if (DrawToolDrawer is not null) DrawToolDrawer.IsEnabled = true; // T6 修复轮 1：与 _toolbar 同源恢复
        }
    }

    private void SetAuditError(string? message)
    {
        if (AuditError is null) return;
        AuditError.Text = message ?? "";
        AuditError.IsVisible = message is not null;
    }

    /// <summary>T7：切换签认事务 → 刷新该事务签认状态。</summary>
    private void OnSignoffTxSelected(object? sender, SelectionChangedEventArgs e) => UpdateSignoffStatus();

    /// <summary>T7：选中事务的签认状态（未签认 / 最新签认人 + 结论 + 本地时间）。</summary>
    private void UpdateSignoffStatus()
    {
        if (SignoffStatus is null || Signoff is null) return;
        if (SignoffTxSelector?.SelectedItem is not TxGroup group)
        {
            SignoffStatus.Text = "";
            return;
        }
        string shortId = group.TxId.Length > 8 ? group.TxId[..8] : group.TxId;
        ReviewSignoff? s = Signoff.SignoffFor(group.TxId);
        SignoffStatus.Text = s is null
            ? $"{shortId}: unsigned"
            : $"{shortId}: {(s.Approved ? "approved ✓" : "rejected ✗")} by {s.Operator} ({s.Ts.ToLocalTime():yyyy-MM-dd HH:mm})";
    }

    /// <summary>
    /// T7：Approve/Reject 共用入口。未选事务 → 引导错误；角色拒绝/自审拒绝/
    /// 存储故障 → 捕获异常行内展示（签认与审计均未落盘）。
    /// </summary>
    private async Task SignCoreAsync(bool approved)
    {
        if (Signoff is null) return;
        if (SignoffTxSelector?.SelectedItem is not TxGroup group)
        {
            SetSignoffError("Select a transaction first");
            return;
        }
        SetSignoffError(null);
        try
        {
            await Signoff.SignAsync(group.TxId, approved, SignoffComment?.Text ?? "");
            UpdateSignoffStatus();
            // 驳回回滚失败（签认记录已落盘）→ 行内提示，不掩盖签认结果。
            SetSignoffError(Signoff.ErrorMessage);
        }
        catch (Exception ex)
        {
            SetSignoffError(ex.Message);
        }
    }

    private void SetSignoffError(string? message)
    {
        if (SignoffError is null) return;
        SignoffError.Text = message ?? "";
        SignoffError.IsVisible = message is not null;
    }

    /// <summary>
    /// T8 纠偏行模板：图层名（计数）+ 名称提示 + 样例句柄 + 语义类下拉 +
    /// Map（人工确认映射）+ Isolate（画布隔离显示）。
    /// </summary>
    private StackPanel BuildAmbiguousRow(AmbiguousLayer a)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(4) };
        panel.Children.Add(new TextBlock
        {
            Text = $"{a.LayerName} ({a.EntityCount})",
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap
        });
        if (a.NameHint.Length > 0)
            panel.Children.Add(new TextBlock
            {
                Text = a.NameHint,
                FontSize = 11,
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap
            });
        panel.Children.Add(new TextBlock
        {
            Text = "样例: " + string.Join(", ", a.SampleHandles),
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap
        });

        var combo = new ComboBox
        {
            ItemsSource = ClassOptions,
            PlaceholderText = "class",
            Width = 110,
            Margin = new Thickness(0, 2)
        };
        var map = new Button { Content = "Map", Margin = new Thickness(4, 2) };
        map.Click += (_, _) => _ = MapCoreAsync(a.LayerName, combo, map);
        var isolate = new Button { Content = "Isolate", Margin = new Thickness(4, 2) };
        isolate.Click += (_, _) => Semantic!.IsolateLayer(a.LayerName);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(combo);
        row.Children.Add(map);
        row.Children.Add(isolate);
        panel.Children.Add(row);
        return panel;
    }

    /// <summary>T8：Scan → 语义扫描（评估期间禁用按钮防重入）。</summary>
    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        if (Semantic is null || SemanticScanButton is null) return;
        SemanticScanButton.IsEnabled = false;
        try { await Semantic.ScanAsync(_skillDirs); }
        finally { SemanticScanButton.IsEnabled = true; }
    }

    /// <summary>T8：Map → 人工确认映射。未选语义类 → 引导错误；失败行内展示。</summary>
    private async Task MapCoreAsync(string layer, ComboBox combo, Button map)
    {
        if (Semantic is null) return;
        if (combo.SelectedItem is not string className || !Enum.TryParse<SemanticClass>(className, out SemanticClass cls))
        {
            SetSemanticError("请先选择语义类");
            return;
        }
        SetSemanticError(null);
        map.IsEnabled = false;
        try { await Semantic.MapAsync(layer, cls); }
        finally { map.IsEnabled = true; }
    }

    /// <summary>T8：扫描/映射完成 → 重建不明确列表 + 计数头部 + 错误展示。</summary>
    private void UpdateSemanticPanel()
    {
        if (Semantic is null || AmbiguousList is null) return;
        AmbiguousList.ItemsSource = Semantic.Ambiguous;
        if (_semanticHeader is not null)
            _semanticHeader.Text =
                $"语义纠偏 — {Semantic.Ambiguous.Count} ambiguous, {Semantic.AnnotationCount} annotations (v{Semantic.Version})";
        SetSemanticError(Semantic.ErrorMessage);
    }

    private void SetSemanticError(string? message)
    {
        if (SemanticError is null) return;
        SemanticError.Text = message ?? "";
        SemanticError.IsVisible = message is not null;
    }

    /// <summary>天读证据：重读 overlay + 发布面板（语义扫描/映射完成、编辑后调用）。</summary>
    private void ReloadDeepRead()
    {
        DeepRead?.Reload();
        UpdateDeepReadPanel();
    }

    /// <summary>
    /// 切片#2 T9：读 .cadagent/semantic.json（overlay 损坏/IO 失败 → 空 overlay + 面板错误提示，
    /// 不抛——窗口照常打开，房间面板显示「无候选」）。
    /// </summary>
    private SemanticOverlay TryLoadRoomOverlay()
    {
        try
        {
            SetRoomOverlayError(null);
            return SemanticOverlay.Load(_roomOverlayPath);
        }
        catch (Exception ex)
        {
            SetRoomOverlayError($"semantic.json 读取失败：{ex.Message}");
            return new SemanticOverlay();
        }
    }

    /// <summary>
    /// 切片#2 T9：重读 overlay → 换绑 VM → 重推画布叠加/面板（语义扫描完成、面板「刷新」）。
    /// 只在磁盘数据变化时调用；确认/驳回自写 overlay 后不重读（避免覆盖未落盘状态）。
    /// </summary>
    private void ReloadRoomCandidates()
    {
        if (RoomCandidates is null) return;
        _roomOverlay = TryLoadRoomOverlay();
        RoomCandidates.ReplaceOverlay(_roomOverlay);
        UpdateRoomPanel();
    }

    /// <summary>
    /// manual-room T6：从画布选中图形设为房间候选——与 CLI <c>semantic make-room</c> 同一服务入口
    /// （<see cref="CadAgent.Data.Semantic.ManualRoomService.Create"/>），View 不另写几何/去重逻辑。
    /// 选中句柄取 <see cref="CanvasViewModel.SelectedHandle"/>：未选中 → 错误行明文 + false（不审计、
    /// 不落盘）；几何拒收 → manual-room-rejected 审计 + 错误行 + false（overlay 零变更）；
    /// 成功 → <b>overlay.Save 落盘先于 manual-room-created 审计</b> → Refresh 候选面（待确认行）+
    /// 重推面板/画布叠加。落盘失败（Save 抛异常）→ 不留声称成功的审计行，错误行走错误行通道。
    /// 所有异常 catch → SetRoomOverlayError（不崩 UI，崩溃防护 C1）。
    /// SheetId 取当前幅面（spec §4：无则 null）；审计 Session="view"、Source="view-room"
    /// （与面板 room-confirmed 同源口径），前后哈希一致（不写图纸）。
    /// </summary>
    internal bool TryMakeRoomFromSelection()
    {
        if (Canvas?.SelectedHandle is not string handle)
        {
            SetRoomOverlayError("请先在画布选中图形（闭合多段线 / 圆 / 矩形的一条边）");
            return false;
        }
        // 编辑/对比/对话在途闸（镜像 OnDeleteClickAsync 首行结构闸）：本入口读 _session.Doc
        // 与 ComputeHash（ApplyAsync 在 Task.Run 上并发写 Doc），在途期间拒绝而非并发读。
        if (_roomOverlay is null || _editBusy || _diffBusy || ChatBusy)
        {
            SetRoomOverlayError(_roomOverlay is null
                ? "房间叠加层未加载，无法设为房间"
                : "编辑/对比/对话操作在途，请等待完成后再设为房间");
            return false;
        }
        try
        {
            var op = _auditIdentity?.Current ?? new OperatorIdentity("unknown", Role.Draw);
            string hash = "";
            try { hash = _session.ComputeHash(); }
            catch (Exception) { /* 哈希不可得不阻断人工设房间：审计前后哈希留空串 */ }
            var r = CadAgent.Data.Semantic.ManualRoomService.Create(
                _roomOverlay, _session, new[] { handle }, RoomNameInput?.Text, 10, _currentSheetId);
            void Audit(string kind, object payload) => _writeAudit?.Append(new AuditEntry(
                DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), "view", "view-room",
                kind, handle, JsonSerializer.Serialize(payload), hash, hash, "", ""));
            if (!r.Ok)
            {
                Audit("manual-room-rejected", new { handle, reason = r.Error });
                SetRoomOverlayError(r.Error);
                return false;
            }
            _roomOverlay.Save(_roomOverlayPath); // 落盘先于审计
            Audit("manual-room-created", new
            {
                id = r.Candidate!.Id, name = r.Candidate.Name, polygonHash = r.Candidate.PolygonHash,
                areaM2 = r.Candidate.AreaM2, handle,
            });
            RoomCandidates?.Refresh();
            UpdateRoomPanel(); // Refresh 只在 StatusMessage/IsStale 变化时经 PropertyChanged 间接触发；显式重推
            SetRoomOverlayError(null);
            return true;
        }
        catch (Exception ex) { SetRoomOverlayError(ex.Message); return false; }
    }

    /// <summary>
    /// 修复轮 I1/I3：房间候选 VM 属性联动。
    /// ① <see cref="RoomCandidateViewModel.StatusMessage"/> / <see cref="RoomCandidateViewModel.IsStale"/>
    /// 变化（含全部拒绝路径的理由文案）→ 刷新面板（状态文本/头部计数/画布叠加），拒绝不再静默；
    /// ② <see cref="RoomCandidateViewModel.SelectedRow"/> 变化且与列表实际选中不一致 → 回写列表
    /// 选中（Refresh 重建行后 ListBox 选择被清空，VM 按 Id 保留的选中在 UI 上不可见——按钮会
    /// 对「看不见的选中」操作，修复轮 I3）。回写触发 SelectionChanged → 同实例赋回 VM
    /// （ReferenceEquals 短路，见 VM.SelectedRow 注释）→ 无循环。
    /// </summary>
    private void OnRoomCandidatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (RoomCandidates is null) return;
        if (e.PropertyName is nameof(RoomCandidateViewModel.StatusMessage)
            or nameof(RoomCandidateViewModel.IsStale))
        {
            UpdateRoomPanel();
        }
        else if (e.PropertyName == nameof(RoomCandidateViewModel.SelectedRow)
            && RoomCandidateList is not null
            && !ReferenceEquals(RoomCandidateList.SelectedItem, RoomCandidates.SelectedRow))
        {
            RoomCandidateList.SelectedItem = RoomCandidates.SelectedRow;
        }
    }

    /// <summary>
    /// 切片#2 T9：overlay → 画布只读叠加（房间/障碍）+ 头部计数/stale 徽章 + 开关可用性 + 状态文本。
    /// 叠加数据与面板行同源（同一 overlay 实例），显隐由两个复选框控制（默认关）。
    /// 修复轮 I1：重入护栏（见 <see cref="_updatingRoomPanel"/>）。
    /// </summary>
    private void UpdateRoomPanel()
    {
        if (_updatingRoomPanel || RoomCandidates is null || _roomOverlay is null) return;
        _updatingRoomPanel = true;
        try
        {
            UpdateRoomPanelCore();
        }
        finally { _updatingRoomPanel = false; }
    }

    private void UpdateRoomPanelCore()
    {
        if (RoomCandidates is null || _roomOverlay is null) return;
        List<RoomCandidate> candidates = _roomOverlay.RoomCandidates;
        Canvas?.SetRooms(candidates
            .Select(c => new RoomOverlay(c.Id, c.Name, c.Polygon, c.InscribeRect, c.Confirmed, c.Rejected))
            .ToList());
        Canvas?.SetObstacles(_roomOverlay.Obstacles
            .Select(o => new ObstacleOverlay(o.Handle, o.Class, o.Bbox, o.Outline, o.GeometryAvailable))
            .ToList());

        // 无数据不可开（同中心线开关口径）；数据消失 → 强制关闭叠加。
        if (ShowRoomsCheck is not null)
        {
            ShowRoomsCheck.IsEnabled = candidates.Count > 0;
            if (candidates.Count == 0 && ShowRoomsCheck.IsChecked == true) ShowRoomsCheck.IsChecked = false;
        }
        if (ShowObstaclesCheck is not null)
        {
            ShowObstaclesCheck.IsEnabled = _roomOverlay.Obstacles.Count > 0;
            if (_roomOverlay.Obstacles.Count == 0 && ShowObstaclesCheck.IsChecked == true)
                ShowObstaclesCheck.IsChecked = false;
        }

        int confirmed = candidates.Count(c => c.Confirmed);
        int rejected = candidates.Count(c => c.Rejected);
        int pending = candidates.Count - confirmed - rejected;
        if (RoomCandidateHeader is not null)
            RoomCandidateHeader.Text =
                $"房间候选 — {candidates.Count} 个（待确认 {pending} / 已确认 {confirmed} / 已驳回 {rejected}）"
                + (RoomCandidates.IsStale && candidates.Count > 0 ? " · 已过期：图纸已变化，需重扫后再确认" : "");

        if (RoomCandidateStatus is not null)
        {
            string status = RoomCandidates.StatusMessage;
            if (_roomLocateNote.Length > 0)
                status = status.Length == 0 ? _roomLocateNote : $"{status} | {_roomLocateNote}";
            RoomCandidateStatus.Text = status;
        }
    }

    /// <summary>
    /// 切片#2 T9：候选行定位——先按证据墙句柄走既有 SelectByHandle（高亮墙环，命中不了则忽略：
    /// 候选几何来自深读墙段，可能不在当前幅面渲染图元里），再平移到内接矩形中心
    /// （<see cref="CanvasViewModel.CenterOnPoint"/>；叠加不是图元，没有可命中的句柄）。
    /// 无几何（假定/未归属）→ 面板提示，不臆造位置。
    /// </summary>
    private void LocateRoomRow(RoomCandidateRow? row)
    {
        if (row is null || Canvas is null || _roomOverlay is null) return;
        RoomCandidate? candidate = _roomOverlay.RoomCandidates.FirstOrDefault(c =>
            string.Equals(c.Id, row.Id, StringComparison.OrdinalIgnoreCase));
        if (candidate is not null)
            foreach (string handle in candidate.EvidenceHandles)
                if (Canvas.SelectByHandle(handle)) break;
        if (RoomCandidates?.CenterOf(row.Id) is (double x, double y))
        {
            Canvas.CenterOnPoint(x, y);
            _roomLocateNote = "";
        }
        else
        {
            _roomLocateNote = "该候选无几何（假定/未归属），无法定位";
        }
        UpdateRoomPanel();
    }

    /// <summary>房间候选 overlay 错误文本（损坏/IO 失败时可见）。</summary>
    private void SetRoomOverlayError(string? message)
    {
        if (RoomCandidateError is null) return;
        RoomCandidateError.Text = message ?? "";
        RoomCandidateError.IsVisible = message is not null;
    }

    /// <summary>天读证据：五区列表源/计数标题/中心线开关态/错误展示刷新。</summary>
    private void UpdateDeepReadPanel()
    {
        if (DeepRead is null) return;
        Canvas?.SetCenterlines(DeepRead.Centerlines);
        if (DeepReadShowCenterlines is not null)
        {
            DeepReadShowCenterlines.IsEnabled = DeepRead.HasCenterlines; // 无中心线不可开
            if (!DeepRead.HasCenterlines && DeepReadShowCenterlines.IsChecked == true)
                DeepReadShowCenterlines.IsChecked = false; // 数据消失 → 叠加关闭（开关事件同步画布）
        }
        if (DeepReadHeader is not null)
            DeepReadHeader.Text =
                $"天读证据 — {DeepRead.CountsSummary}（只读预览，非放行依据）"
                + (DeepRead.SkewedCenterlines > 0 ? $"；畸形中心线 {DeepRead.SkewedCenterlines}" : "");
        int[] counts =
        {
            DeepRead.NativeRows.Count, DeepRead.ExplodeRows.Count, DeepRead.SymbolRows.Count,
            DeepRead.BlockDefRows.Count, DeepRead.EvidenceRows.Count
        };
        for (int i = 0; i < _deepReadSectionHeaders.Length; i++)
            _deepReadSectionHeaders[i].Text = $"{DeepReadSectionNames[i]} ({counts[i]})";
        SetDeepReadError(DeepRead.ErrorMessage);
    }

    private void SetDeepReadError(string? message)
    {
        if (DeepReadError is null) return;
        DeepReadError.Text = message ?? "";
        DeepReadError.IsVisible = message is not null;
    }

    /// <summary>
    /// 天读证据行点击定位：命中 → 清定位失败提示；未命中（句柄只存在于深读证据——
    /// TDb 实体不在当前渲染图元）→ 清画布选中/定位高亮（Select(null)，无独立
    /// deselect API）+ 状态栏提示。提示在下一次成功定位或画布选中接管时清除
    /// （OnCanvasInvalidated），避免陈旧提示误导。
    /// </summary>
    private void LocateDeepReadHandle(string handle)
    {
        if (Canvas is null) return;
        if (Canvas.SelectByHandle(handle))
        {
            SetDeepReadLocateNote("");
            return;
        }
        Canvas.Select(null);
        SetDeepReadLocateNote(LocateMissNote);
    }

    /// <summary>天读证据定位失败提示入状态栏（空串=清除）。</summary>
    private void SetDeepReadLocateNote(string note)
    {
        _deepReadLocateNote = note;
        Canvas?.Invalidate();
    }

    /// <summary>块定义行文本：来源哈希比对——true="本图"；false=来源哈希不一致
    /// （图纸可能已编辑或来自他图，计数不得混读）；null=不可比（"—"，不猜）。</summary>
    internal static string FormatBlockDefRow(BlockDefRow r) =>
        $"{r.BlockName} · {r.RxClass} · {r.Count}"
        + $" · {r.IsCurrentDrawing switch
        {
            true => "本图",
            false => "来源哈希不一致（图纸可能已编辑或来自他图）",
            null => "—"
        }}"
        + (r.DrawingHash is null ? "" : $" · {r.DrawingHash}");

    /// <summary>天读证据：当前图纸哈希（块定义来源比对）；不可得 → null（不猜来源）。</summary>
    private static string? SafeDrawingHash(MainViewModel vm)
    {
        try { return vm.Session.ComputeHash(); }
        catch (Exception) { return null; } // 只读面板：哈希不可得不阻断面板
    }

    /// <summary>天读证据区列表：ItemsSource=区集合，行模板=单 TextBlock（换行自适应）；
    /// tooltip 可选（块定义来源哈希不一致提示）。</summary>
    private static ListBox DeepReadSection<T>(System.Collections.IEnumerable rows, Func<T, string> text,
        Func<T, string?>? tooltip = null)
        where T : class => new()
    {
        ItemsSource = rows,
        Height = 110,
        ItemTemplate = new FuncDataTemplate<T>((row, _) =>
        {
            if (row is null) return new Control();
            var block = new TextBlock
            {
                Text = text(row),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2)
            };
            if (tooltip is not null) ToolTip.SetTip(block, tooltip(row));
            return block;
        })
    };

    /// <summary>天读证据小节标题（计数由 UpdateDeepReadPanel 刷新）。</summary>
    private static TextBlock DeepReadSectionHeader(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(6, 4, 6, 0)
    };

    /// <summary>
    /// T8：Apply → 人工裁定。未选规则 → 引导错误；校验拒绝（互斥/reason 必填/
    /// 孤儿）/存储故障 → 捕获异常行内展示（裁定与审计均未落盘）。
    /// 成功 → AdjudicationsChanged 联动刷新当前裁定列表 + 问题清单。
    /// </summary>
    private async void OnAdjudicateClick(object? sender, RoutedEventArgs e)
    {
        if (Adjudication is null) return;
        if (AdjudicationRuleList?.SelectedItem is not Rule rule)
        {
            SetAdjudicationError("Select a rule first");
            return;
        }
        RuleForce? force = null;
        if (ForceOverrideSelector is { SelectedIndex: > 0 } fs)
            force = Enum.Parse<RuleForce>((string)fs.SelectedItem!);
        bool exempt = ExemptCheck?.IsChecked == true;
        SetAdjudicationError(null);
        try
        {
            await Adjudication.AdjudicateAsync(rule.Id, force, exempt,
                AdjudicationReason?.Text ?? "", AdjudicationInterpretation?.Text ?? "");
        }
        catch (Exception ex)
        {
            SetAdjudicationError(ex.Message);
        }
    }

    /// <summary>T8：裁定成功 → 重建规则列表 + 当前裁定列表。</summary>
    private void UpdateAdjudicationPanel()
    {
        if (Adjudication is null) return;
        if (AdjudicationRuleList is not null) AdjudicationRuleList.ItemsSource = Adjudication.Rules;
        if (AdjudicationList is not null) AdjudicationList.ItemsSource = Adjudication.Adjudications;
    }

    private void SetAdjudicationError(string? message)
    {
        if (AdjudicationError is null) return;
        AdjudicationError.Text = message ?? "";
        AdjudicationError.IsVisible = message is not null;
    }

    /// <summary>T9：激活工具（清预览锚点/Move 基准/旧错误）。Select 恢复默认选择路径。
    /// 最终审查打包小项：_editBusy 硬闸——在途编辑期间工具切换一律忽略
    /// （RaiseEvent 可绕过工具栏 IsEnabled=false，标志位才是结构性保证）。
    /// 视图闭环 T5：_diffBusy 并列硬闸——diff 加载期间同样忽略。</summary>
    private void SetActiveTool(EditTool tool)
    {
        if (Edit is null || Canvas is null || _editBusy || _diffBusy || ChatBusy) return; // I4：+对话轮在途闸
        // 项2 A：布局幅面不再整体禁用（空间守卫下沉到按图元/按点的 EditRouting 判定）。
        Edit.ActiveTool = tool;
        Canvas.SetPendingPoint(null);
        _polyPoints.Clear(); // manual-room T5：切工具清多段线缓冲（防旧顶点混入新图形）
        _polyFirstClick = null;
        _moveBase = null;
        SetEditError(null);
        SetEditWarning(""); // T7：切换工具清掉上一次编辑的警示（与错误通道同口径）
    }

    /// <summary>
    /// Imp#3：Insert/Dimension 子图元渲染句柄为 "{parent}:{i}"（嵌套 "{top}:{i}:{j}"，
    /// RenderModel 展开口径）。默认语义 = 编辑父实体/块整体——剥后缀取顶层句柄传处理器
    /// （EditViewModel.WithHandle 的 ulong.TryParse 只认十进制顶层句柄，后缀会致"非法句柄"
    /// 拒绝）。独立子图元编辑经「子图元」模式（项2 Plan-3：块定义/块内实体编辑，
    /// 全实例生效）提供；块子图元路径自带 SourceHandle，不经本方法。三编辑入口统一经此。
    /// </summary>
    private static string ParentHandle(string handle) => handle.Split(':')[0];

    /// <summary>点工具目标：Route 意图 + 工作坐标（Paper=纸坐标原值；Model=逆映射模型点）。</summary>
    private readonly record struct PointTarget(EditSpaceIntent Intent, double X, double Y);

    /// <summary>
    /// 布局幅面纸面点 → 目标空间（Route 唯一判定：未命中按点是否落在视口 PaperRect 内）。
    /// Paper 意图保留纸坐标原值（纸面新建/预览锚点同源）；Model 且可映射 → 逆映射模型点；
    /// 不可映射（旋转/无有效视口）按路由原因拒绝。模型幅面直通（纸面=模型坐标系，意图 Model）。
    /// </summary>
    private bool TryPointTarget(double px, double py, out PointTarget target)
    {
        target = new PointTarget(EditSpaceIntent.Model, px, py);
        if (!_layoutSheetActive) return true;
        EditRoute route = EditRouting.Route(_layoutViewport, null, (px, py));
        switch (route.Intent)
        {
            case EditSpaceIntent.Paper when _currentLayoutName.Length > 0:
                target = new PointTarget(EditSpaceIntent.Paper, px, py);
                return true;
            case EditSpaceIntent.Paper:
                SetEditError(MissingLayoutNameMessage);
                return false;
            case EditSpaceIntent.Model when route.CanMapModel:
                (double mx, double my) = _layoutViewport!.PaperToModel((px, py));
                target = new PointTarget(EditSpaceIntent.Model, mx, my);
                return true;
            default:
                // 旋转/无有效视口：模型点不可映射（纸面点击不会落到此分支——Route 未命中纸面点恒 Paper）。
                SetEditError(route.Reason ?? NoViewportMessage);
                return false;
        }
    }

    /// <summary>
    /// 编辑目标句柄统一解析（Move/Delete/ChangeLayer 三入口）：属性项 → ATTRIB 实例句柄
    /// （SourceHandle；Handle 为 "{insert}:attr:{tag}" 展示形）；纸面 → SourceHandle（实体自身，
    /// 块子图元已被守卫拒绝）；模型 → 父句柄（Imp#3 块子图元按父实体整体）。
    /// I1：属性项**不分幅面**均取实例句柄——模型幅面落回 ParentHandle 会误中整个 Insert
    /// （删/移/改层命中父块而非属性文本）。</summary>
    private static string EditTargetHandle(RenderItem item, bool paper) =>
        item.AttributeTag is not null ? item.SourceHandle ?? item.Handle
        : paper ? item.SourceHandle ?? item.Handle
        : ParentHandle(item.Handle);

    /// <summary>
    /// 布局幅面按选中图元守卫（Move/Delete/ChangeLayer/改文字 等按图元动作）：Locked → 只读
    /// （先于一切）；子图元模式开启 → BlockChild 意图（两幅面；模型空间子图元保留可映射性判定）；
    /// 模式关闭：BlockChild → 布局幅面行内提示拒绝（模型幅面直通=既有整父语义）；Paper → 允许
    /// （经 out 意图交给调用方加 space/layout 参数）；Model → 可映射性判定（twist/无视口拒绝）。
    /// </summary>
    private bool TryGuardSelection(RenderItem item, out EditSpaceIntent intent)
    {
        intent = EditSpaceIntent.Model;
        // Locked 判定不得按幅面绕过（终审 Important #2）：模型幅面同样经 EditRouting，
        // 使 tch: 只读图元（模型空间）得到「天正对象只读」文案，而非误入编辑路径报「非法句柄」
        // 或冒充「视口框（只读）」。模型幅面无视口上下文（vp=null）不影响 Locked 分支，
        // 其 Model 意图的 CanMapModel=false 亦由下方 `!_layoutSheetActive` 直通保持既有语义。
        EditRoute route = EditRouting.Route(_layoutSheetActive ? _layoutViewport : null, item, (0, 0));
        if (route.Intent == EditSpaceIntent.Locked)
        {
            // 文案单一来源 EditRouting（"视口边框只读"）；契约违约兜底不得复用其他文案。
            SetEditError(route.Reason ?? "视口边框只读");
            return false;
        }
        // 子图元模式（项2 Plan-3 T6）：块子图元按块定义编辑（全实例生效，确认在动作入口）。
        if (item.BlockName is not null && SubEntityToggle?.IsChecked == true)
        {
            intent = EditSpaceIntent.BlockChild;
            if (!_layoutSheetActive || item.Space == RenderSpace.PaperSpace) return true;
            if (!route.CanMapModel)
            {
                SetEditError(route.Reason ?? NoViewportMessage); // 旋转/无视口：增量不可映射
                return false;
            }
            return true;
        }
        if (!_layoutSheetActive) return true;
        switch (route.Intent)
        {
            case EditSpaceIntent.BlockChild:
                SetEditError(BlockChildToggleOffMessage);
                return false;
            case EditSpaceIntent.Paper:
                if (_currentLayoutName.Length == 0)
                {
                    SetEditError(MissingLayoutNameMessage);
                    return false;
                }
                intent = EditSpaceIntent.Paper;
                return true;
            case EditSpaceIntent.Model:
                if (!route.CanMapModel)
                {
                    SetEditError(route.Reason ?? NoViewportMessage);
                    return false;
                }
                return true;
            default: // Unavailable：路由不产出，防御性拒绝
                SetEditError(route.Reason ?? NoViewportMessage);
                return false;
        }
    }

    /// <summary>
    /// 块定义编辑预检（项2 Plan-3 T6；Data 守卫单一来源）：块不存在/受保护（匿名含 Dimension、
    /// XRef、动态、未加载）→ 精确 Data 文案入 EditError，返回 false。只读、无副作用。
    /// </summary>
    private bool TryPreflightBlock(RenderItem item)
    {
        string? blockName = item.BlockName;
        if (blockName is null) return false;
        var block = EditTargetResolver.FindBlock(_session, blockName);
        if (block is null)
        {
            SetEditError(string.Format(EditTargetResolver.BlockNameNotFoundMessage, blockName));
            return false;
        }
        if (!EditTargetResolver.IsBlockEditable(block))
        {
            // 文案用块表规范名（FindBlock 已解析大小写变体），不回声请求侧写法。
            SetEditError(string.Format(EditTargetResolver.BlockProtectedMessage, block.Name));
            return false;
        }
        if (item.SourceHandle is null)
        {
            // 防御：渲染未戳记来源（正常路径恒有子实体句柄）。
            SetEditError(BlockChildSourceMissingMessage);
            return false;
        }
        return true;
    }

    /// <summary>
    /// 块定义变更确认（项2 Plan-3 T6）：预检 → 实例计数（约值，含嵌套估算）→ 模态确认。
    /// 返回确认时的实例计数；取消/被拒 → null（不开始 tx）。计数同时作为
    /// affectedInstances 交给执行调用（审计附注，引擎不依赖）。
    /// </summary>
    private async Task<int?> ConfirmBlockEditAsync(RenderItem item)
    {
        if (!TryPreflightBlock(item)) return null;
        int count = BlockInstanceCounter.Count(_doc, item.BlockName!);
        string msg = $"将修改块定义 {item.BlockName}，影响约 {count} 个实例（含嵌套估算）；所有引用同步变化。继续？";
        bool confirmed = ConfirmEditOverride is not null
            ? await ConfirmEditOverride(msg)
            : await new ConfirmDialog(msg).ShowDialog<bool>(this);
        return confirmed ? count : null;
    }

    /// <summary>
    /// 块定义编辑执行入口（BlockChild 意图）：确认 → 重入兜底 → 经 EditViewModel/StepEngine
    /// 执行（handle=子实体 SourceHandle，block=最内层块名）。<paramref name="apply"/> 收到句柄与确认时的实例计数。
    /// </summary>
    private async Task RunBlockEditAsync(RenderItem item, Func<string, int, Task<EditResult>> apply)
    {
        int? count = await ConfirmBlockEditAsync(item);
        if (count is null) return;
        if (_editBusy || _diffBusy || ChatBusy) return; // 确认等待期间重入（seam 路径防御）+ I4 对话轮在途闸
        string handle = item.SourceHandle!;
        await RunEditAsync(() => apply(handle, count.Value));
    }

    /// <summary>
    /// 布局幅面移动增量：纸面选中 → 原始 dx/dy（纸面增量即图纸增量）；模型（含模型幅面直通）
    /// → ÷视口比例（可映射性经 Route 判定）。<paramref name="intent"/> 交给调用方选择 space 参数。
    /// 块子图元（子图元模式）不走本方法：调用方先判 BlockChild 并自行换算块局部增量。
    /// </summary>
    private bool TryMoveDelta(double bx, double by, double wx, double wy,
        out double dx, out double dy, out EditSpaceIntent intent)
    {
        dx = wx - bx;
        dy = wy - by;
        intent = EditSpaceIntent.Model;
        if (!_layoutSheetActive || Canvas?.SelectedItem is not { } selected) return true;
        EditRoute route = EditRouting.Route(_layoutViewport, selected, (0, 0));
        if (route.Intent == EditSpaceIntent.Paper)
        {
            if (_currentLayoutName.Length == 0)
            {
                SetEditError(MissingLayoutNameMessage); // 纸面目标但缺布局名，不得误报视口原因
                return false;
            }
            intent = EditSpaceIntent.Paper; // 纸面增量即图纸增量（不 ÷s）
            return true;
        }
        if (!route.CanMapModel)
        {
            SetEditError(route.Reason ?? NoViewportMessage);
            return false;
        }
        double s = _layoutViewport!.Scale; // 可映射 ⇒ 非退化，比例可信
        dx /= s;
        dy /= s;
        return true;
    }

    /// <summary>T9 Delete 两段式确认：工具已激活且有选中 → 再按即确认删除；否则激活工具。
    /// 视图闭环 T5：_diffBusy 并列硬闸——diff 加载期间一律忽略。
    /// 视图闭环 T9：第二击先经模态确认（ConfirmDialog.ShowDialog&lt;bool&gt;；headless
    /// 测试经 ConfirmDeleteOverride seam 注入）——取消保持选中不清状态；确认后才走
    /// 既有删除执行逻辑（EditViewModel→StepEngine，无审计旁路）。
    /// 项2 B：布局幅面按选中图元空间守卫（框只读/块子图元 Plan-3/纸面允许）先于确认对话框。</summary>
    private async Task OnDeleteClickAsync()
    {
        if (Edit is null || Canvas is null || _editBusy || _diffBusy || ChatBusy) return; // I4：+对话轮在途闸
        if (Edit.ActiveTool == EditTool.Delete && Canvas.SelectedHandle is string selected)
        {
            // R5：Locked/BlockChild 守卫先于确认（不对只读目标弹确认）；纸面目标允许。
            RenderItem? item = Canvas.SelectedItem;
            EditSpaceIntent intent = EditSpaceIntent.Model;
            if (item is not null && !TryGuardSelection(item, out intent)) return;
            // 项2 Plan-3 T6：子图元模式下的块子图元 → 块定义删除（确认含实例计数）。
            if (intent == EditSpaceIntent.BlockChild)
            {
                string? blockName = item!.BlockName; // BlockChild 意图 ⇒ 最内层块名非空
                await RunBlockEditAsync(item,
                    (h, n) => Edit.DeleteAsync(h, block: blockName, affectedInstances: n));
                return;
            }
            bool paper = item is not null && intent == EditSpaceIntent.Paper;
            bool attribute = item?.AttributeTag is not null; // I1：属性项实例级（模型/纸面同口径）
            string handle = EditTargetHandle(item!, paper);
            string msg = $"确认删除选中实体（句柄 {handle}）？删除经审计管线，可 Undo 撤回。";
            bool confirmed = ConfirmDeleteOverride is not null
                ? await ConfirmDeleteOverride(msg)
                : await new ConfirmDialog(msg).ShowDialog<bool>(this);
            if (!confirmed) return; // 取消：保持选中，不清状态
            // 确认等待期间编辑/diff 抢跑 → 硬闸兜底（模态阻塞 owner 时理论不可达，seam 路径防御）。
            if (_editBusy || _diffBusy || ChatBusy) return; // + I4 对话轮在途闸（对话查询在途不得发起编辑）
            await RunEditAsync(() => paper
                ? Edit.DeleteAsync(handle, PaperSpace, _currentLayoutName, attribute: attribute)
                : Edit.DeleteAsync(handle, attribute: attribute));
        }
        else
            SetActiveTool(EditTool.Delete);
    }

    /// <summary>T9：撤销最近事务（UndoAsync → StepEngine.Rollback，无旁路）。
    /// 视图闭环 T5：_diffBusy 并列硬闸——diff 加载期间一律忽略。
    /// 项2 A：布局幅面允许撤销（整文档回滚，不改当前幅面渲染口径）。</summary>
    private void OnUndoClick(object? sender, RoutedEventArgs e)
    {
        if (Edit is null || _editBusy || _diffBusy || ChatBusy || Edit.RecentTxIds.Count == 0) return; // I4：+对话轮在途闸
        string txId = Edit.RecentTxIds[^1];
        _ = RunEditAsync(() => Edit.UndoAsync(txId));
    }

    /// <summary>T9：ChangeLayer 激活且选中实体时，层下拉选择即应用改层。
    /// 视图闭环 T5：_diffBusy 并列硬闸——diff 加载期间一律忽略。
    /// 项2 B：布局幅面按选中图元空间守卫（框只读/块子图元 Plan-3/纸面允许）先于执行。</summary>
    private void OnEditLayerSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (Edit is null || Canvas is null || _editBusy || _diffBusy || ChatBusy) return; // I4：+对话轮在途闸
        if (Edit.ActiveTool == EditTool.ChangeLayer
            && Canvas.SelectedHandle is string selected
            && EditLayerSelector?.SelectedItem is string layer)
        {
            RenderItem? item = Canvas.SelectedItem;
            EditSpaceIntent intent = EditSpaceIntent.Model;
            if (item is not null && !TryGuardSelection(item, out intent)) return;
            // 项2 Plan-3 T6：子图元模式下块子图元 → 块定义改层（全实例生效，确认先行）。
            if (intent == EditSpaceIntent.BlockChild)
            {
                string? blockName = item!.BlockName; // BlockChild 意图 ⇒ 最内层块名非空
                _ = RunBlockEditAsync(item,
                    (h, n) => Edit.ChangeLayerAsync(h, layer, block: blockName, affectedInstances: n));
                return;
            }
            bool paper = item is not null && intent == EditSpaceIntent.Paper;
            // Imp#3：模型块子图元（模式关）仍按父实体整体改层；纸面取纸面句柄 + space/layout；
            // I1：属性项（不分幅面）取 ATTRIB 句柄实例级改层。
            string handle = EditTargetHandle(item!, paper);
            _ = RunEditAsync(() => paper
                ? Edit.ChangeLayerAsync(handle, layer, PaperSpace, _currentLayoutName)
                : Edit.ChangeLayerAsync(handle, layer));
        }
    }

    /// <summary>
    /// T9：画布左击工具路由（世界坐标）。返回 true=已消费（跳过默认选择）。
    /// Line 第一击设预览锚点、第二击提交；Text/InsertBlock 需工具栏输入（空→引导）；
    /// Move 点击实体选中并记首点基准、点击目标点提交 dx/dy；Delete/ChangeLayer
    /// 点击仅选中（确认走工具栏二次按压/层下拉）。Select 走默认选择路径。
    /// 项2 B（Plan-2 T5）：布局幅面 = 纸面/模型双空间——视口内模型走纸→模型逆映射，纸面
    /// 原值写纸面（space:"paper"+layout），两击跨空间拒绝；视口框只读、块子图元 Plan-3。
    /// </summary>
    private bool OnCanvasToolClick(double wx, double wy)
    {
        if (Edit is null || Canvas is null) return false;
        // T10 重入闸：编辑在途时忽略画布点击（消费事件，不落预览锚点/不改选择）。
        // 视图闭环 T5：_diffBusy 并列硬闸——diff 加载期间同样消费忽略。
        if (_editBusy || _diffBusy || ChatBusy) return true; // + I4 对话轮在途闸（消费事件，不落预览锚点）
        // T5：未钉浮卡开时点画布任意处先收起卡并消费本次点击（钉住卡不收起，也不拦截工具点击）。
        if (CurrentLayout == UiLayout.Floating && OpenCardPage is not null && PinnedPage is null)
        {
            CloseCard();
            return true;
        }
        switch (Edit.ActiveTool)
        {
            case EditTool.Line:
                if (Canvas.PendingPoint is (double x1, double y1))
                {
                    // 两击都须可路由（首击锚点存纸坐标）；任一失败 → 清 pending + 错误，不提交。
                    if (!TryPointTarget(x1, y1, out PointTarget t1) || !TryPointTarget(wx, wy, out PointTarget t2))
                    {
                        Canvas.SetPendingPoint(null);
                        return true;
                    }
                    Canvas.SetPendingPoint(null);
                    if (t1.Intent != t2.Intent)
                    {
                        SetEditError(CrossSpaceMessage); // 跨空间不得混成一条线
                        return true;
                    }
                    _ = RunEditAsync(() => t1.Intent == EditSpaceIntent.Paper
                        ? Edit.DrawLineAsync(t1.X, t1.Y, t2.X, t2.Y, space: PaperSpace, layout: _currentLayoutName)
                        : Edit.DrawLineAsync(t1.X, t1.Y, t2.X, t2.Y));
                }
                else if (TryPointTarget(wx, wy, out _))
                {
                    Canvas.SetPendingPoint((wx, wy)); // 预览锚点存纸坐标（模型幅面=模型坐标）
                }
                return true;

            case EditTool.Rect:
                // manual-room T5：与 Line 同形两击（对角点），两端须同空间；产闭合 4 顶点多段线。
                if (Canvas.PendingPoint is (double rx1, double ry1))
                {
                    if (!TryPointTarget(rx1, ry1, out PointTarget rt1) || !TryPointTarget(wx, wy, out PointTarget rt2))
                    {
                        Canvas.SetPendingPoint(null);
                        return true;
                    }
                    Canvas.SetPendingPoint(null);
                    if (rt1.Intent != rt2.Intent)
                    {
                        SetEditError(CrossSpaceMessage); // 跨空间不得混成矩形
                        return true;
                    }
                    _ = RunEditAsync(() => rt1.Intent == EditSpaceIntent.Paper
                        ? Edit.DrawRectAsync(rt1.X, rt1.Y, rt2.X, rt2.Y, space: PaperSpace, layout: _currentLayoutName)
                        : Edit.DrawRectAsync(rt1.X, rt1.Y, rt2.X, rt2.Y));
                }
                else if (TryPointTarget(wx, wy, out _))
                {
                    Canvas.SetPendingPoint((wx, wy)); // 预览锚点存纸坐标（模型幅面=模型坐标）
                }
                return true;

            case EditTool.Polyline:
                // manual-room T5：v1 仅模型空间（纸面点击明文拒绝）；逐点点击，点回首点（容差内）闭环收尾。
                if (!TryPointTarget(wx, wy, out PointTarget ptp)) return true;
                if (ptp.Intent != EditSpaceIntent.Model)
                {
                    SetEditError("多段线工具仅支持模型空间");
                    return true;
                }
                double closeTol = Canvas.Options.Interaction.PickTolerancePx / Math.Max(Canvas.Scale, 1e-9);
                if (_polyPoints.Count >= 3 && _polyFirstClick is (double fx, double fy)
                    && Math.Sqrt((wx - fx) * (wx - fx) + (wy - fy) * (wy - fy)) <= closeTol)
                {
                    var flat = new List<double>(_polyPoints.Count * 2);
                    foreach (var (px, py) in _polyPoints) { flat.Add(px); flat.Add(py); }
                    _polyPoints.Clear();
                    _polyFirstClick = null;
                    Canvas.SetPendingPoint(null);
                    _ = RunEditAsync(() => Edit.DrawPolylineAsync(flat));
                    return true;
                }
                if (_polyPoints.Count == 0) _polyFirstClick = (wx, wy);
                _polyPoints.Add((ptp.X, ptp.Y)); // 目标坐标（布局视口内=逆映射模型坐标；模型幅面=原值）
                Canvas.SetPendingPoint((wx, wy)); // 预览锚点贴画布当前幅面坐标
                return true;

            case EditTool.Text:
                string text = EditTextInput?.Text ?? "";
                if (text.Length == 0)
                {
                    SetEditError("请先输入文本内容（工具栏文字内容框）");
                    return true;
                }
                if (!TryPointTarget(wx, wy, out PointTarget tp)) return true;
                // 视图闭环 T9：字高取输入框（InvariantCulture；非法/≤0 → 默认 3.5，不崩）。
                // 最终审查顺手修：double.IsFinite 守卫——NaN/Infinity → fallback（∞ 曾通过 >0 检查）。
                // 纸面意图下字高即纸面单位（handlers 纸面坐标语义，不再换算）。
                double height = double.TryParse(TextHeightInput?.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) && double.IsFinite(h) && h > 0 ? h : DefaultTextHeight;
                _ = RunEditAsync(() => tp.Intent == EditSpaceIntent.Paper
                    ? Edit.AddTextAsync(tp.X, tp.Y, text, height, space: PaperSpace, layout: _currentLayoutName)
                    : Edit.AddTextAsync(tp.X, tp.Y, text, height));
                return true;

            case EditTool.InsertBlock:
                string block = EditBlockInput?.Text ?? "";
                if (block.Length == 0)
                {
                    SetEditError("请先输入块名（工具栏块名框）");
                    return true;
                }
                if (!TryPointTarget(wx, wy, out PointTarget bp)) return true;
                // 视图闭环 T9：缩放非法/≤0 → 1；旋转 UI 度 → handler 弧度（非法 → 0）。
                // 最终审查顺手修：double.IsFinite 守卫——NaN/Infinity → fallback（∞ 曾通过 >0 检查；
                // NaN/∞ 入 JsonSerializer 会抛异常致编辑静默失败）。
                double scale = double.TryParse(BlockScaleInput?.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && double.IsFinite(s) && s > 0 ? s : 1;
                double rotation = double.TryParse(BlockRotationInput?.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double deg) && double.IsFinite(deg) ? deg * Math.PI / 180.0 : 0;
                _ = RunEditAsync(() => bp.Intent == EditSpaceIntent.Paper
                    ? Edit.InsertBlockAsync(block, bp.X, bp.Y, scale, rotation, space: PaperSpace, layout: _currentLayoutName)
                    : Edit.InsertBlockAsync(block, bp.X, bp.Y, scale, rotation));
                return true;

            case EditTool.Move:
                int? hit = Canvas.HitTest(wx, wy, Canvas.Options.Interaction.PickTolerancePx / Canvas.Scale);
                if (hit is int i)
                {
                    RenderItem hitItem = Canvas.Items[i];
                    // 布局幅面按下图元空间守卫（框只读/块子图元模式/模型不可映射含旋转）。
                    if (!TryGuardSelection(hitItem, out _)) return true;
                    Canvas.Select(i);
                    _moveBase = hitItem.Points.Count > 0
                        ? hitItem.Points[0]
                        : ((double X, double Y)?)null;
                }
                else if (Canvas.SelectedHandle is string moveHandle && _moveBase is (double bx, double by))
                {
                    RenderItem? selected = Canvas.SelectedItem;
                    _moveBase = null;
                    // 首击后选择可能被改（SelectByHandle/深读定位）→ 按当前选中复检，
                    // 防选中漂移绕过守卫（布局下的 BlockChild 整父移动）。
                    if (selected is not null)
                    {
                        if (!TryGuardSelection(selected, out EditSpaceIntent selIntent)) return true;
                        if (selIntent == EditSpaceIntent.BlockChild)
                        {
                            // 项2 Plan-3 T6：块定义移动——世界增量来源分流后经 Insert 链逆解为局部增量。
                            if (!TryPreflightBlock(selected)) return true; // 匿名/动态/XRef 先拒，勿进逆解
                            // 链缺失不得当恒等增量（BlockEditMath 空链=恒等仅服务其自身契约）。
                            if (selected.ParentInsertChain is not { Count: > 0 })
                            {
                                SetEditError(BlockChainMissingMessage);
                                return true;
                            }
                            double wdx = wx - bx, wdy = wy - by;
                            if (_layoutSheetActive && selected.Space == RenderSpace.ModelSpace)
                            {
                                double vpScale = _layoutViewport!.Scale; // 守卫已证可映射
                                wdx /= vpScale;
                                wdy /= vpScale;
                            }
                            var (ok, ldx, ldy, inverseError) = BlockEditMath.WorldDeltaToBlockDelta(
                                _doc, selected.ParentInsertChain, wdx, wdy);
                            if (!ok)
                            {
                                SetEditError(inverseError); // 奇异/链解析失败：无 tx
                                return true;
                            }
                            _ = RunBlockEditAsync(selected,
                                (h, n) => Edit.MoveAsync(h, ldx, ldy, block: selected.BlockName,
                                    affectedInstances: n));
                            return true;
                        }
                    }
                    if (!TryMoveDelta(bx, by, wx, wy, out double dx, out double dy, out EditSpaceIntent intent)) return true;
                    // Imp#3：模型块子图元句柄→父 Insert/Dimension 整体移动；纸面取纸面句柄；
                    // I1：属性项（不分幅面）取 ATTRIB 句柄实例级移动。
                    bool paper = intent == EditSpaceIntent.Paper;
                    string handle = EditTargetHandle(selected!, paper);
                    _ = RunEditAsync(() => paper
                        ? Edit.MoveAsync(handle, dx, dy, PaperSpace, _currentLayoutName)
                        : Edit.MoveAsync(handle, dx, dy));
                }
                return true;

            case EditTool.Delete:
            case EditTool.ChangeLayer:
                // 选择允许任何图元（含视口框/纸面）；执行前置守卫在工具栏确认/层下拉。
                Canvas.Select(Canvas.HitTest(wx, wy, Canvas.Options.Interaction.PickTolerancePx / Canvas.Scale));
                return true;

            case EditTool.SetText:
                return ApplySetTextClick(wx, wy);

            default:
                return false; // Select：默认 HitTest→Select 路径
        }
    }

    /// <summary>
    /// 项2 Plan-2 T5 / Plan-3 T6：改文字点击——命中图元（无命中则用当前选中）须为文字类或
    /// Insert 属性；目标句柄取 SourceHandle（属性=ATTRIB 句柄，实例级 set-text）。子图元模式下
    /// 块内文字 → 块定义 set-text（block=块名，确认后全实例生效）；模式关 → 行内提示。
    /// 属性项（AttributeTag）BlockName 为 null，恒走实例级路径。
    /// </summary>
    private bool ApplySetTextClick(double wx, double wy)
    {
        int? hitIndex = Canvas!.HitTest(wx, wy, Canvas.Options.Interaction.PickTolerancePx / Canvas.Scale);
        RenderItem? target = hitIndex is int idx ? Canvas.Items[idx] : Canvas.SelectedItem;
        if (target is null)
        {
            SetEditError("请点击文字或属性图元");
            return true;
        }
        if (target.BlockName is not null)
        {
            if (SubEntityToggle?.IsChecked != true)
            {
                SetEditError(BlockChildToggleOffMessage); // 子索引句柄直落处理器只会报"句柄不存在"
                return true;
            }
            if (target.Kind != RenderKind.Text)
            {
                SetEditError("仅文字/属性可改文字");
                return true;
            }
            if (!TryGuardSelection(target, out _)) return true;
            Canvas.Select(hitIndex ?? Canvas.SelectedIndex);
            string blockText = EditTextInput?.Text ?? "";
            _ = RunBlockEditAsync(target,
                (h, n) => Edit!.SetTextAsync(h, blockText, block: target.BlockName, affectedInstances: n));
            return true;
        }
        if (target.Kind != RenderKind.Text && target.AttributeTag is null)
        {
            SetEditError("仅文字/属性可改文字");
            return true;
        }
        if (!TryGuardSelection(target, out _)) return true;
        Canvas.Select(hitIndex ?? Canvas.SelectedIndex);
        // SourceHandle 即真实实体句柄（属性项 Handle 为 "{insert}:attr:{tag}" 展示形）。
        string handle = target.SourceHandle ?? target.Handle;
        string text = EditTextInput?.Text ?? "";
        _ = RunEditAsync(() => Edit!.SetTextAsync(handle, text));
        return true;
    }

    /// <summary>T9：编辑/撤销评估期间禁用工具栏 + Diff 切换（防重入 + diff/编辑互斥）。
    /// 视图闭环 T7：撤销无 EditResult——清掉上一次编辑的回归/闸口警示（图纸已变，旧警告失效）。</summary>
    private async Task RunEditAsync(Func<Task> apply)
    {
        SetEditBusy(true);
        try { SetEditWarning(""); await apply(); }
        finally { SetEditBusy(false); }
    }

    /// <summary>
    /// 视图闭环 T7：带结果的编辑入口——任何非空 EditResult.Warning（Yellow 闸口警示 /
    /// 编辑后 run-regression 回归警告）均入状态栏（此前 RunEditAsync 丢弃结果，Warning
    /// 完全不可见）。新编辑开始先清旧警示；与 EditError 错误通道分离，互不覆盖。
    /// 重载决议：Task&lt;EditResult&gt; 比 Task 更特化，编辑调用点自动命中本重载。
    /// </summary>
    private async Task RunEditAsync(Func<Task<EditResult>> apply)
    {
        SetEditBusy(true);
        try
        {
            SetEditWarning("");
            EditResult result = await apply();
            SetEditWarning(result.Warning);
            // 执行前拒绝（矩形零宽高/多段线点数不足等 VM 前置校验）不经 ApplyAsync，
            // 无 EditCompleted→RefreshAfterEdit 通道；在此把失败原因落到错误行（成功清错仍走
            // EditCompleted 的 SetEditError(Edit.ErrorMessage)，此处不重复成功路径）。
            if (!result.Ok && result.Error.Length > 0) SetEditError(result.Error);
        }
        finally { SetEditBusy(false); }
    }

    /// <summary>T7：编辑警示入状态栏（OnCanvasInvalidated 拼接待显警告；空串=清除）。</summary>
    private void SetEditWarning(string warning)
    {
        _editWarning = warning;
        Canvas?.Invalidate(); // 状态栏重建（EditCompleted 先于结果返回，须再刷一次）
    }

    private void SetEditBusy(bool busy)
    {
        _editBusy = busy; // T10：结构性硬闸（画布点击/工具栏事件均检查）
        if (EditToolbar is not null) EditToolbar.IsEnabled = !busy;
        if (DiffToggle is not null) DiffToggle.IsEnabled = !busy;
        // T6 修复轮 1（审查 Important）：输入行与绘制抽屉与 _toolbar 同源开关；
        // 抽屉在悬浮/经典两布局下均不在 _toolbar 内，EditToolbar 禁用覆盖不到（共用实例，双布局同效）。
        if (_toolbarInputs is not null) _toolbarInputs.IsEnabled = !busy;
        if (DrawToolDrawer is not null) DrawToolDrawer.IsEnabled = !busy;
        // I2（fixwave2）：编辑在途时填充按钮同步禁用（镜像 EditToolbar/DiffToggle；
        // 恢复时仍须让位于 diff 在途/计划编排 busy——与 UpdatePlanPanel 口径一致）。
        // chat-dialog T8：发到对话按钮 busy 同步禁用（镜像 ChatSendButton 口径；
        // 结构闸在 OnSendIssuesToChatClick 首段，IsEnabled 只是视觉提示）。
        if (SendToChatButton is not null) SendToChatButton.IsEnabled = !busy && !_diffBusy
            && !(PlanPreview?.IsBusy ?? false) && !(Chat?.IsBusy ?? false);
        // T8 修复轮 1（发现 1）：对话发送按钮 busy 同步禁用（镜像 SendToChatButton 口径，
        // 同公式含 diff/预览编排/对话轮 busy；结构闸在 OnChatSendClick 首段，IsEnabled
        // 只是视觉提示——编辑在途不得保持可点，防 torn read）。
        if (ChatSendButton is not null) ChatSendButton.IsEnabled = !busy && !_diffBusy
            && !(PlanPreview?.IsBusy ?? false) && !(Chat?.IsBusy ?? false);
    }

    /// <summary>T5：幅面下拉选择 → 刷新画布为该幅面图元（用户交互触发，重新 Fit 到新内容）。
    /// 修复②：_editBusy 硬闸——在途编辑期间程序性 SelectionChanged 也不得切换幅面
    /// （ApplySheet→BuildViewport 枚举 doc.Entities 无会话闸 = torn read，T6/T10 同款
    /// 防护）；忽略并恢复 selector 索引到当前幅面。</summary>
    private void OnSheetSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSheetSelection) return;
        if (_editBusy)
        {
            RestoreSheetSelectorIndex();
            return;
        }
        if (SheetSelector?.SelectedItem is SheetRecord sheet) ApplySheet(sheet, refit: true);
    }

    /// <summary>修复②：恢复幅面下拉索引到当前幅面（抑制程序性 SelectionChanged 递归）。</summary>
    private void RestoreSheetSelectorIndex()
    {
        if (SheetSelector is null) return;
        int index = 0;
        for (int i = 0; i < _sheets.Count; i++)
            if (_sheets[i].SheetId == _currentSheetId) { index = i; break; }
        _suppressSheetSelection = true;
        try { SheetSelector.SelectedIndex = index; }
        finally { _suppressSheetSelection = false; }
    }

    /// <summary>
    /// T5：应用幅面——模型幅面（LayoutName=null）按 FrameBounds 锚点裁剪全模型图元；
    /// 布局幅面（项2 A）：纸面 + 视口内模型（纸→模型逆映射上下文与图元同源计算）。
    /// 刷新 Canvas/Layers/层下拉/状态栏计数；refit=true（用户切换）按新内容 bounds
    /// 重新 Fit，false（编辑重建）保持视图。
    /// </summary>
    private void ApplySheet(SheetRecord sheet, bool refit)
    {
        if (Canvas is null || Layers is null) return;
        IReadOnlyList<RenderItem> items = ItemsForSheet(sheet, out _layoutViewport);
        _layoutSheetActive = sheet.LayoutName is not null; // 状态栏/守卫同源；先于 Refresh 防陈旧注记
        _currentLayoutName = sheet.LayoutName ?? ""; // 纸面写参数 layout 唯一来源（模型幅面清空）
        Canvas.Refresh(items);
        Layers.Refresh(items, _session); // T8：图层表并集（编辑清空某层后空层仍显示）
        if (LayerList is not null) LayerList.ItemsSource = Layers.Layers;
        if (EditLayerSelector is not null)
            EditLayerSelector.ItemsSource = Layers.Layers.Select(l => l.Name).ToList();
        _currentSheetId = sheet.SheetId;
        _currentSheetName = sheet.Name;
        // 切换幅面清除跨空间残留预览锚点/Move 基准（纸面/模型坐标不得混用）。
        // manual-room T5：多段线未收尾缓冲同步清空（幅面坐标系不同，不得续接）。
        Canvas.SetPendingPoint(null);
        _polyPoints.Clear();
        _polyFirstClick = null;
        _moveBase = null;
        _baseStatus = $"{_title} — {items.Count} render items" + _renderConfigNote + DanglingNote;
        if (refit && _canvasControl is { Bounds.Width: > 0, Bounds.Height: > 0 })
            Canvas.Fit(RenderModelBuilder.Bounds(items), _canvasControl.Bounds.Width, _canvasControl.Bounds.Height);
        Canvas.Invalidate();
    }

    /// <summary>
    /// T5/项2 A：幅面图元——模型幅面框内锚点裁剪；布局幅面 ComposeLayout（纸面→
    /// 视口内模型→框）。视口选择唯一经 EditRouting.ContextFrom（纸边界/退化 → null），
    /// 无可用视口 → 仅纸面（诚实降级）。
    /// </summary>
    private IReadOnlyList<RenderItem> ItemsForSheet(SheetRecord sheet, out LayoutViewportContext? viewport)
    {
        if (sheet.LayoutName is null)
        {
            viewport = null;
            return RenderModelBuilder.CropToFrame(_fullModelItems, sheet.FrameBounds);
        }
        ACadSharp.Entities.Viewport? candidate = RenderModelBuilder.FindViewportByHandle(
            _doc, sheet.TitleAttributes.GetValueOrDefault("viewportHandle"));
        viewport = candidate is null ? null : EditRouting.ContextFrom(candidate);
        return RenderModelBuilder.ComposeSheetLayout(_doc, sheet.LayoutName, candidate);
    }

    /// <summary>
    /// T9：编辑/撤销完成（成功或失败）→ 重建渲染模型 → Canvas.Refresh +
    /// Layers.Refresh（T4 承接）+ 图层列表/层下拉/状态栏计数/错误/Undo 可用性。
    /// T5：重建全模型图元 + 幅面登记簿，按当前幅面 Id 保持选择（幅面消失→回退首幅面），
    /// 经 ApplySheet 刷新该幅面图元（保持视图，不重 Fit——legacy 编辑行为）。
    /// </summary>
    private void RefreshAfterEdit(MainViewModel vm)
    {
        if (Canvas is null || Layers is null || Edit is null) return;
        // R11：undo/rollback（StepEngine.Rollback→RestoreState）整体替换 Session.Doc——
        // 同步 _doc 引用，否则布局幅面 ItemsForSheet（FindViewportByHandle/ComposeSheetLayout）用 detached
        // 旧文档渲染 undo 前状态。模型幅面经 _fullModelItems 重建已跟随，布局幅面依赖 _doc。
        _doc = vm.Session.Doc;
        _fullModelItems = RenderModelBuilder.Build(vm.Session);
        _sheets = vm.Session.Sheets;
        SheetRecord sheet = _sheets.FirstOrDefault(s => s.SheetId == _currentSheetId) ?? _sheets[0];
        // 程序性刷新下拉（抑制 SelectionChanged，避免与 ApplySheet 二次刷新/重 Fit）
        _suppressSheetSelection = true;
        if (SheetSelector is not null)
        {
            SheetSelector.ItemsSource = _sheets;
            SheetSelector.SelectedItem = sheet;
        }
        _suppressSheetSelection = false;
        ApplySheet(sheet, refit: false);
        _moveBase = null;
        // 编辑使旧对比失效：Diff 切换回退（关分支幂等清叠加/摘要），避免残留勾选态。
        if (DiffToggle is { IsChecked: true }) DiffToggle.IsChecked = false;
        _diffSummary = "";
        SetEditError(Edit.ErrorMessage);
        if (UndoButton is not null) UndoButton.IsEnabled = Edit.RecentTxIds.Count > 0;
        // T9 承接闭环：审计时间线 live-rebuild（编辑/撤销/回滚后无需重开窗口）
        Audit?.Rebuild();
        // 天读证据：编辑改图后块定义来源哈希/证据表须重读（只读面板，不写审计）。
        ReloadDeepRead();
    }

    private void SetEditError(string? message)
    {
        if (EditError is null) return;
        EditError.Text = message ?? "";
        EditError.IsVisible = message is not null;
    }

    /// <summary>§4.1④ 从问题发到对话（勾选优先，原 OnFillIntentFromIssues 逐字迁移，
    /// 目标改为 ChatInput）：
    /// 有勾选 → intent=勾选项（mandatory+recommended 混合），行格式
    /// "{RuleId} [{Force}]: {Suggestion}"（Force 枚举名原文）；勾选项含 Recommended
    /// → 追加 rule-adopted 采纳审计（Source="rule"，镜像 rule-adjudicated 先例；
    /// 仅 Recommended——Mandatory 是义务非采纳；每次填充各留一条，append-only 不去重）。
    /// 零勾选 → 保持既有 mandatory 自动填充兜底（旧格式 "{RuleId}: {Suggestion}"
    /// 逐字不变）+ 状态栏提示；无 mandatory 项 → 行内引导（先 Refresh 或手动输入）。
    /// 忽略=未勾选正常决策（spec §6.2），不留痕。
    /// I2（合并前 ISTQB fixwave2）：_editBusy/_diffBusy/IsBusy 结构闸——执行在途时
    /// RaiseEvent 可绕过按钮禁用态，而 TryAppendRuleAdoptedAudit 的 ComputeHash 是
    /// 无会话闸读点，busy 一律拒绝（不填充不审计），防 torn read。
    /// chat-dialog T8：闸口径补 Chat.IsBusy（对话轮在途时同样拒绝）。</summary>
    private void OnSendIssuesToChatClick(object? sender, RoutedEventArgs e)
    {
        if (PlanPreview is null || ChatInput is null || Chat is null) return;
        if (_editBusy || _diffBusy || PlanPreview.IsBusy || Chat.IsBusy) return; // 结构硬闸：在途一律忽略
        SetFillIntentNote(""); // 新填充动作先清旧兜底提示（镜像 SetEditWarning 口径）
        List<IssueEntry> all = Issues?.Issues.ToList() ?? new List<IssueEntry>();
        List<IssueEntry> checkedIssues = all.Where(i => i.IsChecked).ToList();
        if (checkedIssues.Count > 0)
        {
            // 采纳审计先行（镜像 AdjudicationViewModel Append 先于 Save）：写失败 →
            // 行内错误、不填充（不崩 UI，无审计旁路）。
            List<IssueEntry> adopted = checkedIssues.Where(i => i.Force == RuleForce.Recommended).ToList();
            if (adopted.Count > 0 && !TryAppendRuleAdoptedAudit(adopted)) return;
            SetPlanError(null);
            ChatInput.Text = string.Join("\n",
                checkedIssues.Select(i => $"{i.RuleId} [{i.Force}]: {i.Suggestion}"));
            return;
        }
        // 零勾选兜底：既有 mandatory 自动填充行为逐字保持。
        List<IssueEntry> mandatory = all.Where(i => i.Force == RuleForce.Mandatory).ToList();
        if (mandatory.Count == 0)
        {
            SetPlanError("问题清单无 mandatory 项——先 Refresh 问题清单或手动输入纠偏意图");
            return;
        }
        SetPlanError(null);
        ChatInput.Text = string.Join("\n", mandatory.Select(i => $"{i.RuleId}: {i.Suggestion}"));
        SetFillIntentNote("未勾选问题，已按 mandatory 自动填充");
    }

    /// <summary>§4.1④ recommended 采纳审计：Kind="rule-adopted"、Source="rule"
    /// （镜像 rule-adjudicated 先例）、Target=图纸路径、Session="view" 常量口径
    /// （镜像 IssuesVM check-run）；params={adopted:[{ruleId,clause,standard}],count}；
    /// 填充不改图纸 → BeforeHash==AfterHash==drawing.ComputeHash()。
    /// I2（fixwave2）：ComputeHash 为无会话闸读点，由 OnSendIssuesToChatClick 首行
    /// busy 结构闸（_editBusy/_diffBusy/PlanPreview.IsBusy/Chat.IsBusy）保护——在途编辑/编排期间不可达。
    /// 返回 false=写入失败（错误已入行内通道，调用方中止填充——不崩 UI）。</summary>
    private bool TryAppendRuleAdoptedAudit(List<IssueEntry> adopted)
    {
        if (_writeAudit is null || _auditIdentity is null)
        {
            // 防御方向=失败口径：加载失败短路当前不可达，但未来重构若使其可达，
            // 必须中止填充并入行内错误——绝不静默跳过审计继续填充（审计旁路）。
            SetPlanError("采纳审计不可用：写审计或身份未加载");
            return false;
        }
        try
        {
            OperatorIdentity op = _auditIdentity.Current;
            string hash = _session.ComputeHash();
            _writeAudit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                "view", "rule", "rule-adopted", _session.SourcePath,
                JsonSerializer.Serialize(new
                {
                    adopted = adopted.Select(i => new { ruleId = i.RuleId, clause = i.Clause, standard = i.Standard }).ToArray(),
                    count = adopted.Count
                }),
                hash, hash, "", ""));
            return true;
        }
        catch (Exception ex)
        {
            // 镜像现状降级（AdjudicationViewModel 审计先行 + UI 行内错误）：不崩 UI。
            SetPlanError($"采纳审计写入失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>§4.1④ 兜底提示入状态栏（OnCanvasInvalidated 拼接待显文本；空串=清除）。</summary>
    private void SetFillIntentNote(string note)
    {
        _fillIntentNote = note;
        Canvas?.Invalidate(); // 状态栏重建（镜像 SetEditWarning）
    }

    /// <summary>chat-dialog T8：发送（async void 包装 Chat.SendAsync）。
    /// 重入闸在 Chat.SendAsync（IsBusy 一键一发）+ busy 同步禁用（UpdateChatPanel）；
    /// 异常入错误通道（SetPlanError，镜像既有 async void 惯例），不崩进程。
    /// T8 修复轮 1（发现 1）：_editBusy/_diffBusy/PlanPreview.IsBusy 硬闸——IsEnabled
    /// 只是视觉提示，RaiseEvent 可绕过禁用态；Chat.SendAsync 开轮 _session.ComputeHash()
    /// 与 chat-turn 审计的 ComputeHash 均为无会话闸读点，在途触达=torn read（I2/T10
    /// 同类防线，镜像旧 OnGeneratePlanClick 硬闸），编辑/diff/预览编排在途一律忽略。</summary>
    private async void OnChatSendClick(object? sender, RoutedEventArgs e)
    {
        if (_editBusy || _diffBusy || (PlanPreview?.IsBusy ?? false)) return; // 结构硬闸：在途一律忽略
        if (Chat is null || ChatInput is null) return;
        string text = ChatInput.Text ?? "";
        if (string.IsNullOrWhiteSpace(text)) return;
        ChatInput.Text = "";
        Task turn = Chat.SendAsync(text); // 同步段置 IsBusy=true 先于首个 await
        UpdateChatPanel(); // 轮在途 UI 同步（发送禁用 / 取消按钮启用，发现 2）
        try { await turn; }
        catch (Exception ex) { SetPlanError(ex.Message); }
        finally { UpdateChatPanel(); }
    }

    /// <summary>T8 修复轮 1（发现 2）：取消当前对话轮（spec §5.1 用户取消 H-4）——
    /// Chat.Cancel() 取消在途路由 LLM/查询/写图预览，该轮落 turn_cancelled 不进后续上下文。
    /// 结构闸不必重复：无在途轮时 Cancel 空操作（_cts 为 null）。</summary>
    private void OnChatCancelClick(object? sender, RoutedEventArgs e) => Chat?.Cancel();

    /// <summary>chat-dialog T8：对话面板刷新——消息列表 + stale 横幅 + 发送按钮 busy 态
    /// + 错误通道（计划错误优先，聊天错误兜底）。事件经 Dispatcher.Post marshal 到
    /// UI 线程后调用；发送完成也同步刷新。会话下拉随消息变化刷新（新会话文件在首轮
    /// 落盘后出现；初始装配经构造尾 UpdateChatPanel 覆盖）。
    /// T8 修复轮 1（发现 2）：取消按钮仅 Chat.IsBusy 时可用（用户取消当前轮 H-4 入口）。
    /// I5（终审修复波）：新对话/会话下拉随轮在途同步禁用（结构闸在 NewSession/LoadSession
    /// 开头 IsBusy return，IsEnabled 只是视觉提示）。</summary>
    private void UpdateChatPanel()
    {
        if (Chat is null) return;
        // 真机验收回归（2026-12-25）：Messages 是普通 List（无 INotifyCollectionChanged），
        // 重绑同一引用 Avalonia 不重建容器 → 消息面板恒空。绑新快照强制刷新。
        if (ChatMessagesList is not null) ChatMessagesList.ItemsSource = Chat.Messages.ToList();
        if (ChatStaleBanner is not null) ChatStaleBanner.IsVisible = Chat.IsStale;
        if (ChatSendButton is not null)
            ChatSendButton.IsEnabled = !(_editBusy || _diffBusy || Chat.IsBusy || (PlanPreview?.IsBusy ?? false));
        if (ChatCancelButton is not null)
            ChatCancelButton.IsEnabled = Chat?.IsBusy ?? false; // 仅对话轮在途可用
        if (NewChatButton is not null)
            NewChatButton.IsEnabled = !(Chat?.IsBusy ?? false); // I5：轮在途换会话 → 记录错位，禁用
        if (ChatSessionSelector is not null)
            ChatSessionSelector.IsEnabled = !(Chat?.IsBusy ?? false);
        SetPlanError(PlanPreview?.ErrorMessage ?? Chat?.ErrorMessage);
        RefreshChatSessionList();
    }

    /// <summary>C1（终审修复波）：RefreshChatSessionList 文件 IO 异常 → 错误通道
    /// （镜像 OnChatSendClick catch 口径），不崩进程。</summary>
    private void OnNewChatClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            Chat?.NewSession();
            RefreshChatSessionList();
        }
        catch (Exception ex) { SetPlanError(ex.Message); }
    }

    /// <summary>C1（终审修复波）：LoadSession 文件 IO 异常 → 错误通道，不崩进程
    /// （同步 SelectionChanged lambda 无 catch 即崩进程）。</summary>
    private void OnChatSessionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSessionSelection) return; // 程序化重绑不是用户选择（真机验收回归 2026-12-25）
        try
        {
            if (ChatSessionSelector?.SelectedItem is string sid && Chat is not null && sid != Chat.SessionId)
                Chat.LoadSession(sid);
        }
        catch (Exception ex) { SetPlanError(ex.Message); }
    }

    // RefreshChatSessionList 重绑 ItemsSource 会触发 SelectionChanged 自动选中首项 →
    // OnChatSessionSelected 把新对话换掉的 _store 载回旧会话（新对话被静默回滚，
    // 真机验收 2026-12-25 实测）。程序化刷新期间抑制该事件。
    private bool _suppressSessionSelection;

    private void RefreshChatSessionList()
    {
        if (ChatSessionSelector is null || Chat is null) return;
        var sessions = ChatViewModel.ListSessions(_projectDir);
        _suppressSessionSelection = true;
        try
        {
            ChatSessionSelector.ItemsSource = sessions;
            ChatSessionSelector.SelectedItem = sessions.Contains(Chat.SessionId) ? Chat.SessionId : null;
        }
        finally { _suppressSessionSelection = false; }
    }

    /// <summary>
    /// chat-dialog T8（R-9）：Admin 路由权限动作执行器——接既有 VM（无旁路）：
    /// adjudicate→AdjudicationViewModel.AdjudicateAsync、signoff→SignoffViewModel.SignAsync、
    /// export→ExportReportAsync（报告导出重入闸复用 _reportBusy）。
    /// </summary>
    private async Task<string> ExecuteChatAdminAsync(ChatRoute route)
    {
        var p = route.Params ?? new Dictionary<string, string>();
        switch (route.Capability)
        {
            case ChatCapabilities.Adjudicate:
            {
                if (Adjudication is null) return "裁定面板不可用";
                RuleForce? force = p.TryGetValue("force", out var fv) ? Enum.Parse<RuleForce>(fv, true) : null;
                bool exempt = p.TryGetValue("exempt", out var ex) && ex == "true";
                await Adjudication.AdjudicateAsync(p["ruleId"], force, exempt, p["reason"],
                    p.GetValueOrDefault("interpretation") ?? "");
                return $"已裁定规则 {p["ruleId"]}：{(exempt ? "豁免" : "强制力 " + p.GetValueOrDefault("force"))}";
            }
            case ChatCapabilities.Signoff:
            {
                if (Signoff is null) return "签认面板不可用";
                bool approved = p.TryGetValue("approved", out var ap) && ap == "true";
                await Signoff.SignAsync(p["txId"], approved, p.GetValueOrDefault("comment") ?? "");
                return $"已签认事务 {p["txId"]}：{(approved ? "通过" : "驳回")}";
            }
            case ChatCapabilities.Export:
            {
                if (_reportBusy) return "报告导出正在执行，请稍候";
                await ExportReportAsync();
                return ReportStatus?.Text ?? "导出完成";
            }
            default: return $"未知权限动作: {route.Capability}";
        }
    }

    /// <summary>视图闭环 T10：计划面板刷新——预览/出境同意可见性 + 步骤列表 +
    /// 状态文本（Status/LastTxId）+ 错误通道（ErrorMessage）。事件经 Dispatcher.Post
    /// marshal 到 UI 线程后调用；按钮 Click 应答后也同步刷新。
    /// chat-dialog T8：生成/填充按钮退役（发送 busy 态归 UpdateChatPanel）。</summary>
    private void UpdatePlanPanel()
    {
        if (PlanPreview is null) return;
        if (PlanPreviewList is not null) PlanPreviewList.ItemsSource = PlanPreview.PreviewSteps;
        if (PlanPreviewSection is not null) PlanPreviewSection.IsVisible = PlanPreview.IsPreviewVisible;
        if (EgressConsentSection is not null) EgressConsentSection.IsVisible = PlanPreview.IsEgressConsentVisible;
        if (EgressPromptText is not null) EgressPromptText.Text = PlanPreview.EgressPrompt;
        // 最终审查顺手修（T10）：确认/拒绝按钮仅在 PreviewReady 处理后启用（_planConfirmPending），
        // 点击应答后立即禁用至下一轮 PreviewReady——防纠正循环确认到尚未显示的计划。
        if (ConfirmPlanButton is not null) ConfirmPlanButton.IsEnabled = _planConfirmPending;
        if (RejectPlanButton is not null) RejectPlanButton.IsEnabled = _planConfirmPending;
        if (PlanStatusText is not null)
        {
            string text = PlanPreview.Status;
            if (PlanPreview.LastTxId is string tx)
                text += (text.Length > 0 ? " | " : "") + $"tx {(tx.Length > 8 ? tx[..8] : tx)}";
            PlanStatusText.Text = text;
        }
        SetPlanError(PlanPreview.ErrorMessage);
    }

    private void SetPlanError(string? message)
    {
        if (PlanError is null) return;
        PlanError.Text = message ?? "";
        PlanError.IsVisible = message is not null;
    }

    /// <summary>T6：无 audit.db 时的只读空存储占位——视图绝不创建/写入审计库。</summary>
    private sealed class EmptyAuditStore : IAuditStore
    {
        public AuditRecord Append(AuditEntry e) =>
            throw new InvalidOperationException("视图为只读回放，不允许写入审计");
        public IReadOnlyList<AuditRecord> ReadAll() => Array.Empty<AuditRecord>();
        public bool VerifyChain(out string error) { error = ""; return true; }
    }

    /// <summary>
    /// T8：无 audit.db 时的写审计占位——打开窗口不建库（沿用 T6 约定），
    /// 首次 Append（扫描/映射/裁定）才惰性创建 SqliteAuditStore 落痕。
    /// 创建前的 ReadAll/VerifyChain 表现为空库（只读回放语义不变）。
    /// </summary>
    private sealed class LazyWriteAuditStore : IAuditStore
    {
        private readonly string _dbPath;
        private readonly object _createLock = new();
        private SqliteAuditStore? _inner;

        public LazyWriteAuditStore(string dbPath) => _dbPath = dbPath;

        private SqliteAuditStore Ensure()
        {
            // 双检锁（审查修复）：并发首写（Scan 的后台 Append 与裁定的同步
            // Append 共享本占位）必须创建同一个 SqliteAuditStore——两个实例
            // 各持独立 _writeLock，事务交错读同一链头会写出重复 seq/断链。
            SqliteAuditStore? inner = _inner;
            if (inner is not null) return inner;
            lock (_createLock)
            {
                if (_inner is null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_dbPath))!);
                    _inner = new SqliteAuditStore(_dbPath);
                }
                return _inner;
            }
        }

        public AuditRecord Append(AuditEntry e) => Ensure().Append(e);
        public IReadOnlyList<AuditRecord> ReadAll() => _inner?.ReadAll() ?? Array.Empty<AuditRecord>();
        public bool VerifyChain(out string error)
        {
            error = "";
            return _inner is null || _inner.VerifyChain(out error);
        }
    }
}
