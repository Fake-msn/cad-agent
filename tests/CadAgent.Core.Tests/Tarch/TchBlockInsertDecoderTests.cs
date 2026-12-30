using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchBlockInsertDecoderTests
{
    private const string Guid0 = "{00000000-0000-0000-0000-000000000000}";
    private const string Guid2 = "{11111111-1111-1111-1111-111111111111}";
    private const int KeyV8 = 0x11;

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

    private static void WithDefault(
        TchTestBitWriter w, int sel, double def, byte[]? patch = null, double? raw = null)
    {
        w.Bits((ulong)sel, 2);
        switch (sel)
        {
            case 1:
                byte[] p1 = patch ?? new byte[4];
                for (int i = 0; i < 4; i++) w.Bits(p1[i], 8);
                break;
            case 2:
                byte[] p2 = patch ?? new byte[6];
                w.Bits(p2[4], 8);
                w.Bits(p2[5], 8);
                for (int i = 0; i < 4; i++) w.Bits(p2[i], 8);
                break;
            case 3:
                w.RawDouble(raw ?? def);
                break;
        }
    }

    private static (byte[] Main, byte[] Text, byte[] Handles) Build(
        double ix = 100.0,
        double iy = 200.0,
        double iz = 0.0,
        int scaleFlags = 0,
        double sx = 1.0,
        int ySel = 3,
        double sy = -1.0,
        int zSel = 0,
        double sz = 1.0,
        double rot = 0.0,
        double nx = 0.0,
        double ny = 0.0,
        double nz = 1.0,
        bool hasAtts = false,
        int ownVer = 4,
        int mask = 0,
        int entVer = 10,
        int key = KeyV8,
        string guid1 = Guid0,
        string d8 = "50",
        string d10 = "0",
        string tbf = "1",
        string count = "5",
        int entityFields = 0,
        string xdmBegin = "TDBXDATAMAP_BLOCK_BEGIN_",
        string xdmEnd = "TDBXDATAMAP_BLOCK_END_",
        string guid2 = Guid2,
        string tail = "0",
        byte[]? handles = null,
        bool badSelectorAtInsert = false)
    {
        var m = new TchTestBitWriter();
        if (badSelectorAtInsert)
        {
            m.Bits(0b11, 2);
            return (m.ToArray(), Array.Empty<byte>(), handles ?? HandleBytes(0x1176, 0));
        }
        m.BitDouble(ix);
        m.BitDouble(iy);
        m.BitDouble(iz);
        m.Bits((ulong)scaleFlags, 2);
        if (scaleFlags == 0)
        {
            m.RawDouble(sx);
            WithDefault(m, ySel, sx, raw: sy);
            WithDefault(m, zSel, sx, raw: sz);
        }
        else if (scaleFlags == 2)
        {
            m.RawDouble(sx);
        }
        m.BitDouble(rot);
        m.BitDouble(nx);
        m.BitDouble(ny);
        m.BitDouble(nz);
        m.Bit(hasAtts);
        m.Bits((ulong)ownVer, 8);
        m.Bits((ulong)mask, 8);
        m.Bits((ulong)entVer, 8);
        m.Bits((ulong)key, 8);
        if (entityFields == 0) m.BitLongZero(); else m.BitLong8((byte)entityFields);

        var t = new TchTestBitWriter();
        t.Utf16Str(guid1);
        t.Utf16Str(Enc(d8));
        t.Utf16Str(Enc(d10));
        t.Utf16Str(Enc(tbf));
        t.Utf16Str(Enc(count));
        t.Utf16Str(xdmBegin);
        t.Utf16Str(xdmEnd);
        t.Utf16Str(guid2);
        t.Utf16Str(Enc(tail));
        return (m.ToArray(), t.ToArray(), handles ?? HandleBytes(0x1176, 0));
    }

    [Fact]
    public void Decode_ObservedLayout_AllFields()
    {
        var (main, text, handles) = Build(rot: Math.PI / 2);
        TchBlockInsertGeom? g = TchBlockInsertDecoder.Decode(main, text, handles);

        Assert.NotNull(g);
        Assert.Equal(4, g!.Version);
        Assert.Equal(0, g.MaskFlags);
        Assert.Equal(10, g.EntityBaseVersion);
        Assert.Equal(0x11, g.KeyVersion);
        Assert.Equal(50.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.TbfFlags);
        Assert.Equal(Guid0, g.LayoutGuid);
        Assert.Equal(Guid2, g.BaseGuid);
        Assert.Equal(100.0, g.InsertX);
        Assert.Equal(200.0, g.InsertY);
        Assert.Equal(0.0, g.InsertZ);
        Assert.Equal(0, g.ScaleDataFlags);
        Assert.Equal(1.0, g.ScaleX);
        Assert.Equal(-1.0, g.ScaleY);
        Assert.Equal(1.0, g.ScaleZ);
        Assert.Equal(Math.PI / 2, g.RotationRad, 12);
        Assert.Equal((0.0, 0.0, 1.0), (g.NormalX, g.NormalY, g.NormalZ));
        Assert.False(g.HasAttributes);
        Assert.Equal(0x1176UL, g.BlockTableHandle);
        Assert.Equal(0UL, g.Block2dHandle);
        Assert.Single(g.InsertMarker);
        Assert.Equal((100.0, 200.0), g.InsertMarker[0]);
    }

    [Fact]
    public void Decode_ScaleFlags2_UniformScale()
    {
        var (main, text, handles) = Build(scaleFlags: 2, sx: 2.5);
        TchBlockInsertGeom? g = TchBlockInsertDecoder.Decode(main, text, handles);
        Assert.NotNull(g);
        Assert.Equal(2, g!.ScaleDataFlags);
        Assert.Equal(2.5, g.ScaleX);
        Assert.Equal(2.5, g.ScaleY);
        Assert.Equal(2.5, g.ScaleZ);
    }

    [Fact]
    public void Decode_WithDefault_4ByteAnd6BytePatch()
    {
        // 手工构造：XScale raw 1.0；Y=WithDefault def=1.0 sel=1 补 4 字节 [01,00,00,00] → 1+1ulp；
        // Z=WithDefault def=1.0 sel=2 补 [00,00,00,00,11,22]（字节 4/5=11/22）→ 1.008316993713379。
        var m = new TchTestBitWriter();
        m.BitDouble(10.0); m.BitDouble(20.0); m.BitDouble(0.0);
        m.Bits(0, 2);
        m.RawDouble(1.0);
        WithDefault(m, 1, 1.0, patch: new byte[] { 1, 0, 0, 0 });
        WithDefault(m, 2, 1.0, patch: new byte[] { 0, 0, 0, 0, 0x11, 0x22 });
        m.BitDouble(0.0);
        m.BitDouble(0.0); m.BitDouble(0.0); m.BitDouble(1.0);
        m.Bit(false);
        m.Bits(4, 8); m.Bits(0, 8); m.Bits(10, 8); m.Bits(0x11, 8); m.BitLongZero();
        var t = new TchTestBitWriter();
        t.Utf16Str(Guid0); t.Utf16Str(Enc("50")); t.Utf16Str(Enc("0")); t.Utf16Str(Enc("1"));
        t.Utf16Str(Enc("5")); t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_"); t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2); t.Utf16Str(Enc("0"));

        TchBlockInsertGeom? g = TchBlockInsertDecoder.Decode(m.ToArray(), t.ToArray(), HandleBytes(0x1176, 0));

        Assert.NotNull(g);
        Assert.Equal(1.0, g!.ScaleX);
        Assert.Equal(1.0000000000000002, g.ScaleY);
        Assert.Equal(1.008316993713379, g.ScaleZ);
    }

    [Fact]
    public void Decode_NullEmptyOrMissingInputs_FailClosed()
    {
        var (main, text, handles) = Build();
        Assert.Null(TchBlockInsertDecoder.Decode(null, text, handles));
        Assert.Null(TchBlockInsertDecoder.Decode(Array.Empty<byte>(), text, handles));
        Assert.Null(TchBlockInsertDecoder.Decode(main, null, handles));
        Assert.Null(TchBlockInsertDecoder.Decode(main, Array.Empty<byte>(), handles));
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, null));
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, Array.Empty<byte>()));
    }

    [Fact]
    public void Decode_TruncatedMain_FailClosed()
    {
        var (main, text, handles) = Build();
        Assert.Null(TchBlockInsertDecoder.Decode(main[..2], text, handles));
    }

    [Fact]
    public void Decode_InsertPointStrictSelector3_FailClosed()
    {
        var (main, text, handles) = Build(badSelectorAtInsert: true);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(double.NaN, 200.0, 0.0)]
    [InlineData(100.0, double.NaN, 0.0)]
    [InlineData(100.0, 200.0, double.PositiveInfinity)]
    public void Decode_NonFiniteInsertPoint_FailClosed(double ix, double iy, double iz)
    {
        var (main, text, handles) = Build(ix: ix, iy: iy, iz: iz);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Decode_ScaleFlagsUnobserved_FailClosed(int scaleFlags)
    {
        var (main, text, handles) = Build(scaleFlags: scaleFlags);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_NonFiniteScales_FailClosed()
    {
        var (m1, t1, h1) = Build(scaleFlags: 0, sx: double.NaN);
        Assert.Null(TchBlockInsertDecoder.Decode(m1, t1, h1));
        var (m2, t2, h2) = Build(scaleFlags: 0, sx: 1.0, ySel: 3, sy: double.NaN);
        Assert.Null(TchBlockInsertDecoder.Decode(m2, t2, h2));
        var (m3, t3, h3) = Build(scaleFlags: 2, sx: double.PositiveInfinity);
        Assert.Null(TchBlockInsertDecoder.Decode(m3, t3, h3));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_NonFiniteRotation_FailClosed(double rot)
    {
        var (main, text, handles) = Build(rot: rot);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(0.0, 1.0, 0.0)]
    [InlineData(0.0, 0.0, -1.0)]
    [InlineData(1.0, 0.0, 0.0)]
    [InlineData(double.NaN, 0.0, 1.0)]
    public void Decode_ExtrusionNotUnitZ_FailClosed(double nx, double ny, double nz)
    {
        var (main, text, handles) = Build(nx: nx, ny: ny, nz: nz);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_HasAttributes_FailClosed()
    {
        var (main, text, handles) = Build(hasAtts: true);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(255)]
    public void Decode_OwnVersionUnsupported_FailClosed(int ownVer)
    {
        var (main, text, handles) = Build(ownVer: ownVer);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(255)]
    public void Decode_MaskFlagsUnobserved_FailClosed(int mask)
    {
        var (main, text, handles) = Build(mask: mask);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_HandleStreamTruncatedOrBadForm_FailClosed()
    {
        var (main, text, _) = Build();
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, HandleBytes(0x1176))); // 缺 own 硬指针
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, new byte[] { 0xF0, 0x50 }));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(11)]
    public void Decode_EntityBaseVersionUnsupported_FailClosed(int entVer)
    {
        var (main, text, handles) = Build(entVer: entVer);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x12)]
    public void Decode_KeyVersionUnsupported_FailClosed(int key)
    {
        var (main, text, handles) = Build(key: key);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("{x")]
    [InlineData("{000x0000-0000-0000-0000-000000000000}")]
    public void Decode_InvalidLayoutGuid_FailClosed(string guid)
    {
        var (main, text, handles) = Build(guid1: guid);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_InvalidBaseGuid_FailClosed()
    {
        var (main, text, handles) = Build(guid2: "not-a-guid");
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("1e400")]
    public void Decode_CorruptOrNonFiniteHeaderDoubles_FailClosed(string plain)
    {
        var (m1, t1, h1) = Build(d8: plain);
        Assert.Null(TchBlockInsertDecoder.Decode(m1, t1, h1));
        var (m2, t2, h2) = Build(d10: plain);
        Assert.Null(TchBlockInsertDecoder.Decode(m2, t2, h2));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("2")]
    public void Decode_TbfUnobserved_FailClosed(string tbf)
    {
        var (main, text, handles) = Build(tbf: tbf);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("4")]
    [InlineData("6")]
    [InlineData("2.5")]
    public void Decode_TbfListCountNotFive_FailClosed(string count)
    {
        var (main, text, handles) = Build(count: count);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_EntityFieldsNonZero_FailClosed()
    {
        var (main, text, handles) = Build(entityFields: 1);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_NonEmptyXDataMap_FailClosed()
    {
        var (main, text, handles) = Build(xdmEnd: "T20V9_key");
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("NaN")]
    [InlineData("abc")]
    public void Decode_TrailingByteNonZeroOrCorrupt_FailClosed(string tail)
    {
        var (main, text, handles) = Build(tail: tail);
        Assert.Null(TchBlockInsertDecoder.Decode(main, text, handles));
    }
}
