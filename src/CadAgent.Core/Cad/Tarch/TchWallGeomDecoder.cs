// 天正 TCH_WALL 几何解码器（中心线折线 p1→p2；bulge 非 0 时按圆弧采样）。
// 依据：outputs/tch-geom-scene/13-wall-geometry.md（RE 取证 + 标本实测）
//   - AC1027（textBytes 非 null，V8/V10 加密路）：ver 10/11 → ver18 17/18 → TEntityBase 前置
//     （fieldCnt=BitLong（须 0）+ TDbXDataMap 文本/主流扫描 + GUID2/layout 文本）→ own 闸 12
//     → ver18own 17/18 → p1/p2 各 3×BitDouble（流序 (a,b,c) → 世界 X=c, Y=a, Z=b）
//     → bulge（加密串，文本 ti 位）。
//   - AC1018（textBytes 为 null，V5 内联路）：ver 1..6（s3 实测 5 / elec-01 实测 6）→ TEntityBase
//     V5 阶梯（d8/d10/tbf+计数/fieldCnt；ver>5 另有内联 XDataMap 串块）→ own 闸：
//       v=7   → 0x55 字节混淆 blob（头低 nibble=0xA，blob[i]=key^swapNibbles(blob[i])）
//       v=8/9 → 0x55 字节混淆 blob（头低 nibble=0xB，仅 blob[i]^=key，无 nibble 交换；elec-01 实测 9）
//     → p1/p2/bulge 小端 double（标准 X,Y,Z）。
// 结构不符 / 坐标非有限 → 返回 null（不猜、不抛）；零 I/O、确定性。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH_WALL 几何解码（AC1027 V8/V10 加密路 + AC1018 V5 blob 路）。</summary>
public static class TchWallGeomDecoder
{
    private const string XDataBegin = "TDBXDATAMAP_BLOCK_BEGIN_";
    private const string XDataEnd = "TDBXDATAMAP_BLOCK_END_";
    private const int V5BlobLen = 0x55;
    private const int ArcSegments = 8;
    // 作用：bulge 非零判定门槛（|bulge| ≤ 此值按直线段，否则触发圆弧采样）；量纲：无量纲（bulge = tan(sweep/4)）；说明：仅作门槛、不声称数值稳定——BuildArcPoints 的 offset 含 1/bulge，|bulge| 刚过 1e-12 时 1/bulge 仍可达 1e9~1e12 放大区——来源：工程估计（本仓切片口径，无上游地址/实测校准）。
    private const double BulgeEpsilon = 1e-12;

    /// <summary>
    /// 解一条 TCH_WALL → 几何记录（中心线折线；bulge 非 0 且弦长 &gt; 0 时圆弧采样 8 段）。
    /// 结构不符（版本/闸值/nibble/截断/非有限坐标）→ null。
    /// </summary>
    public static TchGeomRecord? Decode(
        string handle, string? layer, string? space, byte[] classBytes, byte[]? textBytes)
    {
        if (classBytes is null || classBytes.Length == 0)
        {
            return null;
        }
        try
        {
            return textBytes is { Length: > 0 }
                ? DecodeAc1027(handle, layer, space, classBytes, textBytes)
                : DecodeAc1018(handle, layer, space, classBytes);
        }
        catch
        {
            return null;
        }
    }

    // —— AC1018（V5 内联路） ——

