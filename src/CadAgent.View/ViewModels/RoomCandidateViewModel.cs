using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.View.ViewModels;

/// <summary>
/// 房间候选面板行（切片#2 T9）：只读投影 + 状态文案。<see cref="StateText"/> 同时暴露假定/旋转
/// 警示（禁自动布灯），<see cref="ConfidenceText"/> 保留置信度（上限 0.75 &lt; 闸口 0.8。
/// 不变量 2：对操作者可见）。
/// </summary>
public sealed record RoomCandidateRow(string Id, string? Name, string? SheetId,
    string AreaText, string ConfidenceText, string StateText, bool Confirmed, bool Rejected);

/// <summary>
/// 房间候选确认面板（切片#2 spec §10）。确认/驳回一律走 <see cref="RoomConfirmationService"/>
/// （与 CLI 同一入口，不变量 10）；本类只负责行投影、状态文案与审计/落盘委托调用——
/// <b>不在 View 内触发 COM 深读</b>（overlay 无候选时只显示提示文案，深读由 CLI semantic scan
/// 完成）。审计/落盘均为注入委托：View 侧传 <c>IAuditStore.Append</c> 与
/// <c>overlay.Save(overlayPath)</c>，测试传内存收集器（不触真实文件）。
/// <para>
/// <b>落盘先于审计</b>（镜像 CLI CommandRouter.Rooms 与 T8 修复轮）：落盘失败时不得留下声称
/// 成功的审计行。stale 时服务层已清除全部确认，该清除同样必须落盘。
/// </para>
/// </summary>
public sealed class RoomCandidateViewModel : INotifyPropertyChanged
{
    /// <summary>无候选时的提示（深读是 CLI 的事，View 不代跑——见类注释）。</summary>
    internal const string EmptyHint =
        "无房间候选：需先在 CLI 跑 semantic scan（自动深读）；无闭合墙环时不出候选";

    private SemanticOverlay _overlay;
    private readonly Func<string> _drawingHash;
    private readonly Action<AuditEntry> _auditAppend;
    private readonly Action _saveOverlay;
    private readonly IIdentityProvider? _identity;
    private RoomCandidateRow? _selected;
    private string _status = "";
    private bool _isStale;

    public RoomCandidateViewModel(SemanticOverlay overlay, Func<string> drawingHash,
        Action<AuditEntry> auditAppend, Action saveOverlay, IIdentityProvider? identity = null)
    {
        _overlay = overlay ?? throw new ArgumentNullException(nameof(overlay));
        _drawingHash = drawingHash ?? throw new ArgumentNullException(nameof(drawingHash));
        _auditAppend = auditAppend ?? throw new ArgumentNullException(nameof(auditAppend));
        _saveOverlay = saveOverlay ?? throw new ArgumentNullException(nameof(saveOverlay));
        _identity = identity;
        RefreshCommand = new RelayCommand(_ => Refresh());
        ConfirmCommand = new RelayCommand(_ => Act(reject: false));
        RejectCommand = new RelayCommand(_ => Act(reject: true));
        Refresh();
    }

    /// <summary>候选行（Id Ordinal 序，<see cref="RoomConfirmationService.List"/> 口径）。</summary>
    public ObservableCollection<RoomCandidateRow> Rows { get; } = new();

    public ICommand RefreshCommand { get; }
    public ICommand ConfirmCommand { get; }
    public ICommand RejectCommand { get; }

    /// <summary>
    /// 当前选中行（确认/驳回作用对象；null → 命令拒绝并提示）。相等判定用实例
    /// （ReferenceEquals）而非 record 值相等——修复轮 I3：<see cref="Refresh"/> 重建行后
    /// 「同值新实例」必须发 PropertyChanged，否则 View 无法把列表选中镜像到 VM 保留的行
    /// （ListBox 对 Rows.Clear() 的选择清除不触发 SelectionChanged，UI 选中会静默漂移）。
    /// </summary>
    public RoomCandidateRow? SelectedRow
    {
        get => _selected;
        set { if (ReferenceEquals(_selected, value)) return; _selected = value; OnChanged(); }
    }

    /// <summary>最近一次操作结果/拒绝理由（空串=无提示）。UI 状态栏展示。</summary>
    public string StatusMessage
    {
        get => _status;
        private set { if (_status == value) return; _status = value; OnChanged(); }
    }

    /// <summary>
    /// 候选是否过期（overlay.RoomSourceHash ≠ 当前图纸哈希，单一判据
    /// <see cref="RoomConfirmationService.IsStale"/>）：UI 头部徽章用，Refresh 时更新。
    /// </summary>
    public bool IsStale
    {
        get => _isStale;
        private set { if (_isStale == value) return; _isStale = value; OnChanged(); }
    }

    /// <summary>确认成功（供 UI 刷新叠加/重绘）；驳回不触发。</summary>
    public event Action? Confirmed;

    /// <summary>
    /// 确认<b>或</b>驳回成功（两者都触发；修复轮 I1：驳回同样改 overlay 状态，View 据此
    /// 重推画布叠加 Rejected=true/头部计数——只订 <see cref="Confirmed"/> 会让驳回后的
    /// 画布/头部停在旧态）。
    /// </summary>
    public event Action? Changed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 换绑 overlay 并刷新（语义扫描/映射完成、编辑后重读磁盘时调用）：View 只持有一份
    /// overlay 实例，重扫后必须换成新读的实例，否则确认会写回陈旧 overlay。
    /// </summary>
    public void ReplaceOverlay(SemanticOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        _overlay = overlay;
        Refresh();
    }

