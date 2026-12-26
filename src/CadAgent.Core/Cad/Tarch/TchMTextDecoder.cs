// TCH_MTEXT（TDbMText）结构化解码：继承 TDbText（复用 TchTextDecoder.DecodeWithState 基础层），
// own 层校验 MText 附加字段（RE: TDbMText::dwgInFields V10 @0x1c39e6e0）：
//   ver<2：readDouble ×2 主数据流；ver==2：own ver18 + TDReadItem double ×2（文本流加密数）；
// own ver>2 未见样本 → fail-closed；渲染仍用基础层 text/insert/height/rotation（MText 多行保留 \n）。

namespace CadAgent.Core.Cad.Tarch;

public static class TchMTextDecoder
{
    public static TchTextGeom? Decode(byte[]? main, byte[]? textStream)
    {
        TchTextDecodeState? st = TchTextDecoder.DecodeWithState(main, textStream);
        if (st is null) return null;
        try
        {
            if (st.Main.ReadBits(8) is not ulong ownRaw || ownRaw > 2) return null;
            int own = (int)ownRaw;
            if (own < 2)
            {
                if (TchPayloadCodec.ReadBitDouble(st.Main) is null) return null;
                if (TchPayloadCodec.ReadBitDouble(st.Main) is null) return null;
                return st.Geom;
            }
            if (st.Main.ReadBits(8) is not ulong own18Raw || (own18Raw != 0x11 && own18Raw != 0x12))
                return null;
            if (st.Text is null || st.Layout < 0) return null;
            (int X, int Y) = TchEncDim2Decoder.Keys((int)own18Raw, st.Layout);
            int xor = (X >> 8) & 0xff;
            bool v10 = own18Raw == 0x12;
            string? s1 = TchPayloadCodec.ReadUtf16String(st.Text);
            string? s2 = TchPayloadCodec.ReadUtf16String(st.Text);
            if (s1 is null || s2 is null) return null;
            if (TchEncDim2Decoder.Dec(s1, Y, xor, v10) is null) return null;
            if (TchEncDim2Decoder.Dec(s2, Y, xor, v10) is null) return null;
            return st.Geom;
        }
        catch
        {
            return null;
        }
    }
}