    private static TchGeomRecord? DecodeAc1018(
        string handle, string? layer, string? space, byte[] classBytes)
    {
        var r = new TchBitReader(classBytes);
        ulong? verB = r.ReadBits(8);
        if (verB is null || verB.Value < 1 || verB.Value > 6)
        {
            return null;
        }
        long ver = (long)verB.Value;
        if (ver > 1 && r.ReadBitDouble() is null)
        {
            return null; // d8
        }
        if (ver > 2 && r.ReadBitDouble() is null)
        {
            return null; // d10
        }
        if (ver > 3)
        {
            ulong? tbfB = r.ReadBits(8);
            if (tbfB is null)
            {
                return null;
            }
            ulong tbf = tbfB.Value;
            // 计数 > 0 需按句柄流跳过（本切片不读句柄流）→ 拒收（真实墙两计数均为 0）。
            if ((tbf & 1) != 0)
            {
                ulong? cnt = r.ReadBits(8);
                if (cnt is null || cnt.Value != 0)
                {
                    return null;
                }
            }
            if ((tbf & 2) != 0)
            {
                ulong? cnt = r.ReadBits(8);
                if (cnt is null || cnt.Value != 0)
                {
                    return null;
                }
            }
        }
        if (ver > 4)
        {
            long? fieldCnt = r.ReadBitLong();
            if (fieldCnt is null || fieldCnt.Value != 0)
            {
                return null; // TEntityFields count（实测恒 0）
            }
        }
        if (ver > 5)
        {
            // XDataMap（ver>5 内联串块）：BEGIN → [key → BitLong 类型码/值] → END
            string? first = ReadInlineText(r);
            if (first != XDataBegin)
            {
                return null;
            }
            while (true)
            {
                string? xkey = ReadInlineText(r);
                if (xkey is null)
                {
                    return null;
                }
                if (xkey == XDataEnd)
                {
                    break;
                }
                long? ty = r.ReadBitLong();
                if (ty is null)
                {
                    return null;
                }
                switch (ty.Value)
                {
                    case 3:
                        if (r.ReadBitLong() is null) return null;
                        break;
                    case 5:
                        if (r.ReadBitDouble() is null) return null;
                        break;
                    case 8:
                        if (ReadInlineText(r) is null) return null;
                        break;
                    case 0x4005:
                    case 0x4006:
                    case 0x4007:
                    case 0x4008:
                        if (r.ReadBitDouble() is null || r.ReadBitDouble() is null || r.ReadBitDouble() is null)
                        {
                            return null;
                        }
                        break;
                    case 0x4009:
                        if (ReadInlineText(r) is null) return null;
                        break;
                    default:
                        return null; // 未覆盖的 XDataMap 类型码
                }
            }
        }

        // own 闸：v=7 → blob 0x55（头 nibble 0xA，swap+XOR）；v=8/9 → blob 0x55（头 nibble 0xB，仅 XOR）
        ulong? vB = r.ReadBits(8);
        if (vB is null || (vB.Value != 7 && vB.Value != 8 && vB.Value != 9))
        {
            return null; // 其它闸（v=10/11/…）本切片未覆盖
        }
        bool swapXor = vB.Value == 7;
        byte expectedNibble = (byte)(swapXor ? 0x0A : 0x0B);
        var blob = new byte[V5BlobLen];
        for (int i = 0; i < blob.Length; i++)
        {
            ulong? b = r.ReadBits(8);
            if (b is null)
            {
                return null;
            }
            blob[i] = (byte)b.Value;
        }
        if ((blob[0] & 0x0f) != expectedNibble)
        {
            return null;
        }
        byte key = blob[0];
        for (int i = 1; i < blob.Length; i++)
        {
            byte d = blob[i];
            if (swapXor)
            {
                d = (byte)((d >> 4) | (d << 4));
            }
            blob[i] = (byte)(key ^ d);
        }

        // 字段（小端 IEEE754）：p1=(+1,+9,+0x11)，p2=(+0x19,+0x21,+0x29)，bulge=+0x31
        double x1 = BlobDouble(blob, 0x01);
        double y1 = BlobDouble(blob, 0x09);
        double x2 = BlobDouble(blob, 0x19);
        double y2 = BlobDouble(blob, 0x21);
        double bulge = BlobDouble(blob, 0x31);
        return BuildWall(handle, layer, space, x1, y1, x2, y2, bulge);
    }

    private static double BlobDouble(byte[] blob, int offset)
    {
        long bits = 0;
        for (int i = 0; i < 8; i++)
        {
            bits |= (long)blob[offset + i] << (8 * i);
        }
        return BitConverter.Int64BitsToDouble(bits);
    }

    /// <summary>AC1018 内联 ASCII 串：BitShort 长度 + 逐字节 8 位（去 NUL，同 TchDim2V5Decoder）。</summary>
    private static string? ReadInlineText(TchBitReader r)
    {
        long? len = r.ReadBitShort();
        if (len is null)
        {
            return null;
        }
        if (len.Value <= 0)
        {
            return string.Empty;
        }
        if (len.Value > 4096)
        {
            return null;
        }
        var buf = new byte[len.Value];
        for (int i = 0; i < buf.Length; i++)
        {
            ulong? b = r.ReadBits(8);
            if (b is null)
            {
                return null;
            }
            buf[i] = (byte)b.Value;
        }
        return System.Text.Encoding.ASCII.GetString(buf).Replace("\0", "");
    }

