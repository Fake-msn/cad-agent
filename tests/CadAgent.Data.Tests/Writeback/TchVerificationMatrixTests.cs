using System.Globalization;
using System.Security.Cryptography;
using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写回 P1 Task 9：spec §7 验证矩阵 V1~V5（对应 §2.8 五项未定论）落成可复跑测试。
/// 口径：
/// - 本实现的写回是「整段 RawBytes 原样写回」（不重序列化任何字段/句柄流），
///   故 identity 下三流逐字节不变是硬断言；V1~V5 均以该事实为锚，再叠加各自的语义断言；
/// - 依赖标本的用例用 [SkippableFact]（标本缺席 Skip，在场必真断言）；
/// - 合成载荷用例（非零 fieldCnt / 量测文本表 / IsBind 位已置引用为空）零标本依赖，恒跑。
/// 标本经 <see cref="TchVerificationIdentityFixture"/> 每标本只做一次 identity 往返（类夹具缓存在临时目录，Dispose 清理）。
/// </summary>
public class TchVerificationMatrixTests : IClassFixture<TchVerificationIdentityFixture>
{
    private const string Dim2ClassName = "TCH_DIMENSION2";

    private readonly TchVerificationIdentityFixture _identity;
    private readonly ITestOutputHelper _output;

    public TchVerificationMatrixTests(TchVerificationIdentityFixture identity, ITestOutputHelper output)
    {
        this._identity = identity;
        this._output = output;
    }

    // ———————————————————————— 读 / 解码 / 位工具 ————————————————————————

    private static (CadDocument Doc, IReadOnlyList<TchRawPayload> Payloads) ReadAll(string path)
    {
        using var reader = new DwgReader(path);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();
        return (doc, reader.TchPayloads.Items.ToList());
    }

    private static byte[] MainStream(TchRawPayload payload) =>
        payload.ClassBytes is { Length: > 0 } classBytes ? classBytes : payload.RawBytes;

    private static bool IsClass(TchRawPayload payload, string dxfClass) =>
        string.Equals(payload.DxfClassName, dxfClass, StringComparison.OrdinalIgnoreCase);

    private static bool IsNameBearing(TchRawPayload payload) =>
        IsClass(payload, "TCH_TEXT") || IsClass(payload, "TCH_DRAWINGNAME")
        || IsClass(payload, "TCH_MTEXT") || IsClass(payload, "TCH_MULTILEADER");

    /// <summary>名字字段解码值（TCH_TEXT/TCH_DRAWINGNAME/TCH_MTEXT/TCH_MULTILEADER 共用 TchTextGeom 口径）；无解码器或解不出返回 null。</summary>
    private static TchTextGeom? DecodeName(TchRawPayload payload)
    {
        if (IsClass(payload, "TCH_TEXT")) return TchTextDecoder.Decode(payload.ClassBytes ?? payload.RawBytes, payload.TextBytes);
        if (IsClass(payload, "TCH_DRAWINGNAME")) return TchDrawingNameDecoder.Decode(payload.ClassBytes ?? payload.RawBytes, payload.TextBytes);
        if (IsClass(payload, "TCH_MTEXT")) return TchMTextDecoder.Decode(payload.ClassBytes ?? payload.RawBytes, payload.TextBytes);
        if (IsClass(payload, "TCH_MULTILEADER")) return TchMultiLeaderDecoder.Decode(payload.ClassBytes ?? payload.RawBytes, payload.TextBytes);
        return null;
    }

    /// <summary>TCH_DIMENSION2 语义视图：有文本流走 AC1027 加密路、否则走 AC1018 V5 内联路（与门禁同一口径）。</summary>
    private sealed record Dim2View(
        int Ver,
        int? Ver18,
        int Ver2,
        double OriginX,
        double OriginY,
        double OriginZ,
        double Dir,
        double Off,
        IReadOnlyList<double> Segments,
        int Flags,
        IReadOnlyList<(int Key, string Text)> TextEntries,
        bool EncRoute);

    private static Dim2View? DecodeDim2(TchRawPayload payload)
    {
        if (!IsClass(payload, Dim2ClassName))
        {
            return null;
        }
        byte[] main = MainStream(payload);
        if (main.Length == 0)
        {
            return null;
        }
        try
        {
            if (payload.TextBytes is { Length: > 0 } textBytes)
            {
                IReadOnlyList<string> strings = TchEncDim2Decoder.ReadTextStrings(textBytes);
                TchEncDim2Result? enc = TchEncDim2Decoder.Decode(main, strings);
                if (enc is null)
                {
                    return null;
                }
                // 加密路主数据流前两字节：ver（:ReadBits(8)）与 ver18（V8=0x11 / V10=0x12）；
                // ver2 位偏移受 XDataMap 条目数影响，取解码器读出的值。
                int? ver18 = main.Length >= 2 ? main[1] : null;
                return new Dim2View(enc.Ver, ver18, enc.Ver2, enc.Origin.X, enc.Origin.Y, enc.Origin.Z,
                    enc.D168, enc.D170, enc.Segments, enc.Flags, enc.TextEntries, EncRoute: true);
            }
            TchDim2V5Result? v5 = TchDim2V5Decoder.Decode(main);
            if (v5 is null)
            {
                return null;
            }
            return new Dim2View(v5.Ver, null, v5.Ver2, v5.Origin.X, v5.Origin.Y, v5.Origin.Z,
                v5.DirectionRad, v5.DimlineOffset, v5.Segments, v5.Flags, v5.TextEntries, EncRoute: false);
        }
        catch
        {
            return null; // 解不出即 null（只判失败不抛）
        }
    }

