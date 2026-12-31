using System.Globalization;
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchCableTrayDecoderTests
{
    private readonly record struct Vec(double X, double Y, double Z);

    private sealed record MapItem(string Key, int Type, object Value);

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

    private static void WriteBitLong(TchTestBitWriter w, long v)
    {
        if (v == 0) w.BitLongZero();
        else if (v is >= 1 and <= 255) w.BitLong8((byte)v);
        else w.BitLong32((int)v);
    }

    private static List<MapItem> DefaultMap() => new()
    {
        new("B", 5, 200.0),
        new("H", 5, 100.0),
        new("Normal$vector3d", 0x4007, new Vec(0, 0, 1)),
        new("Start", 0x4005, new Vec(0, 0, 0)),
        new("End", 0x4005, new Vec(0, 1000, 0)),
        new("Cover", 3, 0L),
        new("Style", 3, 0L),
        new("ShowCntLine", 3, 1L),
        new("HasCenLine", 3, 0L),
        new("HaveClapboard", 3, 0L),
        new("ShowClapboard", 3, 0L),
        new("SegShow", 3, 0L),
        new("SegLen", 5, 0.0),
        new("ClapboardData", 8, ""),
        new("DXF", 8, "TCH_CABLETRY"),
        new("Type", 8, "C-01-10-4"),
        new("Cabletray_Layer", 8, "CABLETRAY"),
        new("LineColor", 3, 256L),
        new("EdageWidth", 5, 0.0),
        new("CenLineWidth", 5, 0.0),
        new("ClapboardMainBr$vector3d", 0x4007, new Vec(0, 0, 1)),
    };

    private static void WriteStr(TchTestBitWriter main, TchTestBitWriter? text, string s)
    {
        if (text is not null) text.Utf16Str(s);
        else main.InlineStr(Encoding.ASCII.GetBytes(s));
    }

    private static (byte[] Main, byte[] Text) Build(
        List<MapItem>? map = null, bool useText = false,
        int ver = 6, double d8 = 100.0, double d10 = 0.0, int tbf = 0,
        int ifVer = 1, int pipeVer = 2, int edges = 0, int ptrs = 0, int ownVer = 1,
        Action<TchTestBitWriter>? fields = null, bool truncateText = false,
        string begin = "TDBXDATAMAP_BLOCK_BEGIN_")
    {
        map ??= DefaultMap();
        var m = new TchTestBitWriter();
        var t = useText ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (fields is not null) fields(m);
        else m.BitLongZero(); // TEntityFields count 0
        WriteStr(m, t, begin);
        foreach (MapItem item in map)
        {
            WriteStr(m, t, item.Key);
            WriteBitLong(m, item.Type);
            switch (item.Type)
            {
                case 3:
                    WriteBitLong(m, (long)item.Value);
                    break;
                case 5:
                    m.BitDouble((double)item.Value);
                    break;
                case 8:
                case 0x4009:
                    WriteStr(m, t, (string)item.Value);
                    break;
                case 0x13:
                case 0x15:
                    break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                    var v = (Vec)item.Value;
                    m.BitDouble(v.X);
                    m.BitDouble(v.Y);
                    m.BitDouble(v.Z);
                    break;
                default:
                    throw new InvalidOperationException("bad synthetic type " + item.Type);
            }
        }
        WriteStr(m, t, "TDBXDATAMAP_BLOCK_END_");
        WriteBitShort(m, ifVer);
        WriteBitShort(m, pipeVer);
        WriteBitLong(m, edges);
        WriteBitLong(m, ptrs);
        WriteBitShort(m, ownVer);
        byte[] main = m.ToArray();
        byte[] text = truncateText && t is not null ? t.ToArray()[..4] : (t?.ToArray() ?? Array.Empty<byte>());
        return (main, text);
    }

    private static List<MapItem> Replace(List<MapItem> map, string key, MapItem item)
    {
        map.RemoveAll(e => e.Key == key);
        map.Add(item);
        return map;
    }

    private static List<MapItem> Remove(List<MapItem> map, string key)
    {
        map.RemoveAll(e => e.Key == key);
        return map;
    }

    [Fact]
    public void Decode_LegacyInline_StraightVertical_OutlineRectangle()
    {
        var (main, _) = Build();

        TchCableTrayGeom? g = TchCableTrayDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(6, g!.Version);
        Assert.Equal(1, g.InterfacesVersion);
        Assert.Equal(2, g.PipeVersion);
        Assert.Equal(1, g.OwnVersion);
        Assert.Equal(200.0, g.Width);
        Assert.Equal(100.0, g.Height);
        Assert.Equal(0.0, g.StartX);
        Assert.Equal(0.0, g.StartY);
        Assert.Equal(0.0, g.StartZ);
        Assert.Equal(0.0, g.EndX);
        Assert.Equal(1000.0, g.EndY);
        Assert.Equal(0.0, g.NormalX);
        Assert.Equal(0.0, g.NormalY);
        Assert.Equal(1.0, g.NormalZ);
        Assert.Equal(0, g.Cover);
        Assert.Equal(0, g.Style);
        Assert.Equal(1, g.ShowCntLine);
        Assert.Equal(0, g.HasCenLine);
        Assert.Equal(0, g.HaveClapboard);
        Assert.Equal(0, g.ShowClapboard);
        Assert.Equal(0, g.SegShow);
        Assert.Equal(0.0, g.SegLen);
        Assert.Equal(256, g.LineColor);
        Assert.Equal("C-01-10-4", g.Type);
        Assert.Equal("CABLETRAY", g.CabletrayLayer);

        // Start(0,0)→End(0,1000)，B=200，Normal=+Z：
        // perp = rotateBy((0,1,0), +π/2, Z) = (-1,0,0)，off = (-100,0,0)。
        // 角点顺序：End+off、End-off、Start-off、Start+off。
        Assert.Equal(4, g.Corners.Count);
        Assert.Equal((-100.0, 1000.0, 0.0), g.Corners[0]);
        Assert.Equal((100.0, 1000.0, 0.0), g.Corners[1]);
        Assert.Equal((100.0, 0.0, 0.0), g.Corners[2]);
        Assert.Equal((-100.0, 0.0, 0.0), g.Corners[3]);
        Assert.Equal(4, g.Edges.Count);
        Assert.Equal((-100.0, 1000.0), g.Edges[0][0]);
        Assert.Equal((100.0, 1000.0), g.Edges[0][1]);
        Assert.Equal((100.0, 1000.0), g.Edges[1][0]);
        Assert.Equal((100.0, 0.0), g.Edges[1][1]);
        Assert.Equal((100.0, 0.0), g.Edges[2][0]);
        Assert.Equal((-100.0, 0.0), g.Edges[2][1]);
        Assert.Equal((-100.0, 0.0), g.Edges[3][0]);
        Assert.Equal((-100.0, 1000.0), g.Edges[3][1]);
    }

    [Fact]
    public void Decode_LegacyTextStream_HorizontalRun_OutlineRectangle()
    {
        var map = DefaultMap();
        Replace(map, "Start", new MapItem("Start", 0x4005, new Vec(0, 0, 0)));
        Replace(map, "End", new MapItem("End", 0x4005, new Vec(1000, 0, 0)));
        Replace(map, "B", new MapItem("B", 5, 400.0));
        var (main, text) = Build(map, useText: true);

        TchCableTrayGeom? g = TchCableTrayDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(400.0, g!.Width);
        // perp = rotateBy((1,0,0), π/2, Z) = (0,1,0)，off = (0,200)。
        Assert.Equal((1000.0, 200.0, 0.0), g.Corners[0]);
        Assert.Equal((1000.0, -200.0, 0.0), g.Corners[1]);
        Assert.Equal((0.0, -200.0, 0.0), g.Corners[2]);
        Assert.Equal((0.0, 200.0, 0.0), g.Corners[3]);
        Assert.Equal((1000.0, 200.0), g.Edges[0][0]);
        Assert.Equal((1000.0, -200.0), g.Edges[0][1]);
    }

    [Fact]
    public void Decode_PointerTypeKeysAndOptionalDefaults_Succeeds()
    {
        var map = DefaultMap();
        Remove(map, "SegShow");
        Remove(map, "SegLen");
        Remove(map, "Cover");
        map.Add(new MapItem("IdCNT1", 0x13, 0L));
        map.Add(new MapItem("IdCNT2", 0x13, 0L));
        map.Add(new MapItem("Thisid", 0x15, 0L));
        var (main, _) = Build(map);

        TchCableTrayGeom? g = TchCableTrayDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(1, g!.Cover); // 缺省 1
        Assert.Equal(0, g.SegShow);
        Assert.Equal(2000.0, g.SegLen); // 缺省 2000（SegShow=0 不生效）
    }

    [Fact]
    public void Decode_MinimalOptionalMetadata_AbsentUsesDefaults()
    {
        var map = DefaultMap();
        Remove(map, "DXF");
        Remove(map, "Type");
        Remove(map, "Cabletray_Layer");
        Remove(map, "LineColor");
        Remove(map, "EdageWidth");
        Remove(map, "CenLineWidth");
        Remove(map, "ClapboardData");
        var (main, _) = Build(map);

        TchCableTrayGeom? g = TchCableTrayDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal("", g!.Type);
        Assert.Equal("", g.CabletrayLayer);
        Assert.Equal(-1, g.LineColor);
    }

    [Fact]
    public void Decode_PointAndVectorAltTypes_Accepted()
    {
        var map = DefaultMap();
        Replace(map, "Start", new MapItem("Start", 0x4006, new Vec(0, 0, 0)));
        Replace(map, "End", new MapItem("End", 0x4006, new Vec(0, 1000, 0)));
        Replace(map, "Normal$vector3d", new MapItem("Normal$vector3d", 0x4008, new Vec(0, 0, 1)));
        var (main, _) = Build(map);

        Assert.NotNull(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NonZeroEntityField_Skipped()
    {
        var (main, _) = Build(fields: w =>
        {
            w.BitLong8(1);       // entity fields count 1
            w.InlineStr(Encoding.ASCII.GetBytes("F0"));
            w.BitShort8(3);      // ty=3 (uchar)
            w.Bits(7, 8);
        });

        Assert.NotNull(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_ScaledNormal_LargeMagnitude_NormalizesToZ()
    {
        var map = DefaultMap();
        Replace(map, "Normal$vector3d", new MapItem("Normal$vector3d", 0x4007, new Vec(0, 0, 466668006.25)));
        var (main, _) = Build(map);

        TchCableTrayGeom? g = TchCableTrayDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(1.0, g!.NormalZ, 12);
        Assert.Equal(0.0, g.NormalX, 12);
        Assert.Equal(0.0, g.NormalY, 12);
    }

    [Fact]
    public void Decode_MinimalOrEmptyPayload_FailClosed()
    {
        Assert.Null(TchCableTrayDecoder.Decode(null, null));
        Assert.Null(TchCableTrayDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchCableTrayDecoder.Decode(new byte[] { 6 }, null));
        var (main, text) = Build(useText: true);
        Assert.Null(TchCableTrayDecoder.Decode(main, null)); // 缺文本流
        Assert.Null(TchCableTrayDecoder.Decode(main[..20], text));
        var (_, shortText) = Build(useText: true, truncateText: true);
        Assert.Null(TchCableTrayDecoder.Decode(main, shortText));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, _) = Build(ver: ver);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_TbfPointerFlags_FailClosed(int tbf)
    {
        var (main, _) = Build(tbf: tbf);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_NonFiniteHeaderDoubles_FailClosed(double bad)
    {
        var (m1, _) = Build(d8: bad);
        Assert.Null(TchCableTrayDecoder.Decode(m1, null));
        var (m2, _) = Build(d10: bad);
        Assert.Null(TchCableTrayDecoder.Decode(m2, null));
    }

    [Fact]
    public void Decode_InvalidEntityFieldType_FailClosed()
    {
        var (main, _) = Build(fields: w =>
        {
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("F0"));
            w.BitShort8(99); // 未知 TEntityField 类型
        });
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_MapBeginWrong_FailClosed()
    {
        var (main, _) = Build(begin: "NOT_A_MAP");
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99)]
    public void Decode_UnknownMapType_FailClosed(int badType)
    {
        // 直接注入未知 map 类型字节（绕过 Build 的类型白名单）。
        var m = new TchTestBitWriter();
        m.Bits(6, 8);
        m.BitDouble(100.0);
        m.BitDouble(0.0);
        m.Bits(0, 8);
        m.BitLongZero();
        m.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        m.InlineStr(Encoding.ASCII.GetBytes("Bad"));
        WriteBitLong(m, badType);
        Assert.Null(TchCableTrayDecoder.Decode(m.ToArray(), null));
    }

    [Fact]
    public void Decode_MissingRequiredKeys_FailClosed()
    {
        foreach (string key in new[] { "Start", "End", "B", "Normal$vector3d" })
        {
            var map = DefaultMap();
            Remove(map, key);
            var (main, _) = Build(map);
            Assert.Null(TchCableTrayDecoder.Decode(main, null));
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_WidthBad_FailClosed(double width)
    {
        var map = Replace(DefaultMap(), "B", new MapItem("B", 5, width));
        var (main, _) = Build(map);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_HeightBad_FailClosed(double height)
    {
        var map = Replace(DefaultMap(), "H", new MapItem("H", 5, height));
        var (main, _) = Build(map);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_WidthWrongType_FailClosed()
    {
        var map = Replace(DefaultMap(), "B", new MapItem("B", 3, 200L));
        var (main, _) = Build(map);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_StartEqualsEnd_FailClosed()
    {
        var map = DefaultMap();
        Replace(map, "End", new MapItem("End", 0x4005, new Vec(0, 0, 0)));
        var (main, _) = Build(map);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NonFiniteCoordinates_FailClosed()
    {
        var map = Replace(DefaultMap(), "Start", new MapItem("Start", 0x4005, new Vec(double.NaN, 0, 0)));
        var (main, _) = Build(map);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
        var map2 = Replace(DefaultMap(), "End", new MapItem("End", 0x4005, new Vec(0, double.PositiveInfinity, 0)));
        var (main2, _) = Build(map2);
        Assert.Null(TchCableTrayDecoder.Decode(main2, null));
    }

    [Fact]
    public void Decode_NormalNotParallelZOrInvalid_FailClosed()
    {
        foreach (Vec v in new[]
        {
            new Vec(0, 0, 0),
            new Vec(0, 0, -1),
            new Vec(1, 0, 0),
            new Vec(1, 0, 1),
            new Vec(double.NaN, 0, 1),
        })
        {
            var map = Replace(DefaultMap(), "Normal$vector3d",
                new MapItem("Normal$vector3d", 0x4007, v));
            var (main, _) = Build(map);
            Assert.Null(TchCableTrayDecoder.Decode(main, null));
        }
    }

    [Fact]
    public void Decode_TCableKeyPresent_FailClosed()
    {
        foreach (long v in new[] { 2L, 1L })
        {
            var map = DefaultMap();
            map.Add(new MapItem("TCable", 3, v));
            var (main, _) = Build(map);
            Assert.Null(TchCableTrayDecoder.Decode(main, null));
        }
    }

    [Fact]
    public void Decode_CenterLineBranches_FailClosed()
    {
        var m1 = Replace(DefaultMap(), "HasCenLine", new MapItem("HasCenLine", 3, 1L));
        var (a1, _) = Build(m1);
        Assert.Null(TchCableTrayDecoder.Decode(a1, null));

        foreach (long v in new[] { 0L, 2L })
        {
            var m2 = Replace(DefaultMap(), "ShowCntLine", new MapItem("ShowCntLine", 3, v));
            var (a2, _) = Build(m2);
            Assert.Null(TchCableTrayDecoder.Decode(a2, null));
        }
    }

    [Fact]
    public void Decode_ClapboardBranches_FailClosed()
    {
        var m1 = Replace(DefaultMap(), "HaveClapboard", new MapItem("HaveClapboard", 3, 1L));
        var (a1, _) = Build(m1);
        Assert.Null(TchCableTrayDecoder.Decode(a1, null));

        var m2 = Replace(DefaultMap(), "ShowClapboard", new MapItem("ShowClapboard", 3, 1L));
        var (a2, _) = Build(m2);
        Assert.Null(TchCableTrayDecoder.Decode(a2, null));

        var m3 = Replace(DefaultMap(), "ClapboardData", new MapItem("ClapboardData", 8, "1,2,3"));
        var (a3, _) = Build(m3);
        Assert.Null(TchCableTrayDecoder.Decode(a3, null));
    }

    [Fact]
    public void Decode_SegmentBreak_FailClosed()
    {
        var m1 = Replace(DefaultMap(), "SegShow", new MapItem("SegShow", 3, 1L));
        var (a1, _) = Build(m1);
        Assert.Null(TchCableTrayDecoder.Decode(a1, null));

        var m2 = Replace(DefaultMap(), "SegLen", new MapItem("SegLen", 5, -1.0));
        var (a2, _) = Build(m2);
        Assert.Null(TchCableTrayDecoder.Decode(a2, null));
    }

    [Fact]
    public void Decode_CoverAndStyleBad_FailClosed()
    {
        foreach (long v in new[] { -1L, 2L, 256L })
        {
            var m1 = Replace(DefaultMap(), "Cover", new MapItem("Cover", 3, v));
            var (a1, _) = Build(m1);
            Assert.Null(TchCableTrayDecoder.Decode(a1, null));
        }
        var m2 = Replace(DefaultMap(), "Style", new MapItem("Style", 3, 1L));
        var (a2, _) = Build(m2);
        Assert.Null(TchCableTrayDecoder.Decode(a2, null));
    }

    [Fact]
    public void Decode_DxfNameMismatch_FailClosed()
    {
        var map = Replace(DefaultMap(), "DXF", new MapItem("DXF", 8, "TCH_HANDRAIL"));
        var (main, _) = Build(map);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_IntKeyWrongType_FailClosed()
    {
        var map = Replace(DefaultMap(), "ShowCntLine", new MapItem("ShowCntLine", 5, 1.0));
        var (main, _) = Build(map);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_InterfacesVersionUnsupported_FailClosed(int ifVer)
    {
        var (main, _) = Build(ifVer: ifVer);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Decode_PipeVersionUnsupported_FailClosed(int pipeVer)
    {
        var (main, _) = Build(pipeVer: pipeVer);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_EdgesOrPointersNonZero_FailClosed()
    {
        var (m1, _) = Build(edges: 1);
        Assert.Null(TchCableTrayDecoder.Decode(m1, null));
        var (m2, _) = Build(ptrs: 1);
        Assert.Null(TchCableTrayDecoder.Decode(m2, null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_OwnVersionUnsupported_FailClosed(int ownVer)
    {
        var (main, _) = Build(ownVer: ownVer);
        Assert.Null(TchCableTrayDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_OwnVersionZero_Accepted()
    {
        var (main, _) = Build(ownVer: 0);
        TchCableTrayGeom? g = TchCableTrayDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(0, g!.OwnVersion);
    }
}
