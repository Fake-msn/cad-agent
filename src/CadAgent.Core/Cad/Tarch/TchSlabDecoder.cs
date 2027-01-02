// TCH_SLAB（TDbSlab 平板）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-29-tch-slab-design.md §2
//   - TDbSlab::dwgInFields（V10 @0x1c311020）：先 TDbCurveEntity::dwgInFields（AcDbEntity + TEntityBase），
//     再 own 闸（<4 继续）：
//     own<3：主流直读 双精度板厚(+0x220) → BitLong 可见性位图(+0x228，GetVisibilityAt: 位=1 隐藏)
//       → 双精度标高 → ReadPoly2D 主边界(+0x150) → BitShort 孔数 → 循环 ReadPoly2D 孔
//       → own>=2 时 3×BitDouble 法向(+0x248)，own<2 默认 (0,0,1)；
//     own==3：TDReadItem 文本流加密分支（5 标本未观测，fail-closed）。
//   - 几何（ExplodeOrDraw2d @0x1c30d660）：法向 == (0,0,1) 且非块内/非空间视图时绘制主边界与孔折线
//     （GetVisibilityAt 过滤隐藏段；T20b24 XData 命中才额外生成 ANSI31 填充）。本切片 2D 足迹渲染主边界+孔闭合折线；
//     非 (0,0,1) 法向、非零可见性位图、XData 图案填充与 3D 路径未实现（fail-closed/披露）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchSlabPoly(
    int Flags,
    bool Closed,
    IReadOnlyList<(double X, double Y, double Bulge)> Vertices,
    IReadOnlyList<(double X, double Y)> Outline);

public sealed record TchSlabGeom(
    int Version,
    int OwnVersion,
    double Thickness,
    uint VisibilityMask,
    double Elevation,
    double NormalX,
    double NormalY,
    double NormalZ,
    TchSlabPoly Outer,
    IReadOnlyList<TchSlabPoly> Holes);

public static class TchSlabDecoder
{
    // 作用：法向 == (0,0,1) 判定容差；量纲：无量纲（单位向量分量，文件 3×BitDouble 原值）；1e-9 允许写入侧浮点误差、仍把非默认法向 fail-closed——来源：工程估计（本仓切片口径，无上游地址/实测校准）。
    private const double NormalTolerance = 1e-9;
    private const int ArcSegments = 16;
    private const int MaxPolyCount = 1024;
    private const int MaxHoleCount = 1024;

    public static TchSlabGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            // 标本仅 legacy AC1018 ver=5；stream ver 10/11 与 ver<1/>6 未观测，fail-closed。
            if (ver < 1 || ver > 6) return null;
            return DecodeLegacy(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    private static TchSlabGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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
            if ((tbf & 1) != 0 && r.ReadBits(8) is not 0UL) return null;
            if ((tbf & 2) != 0 && r.ReadBits(8) is not 0UL) return null;
        }
        bool hasText = textStream is { Length: > 0 };
        TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw > 2) return null;
        int own = (int)ownRaw;

        double thickness = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        if (!double.IsFinite(thickness)) return null;
        if (r.ReadBitLong() is not long maskRaw) return null;
        uint visibilityMask = unchecked((uint)maskRaw);
        double elevation = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
        if (!double.IsFinite(elevation)) return null;

        TchSlabPoly? outer = ReadPoly(r);
        if (outer is null) return null;
        // 孔拓扑：**本切片显式不做校验**（与 TchSpaceDecoder.Build 的「严格在 outer 内 + 边不交 +
        // 孔间不交/不嵌套」守卫不同）。孔按原始拓扑原样保留并被渲染成独立闭合折线，
        // 因此孔可能越界 / 跨边界 / 重叠 / 嵌套。该决策由
        // TchSlabDecoderTests.Decode_LegacyV5_HoleOutsideOuter_IsKeptAsIs 钉住；
        // 若将来要对齐 TCH_SPACE 口径，需复用 HolesTopologyValid 并补 fail-closed 用例。
        if (r.ReadBitShort() is not long holeCountRaw || holeCountRaw < 0 || holeCountRaw > MaxHoleCount)
            return null;
        var holes = new List<TchSlabPoly>((int)holeCountRaw);
        for (long i = 0; i < holeCountRaw; i++)
        {
            TchSlabPoly? h = ReadPoly(r);
            if (h is null) return null;
            holes.Add(h);
        }

        double nx = 0.0, ny = 0.0, nz = 1.0;
        if (own >= 2)
        {
            nx = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            ny = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            nz = TchPayloadCodec.ReadBitDouble(r) ?? double.NaN;
            if (!double.IsFinite(nx) || !double.IsFinite(ny) || !double.IsFinite(nz)) return null;
        }
        // 非默认法向走 ExplodeOrDraw3d 路径；非零可见性位图会按段隐藏（本切片未渲染隐藏段语义），均 fail-closed。
        if (Math.Abs(nx) > NormalTolerance || Math.Abs(ny) > NormalTolerance || Math.Abs(nz - 1.0) > NormalTolerance)
            return null;
        if (visibilityMask != 0) return null;

        return new TchSlabGeom(ver, own, thickness, visibilityMask, elevation, nx, ny, nz, outer, holes);
    }

    private static TchSlabPoly? ReadPoly(TchBitReader r)
    {
        if (r.ReadBits(8) is not ulong flagsRaw) return null;
        if (r.ReadBitShort() is not long count || count < 3 || count > MaxPolyCount) return null;
        var verts = new List<(double X, double Y, double Bulge)>((int)count);
        var outlineVerts = new List<TchOutlineVertex>((int)count);
        for (long i = 0; i < count; i++)
        {
            double? x = r.ReadRawDouble();
            double? y = r.ReadRawDouble();
            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (x is null || y is null || bulge is null) return null;
            if (!double.IsFinite(x.Value) || !double.IsFinite(y.Value) || !double.IsFinite(bulge.Value))
                return null;
            verts.Add((x.Value, y.Value, bulge.Value));
            outlineVerts.Add(new TchOutlineVertex(x.Value, y.Value, bulge.Value));
        }
        bool closed = (flagsRaw & 1) != 0;
        if (!closed && verts[^1].Bulge != 0.0) return null;
        var outline = TchPointScan.TessellateOutline(new TchOutline
        {
            Flags = (byte)(flagsRaw & 0xFF),
            Vertices = outlineVerts,
        }, ArcSegments);
        if (outline.Count < 3) return null;
        foreach (var p in outline)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        }
        return new TchSlabPoly((int)flagsRaw, closed, verts, outline);
    }
}
