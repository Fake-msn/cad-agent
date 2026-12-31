// TCH_BLOCK_INSERT（TDbBlockInsert，父类 AcDbBlockReference + TEntityBase）结构化解码 + 插入定位点。
// RE 依据：docs/superpowers/specs/2026-12-31-tch-patharray-blockinsert-design.md §2（tch_kernal.arx SHA 0983e339…）
//   - TDbBlockInsert 注册：TDbBlockInsert::rxInit @0x1c4e8440 / 0x1c4e84e0（newAcRxClass("TDbBlockInsert",
//     "AcDbBlockReference", …, "TCH_BLOCK_INSERT", …)）；ctor @0x1c4e6c60（AcDbBlockReference + TEntityBase@+0x18；
//     +0x150 mask=0、+0x158 2D 块 id=0）。
//   - TDbBlockInsert::dwgInFields @0x1c4e8100：AcDbEntity::dwgInFields（公共实体段，由 ACadSharp 公共读取消费）→
//     byte ver（>4 → 0x12d）→ byte mask（+0x150，GetMaskFlag；IsMultiView @0x1c4e79d0 = bit2）→ ver==1 时块 id 由
//     _Get2DBlockId @0x1c4e7d40（基类 blockTableRecord → GetBlock2dFromBlock3d）派生，否则 filer+0x88 硬指针 +0x158
//     （句柄流）→ ver==2 且 IsMultiView 且宿主文档时 mask |= 8 → ver>3 时 TEntityBase::DwgInFields @0x1c49bf40
//     （+0x18）→ filer+0x38（无载荷消费）。
//   - 标本（arch-s1 AC1027，8 实例）实测类数据布局：先为 AcDbBlockReference 标准字段块（插入点 3BD、dataFlags 2bit
//     + 缩放、旋转 BD、挤出 3BD、hasAtts 1bit；解析边界与后续 own/TEntityBase 精确对齐 8/8），随后 TDbBlockInsert own
//     （ver=4、mask=0、硬指针句柄流），随后 TEntityBase ver>=9 新路（ver18=0x11、布局 GUID、TgDataEncrypt 文本流串
//     d8/d10/tbf=1/计数=5（ver>6 存 n+5 → 0 指针）、空 XDataMap、GUID2、末尾字节）。非 (ver=4 / mask=0 /
//     TEntityBase ver=10 / key=0x11) 等未观测组合一律 fail-closed 返回 null。
//   - 插入变换来源：插入点/缩放/旋转/挤出取自 AcDbBlockReference 字段块；块定义（块表记录句柄 +0x1176）内容不在
//     TCH 载荷内 → 仅在插入点输出 1 点定位标记（同 TCH_EQUIPMENT/阀门/法兰口径），块内几何不重建（披露）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchBlockInsertGeom(
    int Version,
    double InsertX,
    double InsertY,
    double InsertZ,
    int ScaleDataFlags,
    double ScaleX,
    double ScaleY,
    double ScaleZ,
    double RotationRad,
    double NormalX,
    double NormalY,
    double NormalZ,
    bool HasAttributes,
    int MaskFlags,
    ulong BlockTableHandle,
    ulong Block2dHandle,
    int EntityBaseVersion,
    int KeyVersion,
    double ScaleD8,
    double ScaleD10,
    int TbfFlags,
    string LayoutGuid,
    string BaseGuid,
    IReadOnlyList<(double X, double Y)> InsertMarker);

public static class TchBlockInsertDecoder
{
    private const int KeyV8 = 0x11;

