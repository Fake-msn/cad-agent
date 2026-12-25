using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchMultiLeaderDecoderTests
{
    private static readonly byte[] FieldNameGbk = { 0xCF, 0xDF, 0xCF, 0xC2, 0xCE, 0xC4, 0xD7, 0xD6, 0xD2, 0xB3, 0xBF, 0xED };

    private static void WriteLegacyFields(TchTestBitWriter w, bool inlineStrings)
    {
        w.BitLong8(1);
        if (inlineStrings) w.InlineStr(FieldNameGbk);
        w.BitShort8(200);
        w.BitDouble(0.0);
    }

    private static void WriteLegacyMultiLeaderTail(
        TchTestBitWriter w, int v2, double x, double y, string s1, string s2, double px, double py)
    {
        w.Bits((ulong)v2, 8);
        w.Bits(1, 8); // +0x178
        w.RawDouble(x);
        w.RawDouble(y);
        w.BitDouble(0.5); // +0x198
        w.Bits(0, 8);     // +0x1e8
        w.InlineStr(Encoding.ASCII.GetBytes(s1));
        w.InlineStr(Encoding.ASCII.GetBytes(s2));
        w.Bits(1, 8); // leader point count
        w.RawDouble(px);
        w.RawDouble(py);
        if (v2 > 1) w.BitDouble(3.0);
        if (v2 >= 3)
        {
            w.BitDouble(-1000.0);
            w.Bits(3, 8);
            w.BitDouble(0.0);
        }
        if (v2 >= 4)
        {
            w.Bits(0, 8);
            w.RawDouble(px);
            w.RawDouble(py);
        }
        if (v2 > 4)
        {
            for (int i = 0; i < 3; i++) w.BitDouble(0.0);
            for (int i = 0; i < 3; i++) w.BitDouble(0.0);
        }
    }

    private static byte[] BuildLegacyV5(
        int v2 = 3, string s1 = "Line1", string s2 = "Line2",
        double layoutRotation = 0.0, double textRotation = 0.0)
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        WriteLegacyFields(w, inlineStrings: true);
        w.Bits(3, 8); // TDbSymbWithText ver
        w.BitDouble(3.5);
        w.BitDouble(textRotation);
        w.BitShort8(7);
        WriteLegacyMultiLeaderTail(w, v2, 123.5, -45.25, s1, s2, 120.0, -50.0);
        return w.ToArray();
    }

    [Fact]
    public void Decode_LegacyInline_TwoLinesJoinedAnchorAndScaledHeight()
    {
        TchTextGeom? g = TchMultiLeaderDecoder.Decode(BuildLegacyV5(), null);

        Assert.NotNull(g);
        Assert.Equal("Line1\nLine2", g!.Text);
        Assert.Equal(123.5, g.X, 3);
        Assert.Equal(-45.25, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3); // 3.5mm × 100
        Assert.Equal(0.0, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyRotation_LayoutPlusTextNormalized()
    {
        TchTextGeom? sum = TchMultiLeaderDecoder.Decode(
            BuildLegacyV5(layoutRotation: 0.5, textRotation: 0.25), null);
        Assert.NotNull(sum);
        Assert.Equal(0.75, sum!.RotationRad, 6);

        TchTextGeom? wrapped = TchMultiLeaderDecoder.Decode(
            BuildLegacyV5(layoutRotation: 6.0, textRotation: 0.5), null);
        Assert.NotNull(wrapped);
        Assert.Equal(6.5 - 2.0 * Math.PI, wrapped!.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyInline_EmptySecondLine_ReturnsSingleLine()
    {
        TchTextGeom? g = TchMultiLeaderDecoder.Decode(BuildLegacyV5(s2: ""), null);

        Assert.NotNull(g);
        Assert.Equal("Line1", g!.Text);
    }

    [Fact]
    public void Decode_LegacyInline_V2Five_TailFieldsStillDecoded()
    {
        TchTextGeom? g = TchMultiLeaderDecoder.Decode(BuildLegacyV5(v2: 5), null);

        Assert.NotNull(g);
        Assert.Equal("Line1\nLine2", g!.Text);
        Assert.Equal(350.0, g.Height, 3);
    }

    [Fact]
    public void Decode_LegacyV6StreamContainer_ReadsStringsFromTextStream()
    {
        var main = new TchTestBitWriter();
        main.Bits(6, 8);
        main.BitDouble(50.0);
        main.BitDouble(0.0);
        main.Bits(0, 8);
        WriteLegacyFields(main, inlineStrings: false);
        main.Bits(3, 8);
        main.BitDouble(3.5);
        main.BitDouble(0.0);
        main.BitShort8(7);
        main.Bits(3, 8);
        main.Bits(1, 8);
        main.RawDouble(10.0);
        main.RawDouble(20.0);
        main.BitDouble(0.5);
        main.Bits(0, 8);
        main.Bits(1, 8);
        main.RawDouble(11.0);
        main.RawDouble(19.0);
        main.BitDouble(3.0);
        main.BitDouble(-1000.0);
        main.Bits(3, 8);
        main.BitDouble(0.0);
        var text = new TchTestBitWriter();
        text.Utf16Str("线下文字页宽");
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("T1");
        text.Utf16Str("T2");

        TchTextGeom? g = TchMultiLeaderDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("T1\nT2", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(175.0, g.Height, 3); // 3.5 × 50
    }

    [Fact]
    public void Decode_FieldTableUnknownType_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLong8(1);
        w.InlineStr(FieldNameGbk);
        w.BitShort8(5); // 未支持的字段值类型

        Assert.Null(TchMultiLeaderDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacyV5();
        for (int len = 0; len < full.Length; len++)
        {
            Assert.Null(TchMultiLeaderDecoder.Decode(full[..len], null));
        }
    }

    [Fact]
    public void Decode_NonFiniteAnchorOrHeight_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        WriteLegacyFields(w, inlineStrings: true);
        w.Bits(3, 8);
        w.BitDouble(0.0); // 非正字高
        w.BitDouble(0.0);
        w.BitShort8(7);
        WriteLegacyMultiLeaderTail(w, 3, 1.0, 2.0, "A", "", 1.0, 1.0);
        Assert.Null(TchMultiLeaderDecoder.Decode(w.ToArray(), null));

        var w2 = new TchTestBitWriter();
        w2.Bits(5, 8);
        w2.BitDouble(100.0);
        w2.BitDouble(0.0);
        w2.Bits(0, 8);
        WriteLegacyFields(w2, inlineStrings: true);
        w2.Bits(3, 8);
        w2.BitDouble(3.5);
        w2.BitDouble(0.0);
        w2.BitShort8(7);
        WriteLegacyMultiLeaderTail(w2, 3, double.NaN, 2.0, "A", "", 1.0, 1.0);
        Assert.Null(TchMultiLeaderDecoder.Decode(w2.ToArray(), null));
    }

    [Fact]
    public void Decode_UnsupportedVerOrOwnVer_ReturnsNull()
    {
        Assert.Null(TchMultiLeaderDecoder.Decode(new byte[] { 0x07, 0x11 }, null));
        Assert.Null(TchMultiLeaderDecoder.Decode(new byte[] { 0x08, 0x11, 0x00 }, null));
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        WriteLegacyFields(w, inlineStrings: true);
        w.Bits(4, 8); // legacy 路不支持 vw>=4
        Assert.Null(TchMultiLeaderDecoder.Decode(w.ToArray(), null));
    }

    private static string EncV8(string target, int y = 0xdf, int xor = 0x09)
    {
        string u = "A" + target[0] + "B" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ xor) & 0xffff;
            sb.Append((char)(y + w / 26)).Append((char)(y + w % 26));
        }
        return sb.ToString();
    }

    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";
    private const string Guid2 = "{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}";

    private static (byte[] main, byte[] text) BuildV8(double layoutRotation = 0.0, double textRotation = 0.0)
    {
        var main = new TchTestBitWriter();
        main.Bits(10, 8);       // ver
        main.Bits(0x11, 8);     // ver18
        main.BitLong8(1);       // fieldCnt
        main.BitShort8(200);    // field type double
        main.BitDouble(0.0);    // field value
        main.Bits(4, 8);        // TDbSymbWithText ver
        main.Bits(0x11, 8);     // own ver18
        main.Bits(7, 8);        // ML ver2
        main.Bits(0x11, 8);     // own ver18
        main.RawDouble(100.0);  // anchor X
        main.RawDouble(-200.0); // anchor Y
        main.RawDouble(99.0);   // leader point X (count=1)
        main.RawDouble(-199.0); // leader point Y
        main.RawDouble(101.0);  // p228 X
        main.RawDouble(-201.0); // p228 Y
        for (int i = 0; i < 3; i++) main.BitDouble(0.0); // p240
        for (int i = 0; i < 3; i++) main.BitDouble(0.0); // p258

        var text = new TchTestBitWriter();
        text.Utf16Str(Guid1);
        text.Utf16Str(EncV8("50.0")); // d8
        text.Utf16Str(EncV8(layoutRotation.ToString(System.Globalization.CultureInfo.InvariantCulture))); // d10
        text.Utf16Str(EncV8("0"));    // tbf
        text.Utf16Str("线下文字页宽");
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(Guid2);
        text.Utf16Str(EncV8("0"));    // layout 串
        text.Utf16Str(EncV8("3.5"));  // paper height
        text.Utf16Str(EncV8(textRotation.ToString(System.Globalization.CultureInfo.InvariantCulture)));    // +0x160
        text.Utf16Str(EncV8("7"));    // +0x170
        text.Utf16Str(EncV8("1"));    // +0x178
        text.Utf16Str(EncV8("0.5"));  // +0x198
        text.Utf16Str(EncV8("0"));    // +0x1e8
        text.Utf16Str("第一行");
        text.Utf16Str("第二行");
        text.Utf16Str(EncV8("1"));    // point count
        text.Utf16Str(EncV8("3.0"));  // +0x1e0
        text.Utf16Str(EncV8("-1000")); // +0x210
        text.Utf16Str(EncV8("3"));    // +0x17c
        text.Utf16Str(EncV8("0"));    // +0x218
        text.Utf16Str(EncV8("0"));    // +0x224
        return (main.ToArray(), text.ToArray());
    }

    [Fact]
    public void Decode_V8Encrypted_YzxAnchorAndMultiline()
    {
        var (main, text) = BuildV8();

        TchTextGeom? g = TchMultiLeaderDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("第一行\n第二行", g!.Text);
        Assert.Equal(100.0, g.X, 3);
        Assert.Equal(-200.0, g.Y, 3);
        Assert.Equal(175.0, g.Height, 3); // 3.5 × 50
    }

    [Fact]
    public void Decode_V8Encrypted_LayoutRotationApplied()
    {
        var (main, text) = BuildV8(layoutRotation: 5.7667, textRotation: 0.0);
        TchTextGeom? g = TchMultiLeaderDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(5.7667, g!.RotationRad, 4);
    }

    [Fact]
    public void Decode_V8TruncatedMainOrText_ReturnsNull()
    {
        var (main, text) = BuildV8();
        Assert.Null(TchMultiLeaderDecoder.Decode(main, null));
        for (int len = 0; len < main.Length; len += 3)
            Assert.Null(TchMultiLeaderDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len += 7)
            Assert.Null(TchMultiLeaderDecoder.Decode(main, text[..len]));
    }
}
