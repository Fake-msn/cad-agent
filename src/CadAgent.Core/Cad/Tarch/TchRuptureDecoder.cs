// TCH_RUPTURE（TDbSymbRupture）结构化解码 + 原生折断符号几何重建。
// RE 依据：docs/superpowers/specs/2026-12-29-tch-rupture-design.md §2
//   - TDbSymbRupture::dwgInFields（V10 @0x1c379fd0）：先 TDbCurveEntity::dwgInFields（@0x1c4a2f40，
//     AcDbEntity + TEntityBase），再 own 闸（<=2）：
//     own<2：filer 直读 Point2d×2（raw double x/y，object+0x150/+0x168）+ uchar ruptureNum（+0x180）；
//     own==2：读 own18（0x11/0x12），经 TgDataEncrypt::TDReadItem(mode=own18, layout=GUID1 layout)
//     读取 Point2d×2（主流 raw double）×2 + uchar ruptureNum（文本流加密串）。
//   - 几何：TDbSymbRupture::ExplodeOrDraw2d @0x1c34df90 + FUN_1c35aa00：
//     起点=+0x150、终点=+0x168、count=+0x180、scale=TEntityBase+8（d8 PScale）；
//     方向角=atan2(end-start)，距离=hypot；按 count 等分，每段：
//     若 (len - 2.25*scale)/2 >= 0 → 6 点折断齿折线（e8/d0/a0/b8 常量见下），否则直线 2 点。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchRuptureGeom(
    int Version,
    int OwnVersion,
    double StartX,
    double StartY,
    double EndX,
    double EndY,
    double Scale,
    int RuptureNum,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> Segments);

public static class TchRuptureDecoder
{
    private const double IntTolerance = 1e-6;
    private const double BlockLenFactor = 0.3 * 7.5;   // 2.25 * scale
    private const double ZigAmpFactor = 0.3 * 7.0;     // 2.1 * scale
    private const double ZigSideAngle = 1.2217304763960306;  // +70°
    private const double ZigReturnAngle = 1.3962634015954636; // -80°
    private const double Cos20 = 0.9396926207859084;   // cos(0.3490658503988659)
    private const double Cos10 = 0.9848077530122080;   // cos(0.17453292519943295)

