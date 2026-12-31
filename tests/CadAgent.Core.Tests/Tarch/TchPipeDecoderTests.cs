using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchPipeDecoderTests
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

    private static void DefaultFields(TchTestBitWriter m, TchTestBitWriter? t)
    {
        m.BitLong8(3);
        // ARROW_COLOR = 256 (ty 5 short)
        WriteStr(m, t, "ARROW_COLOR");
        WriteBitShort(m, 5);
        WriteBitShort(m, 256);
        // PIPE_ARROW_LAYERID (ty 208, 句柄流不占位)
        WriteStr(m, t, "PIPE_ARROW_LAYERID");
        WriteBitShort(m, 208);
        // TEXT_COLOR = 256 (ty 5 short)
        WriteStr(m, t, "TEXT_COLOR");
        WriteBitShort(m, 5);
        WriteBitShort(m, 256);
    }

    private static (byte[] Main, byte[] Text) Build(
        bool useText = false,
        int ver = 5, double d8 = 50.0, double d10 = 0.0, int tbf = 0,
        Action<TchTestBitWriter>? fields = null,
        int protoVer = 1, int sysType = 1, int modelType = 0, int flowDir = 1,
        Vec? start = null, Vec? end = null, double bulge = 0.0,
        string sysLabel = "", int flag1b8 = 0, int flag1c8 = 0, int list1 = 0,
        int field210 = 10, int list2 = 0, double field268 = 3.0,
        Vec? labelPoint = null, bool drawLabel = false,
        int pipeVer = 2, double radius = 0.5, double field2f8 = 0.0,
        double dn = 25.0, double weight = 0.6, long dnDimType = 7,
        string dnLabel = "dn", double field338 = 0.0, double field340 = 0.0,
        double oldDimType = 0.0, string dimText = "",
        Action<TchTestBitWriter>? tail = null)
    {
        Vec s = start ?? new Vec(0, 0, 0);
        Vec e = end ?? new Vec(100, 0, 0);
        Vec lp = labelPoint ?? new Vec(50, 0, 0);
        var m = new TchTestBitWriter();
        var t = useText ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (fields is not null) fields(m); else DefaultFields(m, t);
        m.Bits((ulong)protoVer, 8);
        m.Bits((ulong)sysType, 8);
        m.Bits((ulong)modelType, 8);
        m.Bits((ulong)flowDir, 8);
        m.BitDouble(s.X); m.BitDouble(s.Y); m.BitDouble(s.Z);
        m.BitDouble(e.X); m.BitDouble(e.Y); m.BitDouble(e.Z);
        m.BitDouble(bulge);
        WriteStr(m, t, sysLabel);
        m.Bits((ulong)flag1b8, 8);
        m.Bits((ulong)flag1c8, 8);
        m.Bits((ulong)list1, 8);
        m.Bits((ulong)field210, 8);
        m.Bits((ulong)list2, 8);
        m.BitDouble(field268);
        m.BitDouble(lp.X); m.BitDouble(lp.Y); m.BitDouble(lp.Z);
        m.Bit(drawLabel);
        m.Bits((ulong)pipeVer, 8);
        m.BitDouble(radius); m.BitDouble(field2f8); m.BitDouble(dn); m.BitDouble(weight);
        WriteBitShort(m, dnDimType);
        WriteStr(m, t, dnLabel);
        m.BitDouble(field338); m.BitDouble(field340);
        m.BitDouble(oldDimType);
        WriteStr(m, t, dimText);
        tail?.Invoke(m);
        return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>());
    }

    [Fact]
    public void Decode_DefaultInline_LinePipe()
    {
        var (main, _) = Build();

        TchPipeGeom? g = TchPipeDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(50.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.PrototypeVersion);
        Assert.Equal(1, g.SysType);
        Assert.Equal(0, g.ModelType);
        Assert.Equal(1, g.FlowDirection);
        Assert.Equal(0.0, g.StartX);
        Assert.Equal(0.0, g.StartY);
        Assert.Equal(0.0, g.StartZ);
        Assert.Equal(100.0, g.EndX);
        Assert.Equal(0.0, g.EndY);
        Assert.Equal(0.0, g.EndZ);
        Assert.Equal(0.0, g.Bulge);
        Assert.Equal("", g.SysLabel);
        Assert.Equal(0, g.Flag1b8);
        Assert.Equal(0, g.Flag1c8);
        Assert.Equal(10, g.Field210);
        Assert.Equal(3.0, g.Field268);
        Assert.Equal(50.0, g.LabelPointX);
        Assert.Equal(0.0, g.LabelPointY);
        Assert.Equal(0.0, g.LabelPointZ);
        Assert.False(g.DrawLabel);
        Assert.Equal(2, g.PipeVersion);
        Assert.Equal(0.5, g.Radius);
        Assert.Equal(0.0, g.Field2f8);
        Assert.Equal(25.0, g.DnDiameter);
        Assert.Equal(0.6, g.PipeWeight);
        Assert.Equal(7, g.DnDimType);
        Assert.Equal("dn", g.DnLabel);
        Assert.Equal(0.0, g.Field338);
        Assert.Equal(0.0, g.Field340);
        Assert.Equal(0.0, g.OldDimType);
        Assert.Equal("", g.DimText);
        Assert.Equal(new[] { (0.0, 0.0), (100.0, 0.0) }, g.Centerline);
    }

    [Fact]
    public void Decode_TextStream_AndStringsAndDrawLabel()
    {
        var (main, text) = Build(
            useText: true, start: new Vec(1.5, -2.5, 0), end: new Vec(11.5, 7.5, 0),
            sysLabel: "JL", dnLabel: "De110", dimText: "L=10", drawLabel: true,
            labelPoint: new Vec(5.0, 6.0, 0));

        TchPipeGeom? g = TchPipeDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("JL", g!.SysLabel);
        Assert.Equal("De110", g.DnLabel);
        Assert.Equal("L=10", g.DimText);
        Assert.True(g.DrawLabel);
        Assert.Equal(5.0, g.LabelPointX);
        Assert.Equal(6.0, g.LabelPointY);
        Assert.Equal(new[] { (1.5, -2.5), (11.5, 7.5) }, g.Centerline);
    }

    [Fact]
    public void Decode_OwnVersionZero_Accepted()
    {
        var (main, _) = Build(protoVer: 0);
        TchPipeGeom? g = TchPipeDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(0, g!.PrototypeVersion);
    }

    [Fact]
    public void Decode_MinimalOrEmptyOrTruncated_FailClosed()
    {
        Assert.Null(TchPipeDecoder.Decode(null, null));
        Assert.Null(TchPipeDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchPipeDecoder.Decode(new byte[] { 5 }, null));
        var (main, _) = Build();
        foreach (int len in new[] { 1, 10, 20, 40, 60, 80, main.Length - 1 })
            Assert.Null(TchPipeDecoder.Decode(main[..len], null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, _) = Build(ver: ver);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfFlags_FailClosed(int tbf)
    {
        var (main, _) = Build(tbf: tbf);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoubles_FailClosed()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var (m1, _) = Build(d8: bad);
            Assert.Null(TchPipeDecoder.Decode(m1, null));
            var (m2, _) = Build(d10: bad);
            Assert.Null(TchPipeDecoder.Decode(m2, null));
        }
    }

    [Fact]
    public void Decode_InvalidEntityFieldType_FailClosed()
    {
        var (main, _) = Build(fields: w =>
        {
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("F0"));
            WriteBitShort(w, 99);
        });
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_PrototypeVersionUnsupported_FailClosed(int protoVer)
    {
        var (main, _) = Build(protoVer: protoVer);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_SysTypeUnsupported_FailClosed(int v)
    {
        var (main, _) = Build(sysType: v);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_ModelTypeUnsupported_FailClosed(int v)
    {
        var (main, _) = Build(modelType: v);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_FlowDirectionUnsupported_FailClosed(int v)
    {
        var (main, _) = Build(flowDir: v);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NonFinitePoints_FailClosed()
    {
        var cases = new[]
        {
            Build(start: new Vec(double.NaN, 0, 0)),
            Build(start: new Vec(0, double.PositiveInfinity, 0)),
            Build(start: new Vec(0, 0, double.NegativeInfinity)),
            Build(end: new Vec(double.NaN, 0, 0)),
            Build(end: new Vec(0, double.PositiveInfinity, 0)),
            Build(end: new Vec(0, 0, double.NaN)),
        };
        foreach (var (main, _) in cases) Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_VerticalOrZeroLength_FailClosed()
    {
        // IsVertical：|Δx|<0.1 且 |Δy|<0.1（含零长度）。
        foreach (var (dx, dy) in new[] { (0.0, 0.0), (0.05, -0.05), (0.0, 0.099), (-0.099, 0.0) })
        {
            var (main, _) = Build(start: new Vec(10, 20, 0), end: new Vec(10 + dx, 20 + dy, 50));
            Assert.Null(TchPipeDecoder.Decode(main, null));
        }
        // 刚好越过阈值（|dx|>=0.1）接受。
        var (ok, _) = Build(start: new Vec(10, 20, 0), end: new Vec(10.2, 20, 50));
        Assert.NotNull(TchPipeDecoder.Decode(ok, null));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_BulgeNonZeroOrNonFinite_FailClosed(double bulge)
    {
        var (main, _) = Build(bulge: bulge);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_ConnectionFlagsNonZero_FailClosed()
    {
        var (m1, _) = Build(flag1b8: 1);
        Assert.Null(TchPipeDecoder.Decode(m1, null));
        var (m2, _) = Build(flag1c8: 1);
        Assert.Null(TchPipeDecoder.Decode(m2, null));
    }

    [Fact]
    public void Decode_SoftPointerListsNonZero_FailClosed()
    {
        var (m1, _) = Build(list1: 1);
        Assert.Null(TchPipeDecoder.Decode(m1, null));
        var (m2, _) = Build(list2: 1);
        Assert.Null(TchPipeDecoder.Decode(m2, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(255)]
    public void Decode_Field210Unobserved_FailClosed(int v)
    {
        var (main, _) = Build(field210: v);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_Field268Bad_FailClosed(double v)
    {
        var (main, _) = Build(field268: v);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_LabelPointNonFinite_FailClosed()
    {
        var (m1, _) = Build(labelPoint: new Vec(double.NaN, 0, 0));
        Assert.Null(TchPipeDecoder.Decode(m1, null));
        var (m2, _) = Build(labelPoint: new Vec(0, double.PositiveInfinity, 0));
        Assert.Null(TchPipeDecoder.Decode(m2, null));
        var (m3, _) = Build(labelPoint: new Vec(0, 0, double.NegativeInfinity));
        Assert.Null(TchPipeDecoder.Decode(m3, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(255)]
    public void Decode_PipeVersionUnsupported_FailClosed(int pipeVer)
    {
        var (main, _) = Build(pipeVer: pipeVer);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_DimensionsBad_FailClosed(double bad)
    {
        foreach (var (main, _) in new[]
        {
            Build(radius: bad), Build(field2f8: bad), Build(dn: bad), Build(weight: bad),
        })
            Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_OldDimTypeNonFinite_FailClosed()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var (main, _) = Build(oldDimType: bad);
            Assert.Null(TchPipeDecoder.Decode(main, null));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(255)]
    public void Decode_DnDimTypeUnobserved_FailClosed(int v)
    {
        var (main, _) = Build(dnDimType: v);
        Assert.Null(TchPipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_TrimFieldsNonZero_FailClosed()
    {
        foreach (double bad in new[] { 0.5, -0.5 })
        {
            var (m1, _) = Build(field338: bad);
            Assert.Null(TchPipeDecoder.Decode(m1, null));
            var (m2, _) = Build(field340: bad);
            Assert.Null(TchPipeDecoder.Decode(m2, null));
        }
    }
}
