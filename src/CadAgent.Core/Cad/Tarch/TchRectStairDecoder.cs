// TCH_RECTSTAIR（TDbRectStair，父类 TDbPolyPathEnt/TDbCurveEntity）结构化解码 + TDbRectStair::ExplodeTo/ExplodeOrDraw2d 2D 几何重建。
// RE 依据：docs/superpowers/specs/2026-12-30-tch-rectstair-design.md §2
//   - TDbRectStair::dwgInFields @0x1c41e1f0：TDbPolyPathEnt::dwgInFields（own<=3 + 软指针忽略）后 rectOwn<=7；
//     legacy own<7 直读，流 own=7 走 own18 + 文本流加密标量（Point3d 主流 (a,b,c)→(c,a,b)）。
//   - TDbRectStair::ExplodeTo @0x1c416d30：构造两跑 TDbLineStair（origin/rotation/width/steps/2DFlag），
//     平台矩形 [UpShift, UpRight, Origin, MidShift]（slab1==slab2 的矩形特化；arcPlatform 未观测 fail-closed）。
//   - TDbRectStair::ExplodeOrDraw2d @0x1c413aa0：CalSectPos 为第一跑设置 section 位置（标本 ascent=false→0.5/0.5），
//     再按 TDbStair::ExplodeOrDraw2d 画两跑；本批渲染两跑楼梯 + 平台轮廓 + 内部栏杆；
//     箭头符号（flags bit10）只重建 GetDefaultArrow @0x1c419680 的 Poly2D 路径，
//     头部尺寸（g_nArrowLen/g_nArrowWidth 由 LoadConfig 运行期写入，不在载荷内）与「上/下」文字（TDbText）披露未重建。
//   - evaRadius（GetEvaRadius @0x1c41aa00）：单=flags bit16、双=flags bit22，两条 90° 弧折线 + 一条连接线。
//   - 侧梁（flags bit20/21 → ExplodeTo 197–211 行 SetSideBeam(0/1) 写给两跑子 TDbLineStair 的 flags170 3DFlag bit1/2；
//     偏移量=子跑 +0x1a0=SetBeamThick(GetBeamThick(this)=+0x1d0)=d1d0，几何见 TchLineStairDecoder.Build）。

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
    double MStairWidth,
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
    IReadOnlyList<(double X, double Y)> SlabOutline,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> HandrailPolylines,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> HandrailSegments,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> ArrowPolylines,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> EvaRadiusPolylines,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> EvaRadiusSegments,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> OutRailPolylines,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> OutRailSegments);

public static class TchRectStairDecoder
{
    private const double IntTolerance = 1e-6;
    private const double Pi = Math.PI;
    private const double Eps = 1e-9;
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