    /// <summary>
    /// 按两路解码器同一读取口径从主数据流读 TEntityFields::count（字段表计数）：
    /// AC1027 加密路 = ver(8) + ver18(8) + BitLong；
    /// AC1018 V5 内联路 = ver → [ver&gt;1 BitDouble] → [ver&gt;2 BitDouble] → [ver&gt;3 8 位] → [ver&gt;4 BitLong]。
    /// 读不出返回 null。
    /// </summary>
    private static int? ReadFieldCnt(TchRawPayload payload)
    {
        byte[] main = MainStream(payload);
        if (main.Length == 0)
        {
            return null;
        }
        try
        {
            var r = new TchBitReader(main);
            long? ver = (long?)r.ReadBits(8);
            if (ver is null || ver < 1)
            {
                return null;
            }
            if (payload.TextBytes is { Length: > 0 })
            {
                if (r.ReadBits(8) is null)
                {
                    return null;
                }
                long? count = r.ReadBitLong();
                return count is null ? null : (int)count.Value;
            }
            if (ver > 1 && r.ReadBitDouble() is null) return null;
            if (ver > 2 && r.ReadBitDouble() is null) return null;
            if (ver > 3 && r.ReadBits(8) is null) return null;
            if (ver <= 4)
            {
                return 0; // ver<=4 未写字段表（按 0 计）
            }
            long? v5Count = r.ReadBitLong();
            return v5Count is null ? null : (int)v5Count.Value;
        }
        catch
        {
            return null;
        }
    }

    private static bool SameBits(double a, double b) =>
        BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

    private static List<long> DifferingBits(byte[] before, byte[] after)
    {
        var result = new List<long>();
        long totalBits = Math.Min((long)before.Length, (long)after.Length) * 8;
        for (long bit = 0; bit < totalBits; bit++)
        {
            int mask = 0x80 >> (int)(bit & 7);
            int bi = (int)(bit >> 3);
            if (((before[bi] & mask) != 0) != ((after[bi] & mask) != 0))
            {
                result.Add(bit);
            }
        }
        return result;
    }

