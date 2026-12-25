// TchWallGeomDecoder 单测：合成 TCH_WALL 负载（AC1018 V5 blob 路 + AC1027 加密路），不依赖标本。
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchWallGeomDecoderTests
{
    private const string ZeroGuid = "{00000000-0000-0000-0000-000000000000}";
    private const string Guid2 = "{11111111-1111-1111-1111-111111111111}";

    /// <summary>明文数字串 → 配对加密串（Dec 的逆：反向修剪 + 每字符拆两位 + 对齐 Y/xor）。</summary>
    private static string Encode(string plain, int y, int xor, bool v10)
    {
        string t = (v10 ? "AB" : "A") + plain[0] + 'Z' + plain.Substring(1);
        var chars = new char[t.Length * 2];
        for (int i = 0; i < t.Length; i++)
        {
            int w = t[i] ^ xor;
            chars[i * 2] = (char)(w / 26 + y);
            chars[i * 2 + 1] = (char)(w % 26 + y);
        }
        return new string(chars);
    }

    private static byte[] WriteTextStream(IEnumerable<string> strings)
    {
        var w = new TchTestBitWriter();
        foreach (string s in strings)
        {
            w.Utf16Str(s);
        }
        w.Bits(0b10, 2); // BitShort 选择子 10 → 0 终止
        return w.ToArray();
    }

    private static void WriteDouble(byte[] buf, int off, double v)
    {
        long bits = BitConverter.DoubleToInt64Bits(v);
        for (int i = 0; i < 8; i++)
        {
            buf[off + i] = (byte)((bits >> (8 * i)) & 0xff);
        }
    }

    private static void WriteBlobSection(
        TchTestBitWriter w, double[] p1, double[] p2, double bulge, byte gate, byte head)
    {
        var plain = new byte[0x55];
        WriteDouble(plain, 0x01, p1[0]);
        WriteDouble(plain, 0x09, p1[1]);
        WriteDouble(plain, 0x11, p1[2]);
        WriteDouble(plain, 0x19, p2[0]);
        WriteDouble(plain, 0x21, p2[1]);
        WriteDouble(plain, 0x29, p2[2]);
        WriteDouble(plain, 0x31, bulge);

        bool xorOnly = gate != 7;
        var enc = new byte[0x55];
        byte key = head;
        enc[0] = key;
        for (int i = 1; i < enc.Length; i++)
        {
            byte d = (byte)(plain[i] ^ key);
            enc[i] = xorOnly ? d : (byte)((d >> 4) | (d << 4));
        }

        w.Bits((ulong)gate, 8);
        foreach (byte b in enc)
        {
            w.Bits(b, 8);
        }
    }

    /// <summary>
    /// 合成 AC1018 TCH_WALL 主数据流：ver=5 → d8/d10 → tbf → 计数 → fieldCnt=0
    /// → own 闸 7（或 8/9）→ 0x55 字节混淆 blob（闸 7：plain 位反序 + XOR key；闸 !=7：仅 XOR）。
    /// </summary>
    private static byte[] BuildV5Main(
        double[] p1, double[] p2, double bulge, byte head = 0x0A,
        byte tbf = 3, byte count1 = 0, byte count2 = 0, byte gate = 7)
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);          // ver = 5
        w.BitDouble(50.0);     // d8
        w.BitDouble(10.0);     // d10
        w.Bits(tbf, 8);        // tbf
        if ((tbf & 1) != 0) w.Bits(count1, 8);
        if ((tbf & 2) != 0) w.Bits(count2, 8);
        w.BitLongZero();       // fieldCnt = 0
        WriteBlobSection(w, p1, p2, bulge, gate, head);
        return w.ToArray();
    }

    /// <summary>
    /// 合成 AC1018 V6 TCH_WALL 主数据流（elec-tdbe-01 形态）：ver=6 → d8/d10 → tbf=3（计数 0）
    /// → fieldCnt=0 → 内联 XDataMap（BEGIN/END）→ own 闸 v=9 → 0x55 blob（头低 nibble=0xB，
    /// 仅 XOR key，无 nibble 交换）。
    /// </summary>
    private static byte[] BuildV6V9Main(double[] p1, double[] p2, double bulge, byte head = 0x0B)
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);          // ver = 6（含 XDataMap 内联串）
        w.BitDouble(100.0);    // d8
        w.BitDouble(0.0);      // d10
        w.Bits(3, 8);          // tbf = 3
        w.Bits(0, 8);          // tbf&1 计数 = 0
        w.Bits(0, 8);          // tbf&2 计数 = 0
        w.BitLongZero();       // fieldCnt = 0
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        WriteBlobSection(w, p1, p2, bulge, gate: 9, head);
        return w.ToArray();
    }

    private static byte[] BuildV5LowVerMain(
        int ver, double[] p1, double[] p2, byte gate = 7, byte head = 0x0A)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(50.0);
        if (ver > 2) w.BitDouble(10.0);
        if (ver > 3) w.Bits(0, 8);
        if (ver > 4) w.BitLongZero();
        WriteBlobSection(w, p1, p2, 0.0, gate, head);
        return w.ToArray();
    }

    private static byte[] Ac1027Main(
        int ver, int ver18, int ownV, int ver18own,
        double pa, double pb, double pc, double qa, double qb, double qc, byte fieldCnt = 0)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.Bits((ulong)ver18, 8);
        if (fieldCnt == 0)
        {
            w.BitLongZero();
        }
        else
        {
            w.BitLong8(fieldCnt);
        }
        w.Bits((ulong)ownV, 8);
        w.Bits((ulong)ver18own, 8);
        w.BitDouble(pa); // p1.a → Y
        w.BitDouble(pb); // p1.b → Z
        w.BitDouble(pc); // p1.c → X
        w.BitDouble(qa); // p2.a → Y
        w.BitDouble(qb); // p2.b → Z
        w.BitDouble(qc); // p2.c → X
        return w.ToArray();
    }

    private static List<string> Ac1027Texts(int y, int xor, bool v10, string tbf, string bulge,
        IEnumerable<string>? extraCounts = null)
    {
        var texts = new List<string>
        {
            ZeroGuid,
            Encode("50", y, xor, v10),
            Encode("0", y, xor, v10),
            Encode(tbf, y, xor, v10),
        };
        if (extraCounts is not null)
        {
            texts.AddRange(extraCounts.Select(s => Encode(s, y, xor, v10)));
        }
        texts.Add("TDBXDATAMAP_BLOCK_BEGIN_");
        texts.Add("TDBXDATAMAP_BLOCK_END_");
        texts.Add(Guid2);
        texts.Add("L0");
        texts.Add(Encode(bulge, y, xor, v10));
        return texts;
    }

    [Fact]
    public void Decode_Ac1018_V5_StraightWall()
    {
        byte[] main = BuildV5Main(new[] { 100.0, 200.0, 0.0 }, new[] { 300.0, 200.0, 0.0 }, 0.0);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("1A2", "WALL", null, main, null);

        Assert.NotNull(rec);
        Assert.Equal("1A2", rec!.Handle);
        Assert.Equal("TCH_WALL", rec.DxfClass);
        Assert.Equal("WALL", rec.Layer);
        Assert.Null(rec.Space);
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.False(poly.Closed);
        Assert.Equal(2, poly.Points.Count);
        Assert.Equal(100.0, poly.Points[0].X, 9);
        Assert.Equal(200.0, poly.Points[0].Y, 9);
        Assert.Equal(300.0, poly.Points[1].X, 9);
        Assert.Equal(200.0, poly.Points[1].Y, 9);
    }

    [Fact]
    public void Decode_Ac1018_V5_PropagatesHandleLayerSpace_AndEmptyTextFallsBackToV5()
    {
        byte[] main = BuildV5Main(new[] { 1.0, 2.0, 0.0 }, new[] { 101.0, 2.0, 0.0 }, 0.0);

        // 空文本数组（非 null）按 V5 路处理；space 原样透传。
        TchGeomRecord? rec = TchWallGeomDecoder.Decode("ABC", null, "block:B1", main, Array.Empty<byte>());

        Assert.NotNull(rec);
        Assert.Equal("ABC", rec!.Handle);
        Assert.Null(rec.Layer);
        Assert.Equal("block:B1", rec.Space);
    }

    [Fact]
    public void Decode_Ac1018_V5_BulgeArc_IsSampledAlongCircle()
    {
        // p1=(0,0) → p2=(2,0)，bulge=1（半圆，中心 (1,0)，半径 1，经 (1,-1)）。
        byte[] main = BuildV5Main(new[] { 0.0, 0.0, 0.0 }, new[] { 2.0, 0.0, 0.0 }, 1.0);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("B", null, null, main, null);

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(9, poly.Points.Count);
        Assert.Equal(0.0, poly.Points[0].X, 9);
        Assert.Equal(0.0, poly.Points[0].Y, 9);
        Assert.Equal(2.0, poly.Points[^1].X, 9);
        Assert.Equal(0.0, poly.Points[^1].Y, 9);
        Assert.Equal(1.0, poly.Points[4].X, 6);
        Assert.Equal(-1.0, poly.Points[4].Y, 6);
        Assert.All(poly.Points, p =>
        {
            double r = Math.Sqrt((p.X - 1.0) * (p.X - 1.0) + p.Y * p.Y);
            Assert.Equal(1.0, r, 6);
        });
    }

    [Fact]
    public void Decode_Ac1018_V5_NegativeBulge_ArcCurvesOppositeWay()
    {
        // bulge=-1：半圆经 (1,+1)。
        byte[] main = BuildV5Main(new[] { 0.0, 0.0, 0.0 }, new[] { 2.0, 0.0, 0.0 }, -1.0);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("B", null, null, main, null);

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(9, poly.Points.Count);
        Assert.Equal(1.0, poly.Points[4].X, 6);
        Assert.Equal(1.0, poly.Points[4].Y, 6);
    }

    [Fact]
    public void Decode_Ac1018_V6_XDataMap_V9Blob_XorOnly()
    {
        // elec-tdbe-01 形态：ver=6 + 内联 XDataMap + own 闸 v=9（0x55 blob 头 nibble=0xB，仅 XOR）。
        byte[] main = BuildV6V9Main(
            new[] { -145370.25, 246668.5, 0.0 }, new[] { -141470.5, 246668.5, 0.0 }, 0.0);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("101B6BD", "WALL", null, main, null);

        Assert.NotNull(rec);
        Assert.Equal("101B6BD", rec!.Handle);
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.Equal(2, poly.Points.Count);
        Assert.Equal(-145370.25, poly.Points[0].X, 9);
        Assert.Equal(246668.5, poly.Points[0].Y, 9);
        Assert.Equal(-141470.5, poly.Points[1].X, 9);
        Assert.Equal(246668.5, poly.Points[1].Y, 9);
    }

    [Fact]
    public void Decode_Ac1018_V6_V9BlobHeadNibbleA_IsRejected()
    {
        // 闸 9 的 blob 头须为 0xB；0xA 是闸 7 的形态 → 拒收。
        byte[] main = BuildV6V9Main(new[] { 1.0, 2.0, 0.0 }, new[] { 3.0, 2.0, 0.0 }, 0.0, head: 0x0A);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, main, null));
    }

    [Fact]
    public void Decode_Ac1027_V8_EncryptedPath_ConsumesTbfCounts_MapsStreamOrder()
    {
        const int y = 0xdf, xor = 0x09;
        bool v10 = false;
        // 真实墙形态：tbf=3 → 追加 2 条计数字符串（"5","3"）。
        var texts = Ac1027Texts(y, xor, v10, tbf: "3", bulge: "0", extraCounts: new[] { "5", "3" });
        byte[] main = Ac1027Main(10, 17, 12, 17,
            pa: 1000.5, pb: 0.0, pc: 200.25,
            qa: 1000.5, qb: 0.0, qc: 400.25);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("29E", "WALL", null, main, WriteTextStream(texts));

        Assert.NotNull(rec);
        Assert.Equal("29E", rec!.Handle);
        Assert.Equal("TCH_WALL", rec.DxfClass);
        Assert.Equal("WALL", rec.Layer);
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.False(poly.Closed);
        Assert.Equal(2, poly.Points.Count);
        // 流序 (a,b,c) → 世界 X=c, Y=a
        Assert.Equal(200.25, poly.Points[0].X, 9);
        Assert.Equal(1000.5, poly.Points[0].Y, 9);
        Assert.Equal(400.25, poly.Points[1].X, 9);
        Assert.Equal(1000.5, poly.Points[1].Y, 9);
    }

    [Fact]
    public void Decode_Ac1027_V8_TbfCountUnparseable_ReturnsNull()
    {
        const int y = 0xdf, xor = 0x09;
        bool v10 = false;
        // tbf=3 → 2 条计数字符串；第二条无法解密为数值 → 拒收。
        var texts = Ac1027Texts(y, xor, v10, tbf: "3", bulge: "0", extraCounts: new[] { "5", "notanumber" });
        byte[] main = Ac1027Main(10, 17, 12, 17,
            pa: 1000.5, pb: 0.0, pc: 200.25,
            qa: 1000.5, qb: 0.0, qc: 400.25);

        Assert.Null(TchWallGeomDecoder.Decode("29E", "WALL", null, main, WriteTextStream(texts)));
    }

    [Fact]
    public void Decode_Ac1027_V10_WithXDataMapEntry_AndBulge()
    {
        const int y = 0x76, xor = 0x00;
        bool v10 = true;
        var texts = new List<string>
        {
            ZeroGuid,
            Encode("50", y, xor, v10),
            Encode("0", y, xor, v10),
            Encode("0", y, xor, v10), // tbf = 0
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dWallSomething",
            "TDBXDATAMAP_BLOCK_END_",
            Guid2,
            "L0",
            Encode("1", y, xor, v10), // bulge = 1（半圆）
        };
        var w = new TchTestBitWriter();
        w.Bits(11, 8);       // ver = 11（V10）
        w.Bits(18, 8);       // ver18 = 18
        w.BitLongZero();     // fieldCnt = 0
        w.BitLong8(5);       // XDataMap 类型码 = BitDouble
        w.BitDouble(1.25);   // XDataMap 值
        w.Bits(12, 8);       // own 闸 v = 12
        w.Bits(18, 8);       // ver18own = 18
        w.BitDouble(0.0);    // p1.a → Y
        w.BitDouble(0.0);    // p1.b → Z
        w.BitDouble(0.0);    // p1.c → X
        w.BitDouble(0.0);    // p2.a → Y
        w.BitDouble(0.0);    // p2.b → Z
        w.BitDouble(2.0);    // p2.c → X

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("A1", null, null, w.ToArray(), WriteTextStream(texts));

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(9, poly.Points.Count);
        Assert.Equal(0.0, poly.Points[0].X, 9);
        Assert.Equal(0.0, poly.Points[0].Y, 9);
        Assert.Equal(2.0, poly.Points[^1].X, 9);
        Assert.Equal(0.0, poly.Points[^1].Y, 9);
        Assert.Equal(1.0, poly.Points[4].X, 6);
        Assert.Equal(-1.0, poly.Points[4].Y, 6);
    }

    [Fact]
    public void Decode_Ac1018_EmptyOrTruncated_ReturnsNull()
    {
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, Array.Empty<byte>(), null));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, new byte[] { 0x05, 0x00 }, null));
        byte[] full = BuildV5Main(new[] { 0.0, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, 0.0);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, full.Take(full.Length - 4).ToArray(), null));
    }

    [Fact]
    public void Decode_Ac1018_Gate7BlobHeadNibbleB_IsRejected()
    {
        byte[] badNibble = BuildV5Main(new[] { 0.0, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, 0.0, head: 0x0B);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, badNibble, null));
    }

    [Fact]
    public void Decode_Ac1018_UnsupportedGate10_ReturnsNull()
    {
        var w10 = new TchTestBitWriter();
        w10.Bits(5, 8);
        w10.BitDouble(50.0);
        w10.BitDouble(10.0);
        w10.Bits(3, 8);
        w10.Bits(0, 8);
        w10.Bits(0, 8);
        w10.BitLongZero();
        w10.Bits(10, 8); // v=10 未覆盖
        for (int i = 0; i < 0x55; i++)
        {
            w10.Bits(0, 8);
        }
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, w10.ToArray(), null));
    }

    [Fact]
    public void Decode_Ac1018_V6_XDataMapFirstStringNotBegin_ReturnsNull()
    {
        var badX = new TchTestBitWriter();
        badX.Bits(6, 8);
        badX.BitDouble(50.0);
        badX.BitDouble(10.0);
        badX.Bits(3, 8);
        badX.Bits(0, 8);
        badX.Bits(0, 8);
        badX.BitLongZero();
        badX.InlineStr(System.Text.Encoding.ASCII.GetBytes("NOT_A_MAP"));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, badX.ToArray(), null));
    }

    [Fact]
    public void Decode_Ac1018_NonFiniteCoordinate_ReturnsNull()
    {
        byte[] nanMain = BuildV5Main(new[] { double.NaN, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, 0.0);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, nanMain, null));
    }

    [Fact]
    public void Decode_Ac1027_OwnGateNot12_ReturnsNull()
    {
        const int y = 0xdf, xor = 0x09;
        byte[] text = WriteTextStream(Ac1027Texts(y, xor, v10: false, tbf: "0", bulge: "0"));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, 17, 11, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), text));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(12)]
    public void Decode_Ac1027_VerOutOfRange_ReturnsNull(int ver)
    {
        const int y = 0xdf, xor = 0x09;
        byte[] text = WriteTextStream(Ac1027Texts(y, xor, v10: false, tbf: "0", bulge: "0"));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(ver, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), text));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(19)]
    public void Decode_Ac1027_PrologueVer18Invalid_ReturnsNull(int ver18)
    {
        const int y = 0xdf, xor = 0x09;
        byte[] text = WriteTextStream(Ac1027Texts(y, xor, v10: false, tbf: "0", bulge: "0"));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, ver18, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), text));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(19)]
    public void Decode_Ac1027_OwnVer18Invalid_ReturnsNull(int ver18own)
    {
        const int y = 0xdf, xor = 0x09;
        byte[] text = WriteTextStream(Ac1027Texts(y, xor, v10: false, tbf: "0", bulge: "0"));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, 17, 12, ver18own, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), text));
    }

    [Fact]
    public void Decode_Ac1027_FieldCountNonZero_ReturnsNull()
    {
        const int y = 0xdf, xor = 0x09;
        byte[] text = WriteTextStream(Ac1027Texts(y, xor, v10: false, tbf: "0", bulge: "0"));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25, fieldCnt: 1), text));
    }

    [Fact]
    public void Decode_Ac1027_TextMissingEnd_ReturnsNull()
    {
        const int y = 0xdf, xor = 0x09;
        byte[] main = Ac1027Main(10, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25);
        var noEnd = Ac1027Texts(y, xor, v10: false, tbf: "3", bulge: "0", extraCounts: new[] { "5", "3" });
        noEnd.Remove("TDBXDATAMAP_BLOCK_END_");
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, main, WriteTextStream(noEnd)));
    }

    [Fact]
    public void Decode_Ac1027_TextGarbage_ReturnsNull()
    {
        byte[] main = Ac1027Main(10, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, main, WriteTextStream(new[] { "garbage" })));
    }

    [Fact]
    public void Decode_Ac1027_MainTruncated_ReturnsNull()
    {
        const int y = 0xdf, xor = 0x09;
        byte[] main = Ac1027Main(10, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25);
        byte[] text = WriteTextStream(Ac1027Texts(y, xor, v10: false, tbf: "0", bulge: "0"));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, main.Take(4).ToArray(), text));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Decode_Ac1018_VerLadder1To4_ParsesGate7Blob(int ver)
    {
        byte[] main = BuildV5LowVerMain(ver, new[] { 10.0, 20.0, 0.0 }, new[] { 30.0, 20.0, 0.0 });

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("L", null, null, main, null);

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(10.0, poly.Points[0].X, 9);
        Assert.Equal(20.0, poly.Points[0].Y, 9);
        Assert.Equal(30.0, poly.Points[1].X, 9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void Decode_Ac1018_VerOutOfRange_ReturnsNull(int ver)
    {
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, new byte[] { (byte)ver }, null));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            BuildV5LowVerMain(ver, new[] { 1.0, 2.0, 0.0 }, new[] { 3.0, 2.0, 0.0 }), null));
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    public void Decode_Ac1018_ZeroTbfCounts_Accepted(byte tbf)
    {
        byte[] main = BuildV5Main(new[] { 1.0, 2.0, 0.0 }, new[] { 3.0, 2.0, 0.0 }, 0.0,
            tbf: tbf, count1: 0, count2: 0, gate: 7);

        Assert.NotNull(TchWallGeomDecoder.Decode("X", null, null, main, null));
    }

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    public void Decode_Ac1018_NonZeroTbfCount_ReturnsNull(byte tbf)
    {
        byte[] main = BuildV5Main(new[] { 1.0, 2.0, 0.0 }, new[] { 3.0, 2.0, 0.0 }, 0.0,
            tbf: tbf, count1: 1, count2: 1, gate: 7);

        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, main, null));
    }

    [Fact]
    public void Decode_Ac1018_Gate8Blob_XorOnly_Accepted()
    {
        byte[] main = BuildV5LowVerMain(5, new[] { 1.0, 2.0, 0.0 }, new[] { 3.0, 2.0, 0.0 },
            gate: 8, head: 0x0B);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("G8", null, null, main, null);

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(1.0, poly.Points[0].X, 9);
        Assert.Equal(3.0, poly.Points[1].X, 9);
    }

    [Fact]
    public void Decode_Ac1018_V5_ZeroChordWithBulge_StaysTwoPoints()
    {
        byte[] main = BuildV5Main(new[] { 5.0, 5.0, 0.0 }, new[] { 5.0, 5.0, 0.0 }, 1.0);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("Z", null, null, main, null);

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(2, poly.Points.Count);
    }

    [Fact]
    public void Decode_Ac1018_V6_XDataMapKnownTypes_Parsed()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(3, 8);
        w.Bits(0, 8);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("k3"));
        w.BitLong8(3);
        w.BitLong8(7);
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("k5"));
        w.BitLong8(5);
        w.BitDouble(1.5);
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("k8"));
        w.BitLong8(8);
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("v"));
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("kp"));
        w.BitLong32(0x4005);
        w.BitDouble(1.0); w.BitDouble(2.0); w.BitDouble(3.0);
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("ks"));
        w.BitLong32(0x4009);
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("s"));
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        WriteBlobSection(w, new[] { 1.0, 2.0, 0.0 }, new[] { 3.0, 2.0, 0.0 }, 0.0, gate: 9, head: 0x0B);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("X6", null, null, w.ToArray(), null);

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(1.0, poly.Points[0].X, 9);
        Assert.Equal(3.0, poly.Points[1].X, 9);
    }

    [Fact]
    public void Decode_Ac1018_V6_XDataMapUnknownType_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(3, 8);
        w.Bits(0, 8);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(System.Text.Encoding.ASCII.GetBytes("k"));
        w.BitLong8(99);

        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, w.ToArray(), null));
    }

    [Fact]
    public void Decode_Ac1027_BulgeNonFinite_FallsBackToStraightLine()
    {
        const int y = 0xdf, xor = 0x09;
        var texts = Ac1027Texts(y, xor, v10: false, tbf: "0", bulge: "NaN");
        byte[] main = Ac1027Main(10, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("N", null, null, main, WriteTextStream(texts));

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(2, poly.Points.Count);
    }

    [Fact]
    public void Decode_Ac1027_V10_XDataMapKnownTypes_Parsed()
    {
        const int y = 0x76, xor = 0x00;
        string E(string s) => Encode(s, y, xor, v10: true);
        var texts = new List<string>
        {
            ZeroGuid, E("50"), E("0"), E("0"),
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "k3", "k8", "v8", "kp", "ks", "sv",
            "TDBXDATAMAP_BLOCK_END_",
            Guid2, "L0", E("0"),
        };
        var w = new TchTestBitWriter();
        w.Bits(11, 8);
        w.Bits(18, 8);
        w.BitLongZero();
        w.BitLong8(3);
        w.BitLong8(7);
        w.BitLong8(8);
        w.BitLong32(0x4005);
        w.BitDouble(1.0); w.BitDouble(2.0); w.BitDouble(3.0);
        w.BitLong32(0x4009);
        w.Bits(12, 8);
        w.Bits(18, 8);
        w.BitDouble(0.0); w.BitDouble(0.0); w.BitDouble(0.0);
        w.BitDouble(0.0); w.BitDouble(0.0); w.BitDouble(5.0);

        TchGeomRecord? rec = TchWallGeomDecoder.Decode("V10X", null, null, w.ToArray(), WriteTextStream(texts));

        Assert.NotNull(rec);
        TchGeomPolyline poly = Assert.Single(rec!.Polylines);
        Assert.Equal(0.0, poly.Points[0].X, 9);
        Assert.Equal(5.0, poly.Points[1].X, 9);
    }

    [Fact]
    public void Decode_Ac1027_UnsupportedXDataMapType_ReturnsNull()
    {
        const int y = 0x76, xor = 0x00;
        string E(string s) => Encode(s, y, xor, v10: true);
        var texts = new List<string>
        {
            ZeroGuid, E("50"), E("0"), E("0"),
            "TDBXDATAMAP_BLOCK_BEGIN_", "k1", "TDBXDATAMAP_BLOCK_END_",
            Guid2, "L0", E("0"),
        };
        var w = new TchTestBitWriter();
        w.Bits(11, 8);
        w.Bits(18, 8);
        w.BitLongZero();
        w.BitLong8(99);

        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, w.ToArray(), WriteTextStream(texts)));
    }
}
