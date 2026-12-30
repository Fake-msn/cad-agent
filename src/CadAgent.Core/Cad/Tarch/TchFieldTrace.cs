// 天正 TCH_DIMENSION2 字段位位置 trace（主数据流内的 bit 偏移，供等长位级改写定位）。
// 依据：docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md §4.2 / §5。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 字段在主数据流中的位位置：<paramref name="BitStart"/> 指向选择子首位（BitDouble）
/// 或数值首位（RawDouble）；<paramref name="BitLength"/> 为 BitDouble 66（2 位选择子 + 64 位）
/// 或 RawDouble 64；<paramref name="Selector"/> 取实际选择子（RawDouble 为 0）。
/// <paramref name="Index"/>：segment 用段序号、point.* 用 flags&amp;2 点表项序号，其余为 0。
/// </summary>
public sealed record TchFieldSpan(string Field, int Index, long BitStart, int BitLength, byte Selector);

/// <summary>字段位位置追踪入口：对已解码载荷重走解码器（读取顺序单一来源），收集字段 span。</summary>
public static class TchFieldTrace
{
    /// <summary>BitDouble 字段 span 的固定位长：2 位选择子 + 64 位原始 double。</summary>
    internal const int BitDoubleSpanBits = 66;

    /// <summary>点表坐标（RawDouble）span 的固定位长。</summary>
    internal const int RawDoubleSpanBits = 64;

    /// <summary>
    /// 与 <see cref="TchBitReader.ReadBitDouble"/> 逐位等价的位读，并带出选择子供 span 记录：
    /// 选择子 0 → 原始 double（越界 → null）；1 → 1.0；2 → 0.0；
    /// 未定义选择子 3 → 0.0（仅消耗 2 位，同旧 ReadBitDouble 的 default 分支）。
    /// 两路解码器共用，避免选择子 3 的旧语义分叉。
    /// </summary>
    internal static (double Value, byte Selector)? ReadLegacyBitDouble(TchBitReader r)
    {
        long start = r.Position;
        ulong? selector = r.ReadBits(2);
        if (selector is null)
        {
            return null; // 选择子越界：不推进（同旧 ReadBitDouble）
        }
        r.Position = start;
        var read = r.ReadBitDoubleStrict();
        if (read is not null)
        {
            return read;
        }
        // ReadBitDoubleStrict 对选择子 3 返回 null；旧 ReadBitDouble 的 default 分支返回 0.0。
        // 选择子 0 但原始 double 越界仍为 null（部分推进与原 ReadRawDouble 一致）。
        return selector.Value == 3 ? (0.0, (byte)3) : null;
    }

    /// <summary>AC1027 加密路：仅主数据流明文字段（origin 三点 + flags&amp;2 点表）有 span。</summary>
    public static IReadOnlyList<TchFieldSpan> FromEnc(
        TchEncDim2Result r, byte[] main, IReadOnlyList<string> textStrings)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(textStrings);
        var spans = new List<TchFieldSpan>();
        if (TchEncDim2Decoder.Decode(main, textStrings, spans) is null)
        {
            return Array.Empty<TchFieldSpan>(); // fail-closed：结构不符即无 trace
        }
        return spans;
    }

    /// <summary>AC1018 V5 明文路：origin 三点 + dir/off + 段长表 + flags&amp;2 点表。</summary>
    public static IReadOnlyList<TchFieldSpan> FromV5(TchDim2V5Result r, byte[] main)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(main);
        var spans = new List<TchFieldSpan>();
        if (TchDim2V5Decoder.Decode(main, spans) is null)
        {
            return Array.Empty<TchFieldSpan>(); // fail-closed：结构不符即无 trace
        }
        return spans;
    }
}