    private static bool TextEntriesEqual(
        IReadOnlyList<(int Key, string Text)> a, IReadOnlyList<(int Key, string Text)> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Key != b[i].Key || !string.Equals(a[i].Text, b[i].Text, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    // ———————————————————————— 合成构造器 ————————————————————————

    /// <summary>DWG BitLong：0 → 选择子 2；1..255 → 选择子 1 + 8 位（TchBitReader.ReadBitLong 同口径）。</summary>
    private static void WriteBitLong(TchBitWriter w, int value)
    {
        if (value == 0)
        {
            w.Bits(0b10, 2);
            return;
        }
        if (value < 0 || value > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "测试构造器只支持 0..255");
        }
        w.Bits(0b01, 2);
        w.Bits((ulong)value, 8);
    }

    /// <summary>
    /// AC1018 V5 TCH_DIMENSION2 合成构造器：布局与 <see cref="TchSyntheticPayloads.Dim2V5"/> 一致，
    /// 但可指定 fieldCnt（非零用例）与 flags 组合（IsBind 位 / 量测文本表）。本构造器只写 flags&amp;4 文本表（不写 flags&amp;2 点表）。
    /// </summary>
    private static TchRawPayload BuildV5Dim2(
        ulong handle, int fieldCnt, int flags, (int Key, string Text)[]? texts, double x, double y, params double[] segments)
    {
        if ((flags & 2) != 0)
        {
            throw new NotSupportedException("本构造器只写 flags&4 文本表");
        }
        var w = new TchBitWriter();
        w.Bits(5, 8); // ver
        w.BitDouble(10.0);
        w.BitDouble(0.0);
        w.Bits(0, 8); // tbf
        WriteBitLong(w, fieldCnt); // TEntityFields::count（解码器要求 0）
        w.Bits(1, 8); // ver2（<2）
        w.BitDouble(x); // origin.x
        w.BitDouble(y); // origin.y
        w.BitDouble(0.0); // origin.z → BitDouble(0.0) 选择子 2
        w.BitDouble(0.5); // d140 方向
        w.BitDouble(2.0); // d148 偏移
        w.BitShort8(segments.Length);
        foreach (double seg in segments)
        {
            w.BitDouble(seg);
        }
        w.BitShort8(flags);
        if ((flags & 4) != 0)
        {
            var list = texts ?? Array.Empty<(int Key, string Text)>();
            w.BitShort8(list.Length);
            foreach ((int key, string text) in list)
            {
                w.BitShort8(key);
                w.InlineStr(text);
            }
        }
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, Dim2ClassName, classBytes, null,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>
    /// AC1027 V10 加密路 TCH_DIMENSION2 合成构造器（与 <see cref="TchSyntheticPayloads.Dim2EncV10"/> 同布局，
    /// 可指定 fieldCnt）。文本流串序：GUID / d8 / d10 / tbf / XDataMap(BEGIN, key, END) / GUID2 / layout /
    /// d168 / d170 / count / n×seg / flags / tn / key / label。flags 恒 4（量测文本表 1 项）。
    /// </summary>
    private static TchRawPayload BuildEncV10Dim2(
        ulong handle, int fieldCnt, double x, double y, string label, params double[] segments)
    {
        const string zeroGuid = "{00000000-0000-0000-0000-000000000000}";
        const string guid2 = "{11111111-1111-1111-1111-111111111111}";
        const int yKey = 0x76, xor = 0;
        string Enc(string s) => TchSyntheticPayloads.EncodedNumber(s, yKey, xor, v10: true);

        var texts = new List<string>
        {
            zeroGuid,
            Enc("50"),
            Enc("0"),
            Enc("0"), // tbf = 0
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dRealDist2DimLine",
            "TDBXDATAMAP_BLOCK_END_",
            guid2,
            "L0",
            Enc("0.5"), // d168
            Enc("1.25"), // d170
            Enc(segments.Length.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (double seg in segments)
        {
            texts.Add(Enc(seg.ToString(CultureInfo.InvariantCulture)));
        }
        texts.Add(Enc("4")); // flags = 4
        texts.Add(Enc("1")); // tn
        texts.Add(Enc("2")); // 文本键
        texts.Add(label);    // 明文字符串（量测文本）

        var m = new TchBitWriter();
        m.Bits(11, 8); // ver（加密路 ver∈[9,12)）
        m.Bits(0x12, 8); // ver18（V10）
        WriteBitLong(m, fieldCnt); // TEntityFields::count
        m.BitLong8(5); // XDataMap 条目类型 5（double）
        m.BitDouble(1.25);
        m.Bits(2, 8); // ver2 == 2
        m.Bits(0x12, 8); // own ver18
        m.BitDouble(y); // 流内顺序 (Y, Z, X)
        m.BitDouble(0.0);
        m.BitDouble(x);
        byte[] classBytes = m.ToArray();
        return new TchRawPayload(handle, Dim2ClassName, classBytes, null,
            TextBytes: TchSyntheticPayloads.TextStream(texts), HandleBytes: null, ClassBytes: classBytes);
    }

    // ———————————————————————— V1 名字编码 ————————————————————————

    /// <summary>
    /// V1（§2.8 未定论 1：写侧名字编码不对称）：identity 往返下名字字段零差异。
    /// 本实现的写回是整段 RawBytes 原样写回、不重序列化任何字段，故名字字段（TCH_TEXT / TCH_DRAWINGNAME /
    /// TCH_MTEXT / TCH_MULTILEADER）必须与源逐字节相同；叠加解码值零差异（文本、坐标、字高、旋转按位相等）。
    /// 只覆盖「不改名」的间接约束（首期不提供改名编辑面，spec §7 V1）。
    /// </summary>
    [SkippableFact]
    public void V1_NameEncoding_IdentityRoundTrip_NameFieldsZeroDifference()
    {
        string? s1 = TarchSpecimens.ArchS1();
        string? s3 = TarchSpecimens.ArchS3();
        Skip.If(s1 is null && s3 is null, "s1/s3 标本均不在场");

        int totalNamePayloads = 0;
        int totalDecoded = 0;
        int totalNameBytes = 0;
        foreach ((string label, string? specimen) in new[] { ("s1(AC1027)", s1), ("s3(AC1018)", s3) })
        {
            TchVerificationRoundTrip? rt = _identity.RoundTrip(specimen);
            if (rt is null)
            {
                continue;
            }
            Assert.Equal(rt.SourceShaBefore, rt.SourceShaAfter); // 源只读不变量

            var (_, srcPayloads) = ReadAll(rt.Copy);
            var (_, outPayloads) = ReadAll(rt.Output);
            Dictionary<ulong, TchRawPayload> outByHandle = outPayloads.ToDictionary(p => p.Handle);

            int namePayloads = 0;
            int decoded = 0;
            foreach (TchRawPayload p in srcPayloads)
            {
                if (!IsNameBearing(p))
                {
                    continue;
                }
                namePayloads++;
                Assert.True(outByHandle.TryGetValue(p.Handle, out TchRawPayload? q),
                    $"{label}: 写回后缺少名字载荷句柄 {p.Handle:X}（{p.DxfClassName}）");
                // 写回对象与源逐字节（含三流）
                Assert.Equal(p.DxfClassName, q!.DxfClassName);
                Assert.Equal(p.RawBytes, q.RawBytes);
                Assert.Equal(p.ClassBytes, q.ClassBytes);
                Assert.Equal(p.TextBytes, q.TextBytes);
                Assert.Equal(p.HandleBytes, q.HandleBytes);

                // 解码值零差异：两侧必须同可解（解不出即认定为两者都不可解，不掩盖单侧退化）
                TchTextGeom? before = DecodeName(p);
                TchTextGeom? after = DecodeName(q);
                if (before is null)
                {
                    Assert.Null(after);
                    continue;
                }
                Assert.NotNull(after);
                decoded++;
                Assert.Equal(before.Text, after!.Text);
                Assert.True(SameBits(before.X, after.X), $"{label}: 句柄 {p.Handle:X} 名字载荷 X 变化");
                Assert.True(SameBits(before.Y, after.Y), $"{label}: 句柄 {p.Handle:X} 名字载荷 Y 变化");
                Assert.True(SameBits(before.Height, after.Height), $"{label}: 句柄 {p.Handle:X} 名字载荷 Height 变化");
                Assert.True(SameBits(before.RotationRad, after.RotationRad),
                    $"{label}: 句柄 {p.Handle:X} 名字载荷 RotationRad 变化");
            }
            this._output.WriteLine($"{label}: 名字载荷 {namePayloads} 条（可解 {decoded} 条），三流逐字节零差异");
            totalNamePayloads += namePayloads;
            totalDecoded += decoded;
            totalNameBytes += namePayloads;
        }
        Assert.True(totalNamePayloads > 0, "s1/s3 上应存在名字字段载荷（TCH_TEXT/TCH_DRAWINGNAME/TCH_MTEXT/TCH_MULTILEADER）");
        Assert.True(totalDecoded > 0, "名字载荷中应至少有一条可由名字解码器解出");
        this._output.WriteLine($"V1 合计：名字载荷 {totalNamePayloads} 条，可解 {totalDecoded} 条，全部零差异");
    }

    // ———————————————————————— V2 版本字节 ————————————————————————

    /// <summary>
    /// V2（§2.8 未定论 2：`g_nSaveTArchVer` 版本字节换算表）：AC1027（s1）往返后
    /// `ver` / `ver18` / `ver2` 与源一致。判据：DWG 文档头版本不变（AC1027）；
    /// 每条可解 TCH_DIMENSION2 的三项版本字节（/字段）与源逐值相等，且落在实测区间（ver∈[9,12)、ver18∈{0x11,0x12}、ver2=2）。
    /// </summary>
    [SkippableFact]
    public void V2_VersionBytes_Ac1027_RoundTripPreservesVerVer18Ver2()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "s1 标本不在场");
        TchVerificationRoundTrip rt = _identity.RoundTrip(src)!;
        Assert.Equal(rt.SourceShaBefore, rt.SourceShaAfter);

        var (srcDoc, srcPayloads) = ReadAll(rt.Copy);
        var (outDoc, outPayloads) = ReadAll(rt.Output);
        Assert.Equal(ACadVersion.AC1027, srcDoc.Header.Version);
        Assert.Equal(ACadVersion.AC1027, outDoc.Header.Version);
        Dictionary<ulong, TchRawPayload> outByHandle = outPayloads.ToDictionary(p => p.Handle);

        int dim2 = 0, decoded = 0;
        var verHistogram = new SortedDictionary<int, int>();
        var ver18Histogram = new SortedDictionary<int, int>();
        foreach (TchRawPayload p in srcPayloads)
        {
            if (!IsClass(p, Dim2ClassName))
            {
                continue;
            }
            dim2++;
            Assert.True(outByHandle.TryGetValue(p.Handle, out TchRawPayload? q), $"写回后缺少 dim2 句柄 {p.Handle:X}");
            Assert.Equal(p.RawBytes, q!.RawBytes);
            Assert.Equal(p.TextBytes, q.TextBytes);

            Dim2View? before = DecodeDim2(p);
            Dim2View? after = DecodeDim2(q);
            if (before is null)
            {
                Assert.Null(after);
                continue;
            }
            decoded++;
            Assert.True(before.EncRoute, $"s1 加密路 dim2 句柄 {p.Handle:X} 未走加密路");
            Assert.NotNull(after);
            Assert.Equal(before.Ver, after!.Ver);
            Assert.Equal(before.Ver2, after.Ver2);
            Assert.Equal(before.Ver18, after.Ver18);
            Assert.InRange(before.Ver, 9, 11);
            Assert.True(before.Ver18 is 0x11 or 0x12, $"句柄 {p.Handle:X} ver18={before.Ver18:X2} 非 V8/V10 密钥表");
            Assert.Equal(2, before.Ver2);
            verHistogram[before.Ver] = verHistogram.TryGetValue(before.Ver, out int vc) ? vc + 1 : 1;
            int v18 = before.Ver18!.Value;
            ver18Histogram[v18] = ver18Histogram.TryGetValue(v18, out int cc) ? cc + 1 : 1;
        }
        this._output.WriteLine(
            $"s1 dim2={dim2} 可解={decoded} ver 分布=[{string.Join(",", verHistogram.Select(kv => $"{kv.Key}:{kv.Value}"))}] "
            + $"ver18 分布=[{string.Join(",", ver18Histogram.Select(kv => $"{kv.Key:X2}:{kv.Value}"))}]");
        Assert.True(dim2 > 0, "s1 上应存在 TCH_DIMENSION2 载荷");
        Assert.Equal(dim2, decoded); // 任务 6 实测 668/668 可解
    }

    /// <summary>
    /// V2（同上）：AC1018（s3）往返后 `ver` / `ver2` 与源一致（该代无 ver18）。
    /// 判据：DWG 文档头版本不变（AC1018）；每条可解 dim2 的 ver∈[1,6]、ver2∈{0,1} 且两侧逐值相等。
    /// </summary>
    [SkippableFact]
    public void V2_VersionBytes_Ac1018_RoundTripPreservesVerVer2()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "s3 标本不在场");
        TchVerificationRoundTrip rt = _identity.RoundTrip(src)!;
        Assert.Equal(rt.SourceShaBefore, rt.SourceShaAfter);

        var (srcDoc, srcPayloads) = ReadAll(rt.Copy);
        var (outDoc, outPayloads) = ReadAll(rt.Output);
        Assert.Equal(ACadVersion.AC1018, srcDoc.Header.Version);
        Assert.Equal(ACadVersion.AC1018, outDoc.Header.Version);
        Dictionary<ulong, TchRawPayload> outByHandle = outPayloads.ToDictionary(p => p.Handle);

        int dim2 = 0, decoded = 0;
        var verHistogram = new SortedDictionary<int, int>();
        var ver2Histogram = new SortedDictionary<int, int>();
        foreach (TchRawPayload p in srcPayloads)
        {
            if (!IsClass(p, Dim2ClassName))
            {
                continue;
            }
            dim2++;
            Assert.True(outByHandle.TryGetValue(p.Handle, out TchRawPayload? q), $"写回后缺少 dim2 句柄 {p.Handle:X}");
            Assert.Equal(p.RawBytes, q!.RawBytes);

            Dim2View? before = DecodeDim2(p);
            Dim2View? after = DecodeDim2(q);
            if (before is null)
            {
                Assert.Null(after);
                continue;
            }
            decoded++;
            Assert.False(before.EncRoute, $"s3 V5 路 dim2 句柄 {p.Handle:X} 不应有文本流");
            Assert.NotNull(after);
            Assert.Equal(before.Ver, after!.Ver);
            Assert.Equal(before.Ver2, after.Ver2);
            Assert.Null(before.Ver18);
            Assert.InRange(before.Ver, 1, 6); // V5 解码器仅接受 ver<7
            Assert.InRange(before.Ver2, 0, 1); // V5 解码器仅接受 ver2<2
            Assert.Equal(MainStream(p)[0], (byte)before.Ver); // 类数据流首字节 = ver，解码值与原始字节互证
            verHistogram[before.Ver] = verHistogram.TryGetValue(before.Ver, out int vc) ? vc + 1 : 1;
            ver2Histogram[before.Ver2] = ver2Histogram.TryGetValue(before.Ver2, out int c2) ? c2 + 1 : 1;
        }
        this._output.WriteLine(
            $"s3 dim2={dim2} 可解={decoded} ver 分布=[{string.Join(",", verHistogram.Select(kv => $"{kv.Key}:{kv.Value}"))}] "
            + $"ver2 分布=[{string.Join(",", ver2Histogram.Select(kv => $"{kv.Key}:{kv.Value}"))}]");
        Assert.True(dim2 > 0, "s3 上应存在 TCH_DIMENSION2 载荷");
        Assert.Equal(dim2, decoded); // 任务 6 实测 136/136 可解
    }

