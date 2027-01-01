using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>T10（2027-01-01）：真机通道授权闸（AutoCAD 侧）的非空断言用例。</b>
/// <para>
/// 口径：授权闸默认关；未授权时**所有**真机用例落显式「未取证」Skip（不是通过、不是静默），
/// 且**门禁不得自行拉起 AutoCAD**（<see cref="AcadProbe"/> 的自拉起受同一道闸约束）。
/// </para>
/// <para>
/// 本类**全程零 COM、零真机、零进程启动**：探针的 COM 激活缝 / ProgID 解析缝 / 注册表读取缝 /
/// 进程枚举缝 / 存活缝 / 登记目录缝 / HWND→PID 缝全部注入或处于 fail-loud 默认；
/// 并由「激活缝一次都没被调用」这条断言钉住「未授权 ⇒ 绝不拉起」。
/// </para>
/// </summary>
public class AcadLiveLaneTests : IDisposable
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
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly Func<string, VendorProcessSnapshot[]> _origAuditReader = VendorProcessAudit.SnapshotReader;
    private readonly string _registryDir;

    public AcadLiveLaneTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t10-lane-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF8888F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.CurrentProcessId = () => 4242;
        AcadWindows.HwndReader = _ => 0;
        AcadWindows.WindowProcessId = _ => 0;
        // 进程数审计走注入缝（**只读**；不枚举真实进程表）。
        VendorProcessAudit.SnapshotReader = _ => Array.Empty<VendorProcessSnapshot>();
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
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        VendorProcessAudit.SnapshotReader = _origAuditReader;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    /// <summary>假 COM 应用（必须 public：dynamic 绑定从探针所在程序集发起）。</summary>
    public sealed class FakeProbeApp
    {
        public int QuitCalls { get; private set; }
        public bool Visible { get; set; }
        public void Quit() => QuitCalls++;
    }

    // ================= ① 授权闸默认关；未授权 ⇒ 探针不自行拉起、落「未取证」 =================

    [Fact]
    public void Unauthorized_ProbeNeverActivates_AndReportsExplicitNotTaken()
    {
        int seamCalls = 0;
        AcadProbe.CreateComInstance = _ => { seamCalls++; return new FakeProbeApp(); };
        LiveLaneGate.Authorized = () => false;

        int before = AcadProbe.Evaluations;
        bool available = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.False(available, "未授权时探针绝不得判可用");
        Assert.Equal(0, seamCalls);   // **激活缝一次都没被调用** ⇒ 门禁不可能自行拉起 AutoCAD
        Assert.Equal(before + 1, AcadProbe.Evaluations);
        Assert.Equal(LiveLaneGate.NotTakenReason, reason);
        Assert.Contains("未取证", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Unauthorized_ProbeStillRecordsProcessCountAudit_ReadOnly()
    {
        AcadProbe.CreateComInstance = _ => throw new InvalidOperationException("未授权时绝不得走到激活缝");
        LiveLaneGate.Authorized = () => false;

        _ = AcadProbe.Available;

        Assert.NotNull(AcadProbe.AuditBefore);
        Assert.NotNull(AcadProbe.AuditAfter);
        Assert.False(AcadProbe.AuditBefore!.EnumerationFailed);
        Assert.Equal(0, AcadProbe.AuditBefore.CountOf("acad"));
        Assert.Equal(0, AcadProbe.AuditBefore.CountOf("ZWCAD"));
    }

    [Fact]
    public void Unauthorized_SeamThrows_IsFailClosed_NotAuthorized()
    {
        LiveLaneGate.Authorized = () => throw new InvalidOperationException("环境变量不可读");
        AcadProbe.CreateComInstance = _ => throw new InvalidOperationException("未授权时绝不得走到激活缝");

        Assert.False(AcadProbe.Available);
        Assert.Contains("未取证", AcadProbe.SkipReason, StringComparison.Ordinal);
    }

    // ================= ⑪ 授权闸不得破坏「探针缓存按激活缝身份分槽」语义 =================

    [Fact]
    public void Unauthorized_SameSeam_RepeatedReads_DoNotReEvaluate()
    {
        int seamCalls = 0;
        AcadProbe.CreateComInstance = _ => { seamCalls++; return new FakeProbeApp(); };
        LiveLaneGate.Authorized = () => false;

        int before = AcadProbe.Evaluations;
        bool first = AcadProbe.Available;
        bool second = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.Equal(before + 1, AcadProbe.Evaluations);   // 同一真实缝下重复读**不得**额外求值
        Assert.Equal(0, seamCalls);
        Assert.Equal(first, second);
        Assert.Equal(LiveLaneGate.NotTakenReason, reason);
    }

    [Fact]
    public void Authorized_ThenUnauthorized_ConclusionNeverLeaksAcrossSeams()
    {
        // 授权缝产出的结论只属于授权缝那一槽；缝换成另一个身份后必须重新求值。
        int authorizedCalls = 0;
        AcadProbe.CreateComInstance = _ => { authorizedCalls++; return new FakeProbeApp(); };
        LiveLaneGate.Authorized = () => true;
        int before = AcadProbe.Evaluations;
        _ = AcadProbe.Available;
        Assert.Equal(before + 1, AcadProbe.Evaluations);
        Assert.Equal(1, authorizedCalls);

        // 换成 fail-loud 缝（另一身份）⇒ 绝不得复用上一槽（授权缝）的结论，必须 fail-loud。
        TestComActivationGuard.RestoreProbeFailLoudDefault();
        Assert.NotEqual(
            TestComActivationGuard.RealProbeActivationDelegate().Method,
            AcadProbe.CreateComInstance.Method);

        var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", ex.Message, StringComparison.Ordinal);

        // 授权缝**不得**被再次调用（结论没有跨身份泄漏回旧缝）。
        Assert.Equal(1, authorizedCalls);

        // fail-loud 槽必须**继续缓存异常并重抛**（⑪）：重复读不再额外求值。
        int afterFailLoud = AcadProbe.Evaluations;
        var again = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", again.Message, StringComparison.Ordinal);
        Assert.Equal(afterFailLoud, AcadProbe.Evaluations);
        Assert.Equal(1, authorizedCalls);
    }

    [Fact]
    public void Unauthorized_FailLoudSeam_StillThrows_NotSwallowedIntoSkip()
    {
        // fail-loud 必须穿透：授权闸不得把「忘记注入即变红」吞成「未取证」静默 Skip。
        TestComActivationGuard.RestoreProbeFailLoudDefault();
        LiveLaneGate.Authorized = () => true;   // 授权时 fail-loud 桩必须真的抛

        var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", ex.Message, StringComparison.Ordinal);
        Assert.Contains("AcadProbe", ex.Message, StringComparison.Ordinal);
    }

    // ================= 真机用例属性：未授权 ⇒ 发现期 Skip「未取证」 =================

    [Fact]
    public void LiveLaneAttributes_SkipWithNotTaken_WhenUnauthorized()
    {
        LiveLaneGate.Authorized = () => false;

        Assert.Equal(LiveLaneGate.NotTakenReason, new LiveLaneFactAttribute().Skip);
        Assert.Equal(LiveLaneGate.NotTakenReason, new LiveLaneTheoryAttribute().Skip);
        Assert.Equal(LiveLaneGate.NotTakenReason, new LiveLaneSkippableFactAttribute().Skip);
        Assert.Equal(LiveLaneGate.NotTakenReason, new LiveLaneSkippableTheoryAttribute().Skip);
    }

    [Fact]
    public void LiveLaneAttributes_NoSkip_WhenAuthorized()
    {
        LiveLaneGate.Authorized = () => true;

        Assert.Null(new LiveLaneFactAttribute().Skip);
        Assert.Null(new LiveLaneTheoryAttribute().Skip);
        Assert.Null(new LiveLaneSkippableFactAttribute().Skip);
        Assert.Null(new LiveLaneSkippableTheoryAttribute().Skip);
    }

    // ================= 结构钉住：所有 RequiresAutoCAD 用例都带授权闸属性 =================

    [Fact]
    public void EveryRequiresAutoCadTestMethod_CarriesLiveLaneAttribute()
    {
        // 结构约束：任何带 [Trait("Category","RequiresAutoCAD")] 的类，其每个测试方法都必须带
        // LiveLane* 属性——否则未授权时会真的跑起来（=可能拉起 AutoCAD）。
        // 明确豁免：`TchLiveS1DeliveryEvidenceTests` 是**授权门钉子类**（从不激活），
        // `BaseBindLayoutScopeTests` 里 3 条纯 DWG 夹具往返用例（零 CAD）。
        var exempt = new HashSet<string>(StringComparer.Ordinal)
        {
            "TchLiveS1DeliveryEvidenceTests",
        };
        var exemptMethods = new HashSet<string>(StringComparer.Ordinal)
        {
            "Fixture_EveryPaperLayoutHasOneInsert_RoundTripsThroughDwg",
            "SplitFixture_EachPaperLayoutHoldsDifferentBlock_RoundTripsThroughDwg",
            "NestedFixture_OuterTwiceInModel_InnerOnceInsideOuter_RoundTripsThroughDwg",
        };

        var offenders = new List<string>();
        foreach (Type type in typeof(AcadLiveLaneTests).Assembly.GetTypes())
        {
            bool live = type.GetCustomAttributesData().Any(a =>
                a.AttributeType.Name == "TraitAttribute" &&
                a.ConstructorArguments.Count == 2 &&
                a.ConstructorArguments[0].Value as string == "Category" &&
                a.ConstructorArguments[1].Value as string == "RequiresAutoCAD");
            if (!live) continue;
            if (exempt.Contains(type.Name)) continue;

            foreach (System.Reflection.MethodInfo m in type.GetMethods(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            {
                bool isTest = m.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length > 0;
                if (!isTest) continue;
                if (exemptMethods.Contains(m.Name)) continue;
                bool gated = m.GetCustomAttributes(inherit: true)
                    .Any(a => a.GetType().Name.StartsWith("LiveLane", StringComparison.Ordinal));
                if (!gated) offenders.Add(type.Name + "." + m.Name);
            }
        }

        Assert.Empty(offenders);
    }
}
