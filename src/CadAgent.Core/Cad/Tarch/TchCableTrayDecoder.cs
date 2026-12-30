// TCH_CABLETRY（TDbECabletry，父类 TDbPipeBase/TDbInterfacesObj/TDbCurveEntity）结构化解码 + TEImpCabletry 2D 几何重建。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-cabletray-design.md §2（tch_pipebase.arx SHA 6be394e3…）
//   - TDbECabletry::dwgInFields @0x18002ee90：TDbPipeBase::dwgInFields @0x1800736b0 →
//     TDbInterfacesObj::dwgInFields @0x18006cee0 → TDbCurveEntity/TEntityBase::DwgInFields @0x1c49bf40（tch_kernal）；
//     随后读 ushort ownVer：>1 → 0x12d；再 filer 状态收尾。
//   - TDbInterfacesObj::dwgInFields：ushort ifVer（>3 → 0x12d）；<2 legacy（==1 读 2 个硬指针，句柄流不占主位）；
//     ≥2 走 TgDataEncrypt 流（未观测 → fail-closed）。
//   - TDbPipeBase::dwgInFields：ushort pipeVer（≥5 → 0x12d）；<3 legacy（<2 另读 XDataMap；随后 int 边数 +
//     TDbExtentsEdge 列表 + int 软指针数）；≥3 走 TgDataEncrypt 流（未观测 → fail-closed）。
//   - TEntityBase::DwgInFields：ver u8（<12）；ver>1 d8、>2 d10、>3 tbf（bit0/bit1 读软指针计数，句柄流）、
//     >4 TEntityFields、>5 TDbXDataMap（XDataMap 键值在文本流/内联串）。
//   - TEImpCabletry::MakeCurves @0x1800fa630 / MakePolyCurve @0x1800fafc0：从 XDataMap 读 Start/End/B/H/Normal，
//     off = unit(rotateBy(End−Start, π/2, Normal))·(B/2)；矩形四角 End+off、End−off、Start−off、Start+off，
//     闭合 4 条边（Normal 平行 Z 分支；非 Z 法向分支未重建 → fail-closed）。
//   - GetCurvesInSide @0x1800f56f0：HasCenLine != 0 追加中心线、HaveClapboard&&ShowClapboard==1 追加桥架隔板线
//     （标本均为 0）；SegShow!=0 时分段标记 FUN_1800fbbf0 @0x1800fbbf0（标本 0）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchCableTrayGeom(
    int Version,
    int InterfacesVersion,
    int PipeVersion,
    int OwnVersion,
    double StartX,
    double StartY,
    double StartZ,
    double EndX,
    double EndY,
    double EndZ,
    double Width,
    double Height,
    double NormalX,
    double NormalY,
    double NormalZ,
    int Cover,
    int Style,
    int ShowCntLine,
    int HasCenLine,
    int HaveClapboard,
    int ShowClapboard,
    int SegShow,
    double SegLen,
    int LineColor,
    string Type,
    string CabletrayLayer,
    IReadOnlyList<(double X, double Y, double Z)> Corners,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> Edges);

public static class TchCableTrayDecoder
{
    private const int MaxStringLen = 4096;

    private readonly record struct MapEntry(
        long Type, long IntValue, double DoubleValue,
        (double X, double Y, double Z) Point, string Text);

    public static TchCableTrayGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            // TDbPipeBase 标本恒为 legacy ver=6（AC1018 内联串 / AC1027 文本流）；ver<5 无 XDataMap、≥7 未观测 → fail-closed。
            if (ver != 6) return null;

            double? d8 = TchPayloadCodec.ReadBitDouble(r);
            double? d10 = TchPayloadCodec.ReadBitDouble(r);
            if (d8 is null || d10 is null || !double.IsFinite(d8.Value) || !double.IsFinite(d10.Value))
                return null;
            if (r.ReadBits(8) is not ulong tbf || tbf != 0) return null;