        double ox, oy, oz, rotation, stepHeight, treadWidth, width1, width2, mWidth;
        double totalWidth, cutElevation, breakAngle, slab1, slab2, hrD218, hrD220, hrD1b0, hrD1b8;
        double d1c8v, d1d0v;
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
            width1 = d168.Value; width2 = stairWidth2Override ?? d168.Value; mWidth = d170.Value;
            totalWidth = d1a0.Value; cutElevation = d228d.Value; breakAngle = d230d.Value;
            slab1 = d248d.Value; slab2 = d240d.Value;
            hrD218 = d218d.Value; hrD220 = d220d.Value; hrD1b0 = d1b0.Value; hrD1b8 = d1b8.Value;
            d1c8v = d1c8.Value; d1d0v = d1d0.Value;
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
            width1 = d168.Value; width2 = stairWidth2Override ?? d168.Value; mWidth = d170.Value;
            steps1 = (int)b198r; steps2 = (int)b199r;
            kind = (int)b1c0r; startSide = (int)b1c1r; alignment = (int)b1c2r;
            totalWidth = d1a0.Value; cutElevation = d228.Value; breakAngle = d230.Value;
            slab1 = d248.Value; slab2 = d240.Value;
            hrD218 = d218.Value; hrD220 = d220.Value; hrD1b0 = d1b0.Value; hrD1b8 = d1b8.Value;
            d1c8v = d1c8.Value; d1d0v = d1d0.Value;
            flags = unchecked((uint)f1c4r);
            u260 = 9;
        }
        return Build(ver, polyOwn, rectOwn, ox, oy, oz, rotation, stepHeight, treadWidth,
            width1, width2, mWidth, steps1, steps2, kind, startSide, alignment, flags,
            cutElevation, breakAngle, slab1, slab2, totalWidth, hrD218, hrD220, hrD1b0, hrD1b8,
            d1c8v, d1d0v, config);
    }

    private static TchRectStairGeom? Build(
        int ver, int polyOwn, int rectOwn,
        double ox, double oy, double oz, double rotation, double stepHeight, double treadWidth,
        double stairWidth1, double stairWidth2, double mStairWidth, int steps1, int steps2,
        int kind, int startSide, int alignment, uint flags, double cutElevation, double breakAngle,
        double slab1, double slab2, double totalWidth, double handrailD218, double handrailD220,
        double handrailD1b0, double handrailD1b8, double rectD1c8, double rectD1d0, TchGlobalConfig? config)
    {
        // bit0/1/2/3/9/10/13/16/17/18/20/21/22（onGround/ascent/slant/arcPlatform/manual/arrow/outRail/单 evaRadius/connectRail/showSlab/侧梁 bit20·21/双 evaRadius）
        const uint allowedFlags = 0x77260Fu;
        if ((flags & ~allowedFlags) != 0) return null; // 其余未观测位仍 fail-closed
        if (!Finite(ox, oy, oz, rotation, stepHeight, treadWidth, stairWidth1, stairWidth2,
                mStairWidth, cutElevation, breakAngle, slab1, slab2, totalWidth,
                handrailD218, handrailD220, handrailD1b0, handrailD1b8, rectD1c8, rectD1d0)) return null;
        // d1b8 只参与 outRail 的 kind2 门控；内栏杆 dVar19 的 d1b8 加项未建模（标本 d1b8=0 等价）→ 非零 fail-closed。
        if (handrailD1b8 != 0.0) return null;
        if (!(stepHeight > 0) || !(treadWidth > 0) || !(stairWidth1 > 0) || !(stairWidth2 > 0)
            || !(mStairWidth > 0) || !(totalWidth > 0)) return null;
        if (kind is < 0 or > 2 || startSide is < 0 or > 1 || alignment is < 0 or > 3) return null;
        if (steps1 is < 2 or > 255 || steps2 is < 2 or > 255) return null;
        bool isAscent = (flags & 2u) != 0;
        bool hasSlant = (flags & 4u) != 0;
        int n1 = isAscent ? steps1 : steps1 - 1;
        int n2 = isAscent ? steps2 : steps2 - 1;
        double len1 = n1 * treadWidth;
        double len2 = n2 * treadWidth;
        if (!(len1 > 0) || !(len2 > 0)) return null;

        double diff = n1 * treadWidth - n2 * treadWidth;
        double factor = alignment == 1 ? 0.5 : 1.0;
        double size1, size2;
        if (alignment == 3) { size1 = slab1; size2 = slab2; }
        else if (alignment != 0)
        {
            if (diff > Eps) { size1 = mStairWidth; size2 = mStairWidth + factor * diff; }
            else { size1 = mStairWidth - factor * diff; size2 = mStairWidth; }
        }
        else { size1 = size2 = mStairWidth; }
        if (!(size1 > 0) || !(size2 > 0)) return null;

        var origin = new Pt(ox, oy);
        double down = rotation - HalfPi;
        var up = Polar(origin, rotation, totalWidth);
        var midShift = Polar(origin, down, startSide == 0 ? size1 : size2);
        var upShift = Polar(up, down, startSide == 0 ? size2 : size1);
        double elevation = oz + steps1 * stepHeight;
        Pt o1, o2;
        if (startSide == 0)
        {
            o1 = Polar(midShift, down, len1);
            o2 = upShift;
        }
        else
        {
            var tmp = Polar(upShift, down, len1);
            o1 = Polar(tmp, rotation + Pi, stairWidth1);
            o2 = Polar(midShift, rotation, stairWidth2);
        }
        if (!FinitePt(o1) || !FinitePt(o2)) return null;

        int child1Flag = 1, child2Flag = 1;
        double c1Start = 0.4, c1End = 0.6, c2Start = 0.4, c2End = 0.6;
        int sectPos = kind == 2 ? -1 : GetSectStairPos(isAscent, steps1, steps2, stepHeight, cutElevation);
        if (kind != 2 && (sectPos == 0 || sectPos == 1))
        {
            int target2D = kind == 0 ? 2 : 3;
            double zChild = sectPos == 0 ? oz : elevation;
            double lenChild = sectPos == 0 ? len1 : len2;
            if (CalSectBreakPositions(isAscent, steps1, steps2, stepHeight, treadWidth, cutElevation,
                    breakAngle, len1, zChild, lenChild, sectPos == 1, out double bs, out double be))
            {
                if (sectPos == 0) { child1Flag = target2D; c1Start = bs; c1End = be; }
                else { child2Flag = target2D; c2Start = bs; c2End = be; }
            }
        }

        uint childFlags190 = (isAscent ? 2u : 0u) | (hasSlant ? 4u : 0u);
        // 侧梁（ExplodeTo 197–211 行）：bit20 → 子跑 side=startSide，bit21 → side=1−startSide（两跑同侧别映射），
        // 经 TDbStair::SetSideBeam 写入子跑 flags170 高半字节 bit1(side0)/bit2(side1)；子跑 +0x1a0 由
        // TDbStair::SetBeamThick(GetBeamThick(this)=+0x1d0) 赋值即 rectD1d0（TDbStair::ExplodeOrDraw2d 侧梁偏移量）。
        bool sideBeamStart = (flags & 0x100000u) != 0;
        bool sideBeamOther = (flags & 0x200000u) != 0;
        bool runSide0Beam = startSide == 0 ? sideBeamStart : sideBeamOther;
        bool runSide1Beam = startSide == 0 ? sideBeamOther : sideBeamStart;
        int sideBeamBits = (runSide0Beam ? 2 : 0) | (runSide1Beam ? 4 : 0);
        int child3D = (kind != 2 ? 1 : 0) | sideBeamBits;
        var segs = new List<IReadOnlyList<(double X, double Y)>>();
        var c1 = TchLineStairDecoder.Build(0, 3, 2, steps1, stepHeight,
            (child1Flag & 0xF) | ((child3D & 0xF) << 4), c1Start, c1End,
            childFlags190, rectD1c8, rectD1d0, 120, treadWidth, stairWidth1, o1.X, o1.Y, oz,
            NormalizeRotation(rotation), 0, config);
        if (c1 is null) return null;
        var c2 = TchLineStairDecoder.Build(0, 3, 2, steps2, stepHeight,
            (child2Flag & 0xF) | ((child3D & 0xF) << 4), c2Start, c2End,
            childFlags190, rectD1c8, rectD1d0, 120, treadWidth, stairWidth2, o2.X, o2.Y, elevation,
            NormalizeRotation(rotation + Pi), 0, config);
        if (c2 is null) return null;
        segs.AddRange(c1.Segments);
        segs.AddRange(c2.Segments);

        var slabPoly = new List<Pt> { upShift, up, origin, midShift };
        if (Math.Abs(size1 - size2) > Eps)
        {
            Pt a, b;
            double ang;
            bool smallFirst = startSide == 0
                ? !(size1 - Eps <= size2)   // startSide0 && size1 > size2
                : size1 < size2 - Eps;      // startSide1 && size1 < size2
            if (smallFirst)
            {
                a = Polar(midShift, rotation, stairWidth1);
                ang = rotation + HalfPi;
            }
            else
            {
                a = Polar(midShift, rotation, totalWidth - stairWidth2);
                ang = rotation - HalfPi;
            }
            b = Polar(a, ang, Math.Abs(size1 - size2));
            slabPoly.Add(a);
            slabPoly.Add(b);
        }
        foreach (Pt p in slabPoly) if (!FinitePt(p)) return null;
        bool isArc = (flags & 8u) != 0;
        bool showSlab = (flags & 0x40000u) != 0; // ExplodeOrDraw2d: flags>>18 & 1 才画平台
        List<(double X, double Y)> slabOutline;
        if (!showSlab)
        {
            slabOutline = new List<(double X, double Y)>();
        }
        else if (isArc)
        {
            var verts = new List<TchOutlineVertex>(slabPoly.Count);
            for (int i = 0; i < slabPoly.Count; i++)
            {
                double bulge = i == 1 ? Pi : 0.0; // ExplodeTo: arcPlatform 时 Up 节点 bulge=π
                verts.Add(new TchOutlineVertex(slabPoly[i].X, slabPoly[i].Y, bulge));
            }
            slabOutline = TchPointScan.TessellateOutline(new TchOutline { Flags = 1, Vertices = verts }, 16);
            if (slabOutline.Count < 3) return null;
            double area = SignedAreaPts(slabOutline);
            if (area > 0) slabOutline.Reverse();
        }
        else
        {
            if (SignedArea(slabPoly) > 0) slabPoly.Reverse();
            slabOutline = new List<(double X, double Y)>(slabPoly.Count);
            foreach (Pt p in slabPoly) slabOutline.Add((p.X, p.Y));
        }

        BuildHandrail(ox, oy, oz, rotation, stepHeight, treadWidth, stairWidth1, stairWidth2,
            steps1, steps2, kind, startSide, size1, size2, len1, len2, totalWidth,
            elevation, cutElevation, handrailD218, handrailD220, handrailD1b0, flags,
            c1Start, c1End, c2Start, c2End,
            o1, o2, midShift, upShift,
            out var handrailPolys, out var handrailSegs);

        var arrowPolys = BuildArrows(rotation, treadWidth, stairWidth1, stairWidth2, mStairWidth,
            steps1, steps2, kind, startSide, isArc, flags, len1, len2, totalWidth, o1, o2);

        var evaPolys = new List<IReadOnlyList<(double X, double Y)>>();
        var evaSegs = new List<IReadOnlyList<(double X, double Y)>>();
        if ((flags & 0x10000u) != 0) // IsSingleEvaRadius = flags bit16
        {
            BuildEvaRadius(true, rotation, treadWidth, stairWidth1, stairWidth2, mStairWidth,
                steps1, steps2, size1, size2, totalWidth, origin, out var p1, out var s1);
            evaPolys.AddRange(p1);
            evaSegs.AddRange(s1);
        }
        if ((flags & 0x400000u) != 0) // IsDoubleEvaRadius = flags bit22
        {
            BuildEvaRadius(false, rotation, treadWidth, stairWidth1, stairWidth2, mStairWidth,
                steps1, steps2, size1, size2, totalWidth, origin, out var p2, out var s2);
            evaPolys.AddRange(p2);
            evaSegs.AddRange(s2);
        }

        BuildOutRail(rotation, treadWidth, stairWidth1, stairWidth2, steps1, steps2,
            kind, startSide, size1, size2, len1, len2, handrailD218, handrailD220,
            handrailD1b0, handrailD1b8, flags, o1, o2, sectPos, c1Start, c1End, c2Start, c2End,
            out var outRailPolys, out var outRailSegs);

        return new TchRectStairGeom(ver, polyOwn, rectOwn, ox, oy, oz, rotation,
            stepHeight, treadWidth, stairWidth1, stairWidth2, mStairWidth, steps1, steps2,
            kind, startSide, alignment, flags, cutElevation, breakAngle,
            size1, size2, totalWidth, segs, slabOutline, handrailPolys, handrailSegs, arrowPolys,
            evaPolys, evaSegs, outRailPolys, outRailSegs);
    }

    /// <summary>
    /// outRail（flags bit13 = IsOutRail）：ExplodeTo @0x1c416d30 725–891 行。
    /// 每条外栏杆取对应子跑侧曲线 GetSideCurve2d(startSide) 沿子跑 rotation 方向偏移 dVar19
    /// （startSide≠0 取负）后的两端点 P1/P2，再按 ±π/2 极坐标叠加 v22(=d220，kind2 有修正) /
    /// dVar14(=d218，bit17 减 d1b0/2) / dVar2(非 ascent 的 treadWidth/2) 生成 1–2 节点。
    /// 绘制复用 EmitRail（宽度默认 60 → ±30；temp stair 2DFlag 2/4 裁剪；
    /// TDbHandRail::ExplodeOrDraw2d 不看 style）。d1b8 只参与 kind2 分支门控（dVar19 的 d1b8 项未建模，非零由 Build 入口 fail-closed）。
    /// </summary>
    private static void BuildOutRail(
        double rotation, double treadWidth, double stairWidth1, double stairWidth2,
        int steps1, int steps2, int kind, int startSide, double size1, double size2,
        double len1, double len2, double d218, double d220, double d1b0, double d1b8, uint flags,
        Pt o1, Pt o2, int sectPos, double c1Start, double c1End, double c2Start, double c2End,
        out List<IReadOnlyList<(double X, double Y)>> polys,
        out List<IReadOnlyList<(double X, double Y)>> segs)
    {
        polys = new List<IReadOnlyList<(double X, double Y)>>();
        segs = new List<IReadOnlyList<(double X, double Y)>>();
        if ((flags & 0x2000u) == 0) return;

        bool isAscent = (flags & 2u) != 0;
        bool connectRail = (flags & 0x20000u) != 0;
        double halfBeam = d1b0 * 0.5;
        double offset = halfBeam;
        if (startSide != 0) offset = -offset;
        double d22a = d220;
        double d14 = d218;
        if (connectRail) { d22a -= halfBeam; d14 -= halfBeam; }
        double dVar2 = isAscent ? 0.0 : treadWidth * 0.5;
        double rot2 = rotation + Pi;

        // 首跑 out rail（param_8）
        double v22 = d22a;
        if (kind == 2 && -d1b0 <= d1b8)
        {
            double run1 = size1 + len1;
            double run2 = size2 + len2;
            if (v22 <= d1b0)
            {
                if (d1b0 < run2 - run1 || run2 - run1 < 0.0)
                {
                    if (0.0 < run1 - run2) v22 -= d1b0;
                }
                else
                {
                    v22 = ((v22 - d1b0) + run2) - run1;
                }
            }
            else v22 = 0.0;
        }
        Pt s1 = Polar(startSide == 0 ? o1 : Polar(o1, rotation, stairWidth1), rotation, offset);
        Pt e1 = Polar(s1, rotation + HalfPi, len1);
        var path1 = new List<Pt>();
        Pt a1 = Polar(s1, rotation - HalfPi, v22);
        if (v22 > dVar2 + Eps)
        {
            path1.Add(a1);
            path1.Add(Polar(a1, rotation + HalfPi, v22 - dVar2));
        }
        else path1.Add(a1);
        if (d14 > dVar2 + Eps)
        {
            Pt b1 = Polar(e1, rotation + HalfPi, dVar2);
            path1.Add(b1);
            path1.Add(Polar(b1, rotation + HalfPi, d14 - dVar2));
        }
        else path1.Add(Polar(e1, rotation + HalfPi, d14));

        // 次跑 out rail（param_9）
        double v22b = d22a;
        Pt s2 = Polar(startSide == 0 ? o2 : Polar(o2, rot2, stairWidth2), rot2, offset);
        Pt e2 = Polar(s2, rot2 + HalfPi, len2);
        var path2 = new List<Pt>();
        Pt c1 = Polar(s2, rot2 - HalfPi, d14);
        if (d14 > dVar2 + Eps)
        {
            path2.Add(c1);
            path2.Add(Polar(c1, rot2 + HalfPi, d14 - dVar2));
        }
        else path2.Add(c1);
        if (v22b > dVar2 + Eps)
        {
            Pt d1 = Polar(e2, rot2 + HalfPi, dVar2);
            path2.Add(d1);
            path2.Add(Polar(d1, rot2 + HalfPi, v22b - dVar2));
        }
        else path2.Add(Polar(e2, rot2 + HalfPi, v22b));

        const double halfW = 30.0;
        EmitRail(CompressPath(path1), kind == 0 && sectPos == 0, o1, rotation, stairWidth1, len1,
            c1Start, c1End, halfW, polys, segs);
        if (kind != 0 || sectPos > 0)
        {
            EmitRail(CompressPath(path2), kind == 0 && sectPos == 1, o2, rotation + Pi, stairWidth2,
                len2, c2Start, c2End, halfW, polys, segs);
        }
    }

    /// <summary>
    /// TDbRectStair::GetEvaRadius @0x1c41aa00（单 evaRadius=flags bit16、双=flags bit22，可同时）。
    /// 两条 2 节点折线（首节点 bulge=tan(π/8)=90° 弧）+ 一条连接线（p170→p188）。
    /// GetMidLeft2d=原点 +0x178，GetUpRight2d=原点沿 rotation 偏移 totalWidth，GetSlabSize1/2 同 size1/size2。
    /// 线型 DASH / 图层 LAY_STAIR / 颜色 GetEvaRadiusColor 不在此重建。
    /// </summary>
    private static void BuildEvaRadius(
        bool single, double rotation, double treadWidth, double stairWidth1, double stairWidth2,
        double mStairWidth, int steps1, int steps2, double size1, double size2, double totalWidth,
        Pt origin,
        out List<IReadOnlyList<(double X, double Y)>> polys,
        out List<IReadOnlyList<(double X, double Y)>> segs)
    {
        polys = new List<IReadOnlyList<(double X, double Y)>>();
        segs = new List<IReadOnlyList<(double X, double Y)>>();
        Pt midLeft = Polar(origin, rotation, stairWidth1);
        Pt upRight = Polar(Polar(origin, rotation, totalWidth), rotation, -stairWidth2);
        double run;
        if (single)
        {
            double run1 = size1 + (steps1 - 1) * treadWidth;
            double run2 = size2 + (steps2 - 1) * treadWidth;
            run = run1 <= Eps + run2 ? run2 : run1;
        }
        else
        {
            run = mStairWidth;
        }
        midLeft = Polar(midLeft, rotation - HalfPi, run);
        upRight = Polar(upRight, rotation - HalfPi, run);

        double bulge = Math.Tan(Pi / 8.0); // 0x3fda827999fcef32 ≈ tan(π/8)
        Pt p140 = Polar(midLeft, rotation, -stairWidth1);
        Pt p170 = Polar(midLeft, single ? rotation - HalfPi : rotation + HalfPi, stairWidth1);
        Pt p158 = Polar(upRight, rotation, stairWidth1);
        Pt p188 = Polar(upRight, single ? rotation - HalfPi : rotation + HalfPi, stairWidth1);
        if (!FinitePt(p140) || !FinitePt(p170) || !FinitePt(p158) || !FinitePt(p188)) return;

        polys.Add(ArcPolyline(p140, p170, bulge));
        polys.Add(ArcPolyline(p158, p188, bulge));
        segs.Add(new List<(double X, double Y)> { (p170.X, p170.Y), (p188.X, p188.Y) });
    }

    private static List<(double X, double Y)> ArcPolyline(Pt from, Pt to, double bulge)
    {
        var verts = new List<TchOutlineVertex>
        {
            new(from.X, from.Y, bulge),
            new(to.X, to.Y, 0.0),
        };
        return TchPointScan.TessellateOutline(new TchOutline { Flags = 1, Vertices = verts }, 16);
    }

    /// <summary>
    /// TDbRectStair::GetDefaultArrow @0x1c419680 的 Poly2D 路径（flags bit10 = IsArrow）。
    /// kind=0 只出「上」（2 点），kind=2 只出「下」（4 点），kind=1 两个都出；
    /// 「下」在弧平台且 startSide≠0 时第 2 节点 bulge=-π，按弧细分。
    /// 箭头头部尺寸取 g_nArrowLen/g_nArrowWidth（LoadConfig 运行期配置，不在载荷内）与
    /// 文字「上/下」（TDbText，依赖文字样式/世界视口）不在此重建。
    /// </summary>
    private static List<IReadOnlyList<(double X, double Y)>> BuildArrows(
        double rotation, double treadWidth, double stairWidth1, double stairWidth2, double mStairWidth,
        int steps1, int steps2, int kind, int startSide, bool isArc, uint flags,
        double len1, double len2, double totalWidth, Pt o1, Pt o2)
    {
        var polys = new List<IReadOnlyList<(double X, double Y)>>();
        if ((flags & 0x400u) == 0) return polys;

        double rot1 = NormalizeRotation(rotation);
        double rot2 = NormalizeRotation(rotation + Pi);
        double mBase = mStairWidth < 10.0 && !isArc ? 1200.0 : mStairWidth;
        double d6 = isArc ? mBase : mBase * 0.5;

        // 子跑梯段宽一半处起算（GetElevation 与 TDbLineStair::GetStairWidth 同址 = 子跑梯段宽）
        Pt nodeA = Polar(Polar(o1, rotation, stairWidth1 * 0.5), rot1 - HalfPi, treadWidth * 0.5);
        Pt nodeB = Polar(Polar(o2, rot2, stairWidth2 * 0.5), rot2 + HalfPi, len2 + treadWidth * 0.5);
        Pt nodeC = Polar(nodeA, rotation + HalfPi, len1 * 0.5);
        Pt nodeD = Polar(nodeC, rotation + HalfPi, treadWidth);

        Pt n1110, n1128;
        if (steps1 < steps2)
        {
            n1128 = Polar(nodeB, rotation + HalfPi, len2 + treadWidth * 0.5 + d6);
            n1110 = Polar(n1128, startSide == 0 ? rotation + Pi : rotation, totalWidth - stairWidth2);
        }
        else
        {
            n1110 = Polar(nodeD, rotation + HalfPi, len1 * 0.5 - treadWidth * 0.5 + d6);
            n1128 = Polar(n1110, startSide != 0 ? rotation + Pi : rotation, totalWidth - stairWidth2);
        }
        if (!FinitePt(nodeA) || !FinitePt(nodeB) || !FinitePt(nodeC) || !FinitePt(nodeD)
            || !FinitePt(n1110) || !FinitePt(n1128)) return polys;

        if (kind != 2)
        {
            polys.Add(new List<(double X, double Y)> { (nodeA.X, nodeA.Y), (nodeC.X, nodeC.Y) });
        }
        if (kind != 0)
        {
            double bulge = isArc && startSide != 0 ? -Pi : 0.0;
            var verts = new List<TchOutlineVertex>
            {
                new(nodeB.X, nodeB.Y, 0.0),
                new(n1128.X, n1128.Y, bulge),
                new(n1110.X, n1110.Y, 0.0),
                new(nodeD.X, nodeD.Y, 0.0),
            };
            List<(double X, double Y)> pts;
            if (bulge == 0.0)
            {
                pts = new List<(double X, double Y)>(verts.Count);
                foreach (TchOutlineVertex v in verts) pts.Add((v.X, v.Y));
            }
            else
            {
                pts = TchPointScan.TessellateOutline(new TchOutline { Flags = 1, Vertices = verts }, 16);
            }
            if (pts.Count >= 2) polys.Add(pts);
        }
        return polys;
    }

    private static int GetSectStairPos(bool isAscent, int steps1, int steps2, double stepHeight, double cutElev)
    {
        double d4 = cutElev;
        double d5 = steps1 * stepHeight;
        if (isAscent)
        {
            double d1 = d4 - d5;
            double r = stepHeight;
            if (Math.Abs(d1) <= r * 0.3 && r * 0.3 != Math.Abs(d1))
            {
                if (d1 <= Eps) d4 = d5 - r * 0.5;
                else d4 = r * 0.5 + d5;
            }
        }
        if (d4 > 0 && d4 < d5 + Eps) return 0;
        double total = stepHeight * (steps1 + steps2);
        if (d5 < d4 && d4 < total) return 1;
        return -1;
    }

    private static bool CalSectBreakPositions(
        bool isAscent, int steps1, int steps2, double stepHeight, double treadWidth,
        double cutElevation, double breakAngle, double len1, double zChild, double lenChild,
        bool second, out double start, out double end)
    {
        start = 0.4; end = 0.6;
        double x = cutElevation;
        double d5 = steps1 * stepHeight;
        if (isAscent)
        {
            double d6 = x - d5;
            double r = stepHeight;
            if (Math.Abs(d6) <= r * 0.3 && r * 0.3 != Math.Abs(d6))
            {
                if (d6 <= Eps) x = d5 - r * 0.5;
                else x = r * 0.5 + d5;
            }
        }
        double dVar10 = isAscent ? len1 / steps1 : treadWidth;
        double center = (x / stepHeight) * dVar10;
        if (second) center -= len1;
        double cos = Math.Cos(breakAngle);
        if (Math.Abs(cos) <= 1e-9) return false;
        double tan = Math.Tan(breakAngle);
        double half = tan * zChild * 0.5;
        double lim = Math.Abs(half) + center + dVar10 / 3.0;
        if (lenChild <= lim || (center - Math.Abs(half) - dVar10 / 3.0) < Eps)
        {
            double v11 = lenChild - center;
            double h = v11 <= center ? v11 : center;
            h -= dVar10 * 0.5;
            if (tan <= Eps) h = -h;
            half = h;
        }
        double s = (center - half) / lenChild;
        double e = (half + center) / lenChild;
        if (s > 0 && s < 1) start = s;
        if (e > 0 && e < 1) end = e;
        return true;
    }

    private static void BuildHandrail(
        double ox, double oy, double oz, double rotation, double stepHeight, double treadWidth,
        double stairWidth1, double stairWidth2, int steps1, int steps2, int kind, int startSide,
        double size1, double size2, double len1, double len2, double totalWidth, double elevation,
        double cutElevation, double d218, double d220, double d1b0, uint flags,
        double c1Start, double c1End, double c2Start, double c2End,
        Pt o1, Pt o2, Pt midShift, Pt upShift,
        out List<IReadOnlyList<(double X, double Y)>> polys,
        out List<IReadOnlyList<(double X, double Y)>> segs)
    {
        polys = new List<IReadOnlyList<(double X, double Y)>>();
        segs = new List<IReadOnlyList<(double X, double Y)>>();
        bool isAscent = (flags & 2u) != 0;
        double down = rotation - HalfPi;
        double dVar19 = 0.0;
        double dVar2 = d1b0 * 0.5;
        dVar19 = dVar2 + dVar19;
        double dVar13 = d220;
        double dVar14 = d218;
        if ((flags & 0x20000u) != 0)
        {
            dVar13 -= dVar2;
            dVar14 -= dVar2;
        }
        double dVar15 = stepHeight * steps1;
        double dVar3 = 0.0;
        dVar2 = 0.0;
        if (!isAscent)
        {
            dVar15 -= stepHeight;
            dVar3 = stepHeight * 0.5;
            dVar2 = treadWidth * 0.5;
        }
        double dVar16 = len1 > 0 ? (dVar13 / len1) * dVar15 : 0;
        double dVar22;
        double z = oz;
        bool connectRail = (flags & 0x20000u) != 0;
        var path = new List<Pt>();
        var path1 = new List<Pt>();
        var path2 = new List<Pt>();
        dVar15 = len2;

        if (kind == 2)
        {
            if (Eps + size1 + len1 < size2 + len2)
            {
                var p = Polar(o2, down, len2);
                dVar15 = dVar19;
                if (startSide == 0) dVar15 = stairWidth1 - dVar19;
                p = Polar(p, rotation + Pi, dVar15);
                dVar15 = rotation;
                if (startSide == 0) dVar15 += Pi;
                p = Polar(p, dVar15, (totalWidth - (stairWidth2 + stairWidth1)) + dVar19 + dVar19);
                if (dVar13 <= d1b0)
                {
                    p = Polar(p, down, dVar13 - 0.5 * d1b0);
                }
                path.Add(p);
                if (!connectRail) path1.Add(p);
            }
        }
        else
        {
            if (kind != 0 && size2 + len2 < size1 + len1 - Eps)
            {
                var p = Polar(o2, down, dVar13 + len2);
                if (startSide == 0) p = Polar(p, rotation + Pi, stairWidth2 - dVar19);
                else p = Polar(p, rotation + Pi, dVar19);
                path.Add(p);
            }
            if (kind == 1)
            {
                if (Eps + size1 + len1 < size2 + len2)
                {
                    var p = Polar(o2, down, dVar13 + dVar15);
                    dVar15 = dVar19;
                    if (startSide == 0) dVar15 = stairWidth1 - dVar19;
                    p = Polar(p, rotation + Pi, dVar15);
                    path.Add(p);
                    dVar15 = rotation;
                    if (startSide == 0) dVar15 += Pi;
                    p = Polar(p, dVar15, (totalWidth - (stairWidth2 + stairWidth1)) + dVar19 + dVar19);
                    path.Add(p);
                    if (!connectRail) path1.Add(p);
                }
                else
                {
                    var p = Polar(o1, rotation, totalWidth - stairWidth2 + dVar19);
                    p = Polar(p, down, dVar13);
                    path.Add(p);
                }
            }
        }

        // lines 380-423
        {
            dVar15 = dVar19;
            if (startSide == 0) dVar15 = stairWidth1 - dVar19;
            var p = Polar(o1, rotation, dVar15);
            if (kind == 2)
            {
                if (dVar13 < d1b0) p = Polar(p, down, dVar13 - 0.5 * d1b0);
                path.Add(p);
                if (!connectRail) path1.Add(p);
            }
            else
            {
                p = Polar(p, down, dVar13);
                if (dVar13 <= dVar2 + Eps)
                {
                    path.Add(p);
                    if (!connectRail) path1.Add(p);
                }
                else
                {
                    path.Add(p);
                    if (!connectRail) path1.Add(p);
                    p = Polar(p, rotation + HalfPi, dVar13 - dVar2);
                    path.Add(p);
                    if (!connectRail) path1.Add(p);
                }
            }
        }

        // lines 424-457
        {
            dVar15 = dVar19;
            if (startSide == 0) dVar15 = stairWidth1 - dVar19;
            var p = Polar(o1, rotation, dVar15);
            if (dVar14 <= dVar2 + Eps)
            {
                p = Polar(p, rotation + HalfPi, dVar14 + len1);
                z = ((stepHeight * steps1 + oz) - dVar3) + dVar16;
            }
            else
            {
                p = Polar(p, rotation + HalfPi, dVar2 + len1);
                path.Add(p);
                if (!connectRail) path1.Add(p);
                p = Polar(p, rotation + HalfPi, dVar14 - dVar2);
                z = (stepHeight * steps1 + oz) - dVar3 + dVar16;
            }
            dVar22 = dVar16;
            path.Add(p);
            if (!connectRail) path1.Add(p);
        }

        // lines 458-500 slab-difference shape nodes
        if (size1 - Eps <= size2)
        {
            if (size1 < size2 - Eps)
            {
                double ang = startSide != 0 ? rotation + Pi : rotation;
                var last = path[^1];
                var p = Polar(last, ang, (totalWidth - (stairWidth2 + stairWidth1)) + dVar19 + dVar19);
                path.Add(p);
                if (!connectRail) path2.Add(p);
            }
        }
        else
        {
            var last = path[^1];
            var p = Polar(last, rotation + HalfPi, size1 - size2);
            path.Add(p);
            if (!connectRail) path1.Add(p);
        }

        // lines 501-570
        {
            dVar15 = dVar19;
            if (startSide == 0) dVar15 = stairWidth2 - dVar19;
            var p = Polar(o2, rotation + Pi, dVar15);
            if (dVar14 <= dVar2 + Eps)
            {
                p = Polar(p, rotation + HalfPi, dVar14);
            }
            else
            {
                p = Polar(p, rotation + HalfPi, dVar2);
                path.Add(p);
                if (!connectRail) path2.Add(p);
                p = Polar(p, rotation + HalfPi, dVar14 - dVar2);
            }
            path.Add(p);
            if (!connectRail) path2.Add(p);
            dVar22 = dVar19;
            if (startSide == 0) dVar22 = stairWidth2 - dVar19;
            p = Polar(o2, rotation + Pi, dVar22);
            dVar22 = dVar13;
            if ((flags & 0x20000u) == 0 && kind == 2) dVar22 = dVar13 - d1b0 * 0.5;
            if (dVar22 <= dVar2 + Eps)
            {
                p = Polar(p, down, dVar22 + len2);
            }
            else
            {
                p = Polar(p, down, dVar2 + len2);
                path.Add(p);
                if (!connectRail) path2.Add(p);
                p = Polar(p, down, dVar22 - dVar2);
            }
            path.Add(p);
            if (!connectRail) path2.Add(p);
        }

        if (kind == 2)
        {
            double ang = startSide == 0 ? rotation + Pi : rotation;
            var last = path[^1];
            var p = Polar(last, ang, (totalWidth - stairWidth2) + dVar19);
            path.Add(p);
            if (!connectRail) path2.Add(p);
        }

        int sectPos = kind == 2 ? -1 : GetSectStairPos(isAscent, steps1, steps2, stepHeight, cutElevation);
        double halfW = 30.0; // TDbHandRail ctor +0x200 默认 60mm（SetStyle 不覆盖）
        if (connectRail)
        {
            EmitRail(CompressPath(path), kind == 0 && (sectPos == 0 || sectPos == 1),
                kind == 0 ? (sectPos == 0 ? o1 : o2) : o1,
                kind == 0 ? (sectPos == 0 ? rotation : rotation + Pi) : rotation,
                kind == 0 ? (sectPos == 0 ? stairWidth1 : stairWidth2) : stairWidth1,
                kind == 0 ? (sectPos == 0 ? len1 : len2) : len1,
                sectPos == 0 ? c1Start : c2Start, sectPos == 0 ? c1End : c2End,
                halfW, polys, segs);
        }
        else
        {
            var base1 = CompressPath(path1);
            EmitClipRail(base1, kind == 0 && sectPos == 0, o1, rotation, stairWidth1, len1,
                c1Start, c1End, halfW, polys, segs);
            if (kind != 0 || sectPos > 0)
            {
                var base2 = CompressPath(path2);
                EmitClipRail(base2, kind == 0 && sectPos == 1, o2, rotation + Pi, stairWidth2, len2,
                    c2Start, c2End, halfW, polys, segs);
            }
        }
    }

    private static void EmitClipRail(
        List<Pt> baseline, bool clip, Pt co, double crot, double cwidth, double clen,
        double cstart, double cend, double halfW,
        List<IReadOnlyList<(double X, double Y)>> polys,
        List<IReadOnlyList<(double X, double Y)>> segs)
    {
        EmitRail(baseline, clip, co, crot, cwidth, clen, cstart, cend, halfW, polys, segs);
    }

    private static void EmitRail(
        List<Pt> baseline, bool clip, Pt co, double crot, double cwidth, double clen,
        double cstart, double cend, double halfW,
        List<IReadOnlyList<(double X, double Y)>> polys,
        List<IReadOnlyList<(double X, double Y)>> segs)
    {
        if (baseline.Count < 2) return;
        var off1 = OffsetPolyline(baseline, -halfW);
        var off2 = OffsetPolyline(baseline, +halfW);
        if (off1.Count < 2 || off2.Count < 2) return;
        if (clip)
        {
            var side1 = Polar(co, crot, cwidth);
            var A = Polar(co, crot + HalfPi, clen * cstart);
            var B = Polar(side1, crot + HalfPi, clen * cend);
            off1 = ClipPolylineAtLine(off1, A, B);
            off2 = ClipPolylineAtLine(off2, A, B);
            if (off1.Count >= 2 && off2.Count >= 2)
            {
                polys.Add(ToPoints(off1));
                polys.Add(ToPoints(off2));
                segs.Add(new[] { (off1[0].X, off1[0].Y), (off2[0].X, off2[0].Y) });
            }
        }
        else
        {
            polys.Add(ToPoints(off1));
            polys.Add(ToPoints(off2));
            segs.Add(new[] { (off1[^1].X, off1[^1].Y), (off2[^1].X, off2[^1].Y) });
            segs.Add(new[] { (off1[0].X, off1[0].Y), (off2[0].X, off2[0].Y) });
        }
    }

    private static List<(double X, double Y)> ToPoints(List<Pt> pts)
    {
        var res = new List<(double X, double Y)>(pts.Count);
        foreach (Pt p in pts) res.Add((p.X, p.Y));
        return res;
    }

    private static List<Pt> CompressPath(List<Pt> pts)
    {
        var res = new List<Pt>();
        foreach (Pt p in pts)
        {
            if (!FinitePt(p)) continue;
            if (res.Count > 0 && Dist2(res[^1], p) <= 1e-18) continue;
            res.Add(p);
        }
        if (res.Count > 1 && Dist2(res[0], res[^1]) <= 1e-18) res.RemoveAt(res.Count - 1);
        return res;
    }

    private static double Dist2(Pt a, Pt b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    private static List<Pt> OffsetPolyline(List<Pt> pts, double dist)
    {
        var res = new List<Pt>();
        int n = pts.Count;
        if (n < 2) return res;
        var normals = new Pt[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            double dx = pts[i + 1].X - pts[i].X, dy = pts[i + 1].Y - pts[i].Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (!(len > 1e-12)) { normals[i] = new Pt(0, 0); continue; }
            normals[i] = new Pt(-dy / len * dist, dx / len * dist);
        }
        for (int i = 0; i < n; i++)
        {
            Pt p;
            if (i == 0)
            {
                p = new Pt(pts[0].X + normals[0].X, pts[0].Y + normals[0].Y);
            }
            else if (i == n - 1)
            {
                p = new Pt(pts[n - 1].X + normals[n - 2].X, pts[n - 1].Y + normals[n - 2].Y);
            }
            else
            {
                var a0 = new Pt(pts[i - 1].X + normals[i - 1].X, pts[i - 1].Y + normals[i - 1].Y);
                var a1 = new Pt(pts[i].X + normals[i - 1].X, pts[i].Y + normals[i - 1].Y);
                var b0 = new Pt(pts[i].X + normals[i].X, pts[i].Y + normals[i].Y);
                var b1 = new Pt(pts[i + 1].X + normals[i].X, pts[i + 1].Y + normals[i].Y);
                Pt? ip = LineIntersect(a0, a1, b0, b1);
                p = ip ?? new Pt((a1.X + b0.X) * 0.5, (a1.Y + b0.Y) * 0.5);
            }
            if (!FinitePt(p)) return new List<Pt>();
            if (res.Count == 0 || Dist2(res[^1], p) > 1e-18) res.Add(p);
        }
        return res;
    }

    private static Pt? LineIntersect(Pt a, Pt b, Pt c, Pt d)
    {
        double den = (b.X - a.X) * (d.Y - c.Y) - (b.Y - a.Y) * (d.X - c.X);
        if (Math.Abs(den) < 1e-15) return null;
        double t = ((c.X - a.X) * (d.Y - c.Y) - (c.Y - a.Y) * (d.X - c.X)) / den;
        Pt p = new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        return FinitePt(p) ? p : null;
    }

    private static List<Pt> ClipPolylineAtLine(List<Pt> pts, Pt lineA, Pt lineB)
    {
        var res = new List<Pt>();
        if (pts.Count < 2) return res;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            Pt? ip = LineIntersect(pts[i], pts[i + 1], lineA, lineB);
            if (ip is Pt hit && OnSegmentSegment(pts[i], pts[i + 1], lineA, lineB, out _))
            {
                res.Add(pts[i]);
                res.Add(hit);
                return res;
            }
        }
        return new List<Pt>(pts);
    }

    private static bool OnSegmentSegment(Pt a, Pt b, Pt c, Pt d, out Pt hit)
    {
        hit = a;
        double den = (b.X - a.X) * (d.Y - c.Y) - (b.Y - a.Y) * (d.X - c.X);
        if (Math.Abs(den) < 1e-15) return false;
        double t = ((c.X - a.X) * (d.Y - c.Y) - (c.Y - a.Y) * (d.X - c.X)) / den;
        double u = ((c.X - a.X) * (b.Y - a.Y) - (c.Y - a.Y) * (b.X - a.X)) / den;
        if (t < -1e-9 || t > 1 + 1e-9 || u < -1e-9 || u > 1 + 1e-9) return false;
        hit = new Pt(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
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

    private static double SignedAreaPts(List<(double X, double Y)> poly)
    {
        double sum = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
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
