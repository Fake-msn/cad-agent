namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 门禁③（真机验证门）在一次写回中的实际状态：让调用方无法把「没跑门③」误当成「门③通过」。
/// </summary>
public enum TchLiveGateState
{
    /// <summary>未注入门禁③（库级调用）：未做任何真机验证，不得用于交付。</summary>
    NotInjected,

    /// <summary>门禁③ 已验证通过。</summary>
    Verified,

    /// <summary>门禁③ 判定不放行（含未注入交付调用、真机不可用、修复框、计数不符、超时、异常）。</summary>
    Rejected,
}
