// TCH_RECTSTAIR（TDbRectStair，父类 TDbPolyPathEnt/TDbCurveEntity）结构化解码 + TDbRectStair::ExplodeTo/ExplodeOrDraw2d 2D 几何重建。
// RE 依据：docs/superpowers/specs/2026-12-30-tch-rectstair-design.md §2
//   - TDbRectStair::dwgInFields @0x1c41e1f0：TDbPolyPathEnt::dwgInFields（own<=3 + 软指针忽略）后 rectOwn<=7；
//     legacy own<7 直读，流 own=7 走 own18 + 文本流加密标量（Point3d 主流 (a,b,c)→(c,a,b)）。
//   - TDbRectStair::ExplodeTo @0x1c416d30：构造两跑 TDbLineStair（origin/rotation/width/steps/2DFlag），
//     平台矩形 [UpShift, UpRight, Origin, MidShift]（slab1==slab2 的矩形特化；arcPlatform 未观测 fail-closed）。
//   - TDbRectStair::ExplodeOrDraw2d @0x1c413aa0：CalSectPos 为第一跑设置 section 位置（标本 ascent=false→0.5/0.5），
//     再按 TDbStair::ExplodeOrDraw2d 画两跑；本批渲染两跑楼梯 + 平台轮廓，内部栏杆/箭头符号（flags bit10/17）披露未重建。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchRectStairGeom(
    int Version,
    int PolyOwn,
    int RectOwn,
    double OriginX,
    double OriginY,
    double OriginZ,
    double Rotation,
    double StepHeight,
    double TreadWidth,
    double StairWidth1,
    double StairWidth2,
    int Steps1,
    int Steps2,
    int Kind,
    int StartSide,
    int Alignment,
    uint Flags,
    double CutElevation,
    double BreakAngleRad,
    double SlabSize1,
    double SlabSize2,
    double TotalWidth,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> Segments,
    IReadOnlyList<(double X, double Y)> SlabOutline);

public static class TchRectStairDecoder
{
    private const double IntTolerance = 1e-6;
    private const double Pi = Math.PI;
    private const double HalfPi = Math.PI / 2.0;
    private const uint SupportedFlags = 0x60605u; // onGround/slant/manualSectPos/arrow/connectRail/showSlab
    private const int ExpectedAlignment = 2;