    // ———————————————————————— V3 字段表 ————————————————————————

    /// <summary>
    /// V3（§2.8 未定论 3：字段表计数 `@+0x0C`）：identity 往返下字段表一致。
    /// 真实标本口径（实测）：所有 TCH_DIMENSION2 的 `TEntityFields::count` 恒 0（无条目），
    /// 两个解码器对非零 fieldCnt 都 fail-closed（拒绝而不是按 0 coerce，见合成用例）；
    /// 故本用例钉「双侧 fieldCnt 均 0 + 载荷三流逐字节不变 + 解码视图字段逐项相等」。
    /// </summary>
    [SkippableFact]
    public void V3_FieldTable_IdentityRoundTrip_FieldCntZeroAndBytesUnchanged()
    {
        string? s1 = TarchSpecimens.ArchS1();
        string? s3 = TarchSpecimens.ArchS3();
        Skip.If(s1 is null && s3 is null, "s1/s3 标本均不在场");

        int totalDim2 = 0;
        int totalDecoded = 0;
        int nonzeroFieldCnt = 0;
        foreach ((string label, string? specimen) in new[] { ("s1(AC1027)", s1), ("s3(AC1018)", s3) })
        {
            TchVerificationRoundTrip? rt = _identity.RoundTrip(specimen);
            if (rt is null)
            {
                continue;
            }
            var (_, srcPayloads) = ReadAll(rt.Copy);
            var (_, outPayloads) = ReadAll(rt.Output);
            Dictionary<ulong, TchRawPayload> outByHandle = outPayloads.ToDictionary(p => p.Handle);

            int dim2 = 0, decoded = 0;
            foreach (TchRawPayload p in srcPayloads)
            {
                if (!IsClass(p, Dim2ClassName))
                {
                    continue;
                }
                dim2++;
                Assert.True(outByHandle.TryGetValue(p.Handle, out TchRawPayload? q), $"{label}: 写回后缺少 dim2 句柄 {p.Handle:X}");
                // 字段表所在载荷逐字节不变（字段表若有条目亦随之不变）
                Assert.Equal(p.RawBytes, q!.RawBytes);
                Assert.Equal(p.ClassBytes, q.ClassBytes);

                int? srcCnt = ReadFieldCnt(p);
                int? outCnt = ReadFieldCnt(q);
                Assert.NotNull(srcCnt);
                Assert.Equal(srcCnt, outCnt); // 字段表计数往返一致
                if (srcCnt != 0)
                {
                    nonzeroFieldCnt++;
                }

                Dim2View? before = DecodeDim2(p);
                Dim2View? after = DecodeDim2(q);
                if (before is null)
                {
                    Assert.Null(after);
                    continue;
                }
                decoded++;
                Assert.NotNull(after);
                Assert.Equal(0, srcCnt); // 可解码载荷的 fieldCnt 必为 0（解码器 fail-closed 的前置）
                // 解码视图逐字段相等（字段表之后的全部明文语义不得漂移）
                Assert.Equal(before.Ver, after!.Ver);
                Assert.Equal(before.Ver2, after.Ver2);
                Assert.Equal(before.Flags, after.Flags);
                Assert.True(SameBits(before.OriginX, after.OriginX));
                Assert.True(SameBits(before.OriginY, after.OriginY));
                Assert.True(SameBits(before.OriginZ, after.OriginZ));
                Assert.True(SameBits(before.Dir, after.Dir));
                Assert.True(SameBits(before.Off, after.Off));
                Assert.Equal(before.Segments.Count, after.Segments.Count);
                for (int i = 0; i < before.Segments.Count; i++)
                {
                    Assert.True(SameBits(before.Segments[i], after.Segments[i]), $"{label}: 句柄 {p.Handle:X} segment[{i}] 漂移");
                }
                Assert.True(TextEntriesEqual(before.TextEntries, after.TextEntries));
            }
            this._output.WriteLine($"{label}: dim2={dim2} 可解={decoded} 非零 fieldCnt={nonzeroFieldCnt}");
            totalDim2 += dim2;
            totalDecoded += decoded;
        }
        Assert.True(totalDim2 > 0, "s1/s3 上应存在 TCH_DIMENSION2 载荷");
        Assert.True(totalDecoded > 0, "应至少有一条 dim2 可按双路解码器解出");
        Assert.Equal(totalDim2, totalDecoded);
        this._output.WriteLine($"V3 真实标本合计：dim2 {totalDim2} 条、可解 {totalDecoded} 条、非零 fieldCnt {nonzeroFieldCnt} 条");
    }

