// 天正 TCH 写回门禁③（真机验证门）判定类型（纯数据，零 I/O）。
// 依据：docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md §6.1 ③ / §6.3 / §9。
// 类型放 Core：Adapters.Acad 的 TchLiveVerifier 产出它，Data 的 TchWritebackService 消费它
// （Data 不引用 Adapters.Acad，故共享类型必须在两者都可达的 Core）。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 门禁③（真机验证门）判定：<para/>
/// <paramref name="Verified"/> = 真机打开**无修复框**且天正对象/实体计数守恒；<br/>
/// <paramref name="Blocked"/> = 阻断交付（真机不可用、检出修复框、计数不符、打开超时等）；<br/>
/// <paramref name="Notes"/> = 判定依据明细（失败原因 / 观察项，服务侧拼进 Reason）；<br/>
/// <paramref name="EntityCount"/> = 真机报出的模型空间实体数（未验证时为 null）。
/// 门禁不降级：**任何**不确定情形一律 <c>Verified=false, Blocked=true</c>，绝不记为通过。
/// </summary>
public sealed record TchLiveVerdict(bool Verified, bool Blocked, IReadOnlyList<string> Notes, int? EntityCount)
{
    /// <summary>通过：真机打开无修复框且计数守恒。仅 <see cref="TchLiveVerifier"/> 在证据齐备时构造。</summary>
    public static TchLiveVerdict Passed(int entityCount, IReadOnlyList<string>? notes = null)
        => new(true, false, notes ?? Array.Empty<string>(), entityCount);

    /// <summary>未验证即阻断：真机不可用/未就绪/无法建立基线（门禁不降级）。</summary>
    public static TchLiveVerdict Unverified(string note)
        => new(false, true, new[] { note }, null);

    /// <summary>已验证但判定失败（检出修复框 / 计数不符 / 打开超时）→ 阻断。</summary>
    public static TchLiveVerdict Failed(IReadOnlyList<string> notes, int? entityCount = null)
        => new(false, true, notes ?? Array.Empty<string>(), entityCount);
}
