using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// 厂商实例守卫参数化测试（PR#17 CUIX 竞态修复泛化；T9 归属判定改造后重写）。
/// <para>
/// **既有断言改动清单（T9 逐条说明，理由均为「用户裁定取消『有 CAD 进程就拒绝』的标准降低」）**：
/// </para>
/// <list type="number">
/// <item><c>ForeignInstancePresent_ThrowsWithCuixMessage</c> → 改名为
///   <c>ForeignInstancePresent_Unknown_ReportsHonestlyNotLegacyCuixText</c>：旧断言
///   （消息含 <c>CUIX</c>/<c>串行</c>/厂商名，且「检出任意 acad 进程即抛」）正是被用户判定不可接受的行为；
///   新断言要求**如实报告轮询超时**并显式钉住「旧文案不得再出现」。判别力更强（新增负向断言）。</item>
/// <item><c>CaseInsensitiveProcessName_Detected</c>：保留「大小写不敏感检出」这一原判据，
///   但期望结果由「抛旧 CUIX 文案」改为「检出并按归属如实报告」；同时补 <c>InstanceEnumerator</c> 缝
///   注入（原实现只依赖 <c>ProcessNames</c>，归属改造后必须给出实例详情才能确定性分类）。</item>
/// <item><c>WaitForProcessExit_ClearsWithinWait_Returns</c>：由「无断言」**加强**为
///   <c>Assert.True(...)</c>（新签名返回 bool）。</item>
/// <item><c>WaitForProcessExit_Timeout_ReturnsSilently</c> → 改名为
///   <c>WaitForProcessExit_Timeout_ReturnsFalseNotSilent</c> 并由「无断言」**加强**为
///   <c>Assert.False(...)</c>——旧实现超时静默 return 正是本次事故根因之一。</item>
/// </list>
/// <para>未改动的既有断言：<c>NoInstance_ReturnsImmediately</c>、
/// <c>ForeignInstanceExitsWithinWait_Proceeds</c>、<c>OtherVendorProcess_NotDetected</c>
/// （语义与断言逐字保留）。归属三分支（Own/UserSession/Unknown）与清除授权见
/// <see cref="VendorGuardOwnershipTests"/>。</para>
/// </summary>
public class VendorGuardTests : IDisposable
{
    private readonly Func<string[]> _originalNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _originalWait = VendorGuard.GuardWait;
    private readonly TimeSpan _originalExit = VendorGuard.ExitWait;
    private readonly TimeSpan _originalPoll = VendorGuard.PollInterval;
    private readonly Func<string, VendorProcessSnapshot[]> _originalEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _originalRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;

    public VendorGuardTests()
    {
        VendorGuard.PollInterval = TimeSpan.FromMilliseconds(20);
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _originalNames;
        VendorGuard.GuardWait = _originalWait;
        VendorGuard.ExitWait = _originalExit;
        VendorGuard.PollInterval = _originalPoll;
        VendorGuard.InstanceEnumerator = _originalEnumerator;
        VendorInstanceOwnershipClassifier.RecordsReader = _originalRecords;
    }

    public static IEnumerable<object[]> Profiles()
    {
        yield return new object[] { VendorProfiles.Zwcad };
        yield return new object[] { VendorProfiles.Acad };
    }

    private static VendorProcessSnapshot[] OneUnregisteredNoWindow(int pid) => new[]
    {
        new VendorProcessSnapshot(pid, new DateTime(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc), false, null),
    };

    [Theory]
    [MemberData(nameof(Profiles))]
    public void NoInstance_ReturnsImmediately(VendorProfile profile)
    {
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.EnsureNoForeignInstance(profile);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void ForeignInstancePresent_Unknown_ReportsHonestlyNotLegacyCuixText(VendorProfile profile)
    {
        VendorGuard.ProcessNames = () => new[] { profile.ProcessName };
        VendorGuard.InstanceEnumerator = _ => OneUnregisteredNoWindow(2852);
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(profile));

        // 如实报告轮询超时 + 实例事实；旧「请关闭已有 AutoCAD（含人工会话）后重试」文案必须消失。
        Assert.Contains("轮询等待超时", ex.Message);
        Assert.Contains("2852", ex.Message);
        Assert.Contains(profile.Vendor, ex.Message);
        Assert.DoesNotContain("请关闭已有", ex.Message);
        Assert.DoesNotContain("串行", ex.Message);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void ForeignInstanceExitsWithinWait_Proceeds(VendorProfile profile)
    {
        int calls = 0;
        VendorGuard.ProcessNames = () => ++calls <= 2 ? new[] { profile.ProcessName } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => OneUnregisteredNoWindow(2852);
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);
        VendorGuard.EnsureNoForeignInstance(profile);
        Assert.True(calls >= 3);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void CaseInsensitiveProcessName_Detected(VendorProfile profile)
    {
        VendorGuard.ProcessNames = () => new[] { profile.ProcessName.ToUpperInvariant() };
        VendorGuard.InstanceEnumerator = _ => OneUnregisteredNoWindow(2852);
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);
        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(profile));
        Assert.Contains("2852", ex.Message);   // 大小写不同的进程名仍被检出并如实报告
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void OtherVendorProcess_NotDetected(VendorProfile profile)
    {
        // 异厂商进程不触发守卫（ZWCAD 守卫不得拦 acad，反之亦然）
        var other = profile.Vendor == "ZWCAD" ? "acad" : "ZWCAD";
        VendorGuard.ProcessNames = () => new[] { other };
        VendorGuard.InstanceEnumerator = _ => throw new InvalidOperationException("异厂商进程不得做详情枚举");
        VendorGuard.EnsureNoForeignInstance(profile);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void WaitForProcessExit_ClearsWithinWait_Returns(VendorProfile profile)
    {
        int calls = 0;
        VendorGuard.ProcessNames = () => ++calls <= 2 ? new[] { profile.ProcessName } : Array.Empty<string>();
        Assert.True(VendorGuard.WaitForProcessExit(profile, TimeSpan.FromSeconds(5)));
        Assert.True(calls >= 3);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void WaitForProcessExit_Timeout_ReturnsFalseNotSilent(VendorProfile profile)
    {
        VendorGuard.ProcessNames = () => new[] { profile.ProcessName };
        Assert.False(VendorGuard.WaitForProcessExit(profile, TimeSpan.FromMilliseconds(120)));
    }
}