    /// <summary>
    /// V3（合成路径）：非零 fieldCnt 的往返一致性。
    /// 实测结论（读代码 + 本用例钉死）：两个解码器对非零 fieldCnt 均 **fail-closed 拒绝**（不做按 0 coerce）：
    /// - AC1018 V5：<c>TchDim2V5Decoder.Decode</c> `if (ver &gt; 4 &amp;&amp; r.ReadBitLong() != 0) return null`；
    /// - AC1027 加密路：<c>TchEncDim2Decoder.Decode</c> `if (fieldCnt != 0) return null`。
    /// 因此「非零 fieldCnt 往返」在本实现下的正确行为是：写回路径**不触碰字节**（identity 字节不变、门禁按字节判等通过），
    /// 而任何试图语义解码/改写的路径一律拒绝（计划改写 fail-closed，不产出半成品）——用例逐条钉住这三点。
    /// </summary>
    [Fact]
    public void V3_FieldTable_NonZeroFieldCnt_Synthetic_RejectedFailClosedAndBytesUnchanged()
    {
        // —— AC1018 V5 路：fieldCnt=1 拒绝，fieldCnt=0 正对照可解 ——
        TchRawPayload v5NonZero = BuildV5Dim2(0xB1, fieldCnt: 1, flags: 4, new[] { (2, "TXT-1") }, 1.25, 2.5, 3.0);
        TchRawPayload v5Zero = BuildV5Dim2(0xB2, fieldCnt: 0, flags: 4, new[] { (2, "TXT-1") }, 1.25, 2.5, 3.0);
        Assert.Null(TchDim2V5Decoder.Decode(MainStream(v5NonZero)));
        Dim2View? control = DecodeDim2(v5Zero);
        Assert.NotNull(control);
        Assert.Equal(5, control!.Ver);
        Assert.True(SameBits(1.25, control.OriginX));
        Assert.True(SameBits(2.5, control.OriginY));
        Assert.Single(control.Segments);
        Assert.Equal(4, control.Flags);
        Assert.Equal((2, "TXT-1"), Assert.Single(control.TextEntries));

        // 写回路径：非零 fieldCnt 载荷不可语义解码 → 任何编辑一律拒绝（fail-closed），不 coerce 成 0 后继续
        TchRawPayload v5RawOnly = v5NonZero with { ClassBytes = null };
        (TchRawPayload? patched, string? error) = TchWritebackService.ApplyEditsToPayload(
            v5RawOnly, new[] { new TchFieldEdit("origin.x", 0, 9.5) });
        Assert.Null(patched);
        Assert.NotNull(error);
        Assert.Contains("AC1018 V5 路", error!, StringComparison.Ordinal);
        Assert.Contains("fail-closed", error!, StringComparison.Ordinal);

        // identity：字节不变 + 门禁按字节判等通过（写回不重序列化字段表 → 不动字节是天然正确）
        (TchRawPayload? identityPatched, string? identityError) = TchWritebackService.ApplyEditsToPayload(
            v5RawOnly, Array.Empty<TchFieldEdit>());
        Assert.Null(identityError);
        Assert.NotNull(identityPatched);
        Assert.Equal(v5NonZero.RawBytes, identityPatched!.RawBytes);
        Assert.Equal(v5NonZero.HandleBytes, identityPatched.HandleBytes);
        TchGateResult v5Gate = TchRoundTripGate.Evaluate(
            new[] { v5RawOnly }, new[] { identityPatched }, Array.Empty<TchWritebackPlan>());
        Assert.True(v5Gate.Passed, string.Join("; ", v5Gate.Failures.Take(5)));

        // —— AC1027 加密路：fieldCnt=1 拒绝，fieldCnt=0 正对照可解 ——
        TchRawPayload encNonZero = BuildEncV10Dim2(0xB3, fieldCnt: 1, 4.5, 6.5, "量测1", 8.0);
        TchRawPayload encZero = BuildEncV10Dim2(0xB4, fieldCnt: 0, 4.5, 6.5, "量测1", 8.0);
        Assert.Null(TchEncDim2Decoder.Decode(
            MainStream(encNonZero), TchEncDim2Decoder.ReadTextStrings(encNonZero.TextBytes!)));
        Dim2View? encControl = DecodeDim2(encZero);
        Assert.NotNull(encControl);
        Assert.True(encControl!.EncRoute);
        Assert.Equal(11, encControl.Ver);
        Assert.Equal(0x12, encControl.Ver18);
        Assert.Equal(2, encControl.Ver2);
        Assert.True(SameBits(4.5, encControl.OriginX));
        Assert.True(SameBits(6.5, encControl.OriginY));
        Assert.Equal((2, "量测1"), Assert.Single(encControl.TextEntries));

        TchRawPayload encRawOnly = encNonZero with { ClassBytes = null };
        (patched, error) = TchWritebackService.ApplyEditsToPayload(
            encRawOnly, new[] { new TchFieldEdit("origin.x", 0, 9.5) });
        Assert.Null(patched);
        Assert.NotNull(error);
        Assert.Contains("AC1027 加密路", error!, StringComparison.Ordinal);

        (identityPatched, identityError) = TchWritebackService.ApplyEditsToPayload(
            encRawOnly, Array.Empty<TchFieldEdit>());
        Assert.Null(identityError);
        Assert.NotNull(identityPatched);
        Assert.Equal(encNonZero.RawBytes, identityPatched!.RawBytes);
        Assert.Equal(encNonZero.TextBytes, identityPatched.TextBytes);
        TchGateResult encGate = TchRoundTripGate.Evaluate(
            new[] { encRawOnly }, new[] { identityPatched }, Array.Empty<TchWritebackPlan>());
        Assert.True(encGate.Passed, string.Join("; ", encGate.Failures.Take(5)));

        this._output.WriteLine("V3 合成：V5 与 AC1027 加密路非零 fieldCnt 均 fail-closed 拒绝；identity 字节不变、门禁通过");
    }

