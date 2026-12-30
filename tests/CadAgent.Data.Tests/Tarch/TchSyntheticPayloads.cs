// 合成天正负载测试助手（Data.Tests 用）：最小 MSB-first 位写入器 + TCH_DIMENSION2(V5/V10) 与 TCH_WALL(V5) 构造器。
using System.Text;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tests.Tarch;

internal sealed class TchBitWriter
{
    private readonly List<byte> _bytes = new();
    private long _pos;

    public void Bits(ulong value, int count)
    {
        for (int shift = count - 1; shift >= 0; shift--)
        {
            if (_pos % 8 == 0)
            {
                _bytes.Add(0);
            }
            if (((value >> shift) & 1) != 0)
            {
                _bytes[^1] |= (byte)(0x80 >> (int)(_pos % 8));
            }
            _pos++;
        }
    }

    public void BitShort8(long v)
    {
        Bits(0b01, 2);
        Bits((ulong)v, 8);
    }

    public void BitLong8(byte n)
    {
        Bits(0b01, 2);
        Bits(n, 8);
    }

    public void BitLongZero() => Bits(0b10, 2);

    public void RawDouble(double v)
    {
        long bits = BitConverter.DoubleToInt64Bits(v);
        for (int i = 0; i < 8; i++)
        {
            Bits((ulong)((bits >> (8 * i)) & 0xff), 8);
        }
    }

    public void BitDouble(double v)
    {
        if (v == 1.0)
        {
            Bits(0b01, 2);
        }
        else if (v == 0.0)
        {
            Bits(0b10, 2);
        }
        else
        {
            Bits(0b00, 2);
            RawDouble(v);
        }
    }

    public void InlineStr(string s) => InlineStr(Encoding.ASCII.GetBytes(s));

    public void InlineStr(byte[] bytes)
    {
        BitShort8(bytes.Length + 1);
        foreach (byte b in bytes)
        {
            Bits(b, 8);
        }
        Bits(0, 8);
    }

    public void Utf16Str(string s)
    {
        BitShort8(s.Length);
        foreach (char c in s)
        {
            Bits((ulong)(c & 0xff), 8);
            Bits((ulong)(c >> 8), 8);
        }
    }

    public byte[] ToArray() => _bytes.ToArray();
}

internal static class TchSyntheticPayloads
{
    private const string ZeroGuid = "{00000000-0000-0000-0000-000000000000}";
    private const string Guid2 = "{11111111-1111-1111-1111-111111111111}";

    public static byte[] TextStream(IEnumerable<string> strings)
    {
        var w = new TchBitWriter();
        foreach (string s in strings)
        {
            w.Utf16Str(s);
        }
        w.Bits(0b10, 2); // BitShort 0 终止
        return w.ToArray();
    }

    public static string EncodedNumber(string plain, int y, int xor, bool v10)
    {
        string t = (v10 ? "AB" : "A") + plain[0] + 'Z' + plain.Substring(1);
        var chars = new char[t.Length * 2];
        for (int i = 0; i < t.Length; i++)
        {
            int w = t[i] ^ xor;
            chars[i * 2] = (char)(w / 26 + y);
            chars[i * 2 + 1] = (char)(w % 26 + y);
        }
        return new string(chars);
    }

