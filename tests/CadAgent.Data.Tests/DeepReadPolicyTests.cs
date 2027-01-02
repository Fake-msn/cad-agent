using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T6：深读判定纯函数——每个降级原因一条用例，并钉住优先序与“部分降级”口径。</summary>
public class DeepReadPolicyTests
{
    private static DeepReadInputs Ok(
        bool runtimeIsAcad = true, bool bridge = true, string? bridgeProblem = null,
        bool fonts = true, string? fontHint = null, bool foreign = false, int tch = 3257, bool optOut = false)
        => new(runtimeIsAcad, bridge, bridgeProblem, fonts, fontHint, foreign, tch, optOut);

    [Fact]
    public void Decide_AllGood_RunsBothChannels()
    {
        var d = DeepReadPolicy.Decide(Ok());
        Assert.True(d.RunNative);
        Assert.True(d.RunExplode);
        Assert.Null(d.SkipReason);
        Assert.Null(d.Guidance);
    }

    [Fact]
    public void Decide_UserOptedOut_SkipsBothWithoutGuidance()
    {
        var d = DeepReadPolicy.Decide(Ok(optOut: true));
        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("opted-out", d.SkipReason);
        Assert.Null(d.Guidance);          // 用户显式选择，不劝说
    }

    [Fact]
    public void Decide_CensusZero_SkipsBoth()
    {
        var d = DeepReadPolicy.Decide(Ok(tch: 0));
        Assert.Equal("census-zero", d.SkipReason);
        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
    }

    [Fact]
    public void Decide_RuntimeNotAcad_SkipsWithEnvGuidance()
    {
        var d = DeepReadPolicy.Decide(Ok(runtimeIsAcad: false));
        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("runtime-not-acad", d.SkipReason);
        Assert.Contains("CADAGENT_RUNTIME=acad", d.Guidance);
    }

    [Fact]
    public void Decide_ForeignInstance_SkipsAndForbidsKill()
    {
        var d = DeepReadPolicy.Decide(Ok(foreign: true));
        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("foreign-instance", d.SkipReason);
        Assert.Contains("关闭", d.Guidance);
        Assert.DoesNotContain("taskkill", d.Guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decide_FontMissing_SkipsBothWithHumanChoiceGuidance()
    {
        var d = DeepReadPolicy.Decide(Ok(fonts: false, fontHint: "缺 tarch_elec.shx"));
        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("font-missing", d.SkipReason);
        Assert.Contains("tarch_elec.shx", d.Guidance);
        Assert.Contains("由人工决定", d.Guidance);
    }

    [Fact]
    public void Decide_BridgeUnavailable_PartialDegradeNativeOnly()
    {
        var d = DeepReadPolicy.Decide(Ok(bridge: false, bridgeProblem: "TRUSTEDPATHS 未包含桥目录"));
        Assert.True(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("bridge-unavailable", d.SkipReason);
        Assert.Contains("TRUSTEDPATHS", d.Guidance);
        Assert.Contains("CADAGENT_BRIDGE_DLL", d.Guidance);
    }

    [Fact]
    public void Decide_Precedence_OptOutBeatsEverything()
    {
        var d = DeepReadPolicy.Decide(Ok(optOut: true, runtimeIsAcad: false, bridge: false, tch: 0));
        Assert.Equal("opted-out", d.SkipReason);
    }

    [Fact]
    public void Decide_Precedence_CensusZeroBeforeRuntime()
    {
        Assert.Equal("census-zero", DeepReadPolicy.Decide(Ok(tch: 0, runtimeIsAcad: false)).SkipReason);
    }

    [Fact]
    public void Decide_Precedence_RuntimeBeforeForeignInstance()
    {
        Assert.Equal("runtime-not-acad",
            DeepReadPolicy.Decide(Ok(runtimeIsAcad: false, foreign: true)).SkipReason);
    }

    [Fact]
    public void Decide_Precedence_ForeignInstanceBeforeFont()
    {
        Assert.Equal("foreign-instance",
            DeepReadPolicy.Decide(Ok(foreign: true, fonts: false)).SkipReason);
    }

    [Fact]
    public void Decide_Precedence_FontBeforeBridge()
    {
        Assert.Equal("font-missing",
            DeepReadPolicy.Decide(Ok(fonts: false, bridge: false)).SkipReason);
    }

    /// <summary>
    /// T9 复审 I-2：深读前置不再「有 acad 进程即降级」，而是按**归属**分流——
    /// 停手时必须把归属明细原文带进 Guidance（不得只给一句「有实例」）。
    /// </summary>
    [Fact]
    public void Decide_ForeignInstance_CarriesOwnershipDetailIntoGuidance()
    {
        var inputs = new DeepReadInputs(
            RuntimeIsAcad: true, BridgeAvailable: true, BridgeProblem: null,
            FontPreflightOk: true, MissingFontHint: null,
            ForeignInstanceRunning: true, TchClassCount: 3257, UserOptedOut: false,
            ForeignInstanceDetail: "检测到用户 AutoCAD 会话在场（PID=555）：本工具**不代为关闭**用户会话，也不静默跳过。");

        var d = DeepReadPolicy.Decide(inputs);

        Assert.False(d.RunNative);
        Assert.False(d.RunExplode);
        Assert.Equal("foreign-instance", d.SkipReason);
        Assert.Contains("不代为关闭", d.Guidance);
        Assert.Contains("PID=555", d.Guidance);
        // 既有判据仍成立：提示里必须有「关闭」，且绝不许出现 taskkill。
        Assert.Contains("关闭", d.Guidance);
        Assert.DoesNotContain("taskkill", d.Guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decide_ForeignInstance_WithoutDetail_KeepsLegacyGuidance()
    {
        var d = DeepReadPolicy.Decide(Ok(foreign: true));

        Assert.Equal("foreign-instance", d.SkipReason);
        Assert.Contains("关闭", d.Guidance);
        Assert.DoesNotContain("taskkill", d.Guidance, StringComparison.OrdinalIgnoreCase);
    }
}
