// TCH_EFITTING（TDbEFitting，父类 TDbFittingBase/TDbInterfacesObj/TDbCurveEntity）结构化解码 + 2D 轮廓重建。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-efitting-design.md §2（tch_pipebase.arx SHA 6be394e3…）
//   - TDbEFitting::dwgInFields @0x1800303e0：TDbFittingBase::dwgInFields @0x18003d0d0 → ushort ownVer（>1 → 0x12d）。
//   - TDbFittingBase::dwgInFields：TDbInterfacesObj::dwgInFields @0x18006cee0 → ushort fittingVer（>3 → 0x12d）；
//     <3 legacy：硬指针（句柄流）→ impl->dwgInFields（int 边数=0 + int 软指针数=0）→ Thisid（<2）。
//   - TDbEFitting 2D 轮廓：XDataMap FitSrv=CabFit 经 TDbEImpFittingCreatorService 按 Runtime 造型：
//     Runtime=2（弯头）：TDbImpFitting shape @0x1800a2920 → MakeCurves @0x1800dc500 → Elbow=1 /
//       FUN_1800dc990 → XY 平面 FUN_1800ddd30（Corner=0 默认 7 段折线，P0..P6，P6→P0 闭合）。
//     Runtime=5（三通）：TDbImpFitting shape @0x180126cc0 → MakeCurves @0x1801613a0 → Tee=1 /
//       FUN_18012ec30 → XY 平面 FUN_18012edb0（Corner=0 默认 10 段折线，P0..P10，P10=P0）。
//   - 任一未观测分支（其它 Runtime/Tee/Elbow/Corner/平面/非正交 MajBr×MinBr/bTransFit=1 的非 v1 版本或其宽度键缺失/≤0 等）fail-closed 返回 null。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchEFittingGeom(
    int Version,
    int InterfacesVersion,
    int FittingVersion,
    int OwnVersion,
    int Runtime,
    int Kind, // 1=弯头（Runtime=2/Elbow=1），2=三通（Runtime=5/Tee=1）
    double MidX,
    double MidY,
    double MidZ,
    double MajX,
    double MajY,
    double MajZ,
    double MinX,
    double MinY,
    double MinZ,
    double MajNorX,
    double MajNorY,
    double MajNorZ,
    double MinNorX,
    double MinNorY,
    double MinNorZ,
    double L,
    double B,
    double H,
    double L1,
    double L2,
    int Cover,
    int Style,
    int ShowCntLine,
    int Corner,
    int Elbow,
    int Tee,
    int BTransFit,
    double Db3,
    double MajBrB,
    double MinBrB,
    int LineColor,
    string Type,
    string CabletrayLayer,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> Edges);

public static class TchEFittingDecoder
{
    private const int MaxStringLen = 4096;

    private readonly record struct MapEntry(
        long Type, long IntValue, double DoubleValue,
        (double X, double Y, double Z) Point, string Text);

    public static TchEFittingGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            // 标本恒为 legacy ver=6（AC1018 内联串 / AC1027 文本流）；其余未观测 → fail-closed。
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
            if (r.ReadBitShort() is not 1) return null;
            // TDbFittingBase：legacy fittingVer==2（<2 会写 Thisid，0/1 未观测 → fail-closed）。
            if (r.ReadBitShort() is not 2) return null;
            // impl->dwgInFields（legacy）：int 边数==0 + int 软指针数==0。
            if (r.ReadBitLong() is not 0) return null;
            if (r.ReadBitLong() is not 0) return null;
            // TDbEFitting ownVer：0/1 有效（>1 → 0x12d）。
            long? ownVerRaw = r.ReadBitShort();
            if (ownVerRaw is not (0 or 1)) return null;

