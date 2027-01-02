using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>T10 修轮1 N2：通道侧「跑后进程数审计」必须覆盖**每一条**返回路径。</b>
/// <para>
/// 旧实现只在 6 处调用 <c>RecordAuditAfter()</c>；**ProgID 钉版本校验失败**与
/// **<c>catch (CadRuntimeException)</c>（＝发现非本方进程）**两条返回路径**没有**调用
/// ⇒ <c>AuditAfter</c> 为 null，**恰在最需要审计的路径缺失**；
/// <c>catch (InvalidOperationException) { throw; }</c>（结构性守卫 fail-loud 穿透）同样要覆盖。</para>
/// <para>
/// 本类逐条驱动各早退分支并断言 <see cref="AcadProbe.AuditAfter"/> **非 null**，
/// 且其内容与本用例注入的只读审计缝一致（证明是**本次求值**落下的审计，而不是上一条用例的残留）。
/// </para>
/// <para>
/// **安全形状**：全程**零 COM、零真机、零进程启动**——探针的 COM 激活缝一律换成
/// **fail-loud 抛错委托**（即使分支走错也只会抛 <see cref="InvalidOperationException"/>，
/// **绝不可能**拉起 AutoCAD）；ProgID 解析缝 / 注册表读取缝 / 进程枚举缝 / 存活缝 /
/// 登记目录缝 / 审计读取缝全部注入。授权闸**只经 <see cref="LiveLaneGate.Authorized"/> 测试缝
/// 注入为真**（与既有 <c>AcadProbeSeamScopedCacheTests</c> / <c>AcadOwnershipProofRound3Tests</c>
/// 同款），**未摘掉任何守卫或授权闸**。</para>
/// </summary>
public class AcadProbeAuditAfterTests : IDisposable
{
    private readonly Func<bool> _origLaneAuthorized = LiveLaneGate.Authorized;
    private readonly Func<Type, object?> _origProbeCreate = AcadProbe.CreateComInstance;
    private readonly Func<string, Type?> _origProbeResolver = AcadProbe.ProgIdTypeResolver;
    private readonly Func<string, ProgIdRegistration> _origRegReader = VendorProgIdRegistry.RegistrationReader;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<string, VendorProcessSnapshot[]> _origAuditReader = VendorProcessAudit.SnapshotReader;
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly string _registryDir;

    public AcadProbeAuditAfterTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t10f1-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.ProcessAlive = _ => false;
        AcadWindows.HwndReader = _ => 0;
        AcadWindows.WindowProcessId = _ => 0;
    }

    public void Dispose()
    {
        LiveLaneGate.Authorized = _origLaneAuthorized;
        AcadProbe.CreateComInstance = _origProbeCreate;
        AcadProbe.ProgIdTypeResolver = _origProbeResolver;
        VendorProgIdRegistry.RegistrationReader = _origRegReader;
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorProcessAudit.SnapshotReader = _origAuditReader;
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    /// <summary>本用例专用的只读审计缝：只报一个可辨认的 PID（证明 AuditAfter 来自本次求值）。</summary>
    private static void UseAuditMarker(int markerPid) =>
        VendorProcessAudit.SnapshotReader = _ => new[]
        {
            new VendorProcessSnapshot(markerPid, DateTime.UtcNow, false, null),
        };

    private static void AssertAuditAfterRecorded(int markerPid)
    {
        VendorProcessAuditSnapshot after = AcadProbe.AuditAfter!;
        Assert.NotNull(after);
        Assert.False(after.EnumerationFailed);
        Assert.Contains(markerPid, after.AllPids);   // 本次求值落下的审计（非上一条用例残留）
    }

    // ================= ⓪ 未授权早退 =================

    [Fact]
    public void UnauthorizedEarlyReturn_RecordsAuditAfter()
    {
        UseAuditMarker(7000);
        AcadProbe.CreateComInstance = _ => throw new InvalidOperationException("未授权时绝不得走到激活缝");
        LiveLaneGate.Authorized = () => false;

        Assert.False(AcadProbe.Available);
        AssertAuditAfterRecorded(7000);
    }

    // ================= ① ProgID 解析失败早退 =================

    [Fact]
    public void ProgIdUnresolvableEarlyReturn_RecordsAuditAfter()
    {
        UseAuditMarker(7001);
        AcadProbe.CreateComInstance = _ => throw new InvalidOperationException("本分支绝不得走到激活缝");
        LiveLaneGate.Authorized = () => true;
        AcadProbe.ProgIdTypeResolver = _ => null;

        Assert.False(AcadProbe.Available);
        Assert.Contains("无 AutoCAD ProgID 注册", AcadProbe.SkipReason, StringComparison.Ordinal);
        AssertAuditAfterRecorded(7001);
    }

    // ================= ② ProgID 钉版本校验失败早退（T10 修轮1 N2 补） =================

    [Fact]
    public void ProgIdPinValidationFailedEarlyReturn_RecordsAuditAfter()
    {
        UseAuditMarker(7002);
        AcadProbe.CreateComInstance = _ => throw new InvalidOperationException("本分支绝不得走到激活缝");
        LiveLaneGate.Authorized = () => true;
        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        // LocalServer32 指向 2014（不含期望标记「AutoCAD 2017」）⇒ 钉版本校验失败。
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2014\acad.exe /Automation", null);

        Assert.False(AcadProbe.Available);
        Assert.Contains("钉版本校验失败", AcadProbe.SkipReason, StringComparison.Ordinal);
        AssertAuditAfterRecorded(7002);
    }

    // ================= ③ 归属守卫发现非本方进程（T10 修轮1 N2 补） =================

    [Fact]
    public void ForeignInstanceGuardThrows_EarlyReturn_RecordsAuditAfter()
    {
        UseAuditMarker(7003);
        AcadProbe.CreateComInstance = _ => throw new InvalidOperationException("本分支绝不得走到激活缝");
        LiveLaneGate.Authorized = () => true;
        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        // 归属守卫：存在**有可见主窗口**的他方实例 ⇒ 立即抛 CadRuntimeException（不代为关闭）。
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(8888, DateTime.UtcNow, true, "user.dwg - AutoCAD 2017"),
        };

        Assert.False(AcadProbe.Available);
        Assert.Contains("用户 AutoCAD 会话在场", AcadProbe.SkipReason, StringComparison.Ordinal);
        AssertAuditAfterRecorded(7003);
    }

    // ================= ④ 结构性守卫 fail-loud 穿透（T10 修轮1 N2 补） =================

    [Fact]
    public void FailLoudSeamRethrow_RecordsAuditAfter_BeforeThrowing()
    {
        UseAuditMarker(7004);
        AcadProbe.CreateComInstance = _ => throw new InvalidOperationException("【结构性守卫】本用例不得真的激活");
        LiveLaneGate.Authorized = () => true;
        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();

        var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", ex.Message, StringComparison.Ordinal);
        AssertAuditAfterRecorded(7004);   // **重抛前已补记跑后审计**
    }
}
