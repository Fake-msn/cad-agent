using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchEFittingDecoderTests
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

    private static List<MapItem> ElbowMap() => new()
    {
        new("Runtime", 3, 2L),
        new("Mid", 0x4005, new Vec(0, 0, 0)),
        new("MajBr$vector3d", 0x4007, new Vec(1, 0, 0)),
        new("MinBr$vector3d", 0x4007, new Vec(0, -1, 0)),
        new("MajNor$vector3d", 0x4007, new Vec(0, 0, 1)),
        new("MinNor$vector3d", 0x4007, new Vec(0, 0, 1)),
        new("B", 5, 400.0),
        new("H", 5, 100.0),
        new("L", 5, 700.0),
        new("Cover", 3, 0L),
        new("Style", 3, 0L),
        new("ShowCntLine", 3, 1L),
        new("Corner", 3, 0L),
        new("HasCenLine", 3, 0L),
        new("HaveClapboard", 3, 0L),
        new("ShowClapboard", 3, 0L),
        new("ClapboardData", 8, ""),
        new("Elbow", 3, 1L),
        new("FitSrv", 8, "CabFit"),
        new("Type", 8, "C-02A"),
        new("Cabletray_Layer", 8, "CABLETRAY"),
        new("LineColor", 3, 256L),
    };

    private static List<MapItem> TeeMap() => new()
    {
        new("Runtime", 3, 5L),
        new("Mid", 0x4005, new Vec(0, 0, 0)),
        new("MajBr$vector3d", 0x4007, new Vec(-1, 0, 0)),
        new("MinBr$vector3d", 0x4007, new Vec(0, -1, 0)),
        new("MajNor$vector3d", 0x4007, new Vec(0, 0, 1)),
        new("MinNor$vector3d", 0x4007, new Vec(0, 0, 1)),
        new("Normal$vector3d", 0x4007, new Vec(0, 0, 1)),
        new("B", 5, 300.0),
        new("H", 5, 100.0),
        new("L1", 5, 900.0),
        new("L2", 5, 600.0),
        new("Cover", 3, 0L),
        new("Style", 3, 0L),
        new("ShowCntLine", 3, 1L),
        new("Corner", 3, 0L),
        new("HasCenLine", 3, 0L),
        new("Tee", 3, 1L),
        new("InclineFit", 3, 0L),
        new("bTransFit", 3, 0L),
        new("db3", 5, 300.0),
        new("MajBrB", 5, 300.0),
        new("MinBrB", 5, 300.0),
        new("FitSrv", 8, "CabFit"),
        new("Type", 8, "C-03A"),
        new("Cabletray_Layer", 8, "CABLETRAY"),
    };

    private static void WriteStr(TchTestBitWriter main, TchTestBitWriter? text, string s)
    {
        if (text is not null) text.Utf16Str(s);
        else main.InlineStr(Encoding.ASCII.GetBytes(s));
    }

    private static (byte[] Main, byte[] Text) Build(
        List<MapItem>? map = null, bool useText = false,
        int ver = 6, double d8 = 100.0, double d10 = 0.0, int tbf = 0,
        int ifVer = 1, int fittingVer = 2, int edges = 0, int ptrs = 0, int ownVer = 1,
        Action<TchTestBitWriter>? fields = null,
        string begin = "TDBXDATAMAP_BLOCK_BEGIN_")
    {
        map ??= ElbowMap();
        var m = new TchTestBitWriter();
        var t = useText ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (fields is not null) fields(m);
        else m.BitLongZero();
        WriteStr(m, t, begin);
        foreach (MapItem item in map)
        {
            WriteStr(m, t, item.Key);
            WriteBitLong(m, item.Type);
            switch (item.Type)
            {
                case 3: WriteBitLong(m, (long)item.Value); break;
                case 5: m.BitDouble((double)item.Value); break;
                case 8:
                case 0x4009: WriteStr(m, t, (string)item.Value); break;
                case 0x13:
                case 0x15: break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                    var v = (Vec)item.Value;
                    m.BitDouble(v.X); m.BitDouble(v.Y); m.BitDouble(v.Z);
                    break;
                default: break; // 未知类型：仅写类型码，供 fail-closed 负向用例
            }
        }
        WriteStr(m, t, "TDBXDATAMAP_BLOCK_END_");
        WriteBitShort(m, ifVer);
        WriteBitShort(m, fittingVer);
        WriteBitLong(m, edges);
        WriteBitLong(m, ptrs);
        WriteBitShort(m, ownVer);
        return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>());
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
    public void Decode_ElbowLegacyInline_Outline7Segments()
    {
        var (main, _) = Build();

        TchEFittingGeom? g = TchEFittingDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(6, g!.Version);
        Assert.Equal(1, g.InterfacesVersion);
        Assert.Equal(2, g.FittingVersion);
        Assert.Equal(1, g.OwnVersion);
        Assert.Equal(2, g.Runtime);
        Assert.Equal(1, g.Kind);
        Assert.Equal(1, g.Elbow);
        Assert.Equal(400.0, g.B);
        Assert.Equal(100.0, g.H);
        Assert.Equal(700.0, g.L);
        Assert.Equal(256, g.LineColor);
        Assert.Equal("C-02A", g.Type);
        Assert.Equal("CABLETRAY", g.CabletrayLayer);
        Assert.Equal(7, g.Edges.Count);
        // Mid(0,0)，MajBr=(1,0)，MinBr=(0,-1)，B=400，L=700：
        // conn1 = Mid - u*(L-B/2) = (-500,0)；conn2 = Mid + v*(L-B/2) = (0,-500)
        // n = u×v = (0,0,-1)；dirA = rot(u,-π/2,n) = (0,1,0)；dirB = rot(v,-π/2,n) = (1,0,0)
        // P0=(-500,200) P1=line(P0,u)∩line(P2,v)=(200,200) P2=(200,-500) P3=(-200,-500)
        // P6=P0-dirA*B=(-500,-200)；cut=(L-B)/2=150 → P4=(-200,-350) P5=(-350,-200)；闭合 P6→P0。
        Assert.Equal(((-500.0, 200.0), (200.0, 200.0)), (g.Edges[0][0], g.Edges[0][1]));
        Assert.Equal(((200.0, 200.0), (200.0, -500.0)), (g.Edges[1][0], g.Edges[1][1]));
        Assert.Equal(((200.0, -500.0), (-200.0, -500.0)), (g.Edges[2][0], g.Edges[2][1]));
        Assert.Equal(((-200.0, -500.0), (-200.0, -350.0)), (g.Edges[3][0], g.Edges[3][1]));
        Assert.Equal(((-200.0, -350.0), (-350.0, -200.0)), (g.Edges[4][0], g.Edges[4][1]));
        Assert.Equal(((-350.0, -200.0), (-500.0, -200.0)), (g.Edges[5][0], g.Edges[5][1]));
        Assert.Equal(((-500.0, -200.0), (-500.0, 200.0)), (g.Edges[6][0], g.Edges[6][1]));
    }

    [Fact]
    public void Decode_ElbowLegacyTextStream_Succeeds()
    {
        var (main, text) = Build(useText: true);

        TchEFittingGeom? g = TchEFittingDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(7, g!.Edges.Count);
        Assert.Equal(-500.0, g.Edges[0][0].X, 9);
    }

    [Fact]
    public void Decode_OwnVersionZero_Accepted()
    {
        var (main, _) = Build(ownVer: 0);

        TchEFittingGeom? g = TchEFittingDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0, g!.OwnVersion);
    }

    [Fact]
    public void Decode_PointerKeysAndOptionalDefaults_Succeeds()
    {
        var map = ElbowMap();
        map.Add(new MapItem("IdCNT1", 0x13, 0L));
        map.Add(new MapItem("Thisid", 0x15, 0L));
        Remove(map, "Cover");
        Remove(map, "Style");
        Remove(map, "LineColor");
        var (main, _) = Build(map);

        TchEFittingGeom? g = TchEFittingDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0, g!.Cover);
        Assert.Equal(0, g.Style);
        Assert.Equal(-1, g.LineColor);
    }

    [Fact]
    public void Decode_TeeLegacyTextStream_Outline10Segments()
    {
        var (main, text) = Build(TeeMap(), useText: true);

        TchEFittingGeom? g = TchEFittingDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Runtime);
        Assert.Equal(2, g.Kind);
        Assert.Equal(1, g.Tee);
        Assert.Equal(0, g.BTransFit);
        Assert.Equal(900.0, g.L1);
        Assert.Equal(600.0, g.L2);
        Assert.Equal(10, g.Edges.Count);
        // Mid(0,0)，u=(-1,0)，v=(0,-1)，B=300，L1=900，L2=600，cutUnit=(900-300)/4=150
        // conn1=Mid-u*450=(450,0)，conn3=Mid+v*(600-150)=(0,-450)，h=150
        // P0=P10=(450,150) P9=(450,-150) P1=(-450,150) P2=(-450,-150) P3=(-600,-150)
        // P6=(150,-450) P5=(-150,-450) P7=(150,-600) P4=(-150,-600) P8=(300,-150)。
        Assert.Equal(((450.0, 150.0), (-450.0, 150.0)), (g.Edges[0][0], g.Edges[0][1]));
        Assert.Equal(((-450.0, 150.0), (-450.0, -150.0)), (g.Edges[1][0], g.Edges[1][1]));
        Assert.Equal(((-450.0, -150.0), (-600.0, -150.0)), (g.Edges[2][0], g.Edges[2][1]));
        Assert.Equal(((-600.0, -150.0), (-150.0, -600.0)), (g.Edges[3][0], g.Edges[3][1]));
        Assert.Equal(((-150.0, -600.0), (-150.0, -450.0)), (g.Edges[4][0], g.Edges[4][1]));
        Assert.Equal(((-150.0, -450.0), (150.0, -450.0)), (g.Edges[5][0], g.Edges[5][1]));
        Assert.Equal(((150.0, -450.0), (150.0, -600.0)), (g.Edges[6][0], g.Edges[6][1]));
        Assert.Equal(((150.0, -600.0), (300.0, -150.0)), (g.Edges[7][0], g.Edges[7][1]));
        Assert.Equal(((300.0, -150.0), (450.0, -150.0)), (g.Edges[8][0], g.Edges[8][1]));
        Assert.Equal(((450.0, -150.0), (450.0, 150.0)), (g.Edges[9][0], g.Edges[9][1]));
    }

    private static List<MapItem> TeeBTransFit1Map()
    {
        var map = TeeMap();
        Replace(map, "bTransFit", new MapItem("bTransFit", 3, 1L));
        Replace(map, "db3", new MapItem("db3", 5, 300.0));
        Replace(map, "MajBrB", new MapItem("MajBrB", 5, 300.0));
        Replace(map, "MinBrB", new MapItem("MinBrB", 5, 600.0));
        map.Add(new MapItem("EFittingVer", 3, 1L));
        return map;
    }

    [Fact]
    public void Decode_TeeBTransFit1_Succeeds()
    {
        var map = TeeBTransFit1Map();
        var (main, _) = Build(map);

        TchEFittingGeom? g = TchEFittingDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(1, g!.BTransFit);
        Assert.Equal(600.0, g.MinBrB);
        Assert.Equal(10, g.Edges.Count);
        // cutUnit=(L1-max(MajBrB,MinBrB))/4=(900-600)/4=75；P6=conn3-u*(MinBrB/2)=(300,-450)；P5=P6+u*600=(-300,-450)
        // sc=L2-(db3+MajBrB)/2-cutUnit=600-300-75=225 → P4=(-300,-675) P7=(300,-675)。
        Assert.Equal(((-300.0, -450.0), (300.0, -450.0)), (g.Edges[5][0], g.Edges[5][1]));
        Assert.Equal(((-525.0, -150.0), (-300.0, -675.0)), (g.Edges[3][0], g.Edges[3][1]));
    }

    [Theory]
    [InlineData("db3")]
    [InlineData("MajBrB")]
    [InlineData("MinBrB")]
    public void Decode_TeeBTransFit1_MissingWidthKey_FailClosed(string key)
    {
        var map = Remove(TeeBTransFit1Map(), key);
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
    }

    [Theory]
    [InlineData("db3")]
    [InlineData("MajBrB")]
    [InlineData("MinBrB")]
    public void Decode_TeeBTransFit1_NonPositiveWidth_FailClosed(string key)
    {
        foreach (double bad in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
        {
            var map = Replace(TeeBTransFit1Map(), key, new MapItem(key, 5, bad));
            AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        }
    }

    [Fact]
    public void Decode_NonOrthogonalAxes_FailClosed()
    {
        // MajBr=(1,0,0)，MinBr=(1,-1,0) 归一化后 |u×v|=sin45°≠1：RotateBy 要求单位轴 → fail-closed。
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "MinBr$vector3d",
            new MapItem("MinBr$vector3d", 0x4007, new Vec(1, -1, 0)))).Main, null));
        // 近似非正交（sinθ≈0.999）同样拒绝，避免偏移按 sinθ 缩放产生错误轮廓。
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "MinBr$vector3d",
            new MapItem("MinBr$vector3d", 0x4007, new Vec(1, -0.001, 0)))).Main, null));
        // 三通同理。
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "MinBr$vector3d",
            new MapItem("MinBr$vector3d", 0x4007, new Vec(1, -1, 0)))).Main, null));
        // 正交但非单位长度：归一化后 |u×v|==1，仍接受。
        Assert.NotNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "MajBr$vector3d",
            new MapItem("MajBr$vector3d", 0x4007, new Vec(2, 0, 0)))).Main, null));
    }

    private static void AssertNull(TchEFittingGeom? g)
    {
        Assert.Null(g);
    }

    [Fact]
    public void Decode_NullEmptyTruncated_FailClosed()
    {
        AssertNull(TchEFittingDecoder.Decode(null, null));
        AssertNull(TchEFittingDecoder.Decode(Array.Empty<byte>(), null));
        var (main, _) = Build();
        AssertNull(TchEFittingDecoder.Decode(main[..6], null));
    }

    [Fact]
    public void Decode_UnsupportedVersion_FailClosed()
    {
        foreach (int v in new[] { 0, 4, 5, 7, 10, 11, 255 })
        {
            var (main, _) = Build(ver: v);
            AssertNull(TchEFittingDecoder.Decode(main, null));
        }
    }

    [Fact]
    public void Decode_TbfPointerFlags_FailClosed()
    {
        foreach (int t in new[] { 1, 2, 3 })
        {
            var (main, _) = Build(tbf: t);
            AssertNull(TchEFittingDecoder.Decode(main, null));
        }
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoubles_FailClosed()
    {
        AssertNull(TchEFittingDecoder.Decode(Build(d8: double.NaN).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(d10: double.PositiveInfinity).Main, null));
    }

    [Fact]
    public void Decode_InvalidEntityFieldType_FailClosed()
    {
        var (main, _) = Build(fields: m =>
        {
            WriteBitLong(m, 1);
            m.InlineStr(Encoding.ASCII.GetBytes("F"));
            WriteBitShort(m, 99);
        });
        AssertNull(TchEFittingDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_MapBeginWrong_FailClosed()
    {
        var (main, _) = Build(begin: "WRONG_BEGIN_");
        AssertNull(TchEFittingDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_UnknownMapType_FailClosed()
    {
        var map = ElbowMap();
        map.Add(new MapItem("Weird", 77, 0L));
        var (main, _) = Build(map);
        AssertNull(TchEFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData("Mid")]
    [InlineData("MajBr$vector3d")]
    [InlineData("MinBr$vector3d")]
    [InlineData("B")]
    [InlineData("L")]
    public void Decode_MissingRequiredKey_FailClosed(string key)
    {
        var map = Remove(ElbowMap(), key);
        var (main, _) = Build(map);
        AssertNull(TchEFittingDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(30)]
    public void Decode_RuntimeUnsupported_FailClosed(int runtime)
    {
        var map = Replace(ElbowMap(), "Runtime", new MapItem("Runtime", 3, (long)runtime));
        var (main, _) = Build(map);
        AssertNull(TchEFittingDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_NormalKeyPresent_Validated()
    {
        var map = ElbowMap();
        map.Add(new MapItem("Normal$vector3d", 0x4007, new Vec(0, 0, 1)));
        // 覆盖仅 verify 分支：正常仍成功
        Assert.NotNull(TchEFittingDecoder.Decode(Build(map).Main, null));
    }

    [Fact]
    public void Decode_FitSrvMismatch_FailClosed()
    {
        var map = Replace(ElbowMap(), "FitSrv", new MapItem("FitSrv", 8, "HvacFit"));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = Remove(ElbowMap(), "FitSrv");
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Decode_CornerUnsupported_FailClosed(int corner)
    {
        var map = Replace(ElbowMap(), "Corner", new MapItem("Corner", 3, (long)corner));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
    }

    [Fact]
    public void Decode_CenterLineAndClapboardBranches_FailClosed()
    {
        var map = Replace(ElbowMap(), "ShowCntLine", new MapItem("ShowCntLine", 3, 0L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = Remove(ElbowMap(), "ShowCntLine");
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = Replace(ElbowMap(), "HasCenLine", new MapItem("HasCenLine", 3, 1L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = Replace(ElbowMap(), "HaveClapboard", new MapItem("HaveClapboard", 3, 1L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = Replace(ElbowMap(), "ShowClapboard", new MapItem("ShowClapboard", 3, 1L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = Replace(ElbowMap(), "ClapboardData", new MapItem("ClapboardData", 8, "x"));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = Replace(ElbowMap(), "ClapboardData2", new MapItem("ClapboardData2", 8, "x"));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
    }

    [Fact]
    public void Decode_EAppType3_FailClosed()
    {
        var map = ElbowMap();
        map.Add(new MapItem("EAppType", 3, 3L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = ElbowMap();
        map.Add(new MapItem("EAppType", 3, 1L));
        Assert.NotNull(TchEFittingDecoder.Decode(Build(map).Main, null));
    }

    [Fact]
    public void Decode_CoverAndStyleBad_FailClosed()
    {
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "Cover", new MapItem("Cover", 3, 2L))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "Cover", new MapItem("Cover", 3, -1L))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "Style", new MapItem("Style", 3, 1L))).Main, null));
    }

    [Fact]
    public void Decode_DimensionsBad_FailClosed()
    {
        foreach (double b in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
            AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "B", new MapItem("B", 5, b))).Main, null));
        foreach (double h in new[] { -1.0, double.NaN, double.PositiveInfinity })
            AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "H", new MapItem("H", 5, h))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "B", new MapItem("B", 3, 300L))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "L", new MapItem("L", 5, 0.0))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "L", new MapItem("L", 5, double.NaN))).Main, null));
    }

    [Fact]
    public void Decode_BadDirections_FailClosed()
    {
        // MajBr 零向量
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "MajBr$vector3d",
            new MapItem("MajBr$vector3d", 0x4007, new Vec(0, 0, 0)))).Main, null));
        // MajBr/MinBr 平行退化
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "MinBr$vector3d",
            new MapItem("MinBr$vector3d", 0x4007, new Vec(2, 0, 0)))).Main, null));
        // 非 XY 平面（走向 Z 轴）
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "MinBr$vector3d",
            new MapItem("MinBr$vector3d", 0x4007, new Vec(0, 0, -1)))).Main, null));
        // 类型错
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "MajBr$vector3d",
            new MapItem("MajBr$vector3d", 5, 1.0))).Main, null));
    }

    [Fact]
    public void Decode_ElbowUnsupported_FailClosed()
    {
        AssertNull(TchEFittingDecoder.Decode(Build(Remove(ElbowMap(), "Elbow")).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "Elbow", new MapItem("Elbow", 3, 2L))).Main, null));
        var map = ElbowMap();
        map.Add(new MapItem("bTransFit", 3, 1L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        map = ElbowMap();
        map.Add(new MapItem("Tee", 3, 1L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
    }

    [Fact]
    public void Decode_TeeUnsupported_FailClosed()
    {
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "Tee", new MapItem("Tee", 3, 2L))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Remove(TeeMap(), "Tee")).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "InclineFit", new MapItem("InclineFit", 3, 1L))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "bTransFit", new MapItem("bTransFit", 3, 2L))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "L1", new MapItem("L1", 5, 0.0))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "L2", new MapItem("L2", 5, -1.0))).Main, null));
        var map = TeeMap();
        map.Add(new MapItem("Elbow", 3, 1L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        // bTransFit=1 但缺 EFittingVer==1
        map = Replace(TeeMap(), "bTransFit", new MapItem("bTransFit", 3, 1L));
        AssertNull(TchEFittingDecoder.Decode(Build(map).Main, null));
        // MajNor 类型错
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "MajNor$vector3d",
            new MapItem("MajNor$vector3d", 5, 1.0))).Main, null));
        // 非 XY 平面
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(TeeMap(), "MinBr$vector3d",
            new MapItem("MinBr$vector3d", 0x4007, new Vec(0, 0, -1)))).Main, null));
    }

    [Fact]
    public void Decode_ContainerVersionsAndCounts_FailClosed()
    {
        AssertNull(TchEFittingDecoder.Decode(Build(ifVer: 0).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(ifVer: 2).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(fittingVer: 0).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(fittingVer: 1).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(fittingVer: 3).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(edges: 1).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(ptrs: 1).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(ownVer: 2).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(ownVer: 3).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(ownVer: 255).Main, null));
    }

    [Fact]
    public void Decode_WrongTypeMaps_FailClosed()
    {
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "Runtime", new MapItem("Runtime", 5, 2.0))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "Mid", new MapItem("Mid", 5, 1.0))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "Type", new MapItem("Type", 3, 1L))).Main, null));
        AssertNull(TchEFittingDecoder.Decode(Build(Replace(ElbowMap(), "FitSrv", new MapItem("FitSrv", 3, 1L))).Main, null));
    }
}
