// 天正 TCH 等长位级补丁器（纯函数，零 I/O）。
// 依据：docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md §4.2 / §5。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 等长位级改写：给定主数据流、字段位位置 span 与编辑列表，返回改好的<b>新数组</b>（不就地改入参）。
/// 只改原始 double 字段（选择子 0 的 BitDouble 与 RawDouble），不动流长度与位布局；
/// 任何不可改情形（空参、未知字段/索引、压缩选择子、位长口径不符、越界、非有限值）返回 null，
/// 且不部分应用任一编辑。
/// </summary>
public static class TchPayloadPatcher
{
    /// <summary>
    /// 对 <paramref name="main"/> 应用 <paramref name="edits"/>；<paramref name="edits"/> 为空时返回入参副本。
    /// 重复编辑同一 (Field, Index) 时后者覆盖前者。
    /// </summary>
    public static byte[]? Apply(byte[] main, IReadOnlyList<TchFieldSpan> spans, IReadOnlyList<TchFieldEdit> edits)
    {
        if (main is null || spans is null || edits is null)
        {
            return null;
        }
        if (edits.Count == 0)
        {
            return (byte[])main.Clone();
        }
        var buf = (byte[])main.Clone();
        long totalBits = (long)buf.Length * 8L;
        foreach (var e in edits)
        {
            if (e is null || !double.IsFinite(e.Value))
            {
                return null; // 非有限值拒绝
            }
            var span = spans.FirstOrDefault(s => s is not null && s.Field == e.Field && s.Index == e.Index);
            if (span is null)
            {
                return null; // 未知字段/索引 → 拒绝
            }
            if (span.Selector != 0)
            {
                return null; // 压缩编码（选择子 1/2）或未定义选择子（3）不可等长改写
            }
            bool isBitDouble = span.BitLength == TchFieldTrace.BitDoubleSpanBits;
            if (!isBitDouble && span.BitLength != TchFieldTrace.RawDoubleSpanBits)
            {
                return null; // 非 BitDouble(66)/RawDouble(64) 口径 → 拒绝（绝不猜）
            }
            // BitDouble 跳过 2 位选择子取数值首位；RawDouble 无选择子。
            long bitPos = span.BitStart + (isBitDouble ? 2 : 0);
            if (bitPos < 0 || bitPos > totalBits - 64L)
            {
                return null; // 越界拒绝（用减法判上界，避免 bitPos + 64 溢出）
            }
            long bits = BitConverter.DoubleToInt64Bits(e.Value);
            for (int i = 0; i < 8; i++)
            {
                // 低字节在前，与 TchBitReader.ReadRawDouble 的 bits |= (long)b << (8*i) 一致。
                WriteByteAtBit(buf, bitPos + 8L * i, (byte)((bits >> (8 * i)) & 0xff));
            }
        }
        return buf;
    }

    /// <summary>把 8 位字节 <paramref name="value"/> 的 MSB-first 位串写到 <paramref name="bitPos"/> 起的 8 个位。</summary>
    private static void WriteByteAtBit(byte[] buf, long bitPos, byte value)
    {
        for (int i = 0; i < 8; i++)
        {
            long p = bitPos + i;
            int mask = 0x80 >> (int)(p & 7);
            int bi = (int)(p >> 3);
            bool on = ((value >> (7 - i)) & 1) != 0; // MSB-first，与 TchBitReader 一致
            if (on)
            {
                buf[bi] |= (byte)mask;
            }
            else
            {
                buf[bi] &= (byte)~mask;
            }
        }
    }
}
