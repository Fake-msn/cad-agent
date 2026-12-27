// TCH_RADIUSDIM（TDbRadiusDim）结构化解码 + 默认标注文本重建。
// RE 依据：docs/superpowers/specs/2026-12-26-tch-radiusdim-design.md §2
//   - TDbRadiusDim::dwgInFields（V10 @0x1c288910）：继承 TDbCurveEntity；legacy own<2 直读，
//     新路 own=2（标本未观测，fail-closed）。
//   - 文本：flags&4 取自定义串；否则 GetDefaultText 生成 "R<radius>" / "%%c<2radius>"
//     （dimstyle 默认：字高 3.0mm、精度 0、比例 1；标本 85 条 flags 全 0、无自定义文本）。
//   - 位置：flags&2 用存储文本点；否则 GetDimStartPoint/GetDefaultTextPos（GetEndAngle=比例 d8）：
//     start = p170 + unit(p170→p158) × d8×d188；字高 = 3.0×d8；
//     文本左缘 = start + 法向 ×(1.5×d8)，旋转 = 归一化(angle(start→p170) − 布局旋转)。

namespace CadAgent.Core.Cad.Tarch;

public static class TchRadiusDimDecoder
{
    public static TchTextGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream);
            if (ver < 9) return null;
            // 新路（ver>=9 且 own=2）85 标本未观测：fail-closed
            return null;
        }
        catch { return null; }
    }

    private static TchTextGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
    {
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 1) return null; // 85 标本 own=1；own=2 无样本 fail-closed
        long? flagsRaw = r.ReadBitShort();
        if (flagsRaw is null) return null;
        int flags = (int)flagsRaw.Value;
        // HardPointerId dimstyle 句柄（句柄流，不占主流；dimstyle 默认值回退）
        double? d188 = TchPayloadCodec.ReadBitDouble(r);
        var p158 = TchPayloadCodec.ReadBitDoublePoint3d(r);
        var p170 = TchPayloadCodec.ReadRawPoint2d(r);
        if (d188 is null || p158 is null || p170 is null) return null;
        string? customText = (flags & 4) != 0 ? ReadStr()?.TrimEnd('\0') : null;
        if ((flags & 4) != 0 && customText is null) return null;
        (double X, double Y)? customPos = null;
        if ((flags & 2) != 0)
        {
            customPos = TchPayloadCodec.ReadRawPoint2d(r);
            if (customPos is null) return null;
        }

        double scale = TchPayloadCodec.ScaleOf(d8);
        double cx = p158.Value.X, cy = p158.Value.Y;
        double px = p170.Value.X, py = p170.Value.Y;
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(px) || !double.IsFinite(py)) return null;
        double radius = Math.Sqrt((cx - px) * (cx - px) + (cy - py) * (cy - py));
        if (!double.IsFinite(radius) || radius <= 0) return null;
        bool diameter = ((flags >> 4) & 1) != 0;
        string text = !string.IsNullOrEmpty(customText)
            ? customText!
            : (diameter ? "%%c" : "R") + Math.Round(diameter ? radius * 2.0 : radius,
                MidpointRounding.AwayFromZero).ToString("F0", System.Globalization.CultureInfo.InvariantCulture);
        double height = 3.0 * scale;
        if (!double.IsFinite(height) || height <= 0) return null;

        double x, y, rotation;
        if (customPos is { } cp)
        {
            if (!double.IsFinite(cp.X) || !double.IsFinite(cp.Y)) return null;
            x = cp.X; y = cp.Y;
            double ang = Math.Atan2(py - cy, px - cx); // p158→p170
            if (!TchPayloadCodec.TryNormalizeAngle(ang - layoutRotation, out rotation)) return null;
        }
        else
        {
            double dx = cx - px, dy = cy - py;
            double ux = dx / radius, uy = dy / radius;
            if (!double.IsFinite(d188.Value)) return null;
            double startDist = scale * d188.Value;
            double sx = px + ux * startDist, sy = py + uy * startDist;
            double ang = Math.Atan2(py - sy, px - sx);
            if (!double.IsFinite(ang)) return null;
            // 左缘 = start + 法向(ang+π/2) × 1.5×scale（对齐 5 居中文本的等价左基点）
            double off = 1.5 * scale;
            double nx = Math.Cos(ang + Math.PI / 2.0), ny = Math.Sin(ang + Math.PI / 2.0);
            x = sx + nx * off; y = sy + ny * off;
            if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
            if (!TchPayloadCodec.TryNormalizeAngle(ang - layoutRotation, out rotation)) return null;
        }
        return new TchTextGeom(text, x, y, height, rotation);
    }
}