    // —— AC1027（V8/V10 加密路） ——

    private static TchGeomRecord? DecodeAc1027(
        string handle, string? layer, string? space, byte[] classBytes, byte[] textBytes)
    {
        IReadOnlyList<string> strs = TchEncDim2Decoder.ReadTextStrings(textBytes);
        if (strs.Count < 4)
        {
            return null;
        }
        string guid = strs[0];
        if (!guid.StartsWith("{", StringComparison.Ordinal) || guid.Length < 32)
        {
            return null;
        }
        if (!char.IsDigit(guid[4]) || !char.IsDigit(guid[16]) || !char.IsDigit(guid[30]))
        {
            return null;
        }
        int layout = (guid[4] - '0') * 100 + (guid[16] - '0') * 10 + (guid[30] - '0');

        var r = new TchBitReader(classBytes);
        ulong? verB = r.ReadBits(8);
        if (verB is null || (verB.Value != 10 && verB.Value != 11))
        {
            return null; // 加密路只覆盖 V8(10)/V10(11)
        }
        ulong? ver18B = r.ReadBits(8);
        if (ver18B is null || (ver18B.Value != 17 && ver18B.Value != 18))
        {
            return null;
        }

        // TEntityFields count（主流 BitLong，实测 0）
        long? fieldCnt = r.ReadBitLong();
        if (fieldCnt is null || fieldCnt.Value != 0)
        {
            return null;
        }

        // TDbXDataMap：文本流扫描（BEGIN 前置为 TEntityBase 加密串：d8/d10/tbf + tbf&1/&2 计数）
        int nText = strs.Count;
        int ti = 1;
        while (ti < nText && strs[ti] != XDataBegin)
        {
            ti++;
        }
        if (ti >= nText)
        {
            return null;
        }
        ti++; // 过 BEGIN
        while (ti < nText && strs[ti] != XDataEnd)
        {
            ti++; // key 串
            long? ty = r.ReadBitLong();
            if (ty is null)
            {
                return null;
            }
            switch (ty.Value)
            {
                case 3:
                    if (r.ReadBitLong() is null) return null;
                    break;
                case 5:
                    if (r.ReadBitDouble() is null) return null;
                    break;
                case 8:
                    ti++;
                    break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                    if (r.ReadBitDouble() is null || r.ReadBitDouble() is null || r.ReadBitDouble() is null)
                    {
                        return null;
                    }
                    break;
                case 0x4009:
                    ti++;
                    break;
                default:
                    return null; // 未覆盖的 XDataMap 类型码
            }
        }
        if (ti >= nText)
        {
            return null;
        }
        ti++; // 过 END
        if (ti < nText && strs[ti].StartsWith("{", StringComparison.Ordinal))
        {
            ti++; // GUID2
        }
        if (ti >= nText)
        {
            return null;
        }
        ti++; // layout 文本（this[0x120]）

        // own 闸：v==12 → ver18own（17/18）
        ulong? vB = r.ReadBits(8);
        if (vB is null || vB.Value != 12)
        {
            return null;
        }
        ulong? ver18ownB = r.ReadBits(8);
        if (ver18ownB is null || (ver18ownB.Value != 17 && ver18ownB.Value != 18))
        {
            return null;
        }

        // p1/p2：各 3×BitDouble，流内顺序 (a,b,c) → 世界 X=c, Y=a, Z=b
        if (r.ReadBitDouble() is not double a1 || r.ReadBitDouble() is not double b1 || r.ReadBitDouble() is not double c1
            || r.ReadBitDouble() is not double a2 || r.ReadBitDouble() is not double b2 || r.ReadBitDouble() is not double c2)
        {
            return null;
        }
        _ = b1;
        _ = b2;

        // 文本串解密（Keys/Dec 复用 dim2 加密路）：d8/d10/tbf + tbf&1/&2 计数字符串
        (int keyX, int keyY) = TchEncDim2Decoder.Keys((int)ver18ownB.Value, layout);
        int xor = (keyX >> 8) & 0xff;
        bool v10Key = ver18ownB.Value == 0x12;

        int tp = 1;
        if (TchEncDim2Decoder.Dec(strs[tp++], keyY, xor, v10Key) is null
            || TchEncDim2Decoder.Dec(strs[tp++], keyY, xor, v10Key) is null
            || TchEncDim2Decoder.Dec(strs[tp++], keyY, xor, v10Key) is not double tbfV)
        {
            return null;
        }
        int tbf = (int)tbfV;
        if ((tbf & 1) != 0)
        {
            if (tp >= nText || TchEncDim2Decoder.Dec(strs[tp++], keyY, xor, v10Key) is null)
            {
                return null;
            }
        }
        if ((tbf & 2) != 0)
        {
            if (tp >= nText || TchEncDim2Decoder.Dec(strs[tp++], keyY, xor, v10Key) is null)
            {
                return null;
            }
        }

        // bulge = 文本 ti 位加密串（缺省/解析失败 → 0）
        double bulge = 0.0;
        if (ti < nText && TchEncDim2Decoder.Dec(strs[ti], keyY, xor, v10Key) is double bulgeV)
        {
            bulge = bulgeV;
        }

        return BuildWall(handle, layer, space, c1, a1, c2, a2, bulge);
    }

