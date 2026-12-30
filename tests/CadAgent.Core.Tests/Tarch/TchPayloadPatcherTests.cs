// TchPayloadPatcher 单测：等长位级改写（仅原始 double 字段），成功 + 四类拒绝 + 失败不部分应用。
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchPayloadPatcherTests
{
    [Fact]
    public void Apply_RawBitDoubleOrigin_ReplacesValueInPlace()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = TraceOf(main);
        byte[]? patched = TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("origin.x", 0, 99.5) });
        Assert.NotNull(patched);
        Assert.NotSame(main, patched);                              // 新数组，不就地改入参
        Assert.Equal(main.Length, patched!.Length);                 // 等长
        var r = TchDim2V5Decoder.Decode(patched);
        Assert.Equal(99.5, r!.Origin.X);
        Assert.Equal(20.0, r.Origin.Y);                            // 未改字段不变
        Assert.Equal(0.0, r.Origin.Z);
        Assert.Equal(10.0, TchDim2V5Decoder.Decode(main)!.Origin.X); // 原始入参未被改动
    }

    [Fact]
    public void Apply_CompressedSelector_IsRejected()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);                 // ver=6（ver>5 → 带 XDataMap 块）
        w.BitDoubleRaw(200.0);        // d8
        w.BitDoubleRaw(0.0);          // d10
        w.Bits(0, 8);                 // tbf
        w.BitLongZero();              // fieldCnt=0
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);                 // ver2=1
        w.BitDoubleZero();            // origin.x 压缩零（选择子 10，仅 2 位）
        w.BitDoubleRaw(20.0); w.BitDoubleRaw(0.0);   // origin.y / origin.z
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);    // dir, off
        w.BitShort8(0);               // n=0 段
        w.BitShort8(0);               // flags=0
        byte[] main = w.ToArray();

        var spans = TraceOf(main);
        var ox = Assert.Single(spans, s => s.Field == "origin.x");
        Assert.Equal(2, ox.Selector);            // 压缩选择子
        Assert.Equal(66, ox.BitLength);          // 名义位长仍为 66

        Assert.Null(TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("origin.x", 0, 5.0) }));
    }

    [Fact]
    public void Apply_UnknownField_IsRejected()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = TraceOf(main);
        Assert.Null(TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("flags", 0, 1.0) }));
        Assert.Null(TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("origin.x", 1, 99.5) })); // 索引不匹配同样拒绝
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Apply_NonFiniteValue_IsRejected(double value)
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = TraceOf(main);
        Assert.Null(TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("origin.x", 0, value) }));
    }

    [Fact]
    public void Apply_SpanOutOfRange_IsRejected()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        // 低位越界：BitStart 落在缓冲末尾（66 位声明的选择子后 64 位放不下）
        var tail = new[] { new TchFieldSpan("origin.x", 0, (long)main.Length * 8L - 10L, 66, 0) };
        Assert.Null(TchPayloadPatcher.Apply(main, tail,
            new[] { new TchFieldEdit("origin.x", 0, 1.0) }));
        // 完全越界：BitStart 在缓冲之外
        var beyond = new[] { new TchFieldSpan("origin.x", 0, (long)main.Length * 8L, 66, 0) };
        Assert.Null(TchPayloadPatcher.Apply(main, beyond,
            new[] { new TchFieldEdit("origin.x", 0, 1.0) }));
        // 极端值：bitPos + 64 会溢出的 BitStart 也必须拒绝（不因溢出绕过上界判定）
        var overflow = new[] { new TchFieldSpan("origin.x", 0, long.MaxValue, 66, 0) };
        Assert.Null(TchPayloadPatcher.Apply(main, overflow,
            new[] { new TchFieldEdit("origin.x", 0, 1.0) }));
    }

    [Fact]
    public void Apply_MalformedSpanBitLength_IsRejected()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        // 非 BitDouble(66)/RawDouble(64) 口径 → 拒绝
        var bogus = new[] { new TchFieldSpan("origin.x", 0, 0, 60, 0) };
        Assert.Null(TchPayloadPatcher.Apply(main, bogus,
            new[] { new TchFieldEdit("origin.x", 0, 1.0) }));
        var bogus68 = new[] { new TchFieldSpan("origin.x", 0, 0, 68, 0) };
        Assert.Null(TchPayloadPatcher.Apply(main, bogus68,
            new[] { new TchFieldEdit("origin.x", 0, 1.0) }));
    }

    [Fact]
    public void Apply_PointRawDouble_ReplacesValue()
    {
        // flags=2 点表坐标是 RawDouble（BitLength 64、无选择子）。
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDoubleRaw(200.0);
        w.BitDoubleRaw(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);
        w.BitDoubleRaw(10.0); w.BitDoubleRaw(20.0); w.BitDoubleRaw(0.0);
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);
        w.BitShort8(0);               // n=0 段
        w.BitShort8(2);               // flags=2（点表）
        w.BitShort8(1);               // pn=1
        w.BitShort8(7);               // 点 key
        w.RawDouble(1.5); w.RawDouble(2.5);
        byte[] main = w.ToArray();

        var spans = TraceOf(main);
        var px = Assert.Single(spans, s => s.Field == "point.x");
        var py = Assert.Single(spans, s => s.Field == "point.y");
        Assert.Equal(0, px.Selector);
        Assert.Equal(64, px.BitLength);

        byte[]? patched = TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("point.x", 0, -7.25) });
        Assert.NotNull(patched);
        Assert.Equal(main.Length, patched!.Length);
        Assert.Equal(-7.25, new TchBitReader(patched, px.BitStart).ReadRawDouble());
        Assert.Equal(2.5, new TchBitReader(patched, py.BitStart).ReadRawDouble()); // 未改字段不变
    }

    [Fact]
    public void Apply_EmptyEdits_ReturnsEqualClone()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = TraceOf(main);
        byte[]? patched = TchPayloadPatcher.Apply(main, spans, Array.Empty<TchFieldEdit>());
        Assert.NotNull(patched);
        Assert.NotSame(main, patched);
        Assert.Equal(main, patched);
    }

    [Fact]
    public void Apply_Failure_DoesNotPartiallyApply()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        byte[] before = (byte[])main.Clone();
        var spans = TraceOf(main);
        // 第一条合法、第二条未知字段 → 整体返回 null，且入参字节零变化
        byte[]? patched = TchPayloadPatcher.Apply(main, spans, new[]
        {
            new TchFieldEdit("origin.x", 0, 99.5),
            new TchFieldEdit("flags", 0, 1.0),
        });
        Assert.Null(patched);
        Assert.Equal(before, main);
    }

    [Fact]
    public void Apply_DuplicateEdits_LastWins()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = TraceOf(main);
        byte[]? patched = TchPayloadPatcher.Apply(main, spans, new[]
        {
            new TchFieldEdit("origin.x", 0, 99.5),
            new TchFieldEdit("origin.x", 0, -42.25),
        });
        Assert.NotNull(patched);
        var r = TchDim2V5Decoder.Decode(patched!);
        Assert.Equal(-42.25, r!.Origin.X);
        Assert.Equal(20.0, r.Origin.Y);
    }

    [Fact]
    public void Apply_NullArguments_ReturnNull()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = TraceOf(main);
        var edits = new[] { new TchFieldEdit("origin.x", 0, 1.0) };
        Assert.Null(TchPayloadPatcher.Apply(null!, spans, edits));
        Assert.Null(TchPayloadPatcher.Apply(main, null!, edits));
        Assert.Null(TchPayloadPatcher.Apply(main, spans, null!));
    }

    /// <summary>V5 主数据流合成载荷：ver=6 + XDataMap 块 + origin + dir/off + n=0 段 + flags=0。</summary>
    private static byte[] V5MainWithOrigin(double x, double y, double z)
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);                 // ver=6（ver>5 → 带 XDataMap 块；ver=5 会与块标记错位）
        w.BitDoubleRaw(200.0);        // d8
        w.BitDoubleRaw(0.0);          // d10
        w.Bits(0, 8);                 // tbf
        w.BitLongZero();              // fieldCnt=0
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);                 // ver2=1
        w.BitDoubleRaw(x); w.BitDoubleRaw(y); w.BitDoubleRaw(z);   // origin (X,Y,Z)
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);                  // dir, off
        w.BitShort8(0);               // n=0 段
        w.BitShort8(0);               // flags=0
        return w.ToArray();
    }

    /// <summary>由主数据流重走解码器取字段位位置 trace（Task 2 的 TchFieldTrace 入口）。</summary>
    private static IReadOnlyList<TchFieldSpan> TraceOf(byte[] main)
    {
        var r = TchDim2V5Decoder.Decode(main);
        Assert.NotNull(r);
        return TchFieldTrace.FromV5(r!, main);
    }
}