    // ———————————————————————— V4 量测文本表 ————————————————————————

    /// <summary>
    /// V4（§2.8 未定论 4：量测文本表写回顺序 / own 恒写 1 / 标志字不对称）：
    /// identity 往返下 `flags&amp;4` 文本表逐条一致（键与文本按序数逐个相等），且文本流字节不变。
    /// 首期不改文本，但必须不因写回而变。
    /// </summary>
    [SkippableFact]
    public void V4_MeasurementTextTable_IdentityRoundTrip_EntriesMatchEntryByEntry()
    {
        string? s1 = TarchSpecimens.ArchS1();
        string? s3 = TarchSpecimens.ArchS3();
        Skip.If(s1 is null && s3 is null, "s1/s3 标本均不在场");

        int totalTextTablePayloads = 0;
        int totalEntries = 0;
        foreach ((string label, string? specimen) in new[] { ("s1(AC1027)", s1), ("s3(AC1018)", s3) })
        {
            TchVerificationRoundTrip? rt = _identity.RoundTrip(specimen);
            if (rt is null)
            {
                continue;
            }
            var (_, srcPayloads) = ReadAll(rt.Copy);
            var (_, outPayloads) = ReadAll(rt.Output);
            Dictionary<ulong, TchRawPayload> outByHandle = outPayloads.ToDictionary(p => p.Handle);

            int textTable = 0;
            int entries = 0;
            foreach (TchRawPayload p in srcPayloads)
            {
                if (!IsClass(p, Dim2ClassName))
                {
                    continue;
                }
                Dim2View? before = DecodeDim2(p);
                if (before is null || (before.Flags & 4) == 0)
                {
                    continue;
                }
                textTable++;
                entries += before.TextEntries.Count;
                Assert.True(outByHandle.TryGetValue(p.Handle, out TchRawPayload? q),
                    $"{label}: 写回后缺少 dim2 句柄 {p.Handle:X}");
                // 文本表所在载荷与文本流逐字节不变
                Assert.Equal(p.RawBytes, q!.RawBytes);
                Assert.Equal(p.TextBytes, q.TextBytes);
                Assert.Equal(p.HandleBytes, q.HandleBytes);

                Dim2View? after = DecodeDim2(q);
                Assert.NotNull(after);
                Assert.Equal(0, before.Flags ^ after!.Flags); // 标志字（含 &4）不变
                Assert.Equal(before.TextEntries.Count, after.TextEntries.Count);
                for (int i = 0; i < before.TextEntries.Count; i++)
                {
                    Assert.Equal(before.TextEntries[i].Key, after.TextEntries[i].Key);
                    Assert.Equal(before.TextEntries[i].Text, after.TextEntries[i].Text);
                }
            }
            this._output.WriteLine($"{label}: flags&4 量测文本表载荷 {textTable} 条、文本项 {entries} 条，逐条一致");
            totalTextTablePayloads += textTable;
            totalEntries += entries;
        }
        this._output.WriteLine($"V4 真实标本合计：flags&4 载荷 {totalTextTablePayloads} 条、文本项 {totalEntries} 条");
        Skip.If(totalTextTablePayloads == 0, "s1/s3 上未发现 flags&4 量测文本表载荷（合成用例另有覆盖）");
        Assert.True(totalEntries > 0, "flags&4 文本表应至少有 1 条文本项");
    }

