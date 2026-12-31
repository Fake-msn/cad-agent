using System.Runtime.InteropServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// AutoCAD 真机可用性探针（Lazy 缓存，整套测试只探一次）。
/// <para>
/// **T9（2027-01-01）改造要点**：
/// </para>
/// <list type="bullet">
/// <item>取消「检出任意 acad 进程即 Skip」的标准降低——改为与产品同一套归属判定
///   （<see cref="VendorGuard.EnsureNoForeignInstance"/>）：<c>Own</c> 需显式授权才清除、
///   <c>Unknown</c> 轮询等待至超时如实报告、<c>UserSession</c> 立即报告且**不代为关闭**。</item>
/// <item>**停止必须可验证**：<c>app.Quit()</c> 之后 <see cref="VendorGuard.WaitForProcessExit"/> 返回 bool；
///   本方实例**确实退出**才可返回可用；超时未退出必须返回不可用并写明「本方实例未能停止（PID=…）」，
///   **绝不允许**用「可用」掩盖。</item>
/// <item>ProgID 钉版本 + 启动前只读校验（孤儿注册/未注册/版本不符各有独立文案）。</item>
/// <item>激活失败三类可区分（已有实例拒绝呼叫 / 孤儿注册 / 其它），不再一律猜「孤儿注册」。</item>
/// </list>
/// </summary>
internal static class AcadProbe
{
    private static int _evaluations;

    /// <summary>
    /// 探针 Lazy 求值次数（**只读计数器：读它不触发求值**）——
    /// 供「未授权时真机探针不被触碰」的用例钉住：先记 before、调用被测入口、再断 unchanged。
    /// 求值即意味着可能 COM 激活 AutoCAD，故该计数是「是否触达真机探针」的可断言信号。
    /// </summary>
    internal static int Evaluations => Volatile.Read(ref _evaluations);

    /// <summary>探针收尾等待本方实例退出的上界。</summary>
    internal static TimeSpan ExitWait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// 收尾判定的**纯函数**（单测可钉，不触 COM / 不触进程）：
    /// 只有本方实例**确实全部退出**才判可用；超时仍有进程一律不可用并写明 PID。
    /// </summary>
    internal static (bool Ok, string Reason) DecideAfterQuit(bool exited, VendorInstanceScan remaining)
    {
        if (exited && !remaining.HasAny)
            return (true, string.Empty);

        var pids = remaining.Instances
            .Where(i => i.Pid > 0)
            .Select(i => i.Pid.ToString())
            .ToArray();
        string pidText = pids.Length > 0 ? string.Join(",", pids) : "不可读";
        return (false,
            $"本方实例未能停止（PID={pidText}）：Quit 已发出但进程仍在（等待 {ExitWait}）——" +
            "**不得**当作可用；本工具不代为杀死它，请人工确认后重跑（残留实例会被记为本工具残留，授权后可清除）。");
    }

