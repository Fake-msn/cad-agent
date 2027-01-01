namespace CadAgent.Core.Cad;

/// <summary>
/// <b>T10（2027-01-01）：受授权的真机通道授权闸。</b>
/// <para>
/// 口径：只有显式设 <c>CADAGENT_LIVE_LANE=1</c> 时才允许**任何**真机用例执行，且
/// <c>AcadProbe</c> 的**自拉起**也受同一道闸约束（门禁不得自行拉起 AutoCAD/ZWCAD）。
/// 未设或非 <c>1</c> → 所有真机用例落**显式「未取证」Skip**（<see cref="NotTakenMarker"/>），
/// **绝不写成通过、绝不静默**。
/// </para>
/// <para>
/// <b>fail-closed</b>：判定缝抛异常 / 读不到环境变量 → 一律当作**未授权**。
/// 本类**只读环境变量**：不启动、不附着、不关闭、不杀死任何进程。
/// </para>
/// <para>
/// 判定缝 <see cref="Authorized"/> 仅供单元测试注入（生产恒走 <see cref="DefaultAuthorized"/>）；
/// 它是 <c>internal</c>，产品/外部代码只能读 <see cref="IsAuthorized"/>，不能改。
/// </para>
/// </summary>
public static class LiveLaneGate
{
    /// <summary>真机通道授权闸环境变量名。</summary>
    public const string Variable = "CADAGENT_LIVE_LANE";

    /// <summary>
    /// 未授权时所有真机用例与探针自拉起必须落到的**统一「未取证」文案**
    /// （沿用 <c>TchLiveS1DeliveryEvidence.NotTakenMarker</c> 的「取证结论：未取证」语义）。
    /// </summary>
    public const string NotTakenMarker =
        "取证结论：未取证（真机通道未授权：未设 CADAGENT_LIVE_LANE=1；" +
        "本轮未启动 / 未附着 / 未关闭 / 未杀死任何 CAD 进程）";

    /// <summary>授权判定缝（测试注入；生产恒为 <see cref="DefaultAuthorized"/>）。</summary>
    internal static Func<bool> Authorized = DefaultAuthorized;

    /// <summary>生产默认：仅当 <c>CADAGENT_LIVE_LANE</c> 去空白后**逐字等于</b> <c>1</c> 时为真。</summary>
    private static bool DefaultAuthorized() =>
        string.Equals(Environment.GetEnvironmentVariable(Variable)?.Trim(), "1", StringComparison.Ordinal);

    /// <summary>默认授权判定的**只读取用**（测试据此钉住「仅 1 生效 / 其余一律未授权」）。</summary>
    internal static Func<bool> DefaultAuthorizedForTest() => DefaultAuthorized;

    /// <summary>
    /// 真机通道是否已授权。<b>fail-closed</b>：缝抛异常一律 false。
    /// </summary>
    public static bool IsAuthorized
    {
        get
        {
            try { return Authorized(); }
            catch { return false; }   // 判定不可用 → 保守当作未授权（绝不因此放行真机）
        }
    }

    /// <summary>未授权时的统一 Skip 原因（与 <see cref="NotTakenMarker"/> 逐字一致）。</summary>
    public static string NotTakenReason => NotTakenMarker;
}