    /// <summary>
    /// V4（合成路径，零标本依赖）：量测文本表在写回路径上「不被重写」——
    /// identity 字节不变且表逐条一致；仅改 origin.x 时，文本表（键/文本/顺序）、flags 与
    /// 文本表所在位区间均不变，发生变化的位只落在 origin.x 的可改写区间内。
    /// </summary>
    [Fact]
    public void V4_MeasurementTextTable_Synthetic_WritebackPathLeavesTableUnchanged()
    {
        var expectedTexts = new[] { (2, "L=1234.56"), (5, "M-1") };
        TchRawPayload payload = BuildV5Dim2(0xC1, fieldCnt: 0, flags: 4, expectedTexts, 1.5, 2.5, 3.0, 4.0);
        Dim2View? before = DecodeDim2(payload);
        Assert.NotNull(before);
        Assert.Equal(4, before!.Flags);
        Assert.True(TextEntriesEqual(expectedTexts, before.TextEntries));

        TchRawPayload rawOnly = payload with { ClassBytes = null };

        // identity：字节不变 + 门禁按字节判等通过 + 文本表逐条一致
        (TchRawPayload? same, string? error) = TchWritebackService.ApplyEditsToPayload(
            rawOnly, Array.Empty<TchFieldEdit>());
        Assert.Null(error);
        Assert.NotNull(same);
        Assert.Equal(payload.RawBytes, same!.RawBytes);
        TchGateResult identityGate = TchRoundTripGate.Evaluate(
            new[] { rawOnly }, new[] { same }, Array.Empty<TchWritebackPlan>());
        Assert.True(identityGate.Passed, string.Join("; ", identityGate.Failures.Take(5)));
        Dim2View? afterIdentity = DecodeDim2(same);
        Assert.NotNull(afterIdentity);
        Assert.Equal(4, afterIdentity!.Flags);
        Assert.True(TextEntriesEqual(expectedTexts, afterIdentity.TextEntries));

        // 改 origin.x：只有 origin.x 值位区间变化；文本表/flags 逐条不变
        var edits = new[] { new TchFieldEdit("origin.x", 0, 9.5) };
        (TchRawPayload? patched, error) = TchWritebackService.ApplyEditsToPayload(rawOnly, edits);
        Assert.Null(error);
        Assert.NotNull(patched);
        Assert.Equal(payload.RawBytes.Length, patched!.RawBytes.Length);
        Dim2View? after = DecodeDim2(patched);
        Assert.NotNull(after);
        Assert.True(SameBits(9.5, after!.OriginX));
        Assert.Equal(4, after.Flags);
        Assert.True(TextEntriesEqual(expectedTexts, after.TextEntries));
        Assert.Equal(payload.TextBytes, patched.TextBytes); // V5 无独立文本流，仍须同 null 性
        Assert.Equal(payload.HandleBytes, patched.HandleBytes);

        IReadOnlyList<TchFieldSpan> spans = TchFieldTrace.FromV5(TchDim2V5Decoder.Decode(payload.RawBytes)!, payload.RawBytes);
        TchFieldSpan originX = spans.Single(s => s.Field == "origin.x" && s.Index == 0);
        (long start, long endExclusive) = originX.BitLength == 66
            ? (originX.BitStart + 2, originX.BitStart + 66)
            : (originX.BitStart, originX.BitStart + originX.BitLength);
        List<long> diff = DifferingBits(payload.RawBytes, patched.RawBytes);
        Assert.NotEmpty(diff);
        Assert.All(diff, bit => Assert.True(bit >= start && bit < endExclusive,
            $"RawBytes 位 {bit} 变化但不在 origin.x 区间 [{start},{endExclusive})"));

        // 门禁带计划：被改字段等于目标值、未改字段（含 flags 与文本表）等于源
        TchGateResult editGate = TchRoundTripGate.Evaluate(
            new[] { rawOnly }, new[] { patched },
            new[] { new TchWritebackPlan(payload.Handle.ToString("X"), edits) });
        Assert.True(editGate.Passed, string.Join("; ", editGate.Failures.Take(5)));
        this._output.WriteLine("V4 合成：文本表逐条不变、flags 不变、仅 origin.x 位区间变化");
    }

    // ———————————————————————— V5 IsBind ————————————————————————