            bool hasText = textStream is { Length: > 0 };
            TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
            string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
            if (!TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
            if (!ParseXDataMap(r, ReadStr, out Dictionary<string, MapEntry> map)) return null;

            // TDbInterfacesObj：legacy ifVer==1 读两个硬指针（句柄流，不占主位）；其余未观测 → fail-closed。
            long? ifVerRaw = r.ReadBitShort();
            if (ifVerRaw is not 1) return null;

            // TDbPipeBase：legacy pipeVer==2（<3 且 ≥2：无二次 XDataMap）。
            long? pipeVerRaw = r.ReadBitShort();
            if (pipeVerRaw is not 2) return null;
            long? edgesRaw = r.ReadBitLong();
            if (edgesRaw is not 0) return null;
            long? ptrsRaw = r.ReadBitLong();
            if (ptrsRaw is not 0) return null;

            // TDbECabletry ownVer：0/1 有效（>1 → 0x12d）。
            long? ownVerRaw = r.ReadBitShort();
            if (ownVerRaw is not (0 or 1)) return null;

            return Build(ver, 1, 2, (int)ownVerRaw.Value, map);
        }
        catch
        {
            return null;
        }
    }

    private static TchCableTrayGeom? Build(
        int ver, int ifVer, int pipeVer, int ownVer, Dictionary<string, MapEntry> map)
    {
        if (!TryGetPoint(map, "Start", out var start)) return null;
        if (!TryGetPoint(map, "End", out var end)) return null;
        if (!TryGetDouble(map, "B", required: true, out double width)) return null;
        if (!TryGetDouble(map, "H", required: false, out double height)) return null;
        if (!TryGetVector(map, "Normal$vector3d", "Normal", out var normalRaw)) return null;

        if (!Finite(start.X, start.Y, start.Z, end.X, end.Y, end.Z, width, height)) return null;
        if (!(width > 0)) return null;
        if (height < 0) return null;
        if (!Finite(normalRaw.X, normalRaw.Y, normalRaw.Z)) return null;

        double nLen = Math.Sqrt((normalRaw.X * normalRaw.X) + (normalRaw.Y * normalRaw.Y) + (normalRaw.Z * normalRaw.Z));
        if (!(nLen > 1e-12)) return null;
        double nx = normalRaw.X / nLen, ny = normalRaw.Y / nLen, nz = normalRaw.Z / nLen;
        // 仅重建 Normal 平行 +Z 的平面桥架分支；倾斜/竖直法向未观测 → fail-closed。
        if (Math.Abs(nx) > 1e-6 || Math.Abs(ny) > 1e-6 || nz < 0) return null;

        double vx = end.X - start.X, vy = end.Y - start.Y, vz = end.Z - start.Z;
        double len = Math.Sqrt((vx * vx) + (vy * vy) + (vz * vz));
        if (!(len > 1e-9)) return null;
        double ux = vx / len, uy = vy / len, uz = vz / len;
        // rotateBy(dir, +π/2, Normal)：cos=0, sin=1 → perp = Normal × dir + Normal·(Normal·dir)
        double cx = (ny * uz) - (nz * uy);
        double cy = (nz * ux) - (nx * uz);
        double cz = (nx * uy) - (ny * ux);
        double dot = (nx * ux) + (ny * uy) + (nz * uz);
        double ox = (cx + (nx * dot)) * (width * 0.5);
        double oy = (cy + (ny * dot)) * (width * 0.5);
        double oz = (cz + (nz * dot)) * (width * 0.5);
        if (!Finite(ox, oy, oz)) return null;

        (double X, double Y, double Z) p0 = (end.X + ox, end.Y + oy, end.Z + oz);
        (double X, double Y, double Z) p1 = (end.X - ox, end.Y - oy, end.Z - oz);
        (double X, double Y, double Z) p2 = (start.X - ox, start.Y - oy, start.Z - oz);
        (double X, double Y, double Z) p3 = (start.X + ox, start.Y + oy, start.Z + oz);
        var corners = new[] { p0, p1, p2, p3 };
        foreach (var c in corners)
            if (!Finite(c.X, c.Y, c.Z)) return null;

        var edges = new List<IReadOnlyList<(double X, double Y)>>(4)
        {
            new[] { (p0.X, p0.Y), (p1.X, p1.Y) },
            new[] { (p1.X, p1.Y), (p2.X, p2.Y) },
            new[] { (p2.X, p2.Y), (p3.X, p3.Y) },
            new[] { (p3.X, p3.Y), (p0.X, p0.Y) },
        };

        // —— 可选/未观测几何分支（任一命中即 fail-closed，不声称已支持）——
        if (map.ContainsKey("TCable")) return null;
        if (!TryGetInt(map, "HasCenLine", 0, out int hasCenLine) || hasCenLine != 0) return null;
        if (!TryGetInt(map, "ShowCntLine", -1, out int showCntLine) || showCntLine != 1) return null;
        if (!TryGetInt(map, "HaveClapboard", -1, out int haveClapboard) || haveClapboard != 0) return null;
        if (!TryGetInt(map, "ShowClapboard", -1, out int showClapboard) || showClapboard != 0) return null;
        if (!TryGetInt(map, "SegShow", 0, out int segShow) || segShow != 0) return null;
        double segLen = 2000.0; // FUN_1800fbbf0 缺省 2000（SegShow=0 时不生效）
        if (map.TryGetValue("SegLen", out MapEntry segLenEntry))
        {
            if (segLenEntry.Type != 5) return null;
            segLen = segLenEntry.DoubleValue;
        }
        if (!double.IsFinite(segLen) || segLen < 0) return null;
        if (!TryGetInt(map, "Cover", 1, out int cover) || cover is not (0 or 1)) return null;
        if (!TryGetInt(map, "Style", 0, out int style) || style != 0) return null;
        if (!TryGetString(map, "ClapboardData", out string? clapboardData)) return null;
        if (!string.IsNullOrEmpty(clapboardData)) return null;
        if (!TryGetString(map, "DXF", out string? dxf)) return null;
        if (dxf is not null && !string.Equals(dxf, "TCH_CABLETRY", StringComparison.Ordinal)) return null;
        if (!TryGetString(map, "Type", out string? type)) return null;
        if (!TryGetString(map, "Cabletray_Layer", out string? layerName)) return null;
        if (!TryGetInt(map, "LineColor", -1, out int lineColor)) return null;
        if (!TryGetDouble(map, "EdageWidth", required: false, out double edgeWidth)) return null;
        if (!double.IsFinite(edgeWidth)) return null;
        if (!TryGetDouble(map, "CenLineWidth", required: false, out double cenLineWidth)) return null;
        if (!double.IsFinite(cenLineWidth)) return null;

        return new TchCableTrayGeom(ver, ifVer, pipeVer, ownVer,
            start.X, start.Y, start.Z, end.X, end.Y, end.Z,
            width, height, nx, ny, nz,
            cover, style, showCntLine, hasCenLine, haveClapboard, showClapboard,
            segShow, segLen, lineColor, type ?? "", layerName ?? "",
            corners, edges);
    }

    private static bool ParseXDataMap(
        TchBitReader r, Func<string?> readStr, out Dictionary<string, MapEntry> map)
    {
        map = new Dictionary<string, MapEntry>(StringComparer.Ordinal);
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
                {
                    long? v = r.ReadBitLong();
                    if (v is null) return false;
                    map[key] = new MapEntry(3, v.Value, 0, default, "");
                    break;
                }
                case 5:
                {
                    double? v = TchPayloadCodec.ReadBitDouble(r);
                    if (v is null || !double.IsFinite(v.Value)) return false;
                    map[key] = new MapEntry(5, 0, v.Value, default, "");
                    break;
                }
                case 8:
                case 0x4009:
                {
                    string? s = readStr();
                    if (s is null) return false;
                    map[key] = new MapEntry(ty.Value, 0, 0, default, s);
                    break;
                }
                case 0x13:
                case 0x15:
                    // AcDbSoftPointerId / AcDbHardPointerId：句柄流，不占主/文本流消费位。
                    map[key] = new MapEntry(ty.Value, 0, 0, default, "");
                    break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                {
                    double? x = TchPayloadCodec.ReadBitDouble(r);
                    double? y = TchPayloadCodec.ReadBitDouble(r);
                    double? z = TchPayloadCodec.ReadBitDouble(r);
                    if (x is null || y is null || z is null) return false;
                    if (!Finite(x.Value, y.Value, z.Value)) return false;
                    map[key] = new MapEntry(ty.Value, 0, 0, (x.Value, y.Value, z.Value), "");
                    break;
                }
                default:
                    return false;
            }
        }
    }

    private static bool TryGetPoint(
        Dictionary<string, MapEntry> map, string key, out (double X, double Y, double Z) p)
    {
        p = default;
        if (!map.TryGetValue(key, out MapEntry e)) return false;
        if (e.Type is not (0x4005 or 0x4006)) return false;
        p = e.Point;
        return true;
    }

    private static bool TryGetVector(
        Dictionary<string, MapEntry> map, string key, string fallbackKey,
        out (double X, double Y, double Z) v)
    {
        v = default;
        MapEntry e;
        if (!map.TryGetValue(key, out e) && !map.TryGetValue(fallbackKey, out e)) return false;
        if (e.Type is not (0x4007 or 0x4008)) return false;
        v = e.Point;
        return true;
    }

    private static bool TryGetDouble(
        Dictionary<string, MapEntry> map, string key, bool required, out double value)
    {
        value = 0;
        if (!map.TryGetValue(key, out MapEntry e))
            return !required;
        if (e.Type != 5) return false;
        value = e.DoubleValue;
        return true;
    }

    private static bool TryGetInt(
        Dictionary<string, MapEntry> map, string key, int defaultValue, out int value)
    {
        value = defaultValue;
        if (!map.TryGetValue(key, out MapEntry e)) return true;
        if (e.Type != 3) return false;
        if (e.IntValue < int.MinValue || e.IntValue > int.MaxValue) return false;
        value = (int)e.IntValue;
        return true;
    }

    private static bool TryGetString(
        Dictionary<string, MapEntry> map, string key, out string? value)
    {
        value = null;
        if (!map.TryGetValue(key, out MapEntry e)) return true;
        if (e.Type is not (8 or 0x4009)) return false;
        if (e.Text.Length > MaxStringLen) return false;
        value = e.Text;
        return true;
    }

    private static bool Finite(params double[] values)
    {
        foreach (double v in values) if (!double.IsFinite(v)) return false;
        return true;
    }
}