    public static TchRuptureGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            // PScale（d8）自 TEntityBase ver>1 才有；ver<2 无可靠符号比例，fail-closed。
            if (ver < 2) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream);
            if (ver != 10 && ver != 11) return null;
            return DecodeStream(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    // —— legacy 容器（TEntityBase ver 2..6；AC1018；标本 ver=5 own=1） ——

    private static TchRuptureGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
    {
        double? d8 = TchPayloadCodec.ReadBitDouble(r);
        if (d8 is null || !double.IsFinite(d8.Value) || d8.Value <= 0) return null;
        if (ver > 2)
        {
            double? d10 = TchPayloadCodec.ReadBitDouble(r);
            if (d10 is null || !double.IsFinite(d10.Value)) return null;
        }
        if (ver > 3)
        {
            if (r.ReadBits(8) is not ulong tbf) return null;
            if ((tbf & 1) != 0 && r.ReadBits(8) is not 0UL) return null;
            if ((tbf & 2) != 0 && r.ReadBits(8) is not 0UL) return null;
        }
        bool hasText = textStream is { Length: > 0 };
        TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw > 2) return null;
        // legacy own==2 的 TGDataEncrypt 文本流路径 5 标本未观测，fail-closed。
        if (ownRaw == 2) return null;
        int own = (int)ownRaw;
        double? x1 = ReadRawFinite(r), y1 = ReadRawFinite(r), x2 = ReadRawFinite(r), y2 = ReadRawFinite(r);
        if (x1 is null || y1 is null || x2 is null || y2 is null) return null;
        if (r.ReadBits(8) is not ulong countRaw) return null;
        return Build(ver, own, x1.Value, y1.Value, x2.Value, y2.Value, (int)countRaw, d8.Value);
    }

    // —— V8/V10 加密流（TEntityBase ver 10/11；AC1027；标本 ver=10 v18=0x11 own=2 own18=0x11） ——

    private static TchRuptureGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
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
        if (!double.IsFinite(d8.Value) || d8.Value <= 0) return null;
        if (!double.IsFinite(d10.Value)) return null;
        if (!TryInt(tbfD.Value, 0, 3, out int tbf)) return null;
        for (int bit = 0; bit < 2; bit++)
        {
            if ((tbf & (1 << bit)) == 0) continue;
            double? countD = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
            if (countD is null) return null;
            // TEntityBase ver>6 计数原始值存 n+5 / n+3；软/硬指针走句柄流不占主流位。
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw > 2) return null;
        int own = (int)ownRaw;
        double x1, y1, x2, y2;
        int count;
        if (own < 2)
        {
            x1 = ReadRawFinite(r) ?? double.NaN;
            y1 = ReadRawFinite(r) ?? double.NaN;
            x2 = ReadRawFinite(r) ?? double.NaN;
            y2 = ReadRawFinite(r) ?? double.NaN;
            if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
                return null;
            if (r.ReadBits(8) is not ulong countRaw) return null;
            count = (int)countRaw;
        }
        else
        {
            if (r.ReadBits(8) is not ulong own18Raw || (own18Raw != 0x11 && own18Raw != 0x12)) return null;
            int own18 = (int)own18Raw;
            (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
            int xor2 = (X2 >> 8) & 0xff;
            bool v10b = own18 == 0x12;
            x1 = ReadRawFinite(r) ?? double.NaN;
            y1 = ReadRawFinite(r) ?? double.NaN;
            x2 = ReadRawFinite(r) ?? double.NaN;
            y2 = ReadRawFinite(r) ?? double.NaN;
            if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
                return null;
            double? countD = TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);
            if (countD is null || !TryInt(countD.Value, 0, 0xFF, out count)) return null;
        }
        return Build(ver, own, x1, y1, x2, y2, count, d8.Value);
    }

    // —— 原生折断符号几何（ExplodeOrDraw2d + FUN_1c35aa00） ——

    private static TchRuptureGeom? Build(
        int ver, int own, double x1, double y1, double x2, double y2, int count, double scale)
    {
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
            return null;
        if (!double.IsFinite(scale) || scale <= 0) return null;
        if (count <= 0 || count > 255) return null;
        double dx = x2 - x1;
        double dy = y2 - y1;
        double dist = Math.Sqrt((dx * dx) + (dy * dy));
        if (!double.IsFinite(dist) || !(dist > 0)) return null;
        double angle = Math.Atan2(dy, dx);
        double step = dist / count;
        double cos = Math.Cos(angle);
        double sin = Math.Sin(angle);
        var segments = new List<IReadOnlyList<(double X, double Y)>>(count);
        double cx = x1, cy = y1;
        for (int i = 0; i < count; i++)
        {
            double nx = cx + (cos * step);
            double ny = cy + (sin * step);
            if (!double.IsFinite(nx) || !double.IsFinite(ny)) return null;
            IReadOnlyList<(double X, double Y)>? seg = BuildSegment(cx, cy, nx, ny, scale);
            if (seg is null) return null;
            segments.Add(seg);
            cx = nx;
            cy = ny;
        }
        return new TchRuptureGeom(ver, own, x1, y1, x2, y2, scale, count, segments);
    }

    private static IReadOnlyList<(double X, double Y)>? BuildSegment(
        double x1, double y1, double x2, double y2, double scale)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double len = Math.Sqrt((dx * dx) + (dy * dy));
        double block = BlockLenFactor * scale;
        double half = (len - block) * 0.5;
        if (half < 0)
        {
            return new[] { (x1, y1), (x2, y2) };
        }
        double amp = ZigAmpFactor * scale;
        double leg1 = amp / Cos20;
        double leg2 = amp / Cos10;
        double segAngle = Math.Atan2(dy, dx);
        (double X, double Y) e8 = Polar(x1, y1, segAngle, half);
        (double X, double Y) d0 = Polar(e8.X, e8.Y, segAngle + ZigSideAngle, leg1);
        (double X, double Y) a0 = Polar(d0.X, d0.Y, segAngle - ZigReturnAngle, leg2 + leg2);
        (double X, double Y) b8 = Polar(e8.X, e8.Y, segAngle, block);
        (double X, double Y)[] pts = { (x1, y1), e8, d0, a0, b8, (x2, y2) };
        foreach (var p in pts)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        }
        return pts;
    }

    private static (double X, double Y) Polar(double x, double y, double angle, double dist) =>
        (x + (Math.Cos(angle) * dist), y + (Math.Sin(angle) * dist));

    private static double? ReadRawFinite(TchBitReader r)
    {
        double? v = r.ReadRawDouble();
        return v is double d && double.IsFinite(d) ? d : null;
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
