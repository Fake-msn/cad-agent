// TCH_EQUIPMENT（TDbEquipment，父类 TDbPipeNode/TDbEntity/TEntityBase）结构化解码 + 插入定位点。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-equipment-design.md §2（tch_pipewire.arx SHA 9c76830b…）
//   - TDbEquipment::dwgInFields @0x1c0493c0：先 TDbPipeNode::dwgInFields @0x1c178740（TEntityBase 公共头 +
//     byte nodeVer(<2) + byte +0x150 + byte 接口数 + TPipeInterface::DwgInFields + string +0x198），随后
//     byte eqVer（>=5 → 0x12d）；eqVer<4 legacy：硬指针 +0x1a0/+0x1a8（句柄流）→ string +0x200 →
//     Point3d +0x1d0 → Point3d +0x1e8 → Vector3d +0x1b8 → double +0x208 → bool +0x220 → byte +0x1b0 →
//     double +0x210 → double +0x218；eqVer 2/3 追加 4×double(+0x228..+0x240) 且 eqVer>2 追加 bool +0x248；
//     eqVer==4 走 TgDataEncrypt::TDReadItem（byte eqKey + 加密文本串；点/向量仍为主流 3×BitDouble）。
//   - TEntityBase::DwgInFields @0x1c49bf40（tch_kernal.arx SHA 0983e339…）：ver<9 旧路（d8/d10/tbf/
//     TEntityFields count/XDataMap）；ver>=9 新路（byte ver18 + 布局 GUID + TgDataEncrypt 加密 d8/d10/tbf/
//     末尾字节 + TEntityFields count/XDataMap/GUID2）。
//   - TgDataEncrypt::TDReadItem/TDReadDouble/TDReadUInt8/TDReadBoolean（0x1c4ad7c0/0x1c4ad1d0/0x1c4ac880）
//     经 FUN_1c4ae310 → FUN_1c531c30/FUN_1c531d60：keyVer<0x10 直读；0x11/0x12 读加密串并解码。
//     Point3d/Vector3d 的 TDReadItem（0x1c4ada30/0x1c4ae280）对 keyVer>=0x11 主流读 3×double 后按
//     流内序 (Y,Z,X) 重排（与 TchTextDecoder 同源）。
//   - 2D：TDbEquipment::ExplodeOrDraw2d @0x1c0428f0 → _ExplodeOrDraw2d @0x1c048aa0：块引用（+0x1a0 块记录句柄、
//     +0x1e8 插入点、+0x1b8 方向角、GetInsertScale @0x1c043740 缩放/镜像）。块定义内容不在实体载荷内 →
//     仅输出插入定位点（1 点折线，View 渲染为定位标记（×）、非真实符号几何；块内/纸面 Space != null 跳过），
//     块引用几何不重建（披露）。
//   - 未观测分支（其它 ver/ver18/eqVer/eqKey、未观测的 ver×eqVer 交叉组合、非空 XDataMap/TEntityFields、
//     接口数≠0、+0x150≠1、镜像位 >3、非有限值、点/向量/加密串损坏）一律 fail-closed 返回 null。

using System.Globalization;

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchEquipmentGeom(
    int Version,
    double ScaleD8,
    double ScaleD10,
    int Flags,
    int NodeVersion,
    int NodeFlag150,
    string NodeLabel,
    int EquipmentVersion,
    int EncryptionKey,
    string Label,
    ulong Block2dHandle,
    ulong Block3dHandle,
    double LocationX,
    double LocationY,
    double LocationZ,
    double InsertX,
    double InsertY,
    double InsertZ,
    double DirectionX,
    double DirectionY,
    double DirectionZ,
    double ScaleX,
    bool Flag220,
    int MirrorFlags,
    double Field210,
    double Field218,
    double Field228,
    double Field230,
    double Field238,
    double Field240,
    bool AutoScale,
    string? LayoutGuid,
    string? BaseGuid,
    IReadOnlyList<(double X, double Y)> InsertMarker);

public static class TchEquipmentDecoder
{
    private const int KeyV8 = 0x11;

