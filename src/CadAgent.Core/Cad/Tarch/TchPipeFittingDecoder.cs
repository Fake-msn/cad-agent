// TCH_PIPEFITTING（TDbPipeFitting，父类 TDbPipeNode/TDbEntity/TEntityBase）结构化解码 + 定位点重建。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-pipe-pipefitting-design.md §2
//   - 模块：C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx（SHA256 9c76830b…）；基类
//     TDbEntity::dwgInFields → TEntityBase::DwgInFields @0x1c49bf40（tch_kernal.arx）。
//   - TDbPipeFitting::dwgInFields @0x1c0d2990：先 TDbPipeNode::dwgInFields @0x1c178740
//     （TEntityBase 公共头 ver=5 → byte nodeVer <2 legacy → byte +0x150 → byte 接口数
//     → 逐一 TPipeInterface::DwgInFields @0x1c177170 → string +0x198），随后 byte ownVer
//     （>2 → 0x12d；<2 legacy 读 Point3d +0x1a0；==2 走 TDReadItem 加密流未观测）。
//   - TPipeInterface::DwgInFields（legacy ifVer<3）：byte ifVer → 4×byte（+8/+0x18/+0x1c/+0x20）
//     → string → softptr(句柄流) → Point3d → Vector3d →（ifVer>1）string。
//   - 2D：TDbPipeFitting::ExplodeOrDraw2d @0x1c0cfbd0 在无 SPEC_FITING 字段、非 linked pipe canal、
//     +0x150 != 1 时仅输出定位点 AcDbPoint(loc.x, loc.y)；+0x150 == 1 的按接口方向垂线分支依赖
//     运行期 PScale 且无标本 → fail-closed；SPEC_FITING/SHOW_SPEC_FITTING 字段分支、spec fitting、
//     3D、linked canal 未重建 → fail-closed 或披露。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchPipeFittingInterfaceGeom(
    int Version,
    int SysType,
    int Field18,
    int Field1C,
    int Field20,
    string Label,
    double PointX,
    double PointY,
    double PointZ,
    double DirX,
    double DirY,
    double DirZ,
    string ExtraLabel);

public sealed record TchPipeFittingGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int NodeVersion,
    int NodeFlag150,
    IReadOnlyList<TchPipeFittingInterfaceGeom> Interfaces,
    string NodeLabel,
    int OwnVersion,
    double LocX,
    double LocY,
    double LocZ,
    IReadOnlyList<(double X, double Y)> LocationMarker);

public static class TchPipeFittingDecoder
{
    private const int MaxInterfaces = 8;

    public static TchPipeFittingGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            if (!TryByte(r, out int ver) || ver != 5) return null;

            double? d8 = TchPayloadCodec.ReadBitDouble(r);
            double? d10 = TchPayloadCodec.ReadBitDouble(r);
            if (d8 is null || d10 is null) return null;
            if (!double.IsFinite(d8.Value) || !double.IsFinite(d10.Value)) return null;

            if (!TryByte(r, out int tbf) || tbf != 0) return null;

            bool hasText = textStream is { Length: > 0 };
            TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
            string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);

            // TEntityFields：全部 35 标本 count==0；非空字段可置 SPEC_FITING/SHOW_SPEC_FITTING
            // 触发 DrawSpecFitting / 跳过分支 → fail-closed。
            if (r.ReadBitLong() is not 0) return null;

            // —— TDbPipeNode legacy（nodeVer < 2）——
            if (!TryByte(r, out int nodeVer) || nodeVer is not (0 or 1)) return null;
            // +0x150：ExplodeOrDraw2d == 1 分支按接口方向绘制短垂线（依赖 PScale 运行期值，无标本）。
            if (!TryByte(r, out int nodeFlag) || nodeFlag != 0) return null;
            if (!TryByte(r, out int ifaceCount) || ifaceCount > MaxInterfaces) return null;

            var interfaces = new List<TchPipeFittingInterfaceGeom>(ifaceCount);
            for (int i = 0; i < ifaceCount; i++)
            {
                if (!TryByte(r, out int ifVer) || ifVer is not (0 or 1 or 2)) return null;
                if (!TryByte(r, out int f8) || !TryByte(r, out int f18)
                    || !TryByte(r, out int f1c) || !TryByte(r, out int f20)) return null;
                // 观测子集：+8 ∈ {1, 9}（SysType）；+0x18==1；+0x1c==0；+0x20==0。
                if (f8 is not (1 or 9) || f18 != 1 || f1c != 0 || f20 != 0) return null;
                string? label = ReadStr();
                if (label is null) return null;
                // softptr（+0x30）位于句柄流，不在主/文本流消费位。
                if (!TryPoint(r, out var pt) || !TryPoint(r, out var dir)) return null;
                if (!Finite(pt.X, pt.Y, pt.Z, dir.X, dir.Y, dir.Z)) return null;
                string extra = "";
                if (ifVer > 1)
                {
                    string? s = ReadStr();
                    if (s is null) return null;
                    extra = s;
                }
                interfaces.Add(new TchPipeFittingInterfaceGeom(
                    ifVer, f8, f18, f1c, f20, label,
                    pt.X, pt.Y, pt.Z, dir.X, dir.Y, dir.Z, extra));
            }

            string? nodeLabel = ReadStr();
            if (nodeLabel is null) return null;

            // —— TDbPipeFitting own（ownVer < 2 legacy；==2 加密流未观测）——
            if (!TryByte(r, out int ownVer) || ownVer is not (0 or 1)) return null;
            if (!TryPoint(r, out var loc)) return null;
            if (!Finite(loc.X, loc.Y, loc.Z)) return null;

            // ExplodeOrDraw2d（nodeFlag150==0 分支）：仅定位点标记（AcDbPoint）。
            var marker = new[] { (loc.X, loc.Y) };
            return new TchPipeFittingGeom(
                ver, d8.Value, d10.Value, nodeVer, nodeFlag, interfaces, nodeLabel,
                ownVer, loc.X, loc.Y, loc.Z, marker);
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
