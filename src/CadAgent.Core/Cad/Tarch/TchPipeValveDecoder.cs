// TCH_PIPEVALVE（TDbPipeValve，父类 TDbPipeAttachment/TDbEntity/TEntityBase）结构化解码 + 插入定位点。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-pipe-small-classes-design.md §2
//   - 模块：C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx（SHA256 9c76830b…）；基类
//     TDbEntity::dwgInFields → TEntityBase::DwgInFields @0x1c49bf40（tch_kernal.arx）。
//   - TDbPipeValve::dwgInFields @0x1c0dcf20：先 TDbPipeAttachment::dwgInFields @0x1c009770
//     （TEntityBase 公共头 ver=5 → byte attachVer <2 legacy → byte +0x150 → Point3d +0x158
//     → Vector3d +0x170 → softptr +0x188(句柄流)），随后 byte valveVer（>=4 → 0x12d；<3 legacy；
//     观测 2）：legacy <3: hardptr +0x190 / hardptr +0x198（句柄流）→ string +0x1a0
//     → double +0x1b8 → double +0x1b0 → bool +0x1a8 → byte +0x1e8；valveVer>=2: 4×double
//     (+0x1c0,+0x1c8,+0x1d8,+0x1d0) + bool +0x1ac。
//   - 2D：TDbPipeValve::ExplodeOrDraw2d @0x1c0d9d00 → _ExplodeOrDraw2d @0x1c0dc950：
//     对 block2d（+0x190）画块引用（插入点 +0x158、GetInsertScale @0x1c0da580、GetAngle @0x1c0da2a0）；
//     HasFlange(+0x1ac)!=0 时另走 DrawFlange2d @0x1c0d8b80。块引用几何需解析 DWG 块定义与运行期
//     PScale（不在载荷内）→ 本解码器仅输出插入定位点标记（1 点折线，模型空间渲染为定位标记（×）、
//     非真实符号几何；块内/纸面 Space != null 跳过），块引用
//     与法兰装饰不重建（披露）。+0x190/+0x198/+0x188 句柄由句柄流按读取序解出（块定义不解析）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchPipeValveGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int AttachVersion,
    int AttachSysType,
    double PointX,
    double PointY,
    double PointZ,
    double DirX,
    double DirY,
    double DirZ,
    int ValveVersion,
    string SysBlock,
    double ScaleX1b8,
    double Width1b0,
    bool HorizontalFlag,
    int Quadrant,
    double ScaleY1c0,
    double Field1c8,
    double FlangeWidth1d8,
    double FlangeDn1d0,
    bool HasFlange,
    ulong AttachedPipeHandle,
    ulong Block2dHandle,
    ulong Block3dHandle,
    IReadOnlyList<(double X, double Y)> LocationMarker);

public static class TchPipeValveDecoder
{
    /// <summary>TDbPipeValve::SetQuadrant / GetInsertScale @0x1c0da580 的 0..3 象限分支。</summary>
    private const int MaxQuadrant = 3;

