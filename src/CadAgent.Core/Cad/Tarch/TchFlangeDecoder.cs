// TCH_FLANGE（TDbFlangeFitting，父类 TDbPipeFitting/TDbPipeNode/TDbEntity/TEntityBase）结构化解码 + 定位点。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-pipe-small-classes-design.md §2
//   - 模块：C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx（SHA256 9c76830b…）；基类
//     TEntityBase::DwgInFields @0x1c49bf40（tch_kernal.arx）。
//   - TDbFlangeFitting::dwgInFields @0x1c068410：先 TDbPipeFitting::dwgInFields @0x1c0d2990
//     （TDbPipeNode::dwgInFields @0x1c178740 → TEntityFields / byte nodeVer / byte +0x150 /
//      byte 接口数 → TPipeInterface::DwgInFields @0x1c177170 → string +0x198 → byte ownVer
//      (<2 legacy) → Point3d +0x1a0），随后 byte flangeVer（>3 → 0x12d；legacy <3；ver==2 读
//      硬指针 +0x1b8(句柄流)，ver<2 用默认层）。
//   - 2D：TDbFlangeFitting::ExplodeOrDraw2d @0x1c062a30 — 1 接口 → DrawTerminal @0x1c062370：
//     接口方向 + 邻接 TDbDoubleLinePipe::GetShowWidth（缺省 400.0）与 +0x368/+0x370 决定
//     焊缝单线或法兰四线；SPEC_FITING=1 → DrawSpecFitting。本解码器只输出定位点标记（1 点折线，
//     模型空间渲染为定位标记（×）、非真实符号几何；块内/纸面 Space != null 跳过），焊缝/法兰线
//     （依赖邻接管宽度、链路类型与运行期 PS 配置）不重建（披露）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchFlangeInterfaceGeom(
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

public sealed record TchFlangeGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int NodeVersion,
    int NodeFlag150,
    TchFlangeInterfaceGeom Interface,
    string NodeLabel,
    int OwnVersion,
    double LocX,
    double LocY,
    double LocZ,
    int FlangeVersion,
    ulong InterfaceHandle,
    ulong LayerHandle,
    IReadOnlyList<(double X, double Y)> LocationMarker);

public static class TchFlangeDecoder
{
    private const int MaxFieldDepth = 8;

    public static TchFlangeGeom? Decode(byte[]? main, byte[]? textStream, byte[]? handleStream = null)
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
            if (!double.IsFinite(d8.Value) || !double.IsFinite(d10.Value)) return null;

            if (!TryByte(r, out int tbf) || tbf != 0) return null;

            bool hasText = textStream is { Length: > 0 };
            TchBitReader? tr = hasText ? new TchBitReader(textStream!) : null;
            string? ReadStr() => hasText ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);

            var hr = TchHandleReader.Create(handleStream)!;
            bool? specFiting = null;
            if (!ReadEntityFields(r, ReadStr, hr, ref specFiting)) return null;
            // SPEC_FITING=1 → TDbFlangeFitting::ExplodeOrDraw2d 走 DrawSpecFitting（未观测）→ fail-closed。
            if (specFiting == true) return null;

            // —— TDbPipeNode legacy（nodeVer < 2）——
            if (!TryByte(r, out int nodeVer) || nodeVer is not (0 or 1)) return null;
            if (!TryByte(r, out int nodeFlag) || nodeFlag != 0) return null;
            // 标本均 1 接口（DrawTerminal 分支）；0/≥2 接口走 Corner/Elbow 分支（未观测）→ fail-closed。
            if (!TryByte(r, out int ifaceCount) || ifaceCount != 1) return null;

            if (!TryByte(r, out int ifVer) || ifVer is not (0 or 1 or 2)) return null;
            if (!TryByte(r, out int f8) || !TryByte(r, out int f18)
                || !TryByte(r, out int f1c) || !TryByte(r, out int f20)) return null;
            // 观测子集：接口 SysType==0；+0x18==1；+0x1c==0；+0x20==0。
            if (f8 != 0 || f18 != 1 || f1c != 0 || f20 != 0) return null;
            string? ifLabel = ReadStr();
            if (ifLabel is null) return null;
            if (!TryPoint(r, out var ipt) || !TryPoint(r, out var idir)) return null;
            if (!Finite(ipt.X, ipt.Y, ipt.Z, idir.X, idir.Y, idir.Z)) return null;
            string extra = "";
            if (ifVer > 1)
            {
                string? s = ReadStr();
                if (s is null) return null;
                extra = s;
            }

            string? nodeLabel = ReadStr();
            if (nodeLabel is null) return null;

            // —— TDbPipeFitting own（ownVer < 2 legacy）——
            if (!TryByte(r, out int ownVer) || ownVer is not (0 or 1)) return null;
            if (!TryPoint(r, out var loc)) return null;
            if (!Finite(loc.X, loc.Y, loc.Z)) return null;

            // —— TDbFlangeFitting own：flangeVer < 3 legacy；==2 读 +0x1b8 硬指针（句柄流）——
            if (!TryByte(r, out int flangeVer) || flangeVer is not (0 or 1 or 2)) return null;

            // 句柄流读取序：entity fields type208（若有）→ 接口 softptr(+0x30) → flangeVer==2 硬指针(+0x1b8)。
            ulong? ifaceHandle = hr.ReadHandle();
            if (ifaceHandle is null) return null;
            ulong layerHandle = 0;
            if (flangeVer == 2)
            {
                ulong? layer = hr.ReadHandle();
                if (layer is null) return null;
                layerHandle = layer.Value;
            }

            var iface = new TchFlangeInterfaceGeom(
                ifVer, f8, f18, f1c, f20, ifLabel,
                ipt.X, ipt.Y, ipt.Z, idir.X, idir.Y, idir.Z, extra);
            var marker = new[] { (loc.X, loc.Y) };
            return new TchFlangeGeom(
                ver, d8.Value, d10.Value, nodeVer, nodeFlag, iface, nodeLabel,
                ownVer, loc.X, loc.Y, loc.Z, flangeVer, ifaceHandle.Value, layerHandle, marker);
        }
        catch
        {
            return null;
        }
    }

    private static bool ReadEntityFields(
        TchBitReader r, Func<string?> readStr, TchHandleReader hr, ref bool? specFiting, int depth = 0)
    {
        if (depth > MaxFieldDepth) return false;
        if (r.ReadBitLong() is not long count || count < 0 || count > 1024) return false;
        for (int i = 0; i < count; i++)
        {
            string? key = readStr();
            if (key is null) return false;
            if (r.ReadBitShort() is not long ty) return false;
            switch (ty)
            {
                case 0:
                    if (r.ReadBit() is not bool b) return false;
                    if (string.Equals(key, "SPEC_FITING", StringComparison.Ordinal)) specFiting = b;
                    break;
                case 1:
                case 2:
                case 3:
                    if (r.ReadBits(8) is null) return false;
                    break;
                case 4:
                case 5:
                    if (r.ReadBitShort() is null) return false;
                    break;
                case 6:
                case 7:
                    if (r.ReadBitLong() is null) return false;
                    break;
                case 100:
                    if (depth >= MaxFieldDepth || !ReadEntityFields(r, readStr, hr, ref specFiting, depth + 1))
                        return false;
                    break;
                case 101:
                    if (readStr() is null) return false;
                    break;
                case 200:
                    if (TchPayloadCodec.ReadBitDouble(r) is not double dv || !double.IsFinite(dv)) return false;
                    break;
                case 208:
                    if (hr.ReadHandle() is null) return false;
                    break;
                default:
                    return false;
            }
        }
        return true;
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
