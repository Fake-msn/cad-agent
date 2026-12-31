// TCH_DOUBLELINEPIPE（TDbDoubleLinePipe，父类 TDbPipe/TDbPipePrototype/TDbCurveEntity/TEntityBase）
// 结构化解码 + 中心线/双线重建。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-pipe-small-classes-design.md §2
//   - 模块：C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx（SHA256 9c76830b…）；基类
//     TEntityBase::DwgInFields @0x1c49bf40（tch_kernal.arx）。
//   - TDbDoubleLinePipe::dwgInFields @0x1c01f130：先 TDbPipe::dwgInFields @0x1c0ba580
//     （TDbPipePrototype::dwgInFields @0x1c182350 + byte pipeVer legacy 字段），随后 byte
//     doubleLineVer（>=4 → 0x12d；<3 legacy；观测 2）：double +0x358 Width → double +0x360 Rate
//     → BitShort +0x350 Flange → double +0x368 FlangeDn → double +0x370 FlangeThick
//     → double +0x378 Spare →（ver>1）硬指针 +0x380(句柄流)。
//   - 2D：ExplodeOrDraw2d @0x1c0196b0：非零长、水平分支（\|Δx\|>=0.01 或 \|Δy\|>=0.01）：
//     GetHideCurve @0x1c01be40 取基础直线（标本长度 == |+0x340| → 不裁剪）；中心线经
//     GetBrokenCurves @0x1c01a8b0；两侧线 = TGGeDirectionCurve::Offset @0x1c48cdc0（tch_kernal.arx）
//     以 GetShowWidth @0x1c01c050 的 ±0.5（常量 @0x1c26c1d8=0.5 / @0x1c26ee60=-0.5）沿法向偏移
//     （直线支路角度 θ−π/2）。宽度缺省 = +0x358（运行期 PS 配置 ShowDnType 1/2 会改用
//     OuterDn / OuterDn−2×PIPE_THICK，不在载荷内 → 披露）。断管缺口（GetBrokenCurves 邻接件）、
//     竖直管（DrawVerPipe2d @0x1c018de0）、GetHideCurve 子段裁剪分支不重建 → fail-closed 或披露。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchDoubleLinePipeGeom(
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
    int List1Count,
    int Field210,
    int List2Count,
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
    int DoubleLineVersion,
    double Width,
    double Rate,
    int FlangeLinkType,
    double FlangeDn,
    double FlangeThick,
    double Spare,
    IReadOnlyList<(double X, double Y)> Centerline,
    IReadOnlyList<(double X, double Y)> SideLineA,
    IReadOnlyList<(double X, double Y)> SideLineB);

public static class TchDoubleLinePipeDecoder
{
    /// <summary>TDbDoubleLinePipe::GetHideCurve @0x1c01be40 的裁剪触发阈值（0.001）。</summary>
    private const double TrimTol = 1e-3;
    /// <summary>ExplodeOrDraw2d @0x1c0196b0 零长/竖直判定常量（Tasd1hshd1dhsj123=1e-3、0.01）。</summary>
    private const double ZeroLenTol = 1e-3;
    private const double HorizontalTol = 0.01;

    public static TchDoubleLinePipeGeom? Decode(byte[]? main, byte[]? textStream, byte[]? handleStream = null)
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

            if (!TryByte(r, out int tbf) || tbf != 0) return null;

