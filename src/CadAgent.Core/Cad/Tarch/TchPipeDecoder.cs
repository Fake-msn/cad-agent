// TCH_PIPE（TDbPipe，父类 TDbPipePrototype/TDbCurveEntity/TEntityBase）结构化解码 + 2D 中心线重建。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-pipe-pipefitting-design.md §2
//   - 模块：C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx（SHA256 9c76830b…）；基类
//     TDbCurveEntity/TDbEntity::dwgInFields → TEntityBase::DwgInFields @0x1c49bf40（tch_kernal.arx）。
//   - TDbPipe::dwgInFields @0x1c0ba580：先 TDbPipePrototype::dwgInFields @0x1c182350，再
//     byte pipeVer（>=5 → 0x12d；本解码器仅支持观测到的 legacy 2）+ 4×BitDouble + BitShort
//     + string + 2×BitDouble +（pipeVer>1）BitDouble + string。
//   - TDbPipePrototype::dwgInFields：TEntityBase 公共头（ver=5：d8/d10/tbf/TEntityFields，无 XDataMap）
//     → byte ownVer（<2 legacy；>2 → 0x12d）→ [legacy] 3×byte（+0x19c SysType / +0x198 ModelType /
//     +0x1a0 FlowDir）→ 2×Point3d（Start/End）→ BitDouble bulge → string SysLabel
//     → softptr(句柄流) → byte(+0x1b8) → softptr(句柄流) → byte(+0x1c8) → byte 列表计数(句柄流)
//     → byte(+0x210) → byte 列表计数(句柄流) → BitDouble(+0x268) → Point3d(+0x278) → 1-bit bool(+0x270)。
//   - 2D 几何：GetHideCurve @0x1c0af920 在 +0x338/+0x340 均为 0 且无 spec-fitting 邻居裁剪时返回
//     Start→End 基础曲线；ExplodeOrDraw2d @0x1c0aa740 水平（IsVertical @0x1c008260 == 0）走
//     DrawHorPipe2d @0x1c0a8010 绘制该中心线（单线曲线，或运行期 PS 配置下按
//     PScale×+0x2f0 设宽的多段线，中心线相同）。非零 bulge 弧、竖直管（DrawVerPipe2d）、
//     +0x338/+0x340 端点裁剪、spec-fitting 邻居裁剪、标签/流向箭头/3D 未重建 → fail-closed 或披露。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchPipeGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int PrototypeVersion,
    int SysType,
    int ModelType,
    int FlowDirection,
    double StartX,
    double StartY,
    double StartZ,
    double EndX,
    double EndY,
    double EndZ,
    double Bulge,
    string SysLabel,
    int Flag1b8,
    int Flag1c8,
    int Field210,
    double Field268,
    double LabelPointX,
    double LabelPointY,
    double LabelPointZ,
    bool DrawLabel,
    int PipeVersion,
    double Radius,
    double Field2f8,
    double DnDiameter,
    double PipeWeight,
    int DnDimType,
    string DnLabel,
    double Field338,
    double Field340,
    double OldDimType,
    string DimText,
    IReadOnlyList<(double X, double Y)> Centerline);

public static class TchPipeDecoder
{
    /// <summary>Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（判等阈值）。</summary>
    private const double Tol = 1e-3;
    /// <summary>IsVertical @0x1c008260 的 XY 差阈值（0.1）。</summary>
    private const double VerticalTol = 0.1;

    public static TchPipeGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            if (!TryByte(r, out int ver) || ver != 5) return null;

            double? d8 = TchPayloadCodec.ReadBitDouble(r);
            double? d10 = TchPayloadCodec.ReadBitDouble(r);
            if (d8 is null || d10 is null) return null;
            if (!Finite(d8.Value, d10.Value)) return null;

            // TEntityBase ver=5：tbf bit0/bit1 指向句柄流软指针列表；标本恒 0，未消费句柄流 → fail-closed。
            if (!TryByte(r, out int tbf) || tbf != 0) return null;

