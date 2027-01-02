// TCH_LINESTAIR（TDbLineStair，父类 TDbStair）结构化解码 + TDbStair::ExplodeOrDraw2d 2D 几何重建。
// RE 依据：docs/superpowers/specs/2026-12-29-tch-linestair-design.md §2
//   - TDbStair::dwgInFields @0x1c43e260：TDbCurveEntity base；own<=4；
//     own<4 直读 steps(BitShort)+0x158 double+b170+0x160/+0x168 双精度+u190(BitLong)+0x198/+0x1a0/+0x1a8 双精度+2 硬指针忽略；
//     own==4 加密流：own18 u8 + TDReadItem(steps/双精度/b170/双精度…/2 硬指针忽略)。
//   - TDbLineStair::dwgInFields @0x1c43e0e0：subOwn<=3；subOwn<3 直读 StepWidth(+0x1c0)、StairWidth(+0x1c8)、
//     Origin Point3d(+0x1d0)、Rotation(+0x1e8)，subOwn>1 读 +0x1f0；subOwn==3 加密流 own18 + TDReadItem。
//   - TDbLineStair::GetSideCurve2d @0x1c43a7d0：side0=Origin→Origin+perp*len；side1=Origin+dir*StairWidth→...+perp*len；
//     len=StepWidth*(IsAscent?steps:steps-1)；side0/side1 沿 Rotation+90°。
//   - TDbStair::ExplodeOrDraw2d @0x1c434e20：2DFlag=b170&0xf（1 直出；2/4 走 GetSectionPoly+PolyClip 内侧+边界段+5 剖切线；
//     3 走 GetSectionPoly+PolyClip 外侧段+7 折断线）；踏步线 k=0..(ascent?steps:steps-1) 于 side0/side1 等分连线上；
//     GetSideBeam=Get3DFlag&{2,4}：置位侧曲线经 TGGeDirectionCurve::Offset @0x1c48cdc0 沿 angle(p1→p2)−π/2 平移
//     （side0 +d1a0、side1 −d1a0，直线分支），追加 原始端点→偏移端点 两条连线与偏移侧曲线，踏步线改在偏移侧曲线间等分；
//     ShowArrow=u190 bit10。
//   - 容器：legacy ver<=8（ver8 内联扩展：GUID 尾串 + tbf 计数 +5/+3 偏移；legacy tbf 非零指针计数只消费不读句柄）、
//     ver9 mode0x10 文本流（无 GUID1、明文 GUID 末尾、钥匙固定 Y=0x41/xor=0x05 不修剪）、V8/V10 加密流 ver10/11。
//   - 本切片覆盖标本实际分支：2DFlag 1/2/3/4、非上升（u190 bit1=0）、2DFlag 2/3/4 裁剪；侧梁（3DFlag bit1/bit2）按
//     TDbStair::ExplodeOrDraw2d 341–521 行直线分支重建（无标本，合成+RE 覆盖）；箭头/XData T20d1/关联栏杆裁剪与
//     TDbCurveStair 弧侧梁交点裁剪（iVar28!=0）不重建（fail-closed 或披露）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchLineStairGeom(
    int Version,
    int StairOwn,
    int LineOwn,
    int StepNum,
    double StepHeight,
    int Flags170,
    double BreakStart,
    double BreakEnd,
    uint Flags190,
    double D198,
    double D1A0,
    double D1A8,
    double StepWidth,
    double StairWidth,
    double OriginX,
    double OriginY,
    double OriginZ,
    double Rotation,
    double D1F0,
    int TwoDFlag,
    bool IsAscent,
    bool HasSlant,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> Segments);

public static class TchLineStairDecoder
{
    private const double IntTolerance = 1e-6;
    private const double Pi = Math.PI;
    private const double HalfPi = Math.PI / 2.0;
    private const double BreakOffsetDist = 50.0;
    private const double BreakHalfLen = 135.0;
    private const double BreakPlusAngle = 2.007128639793479;   // +115°
    private const double BreakMinusAngle = 1.3089969389957472; // -75°
    private const double BreakLineAngle = 1.3089969389957472;  // angleAB + 75°
    // 踏步数上限：与本切片其它几何上限（MaxPolyCount / MaxHoleCount = 1024）对齐。
    // 原 0xFFFF 会让单个对象产出 65537 条 curve，2DFlag 2/4 下再被 ClipClassify 放大到
    // ≈59 万段 / 59 万个 RenderItem；真实楼梯 6～20 步，1024 远高于观测值。
    private const int MaxStepNum = 1024;

