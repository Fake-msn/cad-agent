// TCH_WATERTANK（TDbWaterTank，父类 TDbEntity/TEntityBase）结构化解码 + 平面主矩形（DrawPlan 观测支路）。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-watertank-rect-design.md §2（tch_pipewire.arx SHA 9c76830b…，
//   TEntityBase/TDbEntity 公共头在 tch_kernal.arx SHA 0983e339…）
//   - TDbWaterTank::dwgInFields @0x1c159930：TDbEntity::dwgInFields @0x1c4a2f40（AcDbEntity +
//     TEntityBase::DwgInFields @0x1c49bf40）→ byte ownVer（>3 → 0x12d）；ownVer<3 legacy：
//     7×Point3d(+0x150/+0x168/+0x180/+0x198/+0x1b0/+0x1c8/+0x1e0) → bool +0x1f8 → bool +0x1fc →
//     4×byte(+0x200..+0x203) → 12×double(+0x208..+0x260) → 2×硬指针(+0x268/+0x270，句柄流) →
//     ownVer>=2：bool +0x278 → byte +0x27c → Point3d +0x280 → 字符串 +0x298（FUN_1c026e70 读串）；
//     ownVer==3 stream（TgDataEncrypt）未观测 → fail-closed。
//   - TDbWaterTank::dwgOutFields @0x1c159f90：镜像（saveVer<16 写 ownVer=2；saveVer==7 写 1；字段序同读）。
//   - TDbWaterTank::ExplodeOrDraw2d @0x1c157990：按 Shape(+0x200) 1/0/2 与 ShowType(+0x201) 0/1/2 分派
//     DrawPlan/DrawMainSect/DrawLeftSect/圆形支路；标本 Shape=1、ShowType=0 → DrawPlan @0x1c155a60。
//   - TDbWaterTank::DrawPlan @0x1c155a60 主线：主矩形 TDbRect = 中心 +0x150、旋转 +0x240、
//     宽 +0x230×1000、高 +0x238×1000（ExplodeOrDraw2d 四角闭合多边形）；NeedHole(+0x1f8) 且 !+0x278 时
//     孔矩形 TDbRect = 中心 +0x168、旋转 +0x240、宽=高 +0x218×1000。
//   - 观测容器（arch-s3 1 实例，AC1018 内联）：ver=5、d8=100、d10=0、tbf=0、TEntityFields 2 条
//     （SLEEPER_LEN=2.1、TANK_ELEV=0.0，均 type=200 double）、ownVer=2、7 点（前两点非零，余 0）、
//     bool 1/1、bytes 1/0/9/1、12 doubles、句柄 0x5C46/0x5C47、bool(+0x278)=0、byte(+0x27c)=0xFF、
//     Point3d(+0x280)=0、串(+0x298) 空。类数据尾部含 AC1018 捕获残留位（与 path array/rect 同源），不消费。
//   - 其它 ver/ownVer/Shape/ShowType/非空文本流/非 200 的 TEntityField 类型/+0x278 圆形孔支路 → fail-closed。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchWaterTankGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int TbfFlags,
    IReadOnlyList<(string Name, double Value)> EntityFields,
    int OwnerVersion,
    (double X, double Y, double Z) Location,
    (double X, double Y, double Z) Point168,
    (double X, double Y, double Z) Point180,
    (double X, double Y, double Z) Point198,
    (double X, double Y, double Z) Point1B0,
    (double X, double Y, double Z) Point1C8,
    (double X, double Y, double Z) Point1E0,
    bool NeedHoleFlag1F8,
    bool Flag1FC,
    int Shape,
    int ShowType,
    int Field202,
    int Field203,
    double Field208,
    double Field210,
    double Field218,
    double Field220,
    double Field228,
    double Field230,
    double Field238,
    double Rotation240,
    double Field248,
    double Field250,
    double Field258,
    double Field260,
    ulong HardPointer268,
    ulong HardPointer270,
    bool Flag278,
    int Field27C,
    (double X, double Y, double Z) Point280,
    string Field298,
    IReadOnlyList<(double X, double Y)> PlanOutline,
    IReadOnlyList<(double X, double Y)> HoleOutline);

public static class TchWaterTankDecoder
{
    /// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（与 handrail/path array/rect 同源阈值）。</summary>
    private const double Tol = 1e-3;
    /// <summary>DrawPlan @0x1c155a60 中 TDbRect 宽/高 = 载荷米值 × 1000（原生直读常量）。</summary>
    private const double PlanScale = 1000.0;
    private const int MaxEntityFields = 1024;

