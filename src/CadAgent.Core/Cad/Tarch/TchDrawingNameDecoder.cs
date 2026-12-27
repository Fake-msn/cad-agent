// TCH_DRAWINGNAME（TDbDrawingName）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-26-tch-drawingname-design.md §2
//   - TDbDrawingName::dwgInFields（V5 @0x1c233360 / V10 @0x1c2a1130）
//   - 公共层同 TCH_TEXT/TCH_MULTILEADER（TEntityBase + TEntityFields + XDataMap）
//   - own：readShort version；>3 新路（own ver18 + TDReadItem），<=3 legacy；
//     最终中心点 +0x1c0 为可用锚点（首个 +0x150 点在样本多为 0）；
//     5 doubles 首项 +0x178 为相对旋转（GetRotation），次项 ds[1] 为图名字高；
//     旋转 = 布局旋转（TEntityBase +0x10 GetLayoutRotation）+ ds[0]，归一化 [0,2π)。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH_DRAWINGNAME 解码器：纯函数；结构不符/截断/非有限 → null（fail-closed）。</summary>
public static class TchDrawingNameDecoder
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
            return DecodeStreamGeneration(ver, r, textStream);
        }
        catch
        {
            return null;
        }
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
        if (ver > 3 && r.ReadBits(8) is not 0UL) return null; // tbf 实测恒 0

        bool hasStream = textStream is { Length: > 0 };
        TchBitReader? tr = hasStream ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);

        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;

        if (r.ReadBitShort() is not long version || version < 2 || version > 3) return null;
        if (TchPayloadCodec.ReadBitDoublePoint3d(r) is null) return null; // +0x150 首点（样本多为 0）
        string? s1 = ReadStr();
        string? s2 = ReadStr();
        if (s1 is null || s2 is null) return null;
        double[] ds = new double[5];
        for (int i = 0; i < 5; i++)
        {
            double? v = TchPayloadCodec.ReadBitDouble(r);
            if (v is null) return null;
            ds[i] = v.Value;
        }
        if (r.ReadBits(1) is null) return null; // bool（1 bit）
        if (r.ReadBitShort() is null || r.ReadBitShort() is null) return null;
        (double X, double Y, double Z)? center = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (center is null) return null;

        return Build(s1, center.Value.X, center.Value.Y, ds, d8, layoutRotation);
    }

    private static TchTextGeom? DecodeStreamGeneration(int ver, TchBitReader r, byte[]? textStream)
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

        double? d8 = DecNext(tr, Y, xor, v10);
        double? d10 = DecNext(tr, Y, xor, v10);
        double? tbf = DecNext(tr, Y, xor, v10);
        if (d8 is null || d10 is null || tbf is null || tbf.Value != 0) return null;
        double layoutRotation = d10.Value;

        if (!TchPayloadCodec.ReadEntityFields(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        if (!TchPayloadCodec.SkipXDataMap(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null; // layout 串（消费）

        if (r.ReadBitShort() is not long version || version != 4) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff;
        bool v10O = own18 == 0x12;
        double? Next() => DecNext(tr, Yo, xorO, v10O);

        // 首个 Point3d（+0x150）主数据流 3 BitDouble（新路流内顺序 Y,Z,X）
        if (TchPayloadCodec.ReadBitDoublePoint3d(r) is null) return null;
        string? s1 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? s2 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (s1 is null || s2 is null) return null;
        double[] ds = new double[5];
        for (int i = 0; i < 5; i++)
        {
            double? v = Next();
            if (v is null) return null;
            ds[i] = v.Value;
        }
        if (Next() is null) return null; // bool
        if (Next() is null || Next() is null) return null; // ushort ×2

        // 中心点（+0x1c0）：新路 Point3d 流内顺序 (Y, Z, X)。
        (double X, double Y, double Z)? center = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (center is null) return null;
        return Build(s1, center.Value.Z, center.Value.X, ds, d8, layoutRotation);
    }

    private static double? DecNext(TchBitReader tr, int y, int xor, bool v10)
    {
        string? s = TchPayloadCodec.ReadUtf16String(tr);
        return s is null ? null : TchEncDim2Decoder.Dec(s, y, xor, v10);
    }

    private static TchTextGeom? Build(
        string name, double x, double y, double[] ds, double? d8, double layoutRotation)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
        if (ds.Any(v => !double.IsFinite(v))) return null;
        double rotationSum = layoutRotation + ds[0];
        if (!double.IsFinite(rotationSum) || !TchPayloadCodec.TryNormalizeAngle(rotationSum, out double rotation))
            return null;
        double height = ds[1] * TchPayloadCodec.ScaleOf(d8);
        if (!double.IsFinite(height) || height <= 0) return null;
        return new TchTextGeom(name.TrimEnd('\0'), x, y, height, rotation);
    }
}
