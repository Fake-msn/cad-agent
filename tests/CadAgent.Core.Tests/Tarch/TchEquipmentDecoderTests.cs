using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchEquipmentDecoderTests
{
    private readonly record struct Vec(double X, double Y, double Z);

    private const string LayoutGuid0 = "{00000000-0000-0000-0000-000000000000}";
    private const string LayoutGuid100 = "{00010000-0000-0000-0000-000000000000}";
    private const string BaseGuid = "{11111111-1111-1111-1111-111111111111}";
    private const int KeyV8 = 0x11;

    // TgDataEncrypt 逆变换（镜像 TchEncDim2DecoderTests.Encode；keyVer==0x11 对应 v10=false）。
    private static string Encode(string plain, int y, int xor)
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
            if (h == 0) list.Add(0x50); // code 5, counter 0 → 0
            else if (h <= 0xFF)
            {
                list.Add(0x51);
                list.Add((byte)h);
            }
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

    private static byte[] DefaultHandles() => HandleBytes(0x5C64, 0);

    private static void WriteStr(TchTestBitWriter main, TchTestBitWriter? text, string s)
    {
        if (text is not null) text.Utf16Str(s);
        else main.InlineStr(Encoding.ASCII.GetBytes(s));
    }

    private static void WritePoint(TchTestBitWriter w, Vec p)
    {
        w.BitDouble(p.X);
        w.BitDouble(p.Y);
        w.BitDouble(p.Z);
    }

    // 生成 ver=5（内联串）或 ver=6（文本流）legacy 容器负载。
    private static (byte[] Main, byte[] Text, byte[] Handles) BuildLegacy(
        int ver = 5,
        double d8 = 150.0,
        double d10 = 0.0,
        int tbf = 0,
        int entityFieldsCount = 0,
        bool xdmNonEmpty = false,
        int nodeVer = 1,
        int nodeFlag = 1,
        int ifaceCount = 0,
        string nodeLabel = "",
        int eqVer = 3,
        string label = "TwtSys(00000079)",
        Vec? loc = null,
        Vec? ins = null,
        Vec? dir = null,
        double d208 = 1.0,
        bool flag220 = true,
        int mirror = 0,
        double d210 = 0.0,
        double d218 = 1.0,
        double d228 = 0.0,
        double d230 = 0.0,
        double d238 = 0.0,
        double d240 = 0.33,
        bool autoScale = true,
        bool badSelectorAtLoc = false,
        byte[]? handles = null)
    {
        Vec l = loc ?? new Vec(10, 20, 0);
        Vec i = ins ?? new Vec(10, 20, 0);
        Vec d = dir ?? new Vec(1, 0, 0);
        var m = new TchTestBitWriter();
        var t = ver == 6 ? new TchTestBitWriter() : null;
        m.Bits((ulong)ver, 8);
        m.BitDouble(d8);
        m.BitDouble(d10);
        m.Bits((ulong)tbf, 8);
        if (entityFieldsCount == 0) m.BitLongZero(); else m.BitLong8((byte)entityFieldsCount);
        if (ver == 6)
        {
            t!.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
            if (xdmNonEmpty)
            {
                t.Utf16Str("T20V9_key");
                m.BitLong8(5);
                m.BitDouble(1.5);
            }
            t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        }
        m.Bits((ulong)nodeVer, 8);
        m.Bits((ulong)nodeFlag, 8);
        m.Bits((ulong)ifaceCount, 8);
        WriteStr(m, t, nodeLabel);
        m.Bits((ulong)eqVer, 8);
        // eqVer 3 legacy 支路：hardptr×2 在句柄流（不占主/文本流）。
        WriteStr(m, t, label);
        if (badSelectorAtLoc)
        {
            m.Bits(0b11, 2);
            return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>(), handles ?? DefaultHandles());
        }
        WritePoint(m, l);
        WritePoint(m, i);
        WritePoint(m, d);
        m.BitDouble(d208);
        m.Bit(flag220);
        m.Bits((ulong)mirror, 8);
        m.BitDouble(d210);
        m.BitDouble(d218);
        if (eqVer >= 2)
        {
            m.BitDouble(d228);
            m.BitDouble(d230);
            m.BitDouble(d238);
            m.BitDouble(d240);
            if (eqVer > 2) m.Bit(autoScale);
        }
        return (m.ToArray(), t?.ToArray() ?? Array.Empty<byte>(), handles ?? DefaultHandles());
    }

    // 生成 ver=10（V8 加密文本流）容器负载。
    private static (byte[] Main, byte[] Text, byte[] Handles) BuildV10(
        int ver = 10,
        int key = KeyV8,
        string layoutGuid = LayoutGuid0,
        double d8 = 50.0,
        double d10 = 0.0,
        int flags = 0,
        int entityFieldsCount = 0,
        bool xdmNonEmpty = false,
        string baseGuid = BaseGuid,
        int baseByte = 0,
        int nodeVer = 1,
        int nodeFlag = 1,
        int ifaceCount = 0,
        string nodeLabel = "",
        int eqVer = 4,
        int eqKey = KeyV8,
        string label = "TwtSys(00000079)",
        Vec? loc = null,
        Vec? ins = null,
        Vec? dir = null,
        double d208 = 1.0,
        int flag220 = 1,
        int mirror = 0,
        double d210 = 0.0,
        double d218 = 1.0,
        double d228 = 0.0,
        double d230 = 0.0,
        double d238 = 0.0,
        double d240 = 0.0,
        int autoScale = 1,
        byte[]? handles = null,
        string? encD8Override = null,
        string? encBaseByteOverride = null,
        string? encD208Override = null)
    {
        Vec l = loc ?? new Vec(106252.19370259097, 69157.9402377213, 0);
        Vec i = ins ?? new Vec(106252.19370259097, 69157.9402377213, 0);
        Vec d = dir ?? new Vec(1, 0, 0);
        // 解密参数由布局 GUID 决定；layout 0 → Keys(0x11,0)=(0x9d2,0xdf)，xor=0x09。
        (int xKey, int yKey) = TchEncDim2Decoder.Keys(KeyV8, TchPayloadCodec.LayoutOf(layoutGuid));
        int xor = (xKey >> 8) & 0xff;
        string E(string plain) => Encode(plain, yKey, xor);
        string F(double v) => E(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        string I(int v) => E(v.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var m = new TchTestBitWriter();
        var t = new TchTestBitWriter();
        m.Bits((ulong)ver, 8);
        m.Bits((ulong)key, 8);
        t.Utf16Str(layoutGuid);
        t.Utf16Str(encD8Override ?? F(d8));
        t.Utf16Str(F(d10));
        t.Utf16Str(I(flags));
        if (entityFieldsCount == 0) m.BitLongZero(); else m.BitLong8((byte)entityFieldsCount);
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        if (xdmNonEmpty)
        {
            t.Utf16Str("T20V9_key");
            m.BitLong8(5);
            m.BitDouble(1.5);
        }
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(baseGuid);
        t.Utf16Str(encBaseByteOverride ?? I(baseByte));
        m.Bits((ulong)nodeVer, 8);
        m.Bits((ulong)nodeFlag, 8);
        m.Bits((ulong)ifaceCount, 8);
        t.Utf16Str(nodeLabel);
        m.Bits((ulong)eqVer, 8);
        if (eqVer == 3)
        {
            // 未观测的 (ver10, eqVer3) 交叉负载：按 eqVer=3 支路本体写入（串走文本流，点/标量走主流，
            // 点序 X,Y,Z）；结构上若无组合守卫即可被解出 → 用于钉住组合守卫（删守卫此负载会被错误接受）。
            t.Utf16Str(label);
            WritePoint(m, l);
            WritePoint(m, i);
            WritePoint(m, d);
            m.BitDouble(d208);
            m.Bit(flag220 != 0);
            m.Bits((ulong)mirror, 8);
            m.BitDouble(d210);
            m.BitDouble(d218);
            m.BitDouble(d228);
            m.BitDouble(d230);
            m.BitDouble(d238);
            m.BitDouble(d240);
            m.Bit(autoScale != 0);
            return (m.ToArray(), t.ToArray(), handles ?? HandleBytes(0x31, 0));
        }
        m.Bits((ulong)eqKey, 8);
        t.Utf16Str(label);
        // 加密路 Point3d/Vector3d：主流 3×BitDouble，流内顺序 (Y, Z, X)。
        WritePoint(m, new Vec(l.Y, l.Z, l.X));
        WritePoint(m, new Vec(i.Y, i.Z, i.X));
        WritePoint(m, new Vec(d.Y, d.Z, d.X));
        t.Utf16Str(encD208Override ?? F(d208));
        t.Utf16Str(I(flag220));
        t.Utf16Str(I(mirror));
        t.Utf16Str(F(d210));
        t.Utf16Str(F(d218));
        t.Utf16Str(F(d228));
        t.Utf16Str(F(d230));
        t.Utf16Str(F(d238));
        t.Utf16Str(F(d240));
        t.Utf16Str(I(autoScale));
        return (m.ToArray(), t.ToArray(), handles ?? HandleBytes(0x31, 0));
    }

    [Fact]
    public void Decode_LegacyV5_Default_AllFieldsAndMarker()
    {
        var (main, _, handles) = BuildLegacy();

        TchEquipmentGeom? g = TchEquipmentDecoder.Decode(main, null, handles);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(150.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(0, g.Flags);
        Assert.Equal(1, g.NodeVersion);
        Assert.Equal(1, g.NodeFlag150);
        Assert.Equal("", g.NodeLabel);
        Assert.Equal(3, g.EquipmentVersion);
        Assert.Equal(0, g.EncryptionKey);
        Assert.Equal("TwtSys(00000079)", g.Label);
        Assert.Equal(0x5C64UL, g.Block2dHandle);
        Assert.Equal(0UL, g.Block3dHandle);
        Assert.Equal((10.0, 20.0, 0.0), (g.LocationX, g.LocationY, g.LocationZ));
        Assert.Equal((10.0, 20.0, 0.0), (g.InsertX, g.InsertY, g.InsertZ));
        Assert.Equal((1.0, 0.0, 0.0), (g.DirectionX, g.DirectionY, g.DirectionZ));
        Assert.Equal(1.0, g.ScaleX);
        Assert.True(g.Flag220);
        Assert.Equal(0, g.MirrorFlags);
        Assert.Equal(0.0, g.Field210);
        Assert.Equal(1.0, g.Field218);
        Assert.Equal(0.0, g.Field228);
        Assert.Equal(0.0, g.Field230);
        Assert.Equal(0.0, g.Field238);
        Assert.Equal(0.33, g.Field240);
        Assert.True(g.AutoScale);
        Assert.Null(g.LayoutGuid);
        Assert.Null(g.BaseGuid);
        Assert.Single(g.InsertMarker);
        Assert.Equal((10.0, 20.0), g.InsertMarker[0]);
    }

    [Fact]
    public void Decode_LegacyV6_TextStreamStrings_Accepted()
    {
        var (main, text, handles) = BuildLegacy(
            ver: 6, d8: 100.0, nodeLabel: "", label: "TWTSYS(00000386)",
            loc: new Vec(834.2599397159647, 73149.99959025605, 0),
            ins: new Vec(834.2599397159647, 73149.99959025605, 0),
            dir: new Vec(1.0, -7.45e-11, 0),
            d208: 650.0, d210: 250.0, d218: 0.5, d230: 200.0, d240: -1e61, autoScale: false,
            handles: HandleBytes(0x29CC, 0x29D6));

        TchEquipmentGeom? g = TchEquipmentDecoder.Decode(main, text, handles);

        Assert.NotNull(g);
        Assert.Equal(6, g!.Version);
        Assert.Equal(100.0, g.ScaleD8);
        Assert.Equal("TWTSYS(00000386)", g.Label);
        Assert.Equal(0, g.EncryptionKey);
        Assert.Equal(0x29CCUL, g.Block2dHandle);
        Assert.Equal(0x29D6UL, g.Block3dHandle);
        Assert.Equal(834.2599397159647, g.InsertX, 9);
        Assert.Equal(73149.99959025605, g.InsertY, 9);
        Assert.Equal(650.0, g.ScaleX);
        Assert.Equal(250.0, g.Field210);
        Assert.Equal(0.5, g.Field218);
        Assert.Equal(200.0, g.Field230);
        Assert.Equal(-1e61, g.Field240);
        Assert.False(g.AutoScale);
        Assert.Equal((834.2599397159647, 73149.99959025605), g.InsertMarker[0]);
    }

    [Fact]
    public void Decode_V10Encrypted_Default_AllFieldsAndPointReorder()
    {
        var (main, text, handles) = BuildV10(
            loc: new Vec(106252.19370259097, 69157.9402377213, 0),
            ins: new Vec(106252.19370259097, 69157.9402377213, 0),
            dir: new Vec(1, 0, 0));

        TchEquipmentGeom? g = TchEquipmentDecoder.Decode(main, text, handles);

        Assert.NotNull(g);
        Assert.Equal(10, g!.Version);
        Assert.Equal(50.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(0, g.Flags);
        Assert.Equal(1, g.NodeVersion);
        Assert.Equal(1, g.NodeFlag150);
        Assert.Equal("", g.NodeLabel);
        Assert.Equal(4, g.EquipmentVersion);
        Assert.Equal(KeyV8, g.EncryptionKey);
        Assert.Equal("TwtSys(00000079)", g.Label);
        Assert.Equal(LayoutGuid0, g.LayoutGuid);
        Assert.Equal(BaseGuid, g.BaseGuid);
        Assert.Equal(0x31UL, g.Block2dHandle);
        Assert.Equal(0UL, g.Block3dHandle);
        Assert.Equal(106252.19370259097, g.LocationX, 9);
        Assert.Equal(69157.9402377213, g.LocationY, 9);
        Assert.Equal(0.0, g.LocationZ);
        Assert.Equal(106252.19370259097, g.InsertX, 9);
        Assert.Equal(69157.9402377213, g.InsertY, 9);
        Assert.Equal((1.0, 0.0, 0.0), (g.DirectionX, g.DirectionY, g.DirectionZ));
        Assert.Equal(1.0, g.ScaleX);
        Assert.True(g.Flag220);
        Assert.Equal(0, g.MirrorFlags);
        Assert.Equal(0.0, g.Field210);
        Assert.Equal(1.0, g.Field218);
        Assert.Equal(0.0, g.Field240);
        Assert.True(g.AutoScale);
        Assert.Equal((106252.19370259097, 69157.9402377213), g.InsertMarker[0]);
    }

    [Fact]
    public void Decode_V10Encrypted_Layout100AndNodeVer0_Mirror3_Accepted()
    {
        // 布局 100 触发 Keys(0x11, >=100) → Y=0xc6 分支（编码用同参数）；nodeVer=0、mirror=3 亦可解。
        var (main, text, handles) = BuildV10(
            layoutGuid: LayoutGuid100, nodeVer: 0, mirror: 3,
            loc: new Vec(1.5, 2.5, 0), ins: new Vec(1.5, 2.5, 0), dir: new Vec(0, 1, 0));

        TchEquipmentGeom? g = TchEquipmentDecoder.Decode(main, text, handles);

        Assert.NotNull(g);
        Assert.Equal(LayoutGuid100, g!.LayoutGuid);
        Assert.Equal(0, g.NodeVersion);
        Assert.Equal(3, g.MirrorFlags);
        Assert.Equal((1.5, 2.5, 0.0), (g.InsertX, g.InsertY, g.InsertZ));
        Assert.Equal((0.0, 1.0, 0.0), (g.DirectionX, g.DirectionY, g.DirectionZ));
    }

    [Fact]
    public void Decode_Legacy_Mirror3_Accepted()
    {
        var (main, _, handles) = BuildLegacy(mirror: 3);
        TchEquipmentGeom? g = TchEquipmentDecoder.Decode(main, null, handles);
        Assert.NotNull(g);
        Assert.Equal(3, g!.MirrorFlags);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(255)]
    public void Decode_UnsupportedVersion_FailClosed(int ver)
    {
        var (main, _, handles) = BuildLegacy(ver: ver);
        Assert.Null(TchEquipmentDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_NullEmptyOrMissingHandleStream_FailClosed()
    {
        var (main, _, handles) = BuildLegacy();
        Assert.Null(TchEquipmentDecoder.Decode(null, null, handles));
        Assert.Null(TchEquipmentDecoder.Decode(Array.Empty<byte>(), null, handles));
        Assert.Null(TchEquipmentDecoder.Decode(main, null, null));
        Assert.Null(TchEquipmentDecoder.Decode(main, null, Array.Empty<byte>()));
        var (v6main, v6text, v6handles) = BuildLegacy(ver: 6);
        Assert.Null(TchEquipmentDecoder.Decode(v6main, null, v6handles));
        Assert.Null(TchEquipmentDecoder.Decode(v6main, Array.Empty<byte>(), v6handles));
        var (v10main, v10text, v10handles) = BuildV10();
        Assert.Null(TchEquipmentDecoder.Decode(v10main, null, v10handles));
        Assert.Null(TchEquipmentDecoder.Decode(v10main, Array.Empty<byte>(), v10handles));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_LegacyTbfFlagsNonZero_FailClosed(int tbf)
    {
        Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(ver: 5, tbf: tbf).Main, null, DefaultHandles()));
        var (m6, t6, h6) = BuildLegacy(ver: 6, tbf: tbf);
        Assert.Null(TchEquipmentDecoder.Decode(m6, t6, h6));
    }

    [Fact]
    public void Decode_NonFiniteHeaderDoublesAndTbf_FailClosed()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d8: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d10: bad).Main, null, DefaultHandles()));
        }
        // ver10 flags 非 0（加密串 "1"）→ fail-closed。
        var (m, t, h) = BuildV10(flags: 1);
        Assert.Null(TchEquipmentDecoder.Decode(m, t, h));
    }

    [Fact]
    public void Decode_EntityFieldsNonZero_FailClosed()
    {
        Assert.Null(TchEquipmentDecoder.Decode(
            BuildLegacy(ver: 5, entityFieldsCount: 1).Main, null, DefaultHandles()));
        var (m, t, h) = BuildV10(entityFieldsCount: 1);
        Assert.Null(TchEquipmentDecoder.Decode(m, t, h));
    }

    [Fact]
    public void Decode_NonEmptyXDataMap_FailClosed()
    {
        var (m6, t6, h6) = BuildLegacy(ver: 6, xdmNonEmpty: true);
        Assert.Null(TchEquipmentDecoder.Decode(m6, t6, h6));
        var (m10, t10, h10) = BuildV10(xdmNonEmpty: true);
        Assert.Null(TchEquipmentDecoder.Decode(m10, t10, h10));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x10)]
    [InlineData(0x12)]
    public void Decode_V10EncryptionKeyUnsupported_FailClosed(int key)
    {
        var (main, text, handles) = BuildV10(key: key);
        Assert.Null(TchEquipmentDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_V10InvalidLayoutOrBaseGuid_FailClosed()
    {
        var badGuid = BuildV10(layoutGuid: "{ABCDEFGH-0000-0000-0000-000000000000}");
        Assert.Null(TchEquipmentDecoder.Decode(badGuid.Main, badGuid.Text, badGuid.Handles));
        var noBrace = BuildV10(layoutGuid: "00000000-0000-0000-0000-000000000000");
        Assert.Null(TchEquipmentDecoder.Decode(noBrace.Main, noBrace.Text, noBrace.Handles));
        var badBase = BuildV10(baseGuid: "not-a-guid");
        Assert.Null(TchEquipmentDecoder.Decode(badBase.Main, badBase.Text, badBase.Handles));
    }

    [Fact]
    public void Decode_V10BaseByteNonZero_FailClosed()
    {
        var (main, text, handles) = BuildV10(baseByte: 1);
        Assert.Null(TchEquipmentDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_V10CorruptEncryptedString_FailClosed()
    {
        var bad = BuildV10(encD8Override: "ab"); // 非数字（解密后非法）
        Assert.Null(TchEquipmentDecoder.Decode(bad.Main, bad.Text, bad.Handles));
        var odd = BuildV10(encD8Override: "abc");
        Assert.Null(TchEquipmentDecoder.Decode(odd.Main, odd.Text, odd.Handles));
        var inf = BuildV10(encD8Override: Encode("1e400", 0xdf, 0x09));
        Assert.Null(TchEquipmentDecoder.Decode(inf.Main, inf.Text, inf.Handles));
        var badBase = BuildV10(encBaseByteOverride: Encode("1e400", 0xdf, 0x09));
        Assert.Null(TchEquipmentDecoder.Decode(badBase.Main, badBase.Text, badBase.Handles));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(255)]
    public void Decode_NodeVersionUnsupported_FailClosed(int nodeVer)
    {
        Assert.Null(TchEquipmentDecoder.Decode(
            BuildLegacy(nodeVer: nodeVer).Main, null, DefaultHandles()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(255)]
    public void Decode_NodeFlag150Unobserved_FailClosed(int nodeFlag)
    {
        Assert.Null(TchEquipmentDecoder.Decode(
            BuildLegacy(nodeFlag: nodeFlag).Main, null, DefaultHandles()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    public void Decode_InterfaceCountNonZero_FailClosed(int ifaceCount)
    {
        Assert.Null(TchEquipmentDecoder.Decode(
            BuildLegacy(ifaceCount: ifaceCount).Main, null, DefaultHandles()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(255)]
    public void Decode_EquipmentVersionUnsupported_FailClosed(int eqVer)
    {
        Assert.Null(TchEquipmentDecoder.Decode(
            BuildLegacy(eqVer: eqVer).Main, null, DefaultHandles()));
    }

    [Fact]
    public void Decode_EqVer4WithNonV10_FailClosed()
    {
        // eqVer=4 加密支路仅观测 ver=10 组合；ver=6 + eqVer=4 未观测 → fail-closed。
        var (main, text, handles) = BuildLegacy(ver: 6, eqVer: 4);
        Assert.Null(TchEquipmentDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_UnobservedVerEqVerCombos_FailClosed()
    {
        // 观测组合仅 (ver=5|6, eqVer=3) 与 (ver=10, eqVer=4)；交叉组合未观测 → fail-closed。
        // (ver10, eqVer3) 负载按 eqVer=3 支路结构写出：删组合守卫即会被错误接受（非空洞负向）。
        var (v10main, v10text, v10handles) = BuildV10(eqVer: 3);
        Assert.Null(TchEquipmentDecoder.Decode(v10main, v10text, v10handles));
        var (v5main, _, v5handles) = BuildLegacy(ver: 5, eqVer: 4);
        Assert.Null(TchEquipmentDecoder.Decode(v5main, null, v5handles));
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x12)]
    public void Decode_V10EqKeyUnsupported_FailClosed(int eqKey)
    {
        var (main, text, handles) = BuildV10(eqKey: eqKey);
        Assert.Null(TchEquipmentDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_MissingOrMalformedHandles_FailClosed()
    {
        var (main, _, _) = BuildLegacy();
        Assert.Null(TchEquipmentDecoder.Decode(main, null, HandleBytes(0x5C64))); // 缺 block3d
        Assert.Null(TchEquipmentDecoder.Decode(main, null, new byte[] { 0x52, 0x5C })); // 截断
        Assert.Null(TchEquipmentDecoder.Decode(main, null, new byte[] { 0xE1, 0x00, 0x50 })); // 非法 form
        Assert.Null(TchEquipmentDecoder.Decode(main, null, new byte[] { 0x52, 0x5C, 0x64, 0xE1 }));
    }

    [Fact]
    public void Decode_LegacyNonFinitePointOrDirection_FailClosed()
    {
        foreach (Vec bad in new[]
        {
            new Vec(double.NaN, 0, 0), new Vec(0, double.PositiveInfinity, 0), new Vec(0, 0, double.NegativeInfinity),
        })
        {
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(loc: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(ins: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(dir: bad).Main, null, DefaultHandles()));
        }
    }

    [Fact]
    public void Decode_V10NonFinitePointOrDirection_FailClosed()
    {
        foreach (Vec bad in new[]
        {
            new Vec(double.NaN, 0, 0), new Vec(0, double.PositiveInfinity, 0), new Vec(0, 0, double.NegativeInfinity),
        })
        {
            var a = BuildV10(loc: bad);
            Assert.Null(TchEquipmentDecoder.Decode(a.Main, a.Text, a.Handles));
            var b = BuildV10(ins: bad);
            Assert.Null(TchEquipmentDecoder.Decode(b.Main, b.Text, b.Handles));
            var c = BuildV10(dir: bad);
            Assert.Null(TchEquipmentDecoder.Decode(c.Main, c.Text, c.Handles));
        }
    }

    [Fact]
    public void Decode_LegacyNonFiniteScalars_FailClosed()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d208: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d210: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d218: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d228: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d230: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d238: bad).Main, null, DefaultHandles()));
            Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(d240: bad).Main, null, DefaultHandles()));
        }
    }

    [Fact]
    public void Decode_V10EncryptedScalarOverflow_FailClosed()
    {
        // 加密明文 "1e400" 通过 DecString 白名单、double.TryParse 溢出为 +Inf → 必须由标量 Finite 守卫
        // （d208 等 7 项）拒绝；NaN/Infinity 明文会先在 DecString 白名单被拒，命中不了该守卫。
        (int xKey, int yKey) = TchEncDim2Decoder.Keys(KeyV8, 0);
        int xor = (xKey >> 8) & 0xff;
        var (main, text, handles) = BuildV10(encD208Override: Encode("1e400", yKey, xor));
        Assert.Null(TchEquipmentDecoder.Decode(main, text, handles));
    }

    [Fact]
    public void Decode_V10NonFiniteScalars_FailClosed()
    {
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var a = BuildV10(d208: bad);
            Assert.Null(TchEquipmentDecoder.Decode(a.Main, a.Text, a.Handles));
            var b = BuildV10(d210: bad);
            Assert.Null(TchEquipmentDecoder.Decode(b.Main, b.Text, b.Handles));
            var c = BuildV10(d218: bad);
            Assert.Null(TchEquipmentDecoder.Decode(c.Main, c.Text, c.Handles));
            var d = BuildV10(d228: bad);
            Assert.Null(TchEquipmentDecoder.Decode(d.Main, d.Text, d.Handles));
            var e = BuildV10(d230: bad);
            Assert.Null(TchEquipmentDecoder.Decode(e.Main, e.Text, e.Handles));
            var f = BuildV10(d238: bad);
            Assert.Null(TchEquipmentDecoder.Decode(f.Main, f.Text, f.Handles));
            var h = BuildV10(d240: bad);
            Assert.Null(TchEquipmentDecoder.Decode(h.Main, h.Text, h.Handles));
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(255)]
    public void Decode_LegacyMirrorFlagsUnobserved_FailClosed(int mirror)
    {
        Assert.Null(TchEquipmentDecoder.Decode(BuildLegacy(mirror: mirror).Main, null, DefaultHandles()));
    }

    [Fact]
    public void Decode_V10InvalidEncryptedBoolOrMirror_FailClosed()
    {
        var a = BuildV10(flag220: 2);
        Assert.Null(TchEquipmentDecoder.Decode(a.Main, a.Text, a.Handles));
        var b = BuildV10(autoScale: -1);
        Assert.Null(TchEquipmentDecoder.Decode(b.Main, b.Text, b.Handles));
        var c = BuildV10(mirror: 4);
        Assert.Null(TchEquipmentDecoder.Decode(c.Main, c.Text, c.Handles));
        var d = BuildV10(mirror: -1);
        Assert.Null(TchEquipmentDecoder.Decode(d.Main, d.Text, d.Handles));
    }

    [Fact]
    public void Decode_StrictBitDoubleSelector3_FailClosed()
    {
        var (main, _, handles) = BuildLegacy(badSelectorAtLoc: true);
        Assert.Null(TchEquipmentDecoder.Decode(main, null, handles));
    }

    [Fact]
    public void Decode_TruncatedMain_FailClosed()
    {
        var (main, text, handles) = BuildV10();
        foreach (int len in new[] { 1, 3, 8, 20, 40, main.Length - 1 })
        {
            if (len <= 0 || len >= main.Length) continue;
            Assert.Null(TchEquipmentDecoder.Decode(main[..len], text, handles));
        }
        var (m5, _, h5) = BuildLegacy();
        foreach (int len in new[] { 1, 4, 16, 30, m5.Length - 1 })
        {
            if (len <= 0 || len >= m5.Length) continue;
            Assert.Null(TchEquipmentDecoder.Decode(m5[..len], null, h5));
        }
    }
}