    /// <summary>AC1018 V5 TCH_DIMENSION2 类数据流（明文数值 + 内联 ASCII 文本表）。</summary>
    public static TchRawPayload Dim2V5(
        ulong handle, ulong? layerHandle, double x, double y,
        double[] segments, (int Key, string Text)[]? texts = null)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8); // ver
        w.BitDouble(10.0);
        w.BitDouble(0.0);
        w.Bits(0, 8); // tbf
        w.BitLongZero(); // fieldCnt
        w.Bits(1, 8); // ver2
        w.BitDouble(x);
        w.BitDouble(y);
        w.BitDouble(0.0);
        w.BitDouble(0.5); // d140
        w.BitDouble(2.0); // d148
        w.BitShort8(segments.Length);
        foreach (double seg in segments)
        {
            w.BitDouble(seg);
        }
        bool hasTexts = texts is { Length: > 0 };
        w.BitShort8(hasTexts ? 4 : 0);
        if (hasTexts)
        {
            w.BitShort8(texts!.Length);
            foreach (var (key, text) in texts)
            {
                w.BitShort8(key);
                w.InlineStr(text);
            }
        }
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_DIMENSION2", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_TEXT 类数据流（ver=5 内联 GBK/ASCII 串 + 明文点/字高/旋转）。</summary>
    public static TchRawPayload TextV5(
        ulong handle, ulong? layerHandle, string text, double x, double y,
        double height = 3.5, double rotation = 0.0, double scale = 100.0,
        byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(2, 8);
        w.InlineStr(text);
        w.BitDouble(x);
        w.BitDouble(y);
        w.BitDouble(0.0);
        w.BitDouble(height);
        w.BitDouble(rotation);
        w.Bits(7, 8);
        w.Bits(0, 8);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_TEXT", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>AC1018 V5 TCH_MULTILEADER 类数据流（两行文本 + 锚点 raw point2d + 引线点）。</summary>
    public static TchRawPayload MultiLeaderV5(
        ulong handle, ulong? layerHandle, string line1, string line2,
        double x, double y, double paperHeight = 3.5, double scale = 100.0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero(); // TEntityFields count=0（测试用最小形态）
        w.Bits(3, 8);    // TDbSymbWithText ver
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(3, 8);    // ML ver2
        w.Bits(1, 8);
        w.RawDouble(x);
        w.RawDouble(y);
        w.BitDouble(0.5);
        w.Bits(0, 8);
        w.InlineStr(line1);
        w.InlineStr(line2);
        w.Bits(1, 8);    // leader point count
        w.RawDouble(x + 1.0);
        w.RawDouble(y + 1.0);
        w.BitDouble(3.0);
        w.BitDouble(-1000.0);
        w.Bits(3, 8);
        w.BitDouble(0.0);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_MULTILEADER", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_DRAWINGNAME 类数据流（版本 3 legacy + 名称串 + 中心点）。</summary>
    public static TchRawPayload DrawingNameV5(
        ulong handle, ulong? layerHandle, string name, double x, double y,
        double paperHeight = 7.0, double scale = 100.0, double rotation = 0.0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.BitShort8(3);
        w.BitDouble(0.0); w.BitDouble(0.0); w.BitDouble(0.0);
        w.InlineStr(name);
        w.InlineStr("1:100");
        w.BitDouble(rotation);
        w.BitDouble(paperHeight);
        w.BitDouble(5.0);
        w.BitDouble(0.7);
        w.BitDouble(0.6);
        w.Bits(1, 1);
        w.BitShort8(1);
        w.BitShort8(7);
        w.BitDouble(x);
        w.BitDouble(y);
        w.BitDouble(0.0);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_DRAWINGNAME", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_ELEVATION 类数据流（legacy own=3 + 锚点 raw point2d + 内联文本）。</summary>
    public static TchRawPayload ElevationV5(
        ulong handle, ulong? layerHandle, string text, double x, double y,
        double paperHeight = 3.5, double scale = 100.0, double rotation = 0.0, byte flags = 0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(rotation); // layout rotation
        w.Bits(0, 8);
        w.BitLongZero();       // TEntityFields count=0（最小形态）
        w.Bits(3, 8);          // TDbSymbWithText legacy ver_w=3
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(3, 8);          // TDbSymbElevation own=3
        w.Bits(flags, 8);
        w.RawDouble(x);
        w.RawDouble(y);
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.BitDouble(3.0);
        if ((flags & 4) != 0) w.BitDouble(0.5);
        if ((flags & 8) != 0) w.BitDouble(0.7);
        w.BitDouble(-1000.0);
        w.Bits(7, 8);
        w.RawDouble(0.0); w.RawDouble(0.0);
        w.RawDouble(0.0); w.RawDouble(0.0);
        w.InlineStr(Array.Empty<byte>());
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_ELEVATION", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_MTEXT 类数据流（TDbText 基础层 + MText own ver=1 两个 double）。</summary>
    public static TchRawPayload MTextV5(
        ulong handle, ulong? layerHandle, string text, double x, double y,
        double height = 3.5, double rotation = 0.0, double scale = 100.0,
        double layoutRotation = 0.0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(2, 8); // TDbText own ver2
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.BitDouble(x);
        w.BitDouble(y);
        w.BitDouble(0.0);
        w.BitDouble(height);
        w.BitDouble(rotation);
        w.Bits(7, 8);
        w.Bits(0, 8);
        w.Bits(1, 8); // TDbMText own ver<2
        w.BitDouble(3.0);
        w.BitDouble(4.0);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_MTEXT", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_ARROW 类数据流（legacy own=4 + text1/text2 + 两点直线箭头）。</summary>
    public static TchRawPayload ArrowV5(
        ulong handle, ulong? layerHandle,
        string text1, double x1, double y1,
        string text2 = "", bool show2 = false, double x2 = 0.0, double y2 = 0.0,
        int arrowType = 2, double scale = 100.0, double paperHeight = 3.5, double layoutRotation = 0.0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(4, 8); // Arrow own
        w.Bits((ulong)arrowType, 8);
        w.InlineStr(Encoding.ASCII.GetBytes(text1));
        w.BitDouble(x1); w.BitDouble(y1); w.BitDouble(0.0);
        w.Bits(0, 8); // poly flag
        w.BitShort8(2);
        w.RawDouble(x1 - 100.0); w.RawDouble(y1); w.BitDouble(0.0);
        w.RawDouble(x1 + 100.0); w.RawDouble(y1); w.BitDouble(0.0);
        w.BitDouble(3.0);
        w.Bits(1, 8);
        w.BitDouble(-1000.0);
        w.Bits(show2 ? 1UL : 0UL, 1);
        w.InlineStr(Encoding.ASCII.GetBytes(text2));
        w.BitDouble(x2); w.BitDouble(y2); w.BitDouble(0.0);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_ARROW", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_SYMB_SECTION 类数据流（legacy own=1 + 双端文本位置）。</summary>
    public static TchRawPayload SectionV5(
        ulong handle, ulong? layerHandle, string text, double x1, double y1, double x2, double y2,
        double scale = 150.0, double paperHeight = 3.5)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(1, 8); // own=1
        w.Bits(1, 8); // flag
        w.BitDouble(Math.PI / 2.0);
        w.Bits(2, 8); // point count
        w.RawDouble(0.0); w.RawDouble(0.0);
        w.RawDouble(100.0); w.RawDouble(0.0);
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.RawDouble(x1); w.RawDouble(y1);
        w.RawDouble(x2); w.RawDouble(y2);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_SYMB_SECTION", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_RADIUSDIM 类数据流（legacy own=1 + 默认文本 R&lt;半径&gt;）。</summary>
    public static TchRawPayload RadiusDimV5(
        ulong handle, ulong? layerHandle,
        double cx, double cy, double px, double py,
        double scale = 150.0, double d188 = 10.0, int flags = 0,
        string? customText = null, double layoutRotation = 0.0,
        double? customX = null, double? customY = null)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(1, 8); // own=1
        w.BitShort8(flags);
        w.BitDouble(d188);
        w.BitDouble(cx); w.BitDouble(cy); w.BitDouble(0.0);
        w.RawDouble(px); w.RawDouble(py);
        if ((flags & 4) != 0) w.InlineStr(Encoding.ASCII.GetBytes(customText ?? ""));
        if ((flags & 2) != 0) { w.RawDouble(customX ?? 0.0); w.RawDouble(customY ?? 0.0); }
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_RADIUSDIM", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_DRAWINGINDEX 类数据流（legacy own=2：索引/图号/比例串 + 中心点）。</summary>
    public static TchRawPayload DrawingIndexV5(
        ulong handle, ulong? layerHandle,
        string indexLabel, string drawingLabel, string scaleText,
        double x, double y, double scale = 160.0, double paperHeight = 3.5,
        bool isDrawScale = false, int oldStyle = 2, double d190 = 3.75,
        double d1d0 = 3.5, double d1d8 = 9.0, double layoutRotation = 0.0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(2, 8); // own=2
        w.RawDouble(x);
        w.RawDouble(y);
        w.BitDouble(d190);
        w.BitDouble(0.0);
        w.InlineStr(Encoding.ASCII.GetBytes(indexLabel));
        w.InlineStr(Encoding.ASCII.GetBytes(drawingLabel));
        w.InlineStr(Encoding.ASCII.GetBytes(scaleText));
        w.BitDouble(d1d0);
        w.BitDouble(d1d8);
        w.Bits(isDrawScale ? 1UL : 0UL, 8);
        w.Bits((ulong)oldStyle, 8);
        w.BitDouble(0.0);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_DRAWINGINDEX", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_INDEXPOINTER 类数据流（legacy own=3：Up/Down + 索引/图号 + 子索引对）。</summary>
    public static TchRawPayload IndexPointerV5(
        ulong handle, ulong? layerHandle,
        string index, string drawing, string up = "", string down = "",
        double p1x = 0.0, double p1y = 0.0, double p2x = 10.0, double p2y = 20.0,
        double scale = 100.0, double paperHeight = 3.5,
        double v1b0 = 5.0, double v1b8 = 2.0, double layoutRotation = 0.0,
        int pidx = 0, string[]? list1 = null, string[]? list2 = null)
    {
        list1 ??= Array.Empty<string>();
        list2 ??= Array.Empty<string>();
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(3, 8); // own=3
        w.Bits((ulong)pidx, 8);
        w.RawDouble(p1x); w.RawDouble(p1y);
        w.RawDouble(p2x); w.RawDouble(p2y);
        w.BitDouble(v1b0);
        w.BitDouble(v1b8);
        w.BitDouble(7.0);
        w.InlineStr(Encoding.ASCII.GetBytes(index));
        w.InlineStr(Encoding.ASCII.GetBytes(drawing));
        w.InlineStr(Encoding.ASCII.GetBytes(up));
        w.InlineStr(Encoding.ASCII.GetBytes(down));
        w.Bits((ulong)list1.Length, 8);
        foreach (string s in list1) w.InlineStr(Encoding.ASCII.GetBytes(s));
        w.Bits((ulong)list2.Length, 8);
        foreach (string s in list2) w.InlineStr(Encoding.ASCII.GetBytes(s));
        w.BitDouble(-1000.0);
        w.BitDouble(0.0);
        w.Bits(3, 8);
        w.Bits(0, 8);
        w.BitShort8(0);
        w.BitDouble(0.0);
        w.InlineStr(Array.Empty<byte>());
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_INDEXPOINTER", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_AXIS_LABEL 类数据流（legacy own=4：轴段 + 标签列表）。</summary>
    public static TchRawPayload AxisLabelV5(
        ulong handle, ulong? layerHandle,
        string[] labels, double x1 = 0.0, double y1 = 0.0, double x2 = 100.0, double y2 = 0.0,
        double scale = 100.0, double layoutRotation = 0.0, int[]? flags = null)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(4, 8); // own=4
        w.BitShort8(0); // f150
        w.RawDouble(x1); w.RawDouble(y1);
        w.RawDouble(x2); w.RawDouble(y2);
        w.BitDouble(0.0); // bulge
        w.Bits((ulong)labels.Length, 8);
        for (int i = 0; i < labels.Length; i++)
        {
            int fl = flags is not null && i < flags.Length ? flags[i] : 0;
            w.BitShort8(fl);
            w.InlineStr(Encoding.ASCII.GetBytes(labels[i]));
            w.BitDouble(i == 0 ? 1.0 : 0.0);
            if ((fl & 0x80) != 0) w.BitDouble(1.0);
            if ((fl & 0x100) != 0) w.BitDouble(2.0);
        }
        w.BitDouble(0.0); // v1e0
        w.BitDouble(40.0); // v1e8
        w.BitDouble(40.0); // v1f0
        w.BitDouble(4.0); // v1f8
        w.BitShort8(7); // u210
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_AXIS_LABEL", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_COORD 类数据流（legacy own=4：坐标文本 X/Y）。</summary>
    public static TchRawPayload CoordV5(
        ulong handle, ulong? layerHandle,
        double x, double y, double bx = 100.0, double by = 200.0,
        double scale = 300.0, double paperHeight = 3.5, double layoutRotation = 0.0,
        int b178 = 0x30, int b179 = 0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(4, 8); // own=4
        w.Bits((ulong)b178, 8);
        w.Bits((ulong)b179, 8);
        w.RawDouble(x); w.RawDouble(y);       // p180
        w.RawDouble(x); w.RawDouble(y);       // p198（显示坐标值）
        w.RawDouble(bx); w.RawDouble(by);     // p1b0
        w.Bits(0, 8);                         // c8
        w.BitDouble(-1000.0);                 // d1d0
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_COORD", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_ERRORMSG 类数据流（legacy own=3：提示文本 + 位置 + 参数字段）。</summary>
    public static TchRawPayload PromptMarkV5(
        ulong handle, ulong? layerHandle, string text, double x, double y,
        double scale = 150.0, int v158 = 0, int v15c = 0,
        double d180 = 40.0, double d188 = 40.0, double d190 = 0.0, int u198 = 14694,
        double layoutRotation = 0.0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8); // own=3
        w.BitLong8((byte)v158);
        w.Bits((ulong)v15c, 8);
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.RawDouble(x); w.RawDouble(y);
        w.BitDouble(d180);
        w.BitDouble(d188);
        w.BitDouble(d190);
        w.BitShort8(u198);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_ERRORMSG", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_NORTHTHUMB 类数据流（legacy own=1：锚点 + 北向角参数，文本空）。</summary>
    public static TchRawPayload NorthThumbV5(
        ulong handle, ulong? layerHandle, double x, double y,
        double scale = 200.0, double d168 = 12.0, double d170 = 1.55, double layoutRotation = 0.0)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(1, 8); // own=1
        w.RawDouble(x); w.RawDouble(y);
        w.BitDouble(d168);
        w.BitDouble(d170);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_NORTHTHUMB", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_OPENING 类数据流（legacy own=4：insert/宽厚高/旋转/quad/kind/d198/label/labelPos/flag/4 双+段计数/尾段+d210）。</summary>
    public static TchRawPayload OpeningV5(
        ulong handle, ulong? layerHandle,
        double x, double y, double z = 0.0,
        double width = 1200.0, double thickness = 100.0, double height = 2100.0, double rotation = 0.0,
        int quad = 3, int kind = 0, double d198 = 0.0, string label = "",
        int flag = 512, double d258 = 3.5, double d2e0 = 100.0, double d300 = 40.0, double d308 = 40.0,
        int segCount = 0, int i208 = 0, int s350 = 7, bool b352 = false, string str358 = "",
        double d360 = 0.0, double d368 = 0.0, double d370 = 0.0, double d378 = 0.0, double d210 = 100.0,
        double scale = 100.0, byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8); // ver（legacy 容器）
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8); // tbf
        w.BitLongZero(); // fieldCnt
        w.Bits(4, 8); // own=4
        w.BitDouble(x); w.BitDouble(y); w.BitDouble(z);
        w.BitDouble(width); w.BitDouble(thickness); w.BitDouble(height); w.BitDouble(rotation);
        w.Bits((ulong)quad, 8);
        w.Bits((ulong)kind, 8);
        w.BitDouble(d198);
        w.InlineStr(label);
        w.BitDouble(x + 50.0); w.BitDouble(y + 100.0); w.BitDouble(0.0);
        WriteOpeningBitShort(w, flag);
        if ((flag & 1) != 0 || kind == 10) { w.BitDouble(11.0); w.BitDouble(22.0); }
        if (kind is 6 or 7 or 10)
        {
            w.BitDouble(33.0);
            if (kind is 6 or 10) w.BitDouble(44.0);
        }
        w.BitDouble(d258); w.BitDouble(d2e0); w.BitDouble(d300); w.BitDouble(d308);
        WriteOpeningBitShort(w, segCount);
        if (i208 == 0) w.BitLongZero(); else w.BitLong8((byte)i208);
        WriteOpeningBitShort(w, s350);
        w.Bits(b352 ? 1UL : 0UL, 1);
        w.InlineStr(str358);
        w.BitDouble(d360); w.BitDouble(d368); w.BitDouble(d370); w.BitDouble(d378);
        w.BitDouble(d210);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_OPENING", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>AC1018 legacy V5/V6 TCH_COLUMN（own=6：insert + ReadPoly2D + 截面参数）。</summary>
    public static TchRawPayload ColumnV5(
        ulong handle, ulong? layerHandle,
        double x, double y, double z = 0.0,
        int flags = 1, double[]? xy = null, double[]? bulges = null,
        double elevation = 3000.0, int shape = 1, int list1 = 2, int material = 60, int flag = 0,
        string label = "", double labelX = 0.0, double labelY = 0.0, double textHeight = 0.0,
        int list2 = 0, double insulate = 80.0,
        double scale = 100.0, byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        xy ??= new[] { x - 200.0, y - 200.0, x + 200.0, y - 200.0, x + 200.0, y + 200.0, x - 200.0, y + 200.0 };
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(6, 8); // own=6
        w.BitDouble(x); w.BitDouble(y); w.BitDouble(z);
        w.Bits((ulong)flags, 8);
        WriteOpeningBitShort(w, xy.Length / 2);
        for (int i = 0; i < xy.Length / 2; i++)
        {
            w.RawDouble(xy[i * 2]);
            w.RawDouble(xy[(i * 2) + 1]);
            w.BitDouble(bulges is not null && i < bulges.Length ? bulges[i] : 0.0);
        }
        w.BitDouble(elevation);
        w.Bits((ulong)shape, 8);
        w.Bits((ulong)list1, 8);
        w.Bits((ulong)material, 8);
        WriteOpeningBitShort(w, flag);
        if (((flag >> 3) & 1) != 0)
        {
            w.InlineStr(label);
            w.RawDouble(labelX);
            w.RawDouble(labelY);
            w.BitDouble(textHeight);
        }
        w.Bits((ulong)list2, 8);
        w.BitDouble(insulate);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_COLUMN", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>AC1018 V5 TCH_CURTAIN_WALL（TDbWall own7 blob + TDbCurtainWall own2 直读字段）。</summary>
    public static TchRawPayload CurtainWallV5(
        ulong handle, ulong? layerHandle,
        double x1, double y1, double x2, double y2, double bulge = 0.0,
        uint flag = 0x1810Fu, int colAlign = 1,
        double colU = 100.0, double colV = 100.0, double rowU = 100.0, double rowV = 100.0,
        double glaze = 0.0, double rowDist = 0.0,
        int rowNum = 1, int colNum = 1, double[]? rowValues = null, double[]? colValues = null,
        bool wallPoly = false,
        byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        var plain = new byte[0x55];
        WriteDouble(plain, 0x01, x1);
        WriteDouble(plain, 0x09, y1);
        WriteDouble(plain, 0x11, 0.0);
        WriteDouble(plain, 0x19, x2);
        WriteDouble(plain, 0x21, y2);
        WriteDouble(plain, 0x29, 0.0);
        WriteDouble(plain, 0x31, bulge);
        plain[0x39] = (byte)flag;
        plain[0x3A] = (byte)(flag >> 8);
        plain[0x3B] = (byte)(flag >> 16);
        plain[0x3C] = (byte)(flag >> 24);
        byte key = 0x0A;
        var enc = new byte[0x55];
        enc[0] = key;
        for (int i = 1; i < enc.Length; i++)
        {
            byte d = (byte)(plain[i] ^ key);
            enc[i] = (byte)((d >> 4) | (d << 4));
        }

        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8); // tbf
        w.BitLongZero(); // fieldCnt
        w.Bits(7, 8); // own 闸 7
        foreach (byte b in enc) w.Bits(b, 8);
        w.Bits(0, 8); // +0x19c
        if ((flag & 0x10) != 0)
        {
            w.Bits(1, 8);
            WriteOpeningBitShort(w, 2);
            for (int i = 0; i < 2; i++)
            {
                w.RawDouble(i);
                w.RawDouble(i);
                w.BitDouble(0.0);
            }
        }
        WriteOpeningBitShort(w, 0); // c308
        w.Bits(20, 8); // style198
        w.Bits(0, 8); // c348
        w.BitDouble(80.08); // d1a8
        for (int i = 0; i < 4; i++) w.BitDouble(0.0); // d1c8..d1e0
        w.Bits(0, 8); // c240
        w.Bits(0, 1); // bool2f0
        w.InlineStr(""); // s2f8
        w.BitDouble(0.0); // d300
        w.Bits(2, 8); // TDbCurtainWall own=2 直读分支
        w.Bits((ulong)colAlign, 8);
        w.BitDouble(colU); w.BitDouble(colV); w.BitDouble(rowU);
        w.BitDouble(rowV); w.BitDouble(glaze); w.BitDouble(rowDist);
        w.Bits((ulong)rowNum, 8);
        w.Bits((ulong)colNum, 8);
        if ((flag & 0x100) == 0 && rowNum != 0)
        {
            for (int i = 0; i < rowNum; i++)
                w.BitDouble(rowValues is not null && i < rowValues.Length ? rowValues[i] : 10.0 + i);
        }
        if ((flag & 0x10000) == 0 && colNum != 0)
        {
            for (int i = 0; i < colNum; i++)
                w.BitDouble(colValues is not null && i < colValues.Length ? colValues[i] : 20.0 + i);
        }
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_CURTAIN_WALL", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>AC1018 V5 TCH_SPACE（legacy own5 房间边界）。</summary>
    public static TchRawPayload SpaceV5(
        ulong handle, ulong? layerHandle,
        double[]? outerXy = null, double[]? outerBulges = null,
        double lx = 100.0, double ly = 200.0, double lz = 0.0,
        int kind = 164, string s170 = "1001", string s178 = "ROOM",
        int displayFlags = 0, double textHeight = 3.5,
        string s360 = "SOLID", int u368 = 256, double hatchScale = 100.0, double hatchAngle = 0.0,
        byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        outerXy ??= new[] { 0.0, 0.0, 200.0, 0.0, 200.0, 100.0, 0.0, 100.0 };
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8); // tbf
        w.BitLongZero(); // fieldCnt
        w.Bits(5, 8); // own=5
        WriteOpeningBitShort(w, kind);
        w.BitDouble(lx); w.BitDouble(ly); w.BitDouble(lz);
        w.InlineStr(s170);
        w.InlineStr(s178);
        for (int i = 0; i < 10; i++) w.BitDouble(0.0);
        w.Bits(1, 8);
        WriteOpeningBitShort(w, outerXy.Length / 2);
        for (int i = 0; i < outerXy.Length / 2; i++)
        {
            w.RawDouble(outerXy[i * 2]);
            w.RawDouble(outerXy[(i * 2) + 1]);
            w.BitDouble(outerBulges is not null && i < outerBulges.Length ? outerBulges[i] : 0.0);
        }
        w.Bits((ulong)displayFlags, 8);
        w.BitDouble(textHeight); w.BitDouble(0.0); w.BitDouble(0.0);
        w.Bits(0, 8); // nSoft
        w.BitDouble(26.0);
        for (int i = 0; i < 4; i++) w.BitDouble(0.0);
        w.InlineStr(""); w.InlineStr("");
        w.BitLongZero(); // f358
        w.Bits(0, 8); // areaType
        w.InlineStr(s360);
        WriteOpeningBitShort(w, u368);
        w.BitDouble(hatchScale); w.BitDouble(hatchAngle);
        w.Bits(0, 8); // f408
        w.InlineStr("ROOM");
        w.BitLongZero(); // n1
        w.BitLongZero(); // n2
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_SPACE", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>
    /// AC1027 V10 TCH_SPACE（ver=10 / ver18=0x12 / own=8|9；语义串走文本流 UTF-16）。
    /// 与 legacy <see cref="SpaceV5"/> 的关键差别：stream 路径的语义串经
    /// <c>TchPayloadCodec.ReadUtf16String</c> 原样返回（legacy 走已修剪的 ReadInlineAnsi），
    /// 因此本构造器可用来钉住「尾部 NUL 填充」与「HatchStyle 精确等值」两条口径。
    /// </summary>
    public static TchRawPayload SpaceV10(
        ulong handle, ulong? layerHandle,
        double[]? outerXy = null,
        double lx = 100.0, double ly = 200.0, double lz = 0.0,
        int kind = 164, string s170 = "1001", string s178 = "面积",
        int displayFlags = 0, double textHeight = 3.5,
        string s348 = "", string s350 = "", string s360 = "SOLID",
        int u368 = 256, double hatchScale = 100.0, double hatchAngle = 0.0,
        string s410 = "ROOM", int own = 8, int f419 = 0, string s420 = "", double areaRatio = 1.0,
        double scale = 100.0, double grossArea = 0.0,
        byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        outerXy ??= new[] { 0.0, 0.0, 200.0, 0.0, 200.0, 100.0, 0.0, 100.0 };
        const int ver18 = 0x12;
        const int yKey = 0x76;
        const int xor = 0;
        const bool v10 = true;
        string E(string s) => EncodedNumber(s, yKey, xor, v10);

        var w = new TchBitWriter();
        var t = new TchBitWriter();
        w.Bits(10, 8); // ver
        w.Bits((ulong)ver18, 8);
        t.Utf16Str(ZeroGuid);
        t.Utf16Str(E("100"));
        t.Utf16Str(E("0"));
        t.Utf16Str(E("3")); // tbf = 3（bit0/bit2 指针计数）
        t.Utf16Str(E("5")); // bit0 存 n+5 → 0 指针
        t.Utf16Str(E("3")); // bit1 存 n+3 → 0 指针
        w.BitLongZero(); // TEntityFields count = 0
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2);
        t.Utf16Str(E("0")); // layout2

        w.Bits((ulong)own, 8);
        w.Bits((ulong)ver18, 8); // own18
        t.Utf16Str(E(kind.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        // 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)：写 (Y, Z, X)。
        w.BitDouble(ly); w.BitDouble(lz); w.BitDouble(lx);
        t.Utf16Str(s170);
        t.Utf16Str(s178);
        t.Utf16Str(E(grossArea.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        for (int i = 0; i < 6; i++) t.Utf16Str(E("0"));
        t.Utf16Str(E("0")); // clearHeight
        for (int i = 0; i < 2; i++) t.Utf16Str(E("0"));
        w.Bits(1, 8); // poly flags（closed）
        WriteOpeningBitShort(w, outerXy.Length / 2);
        for (int i = 0; i < outerXy.Length / 2; i++)
        {
            w.RawDouble(outerXy[i * 2]);
            w.RawDouble(outerXy[(i * 2) + 1]);
            w.BitDouble(0.0);
        }
        t.Utf16Str(E(displayFlags.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(E(textHeight.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(E("0")); // rotation
        t.Utf16Str(E("0")); // floorThickness
        t.Utf16Str(E("0")); // nSoft
        t.Utf16Str(E("26"));
        for (int i = 0; i < 4; i++) t.Utf16Str(E("0"));
        t.Utf16Str(s348);
        t.Utf16Str(s350);
        t.Utf16Str(E("0")); // f358
        t.Utf16Str(E("0")); // areaType
        t.Utf16Str(s360);
        t.Utf16Str(E(u368.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(E(hatchScale.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(E(hatchAngle.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(E("0")); // f408
        t.Utf16Str(s410);
        t.Utf16Str(E("0")); // n1
        t.Utf16Str(E("0")); // n2
        t.Utf16Str(E("0")); // holeCount
        t.Utf16Str(E("0")); // deductArea (+0x2a0)
        t.Utf16Str(E("3.5")); // areaTextHeight (+0x2d8)
        if (own > 8)
        {
            t.Utf16Str(E(f419.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            t.Utf16Str(s420);
            t.Utf16Str(E(areaRatio.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        byte[] classBytes = w.ToArray();
        byte[] textBytes = t.ToArray();
        return new TchRawPayload(handle, "TCH_SPACE", classBytes, layerHandle,
            TextBytes: textBytes, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    private static void WriteOpeningBitShort(TchBitWriter w, long v)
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

    /// <summary>AC1027 V10 TCH_DIMENSION2（layout 0：Y=0x76/xor=0；加密串 + 文本流）。</summary>
    public static TchRawPayload Dim2EncV10(
        ulong handle, ulong? layerHandle, double x, double y,
        double[] segments, string? label = null, double d168 = 0.5, double d170 = 1.25)
    {
        const int yKey = 0x76, xor = 0;
        const bool v10 = true;
        string Enc(string s) => EncodedNumber(s, yKey, xor, v10);

        var texts = new List<string>
        {
            ZeroGuid,
            Enc("50"),
            Enc("0"),
            Enc("0"), // tbf = 0
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dRealDist2DimLine",
            "TDBXDATAMAP_BLOCK_END_",
            Guid2,
            "L0",
            Enc(d168.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Enc(d170.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Enc(segments.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        foreach (double seg in segments)
        {
            texts.Add(Enc(seg.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        bool hasLabel = label is not null;
        texts.Add(Enc(hasLabel ? "4" : "0"));
        if (hasLabel)
        {
            texts.Add(Enc("1")); // tn
            texts.Add(Enc("2")); // text key
            texts.Add(label!);
        }

        var m = new TchBitWriter();
        m.Bits(11, 8); // ver
        m.Bits(0x12, 8); // ver18
        m.BitLongZero(); // fieldCnt
        m.BitLong8(5); // XDataMap type double
        m.BitDouble(1.25);
        m.Bits(2, 8); // ver2
        m.Bits(0x12, 8); // own ver18
        m.BitDouble(y); // 流内第 1 个 = Y
        m.BitDouble(0.0); // 第 2 个 = Z
        m.BitDouble(x); // 第 3 个 = X
        byte[] classBytes = m.ToArray();
        return new TchRawPayload(handle, "TCH_DIMENSION2", classBytes, layerHandle,
            TextBytes: TextStream(texts), HandleBytes: null, ClassBytes: classBytes);
    }

    /// <summary>AC1018 V5 TCH_WALL 类数据流（ver=5 + 闸 7 + 0x55 blob，头低 nibble 0xA）。</summary>
    public static TchRawPayload WallV5(
        ulong handle, ulong? layerHandle, double x1, double y1, double x2, double y2,
        double bulge = 0.0, byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        var plain = new byte[0x55];
        WriteDouble(plain, 0x01, x1);
        WriteDouble(plain, 0x09, y1);
        WriteDouble(plain, 0x11, 0.0);
        WriteDouble(plain, 0x19, x2);
        WriteDouble(plain, 0x21, y2);
        WriteDouble(plain, 0x29, 0.0);
        WriteDouble(plain, 0x31, bulge);

        byte key = 0x0A;
        var enc = new byte[0x55];
        enc[0] = key;
        for (int i = 1; i < enc.Length; i++)
        {
            byte d = (byte)(plain[i] ^ key);
            enc[i] = (byte)((d >> 4) | (d << 4));
        }

        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(50.0);
        w.BitDouble(10.0);
        w.Bits(3, 8); // tbf
        w.Bits(0, 8);
        w.Bits(0, 8);
        w.BitLongZero(); // fieldCnt
        w.Bits(7, 8); // own 闸 v=7
        foreach (byte b in enc)
        {
            w.Bits(b, 8);
        }
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_WALL", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>AC1018 V5 TCH_LINESTAIR（TDbStair own=3 + TDbLineStair own=2：直线楼梯字段）。</summary>
    public static TchRawPayload LineStairV5(
        ulong handle, ulong? layerHandle,
        int steps = 10, int flags170 = 1, uint flags190 = 5,
        double breakStart = 0.4, double breakEnd = 0.6,
        double stepWidth = 260.0, double stairWidth = 1300.0,
        double ox = 0.0, double oy = 0.0, double oz = 0.0, double rotation = 0.0,
        byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8);
        w.BitDouble(50.0);
        w.BitDouble(0.0);
        w.Bits(1, 8); // tbf=1
        w.Bits(0, 8);
        w.BitLongZero(); // fields=0
        w.Bits(3, 8); // stairOwn=3
        WriteOpeningBitShort(w, steps);
        w.BitDouble(150.0);
        w.Bits((ulong)(flags170 & 0xFF), 8);
        w.BitDouble(breakStart);
        w.BitDouble(breakEnd);
        w.BitLong8((byte)flags190);
        w.BitDouble(200.0); w.BitDouble(120.0); w.BitDouble(120.0);
        w.Bits(2, 8); // subOwn=2
        w.BitDouble(stepWidth);
        w.BitDouble(stairWidth);
        w.BitDouble(ox); w.BitDouble(oy); w.BitDouble(oz);
        w.BitDouble(rotation);
        w.BitDouble(0.0);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_LINESTAIR", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>AC1018 V5 TCH_SLAB（TDbSlab legacy own=2：板厚/可见性位图/标高/主边界/孔/法向）。</summary>
    public static TchRawPayload SlabV5(
        ulong handle, ulong? layerHandle,
        double[]? outerXy = null, double elevations = 1500.0, double thickness = -120.0,
        byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        outerXy ??= new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 };
        var w = new TchBitWriter();
        w.Bits(5, 8); // TEntityBase ver
        w.BitDouble(50.0);
        w.BitDouble(0.0);
        w.Bits(1, 8); // tbf=1
        w.Bits(0, 8); // bit1 计数 0
        w.BitLongZero(); // fieldCnt=0
        w.Bits(2, 8); // own=2
        w.BitDouble(thickness);
        w.BitLongZero(); // visibility mask 0（全可见）
        w.BitDouble(elevations);
        w.Bits(1, 8); // flags 闭合
        WriteOpeningBitShort(w, outerXy.Length / 2);
        for (int i = 0; i < outerXy.Length / 2; i++)
        {
            w.RawDouble(outerXy[i * 2]);
            w.RawDouble(outerXy[(i * 2) + 1]);
            w.BitDouble(0.0);
        }
        WriteOpeningBitShort(w, 0); // hole count 0
        w.BitDouble(0.0); w.BitDouble(0.0); w.BitDouble(1.0); // normal
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_SLAB", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    /// <summary>AC1018 V5 TCH_RUPTURE（TDbSymbRupture legacy own=1：TEntityBase ver5 + 原始两点 + 段数）。</summary>
    public static TchRawPayload RuptureV5(
        ulong handle, ulong? layerHandle,
        double x1, double y1, double x2, double y2,
        int count = 1, double scale = 50.0,
        byte entityMode = 2, ulong? ownerBlockHandle = null)
    {
        var w = new TchBitWriter();
        w.Bits(5, 8); // TEntityBase ver
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8); // tbf=0
        w.BitLongZero(); // fieldCnt=0
        w.Bits(1, 8); // own=1（直读分支）
        w.RawDouble(x1); w.RawDouble(y1); w.RawDouble(x2); w.RawDouble(y2);
        w.Bits((ulong)count, 8);
        byte[] classBytes = w.ToArray();
        return new TchRawPayload(handle, "TCH_RUPTURE", classBytes, layerHandle,
            TextBytes: null, HandleBytes: null, ClassBytes: classBytes,
            EntityMode: entityMode, OwnerBlockHandle: ownerBlockHandle);
    }

    private static void WriteDouble(byte[] buf, int off, double v)
    {
        long bits = BitConverter.DoubleToInt64Bits(v);
        for (int i = 0; i < 8; i++)
        {
            buf[off + i] = (byte)((bits >> (8 * i)) & 0xff);
        }
    }
}
