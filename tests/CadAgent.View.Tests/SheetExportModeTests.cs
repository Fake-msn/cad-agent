using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Vision;
using CadAgent.View;
using CSMath;
using Xunit;

namespace CadAgent.View.Tests;

/// <summary>
/// G6-1①：--sheet-export headless 逐幅面出图（IRenderSnapshot fake 注入，不触 Avalonia 平台/不真渲染）。
/// I8：直接用 RunWithSheets 直测（不造 DXF 图框夹具——普通 DXF 只得默认幅面 S0）。
/// 覆盖：一图一 PNG + stdout JSON（camelCase + 中文不转义，C4）；用法/--width 校验（M1/M2）；
/// 单幅面渲染失败整批中止且保留已写文件（I3）；Run 加载会话薄壳（默认宽 2400 + 异常兜底）。
/// </summary>
public class SheetExportModeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sheet-export-{Guid.NewGuid():N}");

    public SheetExportModeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    /// <summary>fake provider：记录调用并回固定 PNG 字节（不触发真实渲染）。</summary>
    private sealed class FakeProvider : IRenderSnapshot
    {
        public List<(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h)> Calls = new();
        public byte[] RenderPng(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h)
        {
            Calls.Add((sheetId, rect, w, h));
            return new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        }
    }

    /// <summary>第 N 次调用开始抛错（I3：单幅面失败须整批中止，不静默跳过）。</summary>
    private sealed class ThrowingProvider : IRenderSnapshot
    {
        private readonly int _failAtCall;
        public List<string> Calls = new();
        public ThrowingProvider(int failAtCall) => _failAtCall = failAtCall;
        public byte[] RenderPng(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h)
        {
            Calls.Add(sheetId);
            if (Calls.Count >= _failAtCall) throw new InvalidOperationException($"渲染失败: {sheetId}");
            return new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        }
    }

    /// <summary>Message 为空的异常：验证 catch 兜底用类型名，不向 stderr 写空串。</summary>
    private sealed class EmptyMessageException : Exception
    {
        public override string Message => "";
    }

    /// <summary>渲染即抛 Message 为空的异常（不触发真实渲染）。</summary>
    private sealed class EmptyMessageProvider : IRenderSnapshot
    {
        public byte[] RenderPng(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h) =>
            throw new EmptyMessageException();
    }

    private static SheetRecord Sheet(string id, string name, string? number, double w, double h) =>
        new(id, name, number, null, null, null, (0, 0, w, h), null, new Dictionary<string, string>());

    /// <summary>
    /// 最小 DXF（默认层 + 单直线）：普通 DXF 无图框 → 仅默认幅面 S0（bounds=直线外接矩形）。
    /// withLine=false → 空实体 DXF，S0 bounds 走退化回退 (0,0,1,1)（正方形幅面）。
    /// </summary>
    private string WriteDxf(bool withLine = true)
    {
        var doc = new CadDocument();
        var layer = doc.Layers.First(l => l.Name == "0");
        if (withLine) doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(400, 300, 0)) { Layer = layer });
        string path = Path.Combine(_root, withLine ? "plain.dxf" : "empty.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        return path;
    }

    [Fact]
    public void Run_WritesOnePngPerSheet_AndPrintsJson()
    {
        var provider = new FakeProvider();
        // 非整边界（I3）：RenderPng 须原样透传 FrameBounds（不得重算/舍入，否则 CropToFrame 失效）。
        var sheets = new[]
        {
            new SheetRecord("S1", "图框1", "建施-01", null, null, null, (12.5, -3.25, 412.5, 296.75), null,
                new Dictionary<string, string>()),
        };
        string outDir = Path.Combine(_root, "out");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.RunWithSheets(sheets, outDir, 2400, provider, stdout, stderr);
        Assert.Equal(0, code);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(Path.Combine(outDir, "建施-01.png")));
        var call = Assert.Single(provider.Calls);
        Assert.Equal("S1", call.sheetId);
        Assert.Equal((12.5, -3.25, 412.5, 296.75), call.rect);
        Assert.Equal((2400, 1800), (call.w, call.h));
        string json = stdout.ToString();
        Assert.Contains("\"outDir\":", json);
        Assert.Contains("\"sheetId\":\"S1\"", json);
        Assert.Contains("\"file\":\"建施-01.png\"", json);
        Assert.Contains("\"width\":2400", json);
        Assert.Contains("\"height\":1800", json);
        // 无跳过：skipped 字段始终存在且为空数组；stderr 无跳过行。
        Assert.Contains("\"skipped\":[]", json);
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Run_MissingArgs_ReturnsUsageError()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.Equal(1, SheetExportMode.Run(new[] { "--sheet-export" }, stdout, stderr));
        Assert.Contains("用法", stderr.ToString());

        // 缺 --out 同口径拒绝（用法错误先于一切副作用：不加载会话不渲染）。
        var stderr2 = new StringWriter();
        Assert.Equal(1, SheetExportMode.Run(new[] { "--sheet-export", "--drawing", "x.dxf" }, new StringWriter(), stderr2));
        Assert.Contains("用法", stderr2.ToString());
        Assert.Equal("", stdout.ToString());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("+100")]
    [InlineData("8001")]
    [InlineData("abc")]
    [InlineData("")]
    public void Run_InvalidWidth_ReturnsUsageError(string raw)
    {
        string outDir = Path.Combine(_root, "width-out");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", "x.dxf", "--out", outDir, "--width", raw }, stdout, stderr);
        Assert.Equal(1, code);
        Assert.Contains("--width", stderr.ToString());
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public void Run_WidthFlagWithoutValue_ReturnsUsageError()
    {
        // 旗标在末尾无值：不得静默回落默认宽 2400，须用法错误 + 1（先于一切副作用）。
        string outDir = Path.Combine(_root, "width-missing");
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", "x.dxf", "--out", outDir, "--width" },
            new StringWriter(), stderr);
        Assert.Equal(1, code);
        Assert.Contains("--width", stderr.ToString());
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public void Run_MaxWidth_IsAccepted()
    {
        // M1：MaxWidthPx 是 View --width 校验的上界（合法值须放行到规划层，不得成死代码）。
        string drawing = WriteDxf(withLine: false); // 空实体 DXF → S0 退化回退 bounds (0,0,1,1)
        string outDir = Path.Combine(_root, "max-width");
        var provider = new FakeProvider();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", drawing, "--out", outDir, "--project", _root,
                    "--width", SheetExportPlanner.MaxWidthPx.ToString() },
            new StringWriter(), new StringWriter(), provider);
        Assert.Equal(0, code);
        var call = Assert.Single(provider.Calls);
        Assert.Equal((SheetExportPlanner.MaxWidthPx, SheetExportPlanner.MaxWidthPx), (call.w, call.h));
    }

    [Fact]
    public void RunWithSheets_RenderFailure_AbortsBatch_AndKeepsWrittenFiles()
    {
        var sheets = new[]
        {
            Sheet("S1", "图框1", "建施-01", 400, 300),
            Sheet("S2", "图框2", "建施-02", 400, 300),
            Sheet("S3", "图框3", "建施-03", 400, 300),
        };
        string outDir = Path.Combine(_root, "abort");
        var provider = new ThrowingProvider(failAtCall: 2);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var ex = Assert.Throws<InvalidOperationException>(
            () => SheetExportMode.RunWithSheets(sheets, outDir, 2400, provider, stdout, stderr));
        Assert.Contains("S2", ex.Message);
        // 整批中止（不续跑 S3），已写文件保留（不清理不静默跳过），不打印半成品 JSON。
        Assert.Equal(new[] { "S1", "S2" }, provider.Calls.ToArray());
        Assert.True(File.Exists(Path.Combine(outDir, "建施-01.png")));
        Assert.False(File.Exists(Path.Combine(outDir, "建施-02.png")));
        Assert.False(File.Exists(Path.Combine(outDir, "建施-03.png")));
        Assert.Equal("", stdout.ToString());
    }

    [Fact]
    public void Run_ExceptionWithEmptyMessage_FallsBackToTypeName()
    {
        string drawing = WriteDxf();
        string outDir = Path.Combine(_root, "empty-message");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", drawing, "--out", outDir, "--project", _root },
            stdout, stderr, new EmptyMessageProvider());
        Assert.Equal(1, code);
        Assert.Equal("", stdout.ToString());
        // ex.Message 为空 → stderr 用异常类型名兜底，不得空串。
        Assert.Contains(nameof(EmptyMessageException), stderr.ToString());
        Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
    }

    [Fact]
    public void Run_RenderException_ReportsStderr_AndReturns1()
    {
        string drawing = WriteDxf();
        string outDir = Path.Combine(_root, "run-fail");
        var provider = new ThrowingProvider(failAtCall: 1);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", drawing, "--out", outDir, "--project", _root },
            stdout, stderr, provider);
        Assert.Equal(1, code);
        Assert.Contains("渲染失败", stderr.ToString());
        Assert.Equal("", stdout.ToString());
    }

    [Fact]
    public void Run_LoadsSession_DefaultsWidthTo2400_AndPrintsJson()
    {
        string drawing = WriteDxf();
        string outDir = Path.Combine(_root, "run-ok");
        var provider = new FakeProvider();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", drawing, "--out", outDir, "--project", _root },
            stdout, stderr, provider);
        Assert.Equal(0, code);
        var call = Assert.Single(provider.Calls);
        Assert.Equal("S0", call.sheetId); // 普通 DXF 无图框 → 默认幅面
        Assert.Equal((2400, 1800), (call.w, call.h)); // 默认宽 2400 × 400:300 比例
        // 默认幅面无图号 → 文件名取幅面名(FrameName="(单幅面)")（SheetExportPlanner 同口径）。
        Assert.True(File.Exists(Path.Combine(outDir, "(单幅面).png")));
        Assert.Contains("\"sheetId\":\"S0\"", stdout.ToString());
        Assert.Contains("\"file\":\"(单幅面).png\"", stdout.ToString());
        Assert.Contains("\"skipped\":[]", stdout.ToString());
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void RunWithSheets_ZeroSheets_Returns0_WithEmptySkipped()
    {
        // 零幅面（无可导出幅面）不是失败：exit 0、skipped 为空数组、stderr 无跳过行。
        string outDir = Path.Combine(_root, "zero-sheets");
        var provider = new FakeProvider();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.RunWithSheets(
            Array.Empty<SheetRecord>(), outDir, 2400, provider, stdout, stderr);
        Assert.Equal(0, code);
        Assert.Empty(provider.Calls);
        string json = stdout.ToString();
        Assert.Contains("\"sheets\":[]", json);
        Assert.Contains("\"skipped\":[]", json);
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void RunWithSheets_PartialSkip_Returns2_WithSkippedJsonAndStderrLines()
    {
        var sheets = new[]
        {
            Sheet("S1", "退化", null, 0, 100),
            Sheet("S2", "正常", "建施-02", 400, 300),
        };
        string outDir = Path.Combine(_root, "partial");
        var provider = new FakeProvider();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.RunWithSheets(sheets, outDir, 2400, provider, stdout, stderr);
        // 部分成功：文件已写出但有跳过 → exit 2。
        Assert.Equal(2, code);
        Assert.Equal("S2", Assert.Single(provider.Calls).sheetId);
        Assert.True(File.Exists(Path.Combine(outDir, "建施-02.png")));
        string json = stdout.ToString();
        Assert.Contains("\"file\":\"建施-02.png\"", json);
        Assert.Contains("\"skipped\":[", json);
        Assert.Contains("\"sheetId\":\"S1\"", json);
        Assert.Contains("\"name\":\"退化\"", json);
        Assert.Contains("幅面边界退化（宽 0 × 高 100 非正或非有限）", json);
        string err = stderr.ToString();
        Assert.Contains("跳过幅面 S1（退化）：幅面边界退化（宽 0 × 高 100 非正或非有限）", err);
        Assert.Contains("共跳过 1 个幅面（详见 skipped）", err);
    }

    [Fact]
    public void RunWithSheets_AllSkipped_Returns2_WithNonEmptySkippedAndEmptySheets()
    {
        var sheets = new[]
        {
            Sheet("S1", "退化1", null, 0, 100),
            Sheet("S2", "退化2", null, 100, 0),
        };
        string outDir = Path.Combine(_root, "all-skip");
        var provider = new FakeProvider();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.RunWithSheets(sheets, outDir, 100, provider, stdout, stderr);
        Assert.Equal(2, code);
        Assert.Empty(provider.Calls);
        string json = stdout.ToString();
        Assert.Contains("\"sheets\":[]", json);
        Assert.Contains("\"skipped\":[", json);
        Assert.Contains("\"sheetId\":\"S1\"", json);
        Assert.Contains("\"sheetId\":\"S2\"", json);
        string err = stderr.ToString();
        Assert.Contains("共跳过 2 个幅面（详见 skipped）", err);
        // 每幅面跳过行都带 reason 关键字（非恒真断言）。
        Assert.Contains("跳过幅面 S1（退化1）：幅面边界退化（宽 0 × 高 100 非正或非有限）", err);
        Assert.Contains("跳过幅面 S2（退化2）：幅面边界退化（宽 100 × 高 0 非正或非有限）", err);
        if (Directory.Exists(outDir)) Assert.Empty(Directory.GetFiles(outDir));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+100")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("")]
    public void Run_InvalidMaxPixels_ReturnsUsageError(string raw)
    {
        string outDir = Path.Combine(_root, "max-pixels-invalid");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", "x.dxf", "--out", outDir, "--max-pixels", raw }, stdout, stderr);
        Assert.Equal(1, code);
        Assert.Contains("--max-pixels", stderr.ToString());
        Assert.Equal("", stdout.ToString());
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public void Run_MaxPixelsFlagWithoutValue_ReturnsUsageError()
    {
        // 旗标在末尾无值：不得静默使用默认预算，须用法错误 + 1（先于一切副作用）。
        string outDir = Path.Combine(_root, "max-pixels-missing");
        var stderr = new StringWriter();
        int code = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", "x.dxf", "--out", outDir, "--max-pixels" },
            new StringWriter(), stderr);
        Assert.Equal(1, code);
        Assert.Contains("--max-pixels", stderr.ToString());
        Assert.False(Directory.Exists(outDir));
    }

    [Fact]
    public void Run_MaxPixels_BoundaryAllowedReturns0_OneOverReturns2()
    {
        // 空实体 DXF → S0 退化回退 bounds (0,0,1,1)；--width 100 → heightPx=100、pixels=100*100=10000。
        string drawing = WriteDxf(withLine: false);

        // pixels == maxPixels：允许（exit 0，skipped 空）。
        var p1 = new FakeProvider();
        var o1 = new StringWriter();
        var e1 = new StringWriter();
        int c1 = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", drawing, "--out", Path.Combine(_root, "mp-ok"), "--project", _root,
                    "--width", "100", "--max-pixels", "10000" },
            o1, e1, p1);
        Assert.Equal(0, c1);
        Assert.Single(p1.Calls);
        Assert.Contains("\"skipped\":[]", o1.ToString());
        Assert.Equal("", e1.ToString());

        // pixels == maxPixels + 1：跳过（exit 2），不渲染，stderr 报出原因与汇总。
        var p2 = new FakeProvider();
        var o2 = new StringWriter();
        var e2 = new StringWriter();
        int c2 = SheetExportMode.Run(
            new[] { "--sheet-export", "--drawing", drawing, "--out", Path.Combine(_root, "mp-over"), "--project", _root,
                    "--width", "100", "--max-pixels", "9999" },
            o2, e2, p2);
        Assert.Equal(2, c2);
        Assert.Empty(p2.Calls);
        Assert.Contains("\"skipped\":[", o2.ToString());
        Assert.Contains("max-pixels 9999", o2.ToString());
        string err2 = e2.ToString();
        Assert.Contains("跳过幅面 S0", err2);
        // 真实断言：stderr 含超预算 reason 关键字与数字依据，而非只匹配前缀。
        Assert.Contains("像素数超预算", err2);
        Assert.Contains("max-pixels 9999", err2);
        Assert.Contains("共跳过 1 个幅面（详见 skipped）", err2);
    }
}
