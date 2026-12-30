// TCH_OPENING（TDbOpening / TOpeningData）结构化解码 + 平面轮廓重建。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-opening-design.md §2
//   - TDbOpening::dwgInFields（V10 @0x1c2d94e0）：继承 TDbCurveEntity（classBytes 起于 TEntityBase）。
//   - legacy 容器（TEntityBase ver<7：AC1018 V5 内联 / V6 内联 XDataMap）：own ver 1..5
//     （insert/width/thickness/height/rotation/quadrant/kind/d198/label/labelPos/flag1d8/
//      flag 条件双值/kind 条件值/own≥2 的 4 双+段计数/own>2 尾段/own>3 d210）。
//   - V8/V10 加密路（TEntityBase ver≥9：AC1027；文本流 GUID/加密标量/字段表/XDataMap）：
//     own 闸=6 + own ver18(0x11/0x12)，insert 主流 (a,b,c)→世界 (c,a,b)，其余标量/字符串走文本流。
//   - 轮廓（TOpeningData::GetOutlinePoly 线性分支，GetSection 以 param_3=0 调用）：
//     P=insert(X,Y)；A=polar(P,rot,w/2)；B=polar(P,rot+π,w/2)；h=thickness*0.5（存储厚度）：
//     c1=polar(A,rot-π/2,h)、c2=polar(A,rot+π/2,h)、c3=polar(B,rot+π/2,h)、c4=polar(B,rot-π/2,h)。
//     （链接墙分支/弧墙投影分支不实现：标本 flag1d8 低字节 bit1 恒 0，且不解析墙链接对象。）

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchOpeningGeom(
    double InsertX,
    double InsertY,
    double InsertZ,
    double Width,
    double Thickness,
    double Height,
    double RotationRad,
    int Quadrant,
    int Kind,
    double D198,
    string Label,
    double LabelX,
    double LabelY,
    double LabelZ,
    int Flag1D8,
    double D258,
    double D2E0,
    double D300,
    double D308,
    int I208,
    int S350,
    bool B352,
    string Str358,
    double D360,
    double D368,
    double D370,
    double D378,
    double D210,
    IReadOnlyList<(double X, double Y)> Outline);

public static class TchOpeningDecoder
{
    private const double IntTolerance = 1e-6;

