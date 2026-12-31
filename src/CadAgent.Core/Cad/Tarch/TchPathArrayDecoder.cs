// TCH_PATH_ARRAY（TDbPolyPathArray，父类 TDbPolyCurveEnt/TDbCurveEntity/TEntityBase）结构化解码 + 路径折线。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-patharray-blockinsert-design.md §2（tch_kernal.arx SHA 0983e339…）
//   - TDbPolyPathArray::dwgInFields @0x1c2fdd60：TDbPolyCurveEnt::dwgInFields @0x1c514260 →
//     TDbCurveEntity::dwgInFields @0x1c4a2f40（AcDbEntity + TEntityBase::DwgInFields @0x1c49bf40）；
//     then own byte（>3 → 0x12d）：<3 legacy（filer+0x88 硬指针 +0x200 → double +0x208 → byte +0x218 →
//     own>=2 再 double +0x210；own<2 时 +0x210 缺省 1.0）；==3 stream（own18 u8 + TDReadHardPointerId +
//     TDReadItem double/uchar/double）。
//   - TDbPolyCurveEnt::dwgInFields @0x1c514260：own byte（>1 → 0x12d）；==0 legacy（filer+0x98 软指针 +0x150 →
//     TGGePoly2D：ushort count + count×(Point3d 3×BitDouble + bulge BitDouble) → bool flag（1 bit，+0x178）→
//     Vector3d 3×BitDouble +0x1e8）；==1 stream（own18 u8 + TDReadItem 软指针 → count ushort 文本串 →
//     count×(Point3d 主流 3×BitDouble 序 (Y,Z,X) + bulge 文本串) → flag 文本串 bool → Vector3d 主流 3×BitDouble）。
//   - TDbPolyPathArray::ExplodeOrDraw2d @0x1c2fc290：沿路径每段按 GetUnitWidth @0x1c2fd310（= GetScaleY ×
//     块包围盒宽）/ GetScaleY @0x1c2fcfa0（缺省 1.0，块无包围盒时用 +0x210×+0x208/高度）/ IsEqualScale(bit0)/
//     IsAutoExpand(bit1)/GetBaseType(bit2→1、bit3→2)/IsReversed(bit4) 布置块引用（TGGiDrawStreamBase << TAcDbBlockRefData）。
//     块定义（+0x200 句柄指向的块记录）与其包围盒不在 TCH 载荷内 → 块引用阵列不重建（披露）；overlay 仅输出
//     TGGePoly2D 路径折线（载荷原样顶点，bulge 细分同 handrail）。
//   - 观测容器（12 实例）：arch-s2（AC1018 legacy ver=5、polyOwn=0、arrOwn=2），arch-s1（AC1027 stream ver=10、
//     ver18=0x11、polyOwn=1/own18=0x11、arrOwn=3/arrOwn18=0x11）。其它 ver/own/own18/flags/flag/向量/文本形态
//     未观测 → fail-closed 返回 null。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchPathArrayGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int TbfFlags,
    string? LayoutGuid,
    string? BaseGuid,
    int PolyOwner,
    int PolyKeyVersion,
    int ArrayOwner,
    int ArrayKeyVersion,
    ulong BindSoftPointer,
    ulong Block2dHandle,
    int PolyFlag,
    double VectorX,
    double VectorY,
    double VectorZ,
    double Field208,
    int Flags218,
    double Field210,
    IReadOnlyList<(double X, double Y, double Z, double Bulge)> Vertices,
    IReadOnlyList<(double X, double Y)> PathPolyline);

public static class TchPathArrayDecoder
{
    /// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（与 handrail 同源的重复点判等阈值）。</summary>
    private const double Tol = 1e-3;
    private const int ArcSegments = 16;
    private const int MaxVertices = 1024;