    public static TchWaterTankGeom? Decode(byte[]? main, byte[]? textStream = null, byte[]? handleStream = null)
    {
        if (main is null || main.Length == 0) return null;
        if (handleStream is null || handleStream.Length == 0) return null;
        // 观测容器为 AC1018 内联类数据（textStream 为 null）；文本流容器未观测 → fail-closed。
        if (textStream is { Length: > 0 }) return null;
        try
        {
            var r = new TchBitReader(main);
            if (r.ReadBits(8) is not 5UL) return null;

            double? d8 = ReadStrict(r);
            double? d10 = ReadStrict(r);
            if (d8 is null || d10 is null || !Finite(d8.Value, d10.Value)) return null;

            // TEntityBase legacy ver=5：tbf 恒 0（无软指针列表）；无 XDataMap（ver<=5）。
            if (r.ReadBits(8) is not 0UL) return null;
            var fields = ReadEntityFields(r);
            if (fields is null) return null;

            // TDbWaterTank own：仅观测 legacy ownVer==2；0/1/3 stream 未观测 → fail-closed。
            if (r.ReadBits(8) is not 2UL) return null;

            var p0 = TryPoint(r); if (p0 is null) return null;
            var p1 = TryPoint(r); if (p1 is null) return null;
            var p2 = TryPoint(r); if (p2 is null) return null;
            var p3 = TryPoint(r); if (p3 is null) return null;
            var p4 = TryPoint(r); if (p4 is null) return null;
            var p5 = TryPoint(r); if (p5 is null) return null;
            var p6 = TryPoint(r); if (p6 is null) return null;
            if (!FinitePoint(p0.Value) || !FinitePoint(p1.Value) || !FinitePoint(p2.Value)
                || !FinitePoint(p3.Value) || !FinitePoint(p4.Value) || !FinitePoint(p5.Value)
                || !FinitePoint(p6.Value))
                return null;

            if (r.ReadBit() is not bool needHole) return null;
            if (r.ReadBit() is not bool flag1fc) return null;
            if (r.ReadBits(8) is not ulong b200 || r.ReadBits(8) is not ulong b201
                || r.ReadBits(8) is not ulong b202 || r.ReadBits(8) is not ulong b203)
                return null;

            var ds = new double[12];
            for (int i = 0; i < ds.Length; i++)
            {
                double? v = ReadStrict(r);
                if (v is null || !Finite(v.Value)) return null;
                ds[i] = v.Value;
            }

            var hr = TchHandleReader.Create(handleStream)!;
            ulong? hp1 = hr.ReadHandle();
            ulong? hp2 = hr.ReadHandle();
            if (hp1 is null || hp2 is null) return null;

            if (r.ReadBit() is not bool flag278) return null;
            if (r.ReadBits(8) is not ulong field27c) return null;
            var p280 = TryPoint(r); if (p280 is null || !FinitePoint(p280.Value)) return null;
            string? field298 = TchPayloadCodec.ReadInlineAnsi(r);
            if (field298 is null) return null;

            // 观测分派支路：Shape(+0x200)==1、ShowType(+0x201)==0 → DrawPlan；其余未观测 → fail-closed。
            if (b200 != 1UL || b201 != 0UL) return null;
            // 圆形孔支路（+0x278）与 TDbWaterTank 圆形/剖面支路未观测 → fail-closed。
            if (flag278) return null;

            double width = ds[5] * PlanScale;   // +0x230
            double height = ds[6] * PlanScale;  // +0x238
            double rot = ds[7];                 // +0x240
            if (!Finite(width, height)) return null;
            if (width < Tol || height < Tol) return null;

            var planOutline = TchRectDecoder.Corners(p0.Value.X, p0.Value.Y, rot, width, height);

            (double X, double Y)[] holeOutline = Array.Empty<(double X, double Y)>();
            if (needHole)
            {
                double holeSide = ds[2] * PlanScale; // +0x218（宽=高）
                if (!(holeSide >= Tol)) return null;
                holeOutline = TchRectDecoder.Corners(p1.Value.X, p1.Value.Y, rot, holeSide, holeSide);
            }

            return new TchWaterTankGeom(
                5, d8.Value, d10.Value, 0, fields, 2,
                p0.Value, p1.Value, p2.Value, p3.Value, p4.Value, p5.Value, p6.Value,
                needHole, flag1fc, (int)b200, (int)b201, (int)b202, (int)b203,
                ds[0], ds[1], ds[2], ds[3], ds[4], ds[5], ds[6], ds[7],
                ds[8], ds[9], ds[10], ds[11],
                hp1.Value, hp2.Value, flag278, (int)field27c, p280.Value, field298,
                planOutline, holeOutline);
        }
        catch
        {
            return null;
        }
    }

    // TEntityFields::DwgIn @0x1c491460：BitLong 计数 + 计数×(名 inline 串 + BitShort type + 值)。
    // 标本仅观测 type=200 double（SLEEPER_LEN/TANK_ELEV）；其它类型未观测 → fail-closed。
    private static List<(string Name, double Value)>? ReadEntityFields(TchBitReader r)
    {
        if (r.ReadBitLong() is not long count || count < 0 || count > MaxEntityFields) return null;
        var list = new List<(string Name, double Value)>((int)count);
        for (int i = 0; i < count; i++)
        {
            string? name = TchPayloadCodec.ReadInlineAnsi(r);
            if (name is null) return null;
            if (r.ReadBitShort() is not long ty || ty != 200) return null;
            double? v = ReadStrict(r);
            if (v is null || !Finite(v.Value)) return null;
            list.Add((name, v.Value));
        }
        return list;
    }

    private static (double X, double Y, double Z)? TryPoint(TchBitReader r)
    {
        double? x = ReadStrict(r);
        double? y = ReadStrict(r);
        double? z = ReadStrict(r);
        if (x is null || y is null || z is null) return null;
        return (x.Value, y.Value, z.Value);
    }

    private static double? ReadStrict(TchBitReader r)
    {
        (double Value, byte Selector)? st = r.ReadBitDoubleStrict();
        return st is null ? null : st.Value.Value;
    }

    private static bool FinitePoint((double X, double Y, double Z) p) =>
        Finite(p.X, p.Y, p.Z);

    private static bool Finite(params double[] values)
    {
        foreach (double v in values) if (!double.IsFinite(v)) return false;
        return true;
    }
}