    public static TchPipeValveGeom? Decode(byte[]? main, byte[]? textStream, byte[]? handleStream = null)
    {
        if (main is null || main.Length == 0) return null;
        if (handleStream is null || handleStream.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            if (!TryByte(r, out int ver) || ver != 5) return null;

            double? d8 = TchPayloadCodec.ReadBitDouble(r);
            double? d10 = TchPayloadCodec.ReadBitDouble(r);
            if (d8 is null || d10 is null) return null;
            if (!Finite(d8.Value, d10.Value)) return null;

            if (!TryByte(r, out int tbf) || tbf != 0) return null;

            bool hasText = textStream is { Length: > 0 };
            TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
            string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);

            if (!TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;

            // —— TDbPipeAttachment legacy（attachVer < 2；>=2 走 TDReadItem 加密流未观测）——
            if (!TryByte(r, out int attachVer) || attachVer is not (0 or 1)) return null;
            if (!TryByte(r, out int attachSysType) || attachSysType != 0) return null;
            if (!TryPoint(r, out var pt)) return null;
            if (!TryPoint(r, out var dir)) return null;
            if (!Finite(pt.X, pt.Y, pt.Z, dir.X, dir.Y, dir.Z)) return null;

            // —— TDbPipeValve own：仅观测 legacy valveVer==2（<3 legacy；>=3 加密流未观测）——
            if (!TryByte(r, out int valveVer) || valveVer != 2) return null;

            // 句柄流读取序（dwgInFields 读取序）：attached pipe(+0x188, TDbPipeAttachment)
            // → block2d(+0x190) → block3d(+0x198)。句柄流尾随字节（非本类读取字段）不消费。
            var hr = TchHandleReader.Create(handleStream)!;
            ulong? attached = hr.ReadHandle();
            ulong? block2d = hr.ReadHandle();
            ulong? block3d = hr.ReadHandle();
            if (attached is null || block2d is null || block3d is null) return null;

            string? sysBlock = ReadStr();
            if (sysBlock is null) return null;

            double? scaleX = TchPayloadCodec.ReadBitDouble(r);
            double? widthBase = TchPayloadCodec.ReadBitDouble(r);
            if (scaleX is null || widthBase is null) return null;
            if (!Finite(scaleX.Value, widthBase.Value)) return null;
            if (scaleX.Value < 0 || widthBase.Value < 0) return null;

            // +0x1a8：IsHorizontal @0x1c01c830 的快速标志（观测 0；1 走实体字段 VALVE_ANGLE 未观测）。
            ulong? horizontalRaw = r.ReadBits(1);
            if (horizontalRaw is null || horizontalRaw.Value != 0) return null;

            if (!TryByte(r, out int quadrant) || quadrant > MaxQuadrant) return null;

            double? scaleY = TchPayloadCodec.ReadBitDouble(r);
            double? field1c8 = TchPayloadCodec.ReadBitDouble(r);
            double? flangeWidth = TchPayloadCodec.ReadBitDouble(r);
            double? flangeDn = TchPayloadCodec.ReadBitDouble(r);
            if (scaleY is null || field1c8 is null || flangeWidth is null || flangeDn is null) return null;
            if (!Finite(scaleY.Value, field1c8.Value, flangeWidth.Value, flangeDn.Value)) return null;
            if (scaleY.Value < 0 || field1c8.Value < 0 || flangeWidth.Value < 0 || flangeDn.Value < 0) return null;

            // +0x1ac HasFlange（SetHasFlange @0x1c01e2f0）：标本恒 0；1 触发 DrawFlange2d（依赖
            // 运行期 PScale / 邻接双线管 / FLANGE_SPACE 等，未观测）→ fail-closed。
            ulong? hasFlangeRaw = r.ReadBits(1);
            if (hasFlangeRaw is null || hasFlangeRaw.Value != 0) return null;

            // 2D：块引用插入定位点标记（块定义内容与运行期比例不重建，披露）。
            var marker = new[] { (pt.X, pt.Y) };
            return new TchPipeValveGeom(
                ver, d8.Value, d10.Value, attachVer, attachSysType,
                pt.X, pt.Y, pt.Z, dir.X, dir.Y, dir.Z, valveVer, sysBlock,
                scaleX.Value, widthBase.Value, horizontalRaw.Value != 0, quadrant,
                scaleY.Value, field1c8.Value, flangeWidth.Value, flangeDn.Value,
                hasFlangeRaw.Value != 0,
                attached.Value, block2d.Value, block3d.Value, marker);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryByte(TchBitReader r, out int value)
    {
        ulong? b = r.ReadBits(8);
        if (b is null) { value = -1; return false; }
        value = (int)b.Value;
        return true;
    }

    private static bool TryPoint(TchBitReader r, out (double X, double Y, double Z) p)
    {
        p = default;
        double? x = TchPayloadCodec.ReadBitDouble(r);
        double? y = TchPayloadCodec.ReadBitDouble(r);
        double? z = TchPayloadCodec.ReadBitDouble(r);
        if (x is null || y is null || z is null) return false;
        p = (x.Value, y.Value, z.Value);
        return true;
    }

    private static bool Finite(params double[] values)
    {
        foreach (double v in values) if (!double.IsFinite(v)) return false;
        return true;
    }
}
