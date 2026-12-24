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

        var records = new List<TarchDecodedRecord>();
        foreach (var payload in reader.TchPayloads.Items)
        {
            string handle = payload.Handle.ToString("X");
            string? layer = payload.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var name)
                ? name
                : null;
            records.Add(DecodeOne(payload, handle, layer));
        }
        return records;
    }

    /// <summary>
    /// 单对象解码 + 兜底（spec §6 单对象容错）：一条 payload 解码异常/不可解码 → 兜底记录
    /// + 继续，绝不把异常抛给批次（一个坏对象不杀整图解码）。internal 缝供测试直钉兜底形态
    /// （行为与 <see cref="DecodeFile"/> 逐条 try/catch 语义逐字一致）。
    /// </summary>
    internal static TarchDecodedRecord DecodeOne(TchRawPayload payload, string handle, string? layer)
    {
        try
        {
            var record = TarchAssembler.Decode(handle, payload.DxfClassName, layer, payload.RawBytes);
            if (record is not null)
            {
                record = OverlayEncryptedDimension2(payload, record);
            }
            return record ?? FallbackWithDimensionRun(payload, handle, layer, "decode-error: NotDecodable");
        }
        catch (Exception ex)
        {
            return FallbackWithDimensionRun(payload, handle, layer, "decode-error: " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// 加密路（V8/V10, AC1027）TCH_DIMENSION2 覆盖：解出的量测串/文本表覆盖旧启发式 DimensionRun。
    /// 未解出（旧格式 AC1018、无文本流、结构不符）→ 原样返回。
    /// </summary>
    private static TarchDecodedRecord OverlayEncryptedDimension2(TchRawPayload payload, TarchDecodedRecord record)
    {
        if (!string.Equals(payload.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase))
        {
            return record;
        }
        if (payload.TextBytes is not { Length: > 0 } textBytes
            || payload.ClassBytes is not { Length: > 0 } classBytes)
        {
            return record;
        }
        TchEncDim2Result? enc;
        try
        {
            IReadOnlyList<string> strs = TchEncDim2Decoder.ReadTextStrings(textBytes);
            enc = TchEncDim2Decoder.Decode(classBytes, strs);
        }
        catch
        {
            return record;
        }
        if (enc is null)
        {
            return record;
        }
        List<string> labels = enc.TextEntries.Select(t => t.Text).ToList();
        var run = new TchDimensionRunView(
            enc.Origin.X,
            enc.Origin.Y,
            enc.D168,
            enc.D170,
            null,
            null,
            enc.Segments,
            labels,
            null);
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