    public static TchEquipmentGeom? Decode(byte[]? main, byte[]? textStream, byte[]? handleStream = null)
    {
        if (main is null || main.Length == 0) return null;
        if (handleStream is null || handleStream.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            if (r.ReadBits(8) is not ulong verRaw) return null;
            int ver = (int)verRaw;
            // 观测容器：ver=5（AC1018 内联串）/ ver=6（AC1027 文本流）/ ver=10（V8 加密文本流）。
            if (ver is not (5 or 6 or 10)) return null;

            bool useText = ver != 5;
            if (useText && textStream is not { Length: > 0 }) return null;
            TchBitReader? tr = useText ? new TchBitReader(textStream!) : null;
            string? ReadStr() => useText
                ? TchPayloadCodec.ReadUtf16String(tr!)
                : TchPayloadCodec.ReadInlineAnsi(r);

            double d8, d10;
            int flags = 0;
            string? layoutGuid = null;
            string? baseGuid = null;
            int layout = 0;
            int xor = 0;

            if (ver == 10)
            {
                if (r.ReadBits(8) is not ulong keyRaw || keyRaw != KeyV8) return null;
                layoutGuid = ReadStr();
                if (layoutGuid is null || !layoutGuid.StartsWith("{", StringComparison.Ordinal)) return null;
                layout = TchPayloadCodec.LayoutOf(layoutGuid);
                if (layout < 0) return null;
                (int xKey, int yKey) = TchEncDim2Decoder.Keys(KeyV8, layout);
                xor = (xKey >> 8) & 0xff;
                string? sD8 = ReadStr();
                string? sD10 = ReadStr();
                string? sFlags = ReadStr();
                double? vd8 = TryDecDouble(sD8, yKey, xor);
                double? vd10 = TryDecDouble(sD10, yKey, xor);
                int? vFlags = TryDecInt(sFlags, yKey, xor);
                if (vd8 is null || vd10 is null || !Finite(vd8.Value, vd10.Value)) return null;
                // TEntityBase ver>=9 仅观测 flags==0（列表计数/handle 流软指针均未观测 → fail-closed）。
                if (vFlags != 0) return null;
                d8 = vd8.Value;
                d10 = vd10.Value;
                flags = 0;
                if (r.ReadBitLong() is not 0) return null; // TEntityFields count 实测恒 0
                if (!ReadEmptyXDataMap(r, ReadStr)) return null;
                baseGuid = ReadStr();
                if (baseGuid is null || !baseGuid.StartsWith("{", StringComparison.Ordinal)) return null;
                // TEntityBase ver>=10 末尾字节（TgDataEncrypt 读出；观测恒 0）。
                if (TryDecInt(ReadStr(), yKey, xor) != 0) return null;
            }
            else
            {
                double? vd8 = TchPayloadCodec.ReadBitDouble(r);
                double? vd10 = TchPayloadCodec.ReadBitDouble(r);
                if (vd8 is null || vd10 is null || !Finite(vd8.Value, vd10.Value)) return null;
                if (r.ReadBits(8) is not ulong tbf || tbf != 0) return null;
                d8 = vd8.Value;
                d10 = vd10.Value;
                if (r.ReadBitLong() is not 0) return null; // TEntityFields count 实测恒 0
                if (ver > 5 && !ReadEmptyXDataMap(r, ReadStr)) return null;
            }

            // —— TDbPipeNode legacy（nodeVer < 2）——
            if (r.ReadBits(8) is not ulong nodeVerRaw || nodeVerRaw > 1) return null;
            int nodeVer = (int)nodeVerRaw;
            // +0x150：标本恒为 1（TDbEquipment 构造器初值）；其它值未观测 → fail-closed。
            if (r.ReadBits(8) is not 1UL) return null;
            // 接口表：标本恒 0 接口（TPipeInterface 字段未消费）；非 0 未观测 → fail-closed。
            if (r.ReadBits(8) is not 0UL) return null;
            string? nodeLabel = ReadStr();
            if (nodeLabel is null) return null;
            nodeLabel = nodeLabel.TrimEnd('\0');

            // —— TDbEquipment own ——
            if (r.ReadBits(8) is not ulong eqVerRaw) return null;
            int eqVer = (int)eqVerRaw;
            // 观测分支：eqVer==3（legacy 2/3 支路）与 eqVer==4（TgDataEncrypt 支路）。
            if (eqVer is not (3 or 4)) return null;
            // 观测组合仅 (ver=5|6, eqVer=3) 与 (ver=10, eqVer=4)；交叉组合 (ver=10, eqVer=3) 与
            // (ver=5|6, eqVer=4) 未观测 → fail-closed（spec §5/§7）。
            if (eqVer == 3 && ver == 10) return null;
            if (eqVer == 4 && ver != 10) return null;

            var hr = TchHandleReader.Create(handleStream)!;
            ulong? block2d = hr.ReadHandle();
            if (block2d is null) return null;
            ulong? block3d = hr.ReadHandle();
            if (block3d is null) return null;

            string? label;
            double locX, locY, locZ, insX, insY, insZ, dirX, dirY, dirZ;
            double d208, d210, d218, d228, d230, d238, d240;
            int flag220, mirror, autoScale;
            int encKey = 0;

            if (eqVer == 3)
            {
                label = ReadStr();
                if (label is null) return null;
                label = label.TrimEnd('\0');
                if (!TryPoint(r, out var loc) || !TryPoint(r, out var ins) || !TryPoint(r, out var dir))
                    return null;
                locX = loc.X; locY = loc.Y; locZ = loc.Z;
                insX = ins.X; insY = ins.Y; insZ = ins.Z;
                dirX = dir.X; dirY = dir.Y; dirZ = dir.Z;

                double? vd208 = TchPayloadCodec.ReadBitDouble(r);
                bool? flag220Bit = r.ReadBit();
                ulong? mirrorRaw = r.ReadBits(8);
                double? vd210 = TchPayloadCodec.ReadBitDouble(r);
                double? vd218 = TchPayloadCodec.ReadBitDouble(r);
                if (vd208 is null || flag220Bit is null || mirrorRaw is null || vd210 is null || vd218 is null)
                    return null;
                double? vd228 = TchPayloadCodec.ReadBitDouble(r);
                double? vd230 = TchPayloadCodec.ReadBitDouble(r);
                double? vd238 = TchPayloadCodec.ReadBitDouble(r);
                double? vd240 = TchPayloadCodec.ReadBitDouble(r);
                bool? autoScaleBit = r.ReadBit();
                if (vd228 is null || vd230 is null || vd238 is null || vd240 is null || autoScaleBit is null)
                    return null;

                // 镜像位仅 bit0（Y 翻转）/bit1（X 翻转）被 GetInsertScale 消费；其余位未观测 → fail-closed。
                if (mirrorRaw.Value > 3) return null;
                if (!Finite(locX, locY, locZ, insX, insY, insZ, dirX, dirY, dirZ,
                        vd208.Value, vd210.Value, vd218.Value,
                        vd228.Value, vd230.Value, vd238.Value, vd240.Value))
                    return null;
                d208 = vd208.Value;
                d210 = vd210.Value;
                d218 = vd218.Value;
                d228 = vd228.Value;
                d230 = vd230.Value;
                d238 = vd238.Value;
                d240 = vd240.Value;
                flag220 = flag220Bit.Value ? 1 : 0;
                mirror = (int)mirrorRaw.Value;
                autoScale = autoScaleBit.Value ? 1 : 0;
            }
            else // eqVer == 4（上方组合守卫已保证 ver == 10）
            {
                if (r.ReadBits(8) is not ulong eqKeyRaw || eqKeyRaw != KeyV8) return null;
                encKey = (int)eqKeyRaw;
                (int xKey, int yKey) = TchEncDim2Decoder.Keys(encKey, layout);
                int eqXor = (xKey >> 8) & 0xff;

                label = ReadStr();
                if (label is null) return null;
                label = label.TrimEnd('\0');

                // TgDataEncrypt Point3d/Vector3d：主流 3×BitDouble，流内序 (Y,Z,X)（RE @0x1c4ada30/0x1c4ae280）。
                if (!TryRawTriple(r, out var r1) || !TryRawTriple(r, out var r2) || !TryRawTriple(r, out var rv))
                    return null;
                locX = r1.Z; locY = r1.X; locZ = r1.Y;
                insX = r2.Z; insY = r2.X; insZ = r2.Y;
                dirX = rv.Z; dirY = rv.X; dirZ = rv.Y;
                if (!Finite(locX, locY, locZ, insX, insY, insZ, dirX, dirY, dirZ)) return null;

                double? vd208 = TryDecDouble(ReadStr(), yKey, eqXor);
                int? vFlag220 = TryDecInt(ReadStr(), yKey, eqXor);
                int? vMirror = TryDecInt(ReadStr(), yKey, eqXor);
                double? vd210 = TryDecDouble(ReadStr(), yKey, eqXor);
                double? vd218 = TryDecDouble(ReadStr(), yKey, eqXor);
                double? vd228 = TryDecDouble(ReadStr(), yKey, eqXor);
                double? vd230 = TryDecDouble(ReadStr(), yKey, eqXor);
                double? vd238 = TryDecDouble(ReadStr(), yKey, eqXor);
                double? vd240 = TryDecDouble(ReadStr(), yKey, eqXor);
                int? vAuto = TryDecInt(ReadStr(), yKey, eqXor);
                if (vd208 is null || vFlag220 is not (0 or 1) || vMirror is null || vd210 is null || vd218 is null
                    || vd228 is null || vd230 is null || vd238 is null || vd240 is null
                    || vAuto is not (0 or 1))
                    return null;
                if (vMirror.Value < 0 || vMirror.Value > 3) return null;
                if (!Finite(vd208.Value, vd210.Value, vd218.Value,
                        vd228.Value, vd230.Value, vd238.Value, vd240.Value))
                    return null;
                d208 = vd208.Value;
                d210 = vd210.Value;
                d218 = vd218.Value;
                d228 = vd228.Value;
                d230 = vd230.Value;
                d238 = vd238.Value;
                d240 = vd240.Value;
                flag220 = vFlag220.Value;
                mirror = vMirror.Value;
                autoScale = vAuto.Value;
            }

            // 块引用插入定位点（_ExplodeOrDraw2d @0x1c048aa0：+0x1e8 插入点；块定义内容不重建）。
            var marker = new[] { (insX, insY) };
            return new TchEquipmentGeom(
                ver, d8, d10, flags, nodeVer, 1, nodeLabel, eqVer, encKey, label,
                block2d.Value, block3d.Value,
                locX, locY, locZ, insX, insY, insZ, dirX, dirY, dirZ,
                d208, flag220 != 0, mirror, d210, d218, d228, d230, d238, d240, autoScale != 0,
                layoutGuid, baseGuid, marker);
        }
        catch
        {
            return null;
        }
    }

