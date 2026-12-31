using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchRectDecoderTests
{
    private static void WriteBitShort16(TchTestBitWriter w, ushort v)
    {
        w.Bits(0b00, 2);
        w.U16Le(v);
    }

    private static (double X, double Y, double Z) Pt(double x, double y, double z) => (x, y, z);

    private static byte[] Build(
        int ver = 6,
        double d8 = 100.0,
        double d10 = 0.0,
        int tbf = 1,
        int tbfCount = 0,
        int entityFields = 0,
        string xdmBegin = "TDBXDATAMAP_BLOCK_BEGIN_",
        string xdmEnd = "TDBXDATAMAP_BLOCK_END_",
        bool includeXdmEnd = true,
        int ownVer = 2,
        int rectFlag = 0,
        (double X, double Y, double Z)? center = null,
        double rotation = 0.0,
        double width = 2000.0,
        double height = 1000.0,
        double elevation = 0.0,
        (double X, double Y, double Z)? normal = null,
        int basePos = 0,
        bool badSelectorAtCenter = false,
        bool badSelectorAtNormal = false,
        bool badSelectorAtWidth = false)
    {
        var c = center ?? Pt(100.0, 200.0, 0.0);
        var n = normal ?? Pt(0.0, 0.0, 1.0);
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(d8);
        w.BitDouble(d10);
        w.Bits((ulong)tbf, 8);
        if ((tbf & 1) != 0) w.Bits((ulong)tbfCount, 8);
        if (entityFields == 0) w.BitLongZero(); else w.BitLong8((byte)entityFields);
        w.InlineStr(Encoding.ASCII.GetBytes(xdmBegin));
        if (includeXdmEnd) w.InlineStr(Encoding.ASCII.GetBytes(xdmEnd));
        w.Bits((ulong)ownVer, 8);
        WriteBitShort16(w, (ushort)rectFlag);
        if (badSelectorAtCenter) w.Bits(0b11, 2); else w.BitDouble(c.X);
        w.BitDouble(c.Y);
        w.BitDouble(c.Z);
        w.BitDouble(rotation);
        if (badSelectorAtWidth) w.Bits(0b11, 2); else w.BitDouble(width);
        w.BitDouble(height);
        w.BitDouble(elevation);
        if (badSelectorAtNormal) w.Bits(0b11, 2); else w.BitDouble(n.X);
        w.BitDouble(n.Y);
        w.BitDouble(n.Z);
        w.Bits((ulong)basePos, 8);
        return w.ToArray();
    }

    [Fact]
    public void Decode_LegacyV6_Flag0_Positive()
    {
        byte[] main = Build();

        TchRectGeom? g = TchRectDecoder.Decode(main);

        Assert.NotNull(g);
        Assert.Equal(6, g!.Version);
        Assert.Equal(100.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.TbfFlags);
        Assert.Equal(2, g.OwnerVersion);
        Assert.Equal(0, g.RectFlag);
        Assert.Equal(100.0, g.CenterX);
        Assert.Equal(200.0, g.CenterY);
        Assert.Equal(0.0, g.CenterZ);
        Assert.Equal(0.0, g.RotationRad);
        Assert.Equal(2000.0, g.Width);
        Assert.Equal(1000.0, g.Height);
        Assert.Equal(0.0, g.Elevation);
        Assert.Equal((0.0, 0.0, 1.0), (g.NormalX, g.NormalY, g.NormalZ));
        Assert.Equal(0, g.BasePosition);
        Assert.Equal(4, g.Outline.Count);
        Assert.Equal(-900.0, g.Outline[0].X, 6);
        Assert.Equal(-300.0, g.Outline[0].Y, 6);
        Assert.Equal(1100.0, g.Outline[1].X, 6);
        Assert.Equal(-300.0, g.Outline[1].Y, 6);
        Assert.Equal(1100.0, g.Outline[2].X, 6);
        Assert.Equal(700.0, g.Outline[2].Y, 6);
        Assert.Equal(-900.0, g.Outline[3].X, 6);
        Assert.Equal(700.0, g.Outline[3].Y, 6);
        Assert.Empty(g.Diagonals);
    }

    [Fact]
    public void Decode_SpecimenGeometryValues_Positive()
    {
        byte[] main = Build(center: Pt(-167565.30168138383, 230685.79456238757, 0.0),
            width: 18995.134623829596, height: 54700.94060577953);

        TchRectGeom? g = TchRectDecoder.Decode(main);

        Assert.NotNull(g);
        Assert.Equal(-177062.86899329865, g!.Outline[0].X, 6);
        Assert.Equal(203335.3242594978, g.Outline[0].Y, 6);
        Assert.Equal(-158067.73436946905, g.Outline[1].X, 6);
        Assert.Equal(203335.3242594978, g.Outline[1].Y, 6);
        Assert.Equal(-158067.73436946905, g.Outline[2].X, 6);
        Assert.Equal(258036.26486527734, g.Outline[2].Y, 6);
        Assert.Equal(-177062.86899329862, g.Outline[3].X, 6);
        Assert.Equal(258036.26486527734, g.Outline[3].Y, 6);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    public void Decode_RectFlagDiagonals_Positive(int flag, int diagCount)
    {
        TchRectGeom? g = TchRectDecoder.Decode(Build(rectFlag: flag));

        Assert.NotNull(g);
        Assert.Equal(flag, g!.RectFlag);
        Assert.Equal(diagCount, g.Diagonals.Count);
        if (flag == 1 || flag == 3)
            Assert.Equal((g.Outline[0], g.Outline[2]), (g.Diagonals[0][0], g.Diagonals[0][1]));
        if (flag == 2)
            Assert.Equal((g.Outline[3], g.Outline[1]), (g.Diagonals[0][0], g.Diagonals[0][1]));
        if (flag == 3)
            Assert.Equal((g.Outline[3], g.Outline[1]), (g.Diagonals[1][0], g.Diagonals[1][1]));
    }

    [Fact]
    public void Decode_NullEmptyOrTextStream_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(null));
        Assert.Null(TchRectDecoder.Decode(Array.Empty<byte>()));
        Assert.Null(TchRectDecoder.Decode(Build(), new byte[] { 1 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        Assert.Null(TchRectDecoder.Decode(Build(ver: ver)));
    }

    [Fact]
    public void Decode_Truncated_FailClosed()
    {
        byte[] main = Build();
        for (int cut = 1; cut <= 8; cut++)
            Assert.Null(TchRectDecoder.Decode(main[..^cut]));
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoubles_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(d8: double.NaN)));
        Assert.Null(TchRectDecoder.Decode(Build(d8: double.PositiveInfinity)));
        Assert.Null(TchRectDecoder.Decode(Build(d10: double.NaN)));
        Assert.Null(TchRectDecoder.Decode(Build(d10: double.NegativeInfinity)));
    }

    [Fact]
    public void Decode_StrictSelector3_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(badSelectorAtCenter: true)));
        Assert.Null(TchRectDecoder.Decode(Build(badSelectorAtWidth: true)));
        Assert.Null(TchRectDecoder.Decode(Build(badSelectorAtNormal: true)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfUnobserved_FailClosed(int tbf)
    {
        Assert.Null(TchRectDecoder.Decode(Build(tbf: tbf)));
    }

    [Fact]
    public void Decode_TbfListNonZero_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(tbf: 1, tbfCount: 1)));
    }

    [Fact]
    public void Decode_EntityFieldsNonZero_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(entityFields: 1)));
    }

    [Fact]
    public void Decode_NonEmptyXDataMap_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(xdmBegin: "XXX_BLOCK_BEGIN_")));
        Assert.Null(TchRectDecoder.Decode(Build(xdmEnd: "XXX_BLOCK_END_")));
        Assert.Null(TchRectDecoder.Decode(Build(xdmEnd: "SOMETHING_ELSE")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Decode_OwnVersionUnsupported_FailClosed(int own)
    {
        Assert.Null(TchRectDecoder.Decode(Build(ownVer: own)));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(256)]
    public void Decode_RectFlagOutOfRange_FailClosed(int flag)
    {
        Assert.Null(TchRectDecoder.Decode(Build(rectFlag: flag)));
    }

    [Fact]
    public void Decode_NonFiniteGeometry_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(center: Pt(double.NaN, 0, 0))));
        Assert.Null(TchRectDecoder.Decode(Build(center: Pt(0, double.PositiveInfinity, 0))));
        Assert.Null(TchRectDecoder.Decode(Build(center: Pt(0, 0, double.NaN))));
        Assert.Null(TchRectDecoder.Decode(Build(rotation: double.NaN)));
        Assert.Null(TchRectDecoder.Decode(Build(rotation: double.PositiveInfinity)));
        Assert.Null(TchRectDecoder.Decode(Build(width: double.NaN)));
        Assert.Null(TchRectDecoder.Decode(Build(height: double.PositiveInfinity)));
        Assert.Null(TchRectDecoder.Decode(Build(elevation: double.NaN)));
    }

    [Fact]
    public void Decode_NormalNotUnitZ_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(normal: Pt(0, 0, -1))));
        Assert.Null(TchRectDecoder.Decode(Build(normal: Pt(1, 0, 0))));
        Assert.Null(TchRectDecoder.Decode(Build(normal: Pt(0, 1, 0))));
        Assert.Null(TchRectDecoder.Decode(Build(normal: Pt(double.NaN, 0, 1))));
        Assert.Null(TchRectDecoder.Decode(Build(normal: Pt(0, 0, double.PositiveInfinity))));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_BasePositionUnobserved_FailClosed(int basePos)
    {
        Assert.Null(TchRectDecoder.Decode(Build(basePos: basePos)));
    }

    [Fact]
    public void Decode_DegenerateWidthOrHeight_FailClosed()
    {
        Assert.Null(TchRectDecoder.Decode(Build(width: 0.0)));
        Assert.Null(TchRectDecoder.Decode(Build(width: 1e-4)));
        Assert.Null(TchRectDecoder.Decode(Build(height: 0.0)));
        Assert.Null(TchRectDecoder.Decode(Build(height: 1e-4)));
    }
}
