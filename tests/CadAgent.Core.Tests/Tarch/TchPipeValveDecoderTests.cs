using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchPipeValveDecoderTests
{
    private readonly record struct Vec(double X, double Y, double Z);

    private static void WriteBitShort(TchTestBitWriter w, long v)
    {
        if (v == 0) w.Bits(0b10, 2);
        else if (v == 256) w.Bits(0b11, 2);
        else if (v is >= 1 and <= 255) w.BitShort8(v);
        else
        {
            w.Bits(0b00, 2);
            w.Bits((ulong)(v & 0xff), 8);
            w.Bits((ulong)((v >> 8) & 0xff), 8);
        }
    }

    private static void WriteStr(TchTestBitWriter main, TchTestBitWriter? text, string s)
    {
        if (text is not null) text.Utf16Str(s);
        else main.InlineStr(Encoding.ASCII.GetBytes(s));
    }

    private static byte[] HandleBytes(params ulong[] handles)
    {
        var list = new List<byte>();
        foreach (ulong h in handles)
        {
            if (h == 0) { list.Add(0x40); }
            else if (h <= 0xFF) { list.Add(0x51); list.Add((byte)h); }
            else if (h <= 0xFFFF) { list.Add(0x52); list.Add((byte)(h >> 8)); list.Add((byte)h); }
            else
            {
                list.Add(0x54);
                list.Add((byte)(h >> 24)); list.Add((byte)(h >> 16));
                list.Add((byte)(h >> 8)); list.Add((byte)h);
            }
        }
        return list.ToArray();
    }

    private static byte[] DefaultHandles(ulong attached = 0, ulong block2d = 0x24B6, ulong block3d = 0x24BD,
        byte trailing = 0xFD)
    {
        var b = HandleBytes(attached, block2d, block3d).ToList();
        b.Add(trailing);
        return b.ToArray();
    }

    private static void DefaultFields(TchTestBitWriter m, TchTestBitWriter? t)
    {
        m.BitLong8(1);
        WriteStr(m, t, "FLANGE_STYLE");
        WriteBitShort(m, 3); // uchar
        m.Bits(1, 8);
    }

    private static (byte[] Main, byte[] Text, byte[] Handles) Build(
        bool useText = false,
        int ver = 5, double d8 = 150.0, double d10 = 0.0, int tbf = 0,
        Action<TchTestBitWriter, TchTestBitWriter?>? fields = null,
        int attachVer = 1, int attachSysType = 0,
        Vec? point = null, Vec? dir = null,
        int valveVer = 2, string sysBlock = "",
        double scaleX = 225.1666049835747, double widthBase = 1.7320508075717953,
        bool horizontalFlag = false, int quadrant = 2,
        double scaleY = 225.1666049835747, double field1c8 = 0.0,
        double flangeWidth = 0.0, double flangeDn = 0.0, bool hasFlange = false,
        byte[]? handles = null, Action<TchTestBitWriter>? tail = null)
    {
        Vec pt = point ?? new Vec(10, 20, 0);
        Vec dv = dir ?? new Vec(0, 1, 0);
        var m = new TchTestBitWriter();
        var t = useText ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (fields is not null) fields(m, t); else DefaultFields(m, t);
        m.Bits((ulong)attachVer, 8);
        m.Bits((ulong)attachSysType, 8);
        m.BitDouble(pt.X); m.BitDouble(pt.Y); m.BitDouble(pt.Z);
        m.BitDouble(dv.X); m.BitDouble(dv.Y); m.BitDouble(dv.Z);
        m.Bits((ulong)valveVer, 8);
        WriteStr(m, t, sysBlock);
        m.BitDouble(scaleX);
        m.BitDouble(widthBase);
        m.Bit(horizontalFlag);
        m.Bits((ulong)quadrant, 8);
        m.BitDouble(scaleY); m.BitDouble(field1c8); m.BitDouble(flangeWidth); m.BitDouble(flangeDn);
        m.Bit(hasFlange);
        tail?.Invoke(m);
        return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>(), handles ?? DefaultHandles());
    }

    [Fact]
    public void Decode_DefaultInline_ValveMarkerAndFields()
    {
        var (main, _, handles) = Build();

        TchPipeValveGeom? g = TchPipeValveDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(150.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.AttachVersion);
        Assert.Equal(0, g.AttachSysType);
        Assert.Equal(10.0, g.PointX);
        Assert.Equal(20.0, g.PointY);
        Assert.Equal(0.0, g.PointZ);
        Assert.Equal(0.0, g.DirX);
        Assert.Equal(1.0, g.DirY);
        Assert.Equal(0.0, g.DirZ);
        Assert.Equal(2, g.ValveVersion);
        Assert.Equal("", g.SysBlock);
        Assert.Equal(225.1666049835747, g.ScaleX1b8);
        Assert.Equal(1.7320508075717953, g.Width1b0);
        Assert.False(g.HorizontalFlag);
        Assert.Equal(2, g.Quadrant);
        Assert.Equal(225.1666049835747, g.ScaleY1c0);
        Assert.Equal(0.0, g.Field1c8);
        Assert.Equal(0.0, g.FlangeWidth1d8);
        Assert.Equal(0.0, g.FlangeDn1d0);
        Assert.False(g.HasFlange);
        Assert.Equal(0UL, g.AttachedPipeHandle);
        Assert.Equal(0x24B6UL, g.Block2dHandle);
        Assert.Equal(0x24BDUL, g.Block3dHandle);
        Assert.Single(g.LocationMarker);
        Assert.Equal((10.0, 20.0), g.LocationMarker[0]);
    }

    [Fact]
    public void Decode_TextStreamAndStrings_AttachVer0()
    {
        var (main, text, handles) = Build(
            useText: true, attachVer: 0, sysBlock: "SYSVAL",
            point: new Vec(1, 2, 3), dir: new Vec(0, -1, 0),
            quadrant: 3, handles: DefaultHandles(attached: 0x5D36));

        TchPipeValveGeom? g = TchPipeValveDecoder.Decode(main, text, handles);

        Assert.NotNull(g);
        Assert.Equal(0, g!.AttachVersion);
        Assert.Equal("SYSVAL", g.SysBlock);
        Assert.Equal(3, g.Quadrant);
        Assert.Equal(-1.0, g.DirY);
        Assert.Equal(0x5D36UL, g.AttachedPipeHandle);
        Assert.Equal((1.0, 2.0), g.LocationMarker[0]);
    }

    [Fact]
    public void Decode_ZeroHandles_Accepted()
    {
        var (main, _, _) = Build(handles: DefaultHandles(attached: 0, block2d: 0, block3d: 0));

        TchPipeValveGeom? g = TchPipeValveDecoder.Decode(main, null, DefaultHandles(0, 0, 0));

        Assert.NotNull(g);
        Assert.Equal(0UL, g!.AttachedPipeHandle);
        Assert.Equal(0UL, g.Block2dHandle);
        Assert.Equal(0UL, g.Block3dHandle);
    }

    [Fact]
    public void Decode_TrailingHandleByteIgnored()
    {
        var (main, _, _) = Build(handles: DefaultHandles(trailing: 0xFF));

        Assert.NotNull(TchPipeValveDecoder.Decode(main, null, DefaultHandles(trailing: 0xFF)));
    }

    public static IEnumerable<object[]> BadVersions => new[]
    {
        new object[] { 0 }, new object[] { 4 }, new object[] { 6 }, new object[] { 255 },
    };

    [Theory]
    [MemberData(nameof(BadVersions))]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, _, handles) = Build(ver: ver);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfFlags_FailClosed(int tbf)
    {
        var (main, _, handles) = Build(tbf: tbf);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_NullEmptyOrMissingHandleStream_FailClosed()
    {
        var (main, _, handles) = Build();
        Assert.Null(TchPipeValveDecoder.Decode(null, null, handles));
        Assert.Null(TchPipeValveDecoder.Decode(Array.Empty<byte>(), null, handles));
        Assert.Null(TchPipeValveDecoder.Decode(main, null, null));
        Assert.Null(TchPipeValveDecoder.Decode(main, null, Array.Empty<byte>()));
        Assert.Null(TchPipeValveDecoder.Decode(main, null, new byte[] { 0x51, 0x06, 0x52, 0x24 }));
        Assert.Null(TchPipeValveDecoder.Decode(main, null, new byte[] { 0xE1, 0x00, 0x40, 0x40 }));
    }

    [Fact]
    public void Decode_Truncated_AroundEveryField_FailClosed()
    {
        var (main, _, handles) = Build();
        foreach (int len in new[] { 1, 5, 20, 60, 100, 120, main.Length - 1 })
        {
            if (len <= 0 || len >= main.Length) continue;
            Assert.Null(TchPipeValveDecoder.Decode(main[..len], null, handles));
        }
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoubles_FailClosed()
    {
        Assert.Null(TchPipeValveDecoder.Decode(Build(d8: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(d8: double.PositiveInfinity).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(d10: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(d10: double.NegativeInfinity).Main, null, DefaultHandles()));
    }

    [Fact]
    public void Decode_InvalidEntityFieldType_FailClosed()
    {
        var (main, _, handles) = Build(fields: (m, _) =>
        {
            m.BitLong8(1);
            m.InlineStr(Encoding.ASCII.GetBytes("BAD"));
            WriteBitShort(m, 99);
        });
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_AttachVersionUnsupported_FailClosed(int attachVer)
    {
        var (main, _, handles) = Build(attachVer: attachVer);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    public void Decode_AttachSysTypeNonZero_FailClosed(int sysType)
    {
        var (main, _, handles) = Build(attachSysType: sysType);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_NonFinitePointOrDir_FailClosed()
    {
        foreach (Vec bad in new[]
        {
            new Vec(double.NaN, 0, 0), new Vec(0, double.PositiveInfinity, 0), new Vec(0, 0, double.NegativeInfinity),
        })
        {
            Assert.Null(TchPipeValveDecoder.Decode(Build(point: bad).Main, null, DefaultHandles()));
            Assert.Null(TchPipeValveDecoder.Decode(Build(dir: bad).Main, null, DefaultHandles()));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(255)]
    public void Decode_ValveVersionUnsupported_FailClosed(int valveVer)
    {
        var (main, _, handles) = Build(valveVer: valveVer);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_NonFiniteOrNegativeScalars_FailClosed()
    {
        Assert.Null(TchPipeValveDecoder.Decode(Build(scaleX: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(scaleX: -1).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(widthBase: double.PositiveInfinity).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(widthBase: -1).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(scaleY: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(scaleY: -1).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(field1c8: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(field1c8: -1).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(flangeWidth: double.PositiveInfinity).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(flangeWidth: -1).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(flangeDn: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchPipeValveDecoder.Decode(Build(flangeDn: -1).Main, null, DefaultHandles()));
    }

    [Fact]
    public void Decode_HorizontalFlagSet_FailClosed()
    {
        var (main, _, handles) = Build(horizontalFlag: true);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(255)]
    public void Decode_QuadrantOutOfRange_FailClosed(int quadrant)
    {
        var (main, _, handles) = Build(quadrant: quadrant);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_HasFlangeSet_FailClosed()
    {
        var (main, _, handles) = Build(hasFlange: true);
        Assert.Null(TchPipeValveDecoder.Decode(main, null, handles));
    }
}
