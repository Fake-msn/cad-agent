// src/CadAgent.View/Services/UiLayoutStore.cs
using System.Text.Json;

namespace CadAgent.View.Services;

public enum UiLayout { Floating, Classic }

public sealed record UiLayoutLoadResult(UiLayout Layout, bool Corrupt);

public static class UiLayoutStore
{
    public const string FileName = "ui-layout.json";

    public static string PathOf(string projectDir) => Path.Combine(projectDir, ".cadagent", FileName);

    public static UiLayoutLoadResult Load(string projectDir)
    {
        string p = PathOf(projectDir);
        if (!File.Exists(p)) return new UiLayoutLoadResult(UiLayout.Floating, false);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new UiLayoutLoadResult(UiLayout.Floating, true);
            string? v = doc.RootElement.TryGetProperty("layout", out var el) && el.ValueKind == JsonValueKind.String
                ? el.GetString() : null;
            return v?.Trim().ToLowerInvariant() switch
            {
                "floating" => new UiLayoutLoadResult(UiLayout.Floating, false),
                "classic" => new UiLayoutLoadResult(UiLayout.Classic, false),
                _ => new UiLayoutLoadResult(UiLayout.Floating, true),
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new UiLayoutLoadResult(UiLayout.Floating, true);
        }
    }

    public static void Save(string projectDir, UiLayout layout)
    {
        string p = PathOf(projectDir);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, JsonSerializer.Serialize(new { layout = layout == UiLayout.Classic ? "classic" : "floating" }));
    }
}