    private static readonly Lazy<(bool Ok, string Reason)> _probe = new(() =>
    {
        Interlocked.Increment(ref _evaluations);

        // ① ProgID 解析（只读注册表，不激活）
        var type = Type.GetTypeFromProgID(VendorProfiles.Acad.ProgId);
        if (type == null)
            return (false, $"本机无 AutoCAD ProgID 注册（{VendorProfiles.Acad.ProgId}），跳过真机测试");

        // ② 钉版本只读校验（CLSID → LocalServer32 须指向期望版本；孤儿注册在此即被准确点名）
        ProgIdValidation validation = VendorProgIdRegistry.Validate(
            VendorProfiles.Acad.ProgId, VendorProfiles.Acad.ExpectedLocalServerMarker);
        if (!validation.Ok)
            return (false, $"AutoCAD ProgID 钉版本校验失败（{validation.Problem}）：{validation.Message}");

        // ③ 归属守卫（不再「有 acad 进程就 Skip」）：Own 需显式授权才清除 / Unknown 轮询等待 /
        //    UserSession 立即如实报告且不代为关闭。异常消息即实际现象。
        try
        {
            VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);
        }
        catch (CadRuntimeException ex)
        {
            return (false, ex.Message);
        }

        HashSet<int> beforePids = SnapshotInstancePids();
        dynamic? app = null;
        try
        {
            app = Activator.CreateInstance(type)!;
            // 真机核定（2026-11-24，AutoCAD 2014）：激活返回≠初始化完成，启动窗口内
            // Visible=false 被拒（实测约 0.4s 后恢复）。拒绝有两种包装形态：
            // Invoke 层→COMException(0x80010001)；GetIDsOfNames 层→MissingMemberException
            // （消息含 HRESULT）。xunit 工作线程非 STA，消息过滤器不适用→双形态有界重试。
            // M1（PR#24 修复波）：上限/延迟引用 AcadRuntime 同一 internal 常量
            // （默认 60×500ms=30s，与 SetVisibleStartupReady 同款语义，不再硬编码漂移）。
            for (int i = 0; ; i++)
            {
                try { app!.Visible = false; break; }
                catch (Exception ex) when (IsStartupRejection(ex) && i < AcadRuntime.StartupRetryAttempts - 1)
                {
                    Thread.Sleep(AcadRuntime.StartupRetryDelay);
                }
            }
            RegisterOwnInstances(beforePids, "acad-probe");
            app!.Quit();
            // T9：停止必须可验证——只有确实退出才可判可用。
            bool exited = VendorGuard.WaitForProcessExit(VendorProfiles.Acad, ExitWait);
            (bool ok, string reason) = DecideAfterQuit(exited, VendorGuard.ScanInstances(VendorProfiles.Acad));
            if (ok) UnregisterOwnInstances();
            return (ok, reason);
        }
        catch (Exception ex)
        {
            if (app == null)
            {
                // 激活层即失败：区分三类（已有实例拒绝呼叫 / 孤儿注册 / 其它），不再一律猜孤儿注册。
                return (false, ClassifyActivationFailure(ex));
            }

            // 激活成功后异常：best-effort 收尾，不留 acad.exe（探针文档契约"失败不留实例"）。
            try { app.Quit(); } catch { /* 收尾失败不二次抛（RPC 已断连等） */ }
            try { VendorGuard.WaitForProcessExit(VendorProfiles.Acad, ExitWait); } catch { /* 收尾失败不二次抛 */ }
            return (false, $"AutoCAD 探针激活后异常（已 best-effort 收尾）：{ex.Message}；真机环境须人工排查后重跑");
        }
    });

    public static bool Available => _probe.Value.Ok;

    /// <summary>跳过原因（与 Available 同一次 Lazy 求值记录；先读 Available 再读本属性）。</summary>
    public static string SkipReason => _probe.Value.Reason;

    // ---- 本方实例登记（Own 归属依据；登记文件在仓库之外） ----

    private static readonly List<int> _registeredPids = new();

    private static HashSet<int> SnapshotInstancePids()
    {
        var pids = new HashSet<int>();
        try
        {
            if (!VendorGuard.AnyInstanceRunning(VendorProfiles.Acad)) return pids;
            foreach (VendorInstanceInfo info in VendorGuard.ScanInstances(VendorProfiles.Acad).Instances)
                if (info.Pid > 0) pids.Add(info.Pid);
        }
        catch { /* 快照失败 → 空集（保守侧） */ }
        return pids;
    }

    private static void RegisterOwnInstances(HashSet<int> beforePids, string purpose)
    {
        try
        {
            if (!VendorGuard.AnyInstanceRunning(VendorProfiles.Acad)) return;
            foreach (VendorInstanceInfo info in VendorGuard.ScanInstances(VendorProfiles.Acad).Instances)
            {
                if (info.Pid <= 0 || beforePids.Contains(info.Pid)) continue;
                VendorInstanceRegistry.Register(VendorProfiles.Acad.ProcessName, info.Pid, info.StartTimeUtc, purpose);
                if (!_registeredPids.Contains(info.Pid)) _registeredPids.Add(info.Pid);
            }
        }
        catch { /* 登记失败降级为未登记（后续按 Unknown 轮询），安全侧失败 */ }
    }

    private static void UnregisterOwnInstances()
    {
        foreach (int pid in _registeredPids)
        {
            try { VendorInstanceRegistry.Unregister(VendorProfiles.Acad.ProcessName, pid); } catch { /* best-effort */ }
        }
        _registeredPids.Clear();
    }

    /// <summary>激活层失败的三类区分（纯函数：只看异常 + 只读注册表事实）。</summary>
    internal static string ClassifyActivationFailure(Exception ex)
    {
        if (IsStartupRejection(ex))
            return "AutoCAD 已有实例拒绝接收呼叫（0x80010001 RPC_E_CALL_REJECTED / 0x8001010A）：" +
                   "通常是既有实例处于启动/模态框状态——本机 ProgID 注册正常（有 LocalServer32），" +
                   "**不是**注册缺失类问题；须先按归属处置既有实例后重跑";

        ProgIdRegistration registration = VendorProgIdRegistry.Read(VendorProfiles.Acad.ProgId);
        if (registration.Registered && string.IsNullOrWhiteSpace(registration.LocalServer32))
            return $"AutoCAD ProgID {VendorProfiles.Acad.ProgId} 为孤儿注册（CLSID {registration.Clsid} 无 LocalServer32）: {ex.Message}";

        return $"AutoCAD COM 激活失败（其它原因；本机 ProgID 注册正常、有 LocalServer32）: {ex.Message}";
    }

    // 启动窗口拒绝双形态判定（COMException HRESULT 直判；MissingMemberException 消息含 HRESULT）。
    private static bool IsStartupRejection(Exception ex) =>
        ex is COMException com
            ? com.HResult == unchecked((int)0x80010001) || com.HResult == unchecked((int)0x8001010A)
            : ex is MissingMemberException mm
              && (mm.Message.Contains("0x80010001") || mm.Message.Contains("0x8001010A"));
}