    public static TchPathArrayGeom? Decode(byte[]? main, byte[]? textStream = null, byte[]? handleStream = null)
    {
        if (main is null || main.Length == 0) return null;
        if (handleStream is null || handleStream.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            if (r.ReadBits(8) is not ulong verRaw) return null;
            int ver = (int)verRaw;
            return ver switch
            {
                5 => DecodeLegacy(ver, r, handleStream),
                10 => DecodeStream(ver, r, textStream, handleStream),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private static TchPathArrayGeom? DecodeLegacy(int ver, TchBitReader r, byte[] handleStream)
    {
        double? d8 = ReadStrict(r);
        double? d10 = ReadStrict(r);
        if (d8 is null || d10 is null || !Finite(d8.Value, d10.Value)) return null;
        // TEntityBase legacy：tbf 观测恒 1（bit0 列表），列表计数恒 0（无软指针）。
        if (r.ReadBits(8) is not 1UL) return null;
        if (r.ReadBits(8) is not 0UL) return null;
        if (r.ReadBitLong() is not 0) return null; // TEntityFields count 实测恒 0

        // TDbPolyCurveEnt：legacy own==0。
        if (r.ReadBits(8) is not 0UL) return null;
        var hr = TchHandleReader.Create(handleStream)!;
        ulong? bindSoft = hr.ReadHandle();
        if (bindSoft is null) return null;

        if (r.ReadBitShort() is not long countRaw || countRaw < 2 || countRaw > MaxVertices) return null;
        var verts = ReadLegacyVertices(r, (int)countRaw);
        if (verts is null) return null;

        if (r.ReadBit() is not false) return null; // 闭合路径未观测 → fail-closed
        double? vx = ReadStrict(r);
        double? vy = ReadStrict(r);
        double? vz = ReadStrict(r);
        if (vx is null || vy is null || vz is null || !Finite(vx.Value, vy.Value, vz.Value)) return null;

        // TDbPolyPathArray：legacy own==2。
        if (r.ReadBits(8) is not 2UL) return null;
        ulong? block2d = hr.ReadHandle();
        if (block2d is null) return null;
        double? d208 = ReadStrict(r);
        if (r.ReadBits(8) is not ulong flags218Raw) return null;
        double? d210 = ReadStrict(r);
        if (d208 is null || d210 is null || !Finite(d208.Value, d210.Value)) return null;

        return Build(ver, d8.Value, d10.Value, 1, null, null, 0, 0, 2, 0,
            bindSoft.Value, block2d.Value, (vx.Value, vy.Value, vz.Value),
            d208.Value, (int)flags218Raw, d210.Value, verts);
    }

    private static TchPathArrayGeom? DecodeStream(
        int ver, TchBitReader r, byte[]? textStream, byte[] handleStream)
    {
        if (textStream is not { Length: > 0 }) return null;
        // TEntityBase ver>=9：byte ver18 观测恒 0x11（0x12 未观测 → fail-closed）。
        if (r.ReadBits(8) is not 0x11UL) return null;
        var tr = new TchBitReader(textStream);
        string? guid1 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid1 is null || !guid1.StartsWith("{", StringComparison.Ordinal)) return null;
        int layout = TchPayloadCodec.LayoutOf(guid1);
        if (layout < 0) return null;
        (int X, int Y) = TchEncDim2Decoder.Keys(0x11, layout);
        int xor = (X >> 8) & 0xff;

        double? d8 = DecNext(tr, Y, xor);
        double? d10 = DecNext(tr, Y, xor);
        double? tbf = DecNext(tr, Y, xor);
        if (d8 is null || d10 is null || tbf is null) return null;
        if (!Finite(d8.Value, d10.Value)) return null;
        if (!TryInt(tbf.Value, 0, 255, out int tbfFlags)) return null;
        if (tbfFlags != 1) return null; // 仅观测 tbf==1
        // ver=10 > 6：tbf 列表计数字段存 n+5；观测 5 → 0 个软指针。
        double? spCount = DecNext(tr, Y, xor);
        if (spCount is null || !TryInt(spCount.Value, 5, 5, out _)) return null;
        if (r.ReadBitLong() is not 0) return null; // TEntityFields count 实测恒 0
        if (!ReadEmptyXDataMap(tr)) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        double? tail = DecNext(tr, Y, xor);
        if (tail is null || !TryInt(tail.Value, 0, 0, out _)) return null;

        // TDbPolyCurveEnt：stream own==1 + own18=0x11。
        if (r.ReadBits(8) is not 1UL) return null;
        if (r.ReadBits(8) is not 0x11UL) return null;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(0x11, layout);
        int xor2 = (X2 >> 8) & 0xff;
        var hr = TchHandleReader.Create(handleStream)!;
        ulong? bindSoft = hr.ReadHandle();
        if (bindSoft is null) return null;

        double? countD = DecNext(tr, Y2, xor2);
        if (countD is null || !TryInt(countD.Value, 2, MaxVertices, out int count)) return null;
        var verts = new List<(double X, double Y, double Z, double Bulge)>(count);
        for (int i = 0; i < count; i++)
        {
            if (!TryReadStreamTriple(r, out var p)) return null;
            double? bulge = DecNext(tr, Y2, xor2);
            if (bulge is null || !double.IsFinite(bulge.Value)) return null;
            // 主流点序 (a,b,c) 经 TgDataEncrypt::TDReadItem Point3d 重排 → 世界 (X=c, Y=a, Z=b)（同 TCH_EQUIPMENT）。
            verts.Add((p.C, p.A, p.B, bulge.Value));
        }
        double? flagD = DecNext(tr, Y2, xor2);
        if (flagD is null || !TryInt(flagD.Value, 0, 0, out _)) return null; // 闭合 flag 未观测
        double? va = ReadStrict(r);
        double? vb = ReadStrict(r);
        double? vc = ReadStrict(r);
        if (va is null || vb is null || vc is null) return null;
        if (!Finite(va.Value, vb.Value, vc.Value)) return null;
        // Vector3d TDReadItem 重排 → 世界 (c, a, b)。
        var vec = (X: vc.Value, Y: va.Value, Z: vb.Value);

        // TDbPolyPathArray：stream own==3 + own18=0x11。
        if (r.ReadBits(8) is not 3UL) return null;
        if (r.ReadBits(8) is not 0x11UL) return null;
        ulong? block2d = hr.ReadHandle();
        if (block2d is null) return null;
        (int X3, int Y3) = TchEncDim2Decoder.Keys(0x11, layout);
        int xor3 = (X3 >> 8) & 0xff;
        double? d208 = DecNext(tr, Y3, xor3);
        double? flags218D = DecNext(tr, Y3, xor3);
        double? d210 = DecNext(tr, Y3, xor3);
        if (d208 is null || flags218D is null || d210 is null) return null;
        if (!Finite(d208.Value, d210.Value)) return null;
        if (!TryInt(flags218D.Value, 0, 255, out int flags218)) return null;

        return Build(ver, d8.Value, d10.Value, tbfFlags, guid1, guid2, 1, 0x11, 3, 0x11,
            bindSoft.Value, block2d.Value, vec, d208.Value, flags218, d210.Value, verts);
    }

    private static TchPathArrayGeom? Build(
        int ver, double d8, double d10, int tbfFlags, string? layoutGuid, string? baseGuid,
        int polyOwner, int polyKey, int arrayOwner, int arrayKey,
        ulong bindSoft, ulong block2d, (double X, double Y, double Z) vec,
        double d208, int flags218, double d210,
        List<(double X, double Y, double Z, double Bulge)> verts)
    {
        // Vector3d：标本恒 (0,0,1)；其它未观测 → fail-closed。
        if (vec.X != 0.0 || vec.Y != 0.0 || vec.Z != 1.0) return null;
        // TDbPolyPathArray flags：观测 0（arch-s1）、4（GetBaseType=1）、8（GetBaseType=2）；其余位未观测 → fail-closed。
        if (flags218 is not (0 or 4 or 8)) return null;
        if (verts.Count < 2 || verts.Count > MaxVertices) return null;
        foreach (var v in verts)
        {
            if (!Finite(v.X, v.Y, v.Z, v.Bulge)) return null;
        }
        // 开放折线末顶点 bulge 无效（TessellateOutline 会回绕到首点）→ fail-closed。
        if (Math.Abs(verts[^1].Bulge) > 1e-12) return null;

        var outline = new TchOutline { Flags = 0, Vertices = new List<TchOutlineVertex>(verts.Count) };
        foreach (var v in verts) outline.Vertices.Add(new TchOutlineVertex(v.X, v.Y, v.Bulge));
        var tessellated = TchPointScan.TessellateOutline(outline, ArcSegments);
        var path = Compress(tessellated);
        if (path.Count < 2) return null;

        return new TchPathArrayGeom(ver, d8, d10, tbfFlags, layoutGuid, baseGuid,
            polyOwner, polyKey, arrayOwner, arrayKey, bindSoft, block2d,
            0, vec.X, vec.Y, vec.Z, d208, flags218, d210, verts, path);
    }

    private static List<(double X, double Y, double Z, double Bulge)>? ReadLegacyVertices(TchBitReader r, int count)
    {
        var verts = new List<(double X, double Y, double Z, double Bulge)>(count);
        for (int i = 0; i < count; i++)
        {
            double? x = ReadStrict(r);
            double? y = ReadStrict(r);
            double? z = ReadStrict(r);
            double? bulge = ReadStrict(r);
            if (x is null || y is null || z is null || bulge is null) return null;
            verts.Add((x.Value, y.Value, z.Value, bulge.Value));
        }
        return verts;
    }

    private static bool TryReadStreamTriple(TchBitReader r, out (double A, double B, double C) p)
    {
        p = default;
        double? a = ReadStrict(r);
        double? b = ReadStrict(r);
        double? c = ReadStrict(r);
        if (a is null || b is null || c is null) return false;
        if (!Finite(a.Value, b.Value, c.Value)) return false;
        p = (a.Value, b.Value, c.Value);
        return true;
    }

    private static double? ReadStrict(TchBitReader r)
    {
        (double Value, byte Selector)? st = r.ReadBitDoubleStrict();
        return st is null ? null : st.Value.Value;
    }

    // XDataMap：标本恒为空表（BEGIN 后直接 END）；非空条目未观测 → fail-closed。
    private static bool ReadEmptyXDataMap(TchBitReader tr)
    {
        string? begin = TchPayloadCodec.ReadUtf16String(tr);
        if (begin is null || !begin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
            return false;
        string? next = TchPayloadCodec.ReadUtf16String(tr);
        return next is not null && next.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal);
    }

    private static double? DecNext(TchBitReader tr, int y, int xor)
    {
        string? s = TchPayloadCodec.ReadUtf16String(tr);
        if (s is null) return null;
        return TchEncDim2Decoder.Dec(s, y, xor, v10: false);
    }

    /// <summary>Compress(true) 的相邻重复点去重（按分量差 &lt; 0.001，同 handrail）。</summary>
    private static List<(double X, double Y)> Compress(IReadOnlyList<(double X, double Y)> pts)
    {
        var res = new List<(double X, double Y)>(pts.Count);
        foreach (var p in pts)
        {
            if (res.Count > 0)
            {
                var last = res[^1];
                if (Math.Abs(last.X - p.X) < Tol && Math.Abs(last.Y - p.Y) < Tol) continue;
            }
            res.Add(p);
        }
        return res;
    }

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
        if (Math.Abs(v - rounded) > 1e-6) return false;
        result = (int)rounded;
        return true;
    }
}
