using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.Data.Tests.Tarch;
using CadAgent.View;
using CSMath;
using Xunit;
using Xunit.Sdk;

namespace CadAgent.View.Tests;

/// <summary>
/// 真标本缺席须 Skip 的 Avalonia 用例属性：xunit 不接受同一方法同时标 [AvaloniaFact] 与 [SkippableFact]
/// （编译期 xUnit1002: Test methods cannot have multiple Fact or Theory attributes）；且
/// Avalonia.Headless.XUnit 11.3.2 的 AvaloniaFactAttribute 为 sealed 无法派生。故循本仓库
/// CorpusAvaloniaFactAttribute 先例：绑定同一 AvaloniaUIFactDiscoverer（Avalonia 平台/UI 线程语义一致），
/// 缺标本时置 Skip（保留真实 Skipped 状态，不退化为「缺席即静默通过」；用例内不再叠加 Skip.If 双保险——
/// 仅凭 attribute Skip，命中时不会误报「失败」）。
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
[XunitTestCaseDiscoverer("Avalonia.Headless.XUnit.AvaloniaUIFactDiscoverer", "Avalonia.Headless.XUnit")]
public sealed class ArchS1AvaloniaFactAttribute : FactAttribute
{
    public ArchS1AvaloniaFactAttribute()
    {
        if (TarchSpecimens.ArchS1() is null) Skip = "arch-s1 标本不在场（outputs/spike-xindu/drawings/arch）";
    }
}

