using System.Text.Json;
using System.Text.Json.Serialization;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// 天正解码读取口（R5/R8）：<see cref="DecodeFile"/> 直接走 <see cref="DwgReader"/> 读
/// TchPayloads（只读、无 DrawingSession、不落 working sidecar），逐条经图层表解析
/// LayerHandle→图层名（解析不到 → null）后进 <see cref="TarchAssembler.Decode"/>。
/// 单对象容错（spec §6）：单条 payload 解码异常/不可解码 → 兜底记录 + 继续，
/// 绝不因 1 个坏对象丢整图解码。
/// </summary>
public static class TarchDecodeService
{
    /// <summary>
    /// 解码单个 DWG 的天正原始负载 → 记录列表（顺序 = 读取顺序，逐负载一条）。
    /// 非 .dwg 源（如 .dxf）：本切片不解码 DXF 负载 → 空列表（由 CLI 披露 tarchDecode）。
    /// 文件级读失败（损坏 DWG）抛出，由调用方降级/报错。
    /// </summary>
    public static IReadOnlyList<TarchDecodedRecord> DecodeFile(string dwgPath)
    {
        if (!string.Equals(Path.GetExtension(dwgPath), ".dwg", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<TarchDecodedRecord>();

        using var reader = new DwgReader(dwgPath);
        var doc = reader.Read();

        // LayerHandle→图层名（R8）：未列/解析不到 → null（不猜、不造名）。
        var layerNames = new Dictionary<ulong, string>();
        foreach (var layer in doc.Layers)
            layerNames[layer.Handle] = layer.Name;

        // 块记录句柄→块名（T2b R-2 空间归属）：块内实体 OwnerBlockHandle→"block:{块名}"。
        var blockNames = new Dictionary<ulong, string>();
        foreach (var br in doc.BlockRecords)
            blockNames[br.Handle] = br.Name;

        var records = new List<TarchDecodedRecord>();
        foreach (var payload in reader.TchPayloads.Items)
        {
            string handle = payload.Handle.ToString("X");
            string? layer = payload.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var name)
                ? name
                : null;
            string? space = payload.EntityMode switch
            {
                2 => null,
                1 => "paper",
                _ => payload.OwnerBlockHandle is ulong oh && blockNames.TryGetValue(oh, out var bn)
                    ? "block:" + bn
                    : "block:" + (payload.OwnerBlockHandle?.ToString("X") ?? "?"),
            };
            records.Add(DecodeOne(payload, handle, layer, space));
        }
        return records;
    }

    /// <summary>
    /// 单对象解码 + 兜底（spec §6 单对象容错）：一条 payload 解码异常/不可解码 → 兜底记录
    /// + 继续，绝不把异常抛给批次（一个坏对象不杀整图解码）。internal 缝供测试直钉兜底形态
    /// （行为与 <see cref="DecodeFile"/> 逐条 try/catch 语义逐字一致）。
    /// </summary>
    internal static TarchDecodedRecord DecodeOne(TchRawPayload payload, string handle, string? layer, string? space = null)
    {
        TarchDecodedRecord result;
        try
        {
            var record = TarchAssembler.Decode(handle, payload.DxfClassName, layer, payload.RawBytes);
            record = OverlayDimension2(payload, handle, layer, record);
            result = record ?? FallbackWithDimensionRun(payload, handle, layer, "decode-error: NotDecodable");
        }
        catch (Exception ex)
        {
            result = FallbackWithDimensionRun(payload, handle, layer, "decode-error: " + ex.GetType().Name);
        }
        // T2b 空间归属（R-2）：三条返回路（成功/OverlayDimension2/兜底）统一盖 Space。
        return space is null ? result : result with { Space = space };
    }

    /// <summary>
    /// TCH_DIMENSION2 结构化量测覆盖：解出的量测串/文本表覆盖旧启发式 DimensionRun。
    /// 有独立文本流（AC1027）走加密路（V8/V10）；无文本流（AC1018 旧格式）走 V5 内联路。
    /// assembler 已失败（record==null）但结构化路解出时，合成 Dimension 记录承接（不再落
    /// decode-error 兜底）。两条路都未解出 → 原样返回（null 仍由调用方兜底）。
    /// </summary>
    private static TarchDecodedRecord? OverlayDimension2(
        TchRawPayload payload, string handle, string? layer, TarchDecodedRecord? record)
    {
        if (!string.Equals(payload.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase))
        {
            return record;
        }
        if (payload.ClassBytes is not { Length: > 0 } classBytes)
        {
            return record;
        }
        TchDimensionRunView? run;
        try
        {
            if (payload.TextBytes is { Length: > 0 } textBytes)
            {
                // AC1027 加密路（V8/V10）：数值经配对加密串 + 主数据流位读解出。
                IReadOnlyList<string> strs = TchEncDim2Decoder.ReadTextStrings(textBytes);
                TchEncDim2Result? enc = TchEncDim2Decoder.Decode(classBytes, strs);
                run = enc is null
                    ? null
                    : new TchDimensionRunView(
                        enc.Origin.X, enc.Origin.Y, enc.D168, enc.D170, null, null,
                        enc.Segments, enc.TextEntries.Select(t => t.Text).ToList(), null);
            }
            else
            {
                // AC1018 旧格式（V5 内联路）：明文数值 + 内联 ASCII 串。
                TchDim2V5Result? v5 = TchDim2V5Decoder.Decode(classBytes);
                run = v5 is null
                    ? null
                    : new TchDimensionRunView(
                        v5.Origin.X, v5.Origin.Y, v5.DirectionRad, v5.DimlineOffset, null, null,
                        v5.Segments, v5.TextEntries.Select(t => t.Text).ToList(), null);
            }
        }
        catch
        {
            return record;
        }
        if (run is null)
        {
            return record;
        }
        record ??= new TarchDecodedRecord(
            handle, payload.DxfClassName, TarchEntityKind.Dimension, layer, null,
            Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
            "none", payload.RawBytes.Length, Array.Empty<string>());
        return record with { DimensionRun = run };
    }

    /// <summary>
    /// 兜底 + R-5 记录层补全：TCH_DIMENSION2 记录恒非 null DimensionRun（未解出时原因 "decode-error"）；
    /// 其余类保持 <see cref="Fallback"/> 原样。
    /// </summary>
    private static TarchDecodedRecord FallbackWithDimensionRun(
        TchRawPayload payload, string handle, string? layer, string warning)
    {
        TarchDecodedRecord record = Fallback(payload, handle, layer, warning);
        return string.Equals(payload.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase)
            ? record with { DimensionRun = new TchDimensionRunView(null, null, null, null, null, null, Array.Empty<double>(), Array.Empty<string>(), "decode-error") }
            : record;
    }

    /// <summary>兜底记录（R5 字面形态）：Other/空正文/空属性/"none" 代际 + decode-error 告警。</summary>
    private static TarchDecodedRecord Fallback(TchRawPayload payload, string handle, string? layer, string warning) =>
        new(handle, payload.DxfClassName, TarchEntityKind.Other, layer, null,
            Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
            "none", payload.RawBytes.Length, new[] { warning });
}

/// <summary>
/// 查看口记录投影（stdout 契约 10 键：handle/dxfClass/kind/label/textItems/properties/layer/
/// generation/rawBytesLen/warnings）。PointTriples 在侧车全量保真，stdout/报告不外带（体量）。
/// </summary>
public sealed record TarchRecordView(
    string Handle,
    string DxfClass,
    TarchEntityKind Kind,
    string? Label,
    IReadOnlyList<string> TextItems,
    IReadOnlyDictionary<string, string?> Properties,
    string? Layer,
    string Generation,
    int RawBytesLen,
    IReadOnlyList<string> Warnings);

/// <summary>查看口段（{ "count": N, "records": [...] }，archinfo tarch 与 extract tarch 同形）。</summary>
public sealed record TarchSection(int Count, IReadOnlyList<TarchRecordView> Records);

/// <summary>天正 JSON 契约（camelCase + 枚举字符串 + WhenWritingNull；侧车与查看口同参）。</summary>
public static class TarchJson
{
    public static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static TarchRecordView Project(TarchDecodedRecord r) =>
        new(r.Handle, r.DxfClass, r.Kind, r.Label, r.TextItems, r.Properties, r.Layer,
            r.Generation, r.RawBytesLen, r.Warnings);

    public static TarchSection Section(IReadOnlyList<TarchDecodedRecord> records) =>
        new(records.Count, records.Select(Project).ToList());

    public static string Serialize(TarchSection section) => JsonSerializer.Serialize(section, Opts);
}
