using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchWaterTankDecoderTests
{
    private static (double X, double Y, double Z) Pt(double x, double y, double z) => (x, y, z);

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

    private static (byte[] Main, byte[] Handles) Build(
        int ver = 5,
        double d8 = 100.0,
        double d10 = 0.0,
        bool badSelectorAtD8 = false,
        bool badSelectorAtD10 = false,
        int tbf = 0,
        (string Name, int Type, double Value)[]? fields = null,
        int? entityCountOverride = null,
        int ownVer = 2,
        (double X, double Y, double Z)[]? pts = null,
        bool needHole = true,
        bool flag1fc = true,
        int b200 = 1,
        int b201 = 0,
        int b202 = 9,
        int b203 = 1,
        double[]? ds = null,
        byte[]? handles = null,
        bool flag278 = false,
        int byte27c = 0xFF,
        (double X, double Y, double Z)? p280 = null,
        string str298 = "",
        int? badSelectorAtPointIndex = null,
        int? badSelectorAtDoubleIndex = null,
        bool badSelectorAtP280 = false)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (badSelectorAtD8) w.Bits(0b11, 2); else w.BitDouble(d8);
        if (badSelectorAtD10) w.Bits(0b11, 2); else w.BitDouble(d10);
        w.Bits((ulong)tbf, 8);

        var fs = fields ?? new[] { ("SLEEPER_LEN", 200, 2.1), ("TANK_ELEV", 200, 0.0) };
        if (entityCountOverride is int cnt)
        {
            w.BitLong32(cnt);
        }
        else if (fs.Length == 0) w.BitLongZero();
        else if (fs.Length > 255) w.BitLong32(fs.Length);
        else w.BitLong8((byte)fs.Length);
        if (entityCountOverride is null)
        {
            // 值统一写 BitDouble：使 type 负向用例仅靠 type 判定隔离（弱化 type 检查即可解出其余合法字段）。
            foreach (var f in fs)
            {
                w.InlineStr(Encoding.ASCII.GetBytes(f.Name));
                w.BitShort8(f.Type);
                w.BitDouble(f.Value);
            }
        }

        w.Bits((ulong)ownVer, 8);

        var ps = pts ?? new[]
        {
            Pt(1000.0, 2000.0, 0.0), Pt(1500.0, 2500.0, 0.0),
            Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0),
            Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0),
        };
        for (int i = 0; i < 7; i++)
        {
            var p = ps[i];
            if (badSelectorAtPointIndex == i) w.Bits(0b11, 2); else w.BitDouble(p.X);
            w.BitDouble(p.Y);
            w.BitDouble(p.Z);
        }

        w.Bit(needHole);
        w.Bit(flag1fc);
        w.Bits((ulong)b200, 8);
        w.Bits((ulong)b201, 8);
        w.Bits((ulong)b202, 8);
        w.Bits((ulong)b203, 8);

        var dv = ds ?? new[] { 1.8, 0.0, 0.5, 0.5, 2.0, 8.0, 2.0, 0.0, 0.0, 0.0, 0.0, 0.2 };
        for (int i = 0; i < 12; i++)
        {
            if (badSelectorAtDoubleIndex == i) w.Bits(0b11, 2); else w.BitDouble(dv[i]);
        }

        w.Bit(flag278);
        w.Bits((ulong)byte27c, 8);
        var q = p280 ?? Pt(0.0, 0.0, 0.0);
        if (badSelectorAtP280) w.Bits(0b11, 2); else w.BitDouble(q.X);
        w.BitDouble(q.Y);
        w.BitDouble(q.Z);
        if (str298.Length == 0) w.Bits(0b10, 2);
        else w.InlineStr(Encoding.ASCII.GetBytes(str298));

        return (w.ToArray(), handles ?? HandleBytes(0x5C46, 0x5C47));
    }

    [Fact]
    public void Decode_LegacyV5_Positive()
    {
        var (main, handles) = Build();

        TchWaterTankGeom? g = TchWaterTankDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(100.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(0, g.TbfFlags);
        Assert.Equal(2, g.OwnerVersion);
        Assert.Equal(2, g.EntityFields.Count);
        Assert.Equal(("SLEEPER_LEN", 2.1), g.EntityFields[0]);
        Assert.Equal(("TANK_ELEV", 0.0), g.EntityFields[1]);
        Assert.Equal((1000.0, 2000.0, 0.0), g.Location);
        Assert.Equal((1500.0, 2500.0, 0.0), g.Point168);
        Assert.Equal((0.0, 0.0, 0.0), g.Point180);
        Assert.Equal((0.0, 0.0, 0.0), g.Point198);
        Assert.Equal((0.0, 0.0, 0.0), g.Point1B0);
        Assert.Equal((0.0, 0.0, 0.0), g.Point1C8);
        Assert.Equal((0.0, 0.0, 0.0), g.Point1E0);
        Assert.True(g.NeedHoleFlag1F8);
        Assert.True(g.Flag1FC);
        Assert.Equal(1, g.Shape);
        Assert.Equal(0, g.ShowType);
        Assert.Equal(9, g.Field202);
        Assert.Equal(1, g.Field203);
        Assert.Equal(1.8, g.Field208);
        Assert.Equal(0.0, g.Field210);
        Assert.Equal(0.5, g.Field218);
        Assert.Equal(0.5, g.Field220);
        Assert.Equal(2.0, g.Field228);
        Assert.Equal(8.0, g.Field230);
        Assert.Equal(2.0, g.Field238);
        Assert.Equal(0.0, g.Rotation240);
        Assert.Equal(0.0, g.Field248);
        Assert.Equal(0.0, g.Field250);
        Assert.Equal(0.0, g.Field258);
        Assert.Equal(0.2, g.Field260);
        Assert.Equal(0x5C46UL, g.HardPointer268);
        Assert.Equal(0x5C47UL, g.HardPointer270);
        Assert.False(g.Flag278);
        Assert.Equal(0xFF, g.Field27C);
        Assert.Equal((0.0, 0.0, 0.0), g.Point280);
        Assert.Equal("", g.Field298);
        Assert.Equal(4, g.PlanOutline.Count);
        Assert.Equal(-3000.0, g.PlanOutline[0].X, 6);
        Assert.Equal(1000.0, g.PlanOutline[0].Y, 6);
        Assert.Equal(5000.0, g.PlanOutline[1].X, 6);
        Assert.Equal(1000.0, g.PlanOutline[1].Y, 6);
        Assert.Equal(5000.0, g.PlanOutline[2].X, 6);
        Assert.Equal(3000.0, g.PlanOutline[2].Y, 6);
        Assert.Equal(-3000.0, g.PlanOutline[3].X, 6);
        Assert.Equal(3000.0, g.PlanOutline[3].Y, 6);
        Assert.Equal(4, g.HoleOutline.Count);
        Assert.Equal(1250.0, g.HoleOutline[0].X, 6);
        Assert.Equal(2250.0, g.HoleOutline[0].Y, 6);
        Assert.Equal(1750.0, g.HoleOutline[1].X, 6);
        Assert.Equal(2250.0, g.HoleOutline[1].Y, 6);
        Assert.Equal(1750.0, g.HoleOutline[2].X, 6);
        Assert.Equal(2750.0, g.HoleOutline[2].Y, 6);
        Assert.Equal(1250.0, g.HoleOutline[3].X, 6);
        Assert.Equal(2750.0, g.HoleOutline[3].Y, 6);
    }

    [Fact]
    public void Decode_RotatedPlanAndHole_Positive()
    {
        var ds = new[] { 1.8, 0.0, 0.5, 0.5, 2.0, 8.0, 2.0, 4.71238898038469, 0.0, 0.0, 0.0, 0.2 };
        var pts = new[]
        {
            Pt(66549.69267447271, 1294099.6865133406, 0.0),
            Pt(67299.69267447271, 1297849.6865133406, 0.0),
            Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0),
            Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0),
        };
        var (main, handles) = Build(pts: pts, ds: ds);

        TchWaterTankGeom? g = TchWaterTankDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(65549.69267447271, g!.PlanOutline[0].X, 6);
        Assert.Equal(1298099.6865133406, g.PlanOutline[0].Y, 6);
        Assert.Equal(65549.69267447271, g.PlanOutline[1].X, 6);
        Assert.Equal(1290099.6865133406, g.PlanOutline[1].Y, 6);
        Assert.Equal(67549.69267447271, g.PlanOutline[2].X, 6);
        Assert.Equal(1290099.6865133406, g.PlanOutline[2].Y, 6);
        Assert.Equal(67549.69267447271, g.PlanOutline[3].X, 6);
        Assert.Equal(1298099.6865133406, g.PlanOutline[3].Y, 6);
        Assert.Equal(67049.69267447271, g.HoleOutline[0].X, 6);
        Assert.Equal(1298099.6865133406, g.HoleOutline[0].Y, 6);
        Assert.Equal(67549.69267447271, g.HoleOutline[2].X, 6);
        Assert.Equal(1297599.6865133406, g.HoleOutline[2].Y, 6);
    }

    [Fact]
    public void Decode_NeedHoleFalse_NoHoleOutline_Positive()
    {
        var (main, handles) = Build(needHole: false);

        TchWaterTankGeom? g = TchWaterTankDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.False(g!.NeedHoleFlag1F8);
        Assert.Empty(g.HoleOutline);
    }

    [Fact]
    public void Decode_ZeroEntityFields_Positive()
    {
        var (main, handles) = Build(fields: Array.Empty<(string, int, double)>());

        TchWaterTankGeom? g = TchWaterTankDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Empty(g!.EntityFields);
    }

    [Fact]
    public void Decode_NullEmptyOrMissingInputs_FailClosed()
    {
        var (main, handles) = Build();
        Assert.Null(TchWaterTankDecoder.Decode(null, null, handles));
        Assert.Null(TchWaterTankDecoder.Decode(Array.Empty<byte>(), null, handles));
        Assert.Null(TchWaterTankDecoder.Decode(main, null, null));
        Assert.Null(TchWaterTankDecoder.Decode(main, null, Array.Empty<byte>()));
        Assert.Null(TchWaterTankDecoder.Decode(main, new byte[] { 1 }, handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(10)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, handles) = Build(ver: ver);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_Truncated_FailClosed()
    {
        var (main, handles) = Build();
        for (int cut = 1; cut <= 8; cut++)
            Assert.Null(TchWaterTankDecoder.Decode(main[..^cut], null, handles));
    }

    [Fact]
    public void Decode_NonFiniteOrSelector3Header_FailClosed()
    {
        Assert.Null(TchWaterTankDecoder.Decode(Build(d8: double.NaN).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(Build(d10: double.PositiveInfinity).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(Build(badSelectorAtD8: true).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(Build(badSelectorAtD10: true).Main, null, Build().Handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfUnobserved_FailClosed(int tbf)
    {
        var (main, handles) = Build(tbf: tbf);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_EntityFieldUnobservedTypeOrNonFinite_FailClosed()
    {
        Assert.Null(TchWaterTankDecoder.Decode(
            Build(fields: new[] { ("A", 101, 0.0) }).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(
            Build(fields: new[] { ("A", 5, 0.0) }).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(
            Build(fields: new[] { ("A", 200, double.NaN) }).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(
            Build(fields: new[] { ("A", 200, double.PositiveInfinity) }).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(
            Build(entityCountOverride: -1).Main, null, Build().Handles));
        // 1025 条完整合法字段：仅靠计数上限守卫拒绝（去掉上限即会解出）。
        var many = Enumerable.Repeat(("A", 200, 0.0), 1025).ToArray();
        Assert.Null(TchWaterTankDecoder.Decode(Build(fields: many).Main, null, Build().Handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Decode_OwnVersionUnsupported_FailClosed(int own)
    {
        var (main, handles) = Build(ownVer: own);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    public void Decode_NonFinitePoint_FailClosed(int index)
    {
        var pts = new[]
        {
            Pt(1000.0, 2000.0, 0.0), Pt(1500.0, 2500.0, 0.0),
            Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0),
            Pt(0.0, 0.0, 0.0), Pt(0.0, 0.0, 0.0),
        };
        pts[index] = index % 2 == 0 ? Pt(double.NaN, 0.0, 0.0) : Pt(0.0, double.PositiveInfinity, 0.0);
        var (main, handles) = Build(pts: pts);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_PointStrictSelector3_FailClosed()
    {
        var (main, handles) = Build(badSelectorAtPointIndex: 0);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Decode_NonFiniteOrSelector3Double_FailClosed(int index)
    {
        var (mainNaN, handles) = Build(ds: ReplaceDouble(index, double.NaN));
        Assert.Null(TchWaterTankDecoder.Decode(mainNaN, null, handles));
        var (mainInf, handles2) = Build(ds: ReplaceDouble(index, double.PositiveInfinity));
        Assert.Null(TchWaterTankDecoder.Decode(mainInf, null, handles2));
        var (mainSel, handles3) = Build(badSelectorAtDoubleIndex: index);
        Assert.Null(TchWaterTankDecoder.Decode(mainSel, null, handles3));
    }

    private static double[] ReplaceDouble(int index, double value)
    {
        var ds = new[] { 1.8, 0.0, 0.5, 0.5, 2.0, 8.0, 2.0, 0.0, 0.0, 0.0, 0.0, 0.2 };
        ds[index] = value;
        return ds;
    }

    [Fact]
    public void Decode_HandleStreamMissingSecondOrBadForm_FailClosed()
    {
        Assert.Null(TchWaterTankDecoder.Decode(Build().Main, null, HandleBytes(0x5C46)));
        Assert.Null(TchWaterTankDecoder.Decode(Build().Main, null, new byte[] { 0x60, 0x01, 0x02 }));
        Assert.Null(TchWaterTankDecoder.Decode(Build().Main, null, new byte[] { 0x52 }));
    }

    [Fact]
    public void Decode_Flag278Unobserved_FailClosed()
    {
        var (main, handles) = Build(flag278: true);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_NonFiniteOrSelector3Point280_FailClosed()
    {
        Assert.Null(TchWaterTankDecoder.Decode(Build(p280: Pt(double.NaN, 0, 0)).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(Build(p280: Pt(0, 0, double.PositiveInfinity)).Main, null, Build().Handles));
        Assert.Null(TchWaterTankDecoder.Decode(Build(badSelectorAtP280: true).Main, null, Build().Handles));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_ShapeUnobserved_FailClosed(int shape)
    {
        var (main, handles) = Build(b200: shape);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_ShowTypeUnobserved_FailClosed(int showType)
    {
        var (main, handles) = Build(b201: showType);
        Assert.Null(TchWaterTankDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_DegeneratePlanOrHole_FailClosed()
    {
        var zeroWidth = ReplaceDouble(5, 0.0);
        Assert.Null(TchWaterTankDecoder.Decode(Build(ds: zeroWidth).Main, null, Build().Handles));
        var tinyHeight = ReplaceDouble(6, 1e-7);
        Assert.Null(TchWaterTankDecoder.Decode(Build(ds: tinyHeight).Main, null, Build().Handles));
        var zeroHole = ReplaceDouble(2, 0.0);
        Assert.Null(TchWaterTankDecoder.Decode(Build(ds: zeroHole).Main, null, Build().Handles));
        var tinyHole = ReplaceDouble(2, 1e-7);
        Assert.Null(TchWaterTankDecoder.Decode(Build(ds: tinyHole).Main, null, Build().Handles));
    }

    [Fact]
    public void Decode_InlineStringField298_RoundTrips()
    {
        var (main, handles) = Build(str298: "TANK-1");
        TchWaterTankGeom? g = TchWaterTankDecoder.Decode(main, null, handles);
        Assert.NotNull(g);
        Assert.Equal("TANK-1", g!.Field298);
    }
}