/// <summary>
/// F4：--sheet-export 真渲染端到端（不注入 provider/session，走生产 new RenderSnapshotProvider + 离屏 Skia）。
/// [AvaloniaFact] 复用既有 headless 平台（RenderSnapshotProviderTests 同款；UseHeadlessDrawing=false + Skia）。
/// 用例 2 的真标本缺席走 <see cref="ArchS1AvaloniaFactAttribute"/> 的 Skip（不得伪造夹具代偿）。
/// </summary>
public class SheetExportModeRealTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sheet-export-real-{Guid.NewGuid():N}");

    public SheetExportModeRealTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best-effort */ }
    }

    /// <summary>双图框幅面（复刻 RenderSnapshotProviderTests.TwoSheetDxf）：框 0 (0,0)-(1000,700)、
    /// 框 1 (2000,0)-(3000,700)，各含幅面名文字 + 框内 E-WIRE 线（显式 ACI 7 白）。</summary>
    private static string TwoSheetDxf() => DxfFixture.CreateTempDxf(doc =>
    {
        var frame = new BlockRecord("院标准图框_A0");
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 0, 0), EndPoint = new XYZ(1000, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(1000, 700, 0), EndPoint = new XYZ(0, 700, 0) });
        frame.Entities.Add(new Line { StartPoint = new XYZ(0, 700, 0), EndPoint = new XYZ(0, 0, 0) });
        doc.BlockRecords.Add(frame);
        for (int i = 0; i < 2; i++)
        {
            var ins = new Insert(frame) { InsertPoint = new XYZ(i * 2000, 0, 0) };
            ins.Attributes.Add(new AttributeEntity { Tag = "图号", Value = $"Z-E0{i + 1}" });
            ins.Attributes.Add(new AttributeEntity { Tag = "比例", Value = "1:100" });
            doc.Entities.Add(ins);
            doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(i * 2000 + 500, 650, 0), Value = i == 0 ? "一层电力平面图" : "二层电力平面图", Height = 30, Layer = new Layer("图框") });
            doc.Entities.Add(new Line { StartPoint = new XYZ(i * 2000 + 100, 100, 0), EndPoint = new XYZ(i * 2000 + 200, 100, 0), Layer = new Layer("E-WIRE") { Color = new Color(7) } });
        }
    });

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47 };

    /// <summary>断言 PNG 文件头 + 读回位图像素尺寸。</summary>
    private static void AssertPng(string path, int expectedWidth, int expectedHeight)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 100, $"{path}: PNG 过小（{bytes.Length} 字节）");
        Assert.Equal(PngSignature, bytes.Take(4).ToArray());
        using var bmp = new Bitmap(new MemoryStream(bytes));
        Assert.Equal(new PixelSize(expectedWidth, expectedHeight), bmp.PixelSize);
    }

    [AvaloniaFact]
    public void TwoSheetDxf_RealRender_WritesTwoPngsAtTargetPixels()
    {
        string dxf = TwoSheetDxf();
        string outDir = Path.Combine(_root, "two-sheet");
        try
        {
            var session = DrawingSession.Load(dxf);
            Assert.Equal(2, session.Sheets.Count);

            var stdout = new StringWriter();
            var stderr = new StringWriter();
            // 真入口：不注入 provider/session —— 走生产 DrawingSession.Load + new RenderSnapshotProvider。
            int code = SheetExportMode.Run(
                new[] { "--sheet-export", "--drawing", dxf, "--out", outDir, "--width", "300" },
                stdout, stderr);

            Assert.Equal(0, code);
            Assert.Equal("", stderr.ToString());
            using var doc = JsonDocument.Parse(stdout.ToString());
            var jsonSheets = doc.RootElement.GetProperty("sheets").EnumerateArray().ToList();
            Assert.Equal(2, jsonSheets.Count);
            Assert.Equal(0, doc.RootElement.GetProperty("skipped").GetArrayLength());
            Assert.Equal(2, Directory.GetFiles(outDir, "*.png").Length);

            foreach (JsonElement item in jsonSheets)
            {
                string sheetId = item.GetProperty("sheetId").GetString()!;
                string file = item.GetProperty("file").GetString()!;
                var src = Assert.Single(session.Sheets, s => s.SheetId == sheetId);
                var (minX, minY, maxX, maxY) = src.FrameBounds;
                // 与 Planner 同式：widthPx × (h / w) 后 AwayFromZero 取整（顺序不同会差 1 px）。
                int expectedHeight = (int)Math.Round(
                    300 * ((maxY - minY) / (maxX - minX)), MidpointRounding.AwayFromZero);
                AssertPng(Path.Combine(outDir, file), 300, expectedHeight);
            }
        }
        finally { try { File.Delete(dxf); } catch { } }
    }

    [ArchS1AvaloniaFact]
    public void ArchS1_RealRender_ExportsEverySourceSheet()
    {
        // 标本缺席由 ArchS1AvaloniaFactAttribute 置 Skip（此前叠加 Skip.If 双保险，命中时会误导报「失败」）。
        string? specimen = TarchSpecimens.ArchS1();

        // 复制到临时工作目录：Load .dwg 会在源旁物化 .working.dxf，不得污染标本目录。
        string workDir = Path.Combine(_root, "arch-s1");
        Directory.CreateDirectory(workDir);
        string drawing = Path.Combine(workDir, Path.GetFileName(specimen!));
        File.Copy(specimen!, drawing);
        string outDir = Path.Combine(_root, "arch-s1-out");

        var sourceSheets = DrawingSession.Load(drawing).Sheets;
        Assert.True(sourceSheets.Count > 1, $"arch-s1 须为多幅面标本（实际 {sourceSheets.Count}）");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", drawing, "--out", outDir, "--width", "240", "--project", workDir },
            stdout, stderr);

        Assert.Equal(0, code);
        Assert.Equal("", stderr.ToString());
        using var doc = JsonDocument.Parse(stdout.ToString());
        var jsonSheets = doc.RootElement.GetProperty("sheets").EnumerateArray().ToList();
        Assert.Equal(sourceSheets.Count, jsonSheets.Count);
        Assert.Equal(0, doc.RootElement.GetProperty("skipped").GetArrayLength());
        Assert.Equal(sourceSheets.Count, Directory.GetFiles(outDir, "*.png").Length);

        foreach (JsonElement item in jsonSheets)
        {
            string file = item.GetProperty("file").GetString()!;
            byte[] bytes = File.ReadAllBytes(Path.Combine(outDir, file));
            Assert.True(bytes.Length > 100, $"{file}: PNG 过小（{bytes.Length} 字节）");
            Assert.Equal(PngSignature, bytes.Take(4).ToArray());
            using var bmp = new Bitmap(new MemoryStream(bytes));
            Assert.Equal(240, bmp.PixelSize.Width);
        }
    }
}