            bool hasText = textStream is { Length: > 0 };
            TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
            string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);

            if (!TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;

            // —— TDbPipePrototype legacy（ownVer < 2；仅观测 1）——
            if (!TryByte(r, out int protoVer) || protoVer is not (0 or 1)) return null;
            if (!TryByte(r, out int sysType) || sysType != 1) return null;
            if (!TryByte(r, out int modelType) || modelType != 0) return null;
            if (!TryByte(r, out int flowDir) || flowDir != 1) return null;

            if (!TryPoint(r, out var start) || !TryPoint(r, out var end)) return null;
            if (!Finite(start.X, start.Y, start.Z, end.X, end.Y, end.Z)) return null;
            // IsVertical == 1（|Δx|<0.1 且 |Δy|<0.1）走 DrawVerPipe2d 分支，无标本 → fail-closed。
            if (Math.Abs(end.X - start.X) < VerticalTol && Math.Abs(end.Y - start.Y) < VerticalTol) return null;

            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (bulge is null || !double.IsFinite(bulge.Value)) return null;
            // 仅重建直线管（bulge==0）；弧管 GetHideCurve 的弧分支无标本 → fail-closed。
            if (Math.Abs(bulge.Value) > 1e-12) return null;

            string? sysLabel = ReadStr();
            if (sysLabel is null) return null;

            if (!TryByte(r, out int flag1b8) || flag1b8 != 0) return null;
            if (!TryByte(r, out int flag1c8) || flag1c8 != 0) return null;
            if (!TryByte(r, out int list1Count) || list1Count != 0) return null;
            if (!TryByte(r, out int field210) || field210 != 10) return null;
            if (!TryByte(r, out int list2Count) || list2Count != 0) return null;

            double? field268 = TchPayloadCodec.ReadBitDouble(r);
            if (field268 is null || !double.IsFinite(field268.Value) || !(field268.Value > 0)) return null;
            if (!TryPoint(r, out var labelPoint)) return null;
            if (!Finite(labelPoint.X, labelPoint.Y, labelPoint.Z)) return null;
            ulong? drawLabelRaw = r.ReadBits(1);
            if (drawLabelRaw is null) return null;

            // —— TDbPipe own：仅观测 legacy pipeVer==2 ——
            if (!TryByte(r, out int pipeVer) || pipeVer != 2) return null;
            double? radius = TchPayloadCodec.ReadBitDouble(r);
            double? field2f8 = TchPayloadCodec.ReadBitDouble(r);
            double? dn = TchPayloadCodec.ReadBitDouble(r);
            double? weight = TchPayloadCodec.ReadBitDouble(r);
            if (radius is null || field2f8 is null || dn is null || weight is null) return null;
            if (!Finite(radius.Value, field2f8.Value, dn.Value, weight.Value)) return null;
            if (radius.Value < 0 || field2f8.Value < 0 || dn.Value < 0 || weight.Value < 0) return null;

            long? dnDimType = r.ReadBitShort();
            if (dnDimType is not 7) return null;

            string? dnLabel = ReadStr();
            if (dnLabel is null) return null;

            double? field338 = TchPayloadCodec.ReadBitDouble(r);
            double? field340 = TchPayloadCodec.ReadBitDouble(r);
            if (field338 is null || field340 is null) return null;
            if (!Finite(field338.Value, field340.Value)) return null;
            // GetHideCurve @0x1c0af920 的非零端点裁剪分支（+0x338/+0x340）无标本 → fail-closed。
            if (Math.Abs(field338.Value) > Tol || Math.Abs(field340.Value) > Tol) return null;

            double? oldDimType = TchPayloadCodec.ReadBitDouble(r);
            if (oldDimType is null || !double.IsFinite(oldDimType.Value)) return null;
            string? dimText = ReadStr();
            if (dimText is null) return null;

            // 2D 中心线（GetHideCurve / DrawHorPipe2d）：Start→End 直线，开折线。
            var centerline = new[] { (start.X, start.Y), (end.X, end.Y) };
            return new TchPipeGeom(
                ver, d8.Value, d10.Value, protoVer, sysType, modelType, flowDir,
                start.X, start.Y, start.Z, end.X, end.Y, end.Z,
                bulge.Value, sysLabel, flag1b8, flag1c8, field210,
                field268.Value, labelPoint.X, labelPoint.Y, labelPoint.Z, drawLabelRaw.Value != 0,
                pipeVer, radius.Value, field2f8.Value, dn.Value, weight.Value,
                (int)dnDimType.Value, dnLabel, field338.Value, field340.Value,
                oldDimType.Value, dimText, centerline);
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