    // XDataMap：标本恒为空表（BEGIN 后直接 END）；非空条目语义未被 TDbEquipment 消费且未观测 → fail-closed。
    private static bool ReadEmptyXDataMap(TchBitReader r, Func<string?> readStr)
    {
        string? begin = readStr();
        if (begin is null || !begin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
            return false;
        string? next = readStr();
        return next is not null && next.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal);
    }

    // TgDataEncrypt 串解码（keyVer>=0x11 支路，镜像 TchEncDim2Decoder.Dec 的字符级变换；此处需原文串以区分浮点/整数）。
    private static string? DecString(string? s, int y, int xor)
    {
        if (s is null || s.Length < 2 || (s.Length & 1) != 0) return null;
        var chars = new char[s.Length / 2];
        for (int i = 0; i < chars.Length; i++)
        {
            char c0 = s[i * 2];
            char c1 = s[(i * 2) + 1];
            if (c0 > 0xFF || c1 > 0xFF) return null;
            int v = (((c0 - y) * 26) + (c1 - y)) ^ xor;
            chars[i] = (char)(v & 0xffff);
        }
        string t = new string(chars);
        // FUN_1c531d60：keyVer>0x10 删除前两字符（0x12 额外一次）后再删下标 1。keyVer==0x11 支路：
        t = t.Length > 0 ? t.Substring(1) : t;
        if (t.Length > 1) t = t.Substring(0, 1) + t.Substring(2);
        if (t.Length == 0 || t.Length > 64) return null;
        foreach (char c in t)
        {
            if (!(char.IsAsciiDigit(c) || c is '+' or '-' or '.' or 'e' or 'E')) return null;
        }
        return t;
    }