    /// <summary>
    /// V5（§2.8 未定论 5 / §2.7 `IsBind` 读写不等价）：构造「flags 位已置（&amp;1）但引用为空（无句柄流）」的合成载荷，
    /// 验证往返不错位。**为何本实现的写回路径天然规避**：写侧 `writeTchRawEntity` 逐字节照抄捕获的 RawBytes
    /// （含句柄流原样），不重序列化任何引用（不执行「位已置就写引用」的写侧分支），因此内核那种
    /// 「写前 if (this+0x1E8==0) flags&amp;=~1；读侧见位就多读一个引用」的错位前提在本路径不存在：
    /// identity 下字节必须不变（spec §6.2：字节流原样写回路径不适用已知例外），改写时也只动被编辑字段的位。
    /// </summary>
    [Fact]
    public void V5_IsBind_FlagSetWithNullReference_NoMisalignmentOnWriteback()
    {
        // flags = &1（IsBind 位）| &4（量测文本表）= 5；HandleBytes = null（对应内核 +0x1E8 == 0 的「引用为空」）
        var expectedTexts = new[] { (1, "DIM-TEXT") };
        TchRawPayload payload = BuildV5Dim2(0xD1, fieldCnt: 0, flags: 5, expectedTexts, 7.5, 8.5, 9.0);
        Assert.Null(payload.HandleBytes);

        // 解码器侧：&1 位不消费（仅 &2/&4 条件段），位已置且引用为空时仍按原位读完，不错位
        Dim2View? before = DecodeDim2(payload);
        Assert.NotNull(before);
        Assert.Equal(5, before!.Flags);
        Assert.True((before.Flags & 1) != 0, "合成载荷应置 IsBind 位（&1）");
        Assert.True(SameBits(7.5, before.OriginX));
        Assert.True(SameBits(8.5, before.OriginY));
        Assert.True(SameBits(0.5, before.Dir));
        Assert.True(SameBits(2.0, before.Off));
        Assert.Equal(9.0, Assert.Single(before.Segments));
        Assert.True(TextEntriesEqual(expectedTexts, before.TextEntries));

        // identity：字节不变（不得凭 flags&1 去写/补引用），门禁通过，解码结果不变
        TchRawPayload rawOnly = payload with { ClassBytes = null };
        (TchRawPayload? same, string? error) = TchWritebackService.ApplyEditsToPayload(
            rawOnly, Array.Empty<TchFieldEdit>());
        Assert.Null(error);
        Assert.NotNull(same);
        Assert.Equal(payload.RawBytes, same!.RawBytes);
        Assert.Null(same.HandleBytes);
        TchGateResult identityGate = TchRoundTripGate.Evaluate(
            new[] { rawOnly }, new[] { same }, Array.Empty<TchWritebackPlan>());
        Assert.True(identityGate.Passed, string.Join("; ", identityGate.Failures.Take(5)));
        Dim2View? afterIdentity = DecodeDim2(same);
        Assert.NotNull(afterIdentity);
        Assert.Equal(5, afterIdentity!.Flags);
        Assert.True(TextEntriesEqual(expectedTexts, afterIdentity.TextEntries));

        // 等长改写（origin.x）：flags 位保持原样、引用仍空、文本表与其余字段不错位
        var edits = new[] { new TchFieldEdit("origin.x", 0, 10.25) };
        (TchRawPayload? patched, error) = TchWritebackService.ApplyEditsToPayload(rawOnly, edits);
        Assert.Null(error);
        Assert.NotNull(patched);
        Assert.Equal(payload.RawBytes.Length, patched!.RawBytes.Length);
        Assert.Null(patched.HandleBytes); // 未因 flags&1 而凭空写出引用
        Dim2View? after = DecodeDim2(patched);
        Assert.NotNull(after);
        Assert.True(SameBits(10.25, after!.OriginX));
        Assert.True(SameBits(8.5, after.OriginY)); // 未错位
        Assert.True(SameBits(0.5, after.Dir));
        Assert.True(SameBits(2.0, after.Off));
        Assert.Equal(9.0, Assert.Single(after.Segments));
        Assert.Equal(5, after.Flags); // flags 未被写侧擅自清位（不重序列化 → 原样保留）
        Assert.True(TextEntriesEqual(expectedTexts, after.TextEntries));

        // 只有 origin.x 的可改写位区间发生变化（位布局不变 → 不错位）
        IReadOnlyList<TchFieldSpan> spans = TchFieldTrace.FromV5(TchDim2V5Decoder.Decode(payload.RawBytes)!, payload.RawBytes);
        TchFieldSpan originX = spans.Single(s => s.Field == "origin.x" && s.Index == 0);
        (long start, long endExclusive) = originX.BitLength == 66
            ? (originX.BitStart + 2, originX.BitStart + 66)
            : (originX.BitStart, originX.BitStart + originX.BitLength);
        List<long> diff = DifferingBits(payload.RawBytes, patched.RawBytes);
        Assert.NotEmpty(diff);
        Assert.All(diff, bit => Assert.True(bit >= start && bit < endExclusive,
            $"RawBytes 位 {bit} 变化但不在 origin.x 区间 [{start},{endExclusive})"));

        TchGateResult editGate = TchRoundTripGate.Evaluate(
            new[] { rawOnly }, new[] { patched },
            new[] { new TchWritebackPlan(payload.Handle.ToString("X"), edits) });
        Assert.True(editGate.Passed, string.Join("; ", editGate.Failures.Take(5)));
        this._output.WriteLine("V5 合成：flags&1 位已置、引用为空 → identity 字节不变，改写仅动 origin.x 位区间，无错位");
    }
}

/// <summary>identity 往返结果（类夹具缓存：每标本只写一次，临时文件 Dispose 时清理）。</summary>
public sealed record TchVerificationRoundTrip(
    string Source, string Copy, string Output, string SourceShaBefore, string SourceShaAfter);

/// <summary>
/// V1~V5 共用的 identity 往返夹具：源标本 → 临时副本 → <see cref="TchWritebackService.WriteIdentity"/> → 输出。
/// 失败即 Assert 失败（不静默通过）；源文件写前写后 SHA256 记录给用例断言只读不变量。
/// </summary>
public sealed class TchVerificationIdentityFixture : IDisposable
{
    private readonly Dictionary<string, TchVerificationRoundTrip> _roundTrips = new();
    private readonly List<string> _tempFiles = new();

    public TchVerificationRoundTrip? RoundTrip(string? specimen)
    {
        if (specimen is null)
        {
            return null;
        }
        if (_roundTrips.TryGetValue(specimen, out TchVerificationRoundTrip? cached))
        {
            return cached;
        }
        string copy = Path.Combine(Path.GetTempPath(), $"tch-matrix-src-{Guid.NewGuid():N}.dwg");
        string output = Path.Combine(Path.GetTempPath(), $"tch-matrix-out-{Guid.NewGuid():N}.dwg");
        _tempFiles.Add(copy);
        _tempFiles.Add(output);
        File.Copy(specimen, copy, overwrite: true);
        string shaBefore = Sha256(specimen);
        TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(copy, output);
        Assert.True(outcome.Ok, $"identity 写回失败：{outcome.Reason}");
        Assert.Equal(outcome.TchExpected, outcome.TchWritten);
        Assert.True(File.Exists(output), "identity 写回成功必须产出输出文件");
        string shaAfter = Sha256(specimen);
        var result = new TchVerificationRoundTrip(specimen, copy, output, shaBefore, shaAfter);
        _roundTrips[specimen] = result;
        return result;
    }

    public void Dispose()
    {
        foreach (string path in _tempFiles)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // 清理失败不改变已判定的结果
            }
        }
    }

    private static string Sha256(string path)
    {
        using SHA256 sha = SHA256.Create();
        using FileStream fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }
}