    /// <summary>
    /// 定位点（行选择/双击居中）：内接矩形中心；无内接矩形用多边形首点；都无 → null
    /// （假定/未归属候选：只列证据，无几何可定位）。
    /// </summary>
    public (double X, double Y)? CenterOf(string id)
    {
        RoomCandidate? c = _overlay.RoomCandidates.FirstOrDefault(x =>
            string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (c is null) return null;
        if (c.InscribeRect is { } r) return (r.X + r.Width / 2, r.Y + r.Depth / 2);
        if (c.Polygon.Count >= 2) return (c.Polygon[0], c.Polygon[1]);
        return null;
    }

    /// <summary>重读 overlay 内存表 → 重建行（保留同 Id 的选中行）。</summary>
    public void Refresh()
    {
        string? keepId = _selected?.Id;
        Rows.Clear();
        foreach (RoomCandidate c in RoomConfirmationService.List(_overlay, sheetId: null))
            Rows.Add(ToRow(c));
        SelectedRow = keepId is null
            ? null
            : Rows.FirstOrDefault(r => string.Equals(r.Id, keepId, StringComparison.OrdinalIgnoreCase));
        IsStale = RoomConfirmationService.IsStale(_overlay, SafeHash());
        StatusMessage = Rows.Count == 0 ? EmptyHint : "";
    }

    private static RoomCandidateRow ToRow(RoomCandidate c) => new(
        c.Id, c.Name, c.SheetId,
        c.AreaM2 > 0 ? c.AreaM2.ToString("F2", CultureInfo.InvariantCulture) + " m²" : "—",
        "conf " + c.Confidence.ToString("F2", CultureInfo.InvariantCulture),
        c.Confirmed ? "已确认"
            : c.Rejected ? "已驳回"
            : c.Flags.HasFlag(RoomCandidateFlags.Assumed) ? "待确认（假定区域，禁自动布灯）"
            : c.Flags.HasFlag(RoomCandidateFlags.Rotated) ? "待确认（旋转房间，禁自动布灯）"
            : "待确认",
        c.Confirmed, c.Rejected);

    /// <summary>
    /// 确认/驳回唯一路径：服务层三闸（stale / 不存在 / 已驳回不得复活）→ 先落盘后审计。
    /// 失败时也落盘（stale 清除必须持久化）并记失败 kind（room-stale / *-failed）。
    /// </summary>
    private void Act(bool reject)
    {
        if (SelectedRow is null) { StatusMessage = "请先选择一个房间候选"; return; }

        string id = SelectedRow.Id;
        string hash = SafeHash();
        OperatorIdentity op = Operator();
        RoomConfirmResult r = reject
            ? RoomConfirmationService.Reject(_overlay, id, op.Account, hash)
            : RoomConfirmationService.Confirm(_overlay, id, op.Account, hash);

        if (!r.Ok)
        {
            if (!TrySave()) return; // 落盘失败：不留声称结果的审计行
            _auditAppend(Entry(hash, FailureKind(r.Failure, reject), id, new { error = r.Error }));
            Refresh();
            StatusMessage = r.Error;
            return;
        }

        string target = r.Candidate!.Id; // 落库规范 Id（大小写可能与输入不同）
        if (!TrySave()) return;
        _auditAppend(Entry(hash, reject ? "room-rejected" : "room-confirmed", target, new
        {
            id = target,
            name = r.Candidate.Name,
            sheetId = r.Candidate.SheetId,
            polygonHash = r.Candidate.PolygonHash,
            inscribeRect = r.Candidate.InscribeRect,
        }));
        Refresh();
        StatusMessage = "";
        if (!reject) Confirmed?.Invoke();
        Changed?.Invoke(); // 确认与驳回成功都通知（View 重推叠加/面板；见事件注释）
    }

    /// <summary>失败审计 kind 按机器可读原因分派（不嗅探明文——明文只说给人听）。</summary>
    private static string FailureKind(RoomConfirmFailure failure, bool reject) => failure switch
    {
        RoomConfirmFailure.Stale => "room-stale",
        _ => reject ? "room-rejected-failed" : "room-confirm-failed",
    };

    /// <summary>落盘（前置）：失败即状态提示并中止（内存状态已改、未落盘——必须让操作者看见）。</summary>
    private bool TrySave()
    {
        try
        {
            _saveOverlay();
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"落盘失败（{ex.Message}）：内存状态已改但未写入 semantic.json，请重试";
            return false;
        }
    }

    /// <summary>当前图纸哈希；不可得 → 空串（所有候选按 stale 拒绝——fail-closed）。</summary>
    private string SafeHash()
    {
        try { return _drawingHash() ?? ""; }
        catch (Exception) { return ""; }
    }

    /// <summary>操作者身份：注入身份提供者优先（与签认/编辑/裁定同源），否则沿用进程用户兜底。</summary>
    private OperatorIdentity Operator()
    {
        try
        {
            if (_identity?.Current is { } op) return op;
        }
        catch (Exception)
        {
            // 身份不可得 → 兜底（不阻断人工确认；审计仍记进程用户）
        }
        return new OperatorIdentity(Environment.UserName ?? "unknown", Role.Draw);
    }

    /// <summary>审计行：Session="view"、Source="view-room"（与 view-report 同风格），
    /// 前后哈希一致（人工确认不改图纸）。</summary>
    private AuditEntry Entry(string hash, string kind, string target, object payload) =>
        new(DateTimeOffset.UtcNow, Operator().Account, Operator().Role.ToString(), "view", "view-room",
            kind, target, JsonSerializer.Serialize(payload), hash, hash, "", "");

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