    private static double? TryDecDouble(string? s, int y, int xor)
    {
        string? plain = DecString(s, y, xor);
        if (plain is null) return null;
        // 仅解析，不做有限性过滤：明文 "1e400" 通过 DecString 白名单并溢出为 ±Inf；
        // 非有限值一律由调用方 Finite 守卫拒绝（ver10 d8/d10 头部守卫、eqVer4 标量守卫）。
        if (!double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return null;
        return v;
    }

    private static int? TryDecInt(string? s, int y, int xor)
    {
        string? plain = DecString(s, y, xor);
        if (plain is null) return null;
        if (!int.TryParse(plain, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) return null;
        return v;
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

    // 加密点/向量流内 3×double 原始顺序（X 槽=流内第 1 个=Y、Y 槽=第 2 个=Z、Z 槽=第 3 个=X）。
    private static bool TryRawTriple(TchBitReader r, out (double X, double Y, double Z) p)
    {
        p = default;
        double? a = TchPayloadCodec.ReadBitDouble(r);
        double? b = TchPayloadCodec.ReadBitDouble(r);
        double? c = TchPayloadCodec.ReadBitDouble(r);
        if (a is null || b is null || c is null) return false;
        p = (a.Value, b.Value, c.Value);
        return true;
    }

    private static bool Finite(params double[] values)
    {
        foreach (double v in values) if (!double.IsFinite(v)) return false;
        return true;
    }
}
