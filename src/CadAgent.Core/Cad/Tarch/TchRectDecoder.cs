// TCH_RECT（TDbRect，父类 TDbCurveEntity/TDbEntity/TEntityBase）结构化解码 + 2D 矩形轮廓。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-watertank-rect-design.md §2（tch_kernal.arx SHA 0983e339…）
//   - TDbRect::dwgInFields @0x1c309680：TDbCurveEntity::dwgInFields @0x1c4a2f40（AcDbEntity +
//     TEntityBase::DwgInFields @0x1c49bf40）→ byte ownVer（>3 → 0x12d）；ownVer<3 legacy：
//     ushort RectFlag(+0x150，BitShort) → Point3d center(+0x158) → double rotation(+0x170) →
//     double width(+0x178) → double height(+0x180) → double elevation(+0x188) → Vector3d normal(+0x190) →
//     ownVer>=2: byte BasePosition(+0x1a8)；ownVer==3 stream（TgDataEncrypt）未观测 → fail-closed。
//   - TDbRect::dwgOutFields @0x1c309890：镜像（saveVer<16 写 ownVer=2，saveVer>15 写 3；字段序同读）。
//   - TDbRect::GetRectFlag @0x1c0813e0 = +0x150；TDbRect::GetBaseFlag @0x1c0b0dd0 = +0x1a8；
//     TDbRect::TDbRect @0x1c307b90 缺省全 0、normal=(0,0,1)。
//   - 角点：GetLowLeft @0x1c3088a0 / GetLowRight @0x1c3089c0 / GetUpRight @0x1c309120 /
//     GetUpLeft @0x1c309000：a = atan(height/width)（width<eps 且 height>=eps → π/2；两者均<eps → 中心点），
//     r = sqrt(width²+height²)/2，acutPolar(center, rot±… , r)：
//     LowLeft=rot+π+a、LowRight=rot-a、UpRight=rot+a、UpLeft=rot+π-a。
//   - ExplodeOrDraw2d @0x1c308230：width/height < TchGeLib::Tasd1hshd1dhsj123（1e-3）→ 不绘制；
//     四角点经 acedTrans（FUN_1c137b30，OCS normal +0x190 → WCS）后 AppendNode 为闭合多边形；
//     RectFlag 1/2/3 追加对角线（LowLeft–UpRight 与/或 UpLeft–LowRight）。
//   - GetPolyline @0x1c308c20：闭合矩形四角顺序 LowLeft→LowRight→UpRight→UpLeft。
//   - 观测容器（elec-tdbe-01 1 实例，AC1018 内联）：ver=6、d8=100、d10=0、tbf=1（bit0 软指针计数 0）、
//     TEntityFields=0、XDataMap 空（内联 BEGIN/END 串）、ownVer=2、RectFlag=0、center=(-167565.30,230685.79,0)、
//     rotation=0、width=18995.1346、height=54700.9406、elevation=0、normal=(0,0,1)、BasePosition=0。
//     其它 ver/ownVer/RectFlag 未观测值/非 (0,0,1) 法向/non-empty XDataMap/文本流容器 → fail-closed。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchRectGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int TbfFlags,
    int OwnerVersion,
    int RectFlag,
    double CenterX,
    double CenterY,
    double CenterZ,
    double RotationRad,
    double Width,
    double Height,
    double Elevation,
    double NormalX,
    double NormalY,
    double NormalZ,
    int BasePosition,
    IReadOnlyList<(double X, double Y)> Outline,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> Diagonals);

public static class TchRectDecoder
{
    /// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（与 handrail/path array 同源阈值）。</summary>
    private const double Tol = 1e-3;
    private const double NormalTol = 1e-6;

