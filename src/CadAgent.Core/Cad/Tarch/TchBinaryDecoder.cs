// 天正二进制负载解码（TchBinaryDecoder）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：解出 TCH_* 原始负载中与几何无关的稳定部分（decode_binary_payload），含两代
// 判别：尾部 UTF-16 流退化检测（全空伪流）、AC1018 内联字节扫描的 TDBXDATAMAP/属性名
// 证据门、内联代严格三元组扫描与「长串否决三元组、短噪声让位」的重叠规则、scan_end 路由。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>解码后的二进制负载（对应 Rust TchBinaryPayload）。</summary>
/// <param name="Stream">字符串流（内联代时为字节扫描合成的条目流）。</param>
/// <param name="Properties">稀疏属性表；数值描述符键保留 null。</param>
/// <param name="TextItems">正文条目。</param>
/// <param name="PointTriples">位置三元组。</param>
/// <param name="InlineGeneration">条目来自内联单字节扫描（前 2007 代）而非尾部流。</param>
/// <param name="TrailingStreamGeneration">负载带真实 2007+ 尾部字符串流（非退化且含 TDBXDATAMAP 标记）。</param>
public sealed record TchBinaryPayload(
    TchStringStream? Stream,
    IReadOnlyDictionary<string, string?> Properties,
    IReadOnlyList<string> TextItems,
    IReadOnlyList<TchPointTriple> PointTriples,
    bool InlineGeneration,
    bool TrailingStreamGeneration);

/// <summary>天正二进制负载解码（对应 Rust decode_binary_payload）。</summary>
public static class TchBinaryDecoder
{
    /// <summary>
    /// 解码原始天正对象负载的稳定部分（对应 Rust decode_binary_payload）。
    /// 2007 前容器（AC1018 及更早）把同一对象模型的单字节字符串内联写在位流里、无尾部
    /// UTF-16 流，故字节扫描仅作回退：2007+ 负载保留其已验证的流。前 2007 负载里的伪流
    /// 是恰好满足哨兵/尺寸形状的坐标位，其条目全为空串；真实 2007+ 流即使不过属性/正文
    /// 过滤也至少带一条非空条目——分界是空与非空，不是词表。
    /// </summary>
    public static TchBinaryPayload DecodeBinaryPayload(byte[] data)
    {
        TchStringStream? stream = TchStringStreamReader.ReadStringStream(data);
        bool streamIsDegenerate = stream is null
            || stream.Entries.All(e => e.Text.Trim().Length == 0);
        // 在尾部流自身上评估，早于字节扫描可能以内联条目替换它。
        bool trailingStreamGeneration = !streamIsDegenerate
            && stream!.Entries.Any(e => e.Text.Trim().StartsWith("TDBXDATAMAP", StringComparison.Ordinal));
        bool inlineGeneration = false;
        if (streamIsDegenerate)
        {
            List<TchStringEntry> entries = TchInlineScan.ScanByteStrings(data);
            // 结构证据门：扫描只有找回对象模型自身词表——datamap 标记或大写蛇形属性名——
            // 才能替前 2007 负载发声；无流 2007+ 负载里的随机二进制读数几乎从不产出这些，
            // 回退因此不会发明从未存在的标注。
            bool hasEvidence = entries.Any(e =>
            {
                string t = e.Text.Trim();
                return t.StartsWith("TDBXDATAMAP", StringComparison.Ordinal) || TchTextCodec.IsPropertyName(t);
            });
            if (hasEvidence)
            {
                stream = new TchStringStream(
                    entries.Count > 0 ? entries[0].StartBit : 0,
                    entries.Count > 0 ? entries[^1].EndBit : 0,
                    entries);
                inlineGeneration = true;
            }
        }
        IReadOnlyDictionary<string, string?> properties = stream is null
            ? new SortedDictionary<string, string?>(StringComparer.Ordinal)
            : TchTextCodec.ParseProperties(stream.Entries);
        List<string> textItems = stream is null
            ? new List<string>()
            : TchTextCodec.TextItems(stream.Entries);
        long scanEnd = inlineGeneration
            // 内联单字节布局：字符串与几何场交错，最早字符串命中不是几何边界。
            ? (long)data.Length * 8L
            // 2007+ 尾部流布局：流起点圈定几何区。
            : (stream is null ? (long)data.Length * 8L : stream.StartBit);
        List<TchPointTriple> pointTriples = inlineGeneration
            ? TchPointScan.ScanPointTriplesStrictBefore(data, scanEnd)
            : TchPointScan.ScanPointTriplesBefore(data, scanEnd);
        if (inlineGeneration && stream is not null)
        {
            // 内联布局把字符串与几何交错：错一位扫出的字符串字节会产出带巨大/垃圾坐标的
            // 工件三元组。真实位场从不与字符串位窗相交——但坐标位容易读成短噪声串（合法
            // 三元组自己的字节能拼出两个 GBK 字符），丢三元组会杀掉实体的唯一位置。长串
            // 本质上不是噪声，故只有它们否决三元组；短串输掉平手，因为压缩三元组形状是
            // 更严格的证据。
            var vetoSpans = stream.Entries
                .Select(e => (Start: e.StartBit, End: e.EndBit))
                .Where(s => (s.End - s.Start) >= TchInlineScan.MinVetoStringSpanBits)
                .ToList();
            pointTriples.RemoveAll(t => vetoSpans.Any(s => t.StartBit < s.End && s.Start < t.EndBit));
        }
        return new TchBinaryPayload(stream, properties, textItems, pointTriples,
            inlineGeneration, trailingStreamGeneration);
    }
}