    public static TchLineStairGeom? Decode(
        byte[]? main, byte[]? textStream, TchGlobalConfig? config = null)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver <= 8) return DecodeLegacy(ver, r, textStream, config);
            if (ver == 9) return DecodeVer9(r, textStream, config);
            if (ver != 10 && ver != 11) return null;
            return DecodeStream(r, textStream, config);
        }
        catch
        {
            return null;
        }
    }

    // —— legacy 容器 ——

    private static TchLineStairGeom? DecodeLegacy(
        int ver, TchBitReader r, byte[]? textStream, TchGlobalConfig? config)
    {
        if (ver > 1)
        {
            double? d8 = TchPayloadCodec.ReadBitDouble(r);
            if (d8 is null || !double.IsFinite(d8.Value)) return null;
        }
        if (ver > 2)
        {
            double? d10 = TchPayloadCodec.ReadBitDouble(r);
            if (d10 is null || !double.IsFinite(d10.Value)) return null;
        }
        if (ver > 3)
        {
            if (r.ReadBits(8) is not ulong tbf) return null;
            // 指针计数：引用的 handle 流不参与 2D 几何，非零计数放行（真实标本 ver5 计 1/2，
            // ver8 原始计数带 +5/+3 偏移，0 指针存 5/3）。
            if ((tbf & 1) != 0 && r.ReadBits(8) is null) return null;
            if ((tbf & 2) != 0 && r.ReadBits(8) is null) return null;
        }
        bool hasText = textStream is { Length: > 0 };
        TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;
        if (ver > 7)
        {
            string? guid = TchPayloadCodec.ReadInlineAnsi(r);
            if (guid is null || !guid.StartsWith("{", StringComparison.Ordinal)) return null;
        }

        if (r.ReadBits(8) is not ulong stairOwnRaw || stairOwnRaw > 4) return null;
        int stairOwn = (int)stairOwnRaw;
        if (stairOwn == 4) return null; // legacy 容器 own==4 无标本，fail-closed
        if (r.ReadBitShort() is not long stepRaw || stepRaw < 2 || stepRaw > MaxStepNum) return null;
        int stepNum = (int)stepRaw;
        double stepHeight = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        if (!double.IsFinite(stepHeight)) return null;
        if (r.ReadBits(8) is not ulong flags170Raw) return null;
        int flags170 = (int)flags170Raw;
        // 侧梁偏移量 +0x1a0 仅在 stairOwn>2 时随载荷读入；stairOwn<=2 时原生取构造默认值（未取证），fail-closed。
        if (((flags170 >> 4) & 6) != 0 && stairOwn <= 2) return null;
        double breakStart = 0.4, breakEnd = 0.6;
        if (stairOwn > 1)
        {
            breakStart = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            breakEnd = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            if (!double.IsFinite(breakStart) || !double.IsFinite(breakEnd)) return null;
        }
        uint flags190 = 0;
        double d198 = 0, d1a0 = 0, d1a8 = 0;
        if (stairOwn > 2)
        {
            if (r.ReadBitLong() is not long flags190Raw) return null;
            flags190 = unchecked((uint)flags190Raw);
            d198 = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            d1a0 = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            d1a8 = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            if (!double.IsFinite(d198) || !double.IsFinite(d1a0) || !double.IsFinite(d1a8)) return null;
        }

        if (r.ReadBits(8) is not ulong subOwnRaw || subOwnRaw > 3) return null;
        int subOwn = (int)subOwnRaw;
        if (subOwn == 3) return null; // legacy 容器 subOwn==3 无标本，fail-closed
        double stepWidth = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        double stairWidth = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        double px = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        double py = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        double pz = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        double rotation = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        double d1f0 = 0;
        if (subOwn > 1) d1f0 = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        if (!double.IsFinite(stepWidth) || !double.IsFinite(stairWidth)
            || !double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(pz)
            || !double.IsFinite(rotation) || !double.IsFinite(d1f0)) return null;
        return Build(ver, stairOwn, subOwn, stepNum, stepHeight, flags170, breakStart, breakEnd,
            flags190, d198, d1a0, d1a8, stepWidth, stairWidth, px, py, pz, rotation, d1f0, config);
    }

    // —— ver=9：mode=0x10 文本流（无 GUID1，明文 GUID 在末尾；钥匙固定 Y=0x41/xor=0x05 且不修剪） ——

    private static TchLineStairGeom? DecodeVer9(
        TchBitReader r, byte[]? textStream, TchGlobalConfig? config)
    {
        if (textStream is not { Length: > 0 }) return null;
        if (r.ReadBits(8) is not 0x10UL) return null; // mode
        var tr = new TchBitReader(textStream);
        string? ReadRaw() => TchPayloadCodec.ReadUtf16String(tr);
        double? NextEnc() => DecMode10(ReadRaw());

        double? d8 = NextEnc();
        double? d10 = NextEnc();
        double? tbfD = NextEnc();
        if (d8 is null || d10 is null || tbfD is null) return null;
        if (!double.IsFinite(d8.Value) || !double.IsFinite(d10.Value)) return null;
        if (!TryInt(tbfD.Value, 0, 3, out int tbf)) return null;
        for (int bit = 0; bit < 2; bit++)
        {
            if ((tbf & (1 << bit)) == 0) continue;
            double? countD = NextEnc();
            if (countD is null) return null;
            int delta = bit == 0 ? 5 : 3;
            if (!TryInt(countD.Value, delta, 0xFF, out _)) return null;
        }
        if (!TchPayloadCodec.ReadEntityFields(r, ReadRaw)) return null;
        if (!TchPayloadCodec.SkipXDataMap(r, ReadRaw)) return null;
        string? guid = ReadRaw();
        if (guid is null || !guid.StartsWith("{", StringComparison.Ordinal)) return null;

        if (r.ReadBits(8) is not 4UL) return null;  // TDbStair own==4
        if (r.ReadBits(8) is not 0x10UL) return null; // own18 mode
        double? stepsD = NextEnc();
        double? stepHeightD = NextEnc();
        double? flags170D = NextEnc();
        double? breakStartD = NextEnc();
        double? breakEndD = NextEnc();
        double? flags190D = NextEnc();
        double? d198D = NextEnc();
        double? d1a0D = NextEnc();
        double? d1a8D = NextEnc();
        if (stepsD is null || stepHeightD is null || flags170D is null || breakStartD is null
            || breakEndD is null || flags190D is null || d198D is null || d1a0D is null || d1a8D is null)
            return null;
        if (!TryInt(stepsD.Value, 2, MaxStepNum, out int stepNum)) return null;
        if (!TryInt(flags170D.Value, 0, 0xFF, out int flags170)) return null;
        if (!TryInt(flags190D.Value, 0, int.MaxValue, out int flags190Int)) return null;
        if (!double.IsFinite(stepHeightD.Value) || !double.IsFinite(breakStartD.Value)
            || !double.IsFinite(breakEndD.Value) || !double.IsFinite(d198D.Value)
            || !double.IsFinite(d1a0D.Value) || !double.IsFinite(d1a8D.Value)) return null;
        uint flags190 = (uint)flags190Int;

        if (r.ReadBits(8) is not 3UL) return null;  // TDbLineStair subOwn==3
        if (r.ReadBits(8) is not 0x10UL) return null; // sub18 mode
        double? stepWidthD = NextEnc();
        double? stairWidthD = NextEnc();
        var origin = TchPayloadCodec.ReadBitDoublePoint3d(r);
        double? rotD = NextEnc();
        double? d1f0D = NextEnc();
        if (stepWidthD is null || stairWidthD is null || origin is null || rotD is null || d1f0D is null)
            return null;
        if (!double.IsFinite(stepWidthD.Value) || !double.IsFinite(stairWidthD.Value)
            || !double.IsFinite(rotD.Value) || !double.IsFinite(d1f0D.Value)) return null;
        var (ox, oy, oz) = origin.Value;
        if (!double.IsFinite(ox) || !double.IsFinite(oy) || !double.IsFinite(oz)) return null;
        return Build(9, 4, 3, stepNum, stepHeightD.Value, flags170,
            breakStartD.Value, breakEndD.Value, flags190, d198D.Value, d1a0D.Value, d1a8D.Value,
            stepWidthD.Value, stairWidthD.Value, ox, oy, oz, rotD.Value, d1f0D.Value, config);
    }

    private static double? DecMode10(string? s)
    {
        if (s is null || s.Length < 2) return null;
        var chars = new char[s.Length / 2];
        for (int i = 0; i < chars.Length; i++)
        {
            int v = ((s[i * 2] - 0x41) * 26 + (s[i * 2 + 1] - 0x41)) ^ 0x05;
            chars[i] = (char)(v & 0xffff);
        }
        string t = new string(chars);
        return double.TryParse(t, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : null;
    }

    // —— V8/V10 加密流 ——

    private static TchLineStairGeom? DecodeStream(TchBitReader r, byte[]? textStream, TchGlobalConfig? config)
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
        if (!TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        string? s120 = TchPayloadCodec.ReadUtf16String(tr);
        if (s120 is null) return null;
        double? b120 = TchEncDim2Decoder.Dec(s120, Y, xor, v10);
        if (b120 is null || !double.IsFinite(b120.Value) || b120.Value < 0 || b120.Value > 255) return null;

        if (r.ReadBits(8) is not ulong stairOwnRaw || stairOwnRaw != 4) return null;
        int stairOwn = 4;
        if (r.ReadBits(8) is not ulong own18Raw || (own18Raw != 0x11 && own18Raw != 0x12)) return null;
        int own18 = (int)own18Raw;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10b = own18 == 0x12;
        double? NextO() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);

        double? stepsD = NextO();
        double? stepHeightD = NextO();
        double? flags170D = NextO();
        double? breakStartD = NextO();
        double? breakEndD = NextO();
        double? flags190D = NextO();
        double? d198D = NextO();
        double? d1a0D = NextO();
        double? d1a8D = NextO();
        if (stepsD is null || stepHeightD is null || flags170D is null || breakStartD is null
            || breakEndD is null || flags190D is null || d198D is null || d1a0D is null || d1a8D is null)
            return null;
        if (!TryInt(stepsD.Value, 2, MaxStepNum, out int stepNum)) return null;
        if (!TryInt(flags170D.Value, 0, 0xFF, out int flags170)) return null;
        if (!TryInt(flags190D.Value, 0, int.MaxValue, out int flags190Int)) return null;
        if (!double.IsFinite(stepHeightD.Value) || !double.IsFinite(breakStartD.Value)
            || !double.IsFinite(breakEndD.Value) || !double.IsFinite(d198D.Value)
            || !double.IsFinite(d1a0D.Value) || !double.IsFinite(d1a8D.Value)) return null;
        uint flags190 = (uint)flags190Int;

        if (r.ReadBits(8) is not ulong subOwnRaw || subOwnRaw != 3) return null;
        int subOwn = 3;
        if (r.ReadBits(8) is not ulong sub18Raw || (sub18Raw != 0x11 && sub18Raw != 0x12)) return null;
        int sub18 = (int)sub18Raw;
        (int X3, int Y3) = TchEncDim2Decoder.Keys(sub18, layout);
        int xor3 = (X3 >> 8) & 0xff;
        bool v10c = sub18 == 0x12;
        double? NextS() => TchSymbWithTextCodec.DecNext(tr, Y3, xor3, v10c);
        double? stepWidthD = NextS();
        double? stairWidthD = NextS();
        var pFlow = TchPayloadCodec.ReadBitDoublePoint3d(r);
        double? rotD = NextS();
        double? d1f0D = NextS();
        if (stepWidthD is null || stairWidthD is null || pFlow is null || rotD is null || d1f0D is null)
            return null;
        if (!double.IsFinite(stepWidthD.Value) || !double.IsFinite(stairWidthD.Value)
            || !double.IsFinite(rotD.Value) || !double.IsFinite(d1f0D.Value)) return null;
        // 主流点序 (a,b,c) → 世界 (X=c, Y=a, Z=b)，与 TCH_SPACE/TCH_CURTAIN_WALL 一致。
        double px = pFlow.Value.Z, py = pFlow.Value.X, pz = pFlow.Value.Y;
        if (!double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(pz)) return null;
        return Build(10, stairOwn, subOwn, stepNum, stepHeightD.Value, flags170,
            breakStartD.Value, breakEndD.Value, flags190, d198D.Value, d1a0D.Value, d1a8D.Value,
            stepWidthD.Value, stairWidthD.Value, px, py, pz, rotD.Value, d1f0D.Value, config);
    }

    // —— 2D 几何重建（TDbStair::ExplodeOrDraw2d 标本分支） ——

    internal static TchLineStairGeom? Build(
        int ver, int stairOwn, int subOwn, int stepNum, double stepHeight,
        int flags170, double breakStart, double breakEnd, uint flags190,
        double d198, double d1a0, double d1a8,
        double stepWidth, double stairWidth, double ox, double oy, double oz, double rotation,
        double d1f0, TchGlobalConfig? config)
    {
        if (!double.IsFinite(ox) || !double.IsFinite(oy) || !double.IsFinite(oz)) return null;
        if (!double.IsFinite(rotation) || !double.IsFinite(stepWidth) || !(stepWidth > 0)) return null;
        if (!double.IsFinite(stairWidth) || !(stairWidth > 0)) return null;
        int twoDFlag = flags170 & 0xF;
        int threeDFlag = flags170 >> 4;
        if (twoDFlag is < 1 or > 4) return null; // 0/5..15 分支无标本，fail-closed
        bool sideBeam0 = (threeDFlag & 2) != 0; // GetSideBeam(0) = Get3DFlag & 2
        bool sideBeam1 = (threeDFlag & 4) != 0; // GetSideBeam(1) = Get3DFlag & 4（TDbStair::GetSideBeam @0x1c43a550）
        if (!double.IsFinite(d198) || !double.IsFinite(d1a0) || !double.IsFinite(d1a8)) return null;
        if ((flags190 & 0x400) != 0) return null;       // ShowArrow 箭头块无标本，fail-closed
        // 仅允许标本观测位与可忽略位：bit0/1/2 + 隐藏侧边 bit11/12（bit10 箭头已单独拒绝）。
        const uint allowedFlags190 = 0x1u | 0x2u | 0x4u | 0x800u | 0x1000u;
        if ((flags190 & ~allowedFlags190) != 0) return null;

        bool isAscent = ((flags190 >> 1) & 1) != 0;
        bool hasSlant = ((flags190 >> 2) & 1) != 0;
        bool hideSide0 = (flags190 & 0x800) != 0;
        bool hideSide1 = (flags190 & 0x1000) != 0;
        double length = stepWidth * (isAscent ? stepNum : stepNum - 1);
        if (!double.IsFinite(length) || !(length > 0)) return null;
        var s0 = new Pt(ox, oy);
        var s1 = Polar(s0, rotation, stairWidth);
        var e0 = Polar(s0, rotation + HalfPi, length);
        var e1 = Polar(s1, rotation + HalfPi, length);

        // TDbStair::ExplodeOrDraw2d 341–521（TDbLineStair 直线侧曲线，iVar28=0 不走交点裁剪）：
        // side0 沿 angle(p1→p2)−π/2 平移 +d1a0，side1 平移 −d1a0；先追加 原 P1→偏移 P1、原 P2→偏移 P2
        // 两条连线，再追加偏移侧曲线；踏步线改在偏移后的侧曲线之间等分。
        Pt so0 = s0, eo0 = e0, so1 = s1, eo1 = e1;
        if (sideBeam0) (so0, eo0) = OffsetStraight(s0, e0, d1a0);
        if (sideBeam1) (so1, eo1) = OffsetStraight(s1, e1, -d1a0);
        if (!Finite(so0) || !Finite(eo0) || !Finite(so1) || !Finite(eo1)) return null;

        var curves = new List<Seg>();
        if (!hideSide0) curves.Add(new Seg(s0, e0));
        if (!hideSide1) curves.Add(new Seg(s1, e1));
        if (sideBeam0)
        {
            curves.Add(new Seg(s0, so0));
            curves.Add(new Seg(e0, eo0));
            curves.Add(new Seg(so0, eo0));
        }
        if (sideBeam1)
        {
            curves.Add(new Seg(s1, so1));
            curves.Add(new Seg(e1, eo1));
            curves.Add(new Seg(so1, eo1));
        }

        Pt eff0 = sideBeam0 ? so0 : s0;
        Pt eff1 = sideBeam1 ? so1 : s1;
        int intervals = isAscent ? stepNum : stepNum - 1;
        if (intervals < 1) return null;
        bool includeAllSteps = !isAscent || hasSlant;
        for (int k = 0; k <= intervals; k++)
        {
            if (!(includeAllSteps || k < 1 || stepNum <= k)) continue;
            double t = k * stepWidth;
            var p0 = Polar(eff0, rotation + HalfPi, t);
            var p1 = Polar(eff1, rotation + HalfPi, t);
            curves.Add(new Seg(p0, p1));
        }

        List<IReadOnlyList<(double X, double Y)>> segments;
        if (twoDFlag == 1)
        {
            segments = ToExport(curves);
        }
        else
        {
            if (twoDFlag == 3 && config is { SingleSectionControl: true }) return null; // 单剖切控制无标本，fail-closed
            SectionResult? sec = BuildSection(s0, e0, s1, e1, rotation, stepWidth, length,
                breakStart, breakEnd);
            // 2DFlag 2/3/4 的语义是「按剖切多边形裁剪 + 加剖切线」；BuildSection 返回 null
            // （breakStart/breakEnd 越界或 LineIntersect 平行/退化）时不得退回**未裁剪**的完整
            // 侧边+踏步几何（那会画出本不该有的踏步线），一律 fail-closed，与本文件其它
            // 未观测分支的 `return null` 口径一致。
            if (sec is null) return null;
            if (twoDFlag is 2 or 4)
            {
                var inside = new List<Seg>();
                var boundary = new List<Seg>();
                ClipClassify(curves, twoDFlag == 2 ? sec.Polygon2 : sec.Polygon4, inside, boundary);
                segments = ToExport(inside);
                segments.AddRange(ToExport(boundary));
                segments.AddRange(ToExport(Param3Lines(sec.P3)));
            }
            else
            {
                var clipped = ClipOutside(curves, sec.Polygon);
                var breakLines = BuildBreakLines(sec.P0, sec.P1);
                segments = ToExport(clipped);
                segments.AddRange(ToExport(breakLines));
            }
        }
        return new TchLineStairGeom(ver, stairOwn, subOwn, stepNum, stepHeight, flags170,
            breakStart, breakEnd, flags190, d198, d1a0, d1a8, stepWidth, stairWidth,
            ox, oy, oz, rotation, d1f0, twoDFlag, isAscent, hasSlant, segments);
    }

    private static List<IReadOnlyList<(double X, double Y)>> ToExport(IEnumerable<Seg> segs)
    {
        var list = new List<IReadOnlyList<(double X, double Y)>>();
        foreach (Seg s in segs)
        {
            if (!Finite(s.A) || !Finite(s.B)) continue;
            list.Add(new[] { (s.A.X, s.A.Y), (s.B.X, s.B.Y) });
        }
        return list;
    }

    private sealed record Pt(double X, double Y);
    private sealed record Seg(Pt A, Pt B);
    private sealed record SectionResult(
        List<Pt> P0, List<Pt> P1, List<Pt> P3, List<Pt> Polygon, List<Pt> Polygon2, List<Pt> Polygon4);

    // GetSectionPoly @0x1c4399a0（直线侧边特化；单位按 mm：unit=1）。
    private static SectionResult? BuildSection(
        Pt s0, Pt e0, Pt s1, Pt e1, double rotation, double stepWidth, double length,
        double breakStart, double breakEnd)
    {
        if (!(breakStart >= 0 && breakStart <= 1) || !(breakEnd >= 0 && breakEnd <= 1)) return null;
        var dirPerp = new Pt(Math.Cos(rotation + HalfPi), Math.Sin(rotation + HalfPi));
        var a = new Pt(s0.X + dirPerp.X * (length * breakStart), s0.Y + dirPerp.Y * (length * breakStart));
        var b = new Pt(s1.X + dirPerp.X * (length * breakEnd), s1.Y + dirPerp.Y * (length * breakEnd));
        var mid = new Pt((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
        if (!Finite(a) || !Finite(b) || !Finite(mid)) return null;
        double angleAB = Math.Atan2(b.Y - a.Y, b.X - a.X);
        if (!double.IsFinite(angleAB)) return null;
        var nrm = new Pt(Math.Cos(angleAB - HalfPi), Math.Sin(angleAB - HalfPi));
        double dist = BreakOffsetDist;
        Pt l0 = new(a.X - nrm.X * dist, a.Y - nrm.Y * dist);
        Pt l1 = new(b.X - nrm.X * dist, b.Y - nrm.Y * dist);
        Pt h0 = new(a.X + nrm.X * dist, a.Y + nrm.Y * dist);
        Pt h1 = new(b.X + nrm.X * dist, b.Y + nrm.Y * dist);
        Pt? i1 = LineIntersect(s0, e0, l0, l1);
        Pt? i2 = LineIntersect(s1, e1, l0, l1);
        Pt? i3 = LineIntersect(s0, e0, h0, h1);
        Pt? i4 = LineIntersect(s1, e1, h0, h1);
        if (i1 is null || i2 is null || i3 is null || i4 is null) return null;

        Pt pPlus = Polar(mid, angleAB + BreakPlusAngle, BreakHalfLen);
        Pt pMinus = Polar(mid, angleAB - BreakMinusAngle, BreakHalfLen);
        double lineAng = angleAB + BreakLineAngle;
        var lineDir = new Pt(Math.Cos(lineAng), Math.Sin(lineAng));
        Pt aFar = new(pPlus.X + lineDir.X, pPlus.Y + lineDir.Y);
        Pt bFar = new(pMinus.X + lineDir.X, pMinus.Y + lineDir.Y);
        Pt? i5 = LineIntersect(l0, l1, pPlus, aFar);
        Pt? i6 = LineIntersect(l0, l1, pMinus, bFar);
        Pt? i7 = LineIntersect(h0, h1, pPlus, aFar);
        Pt? i8 = LineIntersect(h0, h1, pMinus, bFar);
        if (i5 is null || i6 is null || i7 is null || i8 is null) return null;

        // param_2（local_530）、param_1（local_580）、param_3（6 点）
        var p2 = new List<Pt> { i1, i5, pPlus, i6, i2 };
        var p1 = new List<Pt> { i4, i8, pMinus, i7, i3 };
        Pt? i9 = LineIntersect(a, b, pPlus, aFar);   // AB ∩ line(Pplus)
        Pt? i10 = LineIntersect(a, b, pMinus, bFar); // AB ∩ line(Pminus)
        if (i9 is null || i10 is null) return null;
        var p3 = new List<Pt> { b, i10, pMinus, pPlus, i9, a };
        var polygon = new List<Pt>(10);
        for (int i = p1.Count - 1; i >= 0; i--) polygon.Add(p1[i]);
        for (int i = p2.Count - 1; i >= 0; i--) polygon.Add(p2[i]);
        var polygon2 = new List<Pt>(8) { b, i10, pMinus, pPlus, i9, a, s0, s1 };
        var polygon4 = new List<Pt>(8) { a, i9, pPlus, pMinus, i10, b, e1, e0 };
        foreach (Pt p in polygon)
        {
            if (!Finite(p)) return null;
        }
        foreach (Pt p in p3)
        {
            if (!Finite(p)) return null;
        }
        foreach (Pt p in polygon2)
        {
            if (!Finite(p)) return null;
        }
        foreach (Pt p in polygon4)
        {
            if (!Finite(p)) return null;
        }
        return new SectionResult(p1, p2, p3, polygon, polygon2, polygon4);
    }

    private static List<Seg> Param3Lines(List<Pt> p3)
    {
        var lines = new List<Seg>();
        for (int i = 0; i + 1 < p3.Count; i++) lines.Add(new Seg(p3[i], p3[i + 1]));
        return lines;
    }

    // 2DFlag=2：PolyClip 输出 in(3) + boundary/other(5)（branch2 的 out(0) 不输出）。
    private static void ClipClassify(List<Seg> curves, List<Pt> poly,
        List<Seg> inside, List<Seg> boundary)
    {
        for (int i = 0; i < poly.Count; i++)
        {
            if (!Finite(poly[i])) return;
        }
        foreach (Seg seg in curves)
        {
            var ts = new List<double> { 0.0, 1.0 };
            for (int i = 0; i < poly.Count; i++)
            {
                if (SegIntersect(seg.A, seg.B, poly[i], poly[(i + 1) % poly.Count], out double t, out _))
                {
                    if (t > 1e-12 && t < 1 - 1e-12) ts.Add(t);
                }
            }
            ts.Sort();
            for (int i = 0; i + 1 < ts.Count; i++)
            {
                double ta = ts[i], tb = ts[i + 1];
                if (tb - ta < 1e-12) continue;
                Pt a = Lerp(seg.A, seg.B, ta);
                Pt b = Lerp(seg.A, seg.B, tb);
                Pt mid = Lerp(a, b, 0.5);
                if (PointOnPolyBoundary(mid, poly)) boundary.Add(new Seg(a, b));
                else if (PointInPoly(mid, poly)) inside.Add(new Seg(a, b));
            }
        }
    }

    // 明示的折断符号 7 条线（branch3 后半段）。
    private static List<Seg> BuildBreakLines(List<Pt> p1, List<Pt> p2)
    {
        // p1 = local_580: [I4, I8, Pminus, I7, I3]
        // p2 = local_530: [I1, I5, Pplus, I6, I2]
        return new List<Seg>
        {
            new(p1[1], p1[0]),
            new(p2[4], p2[3]),
            new(p2[3], p1[2]),
            new(p1[2], p2[2]),
            new(p2[2], p1[3]),
            new(p1[3], p1[4]),
            new(p2[1], p2[0]),
        };
    }

    // TchExport2::PolyClip 的直线特化：按多边形边界切分，仅保留中点位于多边形外部（EvenOdd）的段。
    private static List<Seg> ClipOutside(List<Seg> curves, List<Pt> poly)
    {
        var result = new List<Seg>();
        for (int i = 0; i < poly.Count; i++)
        {
            var p = poly[i];
            if (!Finite(p)) return new List<Seg>();
        }
        foreach (Seg seg in curves)
        {
            var ts = new List<double> { 0.0, 1.0 };
            for (int i = 0; i < poly.Count; i++)
            {
                if (SegIntersect(seg.A, seg.B, poly[i], poly[(i + 1) % poly.Count], out double t, out _))
                {
                    if (t > 1e-12 && t < 1 - 1e-12) ts.Add(t);
                }
            }
            ts.Sort();
            for (int i = 0; i + 1 < ts.Count; i++)
            {
                double ta = ts[i], tb = ts[i + 1];
                if (tb - ta < 1e-12) continue;
                Pt a = Lerp(seg.A, seg.B, ta);
                Pt b = Lerp(seg.A, seg.B, tb);
                Pt mid = Lerp(a, b, 0.5);
                if (PointOnPolyBoundary(mid, poly)) continue; // 边界段归 param_5，不输出
                if (!PointInPoly(mid, poly)) result.Add(new Seg(a, b));
            }
        }
        return result;
    }

    private static bool PointOnPolyBoundary(Pt p, List<Pt> poly)
    {
        for (int i = 0; i < poly.Count; i++)
        {
            if (PointOnSegment(poly[i], poly[(i + 1) % poly.Count], p)) return true;
        }
        return false;
    }

    private static bool PointInPoly(Pt p, List<Pt> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            Pt a = poly[j], b = poly[i];
            bool crosses = (a.Y > p.Y) != (b.Y > p.Y);
            if (crosses)
            {
                double x = a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                if (p.X < x) inside = !inside;
            }
        }
        return inside;
    }

    private static bool PointOnSegment(Pt a, Pt b, Pt p)
    {
        // 作用：点在楼梯裁剪多边形边上的判定容差（cross 按 eps×段长归一、端点 dot 按 eps²）；量纲混合（近似相对比例 + 长度²）——来源：工程估计（本仓切片口径，无上游地址/实测校准）。
        const double eps = 1e-7;
        double cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        if (Math.Abs(cross) > eps * (Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y) + 1.0)) return false;
        double dot = (p.X - a.X) * (p.X - b.X) + (p.Y - a.Y) * (p.Y - b.Y);
        return dot <= eps * eps;
    }

    private static bool SegIntersect(Pt a, Pt b, Pt c, Pt d, out double t, out double u)
    {
        t = 0; u = 0;
        double den = (b.X - a.X) * (d.Y - c.Y) - (b.Y - a.Y) * (d.X - c.X);
        if (Math.Abs(den) < 1e-15) return false;
        double tNum = (c.X - a.X) * (d.Y - c.Y) - (c.Y - a.Y) * (d.X - c.X);
        double uNum = (c.X - a.X) * (b.Y - a.Y) - (c.Y - a.Y) * (b.X - a.X);
        t = tNum / den;
        u = uNum / den;
        return t >= -1e-12 && t <= 1 + 1e-12 && u >= -1e-12 && u <= 1 + 1e-12;
    }

    private static Pt Lerp(Pt a, Pt b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static Pt? LineIntersect(Pt a, Pt b, Pt c, Pt d)
    {
        double den = (b.X - a.X) * (d.Y - c.Y) - (b.Y - a.Y) * (d.X - c.X);
        if (Math.Abs(den) < 1e-15) return null;
        double t = ((c.X - a.X) * (d.Y - c.Y) - (c.Y - a.Y) * (d.X - c.X)) / den;
        Pt p = Lerp(a, b, t);
        return Finite(p) ? p : null;
    }

    private static Pt Polar(Pt p, double angle, double dist) =>
        new(p.X + Math.Cos(angle) * dist, p.Y + Math.Sin(angle) * dist);

    /// <summary>
    /// TGGeDirectionCurve::Offset @0x1c48cdc0 直线分支：angle = atan2(p2−p1)，
    /// 两端点各沿 angle−π/2 平移 dist（原生 acutAngle + acutPolar，保持平行等长）。
    /// </summary>
    private static (Pt A, Pt B) OffsetStraight(Pt p1, Pt p2, double dist)
    {
        double angle = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
        double shift = angle - HalfPi;
        return (Polar(p1, shift, dist), Polar(p2, shift, dist));
    }

    private static bool Finite(Pt p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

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
