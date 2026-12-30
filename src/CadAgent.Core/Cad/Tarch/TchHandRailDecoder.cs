// TCH_HANDRAIL（TDbHandRail 独立栏杆）结构化解码 + TDbHandRail::GetSidePoly2d/ExplodeOrDraw2d 2D 几何重建。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-handrail-design.md §2
//   - TDbHandRail::dwgInFields @0x1c3e4e30：先 TDbPolyPathEnt::dwgInFields @0x1c300840（TDbCurveEntity 公共层
//     + polyOwn<=3；legacy own<3 读软指针 / stream own==3 读 own18+TDReadItem）。
//     随后 own 闸（>=4 → 0x12d）：
//       legacy own<3：u8 style(+0x158，==100 读硬指针 +0x160) → u8 polyFlag(+0x168 GetFlag) → ushort count
//         → count×(3×BitDouble 点 + BitDouble bulge，只存 2D) → double +0x200 宽 → (own>1) double +0x208
//         → double +0x1f8 → u8 +0x15c（GetAlignment：0 居中 / 1 左 / 2 右）→ u8 +0x210（Has2D = &1、Has3D = &2）。
//       stream own==3：u8 own18(0x11/0x12) 后全字段经 TgDataEncrypt::TDReadItem 文本流加密标量
//         （point 走主流 3×BitDouble，点序 (a,b,c) → 世界 (X=c, Y=a, Z=b)，同 TCH_RECTSTAIR/TCH_SPACE）。
//   - 构造 ctor @0x1c3e0760：+0x158=2、+0x15c=0、+0x210=3、+0x200=60、+0x208=120、+0x1f8=900（单位随文档；
//     +0x218/+0x220/+0x228 为运行期 temp stair 关联，不入 dwgInFields）。
//   - GetBaseline2d @0x1c3e28b0：复制 +0x168 折线、标高 0；首尾 3D 点差 < TchGeLib::Tasd1hshd1dhsj123
//     （@0x1ca9cad0 = 0.001）→ 置闭合标记并删尾点（闭合一并 fail-closed）。
//   - GetSidePoly2d @0x1c3e40e0：Compress(true) 后按 alignment 出两条侧曲线：
//     1 → (基线, 基线 Offset(+w))；2 → (基线 Offset(-w), 基线)；其它(0) → (基线 ±w/2)。
//     TGGeDirectionCurve::Offset @0x1c48cdc0 直线支路沿 angle(p1→p2) − π/2 平移 dist（正=行进方向右侧）。
//   - ExplodeOrDraw2d @0x1c3e1f40：Has2D 才画；输出两条侧曲线，开放且非空时追加首-首、尾-尾两条连线。
//     不看 style；temp stair / GetHitObjects 关联楼梯按 2DFlag 2/4 裁剪属运行期关联，不在载荷内（披露）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchHandRailGeom(
    int Version,
    int PolyOwn,
    int HandRailOwn,
    int Style,
    int PolyFlags,
    int Alignment,
    int Flags,
    double Width,
    double Field208,
    double Field1f8,
    IReadOnlyList<(double X, double Y, double Z, double Bulge)> Vertices,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> PathPolylines,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> SidePolylines,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> SideSegments);

public static class TchHandRailDecoder
{
    /// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（首尾/重复点/偏移量判等阈值）。</summary>
    private const double Tol = 1e-3;
    private const int ArcSegments = 16;
    private const int MaxVertices = 1024;

