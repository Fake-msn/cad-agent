// 天正负载位读公共原语（TCH_TEXT / TCH_MULTILEADER 解码器共用）。

using System.Text;

namespace CadAgent.Core.Cad.Tarch;

internal static class TchPayloadCodec
{
    internal static double? ReadBitDouble(TchBitReader r)
    {
        (double Value, byte Selector)? st = r.ReadBitDoubleStrict();
        return st is null ? null : st.Value.Value;
    }

    internal static string? ReadUtf16String(TchBitReader r)
    {
        long? len = r.ReadBitShort();
        if (len is null || len < 0 || len > 4096) return null;
        if (len == 0) return "";
        var buf = new byte[len.Value * 2];
        for (int i = 0; i < buf.Length; i++)
        {
            ulong? b = r.ReadBits(8);
            if (b is null) return null;
            buf[i] = (byte)b.Value;
        }
        return Encoding.Unicode.GetString(buf);
    }

    internal static string? ReadInlineAnsi(TchBitReader r)
    {
        long? len = r.ReadBitShort();
        if (len is null || len < 0 || len > 4096) return null;
        if (len == 0) return "";
        var buf = new byte[len.Value];
        for (int i = 0; i < buf.Length; i++)
        {
            ulong? b = r.ReadBits(8);
            if (b is null) return null;
            buf[i] = (byte)b.Value;
        }
        int n = buf.Length;
        while (n > 0 && buf[n - 1] == 0) n--;
        if (n == 0) return "";
        byte[] core = buf[..n];
        bool ascii = true;
        foreach (byte b in core)
        {
            if (b >= 0x80) { ascii = false; break; }
        }
        if (ascii)
        {
            return new string(core.Select(b => (char)b).ToArray());
        }
        return TchTextCodec.DecodeByteString(core);
    }

    internal static double ScaleOf(double? d8) =>
        d8 is double d && double.IsFinite(d) && d > 0 && d < 1.0e6 ? d : 1.0;

    internal static int LayoutOf(string guid)
    {
        if (guid.Length < 32 || !char.IsDigit(guid[4]) || !char.IsDigit(guid[16]) || !char.IsDigit(guid[30]))
        {
            return -1;
        }
        return (guid[4] - '0') * 100 + (guid[16] - '0') * 10 + (guid[30] - '0');
    }

    private const int MaxEntityFieldDepth = 8;

    /// <summary>
    /// TEntityFields 动态字段表（TEntityField::DwgIn 实绩类型：0 bool、1/2 char、3 uchar、
    /// 4/5 short、6/7 int、100 嵌套表、101 字符串、200 double、208 AcDbHardPointerId（句柄流，不占主/文本流）；
    /// 其余 fail-closed）。
    /// 嵌套表递归深度上限 8（超限 fail-closed，防不可信输入栈溢出）。
    /// </summary>
    internal static bool ReadEntityFields(TchBitReader r, Func<string?> readStr, int depth = 0)
    {
        if (depth > MaxEntityFieldDepth) return false;
        if (r.ReadBitLong() is not long count || count < 0 || count > 1024) return false;
        for (int i = 0; i < count; i++)
        {
            if (readStr() is null) return false;
            if (r.ReadBitShort() is not long ty) return false;
            switch (ty)
            {
                case 0:
                    if (r.ReadBit() is null) return false;
                    break;
                case 1:
                case 2:
                case 3:
                    if (r.ReadBits(8) is null) return false;
                    break;
                case 4:
                case 5:
                    if (r.ReadBitShort() is null) return false;
                    break;
                case 6:
                case 7:
                    if (r.ReadBitLong() is null) return false;
                    break;
                case 100:
                    if (depth >= MaxEntityFieldDepth || !ReadEntityFields(r, readStr, depth + 1)) return false;
                    break;
                case 101:
                    if (readStr() is null) return false;
                    break;
                case 200:
                    if (ReadBitDouble(r) is null) return false;
                    break;
                case 208:
                    // AcDbHardPointerId：句柄流独立承载，不在主/文本数据流消费位（TdbSymbIndexPointer 实测）。
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    /// <summary>跳过 TDbXDataMap（支持类型 3/5/8/0x4005..0x4008/0x4009；未知类型 fail-closed）。</summary>
    internal static bool SkipXDataMap(TchBitReader r, Func<string?> readStr)
    {
        string? begin = readStr();
        if (begin is null || !begin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
            return false;
        while (true)
        {
            string? key = readStr();
            if (key is null) return false;
            if (key.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal)) return true;
            long? ty = r.ReadBitLong();
            if (ty is null) return false;
            switch (ty.Value)
            {
                case 3:
                    if (r.ReadBitLong() is null) return false;
                    break;
                case 5:
                    if (ReadBitDouble(r) is null) return false;
                    break;
                case 8:
                    if (readStr() is null) return false;
                    break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                    for (int i = 0; i < 3; i++)
                        if (ReadBitDouble(r) is null) return false;
                    break;
                case 0x4009:
                    if (readStr() is null) return false;
                    break;
                default:
                    return false;
            }
        }
    }

    /// <summary>角度归一化到 [0, 2π)；非有限输入返回 false。</summary>
    internal static bool TryNormalizeAngle(double radians, out double normalized)
    {
        normalized = 0;
        if (!double.IsFinite(radians)) return false;
        const double twoPi = Math.PI * 2.0;
        double r = radians % twoPi;
        if (r < 0) r += twoPi;
        normalized = r >= twoPi ? 0.0 : r;
        return true;
    }

    /// <summary>读主数据流原始小端 double 点对（readPoint2d 的流内布局）。</summary>
    internal static (double X, double Y)? ReadRawPoint2d(TchBitReader r)
    {
        double? x = r.ReadRawDouble();
        double? y = r.ReadRawDouble();
        return x is double dx && y is double dy ? (dx, dy) : null;
    }

    /// <summary>读主数据流 3 个 BitDouble 点（V5/V6 标准点序）。</summary>
    internal static (double X, double Y, double Z)? ReadBitDoublePoint3d(TchBitReader r)
    {
        double? x = ReadBitDouble(r);
        double? y = ReadBitDouble(r);
        double? z = ReadBitDouble(r);
        return x is double dx && y is double dy && z is double dz ? (dx, dy, dz) : null;
    }
}