    public static TchBlockInsertGeom? Decode(byte[]? main, byte[]? textStream = null, byte[]? handleStream = null)
    {
        if (main is null || main.Length == 0) return null;
        if (textStream is not { Length: > 0 }) return null;
        if (handleStream is null || handleStream.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);

            // —— AcDbBlockReference 标准字段块（标本类数据起始；见文件头注释）——
            double? ix = ReadStrict(r);
            double? iy = ReadStrict(r);
            double? iz = ReadStrict(r);
            if (ix is null || iy is null || iz is null || !Finite(ix.Value, iy.Value, iz.Value))
                return null;
            if (r.ReadBits(2) is not ulong scaleFlagsRaw) return null;
            int scaleFlags = (int)scaleFlagsRaw;
            // 仅观测 0（X 原始 double + Y/Z WithDefault(X)）与 2（单值三轴同缩放）；1/3 未观测 → fail-closed。
            if (scaleFlags is not (0 or 2)) return null;
            double sx, sy, sz;
            if (scaleFlags == 0)
            {
                double? x = ReadRawDouble(r);
                double? y = x is null ? null : ReadWithDefault(r, x.Value);
                double? z = x is null ? null : ReadWithDefault(r, x.Value);
                if (x is null || y is null || z is null || !Finite(x.Value, y.Value, z.Value))
                    return null;
                sx = x.Value;
                sy = y.Value;
                sz = z.Value;
            }
            else
            {
                double? x = ReadRawDouble(r);
                if (x is null || !double.IsFinite(x.Value)) return null;
                sx = sy = sz = x.Value;
            }
            double? rot = ReadStrict(r);
            double? nx = ReadStrict(r);
            double? ny = ReadStrict(r);
            double? nz = ReadStrict(r);
            if (rot is null || nx is null || ny is null || nz is null
                || !Finite(rot.Value, nx.Value, ny.Value, nz.Value))
                return null;
            // 挤出方向：标本恒 (0,0,1)（平面 OCS=WCS）；其它未观测 → fail-closed。
            if (nx.Value != 0.0 || ny.Value != 0.0 || nz.Value != 1.0) return null;
            if (r.ReadBit() is not false) return null; // hasAtts：属性/owned 对象未重建 → fail-closed

            // —— TDbBlockInsert own ——
            if (r.ReadBits(8) is not 4UL) return null; // 仅观测 ver=4
            if (r.ReadBits(8) is not 0UL) return null; // mask 仅观测 0（IsMultiView 等未观测）

            var hr = TchHandleReader.Create(handleStream)!;
            ulong? blockTable = hr.ReadHandle();
            if (blockTable is null) return null;
            ulong? block2d = hr.ReadHandle();
            if (block2d is null) return null;

            // —— TEntityBase ver>=9 新路（仅观测 ver=10 / key=0x11 / 文本流）——
            if (r.ReadBits(8) is not 10UL) return null;
            if (r.ReadBits(8) is not KeyV8) return null;
            var tr = new TchBitReader(textStream);
            string? guid1 = TchPayloadCodec.ReadUtf16String(tr);
            if (guid1 is null || !guid1.StartsWith("{", StringComparison.Ordinal)) return null;
            int layout = TchPayloadCodec.LayoutOf(guid1);
            if (layout < 0) return null;
            (int X, int Y) = TchEncDim2Decoder.Keys(KeyV8, layout);
            int xor = (X >> 8) & 0xff;

            string? sD8 = TchPayloadCodec.ReadUtf16String(tr);
            string? sD10 = TchPayloadCodec.ReadUtf16String(tr);
            string? sTbf = TchPayloadCodec.ReadUtf16String(tr);
            double? d8 = sD8 is null ? null : TchEncDim2Decoder.Dec(sD8, Y, xor, v10: false);
            double? d10 = sD10 is null ? null : TchEncDim2Decoder.Dec(sD10, Y, xor, v10: false);
            double? tbfD = sTbf is null ? null : TchEncDim2Decoder.Dec(sTbf, Y, xor, v10: false);
            if (d8 is null || d10 is null || tbfD is null) return null;
            if (!Finite(d8.Value, d10.Value)) return null;
            if (!TryInt(tbfD.Value, 0, 255, out int tbfFlags)) return null;
            if (tbfFlags != 1) return null; // 仅观测 tbf==1
            // ver=10 > 6：tbf 列表计数字段存 n+5；观测 5 → 0 个软指针。
            string? sCount = TchPayloadCodec.ReadUtf16String(tr);
            double? countD = sCount is null ? null : TchEncDim2Decoder.Dec(sCount, Y, xor, v10: false);
            if (countD is null || !TryInt(countD.Value, 5, 5, out _)) return null;
            if (r.ReadBitLong() is not 0) return null; // TEntityFields count 实测恒 0
            if (!ReadEmptyXDataMap(tr)) return null;
            string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
            if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
            string? sTail = TchPayloadCodec.ReadUtf16String(tr);
            double? tail = sTail is null ? null : TchEncDim2Decoder.Dec(sTail, Y, xor, v10: false);
            if (tail is null || !TryInt(tail.Value, 0, 0, out _)) return null;

            var marker = new[] { (ix.Value, iy.Value) };
            return new TchBlockInsertGeom(4, ix.Value, iy.Value, iz.Value, scaleFlags, sx, sy, sz,
                rot.Value, nx.Value, ny.Value, nz.Value, false, 0,
                blockTable.Value, block2d.Value, 10, KeyV8, d8.Value, d10.Value, tbfFlags,
                guid1, guid2, marker);
        }
        catch
        {
            return null;
        }
    }

    private static double? ReadStrict(TchBitReader r)
    {
        (double Value, byte Selector)? st = r.ReadBitDoubleStrict();
        return st is null ? null : st.Value.Value;
    }

    /// <summary>定宽 8 字节小端 double（ACadSharp ReadDouble：无压缩选择子）。</summary>
    private static double? ReadRawDouble(TchBitReader r) => r.ReadRawDouble();

    /// <summary>
    /// ACadSharp ReadBitDoubleWithDefault：0→缺省值；1→4 字节覆盖低 4 字节；2→2 字节覆盖字节 4/5 +
    /// 4 字节覆盖字节 0..3；3→完整 RD。
    /// </summary>
    private static double? ReadWithDefault(TchBitReader r, double def)
    {
        long bits = BitConverter.DoubleToInt64Bits(def);
        var arr = new byte[8];
        for (int i = 0; i < 8; i++) arr[i] = (byte)((bits >> (8 * i)) & 0xff);
        if (r.ReadBits(2) is not ulong sel) return null;
        switch (sel)
        {
            case 0:
                return def;
            case 1:
                for (int i = 0; i < 4; i++)
                {
                    if (r.ReadBits(8) is not ulong b) return null;
                    arr[i] = (byte)b;
                }
                break;
            case 2:
                if (r.ReadBits(8) is not ulong b4) return null;
                if (r.ReadBits(8) is not ulong b5) return null;
                arr[4] = (byte)b4;
                arr[5] = (byte)b5;
                for (int i = 0; i < 4; i++)
                {
                    if (r.ReadBits(8) is not ulong b) return null;
                    arr[i] = (byte)b;
                }
                break;
            default:
                return ReadRawDouble(r);
        }
        long outBits = 0;
        for (int i = 0; i < 8; i++) outBits |= (long)arr[i] << (8 * i);
        return BitConverter.Int64BitsToDouble(outBits);
    }

    // XDataMap：标本恒为空表（BEGIN 后直接 END）；非空条目未观测 → fail-closed。
    private static bool ReadEmptyXDataMap(TchBitReader tr)
    {
        string? begin = TchPayloadCodec.ReadUtf16String(tr);
        if (begin is null || !begin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
            return false;
        string? next = TchPayloadCodec.ReadUtf16String(tr);
        return next is not null && next.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal);
    }

    private static bool Finite(params double[] values)
    {
        foreach (double v in values) if (!double.IsFinite(v)) return false;
        return true;
    }

    private static bool TryInt(double v, long min, long max, out int result)
    {
        result = 0;
        if (!double.IsFinite(v) || v < min || v > max) return false;
        double rounded = Math.Round(v);
        if (Math.Abs(v - rounded) > 1e-6) return false;
        result = (int)rounded;
        return true;
    }
}
