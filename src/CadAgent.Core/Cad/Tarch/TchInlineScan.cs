// 天正内联字节串扫描（TchInlineScan）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：AC1018（2007 前容器）内联代把字符串写成「BitShort 字符数 + 每字符 1 字节」，
// 内联在对象位流而非尾部字符串流。本文件在每个位起点扫描候选（scan_byte_string_hits），
// 以「更长者胜」占用位集消解重叠（真实条目互不重叠、内核多短误读），再经
// TchTextCodec.DecodeByteString 解码成与 2007+ 尾部流同形的条目（scan_byte_strings）。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>AC1018 内联单字节代位流字符串扫描（对应 Rust scan_byte_string_hits/scan_byte_strings）。</summary>
public static class TchInlineScan
{
    /// <summary>
    /// 内联串长度上限（含结尾 null；对象模型最长合法值为 GUID 串 38 字符）。
    /// 对应 Rust MAX_INLINE_STRING_LEN。
    /// </summary>
    public const int MaxInlineStringLen = 64;

    /// <summary>
    /// 可否决坐标三元组的最小串位跨度（bit）。对应 Rust MIN_VETO_STRING_SPAN_BITS
    /// （本移植批次仅暴露常量；坐标扫描由后续任务消费）。
    /// </summary>
    public const int MinVetoStringSpanBits = 5 * 8;

    /// <summary>扫描到的一条内联字节串候选（解码前）。</summary>
    private sealed record ByteStringHit(long StartBit, long EndBit, byte[] Bytes);

    /// <summary>
    /// 扫描并解码内联字节串（对应 Rust scan_byte_strings）：按位序返回条目，
    /// 形状与 2007+ 尾部流条目一致，供共享的属性/正文消费者复用。
    /// </summary>
    public static List<TchStringEntry> ScanByteStrings(byte[] data)
    {
        var entries = new List<TchStringEntry>();
        foreach (ByteStringHit hit in ScanByteStringHits(data))
        {
            string? text = TchTextCodec.DecodeByteString(hit.Bytes);
            if (text is null)
            {
                continue;
            }
            entries.Add(new TchStringEntry(hit.StartBit, hit.EndBit, text));
        }
        return entries;
    }

    /// <summary>
    /// 全位起点扫描候选并消解重叠（对应 Rust scan_byte_string_hits）。
    /// 长度前缀按 peek_bits 语义读取：选择子 00 后接 16 位 MSB-first 字段（非 read_u16_le
    /// 小端短——此处逐位对齐 Rust 扫描闭包的既有行为）。
    /// </summary>
    private static List<ByteStringHit> ScanByteStringHits(byte[] data)
    {
        long totalBits = (long)data.Length * 8L;
        var hits = new List<ByteStringHit>();
        for (long start = 0; start < Math.Max(totalBits - 20, 0); start++)
        {
            long pos = start;
            ulong? sel = PeekBits(data, pos, 2);
            if (sel is null)
            {
                continue;
            }
            pos += 2;
            long len;
            switch (sel.Value)
            {
                case 0:
                    {
                        ulong? v = PeekBits(data, pos, 16);
                        if (v is null)
                        {
                            continue;
                        }
                        pos += 16;
                        len = (long)v.Value;
                        break;
                    }
                case 1:
                    {
                        ulong? v = PeekBits(data, pos, 8);
                        if (v is null)
                        {
                            continue;
                        }
                        pos += 8;
                        len = (long)v.Value;
                        break;
                    }
                case 2:
                    len = 0;
                    break;
                default:
                    len = 256;
                    break;
            }
            if (len < 1 || len > MaxInlineStringLen)
            {
                continue;
            }
            if (pos + len * 8 > totalBits)
            {
                continue;
            }
            var bytes = new byte[len];
            bool ok = true;
            for (int i = 0; i < bytes.Length; i++)
            {
                ulong? b = PeekBits(data, pos, 8);
                if (b is null)
                {
                    ok = false;
                    break;
                }
                bytes[i] = (byte)b.Value;
                pos += 8;
            }
            if (!ok)
            {
                continue;
            }
            byte[] core = TchTextCodec.TrimZeroBytes(bytes);
            if (core.Length < 2)
            {
                continue;
            }
            int printable = 0;
            int high = 0;
            foreach (byte b in core)
            {
                if (b is >= 32 and < 127)
                {
                    printable++;
                }
                else if (b >= 0x80)
                {
                    high++;
                }
            }
            if (printable + high != core.Length || (printable == 0 && high < 2))
            {
                continue;
            }
            hits.Add(new ByteStringHit(start, pos, bytes));
        }

        // 重叠消解：位流里真实条目内部充满短误读，而真实条目彼此从不重叠——
        // 按位长降序（稳定序）接受互不重叠者。占用以流位索引的扁平位集追踪，
        // 代价 O(流位数 + 已接受总长)，与误读数量无关。
        List<ByteStringHit> ordered = hits.OrderByDescending(h => h.EndBit - h.StartBit).ToList();
        var occupancy = new ulong[(int)(Math.Max(totalBits, 0) / 64) + 1];
        var accepted = new List<ByteStringHit>();
        foreach (ByteStringHit hit in ordered)
        {
            bool overlaps = false;
            for (long bit = hit.StartBit; bit < hit.EndBit; bit++)
            {
                if ((occupancy[bit / 64] & (1UL << (int)(bit % 64))) != 0)
                {
                    overlaps = true;
                    break;
                }
            }
            if (overlaps)
            {
                continue;
            }
            for (long bit = hit.StartBit; bit < hit.EndBit; bit++)
            {
                occupancy[bit / 64] |= 1UL << (int)(bit % 64);
            }
            accepted.Add(hit);
        }
        accepted.Sort((x, y) => x.StartBit.CompareTo(y.StartBit));
        return accepted;
    }

    /// <summary>Rust peek_bits：从 pos 起读 count 位（MSB-first），越界返回 null 且不推进。</summary>
    private static ulong? PeekBits(byte[] data, long pos, int count)
    {
        return new TchBitReader(data, pos).ReadBits(count);
    }
}
