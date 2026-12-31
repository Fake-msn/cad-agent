// 天正 TCH 内核参数表（写回布局基线，显式配置，不把偏移硬编码进写回器）。
// 依据：docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md §4.3（D4）+ SDD Ruling R-G0-f
//       （只登记已从二进制核实的项；未核实项不写默认值，未登记内核一律 fail-closed）。
// 证据：outputs/tch-writeback-acceptance/kernel-diff/report.md
//       （sys21x64 sha256 a0159df7… 与 sys22x64 sha256 0983e339… 写侧三路径逐项对照：无差异）。

using System.Diagnostics.CodeAnalysis;

namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 单个天正内核（<c>tch_kernal.arx</c>）的写回布局参数（V10 族，sys21x64 / sys22x64）。
/// 只登记已核实项；未登记的内核标识（未知、大小写或空白不符）<see cref="For"/> 抛
/// <see cref="ArgumentException"/>、<see cref="TryFor"/> 返回 false——不猜、不填默认值。
/// </summary>
/// <param name="KernelId">内核目录标识（如 <c>sys21x64</c> / <c>sys22x64</c>）。</param>
/// <param name="FieldOffsetShift">相对 V5 基线布局的字段偏移整体位移：<c>0x28</c>
/// （V5 origin 0x128 / flags 0x1F0 / 文本表 0x1F8 → V10 origin 0x150 / flags 0x218 / 文本表 0x220）。</param>
/// <param name="TextTableOffset">TDbDimension2 量测文本表（<c>{u16 键, 字符串}</c>）在对象内的偏移：<c>0x220</c>。</param>
/// <param name="OwnVerGate">TDbDimension2 own 层读侧版本闸（排他上界）：<c>ver2 &lt; 3</c>（等于 3）。</param>
/// <param name="Ver18Set">加密路第二版本字节（ver18）的 V10 写入值：<c>0x12</c>（18）；
/// 写侧实际写 <c>TchGeLib::g_nSaveTArchVer &amp; 0xff</c>，T20V10 为 18。</param>
public sealed record TchKernelParams(
    string KernelId, int FieldOffsetShift, int TextTableOffset, int OwnVerGate, int Ver18Set)
{
    /// <summary>
    /// 已核实内核登记表（仅两个 V10 二进制；两者写侧三路径反编译逐项一致，故参数相同）。
    /// 新增内核必须先有二进制证据（观察/推断/未知分开标注）才可登记。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, TchKernelParams> Registry =
        new Dictionary<string, TchKernelParams>(StringComparer.Ordinal)
        {
            ["sys21x64"] = new TchKernelParams("sys21x64",
                FieldOffsetShift: 0x28, TextTableOffset: 0x220, OwnVerGate: 3, Ver18Set: 18),
            ["sys22x64"] = new TchKernelParams("sys22x64",
                FieldOffsetShift: 0x28, TextTableOffset: 0x220, OwnVerGate: 3, Ver18Set: 18),
        };

    /// <summary>
    /// 取已核实内核的参数；未登记（未知 / null / 空 / 空白 / 大小写不符）→ 抛
    /// <see cref="ArgumentException"/>（fail-closed，不做猜测性归一化）。
    /// </summary>
    public static TchKernelParams For(string kernelId)
    {
        if (TryFor(kernelId, out TchKernelParams? parameters))
        {
            return parameters;
        }
        throw new ArgumentException(
            $"未登记的天正内核标识 '{kernelId}'：只接受已核实的 sys21x64 / sys22x64（未核实项不写默认值）。",
            nameof(kernelId));
    }

    /// <summary>
    /// 非抛异常版本：已登记 → true 并给出参数；未登记 / null / 空白 → false 且 <paramref name="parameters"/> 为 null。
    /// </summary>
    public static bool TryFor(string kernelId, [NotNullWhen(true)] out TchKernelParams? parameters)
    {
        if (string.IsNullOrWhiteSpace(kernelId))
        {
            parameters = null;
            return false;
        }
        return Registry.TryGetValue(kernelId, out parameters);
    }
}