    public static TchRectGeom? Decode(byte[]? main, byte[]? textStream = null, byte[]? handleStream = null)
    {
        if (main is null || main.Length == 0) return null;
        // 观测容器为 AC1018 内联类数据（textStream 为 null）；文本流容器未观测 → fail-closed。
        if (textStream is { Length: > 0 }) return null;
        try
        {
            var r = new TchBitReader(main);
            if (r.ReadBits(8) is not 6UL) return null;

            double? d8 = ReadStrict(r);
            double? d10 = ReadStrict(r);
            if (d8 is null || d10 is null || !Finite(d8.Value, d10.Value)) return null;

            // TEntityBase legacy ver=6：tbf 观测恒 1（bit0 列表，计数 0）；entityFields 恒 0；空 XDataMap。
            if (r.ReadBits(8) is not 1UL) return null;
            if (r.ReadBits(8) is not 0UL) return null;
            if (r.ReadBitLong() is not 0) return null;
            if (!ReadEmptyXDataMap(r)) return null;

            // TDbRect own：仅观测 legacy ownVer==2（带 BasePosition 字节）；0/1/3 stream 未观测 → fail-closed。
            if (r.ReadBits(8) is not 2UL) return null;
            if (r.ReadBitShort() is not long flagRaw || flagRaw < 0 || flagRaw > 3) return null;

            if (!TryPoint(r, out var center)) return null;
            double? rot = ReadStrict(r);
            double? width = ReadStrict(r);
            double? height = ReadStrict(r);
            double? elev = ReadStrict(r);
            if (rot is null || width is null || height is null || elev is null) return null;
            if (!Finite(rot.Value, width.Value, height.Value, elev.Value)) return null;

            if (!TryPoint(r, out var normal)) return null;
            if (!Finite(normal.X, normal.Y, normal.Z)) return null;
            // 仅重建法向平行 +Z 的平面（ExplodeOrDraw2d 的 acedTrans OCS→WCS 退化为恒等）；其它平面未观测。
            if (Math.Abs(normal.X) > NormalTol || Math.Abs(normal.Y) > NormalTol
                || Math.Abs(normal.Z - 1.0) > NormalTol)
                return null;

            // +0x1a8 BasePosition：标本恒 0（TDbRect 构造缺省 0）；其它枚举值未观测 → fail-closed。
            if (r.ReadBits(8) is not 0UL) return null;

            if (!Finite(center.X, center.Y, center.Z)) return null;
            if (width.Value < Tol || height.Value < Tol) return null;

            var corners = Corners(center.X, center.Y, rot.Value, width.Value, height.Value);
            var diagonals = new List<IReadOnlyList<(double X, double Y)>>();
            int rectFlag = (int)flagRaw;
            if (rectFlag == 1 || rectFlag == 3)
                diagonals.Add(new[] { corners[0], corners[2] }); // LowLeft–UpRight
            if (rectFlag == 2 || rectFlag == 3)
                diagonals.Add(new[] { corners[3], corners[1] }); // UpLeft–LowRight

            return new TchRectGeom(
                6, d8.Value, d10.Value, 1, 2, rectFlag,
                center.X, center.Y, center.Z, rot.Value, width.Value, height.Value, elev.Value,
                normal.X, normal.Y, normal.Z, 0, corners, diagonals);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// TDbRect 四角（GetLowLeft/LowRight/UpRight/UpLeft @0x1c3088a0..0x1c309000）：顺序
    /// LowLeft, LowRight, UpRight, UpLeft；acutPolar 平面极坐标（2D x/y）。
    /// </summary>
    internal static (double X, double Y)[] Corners(
        double cx, double cy, double rotation, double width, double height)
    {
        double a;
        if (width < Tol)
        {
            if (height < Tol) return new[] { (cx, cy), (cx, cy), (cx, cy), (cx, cy) };
            a = Math.PI / 2.0;
        }
        else
        {
            a = Math.Atan(height / width);
        }
        double r = Math.Sqrt((height * height) + (width * width)) * 0.5;
        (double, double) Polar(double angle) =>
            (cx + (r * Math.Cos(angle)), cy + (r * Math.Sin(angle)));
        return new[]
        {
            Polar(rotation + Math.PI + a),
            Polar(rotation - a),
            Polar(rotation + a),
            Polar(rotation + Math.PI - a),
        };
    }

    // XDataMap：标本恒为空表（内联 BEGIN 后直接 END）；非空条目未观测 → fail-closed。
    private static bool ReadEmptyXDataMap(TchBitReader r)
    {
        string? begin = TchPayloadCodec.ReadInlineAnsi(r);
        if (begin is null || !begin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
            return false;
        string? next = TchPayloadCodec.ReadInlineAnsi(r);
        return next is not null && next.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal);
    }

    private static bool TryPoint(TchBitReader r, out (double X, double Y, double Z) p)
    {
        p = default;
        double? x = ReadStrict(r);
        double? y = ReadStrict(r);
        double? z = ReadStrict(r);
        if (x is null || y is null || z is null) return false;
        p = (x.Value, y.Value, z.Value);
        return true;
    }

    private static double? ReadStrict(TchBitReader r)
    {
        (double Value, byte Selector)? st = r.ReadBitDoubleStrict();
        return st is null ? null : st.Value.Value;
    }

    private static bool Finite(params double[] values)
    {
        foreach (double v in values) if (!double.IsFinite(v)) return false;
        return true;
    }
}
