using System.Text.Json;
using System.Text.Json.Serialization;

namespace CadAgent.Core;

/// <summary>MinerU 识别模式（spec §4.2：自动 / 强制 OCR / 文本层优先）。</summary>
public enum MineruMode { Auto, Ocr, Text }

/// <summary>MinerU 识别选项（.cadagent/mineru.json；不含 token——token 走 DPAPI/env）。</summary>
public sealed record MineruOptions(
    MineruMode Mode = MineruMode.Auto,
    string Language = "ch",
    bool EnableFormula = true,
    bool EnableTable = true);

/// <summary>mineru.json 存取：缺文件/损坏 → 默认选项（不抛）；Save 原子写（tmp+Move）。</summary>
public static class MineruConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // 显式传 CamelCase：参数化构造的 JsonStringEnumConverter 不会回退到
        // options.PropertyNamingPolicy（仅作用于属性名），不传则枚举值落盘为 "Ocr"。
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string PathFor(string agentDir) => Path.Combine(agentDir, "mineru.json");

    public static MineruOptions Load(string agentDir)
    {
        string p = PathFor(agentDir);
        if (!File.Exists(p)) return new MineruOptions();
        try
        {
            return JsonSerializer.Deserialize<MineruOptions>(File.ReadAllText(p), JsonOpts) ?? new MineruOptions();
        }
        catch (JsonException) { return new MineruOptions(); }
    }

    public static void Save(string agentDir, MineruOptions options)
    {
        string p = PathFor(agentDir);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(p))!);
        string tmp = p + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(options, JsonOpts) + "\n");
        File.Move(tmp, p, overwrite: true);
    }
}
