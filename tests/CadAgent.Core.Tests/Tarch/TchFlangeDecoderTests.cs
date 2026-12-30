using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchFlangeDecoderTests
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

    private static byte[] DefaultHandles(ulong iface = 0x5D36, ulong layer = 0x251A, byte trailing = 0xD5)
    {
        var b = HandleBytes(iface, layer).ToList();
        b.Add(trailing);
        return b.ToArray();
    }

    private static void DefaultFields(TchTestBitWriter m, TchTestBitWriter? t)
    {
        m.BitLong8(4);
        // FLANGE_COLOR = 256 (ty 5 short)
        WriteStr(m, t, "FLANGE_COLOR");
        WriteBitShort(m, 5);
        WriteBitShort(m, 256);
        // FLANGE_SPACE = 0.0 (ty 200 double)
        WriteStr(m, t, "FLANGE_SPACE");
        WriteBitShort(m, 200);
        m.BitDouble(0.0);
        // SPEC_FITING = false (ty 0 bool)
        WriteStr(m, t, "SPEC_FITING");
        WriteBitShort(m, 0);
        m.Bit(false);
        // WELDLINE_COLOR = 256 (ty 5 short)
        WriteStr(m, t, "WELDLINE_COLOR");
        WriteBitShort(m, 5);
        WriteBitShort(m, 256);
    }

    private static (byte[] Main, byte[] Text, byte[] Handles) Build(
        bool useText = false,
        int ver = 5, double d8 = 150.0, double d10 = 0.0, int tbf = 0,
        Action<TchTestBitWriter, TchTestBitWriter?>? fields = null,
        int nodeVer = 1, int nodeFlag = 0, int ifaceCount = 1,
        int ifVer = 1, int f8 = 0, int f18 = 1, int f1c = 0, int f20 = 0,
        string ifLabel = "", Vec? ifPoint = null, Vec? ifDir = null, string extra = "",
        string nodeLabel = "1.0", int ownVer = 1, Vec? loc = null,
        int flangeVer = 2, byte[]? handles = null, Action<TchTestBitWriter>? tail = null)
    {
        Vec ipt = ifPoint ?? new Vec(10, 20, 0);
        Vec idir = ifDir ?? new Vec(0, 1, 0);
        Vec l = loc ?? new Vec(10, 20, 0);
        var m = new TchTestBitWriter();
        var t = useText ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (fields is not null) fields(m, t); else DefaultFields(m, t);
        m.Bits((ulong)nodeVer, 8);
        m.Bits((ulong)nodeFlag, 8);
        m.Bits((ulong)ifaceCount, 8);
        m.Bits((ulong)ifVer, 8);
        m.Bits((ulong)f8, 8); m.Bits((ulong)f18, 8); m.Bits((ulong)f1c, 8); m.Bits((ulong)f20, 8);
        WriteStr(m, t, ifLabel);
        m.BitDouble(ipt.X); m.BitDouble(ipt.Y); m.BitDouble(ipt.Z);
        m.BitDouble(idir.X); m.BitDouble(idir.Y); m.BitDouble(idir.Z);
        if (ifVer > 1) WriteStr(m, t, extra);
        WriteStr(m, t, nodeLabel);
        m.Bits((ulong)ownVer, 8);
        m.BitDouble(l.X); m.BitDouble(l.Y); m.BitDouble(l.Z);
        m.Bits((ulong)flangeVer, 8);
        tail?.Invoke(m);
        return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>(), handles ?? DefaultHandles());
    }

    [Fact]
    public void Decode_DefaultInline_FlangeMarkerAndFields()
    {
        var (main, _, handles) = Build();

        TchFlangeGeom? g = TchFlangeDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(150.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.NodeVersion);
        Assert.Equal(0, g.NodeFlag150);
        Assert.Equal(1, g.Interface.Version);
        Assert.Equal(0, g.Interface.SysType);
        Assert.Equal(1, g.Interface.Field18);
        Assert.Equal(0, g.Interface.Field1C);
        Assert.Equal(0, g.Interface.Field20);
        Assert.Equal("", g.Interface.Label);
        Assert.Equal(10.0, g.Interface.PointX);
        Assert.Equal(20.0, g.Interface.PointY);
        Assert.Equal(0.0, g.Interface.PointZ);
        Assert.Equal(0.0, g.Interface.DirX);
        Assert.Equal(1.0, g.Interface.DirY);
        Assert.Equal(0.0, g.Interface.DirZ);
        Assert.Equal("", g.Interface.ExtraLabel);
        Assert.Equal("1.0", g.NodeLabel);
        Assert.Equal(1, g.OwnVersion);
        Assert.Equal(10.0, g.LocX);
        Assert.Equal(20.0, g.LocY);
        Assert.Equal(0.0, g.LocZ);
        Assert.Equal(2, g.FlangeVersion);
        Assert.Equal(0x5D36UL, g.InterfaceHandle);
        Assert.Equal(0x251AUL, g.LayerHandle);
        Assert.Single(g.LocationMarker);
        Assert.Equal((10.0, 20.0), g.LocationMarker[0]);
    }

    [Fact]
    public void Decode_TextStream_IfVer2ExtraString_OwnVer0_NodeVer0()
    {
        var (main, text, handles) = Build(
            useText: true, nodeVer: 0, ownVer: 0, ifVer: 2, ifLabel: "IF",
            extra: "EXTRA", nodeLabel: "SYS", ifPoint: new Vec(1, 2, 3),
            ifDir: new Vec(-1, 0, 0), loc: new Vec(4, 5, 6));

        TchFlangeGeom? g = TchFlangeDecoder.Decode(main, text, handles);

        Assert.NotNull(g);
        Assert.Equal(0, g!.NodeVersion);
        Assert.Equal(0, g.OwnVersion);
        Assert.Equal(2, g.Interface.Version);
        Assert.Equal("IF", g.Interface.Label);
        Assert.Equal("EXTRA", g.Interface.ExtraLabel);
        Assert.Equal("SYS", g.NodeLabel);
        Assert.Equal((4.0, 5.0, 6.0), (g.LocX, g.LocY, g.LocZ));
        Assert.Equal((4.0, 5.0), g.LocationMarker[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Decode_LegacyFlangeVerWithoutLayerHandle_Accepted(int flangeVer)
    {
        byte[] handles = HandleBytes(0x5D36);
        var (main, _, _) = Build(flangeVer: flangeVer, handles: handles);

        TchFlangeGeom? g = TchFlangeDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(flangeVer, g!.FlangeVersion);
        Assert.Equal(0UL, g.LayerHandle);
    }

    [Fact]
    public void Decode_TrailingHandleByteIgnored()
    {
        var (main, _, handles) = Build(handles: DefaultHandles(trailing: 0xEE));
        Assert.NotNull(TchFlangeDecoder.Decode(main, null, DefaultHandles(trailing: 0xEE)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, _, handles) = Build(ver: ver);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfFlags_FailClosed(int tbf)
    {
        var (main, _, handles) = Build(tbf: tbf);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_NullEmptyOrMissingHandleStream_FailClosed()
    {
        var (main, _, handles) = Build();
        Assert.Null(TchFlangeDecoder.Decode(null, null, handles));
        Assert.Null(TchFlangeDecoder.Decode(Array.Empty<byte>(), null, handles));
        Assert.Null(TchFlangeDecoder.Decode(main, null, null));
        Assert.Null(TchFlangeDecoder.Decode(main, null, Array.Empty<byte>()));
        Assert.Null(TchFlangeDecoder.Decode(main, null, new byte[] { 0x52, 0x5D }));
        Assert.Null(TchFlangeDecoder.Decode(main, null, new byte[] { 0xE1, 0x00, 0x40 }));
    }

    [Fact]
    public void Decode_FlangeVer2MissingOrTruncatedLayerHandle_FailClosed()
    {
        // Default Build() is otherwise valid with flangeVer == 2. The handle stream carries the
        // interface handle (0x5D36) so the first ReadHandle succeeds; only the flangeVer==2 layer
        // handle read fails (absent / truncated). Control: adding the layer handle decodes.
        var (main, _, _) = Build();
        byte[] ifaceOnly = HandleBytes(0x5D36);
        byte[] truncatedLayer = new byte[] { 0x52, 0x5D, 0x36, 0x52, 0x25 };

        Assert.Null(TchFlangeDecoder.Decode(main, null, ifaceOnly));
        Assert.Null(TchFlangeDecoder.Decode(main, null, truncatedLayer));
        Assert.NotNull(TchFlangeDecoder.Decode(main, null, DefaultHandles()));
    }

    [Fact]
    public void Decode_Truncated_AroundEveryField_FailClosed()
    {
        var (main, _, handles) = Build();
        foreach (int len in new[] { 1, 5, 30, 80, 110, main.Length - 1 })
        {
            if (len <= 0 || len >= main.Length) continue;
            Assert.Null(TchFlangeDecoder.Decode(main[..len], null, handles));
        }
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoubles_FailClosed()
    {
        Assert.Null(TchFlangeDecoder.Decode(Build(d8: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchFlangeDecoder.Decode(Build(d8: double.PositiveInfinity).Main, null, DefaultHandles()));
        Assert.Null(TchFlangeDecoder.Decode(Build(d10: double.NaN).Main, null, DefaultHandles()));
        Assert.Null(TchFlangeDecoder.Decode(Build(d10: double.NegativeInfinity).Main, null, DefaultHandles()));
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
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_SpecFitingTrue_FailClosed()
    {
        var (main, _, handles) = Build(fields: (m, _) =>
        {
            m.BitLong8(1);
            m.InlineStr(Encoding.ASCII.GetBytes("SPEC_FITING"));
            WriteBitShort(m, 0);
            m.Bit(true);
        });
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_NonFiniteEntityFieldDouble_FailClosed()
    {
        var (main, _, handles) = Build(fields: (m, _) =>
        {
            m.BitLong8(1);
            m.InlineStr(Encoding.ASCII.GetBytes("FLANGE_SPACE"));
            WriteBitShort(m, 200);
            m.BitDouble(double.NaN);
        });
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_NodeVersionUnsupported_FailClosed(int nodeVer)
    {
        var (main, _, handles) = Build(nodeVer: nodeVer);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    public void Decode_NodeFlag150NonZero_FailClosed(int nodeFlag)
    {
        var (main, _, handles) = Build(nodeFlag: nodeFlag);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_InterfaceCountNotTerminal_FailClosed(int ifaceCount)
    {
        var (main, _, handles) = Build(ifaceCount: ifaceCount);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(255)]
    public void Decode_InterfaceVersionUnsupported_FailClosed(int ifVer)
    {
        var (main, _, handles) = Build(ifVer: ifVer);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    [InlineData(255)]
    public void Decode_InterfaceSysTypeUnobserved_FailClosed(int f8)
    {
        var (main, _, handles) = Build(f8: f8);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_InterfaceFixedFieldsUnobserved_FailClosed()
    {
        Assert.Null(TchFlangeDecoder.Decode(Build(f18: 0).Main, null, DefaultHandles()));
        Assert.Null(TchFlangeDecoder.Decode(Build(f18: 2).Main, null, DefaultHandles()));
        Assert.Null(TchFlangeDecoder.Decode(Build(f1c: 1).Main, null, DefaultHandles()));
        Assert.Null(TchFlangeDecoder.Decode(Build(f20: 1).Main, null, DefaultHandles()));
    }

    [Fact]
    public void Decode_NonFiniteInterfaceOrLocation_FailClosed()
    {
        foreach (Vec bad in new[]
        {
            new Vec(double.NaN, 0, 0), new Vec(0, double.PositiveInfinity, 0), new Vec(0, 0, double.NegativeInfinity),
        })
        {
            Assert.Null(TchFlangeDecoder.Decode(Build(ifPoint: bad).Main, null, DefaultHandles()));
            Assert.Null(TchFlangeDecoder.Decode(Build(ifDir: bad).Main, null, DefaultHandles()));
            Assert.Null(TchFlangeDecoder.Decode(Build(loc: bad).Main, null, DefaultHandles()));
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_OwnVersionUnsupported_FailClosed(int ownVer)
    {
        var (main, _, handles) = Build(ownVer: ownVer);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(255)]
    public void Decode_FlangeVersionUnsupported_FailClosed(int flangeVer)
    {
        var (main, _, handles) = Build(flangeVer: flangeVer);
        Assert.Null(TchFlangeDecoder.Decode(main, null, handles));
    }
}