    public static TchRectStairGeom? Decode(
        byte[]? main, byte[]? textStream, TchGlobalConfig? config = null)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver >= 5 && ver < 7) return DecodeLegacy(ver, r, textStream, config);
            if (ver != 10 && ver != 11) return null;
            return DecodeStream(r, textStream, config);
        }
        catch
        {
            return null;
        }
    }

    private static TchRectStairGeom? DecodeLegacy(
        int ver, TchBitReader r, byte[]? textStream, TchGlobalConfig? config)
    {
        double? d8 = TchPayloadCodec.ReadBitDouble(r);
        double? d10 = TchPayloadCodec.ReadBitDouble(r);
        if (d8 is null || d10 is null || !double.IsFinite(d8.Value) || !double.IsFinite(d10.Value)) return null;
        if (r.ReadBits(8) is not ulong tbf) return null;
        if ((tbf & 1) != 0 && r.ReadBits(8) is null) return null;
        if ((tbf & 2) != 0 && r.ReadBits(8) is null) return null;
        bool hasText = textStream is { Length: > 0 };
        TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (!TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        double? stairWidth2Override = null;
        if (ver > 5 && !ReadXDataMap(r, ReadStr, out stairWidth2Override)) return null;
        return DecodeAfterCommon(ver, r, null, ReadStr, config, stairWidth2Override);
    }

    private static TchRectStairGeom? DecodeStream(
        TchBitReader r, byte[]? textStream, TchGlobalConfig? config)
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
        string? ReadStr() => TchPayloadCodec.ReadUtf16String(tr);
        double? d8 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? d10 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? tbfD = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        if (d8 is null || d10 is null || tbfD is null) return null;
        if (!double.IsFinite(d8.Value) || !double.IsFinite(d10.Value)) return null;
        if (!TryInt(tbfD.Value, 0, 3, out int tbf)) return null;
        for (int bit = 0; bit < 2; bit++)
        {
            if ((tbf & (1 << bit)) == 0) continue;
            double? countD = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
            if (countD is null) return null;
            int delta = bit == 0 ? 5 : 3;
            if (!TryInt(countD.Value, delta, 0xFF, out _)) return null;
        }
        if (!TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (!ReadXDataMap(r, ReadStr, out double? stairWidth2Override)) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        string? s120 = TchPayloadCodec.ReadUtf16String(tr);
        if (s120 is null) return null;
        double? b120 = TchEncDim2Decoder.Dec(s120, Y, xor, v10);
        if (b120 is null || !double.IsFinite(b120.Value) || b120.Value < 0 || b120.Value > 255) return null;
        return DecodeAfterCommon(10, r, tr, ReadStr, config, stairWidth2Override, layout);
    }

    private static TchRectStairGeom? DecodeAfterCommon(
        int ver, TchBitReader r, TchBitReader? tr, Func<string?> readStr,
        TchGlobalConfig? config, double? stairWidth2Override = null, int layout = 0)
    {
        if (r.ReadBits(8) is not ulong polyOwnRaw || polyOwnRaw > 3) return null;
        int polyOwn = (int)polyOwnRaw;
        if (polyOwn == 3)
        {
            if (r.ReadBits(8) is not ulong polyOwn2Raw || (polyOwn2Raw != 0x11 && polyOwn2Raw != 0x12)) return null;
        }
        if (r.ReadBits(8) is not ulong rectOwnRaw || rectOwnRaw > 7) return null;
        int rectOwn = (int)rectOwnRaw;

        double ox, oy, oz, rotation, stepHeight, treadWidth, width1, width2;
        double totalWidth, cutElevation, breakAngle, slab1, slab2, d200, d208;
        int steps1, steps2, kind, startSide, alignment, u260;
        uint flags;

        if (ver == 10)
        {
            if (tr is null) return null;
            if (rectOwn != 7) return null;
            if (r.ReadBits(8) is not ulong own18Raw || (own18Raw != 0x11 && own18Raw != 0x12)) return null;
            int own18 = (int)own18Raw;
            (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
            int xor2 = (X2 >> 8) & 0xff;
            bool v10b = own18 == 0x12;
            double? Next() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);
            var pRaw = TchPayloadCodec.ReadBitDoublePoint3d(r);
            if (pRaw is null) return null;
            // 主流点序 (a,b,c) → 世界 (X=c, Y=a, Z=b)，同 TCH_SPACE/TCH_LINESTAIR。
            ox = pRaw.Value.Z; oy = pRaw.Value.X; oz = pRaw.Value.Y;
            double? d190 = Next(), d158 = Next(), d160 = Next(), d168 = Next(), d170 = Next();
            double? b198 = Next(), b199 = Next(), d1a0 = Next(), d1a8 = Next();
            double? b1c0 = Next(), b1c1 = Next(), b1c2 = Next();
            double? d1b0 = Next(), d1b8 = Next(), f1c4 = Next();
            double? d1c8 = Next(), d1d0 = Next(), d1d8 = Next();
            double? d200d = Next(), d208d = Next(), b210 = Next();
            double? d218d = Next(), d220d = Next(), d228d = Next(), d230d = Next();
            double? d238d = Next(), d248d = Next(), d240d = Next(), d250d = Next(), d258d = Next();
            double? u260d = Next();
            if (d190 is null || d158 is null || d160 is null || d168 is null || d170 is null
                || b198 is null || b199 is null || d1a0 is null || d1a8 is null
                || b1c0 is null || b1c1 is null || b1c2 is null
                || d1b0 is null || d1b8 is null || f1c4 is null
                || d1c8 is null || d1d0 is null || d1d8 is null
                || d200d is null || d208d is null || b210 is null
                || d218d is null || d220d is null || d228d is null || d230d is null
                || d238d is null || d248d is null || d240d is null || d250d is null || d258d is null
                || u260d is null) return null;
            if (!Finite(d190.Value, d158.Value, d160.Value, d168.Value, d170.Value, d1a0.Value, d1a8.Value,
                    d1b0.Value, d1b8.Value, d1c8.Value, d1d0.Value, d1d8.Value, d200d.Value, d208d.Value,
                    d218d.Value, d220d.Value, d228d.Value, d230d.Value, d238d.Value, d248d.Value,
                    d240d.Value, d250d.Value, d258d.Value)) return null;
            if (!TryInt(b198.Value, 2, 255, out steps1) || !TryInt(b199.Value, 2, 255, out steps2)) return null;
            if (!TryInt(b1c0.Value, 0, 2, out kind) || !TryInt(b1c1.Value, 0, 1, out startSide)) return null;
            if (!TryInt(b1c2.Value, 0, 3, out alignment)) return null;
            if (!TryInt(b210.Value, 0, 255, out _)) return null;
            if (!TryInt(f1c4.Value, 0, int.MaxValue, out int flagsInt)) return null;
            if (!TryInt(u260d.Value, 0, 0xFFFF, out u260)) return null;
            rotation = d190.Value; stepHeight = d158.Value; treadWidth = d160.Value;
            width1 = d168.Value; width2 = stairWidth2Override ?? d168.Value;
            totalWidth = d1a0.Value; cutElevation = d228d.Value; breakAngle = d230d.Value;
            slab1 = d248d.Value; slab2 = d240d.Value;
            d200 = d200d.Value; d208 = d208d.Value;
            flags = (uint)flagsInt;
        }
        else
        {
            if (rectOwn != 4 || polyOwn != 2) return null;
            double? px = TchPayloadCodec.ReadBitDouble(r), py = TchPayloadCodec.ReadBitDouble(r), pz = TchPayloadCodec.ReadBitDouble(r);
            if (px is null || py is null || pz is null) return null;
            double? d190 = TchPayloadCodec.ReadBitDouble(r), d158 = TchPayloadCodec.ReadBitDouble(r);
            double? d160 = TchPayloadCodec.ReadBitDouble(r), d168 = TchPayloadCodec.ReadBitDouble(r);
            double? d170 = TchPayloadCodec.ReadBitDouble(r);
            if (d190 is null || d158 is null || d160 is null || d168 is null || d170 is null) return null;
            if (r.ReadBits(8) is not ulong b198r || r.ReadBits(8) is not ulong b199r) return null;
            double? d1a0 = TchPayloadCodec.ReadBitDouble(r), d1a8 = TchPayloadCodec.ReadBitDouble(r);
            if (d1a0 is null || d1a8 is null) return null;
            if (r.ReadBits(8) is not ulong b1c0r || r.ReadBits(8) is not ulong b1c1r || r.ReadBits(8) is not ulong b1c2r) return null;
            double? d1b0 = TchPayloadCodec.ReadBitDouble(r), d1b8 = TchPayloadCodec.ReadBitDouble(r);
            if (d1b0 is null || d1b8 is null) return null;
            if (r.ReadBitLong() is not long f1c4r) return null;
            double? d1c8 = TchPayloadCodec.ReadBitDouble(r), d1d0 = TchPayloadCodec.ReadBitDouble(r), d1d8 = TchPayloadCodec.ReadBitDouble(r);
            if (d1c8 is null || d1d0 is null || d1d8 is null) return null;
            double? d200d = TchPayloadCodec.ReadBitDouble(r), d208d = TchPayloadCodec.ReadBitDouble(r);
            if (d200d is null || d208d is null) return null;
            if (r.ReadBits(8) is null) return null; // b210（未参与 2D 几何）
            double? d218 = TchPayloadCodec.ReadBitDouble(r), d220 = TchPayloadCodec.ReadBitDouble(r);
            double? d228 = TchPayloadCodec.ReadBitDouble(r), d230 = TchPayloadCodec.ReadBitDouble(r);
            double? d238 = TchPayloadCodec.ReadBitDouble(r), d248 = TchPayloadCodec.ReadBitDouble(r);
            double? d240 = TchPayloadCodec.ReadBitDouble(r), d250 = TchPayloadCodec.ReadBitDouble(r);
            double? d258 = TchPayloadCodec.ReadBitDouble(r);
            if (d218 is null || d220 is null || d228 is null || d230 is null || d238 is null
                || d248 is null || d240 is null || d250 is null || d258 is null) return null;
            if (!Finite(px.Value, py.Value, pz.Value, d190.Value, d158.Value, d160.Value, d168.Value,
                    d170.Value, d1a0.Value, d1a8.Value, d1b0.Value, d1b8.Value, d1c8.Value, d1d0.Value,
                    d1d8.Value, d200d.Value, d208d.Value, d218.Value, d220.Value, d228.Value, d230.Value,
                    d238.Value, d248.Value, d240.Value, d250.Value, d258.Value)) return null;
            ox = px.Value; oy = py.Value; oz = pz.Value;
            rotation = d190.Value; stepHeight = d158.Value; treadWidth = d160.Value;
            width1 = d168.Value; width2 = stairWidth2Override ?? d168.Value;
            steps1 = (int)b198r; steps2 = (int)b199r;
            kind = (int)b1c0r; startSide = (int)b1c1r; alignment = (int)b1c2r;
            totalWidth = d1a0.Value; cutElevation = d228.Value; breakAngle = d230.Value;
            slab1 = d248.Value; slab2 = d240.Value;
            d200 = d200d.Value; d208 = d208d.Value;
            flags = unchecked((uint)f1c4r);
            u260 = 9;
        }
        return Build(ver, polyOwn, rectOwn, ox, oy, oz, rotation, stepHeight, treadWidth,
            width1, width2, steps1, steps2, kind, startSide, alignment, flags, cutElevation,
            breakAngle, slab1, slab2, totalWidth, d200, d208, config);
    }

    private static TchRectStairGeom? Build(
        int ver, int polyOwn, int rectOwn,
        double ox, double oy, double oz, double rotation, double stepHeight, double treadWidth,
        double stairWidth1, double stairWidth2, int steps1, int steps2, int kind, int startSide,
        int alignment, uint flags, double cutElevation, double breakAngle,
        double slab1, double slab2, double totalWidth, double d200, double d208,
        TchGlobalConfig? config)
    {
        if (!Finite(ox, oy, oz, rotation, stepHeight, treadWidth, stairWidth1, stairWidth2,
                cutElevation, breakAngle, slab1, slab2, totalWidth)) return null;
        if (!(stepHeight > 0) || !(treadWidth > 0) || !(stairWidth1 > 0) || !(stairWidth2 > 0)
            || !(totalWidth > 0)) return null;
        if (flags != SupportedFlags) return null; // 其余标志位分支（ascent/arc/outRail/侧梁/双eva）无标本 fail-closed
        if (kind is < 0 or > 2 || startSide is < 0 or > 1) return null;
        if (alignment != ExpectedAlignment) return null; // 仅标本 alignment=2
        if (steps1 is < 2 or > 255 || steps2 is < 2 or > 255) return null;
        if (!(slab1 > 0) || !(slab2 > 0)) return null;
        if (Math.Abs(slab1 - slab2) > 1e-6) return null; // 非等长平台双凸点无标本 fail-closed

        int n1 = steps1 - 1, n2 = steps2 - 1; // flags 固定非 ascent
        double length1 = n1 * treadWidth;
        double upRight = totalWidth;
        double angleDown = rotation - HalfPi;

        // 平台尺寸：GetSlabSize1/2（alignment=2 → 因子 1.0；标本 steps 相等 diff=0 → 均返回 d170）。
        double diff = n1 * treadWidth - n2 * treadWidth;
        double mWidth = slab1; // d170 == d248 == d240（标本实测）
        double size1 = Math.Abs(diff) <= 1e-9 ? mWidth : mWidth - diff;
        double size2 = Math.Abs(diff) <= 1e-9 ? mWidth : mWidth + diff;
        if (!(size1 > 0) || !(size2 > 0)) return null;

        var origin = new Pt(ox, oy);
        var up = Polar(origin, rotation, upRight);
        var midShift = Polar(origin, angleDown, startSide == 0 ? size1 : size2);
        var upShift = Polar(up, angleDown, startSide == 0 ? size2 : size1);

        double elevation = oz + steps1 * stepHeight;
        Pt o1, o2;
        if (startSide == 0)
        {
            o1 = Polar(midShift, angleDown, length1);
            o2 = upShift;
        }
        else
        {
            var temp = Polar(upShift, angleDown, length1);
            o1 = Polar(temp, rotation + Pi, stairWidth1);
            o2 = Polar(midShift, rotation, stairWidth2);
        }
        if (!FinitePt(o1) || !FinitePt(o2)) return null;

        int sectionPos = kind == 2 ? -1 : 0;
        int child1Flag = kind switch { 0 => 2, 1 => 3, _ => 1 };
        int child2Flag = 1;
        double breakStart1 = 0.4, breakEnd1 = 0.6;
        if (kind != 2)
        {
            // GetSectStairPos：0 < cutElevation < steps1*stepHeight 才落第一跑；否则标本外 fail-closed。
            if (!(cutElevation > 0) || !(cutElevation < steps1 * stepHeight)) return null;
            if (!CalSectBreakPositions(oz, steps1, steps2, stepHeight, treadWidth, cutElevation, breakAngle,
                    length1, out breakStart1, out breakEnd1))
            {
                child1Flag = 1;
                breakStart1 = 0.4; breakEnd1 = 0.6;
            }
        }
        else
        {
            child1Flag = 1;
        }

        var segs = new List<IReadOnlyList<(double X, double Y)>>();
        var c1 = TchLineStairDecoder.Build(0, 3, 2, steps1, stepHeight,
            (child1Flag & 0xF) | ((kind != 2 ? 1 : 0) << 4), breakStart1, breakEnd1,
            4, 200, 120, 120, treadWidth, stairWidth1, o1.X, o1.Y, oz,
            NormalizeRotation(rotation), 0, config);
        if (c1 is null) return null;
        var c2 = TchLineStairDecoder.Build(0, 3, 2, steps2, stepHeight,
            (child2Flag & 0xF) | ((kind != 2 ? 1 : 0) << 4), 0.4, 0.6,
            4, 200, 120, 120, treadWidth, stairWidth2, o2.X, o2.Y, elevation,
            NormalizeRotation(rotation + Pi), 0, config);
        if (c2 is null) return null;
        segs.AddRange(c1.Segments);
        segs.AddRange(c2.Segments);

        var slabPoly = new List<Pt> { upShift, up, origin, midShift };
        foreach (Pt p in slabPoly)
        {
            if (!FinitePt(p)) return null;
        }
        if (SignedArea(slabPoly) > 0) slabPoly.Reverse();
        var slabOutline = new List<(double X, double Y)>(slabPoly.Count);
        foreach (Pt p in slabPoly) slabOutline.Add((p.X, p.Y));
        return new TchRectStairGeom(ver, polyOwn, rectOwn, ox, oy, oz, rotation,
            stepHeight, treadWidth, stairWidth1, stairWidth2, steps1, steps2,
            kind, startSide, alignment, flags, cutElevation, breakAngle,
            size1, size2, totalWidth, segs, slabOutline);
    }

    private static bool CalSectBreakPositions(
        double elevation, int steps1, int steps2, double stepHeight, double treadWidth,
        double cutElevation, double breakAngle, double length1,
        out double start, out double end)
    {
        start = 0.4; end = 0.6;
        // GetSectStepNum（非 ascent；cutElevation <= steps1*stepHeight 已由调用方保证）
        double sectStep = cutElevation / stepHeight + 0.5;
        double dVar9 = (sectStep - 0.5) * treadWidth;
        double dVar10 = treadWidth;
        double cos = Math.Cos(breakAngle);
        if (Math.Abs(cos) <= 1e-9) return false;
        double tan = Math.Tan(breakAngle);
        double dVar12 = tan * elevation * 0.5;
        double dVar11 = Math.Abs(dVar12) + dVar9 + dVar10 / 3.0;
        if (length1 <= dVar11 || (dVar9 - Math.Abs(dVar12) - dVar10 / 3.0) < 1e-9) return false;
        double s = (dVar9 - dVar12) / length1;
        double e = (dVar12 + dVar9) / length1;
        if (s > 0 && s < 1) start = s;
        if (e > 0 && e < 1) end = e;
        return true;
    }

    private static bool ReadXDataMap(TchBitReader r, Func<string?> readStr, out double? stairWidth2)
    {
        stairWidth2 = null;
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
                    double? v = TchPayloadCodec.ReadBitDouble(r);
                    if (v is null) return false;
                    if (key == "T20V7d2") stairWidth2 = v;
                    break;
                case 8:
                    if (readStr() is null) return false;
                    break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                    for (int i = 0; i < 3; i++)
                        if (TchPayloadCodec.ReadBitDouble(r) is null) return false;
                    break;
                case 0x4009:
                    if (readStr() is null) return false;
                    break;
                default:
                    return false;
            }
        }
    }

    private sealed record Pt(double X, double Y);

    private static Pt Polar(Pt p, double angle, double dist) =>
        new(p.X + Math.Cos(angle) * dist, p.Y + Math.Sin(angle) * dist);

    private static double NormalizeRotation(double a)
    {
        double r = a % (2 * Pi);
        if (r < 0) r += 2 * Pi;
        return r >= 2 * Pi ? 0 : r;
    }

    private static double SignedArea(List<Pt> poly)
    {
        double sum = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            Pt a = poly[i], b = poly[(i + 1) % poly.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum * 0.5;
    }

    private static bool FinitePt(Pt p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

    private static bool Finite(params double[] values)
    {
        foreach (double v in values) if (!double.IsFinite(v)) return false;
        return true;
    }

    private static bool TryInt(double v, long min, long max, out int result)
    {
        result = 0;
        if (!double.IsFinite(v) || v < min || v > max) return false;
        double rounded = Math.Round(v);
        if (Math.Abs(v - rounded) > IntTolerance) return false;
        result = (int)rounded;
        return true;
    }
}