    public static TchOpeningGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream);
            if (ver < 9) return null;
            return DecodeStream(r, textStream);
        }
        catch
        {
            return null;
        }
    }

    // —— legacy（TEntityBase ver<7：AC1018 内联 / V6 文本流） ——

    private static TchOpeningGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
    {
        double? d8 = ver > 1 ? TchPayloadCodec.ReadBitDouble(r) : null;
        if (ver > 1 && d8 is null) return null;
        if (ver > 2 && TchPayloadCodec.ReadBitDouble(r) is null) return null;
        if (ver > 3)
        {
            if (r.ReadBits(8) is not ulong tbf) return null;
            // 计数走句柄流（本切片不读句柄流）：非 0 无法跳过 → fail-closed（真实标本两计数均为 0）。
            if ((tbf & 1) != 0 && r.ReadBits(8) is not 0UL) return null;
            if ((tbf & 2) != 0 && r.ReadBits(8) is not 0UL) return null;
        }
        bool hasStream = textStream is { Length: > 0 };
        TchBitReader? tr = hasStream ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 1 || ownRaw > 5) return null;
        int own = (int)ownRaw;

        var insert = TchPayloadCodec.ReadBitDoublePoint3d(r);
        double? width = TchPayloadCodec.ReadBitDouble(r);
        double? thickness = TchPayloadCodec.ReadBitDouble(r);
        double? height = TchPayloadCodec.ReadBitDouble(r);
        double? rotation = TchPayloadCodec.ReadBitDouble(r);
        if (insert is null || width is null || thickness is null || height is null || rotation is null) return null;
        if (r.ReadBits(8) is not ulong quadRaw) return null;
        if (r.ReadBits(8) is not ulong kindRaw) return null;
        double? d198 = TchPayloadCodec.ReadBitDouble(r);
        string? label = ReadStr()?.TrimEnd('\0');
        var labelPos = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (d198 is null || label is null || labelPos is null) return null;

        int flag;
        if (own < 2)
        {
            if (r.ReadBits(8) is not ulong flagRaw) return null;
            flag = (int)flagRaw;
            if ((flagRaw & 1) != 0) flag |= 0x101;
        }
        else
        {
            if (r.ReadBitShort() is not long flagRaw || flagRaw < 0 || flagRaw > 0xFFFF) return null;
            flag = (int)flagRaw;
        }
        int kind = (int)kindRaw;

        if ((flag & 1) != 0 || kind == 10)
        {
            if (TchPayloadCodec.ReadBitDouble(r) is null || TchPayloadCodec.ReadBitDouble(r) is null) return null;
        }
        if (kind == 4) return null; // XBayWindow 子对象结构无标本，fail-closed
        if (kind is 6 or 7 or 10)
        {
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null;
            if ((kind is 6 or 10) && TchPayloadCodec.ReadBitDouble(r) is null) return null;
        }

        double d258 = 0.0, d2e0 = 0.0, d300 = 0.0, d308 = 0.0;
        int i208 = 0, s350 = 0;
        bool b352 = false;
        string str358 = "";
        double d360 = 0.0, d368 = 0.0, d370 = 0.0, d378 = 0.0, d210 = 0.0;
        if (own >= 2)
        {
            double? v258 = TchPayloadCodec.ReadBitDouble(r);
            double? v2e0 = TchPayloadCodec.ReadBitDouble(r);
            double? v300 = TchPayloadCodec.ReadBitDouble(r);
            double? v308 = TchPayloadCodec.ReadBitDouble(r);
            if (v258 is null || v2e0 is null || v300 is null || v308 is null) return null;
            // 段列表（跨墙曲线段）：真实标本恒 0 段；非 0 结构本切片未实现 → fail-closed。
            if (r.ReadBitShort() is not 0L) return null;
            d258 = v258.Value;
            d2e0 = v2e0.Value;
            d300 = v300.Value;
            d308 = v308.Value;
            if (own > 2)
            {
                if (r.ReadBitLong() is not long v208) return null;
                if (r.ReadBitShort() is not long v350 || v350 < 0 || v350 > 0xFFFF) return null;
                if (r.ReadBit() is not bool v352) return null;
                string? v358 = ReadStr()?.TrimEnd('\0');
                double? v360 = TchPayloadCodec.ReadBitDouble(r);
                double? v368 = TchPayloadCodec.ReadBitDouble(r);
                double? v370 = TchPayloadCodec.ReadBitDouble(r);
                double? v378 = TchPayloadCodec.ReadBitDouble(r);
                if (v358 is null || v360 is null || v368 is null || v370 is null || v378 is null) return null;
                i208 = (int)v208;
                s350 = (int)v350;
                b352 = v352;
                str358 = v358;
                d360 = v360.Value;
                d368 = v368.Value;
                d370 = v370.Value;
                d378 = v378.Value;
            }
            if (own > 3)
            {
                double? v210 = TchPayloadCodec.ReadBitDouble(r);
                if (v210 is null) return null;
                d210 = v210.Value;
            }
        }
        _ = d8;
        return Build(insert.Value, width.Value, thickness.Value, height.Value, rotation.Value,
            (int)quadRaw, kind, d198.Value, label, labelPos.Value, flag,
            d258, d2e0, d300, d308, i208, s350, b352, str358, d360, d368, d370, d378, d210);
    }

    // —— V8/V10 加密路（TEntityBase ver≥9：AC1027；文本流） ——

    private static TchOpeningGeom? DecodeStream(TchBitReader r, byte[]? textStream)
    {
        if (textStream is not { Length: > 0 }) return null;
        int ver18 = (int)(r.ReadBits(8) ?? 0);
        if (ver18 != 0x11 && ver18 != 0x12) return null;
        var tr = new TchBitReader(textStream);
        string? guid1 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid1 is null || !guid1.StartsWith("{", StringComparison.Ordinal)) return null;
        int layout = TchPayloadCodec.LayoutOf(guid1);
        if (layout < 0) return null;
        (int X, int Y) = TchEncDim2Decoder.Keys(ver18, layout);
        int xor = (X >> 8) & 0xff;
        bool v10 = ver18 == 0x12;

        double? d8 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? d10 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? tbfD = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        if (d8 is null || d10 is null || tbfD is null || !TryInt(tbfD.Value, 0, 0xFFFF, out int tbf)) return null;
        if ((tbf & 1) != 0 && TchSymbWithTextCodec.DecNext(tr, Y, xor, v10) is null) return null;
        if ((tbf & 2) != 0 && TchSymbWithTextCodec.DecNext(tr, Y, xor, v10) is null) return null;

        if (!TchPayloadCodec.ReadEntityFields(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        if (!TchPayloadCodec.SkipXDataMap(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        string? sLayout2 = TchPayloadCodec.ReadUtf16String(tr);
        if (sLayout2 is null) return null;
        double? layout2 = TchEncDim2Decoder.Dec(sLayout2, Y, xor, v10);
        if (layout2 is null || !double.IsFinite(layout2.Value) || layout2.Value < 0 || layout2.Value > 255) return null;

        if (r.ReadBits(8) is not 6UL) return null; // own 闸
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10b = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);

        var insertFlow = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (insertFlow is null) return null;
        var insert = (X: insertFlow.Value.Z, Y: insertFlow.Value.X, Z: insertFlow.Value.Y);

        double? width = Next();
        double? thickness = Next();
        double? height = Next();
        double? rotation = Next();
        double? quadD = Next();
        double? kindD = Next();
        double? d198 = Next();
        if (width is null || thickness is null || height is null || rotation is null
            || quadD is null || kindD is null || d198 is null) return null;
        if (!TryInt(quadD.Value, 0, 255, out int quad)) return null;
        if (!TryInt(kindD.Value, 0, 255, out int kind)) return null;

        string? label = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (label is null) return null;
        var lpFlow = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (lpFlow is null) return null;
        var labelPos = (X: lpFlow.Value.Z, Y: lpFlow.Value.X, Z: lpFlow.Value.Y);

        double? flagD = Next();
        if (flagD is null || !TryInt(flagD.Value, 0, 0xFFFF, out int flag)) return null;
        if ((flag & 1) != 0 || kind == 10)
        {
            if (Next() is null || Next() is null) return null;
        }
        if (kind == 4) return null; // XBayWindow 子对象结构无标本，fail-closed
        if (kind is 6 or 7 or 10)
        {
            if (Next() is null) return null;
            if ((kind is 6 or 10) && Next() is null) return null;
        }

        double? d258 = Next();
        double? d2e0 = Next();
        double? d300 = Next();
        double? d308 = Next();
        if (d258 is null || d2e0 is null || d300 is null || d308 is null) return null;
        double? segD = Next();
        if (segD is null || !TryInt(segD.Value, 0, 0xFFFF, out int segCount) || segCount != 0) return null;
        double? i208D = Next();
        double? s350D = Next();
        double? b352D = Next();
        if (i208D is null || s350D is null || b352D is null) return null;
        if (!TryIntLong(i208D.Value, out int i208)) return null;
        if (!TryInt(s350D.Value, 0, 0xFFFF, out int s350)) return null;
        if (!TryInt(b352D.Value, 0, 1, out int b352)) return null;
        string? str358 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        double? d360 = Next();
        double? d368 = Next();
        double? d370 = Next();
        double? d378 = Next();
        double? d210 = Next();
        if (str358 is null || d360 is null || d368 is null || d370 is null || d378 is null || d210 is null) return null;

        return Build((insert.X, insert.Y, insert.Z), width.Value, thickness.Value, height.Value,
            rotation.Value, quad, kind, d198.Value, label, labelPos, flag,
            d258.Value, d2e0.Value, d300.Value, d308.Value, i208, s350, b352 != 0, str358,
            d360.Value, d368.Value, d370.Value, d378.Value, d210.Value);
    }

    private static bool TryInt(double v, int min, int max, out int result)
    {
        result = 0;
        if (!double.IsFinite(v) || v < min || v > max) return false;
        double rounded = Math.Round(v);
        if (Math.Abs(v - rounded) > IntTolerance) return false;
        result = (int)rounded;
        return true;
    }

    private static bool TryIntLong(double v, out int result)
    {
        result = 0;
        if (!double.IsFinite(v) || v < int.MinValue || v > int.MaxValue) return false;
        double rounded = Math.Round(v);
        if (Math.Abs(v - rounded) > IntTolerance) return false;
        result = (int)rounded;
        return true;
    }

    private static TchOpeningGeom? Build(
        (double X, double Y, double Z) insert,
        double width, double thickness, double height, double rotation,
        int quadrant, int kind, double d198, string label,
        (double X, double Y, double Z) labelPos, int flag,
        double d258, double d2e0, double d300, double d308,
        int i208, int s350, bool b352, string str358,
        double d360, double d368, double d370, double d378, double d210)
    {
        if (!double.IsFinite(insert.X) || !double.IsFinite(insert.Y) || !double.IsFinite(insert.Z)) return null;
        if (!double.IsFinite(width) || width <= 0) return null;
        if (!double.IsFinite(thickness) || thickness <= 0) return null;
        if (!double.IsFinite(height) || height <= 0) return null;
        if (!double.IsFinite(rotation)) return null;
        if (quadrant < 0 || quadrant > 255 || kind < 0 || kind > 255) return null;
        if (!double.IsFinite(d198) || !double.IsFinite(labelPos.X) || !double.IsFinite(labelPos.Y) || !double.IsFinite(labelPos.Z)) return null;
        if (!double.IsFinite(d258) || !double.IsFinite(d2e0) || !double.IsFinite(d300) || !double.IsFinite(d308)) return null;
        if (!double.IsFinite(d360) || !double.IsFinite(d368) || !double.IsFinite(d370) || !double.IsFinite(d378) || !double.IsFinite(d210)) return null;

        // GetOutlinePoly 线性分支（简单支路）：矩形中心 = insert(X,Y)，长轴沿 rotation 宽 width，
        // 短轴沿 rotation-π/2 宽 thickness（GetSection 传 param_3=0 → thickness*0.5）。
        double halfW = width * 0.5;
        double halfT = thickness * 0.5;
        double cosR = Math.Cos(rotation);
        double sinR = Math.Sin(rotation);
        double ax = insert.X + cosR * halfW;
        double ay = insert.Y + sinR * halfW;
        double bx = insert.X - cosR * halfW;
        double by = insert.Y - sinR * halfW;
        double nrx = sinR;   // cos(rotation - π/2)
        double nry = -cosR;  // sin(rotation - π/2)
        var outline = new (double X, double Y)[4]
        {
            (ax + nrx * halfT, ay + nry * halfT),
            (ax - nrx * halfT, ay - nry * halfT),
            (bx - nrx * halfT, by - nry * halfT),
            (bx + nrx * halfT, by + nry * halfT),
        };
        foreach (var pt in outline)
        {
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y)) return null;
        }

        return new TchOpeningGeom(
            insert.X, insert.Y, insert.Z, width, thickness, height, rotation,
            quadrant, kind, d198, label, labelPos.X, labelPos.Y, labelPos.Z, flag,
            d258, d2e0, d300, d308, i208, s350, b352, str358, d360, d368, d370, d378, d210,
            outline);
    }
}
