// TDbSymbWithText 公共头解析（TDbSymbMultiLeader / TDbSymbElevation 共用）：
// own ver<4 直读；ver>=4 新路（own ver18 + TDReadItem 文本流加密数）。
// 产出：纸面字高（+0x158）与文本旋转（+0x160）。

namespace CadAgent.Core.Cad.Tarch;

internal static class TchSymbWithTextCodec
{
    internal static bool TryReadLegacy(TchBitReader r, out double paperHeight, out double rotation)
    {
        paperHeight = 0;
        rotation = 0;
        if (r.ReadBits(8) is not ulong vwRaw || vwRaw > 3) return false;
        int vw = (int)vwRaw;
        double? h = TchPayloadCodec.ReadBitDouble(r);
        if (h is null) return false;
        paperHeight = h.Value;
        if (vw >= 2)
        {
            double? rot = TchPayloadCodec.ReadBitDouble(r);
            if (rot is null) return false;
            rotation = rot.Value;
        }
        if (vw >= 3 && r.ReadBitShort() is null) return false;
        return true;
    }

    internal static bool TryReadStreamNew(
        TchBitReader r, TchBitReader tr, int layout, out double paperHeight, out double rotation)
    {
        paperHeight = 0;
        rotation = 0;
        if (r.ReadBits(8) is not ulong vwRaw || vwRaw != 4) return false;
        if (r.ReadBits(8) is not ulong ownRaw || (ownRaw != 0x11 && ownRaw != 0x12)) return false;
        int own = (int)ownRaw;
        (int X, int Y) = TchEncDim2Decoder.Keys(own, layout);
        int xor = (X >> 8) & 0xff;
        bool v10 = own == 0x12;
        double? h = DecNext(tr, Y, xor, v10);
        double? rot = DecNext(tr, Y, xor, v10);
        if (DecNext(tr, Y, xor, v10) is null) return false; // +0x170 ushort
        if (h is null || rot is null) return false;
        paperHeight = h.Value;
        rotation = rot.Value;
        return true;
    }

    internal static double? DecNext(TchBitReader tr, int y, int xor, bool v10)
    {
        string? s = TchPayloadCodec.ReadUtf16String(tr);
        return s is null ? null : TchEncDim2Decoder.Dec(s, y, xor, v10);
    }
}