            return Build(ver, 1, 2, (int)ownVerRaw.Value, map);
        }
        catch
        {
            return null;
        }
    }

    private static TchEFittingGeom? Build(
        int ver, int ifVer, int fittingVer, int ownVer, Dictionary<string, MapEntry> map)
    {
        if (!TryGetInt(map, "Runtime", -1, out int runtime)) return null;
        if (runtime is not (2 or 5)) return null;

        if (!TryGetPoint(map, "Mid", out var mid)) return null;
        if (!TryGetVector(map, "MajBr$vector3d", "MajBr", out var majRaw)) return null;
        if (!TryGetVector(map, "MinBr$vector3d", "MinBr", out var minRaw)) return null;
        if (!TryGetDouble(map, "B", required: true, out double b)) return null;
        if (!TryGetDouble(map, "H", required: false, out double h)) return null;
        if (!TryGetInt(map, "Cover", 0, out int cover)) return null;
        if (!TryGetInt(map, "Style", 0, out int style)) return null;
        if (!TryGetInt(map, "ShowCntLine", -1, out int showCntLine)) return null;
        if (!TryGetInt(map, "Corner", -1, out int corner)) return null;
        if (!TryGetInt(map, "HasCenLine", 0, out int hasCenLine)) return null;
        if (!TryGetInt(map, "LineColor", -1, out int lineColor)) return null;
        if (!TryGetString(map, "FitSrv", out string? fitSrv)) return null;
        if (!TryGetString(map, "Type", out string? type)) return null;
        if (!TryGetString(map, "Cabletray_Layer", out string? layerName)) return null;

        if (!Finite(mid.X, mid.Y, mid.Z, majRaw.X, majRaw.Y, majRaw.Z, minRaw.X, minRaw.Y, minRaw.Z))
            return null;
        if (!Finite(b, h)) return null;
        if (!(b > 0) || h < 0) return null;

        // FitSrv 必须是 CabFit（其它服务未观测 → fail-closed）。
        if (!string.Equals(fitSrv, "CabFit", StringComparison.Ordinal)) return null;
        // 仅重建 Corner==0 默认折线；Corner 1..4 走独立圆角/倒角分支，未重建 → fail-closed。
        if (corner != 0) return null;
        // ShowCntLine==0 会追加中心线（vtable+0x250）；标本恒为 1 → 其余 fail-closed。
        if (showCntLine != 1) return null;
        if (hasCenLine != 0) return null;
        if (!TryGetInt(map, "HaveClapboard", 0, out int haveClapboard) || haveClapboard != 0) return null;
        if (!TryGetInt(map, "ShowClapboard", 0, out int showClapboard) || showClapboard != 0) return null;
        if (!TryGetString(map, "ClapboardData", out string? clapboardData) || !string.IsNullOrEmpty(clapboardData))
            return null;
        if (!TryGetString(map, "ClapboardData2", out string? clapboardData2) || !string.IsNullOrEmpty(clapboardData2))
            return null;
        if (!TryGetInt(map, "EAppType", -1, out int appType) || appType == 3) return null;
        if (cover is not (0 or 1)) return null;
        if (style != 0) return null;

        double majLen = Math.Sqrt((majRaw.X * majRaw.X) + (majRaw.Y * majRaw.Y) + (majRaw.Z * majRaw.Z));
        double minLen = Math.Sqrt((minRaw.X * minRaw.X) + (minRaw.Y * minRaw.Y) + (minRaw.Z * minRaw.Z));
        if (!(majLen > 1e-12) || !(minLen > 1e-12)) return null;
        (double X, double Y, double Z) u = (majRaw.X / majLen, majRaw.Y / majLen, majRaw.Z / majLen);
        (double X, double Y, double Z) v = (minRaw.X / minLen, minRaw.Y / minLen, minRaw.Z / minLen);
        var n = Cross(u, v);
        double nLen = Math.Sqrt((n.X * n.X) + (n.Y * n.Y) + (n.Z * n.Z));
        if (!(nLen > 1e-9)) return null; // 平行（退化）不构成 T 形/弯头平面
        // u/v 已归一化 ⇒ |n| = sinθ；RotateBy 要求单位轴（|n|==1）。非正交 MajBr/MinBr 无标本，
        // 旋转公式在 |n|≠1 时的原生行为未验证 → fail-closed（strategy：拒绝而非隐式归一化）。
        if (Math.Abs(nLen - 1.0) > 1e-6) return null;
        if (Math.Abs(n.X / nLen) > 1e-6 || Math.Abs(n.Y / nLen) > 1e-6) return null; // 仅 XY 平面分支重建

        // MajNor / MinNor / Normal 可选元数据：出现则须为有限向量（披露，不消费）。
        if (!TryGetOptionalVector(map, "MajNor$vector3d", "MajNor", out var majNor)) return null;
        if (!TryGetOptionalVector(map, "MinNor$vector3d", "MinNor", out var minNor)) return null;
        if (!Finite(majNor.X, majNor.Y, majNor.Z, minNor.X, minNor.Y, minNor.Z)) return null;
        if (map.ContainsKey("Normal$vector3d") || map.ContainsKey("Normal"))
        {
            if (!TryGetVector(map, "Normal$vector3d", "Normal", out var normal) ||
                !Finite(normal.X, normal.Y, normal.Z))
                return null;
        }

        if (runtime == 2)
        {
            // —— Runtime=2：TDbImpFitting（弯头，Elbow=1）——
            if (!TryGetInt(map, "Elbow", -1, out int elbow) || elbow != 1) return null;
            if (!TryGetInt(map, "bTransFit", 0, out int bTransFit) || bTransFit != 0) return null;
            if (map.ContainsKey("Tee")) return null;
            if (!TryGetDouble(map, "L", required: true, out double l)) return null;
            if (!Finite(l) || !(l > 0)) return null;

            double hw = b * 0.5;
            double d = l - hw;
            (double X, double Y, double Z) conn1 = (mid.X - (u.X * d), mid.Y - (u.Y * d), mid.Z - (u.Z * d));
            (double X, double Y, double Z) conn2 = (mid.X + (v.X * d), mid.Y + (v.Y * d), mid.Z + (v.Z * d));
            (double X, double Y, double Z) dirA = RotateBy(u, n, -Math.PI / 2);
            (double X, double Y, double Z) dirB = RotateBy(v, n, -Math.PI / 2);

            (double X, double Y, double Z) p0 = Offset(conn1, dirA, hw);
            (double X, double Y, double Z) p6 = Offset(p0, dirA, -b);
            (double X, double Y, double Z) p2 = Offset(conn2, dirB, hw);
            (double X, double Y, double Z) p3 = Offset(conn2, dirB, -hw);
            var p1 = IntersectLines(p0, u, p2, v);
            if (p1 is null) return null;
            double cut = (l - b) * 0.5;
            if (!Finite(cut)) return null;
            (double X, double Y, double Z) p4 = Offset(p3, v, -cut);
            (double X, double Y, double Z) p5 = Offset(p6, u, cut);

            var pts = new[] { p0, p1.Value, p2, p3, p4, p5, p6 };
            if (pts.Any(p => !Finite(p.X, p.Y, p.Z))) return null;
            var edges = new List<IReadOnlyList<(double X, double Y)>>(7);
            for (int i = 0; i < 7; i++)
            {
                var a = pts[i];
                var c = pts[(i + 1) % 7];
                edges.Add(new[] { (a.X, a.Y), (c.X, c.Y) });
            }

            return new TchEFittingGeom(ver, ifVer, fittingVer, ownVer, runtime, 1,
                mid.X, mid.Y, mid.Z, u.X, u.Y, u.Z, v.X, v.Y, v.Z,
                majNor.X, majNor.Y, majNor.Z, minNor.X, minNor.Y, minNor.Z,
                l, b, h, 0, 0, cover, style, showCntLine, corner, elbow, 0, bTransFit,
                0, 0, 0, lineColor, type ?? "", layerName ?? "", edges);
        }

        // —— Runtime=5：TDbImpFitting（三通，Tee=1）——
        if (!TryGetInt(map, "Tee", -1, out int tee) || tee != 1) return null;
        if (!TryGetInt(map, "InclineFit", 0, out int inclineFit) || inclineFit != 0) return null;
        if (!TryGetInt(map, "bTransFit", 0, out int btf) || btf is not (0 or 1)) return null;
        if (map.ContainsKey("Elbow")) return null;
        if (!TryGetDouble(map, "L1", required: true, out double l1)) return null;
        if (!TryGetDouble(map, "L2", required: true, out double l2)) return null;
        if (!Finite(l1, l2) || !(l1 > 0) || !(l2 > 0)) return null;

        double db3, majBrB, minBrB;
        double cutUnit; // XMM7
        if (btf == 0)
        {
            // 旧路径：宽度取 B；标本 btf=0 不含 db3/MajBrB/MinBrB 键。
            db3 = b;
            majBrB = b;
            minBrB = b;
            cutUnit = (l1 - b) * 0.25;
        }
        else
        {
            // bTransFit=1：依赖 EFittingVer（GetVersion 解析）==1 分支。
            // 三个宽度键必须存在、有限且严格 > 0；缺失/非正会导致零宽退化轮廓 → fail-closed。
            if (!TryGetInt(map, "EFittingVer", -1, out int efVer) || efVer != 1) return null;
            if (!TryGetDouble(map, "db3", required: true, out db3)) return null;
            if (!TryGetDouble(map, "MajBrB", required: true, out majBrB)) return null;
            if (!TryGetDouble(map, "MinBrB", required: true, out minBrB)) return null;
            if (!Finite(db3, majBrB, minBrB)) return null;
            if (!(db3 > 0) || !(majBrB > 0) || !(minBrB > 0)) return null;
            double t3 = (db3 + majBrB) * 0.25;
            double scale = majBrB > minBrB ? majBrB : minBrB;
            if (scale <= t3) scale = t3;
            cutUnit = (l1 - scale) * 0.25;
        }
        if (!Finite(cutUnit)) return null;

        double hh = b * 0.5;
        (double X, double Y, double Z) c1 = (mid.X - (u.X * (l1 * 0.5)), mid.Y - (u.Y * (l1 * 0.5)), mid.Z - (u.Z * (l1 * 0.5)));
        (double X, double Y, double Z) c3 = (mid.X + (v.X * (l2 - hh)), mid.Y + (v.Y * (l2 - hh)), mid.Z + (v.Z * (l2 - hh)));

        (double X, double Y, double Z) P0 = Offset(c1, v, -hh);
        (double X, double Y, double Z) P9 = Offset(c1, v, hh);
        (double X, double Y, double Z) P1 = Offset(P0, u, l1);
        (double X, double Y, double Z) P2 = Offset(P1, v, b);
        if (db3 != b && db3 != 0.0)
        {
            P0 = Offset(c1, v, -(db3 * 0.5));
            P9 = Offset(c1, v, db3 * 0.5);
        }
        (double X, double Y, double Z) P3 = Offset(P2, u, cutUnit);
        (double X, double Y, double Z) P8 = Offset(P9, u, cutUnit);
        (double X, double Y, double Z) P6 = Offset(c3, u, -hh);
        (double X, double Y, double Z) P5 = Offset(P6, u, b);
        (double X, double Y, double Z) P4, P7;
        if (btf == 0)
        {
            double sc = l2 - b - cutUnit;
            if (!Finite(sc)) return null;
            P7 = Offset(P6, v, sc);
            P4 = Offset(P5, v, sc);
        }
        else
        {
            P6 = Offset(c3, u, -(minBrB * 0.5));
            P5 = Offset(P6, u, minBrB);
            double sc = l2 - ((db3 + majBrB) * 0.5) - cutUnit;
            if (!Finite(sc)) return null;
            P7 = Offset(P6, v, sc);
            P4 = Offset(P5, v, sc);
        }
        (double X, double Y, double Z) P10 = P0;
        var arr = new[] { P0, P1, P2, P3, P4, P5, P6, P7, P8, P9, P10 };
        if (arr.Any(p => !Finite(p.X, p.Y, p.Z))) return null;
        var teeEdges = new List<IReadOnlyList<(double X, double Y)>>(10);
        for (int i = 0; i < 10; i++)
        {
            var a = arr[i];
            var c = arr[i + 1];
            teeEdges.Add(new[] { (a.X, a.Y), (c.X, c.Y) });
        }

        return new TchEFittingGeom(ver, ifVer, fittingVer, ownVer, runtime, 2,
            mid.X, mid.Y, mid.Z, u.X, u.Y, u.Z, v.X, v.Y, v.Z,
            majNor.X, majNor.Y, majNor.Z, minNor.X, minNor.Y, minNor.Z,
            0, b, h, l1, l2, cover, style, showCntLine, corner, 0, tee, btf,
            db3, majBrB, minBrB, lineColor, type ?? "", layerName ?? "", teeEdges);
    }

    private static (double X, double Y, double Z) Cross(
        (double X, double Y, double Z) a, (double X, double Y, double Z) b)
        => ((a.Y * b.Z) - (a.Z * b.Y), (a.Z * b.X) - (a.X * b.Z), (a.X * b.Y) - (a.Y * b.X));

    // Rodrigues 旋转（axis 为单位向量）。
    private static (double X, double Y, double Z) RotateBy(
        (double X, double Y, double Z) vec, (double X, double Y, double Z) axis, double angle)
    {
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        var c = Cross(axis, vec);
        double dot = (axis.X * vec.X) + (axis.Y * vec.Y) + (axis.Z * vec.Z);
        return (
            (vec.X * cos) + (c.X * sin) + (axis.X * dot * (1 - cos)),
            (vec.Y * cos) + (c.Y * sin) + (axis.Y * dot * (1 - cos)),
            (vec.Z * cos) + (c.Z * sin) + (axis.Z * dot * (1 - cos)));
    }

    private static (double X, double Y, double Z) Offset(
        (double X, double Y, double Z) p, (double X, double Y, double Z) dir, double scale)
        => (p.X + (dir.X * scale), p.Y + (dir.Y * scale), p.Z + (dir.Z * scale));

    // 平面内两直线交点：p + t·d1 与 q + s·d2。
    private static (double X, double Y, double Z)? IntersectLines(
        (double X, double Y, double Z) p, (double X, double Y, double Z) d1,
        (double X, double Y, double Z) q, (double X, double Y, double Z) d2)
    {
        var n = Cross(d1, d2);
        double nz = n.Z;
        if (Math.Abs(nz) < 1e-12) return null;
        double qpx = q.X - p.X, qpy = q.Y - p.Y;
        double t = ((qpx * d2.Y) - (qpy * d2.X)) / nz;
        if (!double.IsFinite(t)) return null;
        return (p.X + (d1.X * t), p.Y + (d1.Y * t), p.Z + (d1.Z * t));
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

    private static bool TryGetOptionalVector(
        Dictionary<string, MapEntry> map, string key, string fallbackKey,
        out (double X, double Y, double Z) v)
    {
        v = default;
        MapEntry e;
        if (!map.TryGetValue(key, out e) && !map.TryGetValue(fallbackKey, out e)) return true;
        if (e.Type is not (0x4007 or 0x4008)) return false;
        v = e.Point;
        return true;
    }

    private static bool TryGetDouble(
        Dictionary<string, MapEntry> map, string key, bool required, out double value)
    {
        value = 0;
        if (!map.TryGetValue(key, out MapEntry e)) return !required;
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
