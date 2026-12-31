// TCH_SPACE（TDbSpace）结构化解码 + 房间路径边界几何 + 房间文本/面积/填充元数据。
// RE 依据：docs/superpowers/specs/2026-12-29-tch-space-fields-design.md §2
//   - TEntityBase::DwgInFields（@0x1c49bf40）：d8=TEntityBase+8=PScale(drawing scale)，d10=+0x10=LayoutRotation；
//     TEntityFields 动态字段表（房间显示控制/房间显示方式/填充真彩颜色/粉刷层厚度/房间面积图层）。
//   - TDbSpace::dwgInFields（@0x1c31fe90）：own 4..7 legacy / own 8..9 加密流（同 Batch 17 布局）。
//   - 文本（DrawTextInExplode @0x1c3194a0 / GetNameDistRatio @0x1c31cea0 / GetNameDistRatioPlus @0x1c31cf70 /
//     GetCodeDistRatio @0x1c31c490 / GetAreaDistRatio @0x1c31c320 / GetTextHeight @0x1c082060 /
//     GetTextHeightArea @0x1c31d490 / GetAreaByPrecision @0x1c31c1e0 / IsDim* @0x1c31e480..0x1c31e540）：
//     名称/编号 Y 偏移 = 比例系数 * 文本高 * PScale，绕标签锚点按 LayoutRotation 旋转；面积文本 = (Gross-Deduct)*AreaRatio
//     按全局配置小数位（缺省 2 位）+ 5e-9 格式化，IsDimUnit 时带 m²。
//   - 填充（HasHatch=+0x2a8 bit7；GetHatchStyle +0x360、GetHatchColor +0x368、GetHatchScale +0x378、
//     GetHatchAngle +0x380、GetHatchTrueColor 字段"填充真彩颜色"覆盖 +0x368）。
//   - 孔布尔（GetSubtractPolyByHoles @0x1c31d150 → IsInBoundaryRange @0x1c31e580 + TchSubExport::Subtract
//     @0x1c626110 → TGRegion2D/AcDbRegion）：本解码保留 Outer/Holes 原始拓扑供偶奇填充/面积字段使用。

using System.Globalization;

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchSpaceVertex(double X, double Y, double Bulge);

public sealed record TchSpacePoly(
    int Flags,
    bool Closed,
    IReadOnlyList<TchSpaceVertex> Vertices,
    IReadOnlyList<(double X, double Y)> Outline);

public enum TchSpaceTextKind { Name, Name2, Name3, Code, Area }

public sealed record TchSpaceText(
    TchSpaceTextKind Kind,
    string Text,
    double X,
    double Y,
    double Z,
    double Height,
    double RotationRad);

public sealed record TchSpaceGeom(
    int Kind,
    double LocationX,
    double LocationY,
    double LocationZ,
    string Str170,
    string Str178,
    int DisplayFlags,
    double AreaRatio,
    double TextHeight,
    int AreaType,
    string Str360,
    string Str410,
    string Str420,
    TchSpacePoly Outer,
    IReadOnlyList<TchSpacePoly> Holes,
    double Scale,
    double LayoutRotation,
    double GrossArea,
    double DeductArea,
    double EffectiveArea,
    double ClearHeight,
    double AreaTextHeight,
    double Rotation,
    double FloorThickness,
    int DisplayMode,
    int DisplayFlag,
    bool Name2Visible,
    bool Name3Visible,
    string Str348,
    string Str350,
    int Field358,
    int HatchColorIndex,
    double HatchScale,
    double HatchAngle,
    uint HatchTrueColor,
    double StuccoThickness,
    string AreaText,
    IReadOnlyList<TchSpaceText> Texts,
    ulong? TextStyleHandle,
    ulong? HatchLayerHandle,
    ulong? AreaTextStyleHandle,
    ulong? AreaLayerHandle)
{
    public bool HasHatch => (DisplayFlags & 0x80) != 0;
    public bool IsMask => (DisplayFlags & 0x01) != 0;
    public bool IsBalcony => (DisplayFlags & 0x10) != 0;
    public bool HalfArea => (DisplayFlags & 0x40) != 0;
    public string RoomNumber => Str170;
    public string RoomName1 => Str178;
    public string RoomName2 => Str410;
    public string RoomName3 => Str420;
    public string HatchStyle => Str360;
}

public static class TchSpaceDecoder
{
    private const double IntTolerance = 1e-6;
    private const int ArcSegments = 16;
    // 单字段上限（顶点/孔数各自 ≤1024）；真正的**工作量**上限由 HoleTopologyWorkBudget 承担，
    // 因为孔拓扑检查的总功随 H·V² 增长，单字段上限给不出「有界」的保证。
    private const int MaxPolyCount = 1024;
    private const int MaxHoleCount = 1024;
    private const long HoleTopologyWorkBudget = 4_000_000L;
    private const double AreaRoundEps = 5e-9;