            bool hasText = textStream is { Length: > 0 };
            TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
            string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);

            if (!TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;

            // —— TDbPipePrototype legacy（ownVer < 2；观测 1）——
            if (!TryByte(r, out int protoVer) || protoVer is not (0 or 1)) return null;
            // 观测子集：SysType=0（双线管标本）、ModelType=0、FlowDir=1。
            if (!TryByte(r, out int sysType) || sysType != 0) return null;
            if (!TryByte(r, out int modelType) || modelType != 0) return null;
            if (!TryByte(r, out int flowDir) || flowDir != 1) return null;

            if (!TryPoint(r, out var start) || !TryPoint(r, out var end)) return null;
            if (!Finite(start.X, start.Y, start.Z, end.X, end.Y, end.Z)) return null;
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double dz = end.Z - start.Z;
            double dist3 = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!double.IsFinite(dist3)) return null;
            // 零长 < 1e-3 → 原生点分支；|Δx|<0.01 且 |Δy|<0.01 → DrawVerPipe2d（无标本）→ fail-closed。
            if (dist3 < ZeroLenTol) return null;
            if (Math.Abs(dx) < HorizontalTol && Math.Abs(dy) < HorizontalTol) return null;

            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (bulge is null || !double.IsFinite(bulge.Value) || Math.Abs(bulge.Value) > 1e-12) return null;

            string? sysLabel = ReadStr();
            if (sysLabel is null) return null;

            if (!TryByte(r, out int flag1b8) || flag1b8 != 0) return null;
            if (!TryByte(r, out int flag1c8) || flag1c8 != 0) return null;
            // 列表 1（+0x1d0 邻接软指针）：标本 1（挂阀门）；0 无邻接；≥2 未观测 → fail-closed。
            if (!TryByte(r, out int list1Count) || list1Count is not (0 or 1)) return null;
            // +0x210：TDbPipe 标本 10，双线管标本 0 → 仅接受观测子集 0。
            if (!TryByte(r, out int field210) || field210 != 0) return null;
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
            // 双线管标本 DnDimType=4（TCH_PIPE 为 7）→ 仅接受观测子集 4。
            if (dnDimType is not 4) return null;

            string? dnLabel = ReadStr();
            if (dnLabel is null) return null;

            double? field338 = TchPayloadCodec.ReadBitDouble(r);
            double? field340 = TchPayloadCodec.ReadBitDouble(r);
            if (field338 is null || field340 is null) return null;
            if (!Finite(field338.Value, field340.Value)) return null;
            // GetHideCurve @0x1c01be40 子段裁剪分支（长度 > |f340| 且 > |f338| 且两者非零）无标本 →
            // fail-closed；其余情况返回完整基础曲线（标本长度 == |f340|）。
            double trimLen = Math.Abs(field340.Value);
            double startLen = Math.Abs(field338.Value);
            if (trimLen > TrimTol && startLen > TrimTol && dist3 > trimLen && dist3 > startLen)
                return null;

            double? oldDimType = TchPayloadCodec.ReadBitDouble(r);
            if (oldDimType is null || !double.IsFinite(oldDimType.Value)) return null;
            string? dimText = ReadStr();
            if (dimText is null) return null;

            // —— TDbDoubleLinePipe own：doubleLineVer legacy < 3；观测 2 ——
            if (!TryByte(r, out int dlVer) || dlVer is not (0 or 1 or 2)) return null;
            double? width = TchPayloadCodec.ReadBitDouble(r);
            double? rate = TchPayloadCodec.ReadBitDouble(r);
            long? flangeLinkType = r.ReadBitShort();
            double? flangeDn = TchPayloadCodec.ReadBitDouble(r);
            double? flangeThick = TchPayloadCodec.ReadBitDouble(r);
            double? spare = TchPayloadCodec.ReadBitDouble(r);
            if (width is null || rate is null || flangeDn is null || flangeThick is null || spare is null)
                return null;
            if (!Finite(width.Value, rate.Value, flangeDn.Value, flangeThick.Value, spare.Value)) return null;
            if (!(width.Value > 0)) return null;
            if (flangeDn.Value < 0 || flangeThick.Value < 0) return null;
            if (flangeLinkType is not (0 or 1)) return null;
            // dlVer > 1 的硬指针 +0x380 位于句柄流，不占主/文本流（不解析，披露）。

            // 2D：中心线 Start→End；双线侧线沿法向 ±Width/2（Offset 角度 θ−π/2 直线支路）。
            double len2d = Math.Sqrt(dx * dx + dy * dy);
            if (!double.IsFinite(len2d) || len2d < ZeroLenTol) return null;
            double nx = dy / len2d;
            double ny = -dx / len2d;
            double half = width.Value * 0.5;
            var centerline = new[] { (start.X, start.Y), (end.X, end.Y) };
            var sideA = new[]
            {
                (start.X + nx * half, start.Y + ny * half),
                (end.X + nx * half, end.Y + ny * half),
            };
            var sideB = new[]
            {
                (start.X - nx * half, start.Y - ny * half),
                (end.X - nx * half, end.Y - ny * half),
            };

            return new TchDoubleLinePipeGeom(
                ver, d8.Value, d10.Value, protoVer, sysType, modelType, flowDir,
                start.X, start.Y, start.Z, end.X, end.Y, end.Z,
                bulge.Value, sysLabel, flag1b8, flag1c8, list1Count, field210, list2Count,
                field268.Value, labelPoint.X, labelPoint.Y, labelPoint.Z, drawLabelRaw.Value != 0,
                pipeVer, radius.Value, field2f8.Value, dn.Value, weight.Value,
                (int)dnDimType.Value, dnLabel, field338.Value, field340.Value,
                oldDimType.Value, dimText,
                dlVer, width.Value, rate.Value, (int)flangeLinkType.Value,
                flangeDn.Value, flangeThick.Value, spare.Value,
                centerline, sideA, sideB);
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
