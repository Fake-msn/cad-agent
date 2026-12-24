// 天正尾部字符串流（TchStringStream）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：天正 2007+ 对象在记录尾部携带 UTF-16LE 字符串流，以「流存在标志位 +
// 模 2^15 的流位长哨兵 + 精确填充校验」定位（自句柄段/负载尾回扫 4096bit），
// 本文件提供流的定位（find_string_stream）与条目解码（read_string_stream）。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>流内一条 UTF-16LE 字符串记录（位区间 [StartBit, EndBit) + 解码文本）。</summary>
public sealed record TchStringEntry(long StartBit, long EndBit, string Text);

/// <summary>对象尾部字符串流：位区间与按序条目。</summary>
public sealed record TchStringStream(long StartBit, long EndBit, IReadOnlyList<TchStringEntry> Entries);

/// <summary>天正尾部字符串流的定位与解码（对应 Rust find_string_stream / read_string_stream）。</summary>
public static class TchStringStreamReader
{
    /// <summary>
    /// 定位字符串流的 [start, end) 位区间：自句柄段（或负载尾）向前回扫最多 4096bit，
    /// 找「流存在标志位 + 流位长哨兵」，再用 fills_stream 验证字符串恰好吃满候选区间。
    /// </summary>
    public static (long Start, long End)? FindStringStream(byte[] data, long handleOffset)
    {
        long bits = (long)data.Length * 8L;
        if (handleOffset <= 0)
        {
            return null;
        }
        long endbit = Math.Min(handleOffset, bits - 1);
        while (endbit > handleOffset - 4096 && endbit > 32)
        {
            var probe = new TchBitReader(data, endbit);
            if (probe.ReadBit() == true)
            {
                long sizeAt = endbit - 16;
                if (sizeAt >= 0)
                {
                    ushort? rawSize = new TchBitReader(data, sizeAt).ReadU16Le();
                    if (rawSize is null)
                    {
                        endbit -= 1;
                        continue;
                    }
                    long size = rawSize.Value;
                    if ((size & 0x8000) != 0)
                    {
                        long hi = sizeAt - 16;
                        if (hi < 0)
                        {
                            endbit -= 1;
                            continue;
                        }
                        ushort? hiSize = new TchBitReader(data, hi).ReadU16Le();
                        if (hiSize is null)
                        {
                            endbit -= 1;
                            continue;
                        }
                        size = (size & 0x7fff) | ((long)hiSize.Value << 15);
                        sizeAt = hi;
                    }
                    long start = sizeAt - size;
                    if (start >= 0 && start < sizeAt && FillsStream(data, start, sizeAt))
                    {
                        return (start, sizeAt);
                    }
                }
            }
            endbit -= 1;
        }
        return null;
    }

    /// <summary>
    /// 定位并解码字符串流；找不到流或条目读取越界 → null（Rust read_string_stream）。
    /// </summary>
    public static TchStringStream? ReadStringStream(byte[] data)
    {
        (long Start, long End)? found = FindStringStream(data, (long)data.Length * 8L);
        if (found is null)
        {
            return null;
        }
        long start = found.Value.Start;
        long end = found.Value.End;
        var entries = new List<TchStringEntry>();
        var reader = new TchBitReader(data, start);
        while (reader.Position < end)
        {
            long entryStart = reader.Position;
            string? text = reader.ReadUtf16String();
            if (text is null)
            {
                return null;
            }
            entries.Add(new TchStringEntry(entryStart, reader.Position, text));
        }
        return new TchStringStream(start, end, entries);
    }

    /// <summary>
    /// 验证 [start, end) 位区间恰被 BitShort 长度前缀的 UTF-16 字符串段吃满
    /// （Rust fills_stream：段长限 0..=2048 且整段精确匹配）。
    /// </summary>
    private static bool FillsStream(byte[] data, long start, long end)
    {
        var reader = new TchBitReader(data, start);
        while (reader.Position < end)
        {
            long? len = reader.ReadBitShort();
            if (len is null)
            {
                return false;
            }
            if (len.Value < 0 || len.Value > 2048)
            {
                return false;
            }
            long next = reader.Position + len.Value * 16;
            if (next > end)
            {
                return false;
            }
            reader = new TchBitReader(data, next);
        }
        return reader.Position == end;
    }
}