    public static TchSpaceGeom? Decode(
        byte[]? main, byte[]? textStream, TchGlobalConfig? config = null, byte[]? handleStream = null)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            var hr = TchHandleReader.Create(handleStream);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream, config, hr);
            if (ver != 10 && ver != 11) return null;
            return DecodeStream(r, textStream, config, hr);
        }
        catch
        {
            return null;
        }
    }

    // —— legacy 容器（TEntityBase ver 1..6；AC1018；标本 ver=5 own=5） ——

    private static TchSpaceGeom? DecodeLegacy(
        int ver, TchBitReader r, byte[]? textStream, TchGlobalConfig? config, TchHandleReader? hr)
    {
        double? d8 = ver > 1 ? TchPayloadCodec.ReadBitDouble(r) : null;
        if (ver > 1 && (d8 is null || !double.IsFinite(d8.Value))) return null;
        double? d10 = ver > 2 ? TchPayloadCodec.ReadBitDouble(r) : null;
        if (ver > 2 && (d10 is null || !double.IsFinite(d10.Value))) return null;
        if (ver > 3)
        {
            if (r.ReadBits(8) is not ulong tbf) return null;
            if ((tbf & 1) != 0 && r.ReadBits(8) is not 0UL) return null;
            if ((tbf & 2) != 0 && r.ReadBits(8) is not 0UL) return null;
        }
        bool hasStream = textStream is { Length: > 0 };
        TchBitReader? tr = hasStream ? new TchBitReader(textStream!) : null;
        string? ReadHdrStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (ver > 4 && !ReadEntityFieldsMap(r, ReadHdrStr, fields, hr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadHdrStr)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 4 || ownRaw > 7) return null;
        int own = (int)ownRaw;

        if (r.ReadBitShort() is not long kindRaw || kindRaw < 0 || kindRaw > 0xFFFF) return null;
        int kind = (int)kindRaw;
        double? lx = ReadFinite(r), ly = ReadFinite(r), lz = ReadFinite(r);
        if (lx is null || ly is null || lz is null) return null;
        string? str170 = TchPayloadCodec.ReadInlineAnsi(r);
        string? str178 = TchPayloadCodec.ReadInlineAnsi(r);
        if (str170 is null || str178 is null) return null;
        double[]? areaMetrics = ReadDoubles(r, 10);
        if (areaMetrics is null) return null;
        TchSpacePoly? outer = ReadPoly(r);
        if (outer is null) return null;

        if (r.ReadBits(8) is not ulong flagsRaw) return null;
        int propertyFlags = (int)flagsRaw;

        // own>=4 → 走 own>=3 的样式块（硬指针 + 3 doubles + u8 计数 + 软指针）。
        ulong? textStyleHandle = null;
        if (hr is not null)
        {
            textStyleHandle = hr.ReadHandle();
            if (textStyleHandle is null) return null;
        }
        if (!TryFinite(ReadFinite(r), out double textHeight)) return null;
        if (!TryFinite(ReadFinite(r), out double rotation)) return null;
        if (!TryFinite(ReadFinite(r), out double floorThickness)) return null;
        if (r.ReadBits(8) is not ulong nSoftRaw) return null;
        for (ulong i = 0; i < nSoftRaw; i++)
        {
            if (hr is not null && hr.ReadHandle() is null) return null;
        }

        // own>3 全字段。
        if (ReadDoubles(r, 5) is null) return null; // +0x320..+0x340
        string? str348 = TchPayloadCodec.ReadInlineAnsi(r);
        string? str350 = TchPayloadCodec.ReadInlineAnsi(r);
        if (str348 is null || str350 is null) return null;
        if (r.ReadBitLong() is not long f358 || f358 < 0 || f358 > int.MaxValue) return null;
        if (r.ReadBits(8) is not ulong areaTypeRaw) return null;
        int areaType = unchecked((sbyte)(byte)areaTypeRaw);
        string? str360 = TchPayloadCodec.ReadInlineAnsi(r);
        if (str360 is null) return null;
        if (r.ReadBitShort() is not long u368 || u368 < 0 || u368 > 0xFFFF) return null;
        ulong? hatchLayerHandle = null;
        if (hr is not null)
        {
            hatchLayerHandle = hr.ReadHandle();
            if (hatchLayerHandle is null) return null;
        }
        if (!TryFinite(ReadFinite(r), out double hatchScale)) return null;
        if (!TryFinite(ReadFinite(r), out double hatchAngle)) return null;
        if (r.ReadBits(8) is not ulong f408Raw) return null;
        bool name2Visible = f408Raw != 0;
        string? str410 = TchPayloadCodec.ReadInlineAnsi(r);
        if (str410 is null) return null;
        if (r.ReadBitLong() is not long n1 || n1 < 0 || n1 > int.MaxValue) return null;
        if (r.ReadBitLong() is not long n2 || n2 < 0 || n2 > int.MaxValue) return null;

        var holes = new List<TchSpacePoly>();
        double deductArea = 0.0;
        if (own > 5)
        {
            if (r.ReadBitShort() is not long hc || hc < 0 || hc > MaxHoleCount) return null;
            for (long i = 0; i < hc; i++)
            {
                TchSpacePoly? h = ReadPoly(r);
                if (h is null) return null;
                holes.Add(h);
            }
            if (!TryFinite(ReadFinite(r), out deductArea)) return null;
        }
        double areaTextHeight;
        string str420 = "";
        ulong? areaStyleHandle = textStyleHandle;
        if (own == 7)
        {
            if (hr is not null)
            {
                areaStyleHandle = hr.ReadHandle();
                if (areaStyleHandle is null) return null;
            }
            if (!TryFinite(ReadFinite(r), out areaTextHeight)) return null;
        }
        else
        {
            areaTextHeight = textHeight * 0.7;
        }
        double areaRatio = (propertyFlags & 0x40) != 0 ? 0.5 : 1.0;
        return Build(kind, lx.Value, ly.Value, lz.Value, str170, str178, propertyFlags, areaRatio,
            textHeight, rotation, floorThickness, areaType, str360, str410, str420,
            str348, str350, (int)f358, (int)u368, hatchScale, hatchAngle,
            name2Visible, false, areaMetrics[0], deductArea, areaTextHeight, areaMetrics[7], holes,
            outer, fields, ver > 1 ? d8 ?? 0 : 0, ver > 2 ? d10 ?? 0 : 0,
            config, textStyleHandle, hatchLayerHandle, areaStyleHandle);
    }

    // —— V8/V10 加密流（TEntityBase ver 10/11；AC1027；标本 own=8 own18=0x11） ——

    private static TchSpaceGeom? DecodeStream(
        TchBitReader r, byte[]? textStream, TchGlobalConfig? config, TchHandleReader? hr)
    {
        if (textStream is not { Length: > 0 }) return null;
        int ver18 = (int)(r.ReadBits(8) ?? 0);
        if (ver18 != 0x11 && ver18 != 0x12) return null;
        var tr = new TchBitReader(textStream);
        // guid1/guid2/sLayout2 同口径 TrimEnd('\0')：padding NUL 是流里的字面 U+0000，出现在密文串之后。
        // 密文按字符对解码（TchEncDim2Decoder.Dec），单个尾部 NUL 只是碰巧被忽略（奇数长度少扫一对），
        // 两个 NUL 就会解出脏字符 → sLayout2 的 double.TryParse 失败 → 整条 fail-closed（召回损失）。
        string? guid1 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (guid1 is null || !guid1.StartsWith("{", StringComparison.Ordinal)) return null;
        int layout = TchPayloadCodec.LayoutOf(guid1);
        if (layout < 0) return null;
        (int X, int Y) = TchEncDim2Decoder.Keys(ver18, layout);
        int xor = (X >> 8) & 0xff;
        bool v10 = ver18 == 0x12;

        double? d8 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? d10 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? tbfD = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        if (d8 is null || d10 is null || tbfD is null) return null;
        if (!double.IsFinite(d8.Value) || !double.IsFinite(d10.Value)) return null;
        if (!TryInt(tbfD.Value, 0, 3, out int tbf)) return null;
        for (int bit = 0; bit < 2; bit++)
        {
            if ((tbf & (1 << bit)) == 0) continue;
            double? countD = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
            if (countD is null || !TryInt(countD.Value, 0, 0xFF, out int rawCount)) return null;
            // TEntityBase::DwgInFields stream ver>6：bit1 计数存 n+5、bit2 计数存 n+3。
            int delta = bit == 0 ? 5 : 3;
            if (rawCount < delta) return null;
            int ptrCount = rawCount - delta;
            for (int i = 0; i < ptrCount; i++)
            {
                if (hr is not null && hr.ReadHandle() is null) return null;
            }
        }

        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!ReadEntityFieldsMap(r, () => TchPayloadCodec.ReadUtf16String(tr), fields, hr)) return null;
        if (!TchPayloadCodec.SkipXDataMap(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        string? sLayout2 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (sLayout2 is null) return null;
        double? layout2 = TchEncDim2Decoder.Dec(sLayout2, Y, xor, v10);
        if (layout2 is null || !double.IsFinite(layout2.Value) || layout2.Value < 0 || layout2.Value > 255)
            return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 8 || ownRaw > 9) return null;
        int own = (int)ownRaw;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10b = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);

        double? kindD = Next();
        if (kindD is null || !TryInt(kindD.Value, 0, 0xFFFF, out int kind)) return null;
        var ptFlow = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (ptFlow is null) return null;
        double lx = ptFlow.Value.Z, ly = ptFlow.Value.X, lz = ptFlow.Value.Y;
        if (!double.IsFinite(lx) || !double.IsFinite(ly) || !double.IsFinite(lz)) return null;
        string? str170 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? str178 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (str170 is null || str178 is null) return null;
        double[]? areaMetrics = new double[10];
        for (int i = 0; i < 10; i++)
        {
            if (!TryFinite(Next(), out areaMetrics[i])) return null;
        }
        TchSpacePoly? outer = ReadPoly(r);
        if (outer is null) return null;

        double? flagsD = Next();
        if (flagsD is null || !TryInt(flagsD.Value, 0, 0xFF, out int propertyFlags)) return null;

        ulong? textStyleHandle = null;
        if (hr is not null)
        {
            textStyleHandle = hr.ReadHandle();
            if (textStyleHandle is null) return null;
        }
        if (!TryFinite(Next(), out double textHeight)) return null;
        if (!TryFinite(Next(), out double rotation)) return null;
        if (!TryFinite(Next(), out double floorThickness)) return null;
        double? nSoftD = Next();
        if (nSoftD is null || !TryInt(nSoftD.Value, 0, 0xFF, out int nSoftCount)) return null;
        for (int i = 0; i < nSoftCount; i++)
        {
            if (hr is not null && hr.ReadHandle() is null) return null;
        }
        for (int i = 0; i < 5; i++)
        {
            if (!TryFinite(Next(), out _)) return null; // +0x320..+0x340
        }
        string? str348 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? str350 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (str348 is null || str350 is null) return null;
        double? f358D = Next();
        if (f358D is null || !TryInt(f358D.Value, 0, int.MaxValue, out int f358)) return null;
        double? areaTypeD = Next();
        if (areaTypeD is null || !TryInt(areaTypeD.Value, -128, 127, out int areaType)) return null;
        string? str360 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (str360 is null) return null;
        double? u368D = Next();
        if (u368D is null || !TryInt(u368D.Value, 0, 0xFFFF, out int u368)) return null;
        ulong? hatchLayerHandle = null;
        if (hr is not null)
        {
            hatchLayerHandle = hr.ReadHandle();
            if (hatchLayerHandle is null) return null;
        }
        if (!TryFinite(Next(), out double hatchScale)) return null;
        if (!TryFinite(Next(), out double hatchAngle)) return null;
        double? f408D = Next();
        if (f408D is null || !TryInt(f408D.Value, 0, 0xFF, out int f408Raw)) return null;
        bool name2Visible = f408Raw != 0;
        string? str410 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (str410 is null) return null;
        double? n1D = Next();
        if (n1D is null || !TryInt(n1D.Value, 0, int.MaxValue, out _)) return null;
        double? n2D = Next();
        if (n2D is null || !TryInt(n2D.Value, 0, int.MaxValue, out _)) return null;

        double? holeCountD = Next();
        if (holeCountD is null || !TryInt(holeCountD.Value, 0, MaxHoleCount, out int holeCount)) return null;
        var holes = new List<TchSpacePoly>(holeCount);
        for (int i = 0; i < holeCount; i++)
        {
            TchSpacePoly? h = ReadPoly(r);
            if (h is null) return null;
            holes.Add(h);
        }
        if (!TryFinite(Next(), out double deductArea)) return null; // +0x2a0
        ulong? areaStyleHandle = null;
        if (hr is not null)
        {
            areaStyleHandle = hr.ReadHandle();
            if (areaStyleHandle is null) return null;
        }
        if (!TryFinite(Next(), out double areaTextHeight)) return null; // +0x2d8

        string str420 = "";
        bool name3Visible = false;
        double areaRatio;
        if (own > 8)
        {
            double? f419D = Next();
            if (f419D is null || !TryInt(f419D.Value, 0, 0xFF, out int f419Raw)) return null;
            name3Visible = f419Raw != 0;
            string? s420 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
            if (s420 is null) return null;
            str420 = s420;
            if (!TryFinite(Next(), out areaRatio)) return null;
        }
        else
        {
            areaRatio = (propertyFlags & 0x40) != 0 ? 0.5 : 1.0;
        }
        return Build(kind, lx, ly, lz, str170, str178, propertyFlags, areaRatio,
            textHeight, rotation, floorThickness, areaType, str360, str410, str420,
            str348, str350, f358, u368, hatchScale, hatchAngle,
            name2Visible, name3Visible, areaMetrics[0], deductArea, areaTextHeight, areaMetrics[7], holes,
            outer, fields, d8.Value, d10.Value,
            config, textStyleHandle, hatchLayerHandle, areaStyleHandle);
    }

    // —— 公共组装/文本/面积 ——

    private static TchSpaceGeom? Build(
        int kind, double lx, double ly, double lz,
        string str170, string str178, int propertyFlags, double areaRatio,
        double textHeight, double rotation, double floorThickness,
        int areaType, string str360, string str410, string str420,
        string str348, string str350, int f358, int u368, double hatchScale, double hatchAngle,
        bool name2Visible, bool name3Visible,
        double grossArea, double deductArea, double areaTextHeight, double clearHeight,
        IReadOnlyList<TchSpacePoly> holes, TchSpacePoly outer,
        IReadOnlyDictionary<string, object?> fields, double d8, double d10,
        TchGlobalConfig? config, ulong? textStyleHandle, ulong? hatchLayerHandle, ulong? areaStyleHandle)
    {
        double scale = d8 is > 0 and < 1e6 && double.IsFinite(d8) ? d8 : 1.0;
        int displayMode = GetFieldInt(fields, "房间显示控制", 1);
        int? displayFlagField = GetFieldIntOrNull(fields, "房间显示方式");
        int configFlag = config?.RoomDisplayFlag ?? 1;
        int displayFlag = displayMode == 0 && displayFlagField.HasValue
            ? displayFlagField.Value
            : configFlag;
        int precision = config?.AreaPrecision ?? 2;
        double stucco = GetFieldDouble(fields, "粉刷层厚度", 0.0);
        uint trueColor = GetFieldUInt(fields, "填充真彩颜色") ?? (uint)(ushort)u368;
        double effectiveArea = (grossArea - deductArea) * areaRatio;
        // 溢出守卫：grossArea / deductArea / areaRatio 各自只要求有限，乘积可溢出为 ±Inf；
        // FormatArea 会把 Inf 格式化成 "Infinity"（IsDimUnit 时再拼 "m²"）→ 房间面积文本静默失真。
        if (!double.IsFinite(effectiveArea)) return null;
        string areaText = FormatArea(effectiveArea, displayFlag, precision);
        ulong? areaLayerHandle = fields.TryGetValue("房间面积图层", out object? alh) && alh is ulong alhValue ? alhValue : null;
        if (holes.Count > 0)
        {
            // 孔拓扑检查总功约 (H + H²/2)·V²（H=孔数、V=每条轮廓点数）；MaxPolyCount / MaxHoleCount
            // 只是**单字段**上限，乘积无界 → 不可信 DWG 可让 View/CLI 主线程同步挂死数小时。
            // 故先按总工作量预算 fail-closed，再做真正的拓扑判定。
            int maxHolePts = 0;
            foreach (TchSpacePoly h in holes) maxHolePts = Math.Max(maxHolePts, h.Outline.Count);
            long work = (long)holes.Count * outer.Outline.Count * maxHolePts;
            long pair = (long)holes.Count * (holes.Count - 1) / 2 * maxHolePts * maxHolePts;
            if (work + pair > HoleTopologyWorkBudget) return null;
            if (!HolesTopologyValid(outer.Outline, holes)) return null;
        }
        IReadOnlyList<TchSpaceText> texts = BuildTexts(displayFlag, areaType, scale, d10,
            lx, ly, lz, str170, str178, str410, str420, name2Visible, name3Visible,
            textHeight, areaTextHeight, areaText);
        return new TchSpaceGeom(
            kind, lx, ly, lz, str170, str178, propertyFlags, areaRatio, textHeight, areaType,
            str360, str410, str420, outer, holes,
            scale, d10, grossArea, deductArea, effectiveArea, clearHeight, areaTextHeight,
            rotation, floorThickness, displayMode, displayFlag, name2Visible, name3Visible,
            str348, str350, f358, u368, hatchScale, hatchAngle, trueColor, stucco,
            areaText, texts, textStyleHandle, hatchLayerHandle, areaStyleHandle, areaLayerHandle);
    }

    private static string FormatArea(double effectiveArea, int displayFlag, int precision)
    {
        if (precision is < 0 or > 8) precision = 2;
        string text = (effectiveArea + AreaRoundEps).ToString("F" + precision, CultureInfo.InvariantCulture);
        return IsDimUnit(displayFlag) ? text + "m²" : text;
    }

    private static IReadOnlyList<TchSpaceText> BuildTexts(
        int flag, int areaType, double scale, double layoutRotation,
        double lx, double ly, double lz,
        string roomNumber, string roomName1, string roomName2, string roomName3,
        bool name2Visible, bool name3Visible,
        double textHeight, double areaTextHeight, string areaText)
    {
        bool isName = IsDimName(flag);
        bool isCode = IsDimCode(flag);
        bool isArea = IsDimArea(flag);
        double nameHeight = textHeight * scale;
        double areaHeight = areaTextHeight * scale;
        var texts = new List<TchSpaceText>();
        void Add(TchSpaceTextKind kind, string text, double ratio, double heightRaw)
        {
            if (string.IsNullOrEmpty(text)) return;
            double height = heightRaw * scale;
            if (!(height > 0)) return;
            double dy = ratio * height;
            double sin = Math.Sin(layoutRotation);
            double cos = Math.Cos(layoutRotation);
            double x = lx - sin * dy;
            double y = ly + cos * dy;
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            texts.Add(new TchSpaceText(kind, text, x, y, lz, height, 0.0));
        }

        if (isName && isCode)
        {
            Add(TchSpaceTextKind.Name, roomName1, NameDistRatio(flag, areaType, name2Visible, 1), textHeight);
            if (name2Visible) Add(TchSpaceTextKind.Name2, roomName2, NameDistRatio(flag, areaType, name2Visible, 0), textHeight);
            if (name3Visible) Add(TchSpaceTextKind.Name3, roomName3, NameDistRatioPlus(flag, areaType), textHeight);
            if (areaType != 2)
                Add(TchSpaceTextKind.Code, roomNumber, CodeDistRatio(flag, name2Visible, name3Visible), textHeight);
        }
        else if (isName || isCode)
        {
            string primary = isCode ? roomNumber : roomName1;
            Add(isCode ? TchSpaceTextKind.Code : TchSpaceTextKind.Name, primary,
                NameDistRatio(flag, areaType, name2Visible, 1), textHeight);
            if (isName && name2Visible)
                Add(TchSpaceTextKind.Name2, roomName2, NameDistRatio(flag, areaType, name2Visible, 0), textHeight);
            if (isName && name3Visible)
                Add(TchSpaceTextKind.Name3, roomName3, NameDistRatioPlus(flag, areaType), textHeight);
        }
        if (isArea)
        {
            double ratio = AreaDistRatio(flag, areaType, name2Visible, name3Visible);
            bool areaOnly = !isName && !isCode;
            double heightFactor = areaOnly ? areaHeight : nameHeight;
            // 纯面积分支 DrawTextInExplode 用减法（baseY - ratio*height），名称分支用加法。
            double dy = (areaOnly ? -ratio : ratio) * heightFactor;
            double sin = Math.Sin(layoutRotation);
            double cos = Math.Cos(layoutRotation);
            double x = lx - sin * dy;
            double y = ly + cos * dy;
            if (areaHeight > 0 && double.IsFinite(x) && double.IsFinite(y))
                texts.Add(new TchSpaceText(TchSpaceTextKind.Area, areaText, x, y, lz, areaHeight, 0.0));
        }
        return texts;
    }

    private static bool IsDimArea(int flag) => (flag & 1) != 0;
    private static bool IsDimUnit(int flag) => ((flag >> 1) & 1) != 0;
    private static bool IsDimCode(int flag) => (flag & 8) != 0 || (flag & 4) != 0;
    private static bool IsDimName(int flag) => (flag & 8) != 0 || (flag & 0x14) == 0;

    private static double NameDistRatio(int flag, int areaType, bool name2Visible, int which)
    {
        bool isName = IsDimName(flag);
        bool isCode = IsDimCode(flag);
        if (!(isName && isCode))
        {
            if (!(isName && name2Visible)) return 0.7;
            return which != 0 ? 1.4 : 0.25;
        }
        if (!name2Visible) return areaType == 2 ? 0.7 : 1.6;
        double d = which == 0 ? 1.1 : 2.25;
        if (areaType != 2) return d;
        return which != 0 ? 1.4 : 0.25;
    }

    private static double NameDistRatioPlus(int flag, int areaType) =>
        IsDimName(flag) && IsDimCode(flag) && areaType != 2 ? -0.05 : -0.95;

    private static double CodeDistRatio(int flag, bool name2Visible, bool name3Visible)
    {
        if (!(IsDimName(flag) && IsDimCode(flag))) return 0.7;
        if (!name2Visible) return 0.25;
        return name3Visible ? -1.4 : -0.25;
    }

    private static double AreaDistRatio(int flag, int areaType, bool name2Visible, bool name3Visible)
    {
        bool isName = IsDimName(flag);
        bool isCode = IsDimCode(flag);
        if (!(isName && isCode))
        {
            if (!(isName && name2Visible)) return -0.5;
            return name3Visible ? -2.1 : -0.95;
        }
        double r = areaType == 2 ? -0.5 : -1.1;
        if (!name2Visible) return r;
        double d = areaType == 2 ? -0.95 : -1.6;
        return name3Visible ? d - 1.15 : d;
    }

    // —— TEntityFields 捕获 ——

    private static bool ReadEntityFieldsMap(
        TchBitReader r, Func<string?> readStr, Dictionary<string, object?> fields,
        TchHandleReader? hr, int depth = 0)
    {
        if (depth > 8) return false;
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
                    fields[key] = b;
                    break;
                case 1:
                case 2:
                case 3:
                    if (r.ReadBits(8) is not ulong u8) return false;
                    fields[key] = (long)u8;
                    break;
                case 4:
                case 5:
                    if (r.ReadBitShort() is not long sh) return false;
                    fields[key] = sh;
                    break;
                case 6:
                case 7:
                    if (r.ReadBitLong() is not long iv) return false;
                    fields[key] = iv;
                    break;
                case 100:
                    var nested = new Dictionary<string, object?>(StringComparer.Ordinal);
                    if (!ReadEntityFieldsMap(r, readStr, nested, hr, depth + 1)) return false;
                    fields[key] = nested;
                    break;
                case 101:
                    string? sv = readStr();
                    if (sv is null) return false;
                    fields[key] = sv;
                    break;
                case 200:
                    if (TchPayloadCodec.ReadBitDouble(r) is not double dv || !double.IsFinite(dv)) return false;
                    fields[key] = dv;
                    break;
                case 208:
                    if (hr is not null)
                    {
                        ulong? h = hr.ReadHandle();
                        if (h is null) return false;
                        fields[key] = h;
                    }
                    else
                    {
                        fields[key] = null;
                    }
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    private static int? GetFieldIntOrNull(IReadOnlyDictionary<string, object?> fields, string key)
    {
        if (!fields.TryGetValue(key, out object? v) || v is null) return null;
        try
        {
            long l = v switch
            {
                bool b => b ? 1 : 0,
                long lv => lv,
                double d => checked((long)Math.Round(d)),
                string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long pv) => pv,
                _ => throw new InvalidCastException(),
            };
            return l is >= int.MinValue and <= int.MaxValue ? (int)l : null;
        }
        catch
        {
            return null;
        }
    }

    private static int GetFieldInt(IReadOnlyDictionary<string, object?> fields, string key, int fallback) =>
        GetFieldIntOrNull(fields, key) ?? fallback;

    private static double GetFieldDouble(IReadOnlyDictionary<string, object?> fields, string key, double fallback)
    {
        if (!fields.TryGetValue(key, out object? v) || v is null) return fallback;
        return v switch
        {
            double d when double.IsFinite(d) => d,
            long l => l,
            bool b => b ? 1 : 0,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) => p,
            _ => fallback,
        };
    }

    private static uint? GetFieldUInt(IReadOnlyDictionary<string, object?> fields, string key)
    {
        int? i = GetFieldIntOrNull(fields, key);
        return i is null ? null : unchecked((uint)i.Value);
    }

    // —— 公共解析/组装 ——

    private static double[]? ReadDoubles(TchBitReader r, int count)
    {
        var arr = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (!TryFinite(ReadFinite(r), out arr[i])) return null;
        }
        return arr;
    }

    private static TchSpacePoly? ReadPoly(TchBitReader r)
    {
        if (r.ReadBits(8) is not ulong flagsRaw) return null;
        if (r.ReadBitShort() is not long count || count < 3 || count > MaxPolyCount) return null;
        var verts = new List<TchSpaceVertex>((int)count);
        for (long i = 0; i < count; i++)
        {
            double? x = r.ReadRawDouble();
            double? y = r.ReadRawDouble();
            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (x is null || y is null || bulge is null) return null;
            if (!double.IsFinite(x.Value) || !double.IsFinite(y.Value) || !double.IsFinite(bulge.Value))
                return null;
            verts.Add(new TchSpaceVertex(x.Value, y.Value, bulge.Value));
        }
        bool closed = (flagsRaw & 1) != 0;
        if (!closed && verts[^1].Bulge != 0.0) return null;
        var outlineVerts = new List<TchOutlineVertex>(verts.Count);
        foreach (TchSpaceVertex v in verts) outlineVerts.Add(new TchOutlineVertex(v.X, v.Y, v.Bulge));
        var outline = TchPointScan.TessellateOutline(new TchOutline
        {
            Flags = (byte)(flagsRaw & 0xFF),
            Vertices = outlineVerts,
        }, ArcSegments);
        if (outline.Count < 3) return null;
        foreach (var p in outline)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        }
        return new TchSpacePoly((int)flagsRaw, closed, verts, outline);
    }

    private static bool HolesTopologyValid(
        IReadOnlyList<(double X, double Y)> outer, IReadOnlyList<TchSpacePoly> holes)
    {
        if (holes.Count == 0) return true;
        if (outer.Count < 3) return false;
        double maxAbs = 1.0;
        foreach (var p in outer) maxAbs = Math.Max(maxAbs, Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
        foreach (var h in holes)
        {
            foreach (var p in h.Outline) maxAbs = Math.Max(maxAbs, Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
        }
        double eps = 1e-9 * maxAbs;
        foreach (TchSpacePoly h in holes)
        {
            if (h.Outline.Count < 3) return false;
            foreach (var p in h.Outline)
            {
                if (!PointStrictlyInside(outer, p, eps)) return false;
            }
            if (EdgesIntersect(outer, h.Outline, eps)) return false;
        }
        for (int i = 0; i < holes.Count; i++)
        {
            for (int j = i + 1; j < holes.Count; j++)
            {
                if (EdgesIntersect(holes[i].Outline, holes[j].Outline, eps)) return false;
                if (PointStrictlyInside(holes[i].Outline, holes[j].Outline[0], eps)) return false;
                if (PointStrictlyInside(holes[j].Outline, holes[i].Outline[0], eps)) return false;
            }
        }
        return true;
    }

    private static bool PointStrictlyInside(
        IReadOnlyList<(double X, double Y)> poly, (double X, double Y) p, double eps)
    {
        int n = poly.Count;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = poly[j];
            var b = poly[i];
            if (PointOnSegment(a, b, p, eps)) return false;
            bool crosses = (a.Y > p.Y) != (b.Y > p.Y);
            if (crosses)
            {
                double x = a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                if (p.X < x) inside = !inside;
            }
        }
        return inside;
    }

    private static bool EdgesIntersect(
        IReadOnlyList<(double X, double Y)> a, IReadOnlyList<(double X, double Y)> b, double eps)
    {
        for (int i = 0; i < a.Count; i++)
        {
            var a1 = a[i];
            var a2 = a[(i + 1) % a.Count];
            for (int j = 0; j < b.Count; j++)
            {
                var b1 = b[j];
                var b2 = b[(j + 1) % b.Count];
                if (SegmentsIntersect(a1, a2, b1, b2, eps)) return true;
            }
        }
        return false;
    }

    private static bool PointOnSegment(
        (double X, double Y) a, (double X, double Y) b, (double X, double Y) p, double eps)
    {
        double cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        if (Math.Abs(cross) > eps * (Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y) + 1.0)) return false;
        double dot = (p.X - a.X) * (p.X - b.X) + (p.Y - a.Y) * (p.Y - b.Y);
        return dot <= eps * eps;
    }

    private static bool SegmentsIntersect(
        (double X, double Y) a, (double X, double Y) b,
        (double X, double Y) c, (double X, double Y) d, double eps)
    {
        if (PointOnSegment(a, b, c, eps) || PointOnSegment(a, b, d, eps)
            || PointOnSegment(c, d, a, eps) || PointOnSegment(c, d, b, eps)) return true;
        double o1 = Orient(a, b, c);
        double o2 = Orient(a, b, d);
        double o3 = Orient(c, d, a);
        double o4 = Orient(c, d, b);
        return ((o1 > eps && o2 < -eps) || (o1 < -eps && o2 > eps))
            && ((o3 > eps && o4 < -eps) || (o3 < -eps && o4 > eps));
    }

    private static double Orient((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static double? ReadFinite(TchBitReader r)
    {
        double? v = TchPayloadCodec.ReadBitDouble(r);
        return v is double d && double.IsFinite(d) ? d : null;
    }

    private static bool TryFinite(double? v, out double result)
    {
        if (v is double d && double.IsFinite(d))
        {
            result = d;
            return true;
        }
        result = 0.0;
        return false;
    }

    private static bool TryInt(double v, long min, long max, out int result)
    {
        result = 0;
        if (!double.IsFinite(v) || v < min || v > max) return false;
        double rounded = Math.Round(v);
        if (Math.Abs(v - rounded) > IntTolerance) return false;
        result = (int)rounded;
        return true;
    }
}
