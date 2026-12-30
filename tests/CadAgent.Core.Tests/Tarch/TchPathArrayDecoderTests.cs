using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchPathArrayDecoderTests
{
    private const string Guid0 = "{00000000-0000-0000-0000-000000000000}";
    private const string Guid100 = "{00010000-0000-0000-0000-000000000000}";
    private const string Guid2 = "{11111111-1111-1111-1111-111111111111}";

    // TgDataEncrypt 逆变换（镜像 TchEncDim2DecoderTests.Encode；keyVer==0x11 对应 v10=false）。
    private static string Enc(string plain, int y = 0xdf, int xor = 0x09)
    {
        string t = "A" + plain[0] + 'Z' + plain.Substring(1);
        var chars = new char[t.Length * 2];
        for (int i = 0; i < t.Length; i++)
        {
            int w = t[i] ^ xor;
            chars[i * 2] = (char)((w / 26) + y);
            chars[(i * 2) + 1] = (char)((w % 26) + y);
        }
        return new string(chars);
    }

    private static byte[] HandleBytes(params ulong[] handles)
    {
        var list = new List<byte>();
        foreach (ulong h in handles)
        {
            if (h == 0) list.Add(0x50);
            else if (h <= 0xFF) { list.Add(0x51); list.Add((byte)h); }
            else if (h <= 0xFFFF)
            {
                list.Add(0x52);
                list.Add((byte)(h >> 8));
                list.Add((byte)h);
            }
            else
            {
                list.Add(0x54);
                list.Add((byte)(h >> 24));
                list.Add((byte)(h >> 16));
                list.Add((byte)(h >> 8));
                list.Add((byte)h);
            }
        }
        return list.ToArray();
    }

    private static void WriteCount(TchTestBitWriter w, long n)
    {
        w.Bits(0b00, 2);
        w.U16Le((ushort)n);
    }

    private static void WriteLegacyVertex(TchTestBitWriter w, double x, double y, double z, double bulge)
    {
        w.BitDouble(x);
        w.BitDouble(y);
        w.BitDouble(z);
        w.BitDouble(bulge);
    }

    // —— legacy ver=5（内联；TEntityBase ver5 + TDbPolyCurveEnt own=0 + TDbPolyPathArray own=2）——
    private static (byte[] Main, byte[] Handles) BuildLegacy(
        int ver = 5,
        double d8 = 500.0,
        double d10 = 0.0,
        int tbf = 1,
        int tbfCount = 0,
        int entityFields = 0,
        int polyOwn = 0,
        (double X, double Y, double Z, double Bulge)[]? verts = null,
        bool flag = false,
        double vx = 0.0,
        double vy = 0.0,
        double vz = 1.0,
        int arrOwn = 2,
        double d208 = 0.3,
        int flags218 = 8,
        double d210 = 1.0,
        byte[]? handles = null,
        bool badSelectorAtVertex = false,
        bool truncateAt = false)
    {
        var m = new TchTestBitWriter();
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (tbf == 1) m.Bits((ulong)tbfCount, 8);
        if (entityFields == 0) m.BitLongZero(); else m.BitLong8((byte)entityFields);
        m.Bits((ulong)polyOwn, 8);
        var vs = verts ?? new[] { (0.0, 0.0, 0.0, 0.0), (100.0, 0.0, 0.0, 0.0) };
        if (badSelectorAtVertex)
        {
            m.Bits(0b11, 2);
            return (m.ToArray(), handles ?? HandleBytes(0, 0x0A4A));
        }
        WriteCount(m, vs.Length);
        foreach (var v in vs) WriteLegacyVertex(m, v.X, v.Y, v.Z, v.Bulge);
        m.Bit(flag);
        m.BitDouble(vx);
        m.BitDouble(vy);
        m.BitDouble(vz);
        m.Bits((ulong)arrOwn, 8);
        m.BitDouble(d208);
        m.Bits((ulong)flags218, 8);
        m.BitDouble(d210);
        return (m.ToArray(), handles ?? HandleBytes(0, 0x0A4A));
    }

    // —— stream ver=10（TEntityBase ver10 key=0x11 + TDbPolyCurveEnt own=1 + TDbPolyPathArray own=3）——
    private static (byte[] Main, byte[] Text, byte[] Handles) BuildStream(
        int ver = 10,
        int ver18 = 0x11,
        string guid1 = Guid0,
        string d8 = "50",
        string d10 = "0",
        string tbf = "1",
        string spCount = "5",
        int entityFields = 0,
        string xdmBegin = "TDBXDATAMAP_BLOCK_BEGIN_",
        string xdmEnd = "TDBXDATAMAP_BLOCK_END_",
        string guid2 = Guid2,
        string tail = "0",
        int polyOwn = 1,
        int own18 = 0x11,
        // 流内序 (A,B,C)=(Y,Z,X) 顶点；Bulge 为明文。
        (double A, double B, double C, double Bulge)[]? verts = null,
        string flag = "0",
        (double A, double B, double C)? vector = null,
        int arrOwn = 3,
        int arrOwn18 = 0x11,
        string d208 = "120",
        string flags218 = "0",
        string d210 = "1",
        string count = "2",
        byte[]? handles = null,
        bool badSelectorAtPoint = false)
    {
        var m = new TchTestBitWriter();
        m.Bits((ulong)ver, 8);
        m.Bits((ulong)ver18, 8);
        if (entityFields == 0) m.BitLongZero(); else m.BitLong8((byte)entityFields);
        m.Bits((ulong)polyOwn, 8);
        m.Bits((ulong)own18, 8);
        var vs = verts ?? new[] { (0.0, 0.0, 0.0, 0.0), (0.0, 0.0, 100.0, 0.0) };
        if (badSelectorAtPoint)
        {
            m.Bits(0b11, 2);
            return (m.ToArray(), Array.Empty<byte>(), handles ?? HandleBytes(0, 0x26BA));
        }
        foreach (var v in vs)
        {
            m.BitDouble(v.A);
            m.BitDouble(v.B);
            m.BitDouble(v.C);
        }
        var vec = vector ?? (0.0, 1.0, 0.0);
        m.BitDouble(vec.A);
        m.BitDouble(vec.B);
        m.BitDouble(vec.C);
        m.Bits((ulong)arrOwn, 8);
        m.Bits((ulong)arrOwn18, 8);

        int y = guid1 == Guid100 ? 0xc6 : 0xdf;
        var t = new TchTestBitWriter();
        t.Utf16Str(guid1);
        t.Utf16Str(Enc(d8, y));
        t.Utf16Str(Enc(d10, y));
        t.Utf16Str(Enc(tbf, y));
        t.Utf16Str(Enc(spCount, y));
        t.Utf16Str(xdmBegin);
        t.Utf16Str(xdmEnd);
        t.Utf16Str(guid2);
        t.Utf16Str(Enc(tail, y));
        t.Utf16Str(Enc(count, y));
        foreach (var v in vs) t.Utf16Str(Enc(v.Bulge.ToString("R", System.Globalization.CultureInfo.InvariantCulture), y));
        t.Utf16Str(Enc(flag, y));
        t.Utf16Str(Enc(d208, y));
        t.Utf16Str(Enc(flags218, y));
        t.Utf16Str(Enc(d210, y));
        return (m.ToArray(), t.ToArray(), handles ?? HandleBytes(0, 0x26BA));
    }

    // ===================== 正向 =====================

    [Fact]
    public void Decode_LegacyV5_StraightPath_AllFields()
    {
        var (main, handles) = BuildLegacy();
        TchPathArrayGeom? g = TchPathArrayDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(500.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.TbfFlags);
        Assert.Null(g.LayoutGuid);
        Assert.Null(g.BaseGuid);
        Assert.Equal(0, g.PolyOwner);
        Assert.Equal(0, g.PolyKeyVersion);
        Assert.Equal(2, g.ArrayOwner);
        Assert.Equal(0, g.ArrayKeyVersion);
        Assert.Equal(0UL, g.BindSoftPointer);
        Assert.Equal(0x0A4AUL, g.Block2dHandle);
        Assert.Equal(0, g.PolyFlag);
        Assert.Equal((0.0, 0.0, 1.0), (g.VectorX, g.VectorY, g.VectorZ));
        Assert.Equal(0.3, g.Field208);
        Assert.Equal(8, g.Flags218);
        Assert.Equal(1.0, g.Field210);
        Assert.Equal(2, g.Vertices.Count);
        Assert.Equal(new[] { (0.0, 0.0), (100.0, 0.0) }, g.PathPolyline);
    }

    [Fact]
    public void Decode_LegacyV5_BulgeArc_AndCompressDuplicatePoints()
    {
        // v0→v1 bulge=1（半圆），v1 与 v2 重合（Compress 去重）。
        var (main, handles) = BuildLegacy(verts: new[]
        {
            (0.0, 0.0, 0.0, 1.0), (100.0, 0.0, 0.0, 0.0), (100.0, 0.0, 0.0, 0.0),
        });
        TchPathArrayGeom? g = TchPathArrayDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(3, g!.Vertices.Count);
        Assert.True(g.PathPolyline.Count > 3);
        Assert.Equal((0.0, 0.0), g.PathPolyline[0]);
        Assert.Equal(100.0, g.PathPolyline[^1].X);
        Assert.Equal(0.0, g.PathPolyline[^1].Y);
    }

    [Fact]
    public void Decode_LegacyV5_BaseTypeFlags4Accepted()
    {
        var (main, handles) = BuildLegacy(flags218: 4);
        TchPathArrayGeom? g = TchPathArrayDecoder.Decode(main, null, handles);
        Assert.NotNull(g);
        Assert.Equal(4, g!.Flags218);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void Decode_StreamV10_ReorderPointsAndVector(int layoutKey)
    {
        bool l100 = layoutKey == 100;
        string guid = l100 ? Guid100 : Guid0;
        // 流序 (A,B,C)=(Y,Z,X)：世界 v0=(100,200,0)、v1=(300,400,0)；向量流序 (0,1,0) → 世界 (0,0,1)。
        var (main, text, handles) = BuildStream(
            guid1: guid,
            verts: new[] { (200.0, 0.0, 100.0, 0.0), (400.0, 0.0, 300.0, 0.0) },
            vector: (0.0, 1.0, 0.0));
        TchPathArrayGeom? g = TchPathArrayDecoder.Decode(main, text, handles);

        Assert.NotNull(g);
        Assert.Equal(10, g!.Version);
        Assert.Equal(50.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.TbfFlags);
        Assert.Equal(guid, g.LayoutGuid);
        Assert.Equal(Guid2, g.BaseGuid);
        Assert.Equal(1, g.PolyOwner);
        Assert.Equal(0x11, g.PolyKeyVersion);
        Assert.Equal(3, g.ArrayOwner);
        Assert.Equal(0x11, g.ArrayKeyVersion);
        Assert.Equal(0UL, g.BindSoftPointer);
        Assert.Equal(0x26BAUL, g.Block2dHandle);
        Assert.Equal((0.0, 0.0, 1.0), (g.VectorX, g.VectorY, g.VectorZ));
        Assert.Equal(120.0, g.Field208);
        Assert.Equal(0, g.Flags218);
        Assert.Equal(1.0, g.Field210);
        Assert.Equal((100.0, 200.0, 0.0, 0.0), g.Vertices[0]);
        Assert.Equal((300.0, 400.0, 0.0, 0.0), g.Vertices[1]);
        Assert.Equal(new[] { (100.0, 200.0), (300.0, 400.0) }, g.PathPolyline);
    }

    [Fact]
    public void Decode_StreamV10_Flags218_4And8Accepted()
    {
        var (m4, t4, h4) = BuildStream(flags218: "4");
        Assert.Equal(4, TchPathArrayDecoder.Decode(m4, t4, h4)!.Flags218);
        var (m8, t8, h8) = BuildStream(flags218: "8");
        Assert.Equal(8, TchPathArrayDecoder.Decode(m8, t8, h8)!.Flags218);
    }

    // ===================== 负向：容器/输入 =====================

    [Fact]
    public void Decode_NullEmptyOrMissingInputs_FailClosed()
    {
        var (main, handles) = BuildLegacy();
        var (sm, st, sh) = BuildStream();

        Assert.Null(TchPathArrayDecoder.Decode(null, null, handles));
        Assert.Null(TchPathArrayDecoder.Decode(Array.Empty<byte>(), null, handles));
        Assert.Null(TchPathArrayDecoder.Decode(main, null, null));
        Assert.Null(TchPathArrayDecoder.Decode(main, null, Array.Empty<byte>()));
        Assert.Null(TchPathArrayDecoder.Decode(sm, null, sh));            // ver10 缺文本流
        Assert.Null(TchPathArrayDecoder.Decode(sm, Array.Empty<byte>(), sh));
        Assert.Null(TchPathArrayDecoder.Decode(sm, st, null));            // ver10 缺句柄流
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, handles) = BuildLegacy(ver: ver);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_TruncatedMain_FailClosed()
    {
        var (main, handles) = BuildLegacy();
        Assert.Null(TchPathArrayDecoder.Decode(main[..3], null, handles));
        var (sm, st, sh) = BuildStream();
        Assert.Null(TchPathArrayDecoder.Decode(sm[..4], st, sh));
    }

    [Fact]
    public void Decode_HandleStreamTruncatedOrBadForm_FailClosed()
    {
        var (main, _) = BuildLegacy();
        // 仅 1 个句柄（缺硬指针）
        Assert.Null(TchPathArrayDecoder.Decode(main, null, HandleBytes(0)));
        // 首句柄非法 form（code 0xF）
        Assert.Null(TchPathArrayDecoder.Decode(main, null, new byte[] { 0xF0, 0x50 }));
        var (sm, st, _) = BuildStream();
        Assert.Null(TchPathArrayDecoder.Decode(sm, st, HandleBytes(0)));
        Assert.Null(TchPathArrayDecoder.Decode(sm, st, new byte[] { 0xF0, 0x50 }));
    }

    // ===================== 负向：legacy =====================

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Decode_LegacyTbfUnobserved_FailClosed(int tbf)
    {
        var (main, handles) = BuildLegacy(tbf: tbf);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_LegacyTbfListNonZero_FailClosed()
    {
        var (main, handles) = BuildLegacy(tbfCount: 1);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_LegacyEntityFieldsNonZero_FailClosed()
    {
        var (main, handles) = BuildLegacy(entityFields: 1);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(double.NaN, 0.0)]
    [InlineData(double.PositiveInfinity, 0.0)]
    [InlineData(0.0, double.NaN)]
    [InlineData(0.0, double.NegativeInfinity)]
    public void Decode_LegacyNonFiniteHeaderDoubles_FailClosed(double d8, double d10)
    {
        var (main, handles) = BuildLegacy(d8: d8, d10: d10);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Decode_LegacyPolyOwnUnsupported_FailClosed(int polyOwn)
    {
        var (main, handles) = BuildLegacy(polyOwn: polyOwn);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_LegacyVertexCountOutOfRange_FailClosed()
    {
        // count=0/1 走 BuildLegacy 空/单点；count=1025 直接改计数。
        var (m0, h0) = BuildLegacy(verts: Array.Empty<(double, double, double, double)>());
        Assert.Null(TchPathArrayDecoder.Decode(m0, null, h0));
        var (m1, h1) = BuildLegacy(verts: new[] { (0.0, 0.0, 0.0, 0.0) });
        Assert.Null(TchPathArrayDecoder.Decode(m1, null, h1));
        var (mBig, hBig) = BuildLegacy(verts: new[] { (0.0, 0.0, 0.0, 0.0), (1.0, 0.0, 0.0, 0.0) });
        // 在 polyOwn 字节后改写计数字段为 1025：重建同构前缀。
        var w = new TchTestBitWriter();
        w.Bits(5, 8); w.BitDouble(500.0); w.BitDouble(0.0); w.Bits(1, 8); w.Bits(0, 8);
        w.BitLongZero(); w.Bits(0, 8); WriteCount(w, 1025);
        Assert.Null(TchPathArrayDecoder.Decode(w.ToArray(), null, HandleBytes(0, 0x0A4A)));
    }

    [Fact]
    public void Decode_LegacyNonFiniteVertex_FailClosed()
    {
        var (main, handles) = BuildLegacy(verts: new[]
        {
            (double.NaN, 0.0, 0.0, 0.0), (100.0, 0.0, 0.0, 0.0),
        });
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
        var (main2, handles2) = BuildLegacy(verts: new[]
        {
            (0.0, 0.0, 0.0, double.PositiveInfinity), (100.0, 0.0, 0.0, 0.0),
        });
        Assert.Null(TchPathArrayDecoder.Decode(main2, null, handles2));
    }

    [Fact]
    public void Decode_LegacyStrictBitDoubleSelector3_FailClosed()
    {
        var (main, handles) = BuildLegacy(badSelectorAtVertex: true);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_LegacyClosedFlag_FailClosed()
    {
        var (main, handles) = BuildLegacy(flag: true);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(0.0, 0.0, 2.0)]
    [InlineData(0.0, 1.0, 0.0)]
    [InlineData(1.0, 0.0, 0.0)]
    [InlineData(double.NaN, 0.0, 1.0)]
    public void Decode_LegacyVectorNotUnitZ_FailClosed(double vx, double vy, double vz)
    {
        var (main, handles) = BuildLegacy(vx: vx, vy: vy, vz: vz);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Decode_LegacyArrayOwnUnsupported_FailClosed(int arrOwn)
    {
        var (main, handles) = BuildLegacy(arrOwn: arrOwn);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(255)]
    public void Decode_LegacyFlags218Unobserved_FailClosed(int flags218)
    {
        var (main, handles) = BuildLegacy(flags218: flags218);
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_LegacyNonFiniteTailDoubles_FailClosed()
    {
        var (m1, h1) = BuildLegacy(d208: double.NaN);
        Assert.Null(TchPathArrayDecoder.Decode(m1, null, h1));
        var (m2, h2) = BuildLegacy(d210: double.PositiveInfinity);
        Assert.Null(TchPathArrayDecoder.Decode(m2, null, h2));
    }

    [Fact]
    public void Decode_OpenLastVertexBulgeNonZero_FailClosed()
    {
        var (main, handles) = BuildLegacy(verts: new[]
        {
            (0.0, 0.0, 0.0, 0.0), (100.0, 0.0, 0.0, 0.5),
        });
        Assert.Null(TchPathArrayDecoder.Decode(main, null, handles));
    }

    // ===================== 负向：stream =====================

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x12)]
    public void Decode_StreamVer18Unsupported_FailClosed(int ver18)
    {
        var (main, text, handles) = BuildStream(ver18: ver18);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("not-guid")]
    [InlineData("{x")]
    [InlineData("{000x0000-0000-0000-0000-000000000000}")]
    public void Decode_StreamInvalidLayoutGuid_FailClosed(string guid)
    {
        var (main, text, handles) = BuildStream(guid1: guid);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_StreamInvalidBaseGuid_FailClosed()
    {
        var (main, text, handles) = BuildStream(guid2: "not-a-guid");
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("2")]
    public void Decode_StreamTbfUnobserved_FailClosed(string tbf)
    {
        var (main, text, handles) = BuildStream(tbf: tbf);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("4")]
    [InlineData("6")]
    public void Decode_StreamTbfListCountNotFive_FailClosed(string spCount)
    {
        var (main, text, handles) = BuildStream(spCount: spCount);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_StreamEntityFieldsNonZero_FailClosed()
    {
        var (main, text, handles) = BuildStream(entityFields: 1);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_StreamNonEmptyXDataMap_FailClosed()
    {
        var (main, text, handles) = BuildStream(xdmEnd: "T20V9_key");
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("NaN")]
    [InlineData("abc")]
    public void Decode_StreamTrailingByteNonZeroOrCorrupt_FailClosed(string tail)
    {
        var (main, text, handles) = BuildStream(tail: tail);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("1e400")]
    [InlineData("abc")]
    public void Decode_StreamCorruptOrNonFiniteHeaderDouble_FailClosed(string plain)
    {
        var (m1, t1, h1) = BuildStream(d8: plain);
        Assert.Null(TchPathArrayDecoder.Decode(m1, t1, h1));
        var (m2, t2, h2) = BuildStream(d10: plain);
        Assert.Null(TchPathArrayDecoder.Decode(m2, t2, h2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Decode_StreamPolyOwnUnsupported_FailClosed(int polyOwn)
    {
        var (main, text, handles) = BuildStream(polyOwn: polyOwn);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x12)]
    public void Decode_StreamOwn18Unsupported_FailClosed(int own18)
    {
        var (main, text, handles) = BuildStream(own18: own18);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_StreamPointSelector3_FailClosed()
    {
        var (main, text, handles) = BuildStream(badSelectorAtPoint: true);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_StreamNonFinitePoint_FailClosed()
    {
        var (main, text, handles) = BuildStream(verts: new[]
        {
            (double.NaN, 0.0, 0.0, 0.0), (0.0, 0.0, 100.0, 0.0),
        });
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("0.5")]
    [InlineData("1025")]
    [InlineData("NaN")]
    public void Decode_StreamCountOrFlagOutOfRange_FailClosed(string count)
    {
        var (main, text, handles) = BuildStream(count: count);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("NaN")]
    public void Decode_StreamClosedOrNonBoolFlag_FailClosed(string flag)
    {
        var (main, text, handles) = BuildStream(flag: flag);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_StreamNonFiniteBulge_FailClosed()
    {
        var (main, text, handles) = BuildStream(verts: new[]
        {
            (0.0, 0.0, 0.0, double.NaN), (0.0, 0.0, 100.0, 0.0),
        });
        // NaN 经 "NaN" 文本往返。
        var (m2, t2, h2) = BuildStreamWithRawBulge("NaN");
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
        Assert.Null(TchPathArrayDecoder.Decode(m2, t2, h2));
    }

    private static (byte[] Main, byte[] Text, byte[] Handles) BuildStreamWithRawBulge(string bulgePlain)
    {
        // 手工按 BuildStream 结构改写首顶点 bulge 明文。
        var m = new TchTestBitWriter();
        m.Bits(10, 8); m.Bits(0x11, 8); m.BitLongZero(); m.Bits(1, 8); m.Bits(0x11, 8);
        m.BitDouble(0.0); m.BitDouble(0.0); m.BitDouble(0.0);
        m.BitDouble(0.0); m.BitDouble(0.0); m.BitDouble(100.0);
        m.BitDouble(0.0); m.BitDouble(1.0); m.BitDouble(0.0);
        m.Bits(3, 8); m.Bits(0x11, 8);
        var t = new TchTestBitWriter();
        t.Utf16Str(Guid0);
        t.Utf16Str(Enc("50")); t.Utf16Str(Enc("0")); t.Utf16Str(Enc("1")); t.Utf16Str(Enc("5"));
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_"); t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2); t.Utf16Str(Enc("0"));
        t.Utf16Str(Enc("2"));
        t.Utf16Str(Enc(bulgePlain)); t.Utf16Str(Enc("0"));
        t.Utf16Str(Enc("0"));
        t.Utf16Str(Enc("120")); t.Utf16Str(Enc("0")); t.Utf16Str(Enc("1"));
        return (m.ToArray(), t.ToArray(), HandleBytes(0, 0x26BA));
    }

    [Theory]
    [InlineData(0.0, 0.0, 2.0)]
    [InlineData(1.0, 0.0, 0.0)]
    [InlineData(0.0, 0.0, 0.0)]
    [InlineData(double.NaN, 1.0, 0.0)]
    public void Decode_StreamVectorNotUnitZ_FailClosed(double vx, double vy, double vz)
    {
        // 流序 (A,B,C) 经重排 → 世界 (C,A,B)；构造使世界向量不是 (0,0,1)。
        var (main, text, handles) = BuildStream(vector: (vx, vy, vz));
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Decode_StreamArrayOwnUnsupported_FailClosed(int arrOwn)
    {
        var (main, text, handles) = BuildStream(arrOwn: arrOwn);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x12)]
    public void Decode_StreamArrayOwn18Unsupported_FailClosed(int arrOwn18)
    {
        var (main, text, handles) = BuildStream(arrOwn18: arrOwn18);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("16")]
    [InlineData("255")]
    public void Decode_StreamFlags218Unobserved_FailClosed(string flags218)
    {
        var (main, text, handles) = BuildStream(flags218: flags218);
        Assert.Null(TchPathArrayDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("1e400")]
    [InlineData("abc")]
    public void Decode_StreamNonFiniteField208Or210_FailClosed(string plain)
    {
        var (m1, t1, h1) = BuildStream(d208: plain);
        Assert.Null(TchPathArrayDecoder.Decode(m1, t1, h1));
        var (m2, t2, h2) = BuildStream(d210: plain);
        Assert.Null(TchPathArrayDecoder.Decode(m2, t2, h2));
    }
}
