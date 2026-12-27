// TCH_ERRORMSG（TDbPromptMark）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-nonvisible-text-design.md §2
//   - TDbPromptMark::dwgInFields（V10 @0x1c304380）：继承 TDbCurveEntity；own ver ≤3 legacy
//     （v158 int、v15c uchar、Text +0x150、p168 Point2d、d180/d188/d190、own>2 u198 ushort）。
//   - 5 标本实例均为 legacy（V5 内联 / V6 文本流），own=3；文本 "重合的墙体"，均位于块内。
//   - 新路（own≥4 / outer ver≥7）无标本 fail-closed。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchPromptMarkGeom(
    string Text,
    double X,
    double Y,
    double Height,
    double RotationRad,
    int V158,
    int V15C,
    double D180,
    double D188,
    double D190,
    int U198,
    double ScaleFactor,
    double PaperHeight,
    double LayoutRotation);

public static class TchPromptMarkDecoder
{
    private const double DefaultPaperHeight = 3.5;

    public static TchPromptMarkGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver >= 7) return null; // 新路无标本 fail-closed
            double? d8 = ver > 1 ? TchPayloadCodec.ReadBitDouble(r) : null;
            if (ver > 1 && d8 is null) return null;
            double layoutRotation = 0.0;
            if (ver > 2)
            {
                double? d10 = TchPayloadCodec.ReadBitDouble(r);
                if (d10 is null) return null;
                layoutRotation = d10.Value;
            }
            if (ver > 3 && r.ReadBits(8) is not 0UL) return null;
            bool hasStream = textStream is { Length: > 0 };
            TchBitReader? tr = hasStream ? new TchBitReader(textStream!) : null;
            string? ReadStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
            if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
            if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;

            if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 2 || ownRaw > 3) return null;
            if (r.ReadBitLong() is not long v158) return null;
            if (r.ReadBits(8) is not ulong v15cRaw) return null;
            string? text = ReadStr()?.TrimEnd('\0');
            var p168 = TchPayloadCodec.ReadRawPoint2d(r);
            double? d180 = TchPayloadCodec.ReadBitDouble(r);
            double? d188 = TchPayloadCodec.ReadBitDouble(r);
            double? d190 = TchPayloadCodec.ReadBitDouble(r);
            if (text is null || p168 is null || d180 is null || d188 is null || d190 is null) return null;
            int u198 = 0;
            if (ownRaw > 2)
            {
                if (r.ReadBitShort() is not long u) return null;
                u198 = (int)u;
            }
            if (!double.IsFinite(p168.Value.X) || !double.IsFinite(p168.Value.Y)) return null;
            if (!double.IsFinite(d180.Value) || !double.IsFinite(d188.Value) || !double.IsFinite(d190.Value)) return null;
            if (!double.IsFinite(layoutRotation)) return null;
            double scale = TchPayloadCodec.ScaleOf(d8);
            double height = DefaultPaperHeight * scale;
            if (!double.IsFinite(height) || height <= 0) return null;
            if (!TchPayloadCodec.TryNormalizeAngle(layoutRotation, out double rotation)) return null;
            return new TchPromptMarkGeom(text, p168.Value.X, p168.Value.Y, height, rotation,
                (int)v158, (int)v15cRaw, d180.Value, d188.Value, d190.Value, u198, scale, DefaultPaperHeight, layoutRotation);
        }
        catch
        {
            return null;
        }
    }
}