    // —— 几何组装 ——

    private static TchGeomRecord? BuildWall(
        string handle, string? layer, string? space,
        double x1, double y1, double x2, double y2, double bulge)
    {
        IReadOnlyList<(double X, double Y)>? points =
            BuildCenterline(x1, y1, x2, y2, bulge);
        if (points is null)
        {
            return null;
        }
        return new TchGeomRecord(handle, "TCH_WALL", layer, space,
            new[] { new TchGeomPolyline(points, false) });
    }

    /// <summary>
    /// 墙基类中心线折线采样（TCH_WALL / TCH_CURTAIN_WALL 共用）：坐标非有限 → null；
    /// bulge 非有限按 0；|bulge|&gt;1e-12 且弦长&gt;0 时圆弧采样 8 段，否则两点直线。
    /// </summary>
    internal static IReadOnlyList<(double X, double Y)>? BuildCenterline(
        double x1, double y1, double x2, double y2, double bulge)
    {
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
        {
            return null;
        }
        if (!double.IsFinite(bulge))
        {
            bulge = 0.0;
        }
        double dx = x2 - x1;
        double dy = y2 - y1;
        double chord = Math.Sqrt(dx * dx + dy * dy);
        if (Math.Abs(bulge) > BulgeEpsilon && chord > 0 && double.IsFinite(chord))
        {
            return BuildArcPoints(x1, y1, x2, y2, dx, dy, chord, bulge);
        }
        return new[] { (x1, y1), (x2, y2) };
    }

    /// <summary>
    /// 标准 bulge 圆弧采样：sweep = 4*atan(bulge)；中心 = 弦中点 + 左法向 * L * 0.25*(1/bulge - bulge)；
    /// 半径 R = L*(1+bulge²)/(4|bulge|)；在 [start, start+sweep] 等分 8 段（端点取原值）。
    /// </summary>
    private static IReadOnlyList<(double X, double Y)> BuildArcPoints(
        double x1, double y1, double x2, double y2,
        double dx, double dy, double chord, double bulge)
    {
        double mx = (x1 + x2) * 0.5;
        double my = (y1 + y2) * 0.5;
        double offset = chord * 0.25 * (1.0 / bulge - bulge);
        double cx = mx + (-dy / chord) * offset;
        double cy = my + (dx / chord) * offset;
        double radius = chord * (1.0 + bulge * bulge) / (4.0 * Math.Abs(bulge));
        double startAngle = Math.Atan2(y1 - cy, x1 - cx);
        double sweep = 4.0 * Math.Atan(bulge);
        var pts = new List<(double X, double Y)>(ArcSegments + 1) { (x1, y1) };
        for (int k = 1; k < ArcSegments; k++)
        {
            double ang = startAngle + sweep * k / ArcSegments;
            pts.Add((cx + radius * Math.Cos(ang), cy + radius * Math.Sin(ang)));
        }
        pts.Add((x2, y2));
        return pts;
    }
}
