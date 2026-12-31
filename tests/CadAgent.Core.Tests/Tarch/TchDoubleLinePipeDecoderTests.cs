using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchDoubleLinePipeDecoderTests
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
        m.BitLongZero();
    }

    private static (byte[] Main, byte[] Text) Build(
        bool useText = false,
        int ver = 5, double d8 = 150.0, double d10 = 0.0, int tbf = 0,
        Action<TchTestBitWriter, TchTestBitWriter?>? fields = null,
        int protoVer = 1, int sysType = 0, int modelType = 0, int flowDir = 1,
        Vec? start = null, Vec? end = null, double bulge = 0.0,
        string sysLabel = "", int flag1b8 = 0, int flag1c8 = 0, int list1 = 0,
        int field210 = 0, int list2 = 0, double field268 = 3.0,
        Vec? labelPoint = null, bool drawLabel = false,
        int pipeVer = 2, double radius = 30.0, double field2f8 = 0.0,
        double dn = 300.0, double weight = 0.35, long dnDimType = 4,
        string dnLabel = "DN", double field338 = 0.0, double field340 = 0.0,
        double oldDimType = 0.0, string dimText = "",
        int doubleVer = 2, double width = 300.0, double rate = 1.0,
        long flangeLinkType = 1, double flangeDn = 440.0, double flangeThick = 24.0,
        double spare = 0.0, Action<TchTestBitWriter>? tail = null)
    {
        Vec s = start ?? new Vec(0, 0, 0);
        Vec e = end ?? new Vec(1000, 0, 0);
        Vec lp = labelPoint ?? new Vec(500, 0, 0);
        var m = new TchTestBitWriter();
        var t = useText ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (fields is not null) fields(m, t); else DefaultFields(m, t);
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
        m.Bits((ulong)doubleVer, 8);
        m.BitDouble(width); m.BitDouble(rate);
        WriteBitShort(m, flangeLinkType);
        m.BitDouble(flangeDn); m.BitDouble(flangeThick); m.BitDouble(spare);
        tail?.Invoke(m);
        return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>());
    }

    [Fact]
    public void Decode_DefaultInline_StraightDoubleLinePipe()
    {
        var (main, _) = Build();

        TchDoubleLinePipeGeom? g = TchDoubleLinePipeDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(150.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.PrototypeVersion);
        Assert.Equal(0, g.SysType);
        Assert.Equal(0, g.ModelType);
        Assert.Equal(1, g.FlowDirection);
        Assert.Equal(0.0, g.StartX);
        Assert.Equal(1000.0, g.EndX);
        Assert.Equal(0.0, g.Bulge);
        Assert.Equal("", g.SysLabel);
        Assert.Equal(0, g.Flag1b8);
        Assert.Equal(0, g.Flag1c8);
        Assert.Equal(0, g.List1Count);
        Assert.Equal(0, g.Field210);
        Assert.Equal(0, g.List2Count);
        Assert.Equal(3.0, g.Field268);
        Assert.False(g.DrawLabel);
        Assert.Equal(2, g.PipeVersion);
        Assert.Equal(30.0, g.Radius);
        Assert.Equal(0.0, g.Field2f8);
        Assert.Equal(300.0, g.DnDiameter);
        Assert.Equal(0.35, g.PipeWeight);
        Assert.Equal(4, g.DnDimType);
        Assert.Equal("DN", g.DnLabel);
        Assert.Equal(0.0, g.Field338);
        Assert.Equal(0.0, g.Field340);
        Assert.Equal(0.0, g.OldDimType);
        Assert.Equal("", g.DimText);
        Assert.Equal(2, g.DoubleLineVersion);
        Assert.Equal(300.0, g.Width);
        Assert.Equal(1.0, g.Rate);
        Assert.Equal(1, g.FlangeLinkType);
        Assert.Equal(440.0, g.FlangeDn);
        Assert.Equal(24.0, g.FlangeThick);
        Assert.Equal(0.0, g.Spare);
        Assert.Equal(new[] { (0.0, 0.0), (1000.0, 0.0) }, g.Centerline);
        Assert.Equal(new[] { (0.0, -150.0), (1000.0, -150.0) }, g.SideLineA);
        Assert.Equal(new[] { (0.0, 150.0), (1000.0, 150.0) }, g.SideLineB);
    }

    [Fact]
    public void Decode_SpecimenLikeEntityFields_VerticalDirection()
    {
        var (main, _) = Build(
            fields: (m, t) =>
            {
                m.BitLong8(5);
                WriteStr(m, t, "ARROW_COLOR"); WriteBitShort(m, 5); WriteBitShort(m, 256);
                WriteStr(m, t, "PIPE_ARROW_LAYERID"); WriteBitShort(m, 208);
                WriteStr(m, t, "PIPE_OUTER_DN"); WriteBitShort(m, 200); m.BitDouble(325.0);
                WriteStr(m, t, "PIPE_SYSTEM_NAME"); WriteBitShort(m, 101); WriteStr(m, t, "XF");
                WriteStr(m, t, "PIPE_THICK"); WriteBitShort(m, 200); m.BitDouble(8.0);
            },
            start: new Vec(26199.69267447119, -292200.3134866627, 0),
            end: new Vec(26199.69267447119, -308526.97331205045, 0),
            field338: 8163.32991269388, field340: 16326.65982538776, list1: 1);

        TchDoubleLinePipeGeom? g = TchDoubleLinePipeDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(1, g!.List1Count);
        // 竖直（dy<0）法向 n=(dy/len,-dx/len)=(-1,0)：侧线 x = start.x ∓ 150。
        Assert.Equal(26199.69267447119, g.Centerline[0].X, 9);
        Assert.Equal(-292200.3134866627, g.Centerline[0].Y, 9);
        Assert.Equal(26199.69267447119, g.Centerline[1].X, 9);
        Assert.Equal(-308526.97331205045, g.Centerline[1].Y, 9);
        Assert.Equal(g.StartX - 150.0, g.SideLineA[0].X, 9);
        Assert.Equal(g.StartX + 150.0, g.SideLineB[0].X, 9);
        Assert.Equal(g.StartY, g.SideLineA[0].Y, 9);
        Assert.Equal(g.EndY, g.SideLineA[1].Y, 9);
    }

    [Fact]
    public void Decode_TextStreamAndStrings()
    {
        var (main, text) = Build(useText: true, sysLabel: "SYS", dnLabel: "DNX", dimText: "DIM");

        TchDoubleLinePipeGeom? g = TchDoubleLinePipeDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("SYS", g!.SysLabel);
        Assert.Equal("DNX", g.DnLabel);
        Assert.Equal("DIM", g.DimText);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Decode_LegacyDoubleLineVersion_Accepted(int doubleVer)
    {
        var (main, _) = Build(doubleVer: doubleVer);
        Assert.NotNull(TchDoubleLinePipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_GetHideCurve_NonTrimBoundaries_Accepted()
    {
        // 长度 1000；f340 == 长度 → 完整曲线（标本分支）；f338/f340 均小于长度 → 裁剪分支 fail-closed。
        Assert.NotNull(TchDoubleLinePipeDecoder.Decode(Build(field338: 400, field340: 1000).Main, null));
        Assert.NotNull(TchDoubleLinePipeDecoder.Decode(Build(field338: 1000, field340: 2000).Main, null));
        Assert.NotNull(TchDoubleLinePipeDecoder.Decode(Build(field338: 0, field340: 500).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field338: 100, field340: 200).Main, null));
    }

    [Fact]
    public void Decode_HorizontalBoundary_Accepted()
    {
        // |Δx|>=0.01 或 |Δy|>=0.01 走水平分支；仅 |Δy|=0.02 也接受。
        Assert.NotNull(TchDoubleLinePipeDecoder.Decode(Build(end: new Vec(0, 0.02, 0)).Main, null));
        Assert.NotNull(TchDoubleLinePipeDecoder.Decode(Build(end: new Vec(0.02, 0, 0)).Main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, _) = Build(ver: ver);
        Assert.Null(TchDoubleLinePipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfFlags_FailClosed(int tbf)
    {
        var (main, _) = Build(tbf: tbf);
        Assert.Null(TchDoubleLinePipeDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NullEmptyOrTruncated_FailClosed()
    {
        var (main, _) = Build();
        Assert.Null(TchDoubleLinePipeDecoder.Decode(null, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Array.Empty<byte>(), null));
        foreach (int len in new[] { 1, 5, 30, 90, main.Length - 1 })
        {
            if (len <= 0 || len >= main.Length) continue;
            Assert.Null(TchDoubleLinePipeDecoder.Decode(main[..len], null));
        }
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoubles_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(d8: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(d8: double.PositiveInfinity).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(d10: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(d10: double.NegativeInfinity).Main, null));
    }

    [Fact]
    public void Decode_InvalidEntityFieldType_FailClosed()
    {
        var (main, _) = Build(fields: (m, _) =>
        {
            m.BitLong8(1);
            m.InlineStr(Encoding.ASCII.GetBytes("BAD"));
            WriteBitShort(m, 99);
        });
        Assert.Null(TchDoubleLinePipeDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_PrototypeVersionUnsupported_FailClosed(int protoVer)
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(protoVer: protoVer).Main, null));
    }

    [Fact]
    public void Decode_EnumSubsetsUnobserved_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(sysType: 1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(sysType: 255).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(modelType: 1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flowDir: 0).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flowDir: 2).Main, null));
    }

    [Fact]
    public void Decode_NonFinitePoints_FailClosed()
    {
        foreach (Vec bad in new[]
        {
            new Vec(double.NaN, 0, 0), new Vec(0, double.PositiveInfinity, 0), new Vec(0, 0, double.NegativeInfinity),
        })
        {
            Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(start: bad).Main, null));
            Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(end: bad).Main, null));
            Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(labelPoint: bad).Main, null));
        }
    }

    [Fact]
    public void Decode_ZeroLengthOrVertical_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(start: new Vec(5, 5, 0), end: new Vec(5, 5, 0)).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(start: new Vec(0, 0, 0), end: new Vec(0.001, 0.001, 0)).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(start: new Vec(0, 0, 0), end: new Vec(0, 0.005, 0)).Main, null));
    }

    [Fact]
    public void Decode_BulgeNonZeroOrNonFinite_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(bulge: 0.5).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(bulge: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(bulge: double.PositiveInfinity).Main, null));
    }

    [Fact]
    public void Decode_FlagsAndListsUnobserved_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flag1b8: 1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flag1c8: 1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(list1: 2).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(list1: 255).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field210: 10).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(list2: 1).Main, null));
    }

    [Fact]
    public void Decode_Field268Bad_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field268: 0).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field268: -1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field268: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field268: double.PositiveInfinity).Main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(255)]
    public void Decode_PipeVersionUnsupported_FailClosed(int pipeVer)
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(pipeVer: pipeVer).Main, null));
    }

    [Fact]
    public void Decode_DimensionsBad_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(radius: -1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(radius: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field2f8: -1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(dn: double.PositiveInfinity).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(weight: -1).Main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(255)]
    public void Decode_DnDimTypeUnobserved_FailClosed(int dnDimType)
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(dnDimType: dnDimType).Main, null));
    }

    [Fact]
    public void Decode_Field338Or340NonFinite_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field338: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field340: double.PositiveInfinity).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(field338: double.NegativeInfinity).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(oldDimType: double.NaN).Main, null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(255)]
    public void Decode_DoubleLineVersionUnsupported_FailClosed(int doubleVer)
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(doubleVer: doubleVer).Main, null));
    }

    [Fact]
    public void Decode_DoubleLineFieldsBad_FailClosed()
    {
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(width: 0).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(width: -1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(width: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(width: double.PositiveInfinity).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(rate: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(rate: double.NegativeInfinity).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flangeLinkType: 2).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flangeLinkType: 256).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flangeDn: -1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flangeDn: double.NaN).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flangeThick: -1).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(flangeThick: double.PositiveInfinity).Main, null));
        Assert.Null(TchDoubleLinePipeDecoder.Decode(Build(spare: double.NaN).Main, null));
    }
}
