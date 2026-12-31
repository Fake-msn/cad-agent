using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchPipeFittingDecoderTests
{
    private readonly record struct Vec(double X, double Y, double Z);

    private sealed record Iface(
        int Ver = 1, int F8 = 1, int F18 = 1, int F1C = 0, int F20 = 0,
        string Label = "", Vec? Point = null, Vec? Dir = null, string Extra = "");

    private static void WriteStr(TchTestBitWriter main, TchTestBitWriter? text, string s)
    {
        if (text is not null) text.Utf16Str(s);
        else main.InlineStr(Encoding.ASCII.GetBytes(s));
    }

    private static (byte[] Main, byte[] Text) Build(
        bool useText = false,
        int ver = 5, double d8 = 100.0, double d10 = 0.0, int tbf = 0,
        int entityFieldCount = 0,
        int nodeVer = 1, int nodeFlag = 0, int? ifaceCount = null,
        List<Iface>? ifaces = null, string nodeLabel = "",
        int ownVer = 1, Vec? loc = null)
    {
        var list = ifaces ?? new List<Iface> { new() };
        int count = ifaceCount ?? list.Count;
        Vec l = loc ?? new Vec(0, 0, 0);
        var m = new TchTestBitWriter();
        var t = useText ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (entityFieldCount == 0) m.BitLongZero();
        else m.BitLong8((byte)entityFieldCount);
        m.Bits((ulong)nodeVer, 8);
        m.Bits((ulong)nodeFlag, 8);
        m.Bits((ulong)count, 8);
        foreach (Iface it in list)
        {
            m.Bits((ulong)it.Ver, 8);
            m.Bits((ulong)it.F8, 8);
            m.Bits((ulong)it.F18, 8);
            m.Bits((ulong)it.F1C, 8);
            m.Bits((ulong)it.F20, 8);
            WriteStr(m, t, it.Label);
            Vec pt = it.Point ?? new Vec(0, 0, 0);
            Vec dir = it.Dir ?? new Vec(-1, 0, 0);
            m.BitDouble(pt.X); m.BitDouble(pt.Y); m.BitDouble(pt.Z);
            m.BitDouble(dir.X); m.BitDouble(dir.Y); m.BitDouble(dir.Z);
            if (it.Ver > 1) WriteStr(m, t, it.Extra);
        }
        WriteStr(m, t, nodeLabel);
        m.Bits((ulong)ownVer, 8);
        m.BitDouble(l.X); m.BitDouble(l.Y); m.BitDouble(l.Z);
        return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>());
    }

    [Fact]
    public void Decode_DefaultInline_SingleInterfacePoint()
    {
        var (main, _) = Build();

        TchPipeFittingGeom? g = TchPipeFittingDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(100.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.NodeVersion);
        Assert.Equal(0, g.NodeFlag150);
        Assert.Equal("", g.NodeLabel);
        Assert.Equal(1, g.OwnVersion);
        Assert.Equal(0.0, g.LocX);
        Assert.Equal(0.0, g.LocY);
        Assert.Equal(0.0, g.LocZ);
        Assert.Equal(new[] { (0.0, 0.0) }, g.LocationMarker);
        TchPipeFittingInterfaceGeom it = Assert.Single(g.Interfaces);
        Assert.Equal(1, it.Version);
        Assert.Equal(1, it.SysType);
        Assert.Equal(1, it.Field18);
        Assert.Equal(0, it.Field1C);
        Assert.Equal(0, it.Field20);
        Assert.Equal("", it.Label);
        Assert.Equal(0.0, it.PointX);
        Assert.Equal(-1.0, it.DirX);
        Assert.Equal("", it.ExtraLabel);
    }

    [Fact]
    public void Decode_TwoInterfacesSysType9_ExtraLabelTextStream_OwnZero()
    {
        var ifaces = new List<Iface>
        {
            new(Ver: 2, F8: 9, Label: "in", Point: new Vec(10, 20, 0), Dir: new Vec(0, -1, 0), Extra: "ex"),
            new(Ver: 1, F8: 9, Point: new Vec(10, 20, 0), Dir: new Vec(1, 0, 0)),
        };
        var (main, text) = Build(useText: true, nodeVer: 0, ifaces: ifaces, nodeLabel: "node",
            ownVer: 0, loc: new Vec(10, 20, 0));

        TchPipeFittingGeom? g = TchPipeFittingDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(0, g!.NodeVersion);
        Assert.Equal(0, g.OwnVersion);
        Assert.Equal("node", g.NodeLabel);
        Assert.Equal(2, g.Interfaces.Count);
        Assert.Equal(2, g.Interfaces[0].Version);
        Assert.Equal("in", g.Interfaces[0].Label);
        Assert.Equal("ex", g.Interfaces[0].ExtraLabel);
        Assert.Equal(9, g.Interfaces[0].SysType);
        Assert.Equal(0.0, g.Interfaces[0].DirX);
        Assert.Equal(-1.0, g.Interfaces[0].DirY);
        Assert.Equal(1, g.Interfaces[1].Version);
        Assert.Equal(new[] { (10.0, 20.0) }, g.LocationMarker);
    }

    [Fact]
    public void Decode_ZeroInterfaces_Accepted()
    {
        var (main, _) = Build(ifaceCount: 0, ifaces: new List<Iface>());
        TchPipeFittingGeom? g = TchPipeFittingDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Empty(g!.Interfaces);
    }

    [Fact]
    public void Decode_MinimalOrEmptyOrTruncated_FailClosed()
    {
        Assert.Null(TchPipeFittingDecoder.Decode(null, null));
        Assert.Null(TchPipeFittingDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchPipeFittingDecoder.Decode(new byte[] { 5 }, null));
        var (main, _) = Build();
        foreach (int len in new[] { 1, 8, 16, 24, 32, main.Length - 1 })
            Assert.Null(TchPipeFittingDecoder.Decode(main[..len], null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, _) = Build(ver: ver);
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfFlags_FailClosed(int tbf)
    {
        var (main, _) = Build(tbf: tbf);
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoubles_FailClosed()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity })
        {
            var (m1, _) = Build(d8: bad);
            Assert.Null(TchPipeFittingDecoder.Decode(m1, null));
            var (m2, _) = Build(d10: bad);
            Assert.Null(TchPipeFittingDecoder.Decode(m2, null));
        }
    }

    [Fact]
    public void Decode_NonZeroEntityFields_FailClosed()
    {
        // 非空 TEntityFields 可含 SPEC_FITING / SHOW_SPEC_FITTING → DrawSpecFitting/跳过分支未观测。
        var (main, _) = Build(entityFieldCount: 1);
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_NodeVersionUnsupported_FailClosed(int v)
    {
        var (main, _) = Build(nodeVer: v);
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NodeFlag150NonZero_FailClosed()
    {
        var (main, _) = Build(nodeFlag: 1);
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(255)]
    public void Decode_InterfaceCountTooLarge_FailClosed(int v)
    {
        var (main, _) = Build(ifaceCount: v, ifaces: new List<Iface>());
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(255)]
    public void Decode_InterfaceVersionUnsupported_FailClosed(int v)
    {
        var (main, _) = Build(ifaces: new List<Iface> { new(Ver: v) });
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_InterfaceSysTypeUnobserved_FailClosed(int v)
    {
        var (main, _) = Build(ifaces: new List<Iface> { new(F8: v) });
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_InterfaceField18Unobserved_FailClosed(int v)
    {
        var (main, _) = Build(ifaces: new List<Iface> { new(F18: v) });
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_InterfaceField1C1C20Unobserved_FailClosed()
    {
        var (m1, _) = Build(ifaces: new List<Iface> { new(F1C: 1) });
        Assert.Null(TchPipeFittingDecoder.Decode(m1, null));
        var (m2, _) = Build(ifaces: new List<Iface> { new(F20: 1) });
        Assert.Null(TchPipeFittingDecoder.Decode(m2, null));
    }

    [Fact]
    public void Decode_InterfacePointOrDirNonFinite_FailClosed()
    {
        foreach (var bad in new[]
        {
            new Iface(Point: new Vec(double.NaN, 0, 0)),
            new Iface(Point: new Vec(0, double.PositiveInfinity, 0)),
            new Iface(Dir: new Vec(0, double.NaN, 0)),
            new Iface(Dir: new Vec(0, 0, double.NegativeInfinity)),
        })
        {
            var (main, _) = Build(ifaces: new List<Iface> { bad });
            Assert.Null(TchPipeFittingDecoder.Decode(main, null));
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_OwnVersionUnsupported_FailClosed(int v)
    {
        var (main, _) = Build(ownVer: v);
        Assert.Null(TchPipeFittingDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_LocationNonFinite_FailClosed()
    {
        foreach (var bad in new[]
        {
            new Vec(double.NaN, 0, 0), new Vec(0, double.PositiveInfinity, 0), new Vec(0, 0, double.NaN),
        })
        {
            var (main, _) = Build(loc: bad);
            Assert.Null(TchPipeFittingDecoder.Decode(main, null));
        }
    }
}
