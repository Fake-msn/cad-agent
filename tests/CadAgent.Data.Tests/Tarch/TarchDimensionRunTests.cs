using System.Security.Cryptography;
using System.Text.Json;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TarchDimensionRunTests
{
    // ---------- 载荷构造（照抄 Core.Tests/Tarch/TarchAssemblerTests.cs:20-109 的 build 助手） ----------

    private static void AppendTarchStringStream(TchTestBitWriter w, params string[] strings)
    {
        var stream = new TchTestBitWriter();
        foreach (string s in strings)
        {
            stream.Utf16Str(s);
        }
        long sizeBits = stream.BitPosition;
        byte[] streamBytes = stream.ToArray();
        for (int bit = 0; bit < sizeBits; bit++)
        {
            w.Bit((streamBytes[bit / 8] & (0x80 >> (bit % 8))) != 0);
        }
        w.U16Le((ushort)sizeBits);
        w.Bit(true); // 哨兵
    }

    /// <summary>2007+ 尾部流 TCH_DIMENSION2 负载（镜像 Rust dimension2_stream_payload）。</summary>
    private static byte[] Dimension2StreamPayload(
        double? scale, double[] anchor, double direction, double f5, double[] segments, params string[] stream)
    {
        var w = new TchTestBitWriter();
        for (int i = 0; i < 255; i++)
        {
            w.Bit(true); // 全 1 前缀：窗口内严格读全落选择子 11
        }
        if (scale is double s)
        {
            w.BitDouble(s);
            w.Bits(0x8024_1501, 32);
        }
        w.BitDouble(anchor[0]);
        w.BitDouble(anchor[1]);
        w.BitDouble(0.0);
        w.BitDouble(direction);
        w.BitDouble(f5);
        w.BitLong8((byte)segments.Length);
        foreach (double seg in segments)
        {
            w.BitDouble(seg);
        }
        w.Bits(0, 12);
        AppendTarchStringStream(w, stream.Length == 0 ? Dim2Markers() : stream);
        return w.ToArray();
    }

    private static string[] Dim2Markers() => new[] { "TDBXDATAMAP_BLOCK_BEGIN_", "TDBXDATAMAP_BLOCK_END_" };

    private static string[] Dim2Stream(params string[] tail) => Dim2Markers().Concat(tail).ToArray();

    /// <summary>前 2007 固定位 TCH_DIMENSION2 负载（镜像 Rust dimension2_inline_payload）。</summary>
    private static void Dimension2InlinePayload(TchTestBitWriter w)
    {
        w.PadTo(153);
        w.BitDouble(-2081.5);
        w.PadTo(300);
        w.BitDouble(3429112.10);
        w.PadTo(366);
        w.BitDouble(175455.24);
        w.PadTo(434);
        w.BitDouble(Math.PI / 2);
        w.PadTo(576);
        foreach (double seg in new[] { 1350.0, 2900.0, 1189.74 })
        {
            w.BitDouble(seg);
        }
        w.Bits(0b10, 2);
        w.Bits(0b10, 2);
    }

    // 三个 brief 载荷（分别照抄 TarchAssemblerTests 的
    // Dimension2_Stream_ScaleResolved_UsesObjectOwnScale / Dimension2_Pre2007Inline_Unchanged /
    // Dimension2_Stream_Failure_NoFallbackGeometry_WarnsVerbatim 的调用参数）。

    private static byte[] StreamPayloadWithScale() => Dimension2StreamPayload(
        50.0, new[] { 41250.5, 18730.25 }, Math.PI / 6, 6.0, new[] { 1200.0, 2400.0 });

    private static byte[] InlinePayload()
    {
        var w = new TchTestBitWriter();
        Dimension2InlinePayload(w);
        return w.ToArray();
    }

    private static byte[] StreamPayloadNoRun()
    {
        var w = new TchTestBitWriter();
        for (int i = 0; i < 255; i++)
        {
            w.Bit(true);
        }
        w.BitDouble(12345.25);
        w.BitDouble(6789.5);
        w.BitDouble(0.0);
        w.BitDouble(3.5);
        w.Bits(0, 12);
        AppendTarchStringStream(w, Dim2Stream());
        return w.ToArray();
    }

    /// <summary>非 DIMENSION2 流代文本负载（照抄 BinaryTextEntity_DecodesFields 的负载构造）。</summary>
    private static byte[] TextPayload()
    {
        var w = new TchTestBitWriter();
        w.Bits(0, 32);
        w.BitDouble(100.0);
        w.Bits(0, 20);
        w.BitDouble(12345.25);
        w.BitDouble(6789.5);
        w.BitDouble(0.0);
        w.BitDouble(3.5);
        AppendTarchStringStream(w, "TDBXDATAMAP_BLOCK_BEGIN_", "PIPE_SYSTEM_NAME", "消防", "TDBXDATAMAP_BLOCK_END_", "测试AB");
        return w.ToArray();
    }

    // ---------- brief 测试钉 ----------

    // 精确字段值对拍（ISTQB 加固 I5）：期望值取自 Core.Tests/Tarch/TarchAssemblerTests.cs:445-541
    // 同负载同源断言（字段互换/漏投影不可见的问题由逐字段精确断言钉死）。

    [Fact]
    public void Decode_StreamDimension2_ExposesDimensionRun()
    {
        var rec = TarchAssembler.Decode("AA01", "TCH_DIMENSION2", "DIM", StreamPayloadWithScale())!;
        var run = Assert.IsType<TchDimensionRunView>(rec.DimensionRun);
        Assert.Equal(41250.5, run.AnchorX);
        Assert.Equal(18730.25, run.AnchorY);
        Assert.Equal(Math.PI / 6, run.DirectionRad!.Value, 9);
        // 偏移 = 纸面 6.0 × 对象自身比例 50.0 = 300（不乘宿主 DIMSCALE；Decode 宿主尺度 1.0）
        Assert.Equal(300.0, run.DimlineOffset);
        Assert.Equal(50.0, run.ObjectScale);
        Assert.Equal(Dimension2ScaleSource.Raw, run.ObjectScaleSource);
        Assert.Equal(new[] { 1200.0, 2400.0 }, run.Measurements);
        Assert.Empty(run.MeasurementLabels); // 流仅含 TDBXDATAMAP 标记 → 无正文条目
        Assert.Null(run.UnavailableReason);
    }

    [Fact]
    public void Decode_InlineDimension2_ExposesDimensionRun_WithEmptyLabels()
    {
        var rec = TarchAssembler.Decode("AA02", "TCH_DIMENSION2", "DIM", InlinePayload())!;
        var run = rec.DimensionRun!;
        Assert.Equal(3429112.10, run.AnchorX);
        Assert.Equal(175455.24, run.AnchorY);
        Assert.Equal(Math.PI / 2, run.DirectionRad!.Value, 9);
        Assert.Equal(-2081.5, run.DimlineOffset);
        Assert.Null(run.ObjectScale);
        Assert.Null(run.ObjectScaleSource);
        Assert.Equal(new[] { 1350.0, 2900.0, 1189.74 }, run.Measurements);
        Assert.Empty(run.MeasurementLabels);
        Assert.Null(run.UnavailableReason);
    }

    [Fact]
    public void Decode_StreamFailure_DimensionRunPresentWithReason()
    {
        var rec = TarchAssembler.Decode("AA03", "TCH_DIMENSION2", "DIM", StreamPayloadNoRun())!;
        var run = rec.DimensionRun!;
        Assert.Null(run.AnchorX);
        Assert.Null(run.AnchorY);
        Assert.Null(run.DirectionRad);
        Assert.Null(run.DimlineOffset);
        Assert.Null(run.ObjectScale);
        Assert.Null(run.ObjectScaleSource);
        Assert.Empty(run.Measurements);
        Assert.Empty(run.MeasurementLabels);
        Assert.Equal("not_found", run.UnavailableReason);
    }

    [Fact]
    public void Decode_NonDimension2_RecordHasNullDimensionRun()
    {
        var rec = TarchAssembler.Decode("AA04", "TCH_TEXT", "TEXT", TextPayload())!;
        Assert.Null(rec.DimensionRun);
    }

    [Fact]
    public void TarchJson_Project_StillTenKeys_NoDimensionRun()
    {
        var rec = TarchAssembler.Decode("AA05", "TCH_DIMENSION2", "DIM", StreamPayloadWithScale())!;
        using var doc = JsonDocument.Parse(TarchJson.Serialize(TarchJson.Section(new[] { rec })));
        var obj = doc.RootElement.GetProperty("records")[0];
        // 投影契约 10 键（勘误：brief 原文断言 10 个序列化键，但 TCH_DIMENSION2 的 label 为 null，
        // TarchJson.Opts 的 WhenWritingNull 按既有契约省略之 → 实际 9 键；投影键集不变、DimensionRun 不泄漏）。
        string[] projectedKeys =
        {
            "handle", "dxfClass", "kind", "label", "textItems", "properties",
            "layer", "generation", "rawBytesLen", "warnings",
        };
        Assert.Null(rec.Label);
        var names = obj.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(9, names.Length);
        Assert.All(names, n => Assert.Contains(n, projectedKeys));
        Assert.False(obj.TryGetProperty("dimensionRun", out _));
    }

    [Fact]
    public void Store_OldSidecar_WithoutDimensionRun_LoadsAsNull()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tarch-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string srcPath = Path.Combine(dir, "a.dwg");
            File.WriteAllText(srcPath, "v1");
            WriteSidecar(dir, srcPath,
                """[{"handle":"AB","dxfClass":"TCH_DIMENSION2","kind":"Dimension","textItems":[],"properties":{},"pointTriples":[],"generation":"stream","rawBytesLen":12,"warnings":[]}]""");

            var records = TarchDecodeStore.Load(dir, srcPath);
            var r = Assert.Single(records);
            Assert.Equal("TCH_DIMENSION2", r.DxfClass);
            Assert.Null(r.DimensionRun);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Store_RoundTrip_PreservesDimensionRun_AndSanitizesBadRun()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tarch-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string srcPath = Path.Combine(dir, "a.dwg");
            File.WriteAllText(srcPath, "v1");
            var run = new TchDimensionRunView(100, 200, Math.PI / 2, 50, 100, Dimension2ScaleSource.Raw,
                new[] { 1200.0, 2400.0 }, new[] { "1200", "2400" }, null);
            var saved = new TarchDecodedRecord("AB", "TCH_DIMENSION2", TarchEntityKind.Dimension, "DIM", null,
                Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
                "stream", 12, Array.Empty<string>(), run);
            Assert.True(TarchDecodeStore.Save(dir, srcPath, new[] { saved }));

            // 1) Save 带 DimensionRun 记录 → Load 逐字段相等
            var loaded = TarchDecodeStore.Load(dir, srcPath);
            var rec = Assert.Single(loaded);
            var got = Assert.IsType<TchDimensionRunView>(rec.DimensionRun);
            Assert.Equal(100.0, got.AnchorX);
            Assert.Equal(200.0, got.AnchorY);
            Assert.Equal(Math.PI / 2, got.DirectionRad!.Value, 12);
            Assert.Equal(50.0, got.DimlineOffset);
            Assert.Equal(100.0, got.ObjectScale);
            Assert.Equal(Dimension2ScaleSource.Raw, got.ObjectScaleSource);
            Assert.Equal(new[] { 1200.0, 2400.0 }, got.Measurements);
            Assert.Equal(new[] { "1200", "2400" }, got.MeasurementLabels);
            Assert.Null(got.UnavailableReason);

            // 2) 手写 sidecar 记录带 "dimensionRun":{"measurements":null,...} → Load 后 DimensionRun == null（净化）
            WriteSidecar(dir, srcPath,
                """[{"handle":"AB","dxfClass":"TCH_DIMENSION2","kind":"Dimension","textItems":[],"properties":{},"pointTriples":[],"generation":"stream","rawBytesLen":12,"warnings":[],"dimensionRun":{"anchorX":1.0,"anchorY":2.0,"directionRad":0.0,"dimlineOffset":0.0,"measurements":null,"measurementLabels":[]}}]""");
            var sanitized = TarchDecodeStore.Load(dir, srcPath);
            var bad = Assert.Single(sanitized);
            Assert.Equal("AB", bad.Handle);
            Assert.Null(bad.DimensionRun);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DecodeOne_TchDimension2Undecodable_FallbackCarriesDecodeErrorRun()
    {
        // Step 3.6：TCH_DIMENSION2 不可解码 → Fallback 记录仍带非 null DimensionRun（原因 decode-error）。
        var payload = new TchRawPayload(0xAA, "TCH_DIMENSION2", new byte[] { 0x01, 0x02 }, null);
        var rec = TarchDecodeService.DecodeOne(payload, "AA", null);
        Assert.Equal(TarchEntityKind.Other, rec.Kind);
        var run = Assert.IsType<TchDimensionRunView>(rec.DimensionRun);
        Assert.Empty(run.Measurements);
        Assert.Equal("decode-error", run.UnavailableReason);
        Assert.Equal(new[] { "decode-error: NotDecodable" }, rec.Warnings);
    }

    // 手写侧车（照 TarchDecodeStoreTests.Load_CorruptRecordElements_ReturnsEmpty:118-140 的
    // SHA-256 全大写 hex + GetFullPath 指纹对齐步骤）。
    private static void WriteSidecar(string dir, string sourcePath, string recordsJson)
    {
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath)));
        string cadagent = Path.Combine(dir, ".cadagent");
        Directory.CreateDirectory(cadagent);
        string srcPathJson = JsonSerializer.Serialize(Path.GetFullPath(sourcePath));
        File.WriteAllText(Path.Combine(cadagent, "tarch-decoded.json"), $$"""
            {
              "sourcePath": {{srcPathJson}},
              "sourceHash": "{{hash}}",
              "producer": "test",
              "records": {{recordsJson}}
            }
            """);
    }

    // ---------- 位写入器：逐字复制 tests/CadAgent.Core.Tests/Tarch/TchTestBitWriter.cs ----------
    // （TchTestBitWriter 在 Core.Tests 程序集内，Data.Tests 不引用该测试工程；为不改 csproj 文件
    //  清单，此处嵌入同款副本，位写逻辑零改写。）

    private sealed class TchTestBitWriter
    {
        private readonly List<byte> _bytes = new();

        public long BitPosition { get; private set; }

        public byte[] ToArray() => _bytes.ToArray();

        public void Bit(bool value)
        {
            if (BitPosition % 8 == 0)
            {
                _bytes.Add(0);
            }
            if (value)
            {
                _bytes[^1] |= (byte)(0x80 >> (int)(BitPosition % 8));
            }
            BitPosition += 1;
        }

        public void Bits(ulong value, int count)
        {
            for (int shift = count - 1; shift >= 0; shift--)
            {
                Bit(((value >> shift) & 1) != 0);
            }
        }

        public void BitShort8(long v)
        {
            Bits(0b01, 2);
            Bits((ulong)v, 8);
        }

        public void Utf16Str(string s)
        {
            BitShort8(s.Length);
            foreach (char c in s)
            {
                ushort u = c;
                Bits((ulong)(u & 0xff), 8);
                Bits((ulong)(u >> 8), 8);
            }
        }

        public void U16Le(ushort v)
        {
            Bits((ulong)(v & 0xff), 8);
            Bits((ulong)(v >> 8), 8);
        }

        public void BitDoubleRaw(double v)
        {
            Bits(0b00, 2);
            RawDouble(v);
        }

        public void RawDouble(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            for (int i = 0; i < 8; i++)
            {
                Bits((ulong)((bits >> (8 * i)) & 0xff), 8);
            }
        }

        public void BitDoubleZero()
        {
            Bits(0b10, 2);
        }

        public void BitDouble(double v)
        {
            if (v == 1.0)
            {
                Bits(0b01, 2);
            }
            else if (v == 0.0)
            {
                Bits(0b10, 2);
            }
            else
            {
                BitDoubleRaw(v);
            }
        }

        public void BitLong8(byte n)
        {
            Bits(0b01, 2);
            Bits(n, 8);
        }

        public void BitLongZero()
        {
            Bits(0b10, 2);
        }

        public void PadTo(long bit)
        {
            while (BitPosition < bit)
            {
                Bit(false);
            }
        }
    }
}
