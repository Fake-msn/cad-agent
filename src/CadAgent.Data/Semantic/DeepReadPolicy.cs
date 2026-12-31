namespace CadAgent.Data.Semantic;

/// <summary>深读前置事实（由 CLI 采集后传入；本类型不做任何 IO）。</summary>
/// <param name="ForeignInstanceRunning">
/// true＝**必须停手**的 CAD 实例在场。T9 复审 I-2：不再由「有 acad 进程名」决定，
/// 而是由归属判定决定（<c>Own</c> 已按授权清除 → false；<c>Unknown</c> 轮询超时 / <c>UserSession</c> → true）。
/// </param>
/// <param name="ForeignInstanceDetail">
/// 停手时的**归属明细原文**（T9 复审 I-2：不得只给一句「有实例」，必须如实说明是哪一类归属、
/// 为何不代为关闭/清除）。为 null 时沿用旧指引。
/// </param>
public sealed record DeepReadInputs(
    bool RuntimeIsAcad, bool BridgeAvailable, string? BridgeProblem,
    bool FontPreflightOk, string? MissingFontHint,
    bool ForeignInstanceRunning, int TchClassCount, bool UserOptedOut,
    string? ForeignInstanceDetail = null,
    // T9 复审第二轮 N-7：归属探测的**副作用可观测性**（既有位置构造全部仍可编译）。
    // ForeignInstanceRunning 只是一个布尔，掩盖了「纯只读探测」与「经守卫清除本工具残留」两种语义。
    bool ForeignGuardInvoked = false,
    int ForeignInstancesCleared = 0);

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
                (string.IsNullOrWhiteSpace(i.ForeignInstanceDetail)
                    ? "检测到非本次启动的 CAD 实例：请先关闭该实例再重扫"
                    : i.ForeignInstanceDetail!.TrimEnd('。') + "；请先自行关闭该实例再重扫") +
                "（不会代为结束他方会话）");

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
