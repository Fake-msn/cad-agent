namespace CadAgent.Data.Semantic;

/// <summary>深读前置事实（由 CLI 采集后传入；本类型不做任何 IO）。</summary>
public sealed record DeepReadInputs(
    bool RuntimeIsAcad, bool BridgeAvailable, string? BridgeProblem,
    bool FontPreflightOk, string? MissingFontHint,
    bool ForeignInstanceRunning, int TchClassCount, bool UserOptedOut);

/// <summary>
/// 深读判定。SkipReason 描述“被降级的那部分”：部分降级（bridge-unavailable）时 RunNative 仍为 true。
/// Guidance 是给操作者的一次性明文指引（误拒可排障），不做劝说式文案。
/// </summary>
public sealed record DeepReadDecision(bool RunNative, bool RunExplode, string? SkipReason, string? Guidance);

/// <summary>
/// 纯函数判定是否深读（切片#2 spec §7/§11）。优先序固定：
/// opted-out → census-zero → runtime-not-acad → foreign-instance → font-missing → bridge-unavailable。
/// 前置检查失败一律**不启动 COM**（避免孤儿厂商实例，沿用切片B 的桥预检前置口径）。
/// </summary>
public static class DeepReadPolicy
{
    /// <summary>SkipReason 取值集合：CLI 审计与 stdout 逐字使用，改动即破坏下游契约。</summary>
    public static class SkipReasons
    {
        public const string OptedOut = "opted-out";
        public const string CensusZero = "census-zero";
        public const string RuntimeNotAcad = "runtime-not-acad";
        public const string ForeignInstance = "foreign-instance";
        public const string FontMissing = "font-missing";
        public const string BridgeUnavailable = "bridge-unavailable";
    }

    public static DeepReadDecision Decide(DeepReadInputs i)
    {
        if (i.UserOptedOut)
            return new DeepReadDecision(false, false, SkipReasons.OptedOut, null);

        if (i.TchClassCount <= 0)
            return new DeepReadDecision(false, false, SkipReasons.CensusZero,
                "图纸无天正自定义类（census=0），无需深读");

        if (!i.RuntimeIsAcad)
            return new DeepReadDecision(false, false, SkipReasons.RuntimeNotAcad,
                "深读需 AutoCAD 运行时：设置 CADAGENT_RUNTIME=acad 后重扫（中望运行时不支持 TDb 读参）");

        if (i.ForeignInstanceRunning)
            return new DeepReadDecision(false, false, SkipReasons.ForeignInstance,
                "检测到非本次启动的 CAD 实例：请先关闭该实例再重扫（不会代为结束他方会话）");

        if (!i.FontPreflightOk)
            return new DeepReadDecision(false, false, SkipReasons.FontMissing,
                $"缺失字体将弹出模态框并阻塞自动化：{i.MissingFontHint}。" +
                "由人工决定“忽略缺失 SHX”或指定替换字体后重扫（不代点）");

        if (!i.BridgeAvailable)
            return new DeepReadDecision(true, false, SkipReasons.BridgeUnavailable,
                $"深度读不可用（{i.BridgeProblem}）：仅执行 COM 读参。" +
                "如需中心线/炸开证据，请把桥目录加入 TRUSTEDPATHS，或用 CADAGENT_BRIDGE_DLL 指定桥 DLL 绝对路径");

        return new DeepReadDecision(true, true, null, null);
    }
}