    public static TchHandRailGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver >= 5 && ver < 7) return DecodeLegacy(ver, r, textStream);
            if (ver != 10 && ver != 11) return null;
            return DecodeStream(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    private static TchHandRailGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;

        // TDbPolyPathEnt::dwgInFields：legacy polyOwn ∈ {0,1,2}；polyOwn==3 为流容器分支（legacy 中 fail-closed）。
        if (r.ReadBits(8) is not ulong polyOwnRaw || polyOwnRaw > 2) return null;
        int polyOwn = (int)polyOwnRaw;

        // TDbHandRail own：legacy 分支 own<3。own 0/1 未观测且 +0x208 缺省值依赖运行期文档单位 → 仅 own==2。
        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 2) return null;
        int own = (int)ownRaw;

        if (r.ReadBits(8) is not ulong styleRaw || styleRaw > 3) return null;
        int style = (int)styleRaw;
        if (r.ReadBits(8) is not ulong polyFlagsRaw || polyFlagsRaw != 0) return null;
        int polyFlags = (int)polyFlagsRaw;
        if (r.ReadBitShort() is not long countRaw || countRaw < 2 || countRaw > MaxVertices) return null;
        var verts = new List<(double X, double Y, double Z, double Bulge)>((int)countRaw);
        for (long i = 0; i < countRaw; i++)
        {
            double? x = TchPayloadCodec.ReadBitDouble(r);
            double? y = TchPayloadCodec.ReadBitDouble(r);
            double? z = TchPayloadCodec.ReadBitDouble(r);
            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (x is null || y is null || z is null || bulge is null) return null;
            verts.Add((x.Value, y.Value, z.Value, bulge.Value));
        }
        double? width = TchPayloadCodec.ReadBitDouble(r);
        double? field208 = TchPayloadCodec.ReadBitDouble(r); // own>1：+0x208
        double? field1f8 = TchPayloadCodec.ReadBitDouble(r);
        if (width is null || field208 is null || field1f8 is null) return null;
        if (r.ReadBits(8) is not ulong alignRaw) return null;
        if (r.ReadBits(8) is not ulong flagsRaw) return null;
        return Build(ver, polyOwn, own, style, polyFlags, (int)alignRaw, (int)flagsRaw,
            width.Value, field208.Value, field1f8.Value, verts);
    }

    private static TchHandRailGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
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

        // TDbPolyPathEnt：流容器 own==3 + own18；随后 TDbHandRail own==3 + own18。
        if (r.ReadBits(8) is not ulong polyOwnRaw || polyOwnRaw != 3) return null;
        if (r.ReadBits(8) is not ulong polyOwn18Raw || (polyOwn18Raw != 0x11 && polyOwn18Raw != 0x12)) return null;
        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 3) return null;
        if (r.ReadBits(8) is not ulong own18Raw || (own18Raw != 0x11 && own18Raw != 0x12)) return null;
        int own18 = (int)own18Raw;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10b = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);

        double? styleD = Next();
        if (styleD is null || !TryInt(styleD.Value, 0, 3, out int style)) return null;
        double? polyFlagD = Next();
        if (polyFlagD is null || !TryInt(polyFlagD.Value, 0, 0, out int polyFlags)) return null;
        double? countD2 = Next();
        if (countD2 is null || !TryInt(countD2.Value, 2, MaxVertices, out int count)) return null;
        var verts = new List<(double X, double Y, double Z, double Bulge)>(count);
        for (int i = 0; i < count; i++)
        {
            var p = TchPayloadCodec.ReadBitDoublePoint3d(r);
            if (p is null) return null;
            double? bulge = Next();
            if (bulge is null) return null;
            // 主流点序 (a,b,c) → 世界 (X=c, Y=a, Z=b)，同 TCH_RECTSTAIR/TCH_SPACE 流容器。
            verts.Add((p.Value.Z, p.Value.X, p.Value.Y, bulge.Value));
        }
        double? width = Next();
        double? field208 = Next();
        double? field1f8 = Next();
        double? alignD = Next();
        double? flagsD = Next();
        if (width is null || field208 is null || field1f8 is null || alignD is null || flagsD is null) return null;
        if (!TryInt(alignD.Value, 0, 2, out int alignment)) return null;
        if (!TryInt(flagsD.Value, 0, 255, out int flags)) return null;
        return Build(ver, 3, 3, style, polyFlags, alignment, flags,
            width.Value, field208.Value, field1f8.Value, verts);
    }

    private static TchHandRailGeom? Build(
        int ver, int polyOwn, int own, int style, int polyFlags, int alignment, int flags,
        double width, double field208, double field1f8,
        List<(double X, double Y, double Z, double Bulge)> verts)
    {
        if (!Finite(width, field208, field1f8)) return null;
        if (!(width > 0)) return null;
        if (alignment is < 0 or > 2) return null;
        // Has2D = +0x210 & 1（ExplodeOrDraw2d 首闸）；仅 bit0(2D)/bit1(3D) 有效位。
        if ((flags & 1) == 0 || (flags & ~3) != 0) return null;
        if (verts.Count < 2 || verts.Count > MaxVertices) return null;
        foreach (var v in verts)
        {
            if (!Finite(v.X, v.Y, v.Z, v.Bulge)) return null;
        }
        // 开放折线末顶点 bulge 无效（TessellateOutline 会回绕到首点）→ fail-closed。
        if (Math.Abs(verts[^1].Bulge) > 1e-12) return null;
        // GetBaseline2d 首尾 3D 点差 < 0.001 → 原生置闭合标记并删尾点；闭合栏杆未重建 → fail-closed。
        if (Near3D(verts[0], verts[^1])) return null;

        var outline = new TchOutline { Flags = 0, Vertices = new List<TchOutlineVertex>(verts.Count) };
        foreach (var v in verts) outline.Vertices.Add(new TchOutlineVertex(v.X, v.Y, v.Bulge));
        var tessellated = TchPointScan.TessellateOutline(outline, ArcSegments);
        var baseline = Compress(tessellated);
        if (baseline.Count < 2) return null;

        // GetSidePoly2d：alignment 1 → (基线, +w)；2 → (−w, 基线)；0 → (−w/2, +w/2)。
        List<(double X, double Y)> path1, path2;
        if (alignment == 1)
        {
            path1 = new List<(double X, double Y)>(baseline);
            List<(double X, double Y)>? off = OffsetPolyline(baseline, width);
            if (off is null) return null;
            path2 = off;
        }
        else if (alignment == 2)
        {
            path2 = new List<(double X, double Y)>(baseline);
            List<(double X, double Y)>? off = OffsetPolyline(baseline, -width);
            if (off is null) return null;
            path1 = off;
        }
        else
        {
            List<(double X, double Y)>? o1 = OffsetPolyline(baseline, -width * 0.5);
            List<(double X, double Y)>? o2 = OffsetPolyline(baseline, width * 0.5);
            if (o1 is null || o2 is null) return null;
            path1 = o1;
            path2 = o2;
        }

        // ExplodeOrDraw2d：两条侧曲线 + 开放时首-首/尾-尾两条连线。
        var sidePolys = new List<IReadOnlyList<(double X, double Y)>> { path1, path2 };
        var sideSegs = new List<IReadOnlyList<(double X, double Y)>>
        {
            new[] { path1[0], path2[0] },
            new[] { path1[^1], path2[^1] },
        };
        var pathPolys = new List<IReadOnlyList<(double X, double Y)>> { baseline };
        return new TchHandRailGeom(ver, polyOwn, own, style, polyFlags, alignment, flags,
            width, field208, field1f8, verts, pathPolys, sidePolys, sideSegs);
    }

    /// <summary>
    /// 侧向偏移：TGGeDirectionCurve::Offset @0x1c48cdc0 直线支路沿 angle(p1→p2) − π/2 平移 dist
    /// （正 = 行进方向右侧法向 (dy, −dx)/len）；拐点取相邻偏移段交点（miter）。
    /// </summary>
    private static List<(double X, double Y)>? OffsetPolyline(IReadOnlyList<(double X, double Y)> pts, double dist)
    {
        int n = pts.Count;
        if (n < 2) return null;
        var normals = new (double X, double Y)[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            double dx = pts[i + 1].X - pts[i].X, dy = pts[i + 1].Y - pts[i].Y;
            double len = Math.Sqrt((dx * dx) + (dy * dy));
            if (!(len > 1e-12)) return null;
            normals[i] = (dy / len * dist, -dx / len * dist);
        }
        var res = new List<(double X, double Y)>(n);
        for (int i = 0; i < n; i++)
        {
            double px, py;
            if (i == 0)
            {
                px = pts[0].X + normals[0].X;
                py = pts[0].Y + normals[0].Y;
            }
            else if (i == n - 1)
            {
                px = pts[n - 1].X + normals[n - 2].X;
                py = pts[n - 1].Y + normals[n - 2].Y;
            }
            else
            {
                double a0x = pts[i - 1].X + normals[i - 1].X, a0y = pts[i - 1].Y + normals[i - 1].Y;
                double a1x = pts[i].X + normals[i - 1].X, a1y = pts[i].Y + normals[i - 1].Y;
                double b0x = pts[i].X + normals[i].X, b0y = pts[i].Y + normals[i].Y;
                double b1x = pts[i + 1].X + normals[i].X, b1y = pts[i + 1].Y + normals[i].Y;
                double den = ((a1x - a0x) * (b1y - b0y)) - ((a1y - a0y) * (b1x - b0x));
                if (Math.Abs(den) < 1e-15)
                {
                    px = (a1x + b0x) * 0.5;
                    py = (a1y + b0y) * 0.5;
                }
                else
                {
                    double t = (((b0x - a0x) * (b1y - b0y)) - ((b0y - a0y) * (b1x - b0x))) / den;
                    px = a0x + ((a1x - a0x) * t);
                    py = a0y + ((a1y - a0y) * t);
                }
            }
            if (!double.IsFinite(px) || !double.IsFinite(py)) return null;
            res.Add((px, py));
        }
        return res;
    }

    /// <summary>Compress(true) 的相邻重复点去重（按分量差 &lt; 0.001）。</summary>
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

    private static bool Near3D((double X, double Y, double Z, double Bulge) a, (double X, double Y, double Z, double Bulge) b) =>
        Math.Abs(a.X - b.X) < Tol && Math.Abs(a.Y - b.Y) < Tol && Math.Abs(a.Z - b.Z) < Tol;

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
