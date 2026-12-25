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
