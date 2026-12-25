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

    /// <summary>
    /// 合成 AC1018 V5 TCH_WALL 主数据流：ver=5 → d8/d10 → tbf=3（2 个计数 0）→ fieldCnt=0
    /// → own 闸 7 → 0x55 字节混淆 blob（plain 位反序 + XOR key）。
    /// </summary>
    private static byte[] BuildV5Main(double[] p1, double[] p2, double bulge, byte head = 0x0A)
    {
        var plain = new byte[0x55];
        WriteDouble(plain, 0x01, p1[0]);
        WriteDouble(plain, 0x09, p1[1]);
        WriteDouble(plain, 0x11, p1[2]);
        WriteDouble(plain, 0x19, p2[0]);
        WriteDouble(plain, 0x21, p2[1]);
        WriteDouble(plain, 0x29, p2[2]);
        WriteDouble(plain, 0x31, bulge);

        var enc = new byte[0x55];
        byte key = head;
        enc[0] = key;
        for (int i = 1; i < enc.Length; i++)
        {
            enc[i] = (byte)(((plain[i] ^ key) >> 4) | ((plain[i] ^ key) << 4));
        }

        var w = new TchTestBitWriter();
        w.Bits(5, 8);          // ver = 5
        w.BitDouble(50.0);     // d8
        w.BitDouble(10.0);     // d10
        w.Bits(3, 8);          // tbf = 3
        w.Bits(0, 8);          // tbf&1 计数 = 0
        w.Bits(0, 8);          // tbf&2 计数 = 0
        w.BitLongZero();       // fieldCnt = 0
        w.Bits(7, 8);          // own 闸 v = 7
        foreach (byte b in enc)
        {
            w.Bits(b, 8);
        }
        return w.ToArray();
    }

    /// <summary>
    /// 合成 AC1018 V6 TCH_WALL 主数据流（elec-tdbe-01 形态）：ver=6 → d8/d10 → tbf=3（计数 0）
    /// → fieldCnt=0 → 内联 XDataMap（BEGIN/END）→ own 闸 v=9 → 0x55 blob（头低 nibble=0xB，
    /// 仅 XOR key，无 nibble 交换）。
    /// </summary>
    private static byte[] BuildV6V9Main(double[] p1, double[] p2, double bulge, byte head = 0x0B)
    {
        var plain = new byte[0x55];
        WriteDouble(plain, 0x01, p1[0]);
        WriteDouble(plain, 0x09, p1[1]);
        WriteDouble(plain, 0x11, p1[2]);
        WriteDouble(plain, 0x19, p2[0]);
        WriteDouble(plain, 0x21, p2[1]);
        WriteDouble(plain, 0x29, p2[2]);
        WriteDouble(plain, 0x31, bulge);

        var enc = new byte[0x55];
        byte key = head;
        enc[0] = key;
        for (int i = 1; i < enc.Length; i++)
        {
            enc[i] = (byte)(plain[i] ^ key);
        }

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
        w.Bits(9, 8);          // own 闸 v = 9
        foreach (byte b in enc)
        {
            w.Bits(b, 8);
        }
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
    public void Decode_Rejects_BadV5Inputs()
    {
        // 空负载 / 截断
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, Array.Empty<byte>(), null));
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, new byte[] { 0x05, 0x00 }, null));
        byte[] full = BuildV5Main(new[] { 0.0, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, 0.0);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, full.Take(full.Length - 4).ToArray(), null));

        // blob 头 nibble != 0xA
        byte[] badNibble = BuildV5Main(new[] { 0.0, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, 0.0, head: 0x0B);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, badNibble, null));

        // own 闸不支持（v=10）→ null（不猜）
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

        // V6 XDataMap 首串非 BEGIN → null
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

        // 非有限坐标（p1.X = NaN）
        byte[] nanMain = BuildV5Main(new[] { double.NaN, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, 0.0);
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, nanMain, null));
    }

    [Fact]
    public void Decode_Rejects_BadAc1027Inputs()
    {
        const int y = 0xdf, xor = 0x09;
        bool v10 = false;
        byte[] goodMain = Ac1027Main(10, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25);
        byte[] goodText = WriteTextStream(Ac1027Texts(y, xor, v10, tbf: "3", bulge: "0", extraCounts: new[] { "5", "3" }));

        Assert.NotNull(TchWallGeomDecoder.Decode("OK", null, null, goodMain, goodText));

        // own 闸 v != 12
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, 17, 11, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), goodText));
        // ver 越界（须 10/11）
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(9, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), goodText));
        // prologue ver18 非法（须 17/18）
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, 16, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), goodText));
        // ver18own 非法（须 17/18）
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, 17, 12, 16, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25), goodText));
        // fieldCnt != 0
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null,
            Ac1027Main(10, 17, 12, 17, 1000.5, 0.0, 200.25, 1000.5, 0.0, 400.25, fieldCnt: 1), goodText));
        // 文本缺 END
        var noEnd = Ac1027Texts(y, xor, v10, tbf: "3", bulge: "0", extraCounts: new[] { "5", "3" });
        noEnd.Remove("TDBXDATAMAP_BLOCK_END_");
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, goodMain, WriteTextStream(noEnd)));
        // 文本垃圾（无 GUID / 无 BEGIN）
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, goodMain, WriteTextStream(new[] { "garbage" })));
        // 主数据流截断
        Assert.Null(TchWallGeomDecoder.Decode("X", null, null, goodMain.Take(4).ToArray(), goodText));
    }
}
